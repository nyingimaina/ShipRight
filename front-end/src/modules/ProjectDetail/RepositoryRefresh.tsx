import { useEffect, useMemo, useState } from 'react';
import ZestButton from 'jattac.libs.web.zest-button';
import toast from 'react-hot-toast';
import { api } from '@/shared/ApiService';
import type { ComposeAnalysis, GitInspection } from '@/shared/types/IBootstrap';
import type { JitConfig } from '@/modules/JitDeploy/jitDeploy';
import { composeFromDockerfiles, mergeEnvText, parseEnv, supportKindLabel, supportServicesFor, withSupportChoices } from '@/modules/DirectDeploy/wizard';
import type { SupportChoice } from '@/modules/DirectDeploy/wizard';
import styles from './RepositoryRefresh.module.css';

interface Props {
  projectId: string;
  currentServiceNames: string[];
}

interface ConfigResponse {
  config: JitConfig;
}

/**
 * Re-reads the project's repository and shows what changed since it was set up: new buildable services, Dockerfiles,
 * and supporting services the manifests now prove. It never replaces the project's compose file; it offers the full
 * file when there is none, and the missing support blocks when there is one.
 */
export default function RepositoryRefresh({ projectId, currentServiceNames }: Props) {
  const [cfg, setCfg] = useState<JitConfig | null>(null);
  const [inspection, setInspection] = useState<GitInspection | null>(null);
  const [analysis, setAnalysis] = useState<ComposeAnalysis | null>(null);
  const [choices, setChoices] = useState<SupportChoice>({});
  const [envSaved, setEnvSaved] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    api.get<ConfigResponse>(`/api/jit/${projectId}/config`)
      .then(response => setCfg(response.config))
      .catch(() => setCfg(null));
  }, [projectId]);

  const check = async () => {
    if (!cfg?.repoUrl?.trim()) { setError('This project has no repository to check.'); return; }
    setBusy(true); setError(null); setEnvSaved(false);
    try {
      const found = await api.post<GitInspection>('/api/git/inspect', {
        url: cfg.repoUrl,
        branch: cfg.branch || null,
        credentialResourceId: cfg.credentialResourceId || null,
      });
      setInspection(found);
      const path = found.composeFiles[0] ?? cfg.composeFile;
      if (path) {
        const audit = await api.post<ComposeAnalysis>('/api/git/compose', {
          url: cfg.repoUrl,
          path,
          branch: found.readBranch || undefined,
          credentialResourceId: cfg.credentialResourceId || null,
        });
        setAnalysis(audit);
      } else {
        setAnalysis(null);
      }
    } catch (e) {
      setError((e as { message?: string })?.message ?? 'ShipRight could not read the repository.');
    } finally { setBusy(false); }
  };

  const known = useMemo(
    () => new Set([...currentServiceNames, ...(cfg?.composeServices ?? []).map(service => service.name)]
      .map(name => name.toLowerCase())),
    [currentServiceNames, cfg?.composeServices]);
  const shown = useMemo(
    () => (inspection ? withSupportChoices(inspection, choices) : null),
    [inspection, choices]);
  const newServices = inspection?.services.filter(service => !known.has(service.name.toLowerCase())) ?? [];
  const presentEnv = useMemo(() => parseEnv(cfg?.envText ?? ''), [cfg?.envText]);
  const missingEnv = useMemo(() => (analysis?.variables ?? []).filter(variable =>
    presentEnv[variable.name] === undefined && !variable.hasDefault), [analysis, presentEnv]);
  const envNames = analysis?.variables ?? [];
  const keptEnv = envNames.filter(variable => presentEnv[variable.name] !== undefined);

  const addEnvNames = async () => {
    if (!cfg || !analysis?.ok) return;
    setBusy(true); setError(null);
    try {
      // Re-read the latest settings first: another tab may have changed the compose file, key or env values.
      const latest = await api.get<ConfigResponse>(`/api/jit/${projectId}/config`);
      const next = mergeEnvText(latest.config.envText, analysis, shown?.support ?? []);
      const saved = await api.put<ConfigResponse>(`/api/jit/${projectId}/config`, { ...latest.config, envText: next });
      setCfg(saved.config);
      setEnvSaved(true);
      toast.success('Missing environment names added.');
    } catch (e) {
      setError((e as { message?: string })?.message ?? 'ShipRight could not save the environment names.');
    } finally { setBusy(false); }
  };
  const suggested = useMemo(() => {
    if (!shown) return '';
    return shown.composeFiles.length === 0
      ? composeFromDockerfiles(shown)
      : supportServicesFor(shown).join('\n');
  }, [shown]);

  if (!cfg?.repoUrl) return null;

  return (
    <div className={styles.card}>
      <div className={styles.head}>
        <div>
          <h3 className={styles.title}>Check the repository</h3>
          <p className={styles.hint}>See new Dockerfiles, services or supporting services since this project was set up.</p>
        </div>
        <ZestButton onClick={check} disabled={busy} zest={{ buttonStyle: 'outline', visualOptions: { size: 'sm' } }}>
          {busy ? 'Checking…' : 'Check now'}
        </ZestButton>
      </div>

      {error && <p className={styles.error}>{error}</p>}

      {inspection && (
        <div className={styles.results}>
          <p className={styles.meta}>
            Read from <strong>{inspection.readBranch}</strong>
            {inspection.readBranch === inspection.defaultBranch ? ' (default)' : ''} · {inspection.dockerfiles.length} Dockerfile
            {inspection.dockerfiles.length === 1 ? '' : 's'}
          </p>

          {newServices.length > 0 && (
            <div>
              <span className={styles.label}>New buildable services</span>
              <ul className={styles.list}>
                {newServices.map(service => (
                  <li key={service.name}><strong>{service.name}</strong> · {service.dockerfile} · {service.context}</li>
                ))}
              </ul>
            </div>
          )}

          {shown && shown.support.length > 0 && (
            <div>
              <span className={styles.label}>Supporting services the manifests prove</span>
              <ul className={styles.list}>
                {shown.support.map(support => (
                  <li key={support.service}>
                    <strong>{support.service}</strong>
                    {support.image ? ` · ${support.image}` : ''}
                    {' · '}{support.evidence}
                    {support.candidates && support.candidates.length > 1 && (
                      <label className={styles.pick}>
                        {support.kind ? 'Use ' : 'Which database? '}
                        <select className={styles.select} aria-label={`Database for ${support.service}`}
                          value={choices[support.service] ?? support.kind}
                          onChange={e => setChoices(prev => ({ ...prev, [support.service]: e.target.value }))}>
                          {!support.kind && <option value="">Choose the database</option>}
                          {support.candidates.map(candidate => (
                            <option key={candidate.kind} value={candidate.kind}>{supportKindLabel(candidate.kind)}</option>
                          ))}
                        </select>
                      </label>
                    )}
                  </li>
                ))}
              </ul>
              {shown.support.some(s => !s.kind) && (
                <p className={styles.hint}>
                  Pick the database your app uses; the block is written once you choose, never on a guess.
                </p>
              )}
            </div>
          )}

          {inspection.support.length === 0 && newServices.length === 0 && (
            <p className={styles.hint}>Nothing new was detected on {inspection.readBranch}.</p>
          )}

          {envNames.length > 0 && (
            <div>
              <span className={styles.label}>Environment names the compose file expects</span>
              <ul className={styles.list}>
                {envNames.map(variable => {
                  const set = presentEnv[variable.name] !== undefined;
                  return (
                    <li key={variable.name} className={styles.envLine}>
                      <span className={styles.envName}>{variable.name}</span>
                      {set
                        ? <span className={styles.chip}>Kept · value set</span>
                        : variable.hasDefault
                          ? <span className={styles.chipSoft}>Optional · compose has a default</span>
                          : <span className={styles.chipNew}>New · fill in</span>}
                      {variable.buildOnly && <span className={styles.meta}>read while the image is built</span>}
                    </li>
                  );
                })}
              </ul>
              <p className={styles.hint}>
                {keptEnv.length > 0
                  ? `${keptEnv.length} already set and kept as they are.`
                  : 'No compose names are set yet.'}
                {missingEnv.length > 0
                  ? ` ${missingEnv.length} new name${missingEnv.length === 1 ? '' : 's'} can be added; nothing is replaced.`
                  : ''}
              </p>
              {missingEnv.length > 0 && (
                <>
                  <div className={styles.actions}>
                    <ZestButton onClick={addEnvNames} disabled={busy || analysis?.ok === false}
                      zest={{ buttonStyle: 'outline', visualOptions: { size: 'sm' } }}>
                      {`Add ${missingEnv.length} missing name${missingEnv.length === 1 ? '' : 's'}`}
                    </ZestButton>
                    <details className={styles.preview}>
                      <summary className={styles.summary}>See what will be added</summary>
                      <pre className={styles.pre}>{missingEnv.map(variable => `${variable.name}=`).join('\n')}</pre>
                    </details>
                  </div>
                  {analysis?.ok === false && (
                    <p className={styles.error}>This compose file could not be parsed, so no names were added.</p>
                  )}
                </>
              )}
              {missingEnv.length === 0 && (
                <p className={styles.hint}>
                  All required names are already here.{envSaved ? ' Saved.' : ''}
                </p>
              )}
            </div>
          )}

          {suggested && (
            <div>
              <span className={styles.label}>
                {inspection.composeFiles.length === 0 ? 'A compose file for this branch' : 'Add these services to your compose file'}
              </span>
              <pre className={styles.pre}>{suggested}</pre>
              <div className={styles.actions}>
                <ZestButton zest={{ buttonStyle: 'outline', visualOptions: { size: 'sm' } }}
                  onClick={() => { navigator.clipboard?.writeText(suggested); toast.success('Copied.'); }}>
                  Copy
                </ZestButton>
                {inspection.composeFiles.length === 0 && (
                  <ZestButton zest={{ buttonStyle: 'outline', visualOptions: { size: 'sm' } }}
                    onClick={() => {
                      const url = URL.createObjectURL(new Blob([suggested], { type: 'text/yaml' }));
                      const link = document.createElement('a');
                      link.href = url; link.download = 'docker-compose.yml'; link.click();
                      URL.revokeObjectURL(url);
                    }}>
                    Download
                  </ZestButton>
                )}
              </div>
            </div>
          )}

          {inspection.notes.length > 0 && (
            <ul className={styles.notes}>{inspection.notes.map(note => <li key={note}>{note}</li>)}</ul>
          )}
        </div>
      )}
    </div>
  );
}
