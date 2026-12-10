import { useState, useEffect, useRef } from 'react';
import ZestButton from 'jattac.libs.web.zest-button';
import InfoTip from '@/shared/components/InfoTip';
import { api } from '@/shared/ApiService';
import moved from './SshKeySection.moved.module.css';

interface SshKeyStatus {
  exists: boolean;
  publicKey?: string;
  managedSshKey?: boolean;
  authorized?: boolean;
}

interface SavedKeyFile {
  id: string;
  name: string;
}

interface Props {
  projectId?: string;
  apiBase?: string;
  /** Server settings only: offer a saved key file as well as a password (R2). */
  allowSavedKeyFile?: boolean;
}

type AuthMode = 'password' | 'keyfile';

export default function SshKeySection({ projectId, apiBase: apiBaseProp, allowSavedKeyFile = false }: Props) {
  const apiBase = apiBaseProp ?? `/api/projects/${projectId}/ssh-key`;
  const [status, setStatus] = useState<SshKeyStatus | null>(null);
  const [generating, setGenerating] = useState(false);
  const [showAuthorize, setShowAuthorize] = useState(false);
  const [authorizing, setAuthorizing] = useState(false);
  const [mode, setMode] = useState<AuthMode>('password');
  const [password, setPassword] = useState('');
  const [port, setPort] = useState('22');
  const [keyFiles, setKeyFiles] = useState<SavedKeyFile[]>([]);
  const [selectedKeyFileId, setSelectedKeyFileId] = useState('');
  const [fieldErrors, setFieldErrors] = useState<{ password?: string; keyFileResourceId?: string }>({});
  const [notice, setNotice] = useState<{ text: string; isError: boolean } | null>(null);
  const authorizingRef = useRef(false);

  const loadStatus = async () => {
    try {
      setStatus(await api.get<SshKeyStatus>(`${apiBase}/status`));
    } catch { /* server not reachable yet */ }
  };

  useEffect(() => { loadStatus(); }, [apiBase]);

  // Saved key files are only fetched when the Authorize step is opened, so a closed step does no work (PERF-001).
  const loadKeyFiles = async () => {
    try {
      const res = await api.get<{ items: SavedKeyFile[] }>('/api/resources/key-files?page=1&pageSize=100');
      setKeyFiles(res.items ?? []);
    } catch {
      setKeyFiles([]);
    }
  };

  const openAuthorize = () => {
    setFieldErrors({});
    setShowAuthorize(true);
    if (allowSavedKeyFile) loadKeyFiles();
  };

  const handleGenerate = async () => {
    setGenerating(true);
    setNotice(null);
    try {
      await api.post(`${apiBase}/generate`, {});
      await loadStatus();
      setNotice({
        text: 'Managed key replaced. Authorize it on the server again — the previous authorization no longer applies.',
        isError: false,
      });
    } catch (e: any) {
      setNotice({
        text: e?.message
          ? `Key generation failed: ${e.message}`
          : 'Key generation failed. Ensure ssh-keygen is available on this machine.',
        isError: true,
      });
    } finally {
      setGenerating(false);
    }
  };

  const handleAuthorize = async () => {
    const errors: { password?: string; keyFileResourceId?: string } = {};
    if (mode === 'password' && !password) {
      errors.password = 'Enter the server password, or choose a saved key file.';
    }
    if (mode === 'keyfile' && !selectedKeyFileId) {
      errors.keyFileResourceId = 'Choose a saved key file.';
    }
    setFieldErrors(errors);
    if (Object.keys(errors).length > 0) return;
    if (authorizingRef.current) return;

    authorizingRef.current = true;
    setAuthorizing(true);
    setNotice(null);
    try {
      const payload = mode === 'keyfile'
        ? { mode: 'keyfile', keyFileResourceId: selectedKeyFileId, port: parseInt(port) || 22 }
        : { password, port: parseInt(port) || 22 };
      await api.post(`${apiBase}/authorize`, payload);
      setPassword('');
      setSelectedKeyFileId('');
      setShowAuthorize(false);
      setNotice({ text: 'Key authorized. ShipRight will use it for all future deployments.', isError: false });
      await loadStatus();
    } catch (e: any) {
      setNotice({
        text: e?.message
          ? `Authorization failed: ${e.message}`
          : 'Authorization failed. Check the password and ensure the server is reachable.',
        isError: true,
      });
    } finally {
      authorizingRef.current = false;
      setAuthorizing(false);
    }
  };

  const isActive = status?.authorized ?? status?.managedSshKey;

  return (
    <div className={moved.s1}>
      <p className={moved.s2}>
        Managed SSH Key
      </p>
      <p className={moved.s3}>
        ShipRight can generate and manage an Ed25519 key for this project.
        Authorize it once and you&apos;ll never be prompted again.
      </p>

      {status?.exists ? (
        <div>
          <div className={moved.s4}>
            <span className={moved.s5}>
              ● Key generated
            </span>
            {isActive && (
              <span className={moved.s6}>· Active for deployments</span>
            )}
            <ZestButton
              zest={{ visualOptions: { size: 'sm' }, buttonStyle: 'outline' }}
              onClick={handleGenerate}
              disabled={generating}
            >
              {generating ? 'Regenerating…' : 'Regenerate Key'}
            </ZestButton>
          </div>

          {status.publicKey && (
            <details className={moved.s7}>
              <summary className={moved.s8}>
                View public key (for manual setup)
              </summary>
              <textarea
                readOnly
                value={status.publicKey}
                rows={3}
                onClick={e => (e.target as HTMLTextAreaElement).select()}
                className={moved.s9}
              />
            </details>
          )}

          {showAuthorize ? (
            <div>
              {allowSavedKeyFile && (
                <div className={moved.s10}>
                  <label htmlFor="ssh-auth-mode" className={moved.s11}>
                    Authorize with
                  </label>
                  <select
                    id="ssh-auth-mode"
                    value={mode}
                    onChange={e => setMode(e.target.value as AuthMode)}
                    className={moved.s12}
                  >
                    <option value="password">Use server password</option>
                    <option value="keyfile">Use a saved key file</option>
                  </select>
                </div>
              )}

              {mode === 'keyfile' ? (
                <div className={moved.s10}>
                  <label htmlFor="ssh-key-file" className={moved.s11}>
                    Saved key file
                  </label>
                  <select
                    id="ssh-key-file"
                    value={selectedKeyFileId}
                    onChange={e => setSelectedKeyFileId(e.target.value)}
                    className={moved.s12}
                  >
                    <option value="">— Choose a saved key file —</option>
                    {keyFiles.map(k => <option key={k.id} value={k.id}>{k.name}</option>)}
                  </select>
                  {fieldErrors.keyFileResourceId && (
                    <p role="alert" className={moved.s13}>
                      {fieldErrors.keyFileResourceId}
                    </p>
                  )}
                </div>
              ) : (
                <div className={moved.s10}>
                  <p className={moved.s14}>
                    Enter your server password once — ShipRight will add its key and discard the password immediately.
                  </p>
                  <label htmlFor="ssh-auth-password" className={moved.s11}>
                    Server password
                  </label>
                  <input
                    id="ssh-auth-password"
                    type="password"
                    value={password}
                    onChange={e => setPassword(e.target.value)}
                    onKeyDown={e => e.key === 'Enter' && handleAuthorize()}
                    placeholder="Server password"
                    autoComplete="new-password"
                    className={moved.s12}
                  />
                  {fieldErrors.password && (
                    <p role="alert" className={moved.s13}>
                      {fieldErrors.password}
                    </p>
                  )}
                </div>
              )}

              <div className={moved.s10}>
                <label htmlFor="ssh-auth-port" className={moved.s11}>
                  Port
                </label>
                <input
                  id="ssh-auth-port"
                  type="number"
                  value={port}
                  onChange={e => setPort(e.target.value)}
                  placeholder="22"
                  className={moved.s15}
                />
              </div>

              <div className={moved.s16}>
                <ZestButton
                  zest={{ visualOptions: { variant: 'standard', size: 'sm' }, buttonStyle: 'solid', semanticType: 'save' }}
                  onClick={handleAuthorize}
                  disabled={authorizing}
                >
                  {authorizing ? 'Authorizing…' : 'Authorize'}
                </ZestButton>
                <ZestButton
                  zest={{ visualOptions: { size: 'sm' }, buttonStyle: 'outline', semanticType: 'cancel' }}
                  onClick={() => { setShowAuthorize(false); setPassword(''); setSelectedKeyFileId(''); }}
                >
                  Cancel
                </ZestButton>
              </div>

              {allowSavedKeyFile && (
                <InfoTip title="Using an EC2 server?" id="ec2-key-tip">
                  {`1. A new Linux EC2 server is created without a password.\n2. When the instance was created, Amazon gave you a .pem key file that you downloaded once.\n3. No longer have it? Open the AWS Console, go to EC2 then Key Pairs. A key can only be downloaded at creation, so create a new key pair and attach it to the instance.\n4. Add that .pem under Resources then Key files.\n5. Come back here and pick it to authorize.\nOther cloud providers (Azure, GCP, DigitalOcean) are coming later.`}
                </InfoTip>
              )}
            </div>
          ) : (
            <ZestButton
              zest={{ visualOptions: { size: 'sm' }, buttonStyle: 'outline' }}
              onClick={openAuthorize}
            >
              Authorize on Server
            </ZestButton>
          )}
        </div>
      ) : (
        <ZestButton
          zest={{ visualOptions: { size: 'sm' }, buttonStyle: 'outline' }}
          onClick={handleGenerate}
          disabled={generating}
        >
          {generating ? 'Generating…' : 'Generate SSH Key'}
        </ZestButton>
      )}

      {notice && (
        <p style={{ marginTop: 12, fontSize: 12, color: notice.isError ? '#FF6B6B' : '#4CAF50' }}>
          {notice.text}
        </p>
      )}
    </div>
  );
}
