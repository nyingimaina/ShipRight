import { useEffect, useMemo, useState } from 'react';
import ZestButton from 'jattac.libs.web.zest-button';
import toast from 'react-hot-toast';
import { api } from '@/shared/ApiService';
import type { GitInspection } from '@/shared/types/IBootstrap';
import type { JitConfig } from '@/modules/JitDeploy/jitDeploy';
import { composeFromDockerfiles, supportServicesFor } from '@/modules/DirectDeploy/wizard';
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
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    api.get<ConfigResponse>(`/api/jit/${projectId}/config`)
      .then(response => setCfg(response.config))
      .catch(() => setCfg(null));
  }, [projectId]);

  const check = async () => {
    if (!cfg?.repoUrl?.trim()) { setError('This project has no repository to check.'); return; }
    setBusy(true); setError(null);
    try {
      const found = await api.post<GitInspection>('/api/git/inspect', {
        url: cfg.repoUrl,
        branch: cfg.branch || null,
        credentialResourceId: cfg.credentialResourceId || null,
      });
      setInspection(found);
    } catch (e) {
      setError((e as { message?: string })?.message ?? 'ShipRight could not read the repository.');
    } finally { setBusy(false); }
  };

  const known = useMemo(
    () => new Set([...currentServiceNames, ...(cfg?.composeServices ?? []).map(service => service.name)]
      .map(name => name.toLowerCase())),
    [currentServiceNames, cfg?.composeServices]);
  const newServices = inspection?.services.filter(service => !known.has(service.name.toLowerCase())) ?? [];
  const suggested = useMemo(() => {
    if (!inspection) return '';
    return inspection.composeFiles.length === 0
      ? composeFromDockerfiles(inspection)
      : supportServicesFor(inspection).join('\n');
  }, [inspection]);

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

          {inspection.support.length > 0 && (
            <div>
              <span className={styles.label}>Supporting services the manifests prove</span>
              <ul className={styles.list}>
                {inspection.support.map(support => (
                  <li key={support.kind}><strong>{support.service}</strong> · {support.evidence}</li>
                ))}
              </ul>
            </div>
          )}

          {inspection.support.length === 0 && newServices.length === 0 && (
            <p className={styles.hint}>Nothing new was detected on {inspection.readBranch}.</p>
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
