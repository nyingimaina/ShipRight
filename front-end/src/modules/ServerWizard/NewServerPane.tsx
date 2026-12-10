import { useState } from 'react';
import ZestButton from 'jattac.libs.web.zest-button';
import { api } from '@/shared/ApiService';
import { IServerConfig } from '@/shared/types/IProject';
import { authorizedKeysCommand } from './wizardLogic';
import styles from './NewServerPane.module.css';

interface Props {
  onCreated: (server: IServerConfig) => void;
  onCancel: () => void;
}

const slug = (value: string) =>
  value.toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '') || 'app';

const suggestFolder = (username: string, name: string) =>
  username.trim() === 'root' ? `/root/${slug(name)}` : `/home/${username.trim()}/${slug(name)}`;

const messageOf = (e: unknown, fallback: string): string => {
  const list = Array.isArray(e) ? e : [e];
  const messages = (list as { message?: string }[]).map(x => x?.message).filter(Boolean);
  return messages.length > 0 ? messages.join('\n') : fallback;
};

/**
 * Records a new server and makes ShipRight's own key for it, without connecting, installing or deploying anything.
 * "Dry" is deliberate: the record exists now so both an app and a database can point at it, and the key is authorized
 * whenever the person is next on the server.
 */
export default function NewServerPane({ onCreated, onCancel }: Props) {
  const [name, setName] = useState('');
  const [host, setHost] = useState('');
  const [username, setUsername] = useState('ubuntu');
  const [folder, setFolder] = useState('');
  const [busy, setBusy] = useState<null | 'create' | 'key'>(null);
  const [error, setError] = useState<string | null>(null);
  const [created, setCreated] = useState<IServerConfig | null>(null);
  const [publicKey, setPublicKey] = useState('');

  const create = async () => {
    if (!name.trim()) { setError('Give this server a name you will recognise.'); return; }
    if (!host.trim()) { setError('Enter the server address.'); return; }
    if (!username.trim()) { setError('Enter the user ShipRight signs in as.'); return; }

    setBusy('create');
    setError(null);
    try {
      const server = await api.post<IServerConfig>('/api/servers', {
        name: name.trim(),
        host: host.trim(),
        username: username.trim(),
        sshKeyPath: '',
        remoteWorkingDir: folder.trim() || suggestFolder(username, name),
        rebuildScript: 'rebuild.sh',
        deployMode: 'GitCompose',
      });
      setCreated(server);
      await generateKey(server);
    } catch (e) {
      setError(messageOf(e, 'ShipRight could not save that server.'));
    } finally {
      setBusy(null);
    }
  };

  const generateKey = async (server: IServerConfig) => {
    if (!server.id) { setError('ShipRight could not read the saved server.'); return; }
    setBusy('key');
    setError(null);
    try {
      const key = await api.post<{ publicKey: string; keyPath: string }>(
        `/api/servers/${server.id}/ssh-key/generate`, {});
      setPublicKey(key.publicKey);
      setCreated({
        ...server,
        sshKeyPath: key.keyPath,
        managedSshKey: true,
        managedSshKeyAuthorized: false,
      });
    } catch (e) {
      setError(messageOf(e, 'The server is saved, but ShipRight could not make its key. Try again.'));
    } finally {
      setBusy(null);
    }
  };

  if (created && publicKey) {
    // The whole line, not just the key: a novice has a terminal (or a provider console) and nothing else to do.
    let command = publicKey;
    try { command = authorizedKeysCommand(publicKey); } catch { /* keep the key if the line cannot be built */ }

    return (
      <div className={styles.body}>
        <p className={styles.lead}>
          <strong>{created.name}</strong> is saved and ShipRight has its own key. Nothing has been installed or
          deployed.
        </p>

        <div>
          <span className={styles.label}>Give ShipRight access</span>
          <p className={styles.hint}>
            Copy this line, paste it into a terminal on the server (or your provider's web console), and press Enter.
            It adds ShipRight's key once; running it twice is safe.
          </p>
          <pre className={styles.key}>{command}</pre>
          <div className={styles.actions}>
            <ZestButton
              zest={{ buttonStyle: 'outline', visualOptions: { size: 'sm' }, semanticType: 'copy' }}
              onClick={() => { navigator.clipboard?.writeText(command); }}>
              Copy the command
            </ZestButton>
          </div>
          <details className={styles.details}>
            <summary>Just the key</summary>
            <pre className={styles.key}>{publicKey}</pre>
          </details>
          <p className={styles.hint}>
            Until you run it, checks and deploys will say the server is not reachable. The server's own page can test
            the connection afterwards.
          </p>
        </div>

        <div className={styles.actions}>
          <ZestButton onClick={() => onCreated(created)} zest={{ visualOptions: { variant: 'standard' }, semanticType: 'save' }}>
            Use this server
          </ZestButton>
          <ZestButton onClick={onCancel} zest={{ buttonStyle: 'outline', semanticType: 'cancel' }}>Cancel</ZestButton>
        </div>
      </div>
    );
  }

  return (
    <div className={styles.body}>
      <p className={styles.lead}>
        Record a server now and ShipRight makes its own key. Nothing is installed or deployed; the key is added on the
        server when you are ready, and the same server can run apps and databases.
      </p>

      <div>
        <label className={styles.label} htmlFor="ns-name">Name</label>
        <input id="ns-name" className={styles.input} value={name} autoFocus
          onChange={e => { setName(e.target.value); setError(null); }} placeholder="Prod" />
      </div>

      <div>
        <label className={styles.label} htmlFor="ns-host">Address</label>
        <input id="ns-host" className={styles.input} value={host}
          onChange={e => { setHost(e.target.value); setError(null); }} placeholder="203.0.113.10" />
      </div>

      <div className={styles.row}>
        <div className={styles.grow}>
          <label className={styles.label} htmlFor="ns-user">Sign-in user</label>
          <input id="ns-user" className={styles.input} value={username}
            onChange={e => { setUsername(e.target.value); setError(null); }} />
        </div>
        <div className={styles.grow}>
          <label className={styles.label} htmlFor="ns-folder">Folder on the server</label>
          <input id="ns-folder" className={styles.input} value={folder}
            onChange={e => setFolder(e.target.value)}
            placeholder={suggestFolder(username, name || 'app')} />
        </div>
      </div>

      {error && <p className={styles.error}>{error}</p>}

      <div className={styles.actions}>
        <ZestButton onClick={create} disabled={busy !== null}
          zest={{ visualOptions: { variant: 'standard' }, semanticType: 'save' }}>
          {busy === 'create' ? 'Saving…' : busy === 'key' ? 'Making the key…' : 'Save and make the key'}
        </ZestButton>
        {created && !publicKey && (
          <ZestButton onClick={() => generateKey(created)} disabled={busy !== null} zest={{ buttonStyle: 'outline' }}>
            Try the key again
          </ZestButton>
        )}
        <ZestButton onClick={onCancel} zest={{ buttonStyle: 'outline', semanticType: 'cancel' }}>
          Cancel
        </ZestButton>
      </div>
    </div>
  );
}
