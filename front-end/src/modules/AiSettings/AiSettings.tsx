import { useEffect, useMemo, useState } from 'react';
import toast from 'react-hot-toast';
import ZestButton from 'jattac.libs.web.zest-button';
import { api } from '@/shared/ApiService';
import type { AiKey, AiModelTool, AiStatus } from '@/shared/types/IAi';
import styles from './AiSettings.module.css';

interface Me {
  user?: { id?: string; companyId?: string };
}

type Scope = 'company' | 'project' | 'user';

export default function AiSettings() {
  const [status, setStatus] = useState<AiStatus | null>(null);
  const [keys, setKeys] = useState<AiKey[]>([]);
  const [models, setModels] = useState<AiModelTool[]>([]);
  const [me, setMe] = useState<Me['user']>(undefined);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  const [scope, setScope] = useState<Scope>('company');
  const [scopeId, setScopeId] = useState('');
  const [provider, setProvider] = useState('openai-compatible');
  const [label, setLabel] = useState('');
  const [baseUrl, setBaseUrl] = useState('https://api.openai.com/v1');
  const [model, setModel] = useState('gpt-4o-mini');
  const [secret, setSecret] = useState('');
  const [saving, setSaving] = useState(false);

  const [prompt, setPrompt] = useState('Reply with the single word: ok.');
  const [answer, setAnswer] = useState<string | null>(null);
  const [testing, setTesting] = useState(false);

  const load = async () => {
    setError(null);
    try {
      const [nextStatus, nextKeys, nextModels, nextMe] = await Promise.all([
        api.get<AiStatus>('/api/ai/status'),
        api.get<AiKey[]>('/api/ai/keys'),
        api.get<{ tools: AiModelTool[] }>('/api/ai/models'),
        api.get<Me>('/api/auth/me'),
      ]);
      setStatus(nextStatus);
      setKeys(nextKeys ?? []);
      setModels(nextModels?.tools ?? []);
      setMe(nextMe?.user);
    } catch (e: any) {
      setError(e?.message ?? 'ShipRight could not read the AI settings.');
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => {
    void load();
  }, []);

  const ownerHint = useMemo(() => {
    if (scope === 'company') return me?.companyId ?? '';
    if (scope === 'user') return me?.id ?? '';
    return '';
  }, [scope, me]);

  useEffect(() => {
    setScopeId(scope === 'company' ? '' : ownerHint);
  }, [scope, ownerHint]);

  const create = async () => {
    const owner = scope === 'company' ? me?.companyId ?? '' : scopeId.trim();
    if (!owner) {
      toast.error('Choose who this key belongs to.');
      return;
    }
    if (!secret.trim()) {
      toast.error('Paste the key.');
      return;
    }

    setSaving(true);
    try {
      await api.post('/api/ai/keys', {
        scope,
        scopeId: owner,
        provider: provider.trim(),
        label: label.trim() || provider.trim(),
        baseUrl: baseUrl.trim(),
        model: model.trim(),
        secret: secret.trim(),
      });
      setSecret('');
      toast.success('Key saved.');
      await load();
    } catch (e: any) {
      toast.error(e?.message ?? 'ShipRight could not save that key.');
    } finally {
      setSaving(false);
    }
  };

  const disable = async (id: string) => {
    try {
      await api.delete(`/api/ai/keys/${id}`);
      toast.success('Key switched off.');
      await load();
    } catch (e: any) {
      toast.error(e?.message ?? 'ShipRight could not switch that key off.');
    }
  };

  const test = async () => {
    setTesting(true);
    setAnswer(null);
    try {
      const result = await api.post<{ ok: boolean; text?: string; message?: string; via?: string }>(
        '/api/ai/test',
        { prompt },
      );
      setAnswer(result.ok ? `${result.text}${result.via ? ` — via ${result.via}` : ''}` : result.message ?? 'It did not answer.');
    } catch (e: any) {
      setAnswer(e?.message ?? 'The test could not run.');
    } finally {
      setTesting(false);
    }
  };

  if (loading) return <section className={styles.wrap}><p className={styles.muted}>Checking the AI layer…</p></section>;

  return (
    <section className={styles.wrap}>
      <header>
        <h1 className={styles.title}>AI</h1>
        <p className={styles.lead}>
          Hakiri explains a failed deployment in words. It never deploys, edits files or runs a command. Keys are
          encrypted before they are stored and are never shown again.
        </p>
      </header>

      {error && <div className={styles.problem} role="alert">{error}</div>}

      <div className={styles.card}>
        <div className={styles.badges}>
          <span className={status?.enabled ? styles.ok : styles.off}>
            {status?.enabled ? 'Explanations on' : 'Explanations off'}
          </span>
          <span className={status?.encryptionConfigured ? styles.ok : styles.off}>
            {status?.encryptionConfigured ? 'Encryption configured' : 'Encryption key missing'}
          </span>
          <span className={status?.ready ? styles.ok : styles.off}>
            {status?.ready ? 'A tool is ready' : 'No tool ready'}
          </span>
        </div>
        <p className={styles.muted}>{status?.summary ?? 'No AI tool was detected.'}</p>
        <div className={styles.inline}>
          <label className={styles.field}>
            <span className={styles.label}>Prompt</span>
            <input className={styles.input} value={prompt} onChange={(event) => setPrompt(event.target.value)} />
          </label>
          <ZestButton onClick={test} disabled={testing} zest={{ semanticType: 'submit', visualOptions: { variant: 'standard' } }}>
            {testing ? 'Testing…' : 'Test the AI'}
          </ZestButton>
        </div>
        {answer && <p className={styles.answer} role="status">{answer}</p>}
      </div>

      <div className={styles.card}>
        <h2 className={styles.subtitle}>Keys</h2>
        <p className={styles.muted}>
          A person&apos;s own key wins, then the project&apos;s, then the company&apos;s. A switched-off key falls through.
        </p>

        {keys.length === 0 ? (
          <p className={styles.muted}>No key is stored yet. The environment is used instead.</p>
        ) : (
          <ul className={styles.list}>
            {keys.map((key) => (
              <li key={key.id} className={styles.row}>
                <div className={styles.rowMain}>
                  <span className={styles.label}>{key.label}</span>
                  <span className={styles.muted}>
                    {key.scope} · {key.provider}{key.model ? ` · ${key.model}` : ''} · {key.keyPrefix}
                    {key.disabled ? ' · switched off' : ''}
                  </span>
                </div>
                <ZestButton
                  onClick={() => disable(key.id)}
                  disabled={key.disabled}
                  zest={{ buttonStyle: 'outline', semanticType: 'cancel', visualOptions: { size: 'sm' } }}
                >
                  Switch off
                </ZestButton>
              </li>
            ))}
          </ul>
        )}

        <div className={styles.grid}>
          <label className={styles.field}>
            <span className={styles.label}>Scope</span>
            <select className={styles.input} value={scope} onChange={(event) => setScope(event.target.value as Scope)}>
              <option value="company">Company</option>
              <option value="project">Project</option>
              <option value="user">Person</option>
            </select>
          </label>

          {scope !== 'company' && (
            <label className={styles.field}>
              <span className={styles.label}>{scope === 'user' ? 'Person id' : 'Project id'}</span>
              <input className={styles.input} value={scopeId} onChange={(event) => setScopeId(event.target.value)} />
            </label>
          )}

          <label className={styles.field}>
            <span className={styles.label}>Provider</span>
            <select className={styles.input} value={provider} onChange={(event) => setProvider(event.target.value)}>
              <option value="openai-compatible">OpenAI-compatible</option>
              <option value="ollama">Ollama</option>
            </select>
          </label>

          <label className={styles.field}>
            <span className={styles.label}>Label</span>
            <input className={styles.input} value={label} onChange={(event) => setLabel(event.target.value)} placeholder="Team key" />
          </label>

          <label className={styles.field}>
            <span className={styles.label}>Base URL</span>
            <input className={styles.input} value={baseUrl} onChange={(event) => setBaseUrl(event.target.value)} />
          </label>

          <label className={styles.field}>
            <span className={styles.label}>Model</span>
            <input className={styles.input} value={model} onChange={(event) => setModel(event.target.value)} />
          </label>

          <label className={styles.field}>
            <span className={styles.label}>Key</span>
            <input
              className={styles.input}
              type="password"
              value={secret}
              onChange={(event) => setSecret(event.target.value)}
              autoComplete="off"
            />
          </label>
        </div>

        <ZestButton onClick={create} disabled={saving} zest={{ semanticType: 'submit', visualOptions: { variant: 'standard' } }}>
          {saving ? 'Saving…' : 'Save key'}
        </ZestButton>
      </div>

      <div className={styles.card}>
        <h2 className={styles.subtitle}>Models</h2>
        {models.length === 0 ? (
          <p className={styles.muted}>No tool reported the models it can run.</p>
        ) : (
          <ul className={styles.list}>
            {models.map((tool) => (
              <li key={tool.id} className={styles.row}>
                <div className={styles.rowMain}>
                  <span className={styles.label}>{tool.title}</span>
                  <span className={styles.muted}>
                    {tool.listsModels
                      ? (tool.error ?? `${tool.models.length} model${tool.models.length === 1 ? '' : 's'}`)
                      : 'cannot list its models'}
                  </span>
                </div>
                {tool.models.length > 0 && <code className={styles.models}>{tool.models.slice(0, 6).join(', ')}</code>}
              </li>
            ))}
          </ul>
        )}
      </div>
    </section>
  );
}
