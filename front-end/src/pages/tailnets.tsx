import Head from 'next/head';
import { useEffect, useState } from 'react';
import toast from 'react-hot-toast';
import AppShell from '@/modules/AppShell/AppShell';
import InfoTip from '@/shared/components/InfoTip';
import TailscaleSetupGuide from '@/modules/Tailscale/setup/TailscaleSetupGuide';
import ZestButton from 'jattac.libs.web.zest-button';
import ZestTextbox from 'jattac.libs.web.zest-textbox';
import { api } from '@/shared/ApiService';
import styles from './Styles/Tailnets.module.css';
import { useConfirm } from '@/shared/components/ui/confirm';

const ADMIN = 'https://console.tailscale.com';
const LINKS = {
  keys: `${ADMIN}/admin/settings/keys`,
  oauth: `${ADMIN}/admin/settings/trust-credentials`,
  acls: `${ADMIN}/admin/acls`,
  general: `${ADMIN}/admin/settings/general`,
  machines: `${ADMIN}/admin/machines`,
};

function DeepLink({ href, children }: { href: string; children: React.ReactNode }) {
  return (
    <a className={styles.deepLink} href={href} target="_blank" rel="noreferrer">
      {children} <span aria-hidden="true">↗</span>
    </a>
  );
}

interface Tailnet {
  id: string;
  name: string;
  tailnet: string;
  tags: string;
  hasAuthKey: boolean;
  hasOAuthClient: boolean;
  oauthClientId: string | null;
  authKeyMasked: string | null;
  oauthClientSecretMasked: string | null;
  usesSystem: boolean;
  online: boolean;
  status: string;
  socksPort: number;
  modifiedAt: string;
}

interface Elevation {
  windows: boolean;
  isAdmin: boolean;
  canRestart: boolean;
}

const emptyForm = {
  id: '',
  name: '',
  tailnet: '-',
  authKey: '',
  oauthClientId: '',
  oauthClientSecret: '',
  tags: 'tag:shipright',
  clearAuthKey: false,
  clearOAuthClient: false,
};

