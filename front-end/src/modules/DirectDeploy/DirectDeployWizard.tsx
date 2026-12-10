import { useEffect, useMemo, useRef, useState } from 'react';
import { useRouter } from 'next/router';
import toast from 'react-hot-toast';
import ZestButton from 'jattac.libs.web.zest-button';
import { ZestResponsiveLayout } from 'jattac.libs.web.zest-responsive-layout';
import { RiArrowLeftLine, RiCheckLine, RiExternalLinkLine, RiGithubFill, RiGitRepositoryLine } from 'react-icons/ri';
import { api } from '@/shared/ApiService';
import { ICredentialResource, IServerConfig } from '@/shared/types/IProject';
import {
  BootstrapApplyResponse, BootstrapPlan, ComposeAnalysis, GitInspection,
} from '@/shared/types/IBootstrap';
import type { JitDryRun } from '@/modules/JitDeploy/jitDeploy';
import NewServerPane from '@/modules/ServerWizard/NewServerPane';
import SeedComposePane, { GitSeedResult } from './SeedComposePane';
import {
  branchAfterInspection, branchProblem, buildRequest, buildableServices, consequenceSummary,
  credentialNameProblem, detectsDatabase, emptyState, hostOf, hostProblem, mergeEnvText,
  missingDeployFiles, networkProblem, normaliseHost, repoProblem, serverProblem, StepId, STEPS, stepNumber,
  suggestCredentialName, suggestFolder, suggestedHostname, suggestProjectName, supportKindLabel, usableAsSavedCredential,
  webCandidate, withSupportChoices, WizardState,
} from './wizard';
import styles from './Styles/DirectDeploy.module.css';
import moved from './DirectDeployWizard.moved.module.css';

type Phase = StepId | 'created';

const errorText = (e: unknown, fallback: string): string => {
  if (Array.isArray(e)) return e.map(x => (x as { message?: string })?.message).filter(Boolean).join('\n') || fallback;
  const message = (e as { message?: string })?.message;
  return message ? `${message}` : fallback;
};

const stepHint: Record<StepId, string> = {
  repo: 'Point ShipRight at the code you want live. It reads the repository without changing anything.',
  found: 'This is what the server will build. Nothing here is a guess you cannot correct.',
  target: 'Choose the machine that runs it, and check the few settings that only you know.',
  review: 'Read what will happen before anything is created. Nothing runs until you press Deploy.',
};

