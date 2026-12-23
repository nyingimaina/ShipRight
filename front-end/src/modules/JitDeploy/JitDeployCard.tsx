import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import toast from 'react-hot-toast';
import ZestButton from 'jattac.libs.web.zest-button';
import HoverTip from '@/shared/components/HoverTip';
import styles from './Styles/JitDeploy.module.css';
import StreamLog from '@/shared/components/StreamLog/StreamLog';
import { api, sseUrl } from '@/shared/ApiService';
import {
  DEFAULT_JIT_CONFIG, JitConfig, JitConfigResponse, JitDependents, JitDryRun, JitReleases, JitServiceHint,
  describeAge, diagnosticsHref, diagnosticsViewHref, phaseSummary, repoLabel, setDependentChoice, shortSha,
  validateJitConfig,
} from './jitDeploy';
import JitGitAccess from './JitGitAccess';
import JitCredentialPicker, { isHttps } from './JitCredentialPicker';
import JitComposeServices, { ServiceHelp } from './JitComposeServices';
import {
  addressOptions, addressWarning, branchAfterPick, JitHintsResponse, JitStacksResponse, prefillPatch,
} from './jitHints';
import { describeEnv, envKeys, envSummary } from './envVars';
import { DuplicateChoice, EnvDuplicate, EnvDuplicatesResponse } from './envDuplicates';
import EnvDivergenceWarning from './EnvDivergenceWarning';
import { envFileWarnings } from '@/modules/ServerDeploy/envFileWarnings';
import { mergeEnvText, parseEnv } from '@/modules/DirectDeploy/wizard';
import type { ComposeAnalysis } from '@/shared/types/IBootstrap';
import { stepText } from './jitSteps';

interface Props {
  projectId: string;
}

interface LegacyContainerView {
  name: string;
  image: string;
  state: string;
  publishedPorts: number[];
}

interface LegacyStoppedView {
  name: string;
  image: string;
  stoppedUtc: string;
}

interface JitLegacyView {
  containers: LegacyContainerView[];
  stopped: LegacyStoppedView[];
  error: string | null;
}

interface JitProcessView {
  processes: { pid: number; pgid: number; command: string; ageSeconds: number; orphan: boolean }[];
  deployRunning: boolean;
  error: string | null;
}

type OpStatus = 'idle' | 'running' | 'success' | 'error';

/** This card tracks its own busy state, so ZestButton must not also lock itself after a click. */
const NOBUSY = { busyOptions: { handleInternally: false } };


function Field(props: {
  id: string; label: string; tipLabel?: string; tip: string; error?: string; children: React.ReactNode;
}) {
  return (
    <div className={styles.row}>
      <div>
        <label htmlFor={props.id}>{props.label}</label>
        <HoverTip label={props.tipLabel ?? props.label}>{props.tip}</HoverTip>
      </div>
      {props.children}
      {props.error && <span className={styles.err}>{props.error}</span>}
    </div>
  );
}

