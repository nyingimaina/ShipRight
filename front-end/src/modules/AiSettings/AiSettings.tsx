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

// A preset is only a starting point: the address stays editable, and a model list is read from whatever is there.
const PROVIDER_PRESETS: Record<string, string> = {
  'openai-compatible': 'https://api.openai.com/v1',
  'opencode-go': 'https://opencode.ai/inference/go/openai/v1',
  ollama: 'http://localhost:11434/v1',
};

const foundOrEmpty = (options: string[], value: string) => (options.includes(value) ? value : '');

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
  const [modelOptions, setModelOptions] = useState<string[]>([]);
  const [loadingModels, setLoadingModels] = useState(false);
  const [modelNote, setModelNote] = useState<string | null>(null);
  const [typingModel, setTypingModel] = useState(false);
  const [changingExplain, setChangingExplain] = useState(false);
  const [creatingKey, setCreatingKey] = useState(false);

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
      const saved = await api.post<AiKey>('/api/ai/keys', {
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
      if (saved?.id) void testSavedKey(saved);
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

  const testSavedKey = async (key: AiKey) => {
    try {
      const result = await api.post<{ ok: boolean; models?: number; sample?: string; message?: string }>(
        `/api/ai/keys/${key.id}/test`, {});
      if (result.ok) {
        toast.success(result.models
          ? `${result.models} model${result.models === 1 ? '' : 's'} available${result.sample ? ` (for example ${result.sample})` : ''}.`
          : 'The provider answered.');
      } else {
        toast.error(result.message ?? 'The provider did not answer with a model list.');
      }
    } catch (e: any) {
      toast.error(e?.message ?? 'The provider could not be reached.');
    }
  };

  const chooseProvider = (value: string) => {
    setProvider(value);
    if (PROVIDER_PRESETS[value]) setBaseUrl(PROVIDER_PRESETS[value]);
    setModel('');
    setModelOptions([]);
    setModelNote(null);
    setTypingModel(false);
    // OpenCode Go publishes its catalogue, so show the choices at once instead of making the person press a button.
    if (value === 'opencode-go') void loadModels(PROVIDER_PRESETS[value], '', value);
  };

  async function loadModels(address = baseUrl, key = secret, providerId = provider) {
    if (!address.trim()) {
      setModelNote('Enter the provider address first.');
      return;
    }
    setLoadingModels(true);
    setModelNote(null);
    try {
      const result = await api.post<{ ok: boolean; models?: string[]; message?: string; warning?: string | null }>(
        '/api/ai/models/discover',
        { baseUrl: address.trim(), secret: key.trim() || null, provider: providerId.trim() || null },
      );
      const found = result?.models ?? [];
      if (!result?.ok) {
        setModelNote(result?.message ?? 'The provider did not return a model list. You can still type one.');
        return;
      }
      setModelOptions(found);
      setTypingModel(false);
      setModelNote([
        found.length
          ? `${found.length} model${found.length === 1 ? '' : 's'} found. Pick one below.`
          : 'The provider returned no models. You can still type one.',
        result.warning,
      ].filter(Boolean).join(' '));
      if (found.length > 0 && !found.includes(model)) setModel(found[0]);
    } catch (e: any) {
      setModelNote(e?.message ?? 'The provider could not be reached. You can still type a model.');
    } finally {
      setLoadingModels(false);
    }
  }

  const setExplain = async (on: boolean) => {
    setChangingExplain(true);
    try {
      await api.put('/api/ai/settings', { explain: on });
      setStatus((current) => (current ? { ...current, enabled: on } : current));
      toast.success(on ? 'Explanations are on.' : 'Explanations are off.');
    } catch (e: any) {
      toast.error(e?.message ?? 'ShipRight could not change that setting.');
    } finally {
      setChangingExplain(false);
    }
  };

  const ensureEncryptionKey = async () => {
    setCreatingKey(true);
    try {
      const result = await api.post<{ configured: boolean; problem?: string | null }>('/api/ai/encryption/ensure', {});
      if (result.configured) toast.success('The encryption key is ready.');
      else toast.error(result.problem ?? 'ShipRight could not create its encryption key.');
      await load();
    } catch (e: any) {
      toast.error(e?.message ?? 'ShipRight could not create its encryption key.');
    } finally {
      setCreatingKey(false);
    }
  };

  const encryptionNote = useMemo(() => {
    if (!status) return '';
    if (status.encryptionProblem) return status.encryptionProblem;
    if (!status.encryptionConfigured) return 'ShipRight can create the root key on this server, with one button.';
    if (status.encryptionSource === 'environment') return 'The root key comes from this deployment.';
    if (status.encryptionSource === 'server') return 'The root key is managed on this server and never leaves it. Each company gets its own data key from it.';
    return 'Each company gets its own data key from this root, so one company cannot read another’s key.';
  }, [status]);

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

        <label className={styles.toggle}>
          <input
            type="checkbox"
            checked={status?.enabled ?? false}
            disabled={changingExplain}
            onChange={(event) => setExplain(event.target.checked)}
          />
          <span>Explain failed deployments</span>
        </label>
        <span className={styles.muted}>
          Sends a redacted tail of the log to the model. Nothing it says is run.
        </span>

        <div className={styles.inline}>
          <span className={styles.muted}>{encryptionNote}</span>
          {!status?.encryptionConfigured && (
            <ZestButton onClick={ensureEncryptionKey} disabled={creatingKey} zest={{ buttonStyle: 'outline', visualOptions: { size: 'sm' } }}>
              {creatingKey ? 'Creating…' : 'Create encryption key'}
            </ZestButton>
          )}
        </div>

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
                    {key.scope} · {key.provider}{key.model ? ` · ${key.model}` : ''}
                    {key.baseUrl ? ` · ${key.baseUrl}` : ''} · {key.keyPrefix}
                    {key.disabled ? ' · switched off' : ''}
                  </span>
                </div>
                <div className={styles.rowActions}>
                  <ZestButton
                    onClick={() => testSavedKey(key)}
                    disabled={key.disabled}
                    zest={{ buttonStyle: 'outline', visualOptions: { size: 'sm' } }}
                  >
                    Test
                  </ZestButton>
                  <ZestButton
                    onClick={() => disable(key.id)}
                    disabled={key.disabled}
                    zest={{ buttonStyle: 'outline', semanticType: 'cancel', visualOptions: { size: 'sm' } }}
                  >
                    Switch off
                  </ZestButton>
                </div>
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
            <select className={styles.input} value={provider} onChange={(event) => chooseProvider(event.target.value)}>
              <option value="openai-compatible">OpenAI-compatible</option>
              <option value="opencode-go">OpenCode Go</option>
              <option value="ollama">Ollama</option>
            </select>
            {provider === 'opencode-go' && (
              <span className={styles.muted}>
                Use an API key from the OpenCode console, not your desktop sign-in.{' '}
                <a href="https://opencode.ai/v2/docs/console/go/" target="_blank" rel="noreferrer">Where to get it</a>
              </span>
            )}
          </label>

          <label className={styles.field}>
            <span className={styles.label}>Label</span>
            <input className={styles.input} value={label} onChange={(event) => setLabel(event.target.value)} placeholder="Team key" />
          </label>

          <label className={styles.field}>
            <span className={styles.label}>Base URL</span>
            <input className={styles.input} value={baseUrl} onChange={(event) => setBaseUrl(event.target.value)} />
          </label>

          <div className={styles.field}>
            <label className={styles.label} htmlFor="ai-model-input">Model</label>
            {modelOptions.length > 0 && !typingModel ? (
              <div className={styles.inline}>
                <select
                  id="ai-model-input"
                  className={styles.input}
                  value={foundOrEmpty(modelOptions, model)}
                  onChange={(event) => setModel(event.target.value)}
                >
                  <option value="">Choose a model…</option>
                  {modelOptions.map((option) => <option key={option} value={option}>{option}</option>)}
                </select>
                <ZestButton
                  onClick={() => { setTypingModel(true); setModel(''); }}
                  zest={{ buttonStyle: 'outline', visualOptions: { size: 'sm' } }}
                >
                  Other…
                </ZestButton>
              </div>
            ) : (
              <div className={styles.inline}>
                <input
                  id="ai-model-input"
                  className={styles.input}
                  value={model}
                  onChange={(event) => setModel(event.target.value)}
                  onFocus={() => setTypingModel(true)}
                  placeholder="Load the list, then pick one"
                />
                <ZestButton
                  onClick={loadModels}
                  disabled={loadingModels}
                  zest={{ buttonStyle: 'outline', visualOptions: { size: 'sm' } }}
                >
                  {loadingModels ? 'Loading…' : 'Load models'}
                </ZestButton>
              </div>
            )}
            {modelNote && <span className={styles.muted}>{modelNote}</span>}
          </div>

          <label className={styles.field}>
            <span className={styles.label}>Key</span>
            <input
              className={styles.input}
              type="password"
              value={secret}
              onChange={(event) => setSecret(event.target.value)}
              onBlur={(event) => { if (event.target.value.trim()) void loadModels(baseUrl, event.target.value, provider); }}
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