export default function DirectDeployWizard() {
  const router = useRouter();
  const [phase, setPhase] = useState<Phase>('repo');
  const [state, setState] = useState<WizardState>(() => emptyState());
  const [servers, setServers] = useState<IServerConfig[]>([]);
  const [credentials, setCredentials] = useState<ICredentialResource[]>([]);
  const [saveOpen, setSaveOpen] = useState(false);
  const [serverPaneOpen, setServerPaneOpen] = useState(false);
  const [seedOpen, setSeedOpen] = useState(false);
  const [saveName, setSaveName] = useState('');
  const [saveHost, setSaveHost] = useState('');
  const [saveError, setSaveError] = useState<string | null>(null);
  const [savingCredential, setSavingCredential] = useState(false);
  const credentialNameRef = useRef<HTMLInputElement>(null);
  const [busy, setBusy] = useState<null | 'inspect' | 'compose' | 'plan' | 'apply' | 'dry' | 'deploy'>(null);
  const [error, setError] = useState<string | null>(null);
  const [plan, setPlan] = useState<BootstrapPlan | null>(null);
  const [created, setCreated] = useState<BootstrapApplyResponse['result'] | null>(null);
  const [dryRun, setDryRun] = useState<JitDryRun | null>(null);
  const plannedFor = useRef<string | null>(null);

  useEffect(() => {
    api.get<IServerConfig[]>('/api/servers').then(setServers).catch(() => setServers([]));
    api.get<ICredentialResource[]>('/api/resources/credentials')
      .then(all => setCredentials(all.filter(c => !c.projectId)))
      .catch(() => setCredentials([]));
  }, []);

  // A sheet is a dialog: Esc closes it and the name is ready to type.
  useEffect(() => {
    if (!saveOpen) return;
    credentialNameRef.current?.focus();
    const onKey = (e: KeyboardEvent) => { if (e.key === 'Escape') setSaveOpen(false); };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [saveOpen]);

  const patch = (p: Partial<WizardState>) => setState(prev => ({ ...prev, ...p }));
  const patchRepo = (p: Partial<WizardState['repo']>) => setState(prev => ({ ...prev, repo: { ...prev.repo, ...p } }));
  const patchTarget = (p: Partial<WizardState['target']>) => setState(prev => ({ ...prev, target: { ...prev.target, ...p } }));

  const shown = useMemo(
    () => (state.inspection ? withSupportChoices(state.inspection, state.supportChoices) : null),
    [state.inspection, state.supportChoices],
  );

  const missing = useMemo(
    () => missingDeployFiles(shown, state.analysis),
    [shown, state.analysis],
  );

  /** Picking MySQL or MariaDB (or naming an unidentified database) rebuilds the compose blocks and env names. */
  const chooseSupport = (service: string, kind: string) =>
    setState(prev => {
      const supportChoices = { ...prev.supportChoices, [service]: kind };
      const effective = prev.inspection ? withSupportChoices(prev.inspection, supportChoices) : null;
      return {
        ...prev,
        supportChoices,
        envText: mergeEnvText(prev.envText, prev.analysis, effective?.support ?? []),
      };
    });

  const go = (next: Phase) => {
    setError(null);
    setPhase(next);
    window.scrollTo({ top: 0, behavior: 'smooth' });
  };

  // ── reading the repository ─────────────────────────────────────────────────
  const inspect = async (branchOverride?: string) => {
    const problem = repoProblem(state.repo.url);
    if (problem) { setError(problem); return; }

    const branch = (typeof branchOverride === 'string' ? branchOverride : state.repo.branch).trim();
    setBusy('inspect');
    setError(null);
    try {
      const token = state.repo.token.trim() || null;
      const info = await api.post<GitInspection>('/api/git/inspect', {
        url: state.repo.url.trim(),
        branch: branch || null,
        token,
        credentialResourceId: state.repo.credentialResourceId || null,
      });
      const nextBranch = branchAfterInspection(info, branch);
      const composeFile = info.suggestedComposeFile ?? info.composeFiles[0] ?? '';
      setState(prev => ({
        ...prev,
        inspection: info,
        repo: { ...prev.repo, url: info.url, branch: nextBranch },
        composeFile,
        projectName: prev.projectName || suggestProjectName(info),
        services: [],
        analysis: null,
      }));
      go('found');
      if (composeFile) await analyse(info, composeFile, nextBranch);
    } catch (e) {
      setError(errorText(e, 'ShipRight could not read that repository. Check the address and try again.'));
    } finally {
      setBusy(null);
    }
  };

  const analyse = async (info: GitInspection, path: string, branch: string) => {
    setBusy('compose');
    setError(null);
    try {
      const audit = await api.post<ComposeAnalysis>('/api/git/compose', {
        url: info.url, path, branch: branch || undefined,
        token: state.repo.token.trim() || null,
        credentialResourceId: state.repo.credentialResourceId || null,
      });
      setState(prev => ({
        ...prev,
        analysis: audit,
        composeFile: audit.path,
        services: buildableServices(audit),
        envText: mergeEnvText(prev.envText, audit,
          prev.inspection ? withSupportChoices(prev.inspection, prev.supportChoices).support : []),
        networking: (() => {
          const candidate = webCandidate(audit);
          return {
            ...prev.networking,
            enabled: prev.networking.enabled && !!prev.networking.hostname,
            service: prev.networking.service || candidate?.service || '',
            port: prev.networking.port || candidate?.port || 0,
          };
        })(),
      }));
    } catch (e) {
      setError(errorText(e, 'ShipRight could not read that compose file. Pick another one, or check it.'));
      setState(prev => ({ ...prev, analysis: null, services: [] }));
    } finally {
      setBusy(null);
    }
  };

  const recheck = () => {
    if (state.inspection) void analyse(state.inspection, state.composeFile, state.repo.branch);
  };

  // Picking another branch re-reads the repository after a short pause, so the files on screen always belong to the
  // branch shown. Nothing is read for a branch that is already on screen.
  useEffect(() => {
    if (phase !== 'found' || !state.inspection || busy !== null) return;
    const branch = state.repo.branch.trim();
    if (!branch || branch === state.inspection.readBranch) return;
    const timer = setTimeout(() => { void inspect(branch); }, 600);
    return () => clearTimeout(timer);
  }, [phase, state.repo.branch, state.inspection?.readBranch, busy]);

  // A server with a base domain gives every app a name under it. Fill that in until the person types their own.
  useEffect(() => {
    const server = servers.find(item => item.id === state.target.serverId);
    if (!server?.baseDomain) return;
    const suggested = suggestedHostname(state.projectName, server.baseDomain);
    if (!suggested) return;
    setState(prev => prev.networking.hostname
      ? prev
      : { ...prev, networking: { ...prev.networking, hostname: suggested, enabled: prev.networking.port > 0 } });
  }, [state.target.serverId, state.projectName, servers]);

  // ── saving a token for other repositories ──────────────────────────────────
  const host = hostOf(state.repo.url);
  const savedForHost = host
    ? credentials.filter(c => !c.hostPattern || c.hostPattern.toLowerCase().includes(host.toLowerCase()))
    : [];
  const chosenCredential = credentials.find(c => c.id === state.repo.credentialResourceId) ?? null;

  const openSave = () => {
    setSaveName(suggestCredentialName(state.inspection));
    setSaveHost(host || '');
    setSaveError(null);
    setSaveOpen(true);
  };

  const useSaved = (credential: ICredentialResource) => {
    setState(prev => ({ ...prev, repo: { ...prev.repo, credentialResourceId: credential.id, token: '' } }));
    setSaveOpen(false);
    setError(null);
  };

  const saveCredential = async () => {
    const nameIssue = credentialNameProblem(saveName);
    if (nameIssue) { setSaveError(nameIssue); return; }
    const hostIssue = hostProblem(saveHost);
    if (hostIssue) { setSaveError(hostIssue); return; }

    const credentialHost = normaliseHost(saveHost);
    setSavingCredential(true);
    setSaveError(null);
    try {
      const saved = await api.post<ICredentialResource>('/api/resources/credentials', {
        name: saveName.trim(),
        value: state.repo.token.trim(),
        hostPattern: credentialHost,
      });
      setCredentials(prev => [...prev, saved]);

      if (credentialHost === host) {
        // It belongs to the address in front of them, so it takes over from the pasted token.
        setState(prev => ({
          ...prev,
          repo: { ...prev.repo, credentialResourceId: saved.id, token: '' },
        }));
        toast.success(`Saved. Other repositories on ${credentialHost} can use it.`);
      } else {
        // It is for a different domain: saved and offered there, and this project keeps using its own token.
        toast.success(`Saved for ${credentialHost}. It is not offered for ${host || 'this address'}.`);
      }
      setSaveOpen(false);
    } catch (e) {
      setSaveError(errorText(e, 'ShipRight could not save that token. Try again.'));
    } finally {
      setSavingCredential(false);
    }
  };

  // ── reviewing and writing ──────────────────────────────────────────────────
  const review = async () => {
    if (!state.target.serverId && !state.target.remoteWorkingDir.trim()) {
      patchTarget({ remoteWorkingDir: suggestFolder(state.target.username, state.projectName) });
    }
    go('review');
  };

  // The plan is asked for once per shape of the request, when the review screen opens.
  useEffect(() => {
    if (phase !== 'review') return;
    const request = buildRequest(state);
    const key = JSON.stringify(request);
    if (plannedFor.current === key) return;
    plannedFor.current = key;

    setBusy('plan');
    setError(null);
    api.post<BootstrapPlan>('/api/bootstrap/plan', request)
      .then(next => { setPlan(next); if (!next.ok) setError(next.problems[0] ?? 'The configuration is not ready yet.'); })
      .catch(e => { setPlan(null); setError(errorText(e, 'ShipRight could not check that setup. Try again.')); })
      .finally(() => setBusy(null));
  }, [phase, state]);

  const create = async () => {
    setBusy('apply');
    setError(null);
    try {
      const result = await api.post<BootstrapApplyResponse>('/api/bootstrap/apply', buildRequest(state));
      setPlan(result.plan);
      setCreated(result.result);
      setPhase('created');
      toast.success('Project created. Nothing is running yet.');
    } catch (e) {
      setError(errorText(e, 'ShipRight could not create the project. Try again.'));
      plannedFor.current = null;
    } finally {
      setBusy(null);
    }
  };

  const dry = async () => {
    if (!created?.projectId) return;
    setBusy('dry');
    setError(null);
    try {
      setDryRun(await api.post<JitDryRun>(`/api/jit/${created.projectId}/dry-run`, {}));
    } catch (e) {
      setDryRun(null);
      setError(errorText(e, 'The server check did not finish. Try again.'));
    } finally {
      setBusy(null);
    }
  };

  const deploy = async () => {
    if (!created?.projectId) return;
    setBusy('deploy');
    setError(null);
    try {
      await api.post(`/api/jit/${created.projectId}/deploy`, {});
      toast.success('Deploy started.');
      await router.push(`/projects/?detail=${created.projectId}&tab=fast-deploy`);
    } catch (e) {
      setError(errorText(e, 'The deploy did not start. Open the project to see why.'));
    } finally {
      setBusy(null);
    }
  };

  // ── screens ────────────────────────────────────────────────────────────────
  const selectedServer = servers.find(s => s.id === state.target.serverId) ?? null;

  if (phase === 'created' && created) {
    const ready = dryRun?.ok === true;
    return (
      <main className={styles.page}>
        <section className={styles.doneCard}>
          <span className={styles.doneMark} aria-hidden="true"><RiCheckLine /></span>
          <h1 className={styles.doneTitle}>Project created</h1>
          <p className={styles.doneLead}>
            ShipRight wrote the project and its deploy settings. Nothing has run on the server yet.
          </p>

          {created.publicKey && (
            <div className={styles.keyBox}>
              <span className={styles.eyebrow}>One line to add on your server</span>
              <code className={styles.code}>{created.publicKey}</code>
              <ZestButton
                zest={{ buttonStyle: 'outline', visualOptions: { size: 'sm' } }}
                onClick={() => { navigator.clipboard?.writeText(created.publicKey ?? ''); toast.success('Public key copied.'); }}>
                Copy the key
              </ZestButton>
            </div>
          )}

          {error && <p className={styles.error}>{error}</p>}

          {dryRun && (
            <div className={ready ? styles.checkOk : styles.checkBad}>
              <strong>{ready ? 'The server is ready.' : 'The server needs something first.'}</strong>
              <ul className={styles.list}>
                {(ready ? dryRun.warnings : [...dryRun.problems, ...(dryRun.error ? [dryRun.error] : [])]).map(line => (
                  <li key={line}>{line}</li>
                ))}
                {ready && dryRun.commit && <li>Commit: {dryRun.commit.slice(0, 7)}</li>}
              </ul>
            </div>
          )}

          <div className={styles.footer}>
            <ZestButton
              onClick={dry}
              disabled={busy !== null}
              zest={ready ? { buttonStyle: 'text' } : { visualOptions: { variant: 'standard' } }}>
              {busy === 'dry' ? 'Checking…' : ready ? 'Check again' : 'Check it against the server'}
            </ZestButton>

            {ready && (
              <ZestButton
                onClick={deploy}
                disabled={busy !== null}
                zest={{ visualOptions: { variant: 'standard' }, semanticType: 'save' }}>
                {busy === 'deploy' ? 'Starting…' : 'Deploy now'}
              </ZestButton>
            )}

            <ZestButton
              onClick={() => router.push(`/projects/?detail=${created.projectId}`)}
              zest={{ buttonStyle: 'text' }}>
              Open the project <RiExternalLinkLine />
            </ZestButton>
          </div>
        </section>
      </main>
    );
  }

  // The save form lives in the shared responsive side pane: a pane on desktop, a sheet on mobile.
  const savePane = (
    <div className={styles.paneBody}>
      <p className={styles.paneLead}>
        Every repository on <strong>{host || 'this domain'}</strong> in this company can use it, so you paste it once.
        ShipRight keeps it under Resources and never shows it again.
      </p>

      <div>
        <label className={styles.fieldLabel} htmlFor="dd-token-host">Domain</label>
        <input
          id="dd-token-host" className={styles.input} value={saveHost}
          onChange={e => { setSaveHost(e.target.value); setSaveError(null); }}
          onBlur={() => setSaveHost(normaliseHost(saveHost))}
          placeholder="github.com" />
        <p className={styles.hint}>
          Tokens are grouped by domain. This one is offered only for repositories on this domain, so paste the
          address if you like — ShipRight keeps just the domain.
        </p>
      </div>

      <div>
        <label className={styles.fieldLabel} htmlFor="dd-token-name">What account is it for?</label>
        <input
          id="dd-token-name" ref={credentialNameRef} className={styles.input} value={saveName}
          onChange={e => { setSaveName(e.target.value); setSaveError(null); }}
          onKeyDown={e => { if (e.key === 'Enter') void saveCredential(); }}
          placeholder="acme" />
        <p className={styles.hint}>
          The label you will pick from later: the account, owner or team the token belongs to.
        </p>
      </div>

      <div className={styles.tokenFacts}>
        <div>
          <span className={styles.metaLabel}>Available to</span>
          <span className={styles.metaValue}>Any project on {normaliseHost(saveHost) || 'this domain'}</span>
        </div>
      </div>

      <p className={styles.hint}>
        Saving attaches it to nothing. A project uses it only when its setup picks it.
      </p>

      {saveError && <p className={styles.error}>{saveError}</p>}

      <div className={styles.footer}>
        <ZestButton onClick={saveCredential} disabled={savingCredential}
          zest={{ visualOptions: { variant: 'standard' }, semanticType: 'save' }}>
          {savingCredential ? 'Saving…' : 'Save the token'}
        </ZestButton>
        <ZestButton onClick={() => setSaveOpen(false)} zest={{ buttonStyle: 'outline', semanticType: 'cancel' }}>
          Cancel
        </ZestButton>
      </div>
    </div>
  );

  return (
    <ZestResponsiveLayout
      sidePaneWidth="460px"
      mobileBreakpointPx={720}
      enableBounceAnimation
      closeOnDesktopOverlayClick
      sidePane={{
        visible: saveOpen || serverPaneOpen || seedOpen,
        title: seedOpen ? 'Add the compose file' : serverPaneOpen ? 'New server' : 'Save this token',
        onClose: () => { setSaveOpen(false); setServerPaneOpen(false); setSeedOpen(false); },
        content: seedOpen && missing?.compose ? (
          <SeedComposePane
            url={state.inspection?.url ?? state.repo.url}
            path="docker-compose.yml"
            content={missing.compose}
            branch={state.repo.branch}
            projectName={state.projectName}
            token={state.repo.token}
            credentialResourceId={state.repo.credentialResourceId}
            onCancel={() => setSeedOpen(false)}
            onDone={(result: GitSeedResult) => {
              setSeedOpen(false);
              if (result.mode === 'PullRequest') {
                toast.success(`Pull request opened on ${result.branch}${result.pullRequestUrl ? `: ${result.pullRequestUrl}` : ''}`);
              } else {
                toast.success(`Added ${result.path} to ${result.branch}.`);
                void inspect(state.repo.branch);
              }
            }}
          />
        ) : serverPaneOpen ? (
          <NewServerPane
            onCancel={() => setServerPaneOpen(false)}
            onCreated={server => {
              patchTarget({
                serverId: server.id ?? '',
                serverName: server.name ?? '',
                host: server.host,
                username: server.username,
                sshKeyPath: server.sshKeyPath,
                remoteWorkingDir: server.remoteWorkingDir,
              });
              setServerPaneOpen(false);
            }}
          />
        ) : saveOpen ? savePane : undefined,
      }}
    >
      <main className={styles.page}>
      <header className={styles.header}>
        <div>
          <p className={styles.eyebrow}>Direct Deploy</p>
          <h1 className={styles.title}>Put an app live</h1>
          <p className={styles.lead}>{stepHint[phase as StepId]}</p>
        </div>
        <ol className={styles.rail} aria-label="Setup progress">
          {STEPS.map(step => {
            const here = step.id === phase;
            const done = stepNumber(step.id) < stepNumber(phase as StepId);
            return (
              <li key={step.id} className={here ? styles.railHere : done ? styles.railDone : styles.railStep}>
                <span className={styles.railNumber}>{done ? <RiCheckLine /> : stepNumber(step.id)}</span>
                <span className={styles.railLabel}>{step.label}</span>
              </li>
            );
          })}
        </ol>
      </header>

      <section className={styles.card}>
        {phase === 'repo' && (
          <>
            <label className={styles.fieldLabel} htmlFor="dd-url">Repository address</label>
            <input
              id="dd-url" className={styles.input} value={state.repo.url} autoFocus
              placeholder="https://github.com/you/your-app"
              onChange={e => {
                const url = e.target.value;
                // A chosen token belongs to one host; changing to another one lets go of it instead of failing later.
                const nextHost = hostOf(url);
                const keep = chosenCredential &&
                  (!chosenCredential.hostPattern ||
                    (!!nextHost && chosenCredential.hostPattern.toLowerCase().includes(nextHost.toLowerCase())));
                patchRepo({ url, ...(keep ? {} : { credentialResourceId: '' }) });
              }}
              onKeyDown={e => { if (e.key === 'Enter') void inspect(); }} />
            <p className={styles.hint}>
              This is the address you would clone. GitHub and Azure DevOps are read directly; it is never changed.
            </p>

            <div className={styles.row}>
              <div className={styles.grow}>
                <label className={styles.fieldLabel} htmlFor="dd-branch">Branch that goes live</label>
                <input id="dd-branch" className={styles.input} value={state.repo.branch} placeholder="main"
                  onChange={e => patchRepo({ branch: e.target.value })} />
              </div>
              <div className={styles.grow}>
                <label className={styles.fieldLabel} htmlFor="dd-token">Access token (only for a private repository)</label>
                {chosenCredential ? (
                  <div className={styles.credChosen}>
                    <span className={styles.chipHost}>{chosenCredential.hostPattern}</span>
                    <span className={styles.credName}>{chosenCredential.name}</span>
                    <button type="button" className={styles.linkButton}
                      onClick={() => patchRepo({ credentialResourceId: '' })}>
                      Use a different token
                    </button>
                  </div>
                ) : (
                  <>
                    <input id="dd-token" className={styles.input} type="password" value={state.repo.token}
                      placeholder="Used once, or save it below" autoComplete="off"
                      onChange={e => patchRepo({ token: e.target.value })} />
                    {usableAsSavedCredential(state.repo.url) && state.repo.token.trim() && (
                      <button type="button" className={styles.linkButton} onClick={openSave}>
                        Save it so other repositories can use it
                      </button>
                    )}
                  </>
                )}
              </div>
            </div>

            {savedForHost.length > 0 && !chosenCredential && (
              <div>
                <span className={styles.fieldLabel}>Tokens already saved for {host}</span>
                <div className={styles.chips}>
                  {savedForHost.map(credential => (
                    <button key={credential.id} type="button" className={styles.chip}
                      onClick={() => useSaved(credential)}>
                      <span className={styles.chipHost}>{credential.hostPattern}</span>{' '}
                      {credential.name}
                    </button>
                  ))}
                </div>
                <p className={styles.hint}>
                  Pick one to read this repository with it, or paste a token above.{' '}
                  <button type="button" className={styles.linkButton}
                    onClick={() => router.push('/resources/?tab=credentials')}>
                    Manage tokens
                  </button>
                </p>
              </div>
            )}

            {error && <p className={styles.error}>{error}</p>}

            <div className={styles.footer}>
              <ZestButton onClick={() => void inspect()} disabled={busy !== null}
                zest={{ visualOptions: { variant: 'standard' } }}>
                {busy === 'inspect' ? 'Looking…' : 'Look at my repository'}
              </ZestButton>
              <ZestButton onClick={() => router.push('/projects')} zest={{ buttonStyle: 'outline', semanticType: 'cancel' }}>
                Cancel
              </ZestButton>
            </div>
          </>
        )}

        {phase === 'found' && state.inspection && (
          <>
            <div className={styles.repoLine}>
              {state.inspection.provider === 'github'
                ? <RiGithubFill aria-hidden="true" />
                : <RiGitRepositoryLine aria-hidden="true" />}
              <span className={styles.repoName}>{state.inspection.owner}/{state.inspection.name}</span>
              <span className={styles.badge}>{state.inspection.private ? 'Private' : 'Public'}</span>
              <span className={styles.meta}>{state.repo.branch}</span>
            </div>

            <div className={styles.branchRow}>
              <span className={styles.meta}>
                Read from <strong>{state.inspection.readBranch}</strong>
                {state.inspection.readBranch === state.inspection.defaultBranch ? ' (default)' : ''}
              </span>
              {state.repo.branch.trim() !== state.inspection.readBranch && (
                <span className={styles.meta}>Deploying <strong>{state.repo.branch}</strong></span>
              )}
            </div>

            {state.inspection.branches.length > 1 && (
              <div>
                <label className={styles.fieldLabel} htmlFor="dd-branch-read">Branch to read and deploy</label>
                <select id="dd-branch-read" className={styles.input} value={state.repo.branch}
                  onChange={e => patchRepo({ branch: e.target.value })}>
                  {[state.inspection.defaultBranch, ...state.inspection.branches.filter(b => b !== state.inspection!.defaultBranch)]
                    .map(branch => <option key={branch} value={branch}>{branch}</option>)}
                </select>
                {state.repo.branch !== state.inspection.defaultBranch && (
                  <button type="button" className={styles.linkButton}
                    onClick={() => patchRepo({ branch: state.inspection!.defaultBranch })}>
                    Use default ({state.inspection.defaultBranch})
                  </button>
                )}
              </div>
            )}

            {busy === 'inspect' && <p className={styles.muted}>Reading {state.repo.branch}…</p>}

            {state.inspection.dockerfiles.length > 0 && (
              <div>
                <span className={styles.fieldLabel}>
                  Dockerfiles found ({state.inspection.dockerfiles.length})
                </span>
                <ul className={styles.pathList}>
                  {state.inspection.dockerfiles.map(file => <li key={file}>{file}</li>)}
                </ul>
              </div>
            )}

            {shown && shown.support.length > 0 && (
              <div>
                <span className={styles.fieldLabel}>Likely supporting services</span>
                <div className={styles.list2}>
                  {shown.support.map(support => (
                    <div key={support.service} className={styles.item}>
                      <div className={styles.itemHead}>
                        <span className={styles.itemName}>{support.service}</span>
                        <span className={styles.meta}>{support.image || supportKindLabel(support.kind)}</span>
                      </div>
                      <span className={styles.path}>{support.evidence}</span>
                      {support.candidates && support.candidates.length > 1 && (
                        <label className={styles.meta}>
                          {support.kind ? 'Use ' : 'Which database is this? '}
                          <select className={styles.input} value={state.supportChoices[support.service] ?? support.kind}
                            aria-label={`Database for ${support.service}`}
                            onChange={e => chooseSupport(support.service, e.target.value)}>
                            {!support.kind && <option value="">Choose the database</option>}
                            {support.candidates.map(candidate => (
                              <option key={candidate.kind} value={candidate.kind}>{supportKindLabel(candidate.kind)}</option>
                            ))}
                          </select>
                        </label>
                      )}
                    </div>
                  ))}
                </div>
                <p className={styles.hint}>
                  {shown.support.some(s => !s.kind)
                    ? 'Pick the database your app uses above; the compose block is written once you choose, never on a guess.'
                    : missing?.compose
                      ? 'They are included in the generated compose file, with persistent volumes and no public ports. Set the matching connection values in the next step.'
                      : 'Your compose file already describes the stack; these are only a hint from the manifests.'}
                </p>
              </div>
            )}

            {state.inspection.notes.length > 0 && (
              <ul className={styles.warnings}>
                {state.inspection.notes.map(note => <li key={note}>{note}</li>)}
              </ul>
            )}

            {state.inspection.composeFiles.length > 1 && (
              <div>
                <span className={styles.fieldLabel}>Which compose file is this app?</span>
                <div className={styles.chips}>
                  {state.inspection.composeFiles.map(file => (
                    <button key={file} type="button"
                      className={file === state.composeFile ? styles.chipOn : styles.chip}
                      onClick={() => { patch({ composeFile: file }); void analyse(state.inspection!, file, state.repo.branch); }}>
                      {file}
                    </button>
                  ))}
                </div>
              </div>
            )}

            {busy === 'compose' && <p className={styles.muted}>Reading {state.composeFile}…</p>}

            {state.analysis && state.services.length > 0 && (
              <div>
                <span className={styles.fieldLabel}>What the server will build</span>
                <div className={styles.list2}>
                  {state.services.map(service => (
                    <div key={service.name} className={styles.item}>
                      <div className={styles.itemHead}>
                        <span className={styles.itemName}>{service.name}</span>
                        <span className={styles.meta}>{service.image}</span>
                      </div>
                      <span className={styles.path}>{service.dockerfile} · {service.context}</span>
                    </div>
                  ))}
                </div>
                {state.analysis.warnings.length > 0 && (
                  <ul className={styles.warnings}>
                    {state.analysis.warnings.map(w => <li key={w}>{w}</li>)}
                  </ul>
                )}
              </div>
            )}

            {state.analysis && state.analysis.variables.length > 0 && (
              <div>
                <span className={styles.fieldLabel}>Settings the app expects</span>
                <p className={styles.muted}>
                  Their names are already listed in <strong>Values your app needs</strong>. Fill the values there;
                  nothing is read from the repository.
                </p>
              </div>
            )}

            {missing && (
              <div className={styles.blocker}>
                <strong>This repository cannot be deployed yet</strong>
                <p>{missing.reason}</p>
                {missing.compose && (
                  <>
                    <pre className={styles.pre}>{missing.compose}</pre>
                    <div className={styles.footer}>
                      {state.inspection.provider === 'github' && (
                        <ZestButton
                          zest={{ visualOptions: { variant: 'standard', size: 'sm' } }}
                          onClick={() => setSeedOpen(true)}>
                          Add it to my repository
                        </ZestButton>
                      )}
                      <ZestButton
                        zest={{ buttonStyle: 'outline', visualOptions: { size: 'sm' } }}
                        onClick={() => { navigator.clipboard?.writeText(missing.compose ?? ''); toast.success('Compose file copied.'); }}>
                        Copy it
                      </ZestButton>
                      <ZestButton
                        zest={{ buttonStyle: 'outline', visualOptions: { size: 'sm' } }}
                        onClick={() => {
                          const blob = new Blob([missing.compose ?? ''], { type: 'text/yaml' });
                          const a = document.createElement('a');
                          a.href = URL.createObjectURL(blob);
                          a.download = 'docker-compose.yml';
                          a.click();
                          URL.revokeObjectURL(a.href);
                        }}>
                        Download it
                      </ZestButton>
                      <ZestButton zest={{ buttonStyle: 'text', visualOptions: { size: 'sm' } }} onClick={recheck}>
                        I added it, check again
                      </ZestButton>
                    </div>
                  </>
                )}
              </div>
            )}

            {error && <p className={styles.error}>{error}</p>}

            <div className={styles.footer}>
              <ZestButton onClick={() => go('repo')} zest={{ buttonStyle: 'outline' }}>← Back</ZestButton>
              <ZestButton onClick={() => go('target')} disabled={!state.analysis || state.services.length === 0 || busy !== null}
                zest={{ visualOptions: { variant: 'standard' } }}>
                Choose where it runs
              </ZestButton>
            </div>
          </>
        )}

        {phase === 'target' && (
          <>
            <div>
              <label className={styles.fieldLabel} htmlFor="dd-name">Project name</label>
              <input id="dd-name" className={styles.input} value={state.projectName}
                onChange={e => patch({ projectName: e.target.value })} placeholder="Online Shop" />
            </div>

            <div>
              <span className={styles.fieldLabel}>Where should it run?</span>
              <div className={styles.list2}>
                {servers.map(server => {
                  const chosen = state.target.serverId === server.id;
                  return (
                    <button key={server.id} type="button"
                      className={chosen ? styles.pickOn : styles.pick}
                      onClick={() => patchTarget({
                        serverId: server.id ?? '',
                        serverName: server.name ?? '',
                        host: server.host,
                        username: server.username,
                        sshKeyPath: server.sshKeyPath,
                        remoteWorkingDir: server.remoteWorkingDir || suggestFolder(server.username, state.projectName),
                      })}>
                      <span className={styles.pickName}>{server.name || server.host}</span>
                      <span className={styles.meta}>{server.username}@{server.host}</span>
                      {chosen && <span className={styles.pickTick} aria-label="Chosen"><RiCheckLine /></span>}
                    </button>
                  );
                })}
                <button type="button"
                  className={state.target.serverId === '' ? styles.pickOn : styles.pick}
                  onClick={() => patchTarget({ serverId: '', host: '', username: 'ubuntu', sshKeyPath: '', remoteWorkingDir: '', serverName: '' })}>
                  <span className={styles.pickName}>A new server</span>
                  <span className={styles.meta}>You have its address; ShipRight makes the key.</span>
                  {state.target.serverId === '' && <span className={styles.pickTick} aria-label="Chosen"><RiCheckLine /></span>}
                </button>
              </div>
            </div>

            {!state.target.serverId && (
              <div className={styles.serverSetup}>
                <p className={styles.muted}>
                  Set the server up now and the same one can run apps and databases, with ShipRight's own key.
                </p>
                <ZestButton onClick={() => setServerPaneOpen(true)} zest={{ buttonStyle: 'outline', semanticType: 'add' }}>
                  Set up a new server
                </ZestButton>
              </div>
            )}

            {!state.target.serverId && (
              <div className={styles.grid2}>
                <div>
                  <label className={styles.fieldLabel} htmlFor="dd-host">Server address</label>
                  <input id="dd-host" className={styles.input} value={state.target.host} placeholder="203.0.113.10"
                    onChange={e => patchTarget({ host: e.target.value })} />
                </div>
                <div>
                  <label className={styles.fieldLabel} htmlFor="dd-user">Sign-in user</label>
                  <input id="dd-user" className={styles.input} value={state.target.username}
                    onChange={e => {
                      const username = e.target.value;
                      patchTarget({
                        username,
                        remoteWorkingDir: state.target.remoteWorkingDir || suggestFolder(username, state.projectName),
                      });
                    }} />
                </div>
                <div className={styles.span2}>
                  <label className={styles.fieldLabel} htmlFor="dd-folder">Folder on the server</label>
                  <input id="dd-folder" className={styles.input} value={state.target.remoteWorkingDir}
                    onChange={e => patchTarget({ remoteWorkingDir: e.target.value })}
                    placeholder={suggestFolder(state.target.username, state.projectName) || '/home/ubuntu/app'} />
                  <p className={styles.hint}>ShipRight keeps the running app and its previous version here.</p>
                </div>
              </div>
            )}

            {selectedServer && (
              <p className={styles.muted}>
                Using {selectedServer.name || selectedServer.host}. Its key and folder stay as they are.
              </p>
            )}

            <div className={styles.networkCard}>
              <label className={styles.checkRow}>
                <input type="checkbox" checked={state.networking.enabled}
                  disabled={state.networking.port <= 0}
                  onChange={e => patch({ networking: { ...state.networking, enabled: e.target.checked } })} />
                <span>Give it a public HTTPS address</span>
              </label>
              {state.networking.enabled && (
                <>
                  <input aria-label="Public address" className={styles.input}
                    value={state.networking.hostname}
                    placeholder={selectedServer?.baseDomain ? `app.${selectedServer.baseDomain}` : 'shop.example.com'}
                    onChange={e => patch({ networking: { ...state.networking, hostname: e.target.value } })} />
                  <p className={styles.hint}>
                    A certificate is issued automatically. Point the name at this server and allow ports 80 and 443.
                    Detected <strong>{state.networking.service}</strong> on port <strong>{state.networking.port}</strong>{' '}
                    from your compose file.
                  </p>
                  <details>
                    <summary className={styles.networkAdvanced}>Change the service or port</summary>
                    <div className={[styles.grid2, moved.s1].filter(Boolean).join(' ')}>
                      <div>
                        <label className={styles.fieldLabel} htmlFor="dd-proxy-service">Service</label>
                        <input id="dd-proxy-service" className={styles.input} value={state.networking.service}
                          onChange={e => patch({ networking: { ...state.networking, service: e.target.value } })} />
                      </div>
                      <div>
                        <label className={styles.fieldLabel} htmlFor="dd-proxy-port">Container port</label>
                        <input id="dd-proxy-port" type="number" className={styles.input}
                          value={state.networking.port || ''}
                          onChange={e => patch({ networking: { ...state.networking, port: Number(e.target.value) } })} />
                      </div>
                    </div>
                  </details>
                </>
              )}
              {state.networking.port <= 0 && (
                <p className={styles.hint}>
                  No web port was found in the compose file, so this project stays private. You can add a port and
                  come back to publish it.
                </p>
              )}
              {state.networking.enabled && !selectedServer?.baseDomain && (
                <p className={styles.hint}>
                  Tip: set a base domain on the server (for example apps.example.com) so future projects get a name
                  without typing one.
                </p>
              )}
            </div>

            <div>
              <label className={styles.fieldLabel} htmlFor="dd-env">Values your app needs (optional)</label>
              <textarea id="dd-env" className={styles.textarea} rows={4} value={state.envText}
                placeholder={'DB_PASSWORD=…\nPUBLIC_URL=https://…'}
                onChange={e => patch({ envText: e.target.value })} />
              <p className={styles.hint}>
                Names from the compose file are already listed. Fill one KEY=value per line; they are written to the
                server, never into an image.
              </p>
            </div>

            {error && <p className={styles.error}>{error}</p>}

            <div className={styles.footer}>
              <ZestButton onClick={() => go('found')} zest={{ buttonStyle: 'outline' }}>← Back</ZestButton>
              <ZestButton
                onClick={() => {
                  const problem = !state.projectName.trim()
                    ? 'Give the project a name.'
                    : serverProblem(state.target) ?? networkProblem(state.networking);
                  if (problem) { setError(problem); return; }
                  void review();
                }}
                zest={{ visualOptions: { variant: 'standard' } }}>
                Review
              </ZestButton>
            </div>
          </>
        )}

        {phase === 'review' && (
          <>
            <div className={styles.summary}>
              <span className={styles.fieldLabel}>What this project gets</span>
              <ul className={styles.list}>
                <li>It builds and runs on its server, and the previous version is kept for rollback.</li>
                <li>Logs and a terminal for that server.</li>
                {detectsDatabase(state.analysis) && (
                  <li>A Database tab for the database in your compose file, where backups can be turned on.</li>
                )}
                <li>Monitoring for the server.</li>
              </ul>
            </div>

            <div className={styles.summary}>
              <span className={styles.fieldLabel}>What will happen</span>
              <ul className={styles.list}>
                {consequenceSummary(state).map(line => <li key={line}>{line}</li>)}
              </ul>
            </div>

            <div className={styles.summary}>
              <span className={styles.fieldLabel}>Where it runs</span>
              <p className={styles.muted}>
                {state.target.serverId
                  ? `${selectedServer?.name || state.target.host} (existing server)`
                  : `${state.target.host} as ${state.target.username}`}
                {state.target.remoteWorkingDir && ` · ${state.target.remoteWorkingDir}`}
              </p>
            </div>

            {busy === 'plan' && <p className={styles.muted}>Checking the setup…</p>}

            {plan && plan.warnings.length > 0 && (
              <div className={styles.warningBox}>
                {plan.warnings.map(w => <p key={w}>{w}</p>)}
              </div>
            )}

            {plan && plan.deployBlockers.length > 0 && (
              <div className={styles.blocker}>
                <strong>Before the first deploy</strong>
                <ul className={styles.list}>{plan.deployBlockers.map(b => <li key={b}>{b}</li>)}</ul>
              </div>
            )}

            {plan && plan.problems.length > 0 && (
              <div className={styles.blocker}>
                <strong>Something needs fixing</strong>
                <ul className={styles.list}>{plan.problems.map(p => <li key={p}>{p}</li>)}</ul>
              </div>
            )}

            {error && <p className={styles.error}>{error}</p>}

            <div className={styles.footer}>
              <ZestButton onClick={() => go('target')} zest={{ buttonStyle: 'outline' }}>← Back</ZestButton>
              <ZestButton
                onClick={create}
                disabled={busy !== null || !plan?.ok}
                zest={{ visualOptions: { variant: 'standard' }, semanticType: 'save' }}>
                {busy === 'apply' ? 'Creating…' : 'Create this project'}
              </ZestButton>
              <p className={styles.finePrint}>Creating writes the project and its settings. It does not deploy.</p>
            </div>
          </>
        )}
      </section>
      </main>
    </ZestResponsiveLayout>
  );
}
