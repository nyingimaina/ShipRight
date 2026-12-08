import { useState } from 'react';
import ZestButton from 'jattac.libs.web.zest-button';
import { api } from '@/shared/ApiService';
import styles from './Styles/DirectDeploy.module.css';

export interface GitSeedResult {
  mode: string;
  branch: string;
  commit: string;
  path: string;
  pullRequestUrl?: string | null;
}

interface Props {
  url: string;
  path: string;
  content: string;
  branch: string;
  projectName: string;
  token: string;
  credentialResourceId: string;
  onDone: (result: GitSeedResult) => void;
  onCancel: () => void;
}

const errorText = (e: unknown, fallback: string): string => {
  const message = (e as { message?: string })?.message;
  return message || fallback;
};

/**
 * Adds the generated compose file to the repository. A pull request on a new branch is the default; a direct commit is
 * a second, explicit choice. The pane never hides the token requirement or the possibility of branch protection.
 */
export default function SeedComposePane({
  url, path, content, branch, projectName, token, credentialResourceId, onDone, onCancel,
}: Props) {
  const [mode, setMode] = useState<'PullRequest' | 'Commit'>('PullRequest');
  const [message, setMessage] = useState(`Add ${path} for ${projectName || 'this project'}`);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const hasCredential = !!token.trim() || !!credentialResourceId;
  const submit = async () => {
    if (!hasCredential) { setError('A token with write access is needed. Paste one on the Repository step.'); return; }
    setBusy(true); setError(null);
    try {
      const result = await api.post<GitSeedResult>('/api/git/seed', {
        url, path, content, branch, commitMessage: message, mode,
        token: token.trim() || null,
        credentialResourceId: credentialResourceId || null,
      });
      onDone(result);
    } catch (e) {
      setError(errorText(e, 'ShipRight could not add the file to that repository.'));
    } finally { setBusy(false); }
  };

  return (
    <div className={styles.paneBody}>
      <p className={styles.paneLead}>
        Add <code>{path}</code> to <strong>{url}</strong> so the server has something to build.
      </p>

      <div role="radiogroup" aria-label="How to add the file">
        <label className={styles.checkRow}>
          <input type="radio" name="seed-mode" checked={mode === 'PullRequest'}
            onChange={() => setMode('PullRequest')} />
          <span>Open a pull request <span className={styles.meta}>(recommended)</span></span>
        </label>
        <p className={styles.hint}>A new branch and a pull request. Nothing changes on {branch} until you merge it.</p>
        <label className={styles.checkRow}>
          <input type="radio" name="seed-mode" checked={mode === 'Commit'}
            onChange={() => setMode('Commit')} />
          <span>Commit directly to {branch}</span>
        </label>
        <p className={styles.hint}>Only if the branch allows it. ShipRight still refuses to overwrite an existing file.</p>
      </div>

      <div>
        <label className={styles.fieldLabel} htmlFor="seed-message">Commit message</label>
        <input id="seed-message" className={styles.input} value={message}
          onChange={e => setMessage(e.target.value)} />
      </div>

      <details>
        <summary className={styles.networkAdvanced}>Show the file</summary>
        <pre className={styles.pre}>{content}</pre>
      </details>

      {!hasCredential && (
        <p className={styles.error}>
          No write token is available. Go back to the Repository step and paste a token with Contents: write
          (and Pull requests: write for a pull request).
        </p>
      )}
      {error && <p className={styles.error} role="alert">{error}</p>}

      <div className={styles.footer}>
        <ZestButton onClick={submit} disabled={busy || !hasCredential}
          zest={{ visualOptions: { variant: 'standard' }, semanticType: 'save' }}>
          {busy ? 'Adding…' : mode === 'PullRequest' ? 'Add and open pull request' : `Commit to ${branch}`}
        </ZestButton>
        <ZestButton onClick={onCancel} zest={{ buttonStyle: 'outline', semanticType: 'cancel' }}>Cancel</ZestButton>
      </div>
    </div>
  );
}