export default function JitDeployCard({ projectId }: Props) {
  const [loaded, setLoaded] = useState(false);
  const [unavailable, setUnavailable] = useState(false);
  const [cfg, setCfg] = useState<JitConfig>(DEFAULT_JIT_CONFIG);
  const [saved, setSaved] = useState<JitConfig>(DEFAULT_JIT_CONFIG);
  const [services, setServices] = useState<JitServiceHint[]>([]);
  const [problems, setProblems] = useState<string[]>([]);
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [advanced, setAdvanced] = useState(false);
  const [saving, setSaving] = useState(false);
  const [activeBuildId, setActiveBuildId] = useState<string | null>(null);
  const [legacy, setLegacy] = useState<JitLegacyView | null>(null);
  const [legacyPick, setLegacyPick] = useState<Record<string, boolean>>({});
  const [legacyBusy, setLegacyBusy] = useState(false);
  const [cleaningCache, setCleaningCache] = useState(false);
  const [confirmCancel, setConfirmCancel] = useState(false);
  const [confirmForce, setConfirmForce] = useState(false);
  const [processes, setProcesses] = useState<JitProcessView | null>(null);
  const [processBusy, setProcessBusy] = useState(false);
  const [confirmStop, setConfirmStop] = useState<number | null>(null);
  const [starting, setStarting] = useState(false);
  const [serverBusy, setServerBusy] = useState(false);
  const [checkingServer, setCheckingServer] = useState(true);
  const deployClick = useRef(false);
  const [envFinding, setEnvFinding] = useState(false);
  const [envFindNote, setEnvFindNote] = useState<string | null>(null);
  // The settings are a place you visit, not the page you land on: folded once the project is set up, open until then.
  const [settingsOpen, setSettingsOpen] = useState(false);

  // What ShipRight already knows (offered instead of asked). All of it is optional: the card works without it.
  const [hints, setHints] = useState<JitHintsResponse | null>(null);
  const [stacks, setStacks] = useState<JitStacksResponse | null>(null);
  const [serviceHelp, setServiceHelp] = useState<ServiceHelp | null>(null);
  const prefillPending = useRef(false);
  const savedRef = useRef<JitConfig>(DEFAULT_JIT_CONFIG);

  const [releases, setReleases] = useState<JitReleases | null>(null);
  const [dependents, setDependents] = useState<JitDependents | null>(null);

  const [force, setForce] = useState(false);
  const [rebuildAll, setRebuildAll] = useState(false);
  const [commit, setCommit] = useState('');
  const [confirmTag, setConfirmTag] = useState<string | null>(null);
  const [confirmRestart, setConfirmRestart] = useState(false);
  const [pendingDeploy, setPendingDeploy] = useState<{ path: string; body: unknown } | null>(null);
  const [netCheck, setNetCheck] = useState<{ report: string; url: string | null; loading: boolean } | null>(null);
  const [duplicates, setDuplicates] = useState<EnvDuplicate[]>([]);
  const kindRef = useRef<'deploy' | 'restart'>('deploy');

  const [op, setOp] = useState<{ status: OpStatus; logs: string[]; message: string }>({ status: 'idle', logs: [], message: '' });
  const [steps, setSteps] = useState<string[]>([]);
  const [dryRun, setDryRun] = useState<JitDryRun | null>(null);
  const [dryRunning, setDryRunning] = useState(false);
  const [attempt, setAttempt] = useState<{ message: string; url: string | null } | null>(null);
  const [diagnosticsUrl, setDiagnosticsUrl] = useState<string | null>(null);
  const esRef = useRef<EventSource | null>(null);

  const base = `/api/jit/${projectId}`;
  const dirty = JSON.stringify(cfg) !== JSON.stringify(saved);
  const envWarnings = useMemo(() => envFileWarnings(cfg.envText), [cfg.envText]);

  useEffect(() => () => { esRef.current?.close(); }, []);

  const loadServer = useCallback(async () => {
    const [rel, dep] = await Promise.all([
      api.get<JitReleases>(`${base}/releases`).catch((e: { message?: string }) =>
        ({ phase: 'Unknown', currentTag: null, previousTag: null, needsAttention: false, attention: null, releases: [], error: e?.message ?? 'Could not load the releases.' } as JitReleases)),
      api.get<JitDependents>(`${base}/dependents`).catch(() => null),
    ]);
    setReleases(rel);
    setDependents(dep);
  }, [base]);

  const loadConfig = useCallback(async () => {
    const res = await api.get<JitConfigResponse>(`${base}/config`);
    const c = { ...DEFAULT_JIT_CONFIG, ...res.config, dependentChoices: res.config.dependentChoices ?? [] };
    setCfg(c);
    setSaved(c);
    setServices(res.services ?? []);
    setProblems(res.problems ?? []);
    setServiceHelp((res as { serviceHelp?: ServiceHelp | null }).serviceHelp ?? null);
    return c;
  }, [base]);

  // Containers on the server that this project's releases do not own. The ones whose ports the compose file needs are
  // ticked by default; the rest are a deliberate opt-in. Nothing is stopped until a deploy asks for it.
  const loadLegacy = useCallback(async () => {
    try {
      const view = await api.get<JitLegacyView>(`${base}/legacy`);
      setLegacy(view);
      let needed: number[] = [];
      if (saved.composeFile.trim()) {
        try {
          const audit = await api.post<ComposeAnalysis>('/api/git/compose', {
            url: saved.repoUrl, path: saved.composeFile, branch: saved.branch || undefined,
            credentialResourceId: saved.credentialResourceId || null,
          });
          needed = audit.ports.map(port => Number((port.published ?? '').split('/')[0]))
            .filter(port => Number.isInteger(port) && port > 0);
        } catch { /* the compose file cannot be read here: nothing is preselected */ }
      }
      const pick: Record<string, boolean> = {};
      for (const container of view.containers ?? [])
        pick[container.name] = container.publishedPorts.some(port => needed.includes(port));
      setLegacyPick(pick);
    } catch { setLegacy(null); }
  }, [base, saved.composeFile, saved.repoUrl, saved.branch, saved.credentialResourceId]);

  useEffect(() => {
    let cancelled = false;
    (async () => {
      try {
        const c = await loadConfig();
        if (!cancelled) setLoaded(true);
        if (c.enabled && !cancelled) await loadServer();
      } catch {
        // The server does not offer this (cloud mode, an older server): stay out of the way, silently.
        if (!cancelled) { setUnavailable(true); setLoaded(true); }
      }
    })();
    return () => { cancelled = true; };
  }, [loadConfig, loadServer]);

  savedRef.current = saved;

  useEffect(() => {
    if (!loaded) return;
    setSettingsOpen(!saved.enabled);
  }, [loaded, saved.enabled]);

  useEffect(() => {
    if (!loaded || unavailable || !saved.enabled) { setLegacy(null); return; }
    void loadLegacy();
  }, [loaded, unavailable, saved.enabled, loadLegacy]);

  /** One action: put back every legacy container a deploy stopped. */
  const startLegacy = async () => {
    setLegacyBusy(true);
    try {
      const r = await api.post<{ message: string }>(`${base}/legacy/start`, {});
      toast.success(r?.message ?? 'Legacy containers started.');
      await loadLegacy();
    } catch (e) {
      toast.error((e as { message?: string })?.message ?? 'Could not start them.');
    } finally { setLegacyBusy(false); }
  };

  /** Frees disk space on the server without touching anything that is running. */
  const cleanCache = async () => {
    setCleaningCache(true);
    try {
      const r = await api.post<{ message: string }>(`${base}/clean-cache`, {});
      toast.success(r?.message ?? 'Build cache cleared.');
    } catch (e) {
      toast.error((e as { message?: string })?.message ?? 'Could not clear the build cache.');
    } finally { setCleaningCache(false); }
  };

  /** Stops the deploy that is running; it finishes the current safe step and leaves the running release alone. */
  const cancelDeploy = async () => {
    setConfirmCancel(false);
    try {
      const r = await api.post<{ message: string }>(`${base}/cancel`, {});
      toast.success(r?.message ?? 'Cancelling the deploy.');
    } catch (e) {
      toast.error((e as { message?: string })?.message ?? 'Could not cancel the deploy.');
    }
  };

  /** Asks the server whether a build is still running, before the Deploy button can be pressed. */
  const checkServerIdle = useCallback(async () => {
    if (!saved.enabled) { setCheckingServer(false); setServerBusy(false); return; }
    setCheckingServer(true);
    try {
      const view = await api.get<JitProcessView>(`${base}/processes`);
      setProcesses(view);
      setServerBusy(view.processes.length > 0);
    } catch {
      // If the check cannot run, do not block the person: the server's preflight refuses a second build anyway.
      setServerBusy(false);
    } finally { setCheckingServer(false); }
  }, [base, saved.enabled]);

  useEffect(() => { void checkServerIdle(); }, [checkServerIdle]);

  /** Lists the Docker Compose / BuildKit processes on the server that belong to this project. */
  const loadProcesses = async () => {
    setProcessBusy(true);
    try {
      const view = await api.get<JitProcessView>(`${base}/processes`);
      setProcesses(view);
      setServerBusy(view.processes.length > 0);
      setConfirmStop(null);
    } catch (e) {
      setProcesses(null);
      toast.error((e as { message?: string })?.message ?? 'Could not read the server.');
    } finally { setProcessBusy(false); }
  };

  const stopProcess = async (pid: number) => {
    setConfirmStop(null);
    setProcessBusy(true);
    try {
      const r = await api.post<{ message: string }>(`${base}/processes/stop`, { pid });
      toast.success(r?.message ?? 'Process stopped.');
      await loadProcesses();
    } catch (e) {
      toast.error((e as { message?: string })?.message ?? 'Could not stop it.');
    } finally { setProcessBusy(false); }
  };

  // Only looked up once building on the server is switched on, so a project that is off is left completely alone.
  useEffect(() => {
    if (!loaded || unavailable || !cfg.enabled) return;
    let cancelled = false;
    api.get<JitHintsResponse>(`${base}/hints`)
      .then(h => { if (!cancelled) setHints(h); })
      .catch(() => { if (!cancelled) setHints(null); });
    return () => { cancelled = true; };
  }, [loaded, unavailable, cfg.enabled, base]);

  // Right after the person switches it on, fill the empty fields from what is known (as soon as it is known).
  useEffect(() => {
    if (!prefillPending.current || !hints) return;
    prefillPending.current = false;
    setCfg(c => ({ ...c, ...prefillPatch(c, savedRef.current, hints) }));
  }, [hints, cfg.enabled]);

  useEffect(() => {
    if (!loaded || unavailable || !saved.enabled) { setStacks(null); return; }
    let cancelled = false;
    api.get<JitStacksResponse>(`${base}/stacks`)
      .then(r => { if (!cancelled) setStacks(r); })
      .catch(() => { if (!cancelled) setStacks(null); });
    return () => { cancelled = true; };
  }, [loaded, unavailable, saved.enabled, saved.composeProject, base]);

  const toggleEnabled = (on: boolean) => {
    if (on && !cfg.enabled) prefillPending.current = true;
    set('enabled', on);
  };

  const pickAddress = (value: string) => {
    const picked = addressOptions(hints).find(o => o.value === value);
    setCfg(c => ({ ...c, repoUrl: value, credentialResourceId: isHttps(value) ? c.credentialResourceId : null, ...branchAfterPick(c, picked) }));
  };

  const set = <K extends keyof JitConfig>(key: K, value: JitConfig[K]) => setCfg(c => ({ ...c, [key]: value }));
  const num = (key: 'releasesToKeep' | 'stopGraceSeconds' | 'healthTimeoutSeconds' | 'settleSeconds' | 'minFreeDiskMb') =>
    (e: React.ChangeEvent<HTMLInputElement>) => set(key, e.target.value === '' ? Number.NaN : Number(e.target.value));

  const save = async () => {
    const found = validateJitConfig(cfg);
    setErrors(found);
    if (Object.keys(found).length > 0) return;
    setSaving(true);
    try {
      await api.put(`${base}/config`, cfg);
      toast.success(cfg.enabled ? 'Saved. This project can now be built on its server.' : 'Saved. Building on the server is off.');
      const c = await loadConfig();
      if (c.enabled) await loadServer(); else { setReleases(null); setDependents(null); }
    } catch (e) {
      toast.error((e as { message?: string })?.message ?? 'Could not save the settings.');
    } finally {
      setSaving(false);
    }
  };

  // Reads the chosen compose file again and lists the names it expects, so a hand-edited file can be caught up without
  // retyping anything. Only missing names are appended; a value already typed here is never replaced.
  const findEnvNames = async () => {
    const path = cfg.composeFile.trim();
    if (!path || envFinding) return;
    setEnvFinding(true);
    setEnvFindNote(null);
    try {
      const audit = await api.post<ComposeAnalysis>('/api/git/compose', {
        url: cfg.repoUrl.trim(),
        path,
        branch: cfg.branch.trim() || undefined,
        credentialResourceId: cfg.credentialResourceId || null,
      });
      if (!audit.ok) {
        setEnvFindNote('That compose file could not be read, so no names were added. Check it, then try again.');
        return;
      }
      const before = Object.keys(parseEnv(cfg.envText)).length;
      const next = mergeEnvText(cfg.envText, audit);
      const added = Object.keys(parseEnv(next)).length - before;
      if (added === 0) {
        setEnvFindNote(`Every name in ${audit.path} is already listed here.`);
        return;
      }
      set('envText', next);
      setEnvFindNote(
        `Added ${added} name${added === 1 ? '' : 's'} from ${audit.path}. Fill in their values, then save.`);
    } catch (e) {
      setEnvFindNote((e as { message?: string })?.message ?? 'ShipRight could not read that compose file.');
    } finally {
      setEnvFinding(false);
    }
  };

  // ── running an operation and watching it live ──────────────────────────────

  const stream = (buildId: string) => {
    esRef.current?.close();
    setActiveBuildId(buildId);
    const es = new EventSource(sseUrl(`/api/builds/${buildId}/stream`));
    esRef.current = es;
    es.onmessage = (event) => {
      try {
        const { type, data } = JSON.parse(event.data) as { type: string; data: Record<string, string> };
        if (type === 'LogLine') {
          setOp(o => ({ ...o, logs: [...o.logs, data.line] }));
          const done = stepText(data.line);
          if (done) {
            setSteps(prev => [...prev, done]);
            toast.success(done, { id: 'jit-step' });   // one notification that always shows the latest finished step
          }
        } else if (type === 'DeployCompleted') {
          es.close();
          setActiveBuildId(null);
          const ok = data.status === 'Deployed';
          api.get<{ errorSummary?: string | null }>(`/api/builds/${buildId}`)
            .then(b => b?.errorSummary ?? null).catch(() => null)
            .then(summary => {
              const message = ok ? (kindRef.current === 'restart' ? 'Every service was restarted.' : 'Deployed successfully.') : (summary ?? 'It did not finish. See the log above.');
              setOp(o => ({ ...o, status: ok ? 'success' : 'error', message }));
              if (ok) toast.success(message, { id: 'jit-step' }); else toast.error(message, { id: 'jit-step' });
            });
          loadServer();
          void loadLegacy();
          deployClick.current = false;
          setStarting(false);
          void checkServerIdle();
        }
      } catch { /* ignore a malformed event */ }
    };
    es.onerror = () => {
      if (es.readyState === EventSource.CLOSED) {
        setOp(o => ({ ...o, status: 'error', message: 'Lost the live connection to the server. It may still be working: the server keeps the build locked, and this card lists the build and can stop it once it reports it.' }));
        void checkServerIdle();
      }
    };
  };

  /** The persisted log is the source of truth: a reload, a second tab or a flaky stream all end up here. */
  const applyLog = (text: string) => {
    const lines = text.split('\n').filter(line => line.trim().length > 0);
    setOp(o => ({ ...o, logs: lines }));
    const done = lines.map(stepText).filter((step): step is string => !!step);
    setSteps(done.filter((step, index) => done.indexOf(step) === index));
  };

  /** Reattach to a deploy that is already running, instead of showing an idle card that refuses the next click. */
  const resume = async (buildId: string) => {
    kindRef.current = 'deploy';
    setOp({ status: 'running', logs: [], message: '' });
    setSteps([]);
    try {
      const text = await api.getRaw(`/api/builds/${buildId}/log`);
      if (text.trim()) applyLog(text);
      const record = await api.get<{ status: string; errorSummary?: string | null }>(`/api/builds/${buildId}`);
      if (record.status !== 'Deploying') {
        const ok = record.status === 'Deployed';
        setOp(o => ({
          ...o, status: ok ? 'success' : 'error',
          message: ok ? 'Deployed successfully.' : (record.errorSummary ?? 'It did not finish. See the log above.'),
        }));
        setActiveBuildId(null);
        loadServer();
        return;
      }
    } catch { /* older server, or the log is not written yet: the stream still carries what happens next */ }
    stream(buildId);
  };

  const resumed = useRef(false);
  useEffect(() => {
    if (!loaded || unavailable || !saved.enabled || resumed.current) return;
    resumed.current = true;
    let cancelled = false;
    api.get<{ items: { id: string }[] }>(`/api/builds?projectId=${projectId}&status=Deploying&pageSize=1`)
      .then(r => { const active = r?.items?.[0]; if (active && !cancelled) void resume(active.id); })
      .catch(() => { /* no build list on an older server: nothing to reattach to */ });
    return () => { cancelled = true; };
  }, [loaded, unavailable, saved.enabled, projectId]);

  // Every few seconds, replace the live lines with the persisted ones: a dropped stream or a reload cannot lose the log.
  useEffect(() => {
    if (op.status !== 'running' || !activeBuildId) return;
    let cancelled = false;
    const timer = setInterval(() => {
      api.getRaw(`/api/builds/${activeBuildId}/log`)
        .then(text => { if (!cancelled && text.trim()) applyLog(text); })
        .catch(() => { /* the stream is still the primary path */ });
    }, 3000);
    return () => { cancelled = true; clearInterval(timer); };
  }, [op.status, activeBuildId]);

  const start = async (path: string, body: unknown) => {
    if (!deployClick.current) { deployClick.current = true; setStarting(true); }
    esRef.current?.close();
    setConfirmTag(null);
    setConfirmRestart(false);
    kindRef.current = path.endsWith('/restart-all') ? 'restart' : 'deploy';
    setOp({ status: 'running', logs: [], message: '' });
    setSteps([]);
    setDryRun(null);
    setAttempt(null);
    setDiagnosticsUrl(null);
    try {
      const res = await api.post<{ buildId: string; diagnosticsUrl?: string | null }>(path, body);
      setDiagnosticsUrl(res.diagnosticsUrl ?? null);
      stream(res.buildId);
      setStarting(false);
    } catch (e) {
      const err = e as { message?: string; diagnosticsUrl?: string | null };
      const message = err?.message ?? 'Could not start.';
      setOp({ status: 'idle', logs: [], message: '' });
      setAttempt({ message, url: err?.diagnosticsUrl ?? null });
      if (err?.diagnosticsUrl) setDiagnosticsUrl(err.diagnosticsUrl);
      toast.error(message);
      deployClick.current = false;
      setStarting(false);
    }
  };

  /** Drops a deploy whose task is unreachable, then recovers. Confirmed first: it can interrupt a live task. */
  const forceRecover = () => {
    setConfirmForce(false);
    start(`${base}/recover`, { force: true });
  };

  /** Asks the server what it would do, without it doing any of it. Nothing on the target is written. */
  const runDryRun = async () => {
    esRef.current?.close();
    setConfirmTag(null);
    setConfirmRestart(false);
    setOp({ status: 'idle', logs: [], message: '' });
    setSteps([]);
    setDryRun(null);
    setAttempt(null);
    setDiagnosticsUrl(null);
    setDryRunning(true);
    try {
      const res = await api.post<JitDryRun>(`${base}/dry-run`, {
        force, commit: commit.trim() || null, allowWithoutRollback: false, rebuildAll,
      });
      setDryRun(res);
      setDiagnosticsUrl(res.diagnosticsUrl ?? null);
    } catch (e) {
      const err = e as { message?: string; diagnosticsUrl?: string | null };
      const message = err?.message ?? 'Could not run the dry run.';
      setAttempt({ message, url: err?.diagnosticsUrl ?? null });
      if (err?.diagnosticsUrl) setDiagnosticsUrl(err.diagnosticsUrl);
      toast.error(message);
    } finally {
      setDryRunning(false);
    }
  };

  // A deploy first asks the server which variables are set on both sides. An older server (or one where the check
  // fails) simply carries on as before, so this never blocks a deploy that used to work.
  const checkNetwork = async () => {
    setNetCheck({ report: '', url: null, loading: true });
    try {
      const report = await api.getRaw(`/api/jit/${projectId}/network-check`);
      const url = report.match(/https:\/\/\S+/)?.[0]?.replace(/[.,);]+$/, '') ?? null;
      setNetCheck({ report, url, loading: false });
    } catch (e) {
      setNetCheck({ report: (e as Error).message || 'Could not check the network.', url: null, loading: false });
    }
  };

  const askDeploy = async (path: string, body: unknown) => {
    if (deployClick.current) return;
    deployClick.current = true;
    setStarting(true);
    try {
      const found = await api.get<EnvDuplicatesResponse>(`${base}/env-duplicates`);
      if (!found.skipped && found.duplicates.length > 0) {
        setDuplicates(found.duplicates);
        setPendingDeploy({ path, body });
        return;
      }
    } catch { /* check unavailable: deploy exactly as before */ }
    start(path, body);
  };

  const resolveDuplicates = async (choice: DuplicateChoice) => {
    const pending = pendingDeploy;
    if (!pending) return;
    if (choice !== 'none') {
      try {
        await api.post(`${base}/env-duplicates/remove`, { removeFrom: choice, names: duplicates.map(d => d.name) });
        if (choice === 'project') await loadConfig();
        else await api.get<JitHintsResponse>(`${base}/hints`).then(setHints).catch(() => undefined);
      } catch (e) {
        toast.error((e as { message?: string })?.message ?? 'Could not remove those variables.');
        return;
      }
    }
    setDuplicates([]);
    setPendingDeploy(null);
    start(pending.path, pending.body);
  };

  const logLines = useMemo(() => op.logs.map((text, id) => ({ id, text })), [op.logs]);
  const running = op.status === 'running';
  const legacyNames = Object.entries(legacyPick).filter(([, on]) => on).map(([name]) => name);
  const needsAttention = releases?.needsAttention === true;
  const canDeploy = saved.enabled && !dirty && !running && !dryRunning && !needsAttention
    && !starting && !serverBusy && !checkingServer;
  const canRestart = saved.enabled && !running && !dryRunning && !needsAttention && !!releases?.currentTag;
  const canDryRun = saved.enabled && !dirty && !running && !dryRunning;
  const effectiveRestart = (service: string, dependent: string, fallback: boolean) =>
    cfg.dependentChoices.find(c => c.service === service && c.dependent === dependent)?.restart ?? fallback;

  if (!loaded || unavailable) return null;

  const ownServices = services.length > 0 && cfg.composeServices.length === 0;
  const stackWarnings = stacks?.warnings ?? [];
  const repoReady = !!saved.repoUrl.trim() && !!saved.branch.trim();
  const composeReady = !!saved.composeFile.trim();
  const guideStep = !repoReady ? 1 : !composeReady ? 2 : saved.enabled ? 3 : 2;
  const guideHint = !repoReady
    ? 'Start with the repository address and branch under Deploy settings.'
    : !composeReady
      ? 'Choose the compose file under Deploy settings, or let ShipRight use the one it found.'
      : !saved.enabled
        ? 'Turn on “Build on the server” under Deploy settings to finish setup.'
        : needsAttention
          ? 'A previous deploy needs attention: use Recover.'
          : serverBusy
            ? 'A build is still running on the server.'
            : dirty
              ? 'Save your changes before deploying.'
              : 'Ready. Press Deploy to ship the latest commit.';

  // The running builds, as a list: shown in the blocker above Deploy (the reason it is off) and, when the server is
  // idle, under "Show server activity" in advanced settings. One renderer, so the Stop button and its two clicks are
  // the same in both places.
  const processList = processes && !processes.error && (
    <div className={styles.mt10}>
      {processes.processes.length === 0 ? (
        <p className={styles.muted}>No build processes for this project are running on the server.</p>
      ) : (
        <>
          {!serverBusy && (
            <p className={styles.muted}>
              A build that no deploy owns is an orphan: stopping it ends that build only. Running services are not touched.
            </p>
          )}
          <ul className={styles.list}>
            {processes.processes.map(process => (
              <li key={process.pid} className={styles.legacyRow}>
                <span>
                  PID {process.pid} · {Math.max(1, Math.round(process.ageSeconds / 60))} min
                  {process.orphan && <span className={styles.legacyPorts}> · orphan</span>}
                  {' · '}
                  <span className={styles.legacyPorts} title={process.command}>
                    {process.command.length > 110 ? `${process.command.slice(0, 110)}…` : process.command}
                  </span>
                </span>
                {confirmStop === process.pid ? (
                  <span>
                    <ZestButton onClick={() => stopProcess(process.pid)} disabled={processBusy}
                      zest={{ ...NOBUSY, buttonStyle: 'outline', visualOptions: { size: 'sm', variant: 'danger' } }}>
                      Stop it
                    </ZestButton>{' '}
                    <ZestButton onClick={() => setConfirmStop(null)}
                      zest={{ ...NOBUSY, buttonStyle: 'text', visualOptions: { size: 'sm' } }}>Keep it</ZestButton>
                  </span>
                ) : (
                  <ZestButton onClick={() => setConfirmStop(process.pid)} disabled={processBusy}
                    zest={{ ...NOBUSY, buttonStyle: 'text', visualOptions: { size: 'sm', variant: 'danger' } }}>
                    Stop
                  </ZestButton>
                )}
              </li>
            ))}
          </ul>
        </>
      )}
    </div>
  );

  // The setup form comes last: what a person needs at the top is where they are and what to do next. It is still
  // opened for them when the project is not set up yet, so the first screen is the form they have to fill in.
  const settingsPanel = (
      <details
        className={styles.settings}
        open={settingsOpen}
        onToggle={e => setSettingsOpen((e.currentTarget as HTMLDetailsElement).open)}
      >
        <summary className={styles.settingsSummary}>
          <span className={styles.settingsTitle}>Deploy settings</span>
          <span className={styles.settingsLine}>
            {saved.enabled
              ? [repoLabel(cfg.repoUrl), cfg.branch, cfg.composeFile].filter(Boolean).join(' · ')
              : 'Not set up yet'}
          </span>
          {dirty && <span className={styles.settingsDirty}>Unsaved changes</span>}
          <span className={styles.settingsEdit}>{settingsOpen ? 'Hide' : 'Change'}</span>
        </summary>

        <div className={styles.settingsBody}>
      <label className={styles.toggle}>
        <input
          type="checkbox"
          aria-label="Build on the server instead of pushing to a registry"
          checked={cfg.enabled}
          onChange={e => toggleEnabled(e.target.checked)}
          className={styles.checkbox}
        />
        <span>Build on the server instead of pushing to a registry</span>
      </label>

      {cfg.enabled && (
        <>
          <EnvDivergenceWarning base={base} />
          <Field id="jit-image-source" label="Who builds the images?"
            tip={'ShipRight on the server builds each service from your Dockerfiles. My pipeline pulls images a CI pipeline already pushed to a registry; the pulled image is pinned by digest for rollback.'}>
            <>
              <select id="jit-image-source" className={styles.input} value={cfg.imageSource}
                onChange={e => setCfg(c => ({ ...c, imageSource: e.target.value as JitConfig['imageSource'] }))}>
                <option value="BuildOnServer">ShipRight, on the server</option>
                <option value="Registry">My pipeline (pull from a registry)</option>
              </select>
              {cfg.imageSource === 'Registry' && (
                <input aria-label="Image tag to pull" className={styles.input} value={cfg.registryTag}
                  placeholder="latest" onChange={e => set('registryTag', e.target.value)} />
              )}
              {errors.registryTag && <span className={styles.err}>{errors.registryTag}</span>}
            </>
          </Field>
          <Field id="jit-repo" label="Git address" error={errors.repoUrl}
            tip={'The address the server uses to download your code.\nOn GitHub: open your repository, click the green Code button, choose SSH and copy the address.\nThe server needs permission to read it (a deploy key).'}>
            <>
              {addressOptions(hints).length > 0 && (
                <select aria-label="Addresses ShipRight already knows" className={styles.input} value="" onChange={e => { if (e.target.value) pickAddress(e.target.value); }}>
                  <option value="">Pick an address ShipRight already knows…</option>
                  {addressOptions(hints).map(o => <option key={o.value} value={o.value}>{o.label}</option>)}
                </select>
              )}
              <input id="jit-repo" className={styles.input} value={cfg.repoUrl} placeholder="git@github.com:you/your-app.git"
                onChange={e => { const v = e.target.value; setCfg(c => ({ ...c, repoUrl: v, credentialResourceId: isHttps(v) ? c.credentialResourceId : null })); }} />
              {addressWarning(cfg.repoUrl) && <span className={styles.err}>{addressWarning(cfg.repoUrl)}</span>}
              {hints?.notes.map(n => <span key={n} className={styles.muted}>{n}</span>)}
            </>
          </Field>

          <Field id="jit-branch" label="Branch" error={errors.branch}
            tip={'Which branch to deploy. Whatever is newest on this branch when you press Deploy is what goes live. Usually master or main.'}>
            <input id="jit-branch" className={styles.input} value={cfg.branch} onChange={e => set('branch', e.target.value)} />
          </Field>

          <JitCredentialPicker base={base} repoUrl={cfg.repoUrl} value={cfg.credentialResourceId}
            onChange={id => setCfg(c => ({ ...c, credentialResourceId: id, useDeployKey: id ? false : c.useDeployKey }))} />
          <JitGitAccess base={base} repoUrl={cfg.repoUrl} useDeployKey={cfg.useDeployKey} credentialId={cfg.credentialResourceId}
            onUseDeployKey={on => setCfg(c => ({ ...c, useDeployKey: on, credentialResourceId: on ? null : c.credentialResourceId }))} />

          <Field id="jit-compose" label="Compose file in your repository" tipLabel="Compose file in your repository" error={errors.composeFile}
            tip={'Pick your docker-compose file. ShipRight finds the services in it and the Dockerfile of each, and adds the build instructions and the image tags itself: your compose file needs no changes.'}>
            <>
              <input id="jit-compose" className={styles.input} value={cfg.composeFile} placeholder="Use Browse to choose your compose file" readOnly />
              <JitComposeServices base={base} needsServices={serviceHelp !== null || cfg.composeServices.length > 0} current={cfg.composeServices} help={serviceHelp}
                onApply={(file, picked) => setCfg(c => ({ ...c, composeFile: file, ...(picked ? { composeServices: picked } : {}) }))}
                onClear={() => set('composeServices', [])}
                onUpdate={(name, patch) => setCfg(c => ({ ...c, composeServices: c.composeServices.map(s => (s.name === name ? { ...s, ...patch } : s)) }))} />
              {errors.composeServices && <span className={styles.err}>{errors.composeServices}</span>}
            </>
          </Field>

          {stackWarnings.length > 0 && (
            <div className={styles.mt10}>
              {stackWarnings.map(w => <p key={w} className={`${styles.muted} ${styles.warn}`}>{w}</p>)}
              {stacks?.suggestedName && cfg.composeProject !== stacks.suggestedName && (
                <ZestButton onClick={() => set('composeProject', stacks.suggestedName!)} zest={{ ...NOBUSY, semanticType: 'edit', buttonStyle: 'outline' }}>Take over &apos;{stacks.suggestedName}&apos;</ZestButton>
              )}
            </div>
          )}

          {ownServices && (
            <div className={styles.mt14}>
              <strong>What your compose file needs</strong>
              {cfg.imageSource === 'Registry' ? (
                <p className={styles.muted}>
                  For every service ShipRight deploys, your docker-compose.yml must read its image from the tag variable
                  so ShipRight can pull the image and pin it by digest. A build: section is ignored in this mode.
                </p>
              ) : (
                <p className={styles.muted}>
                  For every service ShipRight builds, your docker-compose.yml needs a build: section and exactly this image: line,
                  so each release gets its own tag and can be rolled back.
                </p>
              )}
              <ul className={styles.list}>
                {services.map(s => (
                  <li key={s.name} className={styles.item}>
                    <span>{s.name}:</span>
                    <code>{s.composeImageLine}</code>
                    <ZestButton aria-label={`Copy the image line for ${s.name}`}
                      onClick={() => navigator.clipboard.writeText(`image: ${s.composeImageLine}`)}
                      zest={{ ...NOBUSY, semanticType: 'copy', buttonStyle: 'outline', visualOptions: { size: 'sm' } }}>Copy</ZestButton>
                  </li>
                ))}
              </ul>
            </div>
          )}

          <Field id="jit-envtext" label="Variables for compose (optional)" tipLabel="Variables for compose" error={errors.envText}
            tip={'The private settings your compose file reads, such as passwords and keys, written one per line as NAME=value. ShipRight writes them to a protected file on the server before every deploy.\n\nThe settings of the server this project deploys to already supply their own variables. Anything you write here replaces the server\'s value of the same name, and the rest of the server\'s variables still apply.\n\nWhere to get them: your repository usually has a .env.example listing every setting. Never share these values.'}>
            <>
              <textarea id="jit-envtext" className={styles.textarea} rows={6} spellCheck={false}
                placeholder={'NAME=value\nANOTHER=value'} value={cfg.envText} onChange={e => set('envText', e.target.value)} />
              <span className={styles.muted}>
                {cfg.envFile.trim() !== ''
                  ? 'Not used because an env file on the server is named under advanced settings.'
                  : describeEnv(envSummary(hints?.envFile, cfg.envText))}
              </span>
              {cfg.envFile.trim() === '' && envKeys(hints?.envFile).length > 0 && (
                <span className={styles.muted}>From the server settings: {envKeys(hints?.envFile).join(', ')}</span>
              )}
              {cfg.composeFile.trim() !== '' && (
                <div className={styles.mt10}>
                  <div className={styles.actions}>
                    <ZestButton onClick={findEnvNames} disabled={envFinding}
                      zest={{ ...NOBUSY, semanticType: 'refresh', buttonStyle: 'outline', visualOptions: { size: 'sm' } }}>
                      {envFinding ? 'Reading the compose file…' : 'Add names from the compose file'}
                    </ZestButton>
                  </div>
                  {envFindNote && <span className={styles.muted} role="status">{envFindNote}</span>}
                </div>
              )}
              {cfg.envFile.trim() === '' && envWarnings.length > 0 && (
                <div className={styles.envWarn} role="status">
                  <strong>Check these values — a character may be read as something else:</strong>
                  <ul>{envWarnings.map((w, i) => <li key={i}>{w.message}</li>)}</ul>
                </div>
              )}
            </>
          </Field>

          <div className={styles.mt12}>
            <ZestButton onClick={() => setAdvanced(a => !a)} zest={{ ...NOBUSY, semanticType: 'settings', buttonStyle: 'text' }}>
              {advanced ? 'Hide advanced settings' : 'Show advanced settings'}
            </ZestButton>
          </div>
          {advanced && (
            <div>
              <Field id="jit-env" label="Env file on the server (optional)" tipLabel="Env file on the server" error={errors.envFile}
                tip={'Only if you keep and manage an env file on the server yourself (and not in git): give its full path, for example /home/ubuntu/shop/.env. ShipRight uses that file exactly as it is and does not create or change it. The variables above are then not used. Leave empty to let ShipRight write the file for you.'}>
                <input id="jit-env" className={styles.input} value={cfg.envFile} onChange={e => set('envFile', e.target.value)} />
              </Field>
              <Field id="jit-project" label="Compose project name (optional)" tipLabel="Compose project name" error={errors.composeProject}
                tip={'The name docker uses to group this app\'s containers. Leave it empty and one is made from your project name. Only change it to match an app that is already running under a different name.'}>
                <input id="jit-project" className={styles.input} value={cfg.composeProject} placeholder={hints?.composeProject}
                  onChange={e => set('composeProject', e.target.value)} />
              </Field>
              <Field id="jit-keep" label="Releases to keep" error={errors.releasesToKeep}
                tip={'How many past releases stay on the server so you can go back to them. Never fewer than 2. Each one uses disk space.'}>
                <input id="jit-keep" type="number" className={styles.input} value={Number.isNaN(cfg.releasesToKeep) ? '' : cfg.releasesToKeep} onChange={num('releasesToKeep')} />
              </Field>
              <Field id="jit-grace" label="Stop grace period (seconds)" tipLabel="Stop grace period" error={errors.stopGraceSeconds}
                tip={'How long a running service gets to finish what it is doing when it is told to stop, before it is forced to. Raise it if your app needs longer to shut down cleanly.'}>
                <input id="jit-grace" type="number" className={styles.input} value={Number.isNaN(cfg.stopGraceSeconds) ? '' : cfg.stopGraceSeconds} onChange={num('stopGraceSeconds')} />
              </Field>
              <Field id="jit-health" label="Health check timeout (seconds)" tipLabel="Health check timeout" error={errors.healthTimeoutSeconds}
                tip={'How long a new service has to report that it is healthy before the deploy is judged a failure and rolled back. Raise it for apps that start slowly.'}>
                <input id="jit-health" type="number" className={styles.input} value={Number.isNaN(cfg.healthTimeoutSeconds) ? '' : cfg.healthTimeoutSeconds} onChange={num('healthTimeoutSeconds')} />
              </Field>
              <Field id="jit-settle" label="Settle time (seconds)" tipLabel="Settle time" error={errors.settleSeconds}
                tip={'For a service with no health check: how long it must stay up, without restarting, to count as healthy.'}>
                <input id="jit-settle" type="number" className={styles.input} value={Number.isNaN(cfg.settleSeconds) ? '' : cfg.settleSeconds} onChange={num('settleSeconds')} />
              </Field>
              <Field id="jit-disk" label="Minimum free disk space (MB)" tipLabel="Minimum free disk space" error={errors.minFreeDiskMb}
                tip={'A deploy refuses to start if the server has less free space than this, because building images needs room.'}>
                <input id="jit-disk" type="number" className={styles.input} value={Number.isNaN(cfg.minFreeDiskMb) ? '' : cfg.minFreeDiskMb} onChange={num('minFreeDiskMb')} />
              </Field>
              <Field id="jit-nice" label="Build priority (0-19, optional)" tipLabel="Build priority" error={errors.buildNice}
                tip={'Higher numbers make the build politer to the services that are running while it builds. Leave empty for normal priority.'}>
                <input id="jit-nice" type="number" className={styles.input} value={cfg.buildNice ?? ''}
                  onChange={e => set('buildNice', e.target.value === '' ? null : Number(e.target.value))} />
              </Field>

              {dependents && dependents.pairs.length > 0 && (
                <div className={styles.mt14}>
                  <strong>When a service is rebuilt, which others restart with it?</strong>
                  {dependents.pairs.map(p => (
                    <label key={`${p.service}>${p.dependent}`} className={styles.check}>
                      <input type="checkbox"
                        aria-label={`Restart ${p.dependent} when ${p.service} is replaced`}
                        checked={effectiveRestart(p.service, p.dependent, p.restart)}
                        onChange={e => set('dependentChoices', setDependentChoice(cfg.dependentChoices, p.service, p.dependent, e.target.checked))}
                        className={styles.checkbox} />
                      <span>Restart <b>{p.dependent}</b> when <b>{p.service}</b> is replaced</span>
                    </label>
                  ))}
                </div>
              )}

              <div className={styles.options}>
                <label className={styles.inline}>
                  <input type="checkbox" aria-label="Deploy even if nothing has changed" checked={force} onChange={e => setForce(e.target.checked)} />
                  <span>Deploy even if nothing has changed</span>
                </label>
                <label className={styles.inline}>
                  <input type="checkbox" aria-label="Rebuild every image, even if its files have not changed" checked={rebuildAll} onChange={e => setRebuildAll(e.target.checked)} />
                  <span>Rebuild every image, even if its files have not changed</span>
                  <HoverTip label="Rebuild every image">
                    {'ShipRight works out which images have exactly the same inputs as the running release. For now it only reports this in the log and still builds everything; once reuse is switched on, an unchanged image is reused instead of rebuilt. Tick this to build every image anyway, for example to pick up a base image security update.'}
                  </HoverTip>
                </label>
                <label className={styles.inline}>
                  <span>Deploy this exact commit (optional)</span>
                  <input aria-label="Deploy this exact commit (optional)" className={`${styles.input} ${styles.narrow}`} value={commit}
                    placeholder="ab8b4a9" onChange={e => setCommit(e.target.value)} />
                </label>
              </div>

              <div className={styles.mt14}>
                <ZestButton onClick={cleanCache} disabled={cleaningCache}
                  zest={{ ...NOBUSY, buttonStyle: 'text', visualOptions: { size: 'sm' } }}>
                  {cleaningCache ? 'Cleaning…' : 'Clean build cache'}
                </ZestButton>
                <span className={styles.muted}>
                  {' '}Frees disk space on the server by clearing the Docker build cache. Images and running services are not touched.
                </span>
              </div>

              <div className={styles.mt14}>
                <ZestButton onClick={loadProcesses} disabled={processBusy}
                  zest={{ ...NOBUSY, buttonStyle: 'text', visualOptions: { size: 'sm' } }}>
                  {processBusy ? 'Reading…' : 'Show server activity'}
                </ZestButton>
                {!serverBusy && processList}
                {processes?.error && <p className={styles.bad}>{processes.error}</p>}
              </div>
            </div>
          )}
        </>
      )}

          <div className={styles.saveRow}>
            <ZestButton disabled={saving} onClick={save} zest={{ ...NOBUSY, semanticType: 'save' }}>Save settings</ZestButton>
            {dirty && <span className={styles.muted}>You have unsaved changes.</span>}
          </div>
        </div>
      </details>
  );

  return (
    <div className={styles.card}>
      <div className={styles.guide} aria-label="Deploy setup">
        {['Repository', 'Compose file', 'Deploy'].map((label, index) => (
          <span key={label}
            className={`${styles.guideStep} ${index + 1 < guideStep ? styles.guideDone : ''} ${index + 1 === guideStep ? styles.guideNow : ''}`}>
            {index + 1 < guideStep ? '✓ ' : ''}{label}
          </span>
        ))}
      </div>
      <p className={styles.guideHint}>{guideHint}</p>
      {!saved.enabled && (
        <div className={styles.mt10}>
          <ZestButton onClick={() => setSettingsOpen(true)}
            zest={{ ...NOBUSY, buttonStyle: 'outline', visualOptions: { size: 'sm' } }}>Open setup</ZestButton>
        </div>
      )}

      {problems.length > 0 && (
        <ul className={styles.warnings}>
          {problems.map(p => <li key={p}>{p}</li>)}
        </ul>
      )}

      {saved.enabled && (
        <div className={styles.section}>
          {releases && !releases.error && phaseSummary(releases.phase).tone !== 'ok' && (
            <p className={`${styles.phase} ${styles[phaseSummary(releases.phase).tone]}`}>
              Server status: {phaseSummary(releases.phase).label}
            </p>
          )}

          {needsAttention && (
            <div className={styles.confirmBad}>
              <div>
                {releases?.attention}
                {confirmForce && (
                  <span>
                    {' '}Force recover drops a deploy that is still running. Use it only when Recover says a deploy is busy.
                  </span>
                )}
              </div>
              <ZestButton disabled={running} onClick={() => start(`${base}/recover`, {})}
                zest={{ ...NOBUSY, semanticType: 'undo', buttonStyle: 'outline' }}>Recover</ZestButton>
              {confirmForce ? (
                <>
                  <ZestButton onClick={forceRecover}
                    zest={{ ...NOBUSY, semanticType: 'undo', buttonStyle: 'outline', visualOptions: { variant: 'danger' } }}>
                    Yes, force recover
                  </ZestButton>
                  <ZestButton onClick={() => setConfirmForce(false)}
                    zest={{ ...NOBUSY, buttonStyle: 'text' }}>Cancel</ZestButton>
                </>
              ) : (
                <ZestButton onClick={() => setConfirmForce(true)}
                  zest={{ ...NOBUSY, buttonStyle: 'text', visualOptions: { size: 'sm' } }}>Force recover</ZestButton>
              )}
            </div>
          )}

          {legacy && legacy.containers.length > 0 && (
            <div className={styles.mt14}>
              <strong>Running on this server outside this project</strong>
              <p className={styles.muted}>
                Ticked ones are stopped only after every image is built, just before this release starts, so the old
                deployment cannot hold their ports. If anything after that fails, they are started again.
              </p>
              <ul className={styles.list}>
                {legacy.containers.map(container => (
                  <li key={container.name} className={styles.legacyRow}>
                    <label>
                      <input type="checkbox" checked={!!legacyPick[container.name]}
                        onChange={e => setLegacyPick(pick => ({ ...pick, [container.name]: e.target.checked }))} />
                      {' '}{container.name}
                      <span className={styles.legacyPorts}>
                        {' '}· {container.image}
                        {container.publishedPorts.length > 0 ? ` · port ${container.publishedPorts.join(', ')}` : ''}
                      </span>
                    </label>
                  </li>
                ))}
              </ul>
              <div className={styles.actions}>
                <ZestButton onClick={() => setLegacyPick(Object.fromEntries(legacy.containers.map(c => [c.name, true])))}
                  zest={{ ...NOBUSY, buttonStyle: 'outline', visualOptions: { size: 'sm' } }}>Select all</ZestButton>
                <ZestButton onClick={() => setLegacyPick({})}
                  zest={{ ...NOBUSY, buttonStyle: 'text', visualOptions: { size: 'sm' } }}>Select none</ZestButton>
              </div>
            </div>
          )}

          {legacy && legacy.stopped.length > 0 && (
            <div className={styles.mt12}>
              <p className={styles.muted}>
                ShipRight stopped these for the current release:{' '}
                {legacy.stopped.map(item => item.name).join(', ')}. They still exist and can be started again.
              </p>
              <ZestButton onClick={startLegacy} disabled={legacyBusy}
                zest={{ ...NOBUSY, semanticType: 'refresh', buttonStyle: 'outline', visualOptions: { size: 'sm' } }}>
                {legacyBusy ? 'Starting…' : 'Turn legacy back on'}
              </ZestButton>
            </div>
          )}

          <div className={styles.actions}>
            <ZestButton
              disabled={!canDeploy}
              onClick={() => askDeploy(`${base}/deploy`, { force, commit: commit.trim() || null, allowWithoutRollback: false, rebuildAll, legacyToStop: legacyNames })}
              zest={{
                ...NOBUSY,
                semanticType: 'send',
                dropdownAriaLabel: 'More deploy actions',
                dropdownOptions: [
                  {
                    key: 'dry-run',
                    label: 'Dry run',
                    disabled: !canDryRun,
                    busyOptions: { handleInternally: false },
                    onClick: runDryRun,
                  },
                  {
                    key: 'restart-all',
                    label: 'Restart all services',
                    disabled: !canRestart,
                    busyOptions: { handleInternally: false },
                    onClick: () => { setConfirmTag(null); setConfirmRestart(true); },
                  },
                ],
              }}
            >
              Deploy now
            </ZestButton>
            {dirty && <span className={styles.muted}>Save your settings before deploying.</span>}
            {checkingServer && <span className={styles.muted}>Checking the server for a build that is still running…</span>}
            {dryRunning && <span className={styles.muted}>Checking what a deploy would do. Nothing on the server is being changed.</span>}
          </div>

          {!checkingServer && serverBusy && (
            <div className={styles.busy} role="status" aria-label="Build running on the server">
              <p className={styles.busyTitle}>
                A build is still running on the server
                {processes?.processes.length ? ` (PID ${processes.processes.map(process => process.pid).join(', ')})` : ''}.
              </p>
              <p className={styles.muted}>
                Deploying now would start a second build on the same server, so Deploy waits until it ends.
                {processes && !processes.error
                  ? ' Stop it below to deploy now. Running services are not touched.'
                  : ' Show what is running below to see it and stop it.'}
              </p>
              {processList}
              {(!processes || processes.error) && (
                <div className={styles.mt10}>
                  <ZestButton onClick={loadProcesses} disabled={processBusy}
                    zest={{ ...NOBUSY, buttonStyle: 'outline', visualOptions: { size: 'sm' } }}>
                    {processBusy ? 'Reading…' : 'Show what is running'}
                  </ZestButton>
                  {processes?.error && <p className={styles.bad}>{processes.error}</p>}
                </div>
              )}
            </div>
          )}

          <div className={styles.mt10}>
            <ZestButton onClick={checkNetwork} disabled={netCheck?.loading}
              zest={{ ...NOBUSY, buttonStyle: 'outline', visualOptions: { size: 'sm' } }}>
              {netCheck?.loading ? 'Checking network…' : 'Check network'}
            </ZestButton>
            <span className={styles.muted}>
              {' '}DNS, TCP 22, SSH banner, sshd limits, TIME_WAIT and Tailscale. Nothing is changed.
            </span>
          </div>

          {netCheck && (
            <div className={styles.plan}>
              {netCheck.url && (
                <p>
                  <a className={styles.diagnosticLink} href={netCheck.url} target="_blank" rel="noreferrer">
                    Approve Tailscale SSH in the browser
                  </a>
                  {' '}— then press Check network again before deploying.
                </p>
              )}
              <pre className={styles.networkReport}>{netCheck.report}</pre>
              <ZestButton onClick={() => setNetCheck(null)} zest={{ ...NOBUSY, buttonStyle: 'text', semanticType: 'close' }}>
                Hide
              </ZestButton>
            </div>
          )}

          {attempt && (
            <div className={styles.confirmBad} role="alert">
              <div>{attempt.message}</div>
              {attempt.url && !dryRun && (
                <p className={styles.mt8}>
                  <a className={styles.diagnosticLink} href={diagnosticsViewHref(attempt.url)} target="_blank" rel="noreferrer">View diagnostics</a>
                  {' · '}
                  <a className={styles.diagnosticLink} href={diagnosticsHref(attempt.url)} download>Download</a>
                </p>
              )}
            </div>
          )}

          {dryRun && (
            <div className={styles.plan} role="region" aria-label="Dry run plan">
              <strong>{dryRun.ok ? 'Dry run: this deploy can start' : 'Dry run: this deploy would not start'}</strong>
              <p className={styles.muted}>
                Nothing on the server was changed.{' '}
                {dryRun.targetChecked ? 'The server was read with read-only commands only.' : 'The server was not contacted.'}
              </p>
              {dryRun.guardSummary && <p className={styles.muted}>{dryRun.guardSummary}</p>}
              {dryRun.error && <p role="alert" className={`${styles.message} ${styles.bad}`}>{dryRun.error}</p>}
              <div className={styles.planFacts}>
                {dryRun.commit && <span>Commit <code>{shortSha(dryRun.commit)}</code></span>}
                {dryRun.tag && <span>Release <b>{dryRun.tag}</b></span>}
                {dryRun.services.length > 0 && <span>Services {dryRun.services.join(', ')}</span>}
                {dryRun.currentTag && <span>Running now {dryRun.currentTag}</span>}
              </div>
              {dryRun.warnings.length > 0 && (
                <ul className={styles.warnings}>
                  {dryRun.warnings.map((w, i) => <li key={i}>{w}</li>)}
                </ul>
              )}
              {dryRun.problems.length > 0 && (
                <ul className={`${styles.warnings} ${styles.bad}`}>
                  {dryRun.problems.map((p, i) => <li key={i}>{p}</li>)}
                </ul>
              )}
              {dryRun.commands.length > 0 && (
                <details className={styles.mt10}>
                  <summary>What a real deploy would run ({dryRun.commands.length} commands)</summary>
                  <ol className={styles.planCommands}>
                    {dryRun.commands.map((c, i) => (
                      <li key={i}><b>{c.step}</b><code>{c.command}</code></li>
                    ))}
                  </ol>
                </details>
              )}
              <div className={styles.planActions}>
                {dryRun.diagnosticsUrl && (
                  <>
                    <a className={styles.diagnosticLink} href={diagnosticsViewHref(dryRun.diagnosticsUrl)} target="_blank" rel="noreferrer">View diagnostics</a>
                    {' · '}
                    <a className={styles.diagnosticLink} href={diagnosticsHref(dryRun.diagnosticsUrl)} download>Download</a>
                  </>
                )}
                <ZestButton onClick={() => setDryRun(null)} zest={{ ...NOBUSY, semanticType: 'close', buttonStyle: 'text' }}>Hide</ZestButton>
              </div>
            </div>
          )}

          {op.status !== 'idle' && (
            <div className={styles.mt12}>
              {steps.length > 0 && (
                <ol aria-label="Progress" className={styles.steps}>
                  {steps.map((text, i) => <li key={i} className={styles.step}>{text}</li>)}
                </ol>
              )}
              <div role="log" aria-label="Deploy log" className={`${styles.log} ${styles.mt12}`}>
                <StreamLog lines={logLines} isLive={running} filename="deploy.log" emptyText="Starting…" />
              </div>
              {running && (
                <div className={styles.mt10}>
                  {confirmCancel ? (
                    <p className={styles.muted}>
                      Stop this deploy at its next safe point? The running release is left as it is.{' '}
                      <ZestButton onClick={cancelDeploy}
                        zest={{ ...NOBUSY, buttonStyle: 'outline', visualOptions: { size: 'sm', variant: 'danger' } }}>
                        Yes, cancel
                      </ZestButton>{' '}
                      <ZestButton onClick={() => setConfirmCancel(false)}
                        zest={{ ...NOBUSY, buttonStyle: 'text', visualOptions: { size: 'sm' } }}>Keep running</ZestButton>
                    </p>
                  ) : (
                    <ZestButton onClick={() => setConfirmCancel(true)}
                      zest={{ ...NOBUSY, buttonStyle: 'text', visualOptions: { size: 'sm', variant: 'danger' } }}>
                      Cancel deploy
                    </ZestButton>
                  )}
                </div>
              )}
              {op.status === 'success' && <p className={`${styles.message} ${styles.ok}`}>{op.message}</p>}
              {op.status === 'success' && kindRef.current === 'deploy' && canRestart && (
                <p className={styles.muted}>
                  Want a completely fresh start? That stops every service and starts them all again.{' '}
                  <ZestButton onClick={() => setConfirmRestart(true)} zest={{ ...NOBUSY, semanticType: 'refresh', buttonStyle: 'text' }}>Restart everything now</ZestButton>
                </p>
              )}
              {op.status === 'error' && <p role="alert" className={`${styles.message} ${styles.bad}`}>{op.message}</p>}
              {diagnosticsUrl && (
                <p className={styles.muted}>
                  <a className={styles.diagnosticLink} href={diagnosticsViewHref(diagnosticsUrl)} target="_blank" rel="noreferrer">View diagnostics</a>
                  {' · '}
                  <a className={styles.diagnosticLink} href={diagnosticsHref(diagnosticsUrl)} download>Download</a>
                </p>
              )}
            </div>
          )}

          {(releases?.error || (releases && releases.releases.length > 0)) && (
            <div className={styles.mt16}>
              <strong>Releases kept on the server</strong>
              {releases?.error && (
                <p className={`${styles.muted} ${styles.bad}`}>
                  {releases.error}{' '}
                  <ZestButton onClick={() => loadServer()} zest={{ ...NOBUSY, semanticType: 'refresh', buttonStyle: 'outline', visualOptions: { size: 'sm' } }}>Try again</ZestButton>
                </p>
              )}
              {releases && releases.releases.length > 0 && (
                <ul aria-label="Releases kept on the server" className={styles.list}>
                  {releases.releases.map(r => (
                    <li key={r.tag} className={styles.release}>
                      <b>{r.tag}</b>
                      <span className={styles.dim}>commit {shortSha(r.sha)}</span>
                      <span className={styles.dim}>{describeAge(r.createdUtc)}</span>
                      {r.images?.map(i => (
                        <span key={i.service} className={styles.dim}>
                          {i.service}: {i.revision ? shortSha(i.revision) : (i.digest || i.ref).slice(0, 19)}
                        </span>
                      ))}
                      {r.isCurrent && <span className={styles.ok}>running now</span>}
                      {r.isPrevious && <span className={styles.warn}>previous</span>}
                      {!r.isCurrent && (
                        <span className={styles.pushRight}>
                          <ZestButton disabled={running} aria-label={`Roll back to ${r.tag}`} onClick={() => { setConfirmRestart(false); setConfirmTag(r.tag); }}
                            zest={{ ...NOBUSY, semanticType: 'undo', buttonStyle: 'outline', visualOptions: { size: 'sm' } }}>Roll back</ZestButton>
                        </span>
                      )}
                    </li>
                  ))}
                </ul>
              )}
            </div>
          )}

          {confirmRestart && (
            <div className={styles.confirm}>
              <div>Restart every service?</div>
              <p className={styles.muted}>
                This stops all of this project&apos;s services and starts them again on the release that is running
                {releases?.currentTag ? ` (${releases.currentTag})` : ''}. Expect a short downtime. Your data volumes are kept,
                and your saved variables are applied again. Nothing is built.
              </p>
              <div className={styles.confirmActions}>
                <ZestButton onClick={() => start(`${base}/restart-all`, {})} zest={{ ...NOBUSY, semanticType: 'approve' }}>Yes, restart everything</ZestButton>
                <ZestButton onClick={() => setConfirmRestart(false)} zest={{ ...NOBUSY, semanticType: 'cancel' }}>No, leave them running</ZestButton>
              </div>
            </div>
          )}

          {confirmTag && (
            <div className={styles.confirm}>
              <div>Go back to release {confirmTag}?</div>
              <p className={styles.muted}>
                Your code and images go back to how they were. Information stored in your database does not change,
                so if a newer release changed how it is stored, going back may not work.
              </p>
              <div className={styles.confirmActions}>
                <ZestButton onClick={() => start(`${base}/rollback`, { tag: confirmTag })} zest={{ ...NOBUSY, semanticType: 'approve' }}>Yes, roll back</ZestButton>
                <ZestButton onClick={() => setConfirmTag(null)} zest={{ ...NOBUSY, semanticType: 'cancel' }}>No, keep it as it is</ZestButton>
              </div>
            </div>
          )}

          {pendingDeploy && duplicates.length > 0 && (
            <div className={styles.confirm} role="alertdialog" aria-label="Duplicate variables">
              <div>Some variables are set in both the server settings and this project.</div>
              <p className={styles.muted}>
                The project&apos;s value is the one a deploy would use. Choose which side to remove them from, or keep both.
              </p>
              <ul className={styles.list}>
                {duplicates.map(d => (
                  <li key={d.name} className={styles.item}>
                    <b>{d.name}</b>: server <code>{d.serverValue}</code>, project <code>{d.projectValue}</code>
                  </li>
                ))}
              </ul>
              <div className={styles.confirmActions}>
                <ZestButton onClick={() => resolveDuplicates('server')} zest={{ ...NOBUSY, semanticType: 'approve' }}>Remove from server</ZestButton>
                <ZestButton onClick={() => resolveDuplicates('project')} zest={{ ...NOBUSY, semanticType: 'edit' }}>Remove from project</ZestButton>
                <ZestButton onClick={() => resolveDuplicates('none')} zest={{ ...NOBUSY, semanticType: 'send' }}>Keep both and deploy</ZestButton>
                <ZestButton onClick={() => { setDuplicates([]); setPendingDeploy(null); deployClick.current = false; setStarting(false); }} zest={{ ...NOBUSY, semanticType: 'cancel' }}>Cancel</ZestButton>
              </div>
            </div>
          )}
        </div>
      )}

      {settingsPanel}
    </div>
  );
}