export default function TailnetsPage() {
  const confirm = useConfirm();
  const [items, setItems] = useState<Tailnet[]>([]);
  const [form, setForm] = useState(emptyForm);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [elevation, setElevation] = useState<Elevation | null>(null);
  const [restarting, setRestarting] = useState(false);

  const load = () => api.get<Tailnet[]>('/api/tailnets')
    .then(setItems)
    .catch(() => toast.error('Could not load Tailscale networks.'));

  useEffect(() => {
    load();
    api.get<Elevation>('/api/system/elevation').then(setElevation).catch(() => undefined);
  }, []);

  const restartAsAdmin = async () => {
    setRestarting(true);
    setError('');
    try {
      await api.post('/api/system/restart-elevated', {});
      toast.success('Restarting ShipRight as administrator…');
    } catch (e) {
      setError((e as Error).message || 'ShipRight could not restart as administrator.');
      setRestarting(false);
    }
  };

  const editing = form.id ? items.find(item => item.id === form.id) : undefined;

  const set = (key: keyof typeof form, value: string | boolean) => setForm(prev => ({ ...prev, [key]: value }));

  const startEdit = (item: Tailnet) => {
    setError('');
    setForm({
      ...emptyForm,
      id: item.id,
      name: item.name,
      tailnet: item.tailnet,
      tags: item.tags,
      oauthClientId: item.oauthClientId ?? '',
    });
  };

  const cancelEdit = () => {
    setError('');
    setForm(emptyForm);
  };

  const save = async () => {
    setBusy(true); setError('');
    if (form.authKey.trim().toLowerCase().startsWith('tskey-client-')) {
      setError('That is an OAuth client secret, not an auth key. Put it in OAuth client secret, and the client ID in OAuth client ID.');
      setBusy(false);
      return;
    }
    try {
      await api.post('/api/tailnets', form);
      const edited = !!form.id;
      setForm(emptyForm);
      toast.success(edited ? 'Tailscale network updated.' : 'Tailscale network saved.');
      await load();
    } catch (e) {
      setError((e as Error).message || 'Could not save the Tailscale network.');
    } finally { setBusy(false); }
  };

  const start = async (item: Tailnet) => {
    setError('');
    try {
      await api.post(`/api/tailnets/${item.id}/start`, {});
      toast.success(`${item.name} is online.`);
      await load();
    } catch (e) {
      setError((e as Error).message || 'Could not bring the Tailscale network online.');
    }
  };

  const stop = async (item: Tailnet) => {
    await api.post(`/api/tailnets/${item.id}/stop`, {}).catch(() => undefined);
    await load();
  };

  const test = async (item: Tailnet) => {
    try {
      const r = await api.post<{ online: boolean }>('/api/tailnets/' + item.id + '/test', {});
      toast[r.online ? 'success' : 'error'](r.online ? `${item.name} is online.` : `${item.name} is offline.`);
      await load();
    } catch (e) {
      toast.error((e as Error).message || 'Could not test the Tailscale network.');
    }
  };

  const remove = async (item: Tailnet) => {
    if (!await confirm({
      title: `Remove Tailscale network '${item.name}'?`,
      points: ['Servers reached through it can no longer be reached until you add it again.'],
      confirmLabel: 'Remove', danger: true,
    })) return;
    await api.delete(`/api/tailnets/${item.id}`);
    await load();
  };

  return (
    <>
      <Head><title>ShipRight - Tailscale</title></Head>
      <AppShell>
        <header className={styles.header}>
          <div>
            <h1 className={styles.heading}>Tailscale networks</h1>
            <p className={styles.sub}>Give tenants an optional private network for their servers. ShipRight joins as an unprivileged userspace node.</p>
          </div>
          <ZestButton onClick={load} zest={{ buttonStyle: 'outline', semanticType: 'refresh' }}>Refresh</ZestButton>
        </header>

        <TailscaleSetupGuide defaultOpen={false} />

        {elevation?.windows && !elevation.isAdmin && (
          <section className={styles.elevation} role="alert">
            <div>
              <strong>Administrator rights are needed for Tailscale on Windows.</strong>
              <p>
                Windows only lets an elevated app keep Tailscale&apos;s node state. Restart ShipRight as
                administrator, then press Test again.
              </p>
            </div>
            <ZestButton onClick={restartAsAdmin} disabled={restarting} zest={{ semanticType: 'submit', visualOptions: { variant: 'standard' } }}>
              {restarting ? 'Restarting…' : 'Restart as administrator'}
            </ZestButton>
          </section>
        )}

        <div className={styles.grid}>
          {items.length === 0 && (
            <p className={styles.empty}>
              No Tailscale networks yet.{' '}
              <a className={styles.deepLink} href="#tailscale-setup">Open the setup guide</a> to connect one.
            </p>
          )}
          {items.map(item => (
            <article key={item.id} className={styles.card}>
              <div className={styles.cardTop}>
                <div>
                  <h2>{item.name}</h2>
                  <p>{item.tailnet === '-' ? 'Default tailnet' : item.tailnet}</p>
                </div>
                <span className={item.online ? styles.online : styles.offline}>{item.online ? 'Online' : 'Offline'}</span>
              </div>
              <p className={styles.meta}>
                {item.hasAuthKey ? `Auth key ${item.authKeyMasked ?? 'stored'}` : 'No auth key'}
                {item.hasOAuthClient
                  ? ` · OAuth client ${item.oauthClientId ?? 'stored'}${item.oauthClientSecretMasked ? ` · secret ${item.oauthClientSecretMasked}` : ''}`
                  : ''}
              </p>
              <p className={styles.meta}>{item.tags}</p>
              <p className={styles.meta}>
                {item.usesSystem
                  ? (item.online ? 'Using the installed Tailscale app' : 'The installed Tailscale app is not connected')
                  : item.socksPort > 0 ? `SOCKS5 127.0.0.1:${item.socksPort}` : 'Not running'}
              </p>
              <div className={styles.actions}>
                {!item.usesSystem && (
                  <ZestButton onClick={() => start(item)} zest={{ semanticType: 'next', visualOptions: { size: 'sm' } }}>Start</ZestButton>
                )}
                <ZestButton onClick={() => test(item)} zest={{ buttonStyle: 'outline', semanticType: 'refresh', visualOptions: { size: 'sm' } }}>Test</ZestButton>
                <ZestButton onClick={() => startEdit(item)} zest={{ buttonStyle: 'outline', semanticType: 'edit', visualOptions: { size: 'sm' } }}>Edit</ZestButton>
                {!item.usesSystem && (
                  <ZestButton onClick={() => stop(item)} zest={{ buttonStyle: 'text', semanticType: 'close', visualOptions: { size: 'sm' } }}>Stop</ZestButton>
                )}
                <ZestButton onClick={() => remove(item)} zest={{ buttonStyle: 'text', semanticType: 'delete', visualOptions: { size: 'sm', variant: 'danger' } }}>Remove</ZestButton>
              </div>
            </article>
          ))}
        </div>

        <section className={styles.formCard}>
          <h2>{form.id ? `Edit ${form.name || 'tailnet'}` : 'Connect a tailnet'}</h2>
          <p className={styles.note}>
            Use an auth key, or a Tailscale OAuth client with device-creation access. If your tailnet signs in with Google,
            authorize the OAuth client in Tailscale Admin; Google sign-in itself is handled by Tailscale.
          </p>
          {elevation?.windows && (
            <p className={styles.note}>
              On Windows, ShipRight uses the Tailscale app already installed on this computer. Open Tailscale, connect
              it to this tailnet, then press Save. No auth key or OAuth client is needed here.
            </p>
          )}
          {form.id && (
            <p className={styles.editingNote}>
              Editing an existing network. Leave the secret fields blank to keep the stored values.
            </p>
          )}

          <InfoTip title="New to Tailscale? Start here" id="tailscale-setup">
            <ol className={styles.steps}>
              <li>
                Sign in at <DeepLink href={ADMIN}>console.tailscale.com</DeepLink>. The tailnet name is shown at the
                top of the admin console (for a solo plan it is the email you signed up with). You can leave the
                Tailnet field as <code>-</code>.
              </li>
              <li>
                Open <DeepLink href={LINKS.keys}>Settings → Keys</DeepLink> and choose <strong>Generate auth key</strong>.
                Tick <strong>Reusable</strong> if you want it to survive restarts, and add the tag below.
                The key starts with <code>tskey-auth-</code>.
              </li>
              <li>
                Prefer no long-lived key? Create a <DeepLink href={LINKS.oauth}>trust credential (OAuth client)</DeepLink> with
                <strong> Auth keys</strong> (read &amp; write). ShipRight then mints a short-lived key each time it joins.
              </li>
              <li>
                Allow the node to reach your servers: add <code>tag:shipright</code> to
                <DeepLink href={LINKS.acls}>Access controls → tagOwners</DeepLink>, then grant it port 22 on the
                servers it should manage.
              </li>
              <li>
                Paste the key (or OAuth client) below, press <strong>Save network</strong>, then <strong>Start</strong>.
                The card turns <strong>Online</strong> when the node has joined.
              </li>
            </ol>
          </InfoTip>

          <div className={styles.fields}>
            <div className={styles.fieldGroup}>
              <label>Name<ZestTextbox value={form.name} onChange={e => set('name', e.target.value)} placeholder="Acme production" zest={{ stretch: true }} /></label>
              <p className={styles.fieldHelp}>Just a label inside ShipRight, for example the company or environment.</p>
            </div>

            <div className={styles.fieldGroup}>
              <label>Tailnet<ZestTextbox value={form.tailnet} onChange={e => set('tailnet', e.target.value)} placeholder="example.com or -" zest={{ stretch: true }} /></label>
              <p className={styles.fieldHelp}>
                Leave as <code>-</code> to use the credential&apos;s default tailnet. Otherwise use the name from
                {' '}<DeepLink href={LINKS.general}>Settings → General</DeepLink> — for a solo plan that is the
                email you signed up with, not a <code>.ts.net</code> device name.
              </p>
              <InfoTip title="Which tailnet name do I use?" id="tailnet-name">
                The tailnet name is shown at the top of the admin console. Organizations usually see a domain such as
                <code> example.com</code>; solo plans see the signup email. A machine name like
                <code> my-server.tail1234.ts.net</code> is not a tailnet and will be rejected.
              </InfoTip>
            </div>

            <div className={styles.fieldGroup}>
              <label>Auth key<ZestTextbox type="password" value={form.authKey} onChange={e => set('authKey', e.target.value)} placeholder="tskey-auth-…" zest={{ stretch: true }} /></label>
              <p className={styles.fieldHelp}>
                <DeepLink href={LINKS.keys}>Open Settings → Keys</DeepLink> → <strong>Generate auth key</strong>.
                Give it the tag <code>tag:shipright</code>, then copy the <code>tskey-auth-…</code> value.
              </p>
              {form.authKey.trim().toLowerCase().startsWith('tskey-client-') && (
                <p role="alert" className={styles.error}>
                  That is an OAuth client secret, not an auth key. Put it in <strong>OAuth client secret</strong> and
                  the client ID in <strong>OAuth client ID</strong>.
                </p>
              )}
              <InfoTip title="Auth key or OAuth client?" id="key-or-oauth">
                An auth key is one value and is the simplest option. An OAuth client is a client ID and secret;
                ShipRight exchanges them for a short-lived key whenever it joins, so there is no long-lived key to rotate.
                Use one or the other, not both.
              </InfoTip>
            </div>

            <div className={styles.fieldGroup}>
              <label>OAuth client ID<ZestTextbox value={form.oauthClientId} onChange={e => set('oauthClientId', e.target.value)} placeholder="Optional" zest={{ stretch: true }} /></label>
              <p className={styles.fieldHelp}>
                <DeepLink href={LINKS.oauth}>Open Settings → Trust credentials</DeepLink> → <strong>Generate trust credential</strong>,
                scope <strong>Auth keys</strong> (read &amp; write), and select at least one tag
                (<code>tag:shipright</code>) — Tailscale requires it. Leave blank if you pasted an auth key.
              </p>
            </div>

            <div className={styles.fieldGroup}>
              <label>OAuth client secret<ZestTextbox type="password" value={form.oauthClientSecret} onChange={e => set('oauthClientSecret', e.target.value)} placeholder="Optional" zest={{ stretch: true }} /></label>
              <p className={styles.fieldHelp}>
                Shown once, next to the client ID. It is stored encrypted and never shown again.
              </p>
              <InfoTip title="OAuth still says “not found”?" id="oauth-not-found">
                Tailscale returns 404 when the credential cannot see the tailnet. In Trust credentials, select
                <strong> Auth keys</strong> (Write) <em>and at least one tag</em> (<code>tag:shipright</code>) — the tag
                is mandatory for this scope. OAuth clients must be owned by the tailnet, not by an individual user.
                If it still fails, switch to a tagged auth key: it takes a few seconds and avoids this API entirely.
              </InfoTip>
            </div>

            <div className={styles.fieldGroup}>
              <label>Tags<ZestTextbox value={form.tags} onChange={e => set('tags', e.target.value)} placeholder="tag:shipright" zest={{ stretch: true }} /></label>
              <p className={styles.fieldHelp}>
                The tag the node joins with. It must be listed under
                {' '}<DeepLink href={LINKS.acls}>Access controls → tagOwners</DeepLink>.
              </p>
              <InfoTip title="Why does the tag matter?" id="tailscale-tags">
                Tailscale uses tags to decide what a machine may reach. Add <code>tag:shipright</code> to
                <strong> tagOwners</strong>, then grant that tag access to your servers (port 22) in the same file.
                If the tag is missing, the node joins but every connection is refused.
              </InfoTip>
            </div>
          </div>

          {editing && (
            <div className={styles.storedCredentials}>
              <span>
                Stored: {editing.hasAuthKey ? `auth key ${editing.authKeyMasked ?? ''}` : 'no auth key'}
                {' · '}
                {editing.hasOAuthClient
                  ? `OAuth client ${editing.oauthClientId ?? ''}${editing.oauthClientSecretMasked ? ` (secret ${editing.oauthClientSecretMasked})` : ''}`
                  : 'no OAuth client'}
              </span>
              <div className={styles.clearRow}>
                {editing.hasAuthKey && (
                  <label>
                    <input
                      type="checkbox"
                      checked={form.clearAuthKey}
                      onChange={e => set('clearAuthKey', e.target.checked)}
                    />
                    Remove stored auth key
                  </label>
                )}
                {editing.hasOAuthClient && (
                  <label>
                    <input
                      type="checkbox"
                      checked={form.clearOAuthClient}
                      onChange={e => set('clearOAuthClient', e.target.checked)}
                    />
                    Remove stored OAuth client
                  </label>
                )}
              </div>
            </div>
          )}

          {error && <p role="alert" className={styles.error}>{error}</p>}
          <div className={styles.formActions}>
            <ZestButton onClick={save} disabled={busy} zest={{ semanticType: 'save', visualOptions: { variant: 'standard' } }}>
              {busy ? 'Saving.' : form.id ? 'Save changes' : 'Save network'}
            </ZestButton>
            {form.id && (
              <ZestButton onClick={cancelEdit} zest={{ buttonStyle: 'outline', semanticType: 'cancel' }}>
                Cancel
              </ZestButton>
            )}
          </div>
        </section>

        <p className={styles.note}>
          The setup guide above has every rule, deep link and copy button in one place — including the exact
          <code> tagOwners</code>, <code>grants</code> and <code>ssh</code> snippets.
        </p>
      </AppShell>
    </>
  );
}
