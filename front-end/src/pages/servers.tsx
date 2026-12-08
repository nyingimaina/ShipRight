import Head from 'next/head';
import Link from 'next/link';
import Router from 'next/router';
import { useEffect, useState } from 'react';
import toast from 'react-hot-toast';
import { ZestResponsiveLayout } from 'jattac.libs.web.zest-responsive-layout';
import ZestButton from 'jattac.libs.web.zest-button';
import ZestTextbox from 'jattac.libs.web.zest-textbox';
import OverflowMenu from 'jattac.libs.web.overflow-menu';
import AppShell from '@/modules/AppShell/AppShell';
import { api } from '@/shared/ApiService';
import { useServerMode } from '@/shared/serverInfo';
import { IServerConfig, IProject, DeployMode } from '@/shared/types/IProject';
import SshKeySection from '@/modules/ProjectConfig/SshKeySection';
import BrowsePathField from '@/modules/FilePicker/BrowsePathField';
import ServerDeploySection from '@/modules/ServerDeploy/ServerDeploySection';
import ServerWizardLauncher, { requestConnectionFix } from '@/modules/ServerWizard/ServerWizardLauncher';
import MoveToCompanyDialog from '@/modules/Companies/MoveToCompanyDialog';
import { useAuthStore } from '@/shared/auth';
import styles from './Styles/Servers.module.css';

export type ServerInput = Omit<IServerConfig, 'id'> & { id?: string };
const emptyServer = (): ServerInput => ({
  name: '', host: '', username: 'ubuntu', sshKeyPath: '', baseDomain: '', tailnetId: '',
  remoteWorkingDir: '', rebuildScript: 'rebuild.sh', deployMode: 'GitScript' as DeployMode,
});

export default function ServersPage() {
  const detailHref = (s: IServerConfig) => `/servers/detail/?id=${s.id}`;
  const openDetail = (s: IServerConfig) => Router.push(detailHref(s));
  const [servers, setServers] = useState<IServerConfig[]>([]);
  const [projects, setProjects] = useState<IProject[]>([]);
  const [loading, setLoading] = useState(true);
  const [paneTarget, setPaneTarget] = useState<ServerInput | undefined>(undefined);
  const [moving, setMoving] = useState<IServerConfig | null>(null);
  const companyCount = useAuthStore((s) => s.user?.companies?.length ?? 1);

  const load = async () => {
    setLoading(true);
    try {
      const [s, p] = await Promise.all([
        api.get<IServerConfig[]>('/api/servers'),
        api.get<IProject[]>('/api/projects'),
      ]);
      setServers(s);
      setProjects(p);
    } catch { toast.error('Failed to load data.'); }
    finally { setLoading(false); }
  };

  useEffect(() => { load(); }, []);

  const openNew = () => setPaneTarget(emptyServer());
  const openEdit = (s: IServerConfig) => setPaneTarget(s);
  const closePane = () => setPaneTarget(undefined);

  const handleSave = async (input: ServerInput) => {
    if (input.id) {
      await api.put(`/api/servers/${input.id}`, input);
      toast.success('Server updated.');
    } else {
      await api.post('/api/servers', input);
      toast.success('Server created.');
    }
    closePane();
    load();
  };

  const handleDelete = async (s: IServerConfig) => {
    try {
      await api.delete(`/api/servers/${s.id}`);
      toast.success(`'${s.name || s.host}' deleted.`);
      setServers(prev => prev.filter(x => x.id !== s.id));
    } catch { toast.error('Failed to delete server.'); }
  };

  const projectsByServer = (serverId: string) =>
    projects.filter(p => p.serverId === serverId);

  const paneOpen = paneTarget !== undefined;

  return (
    <>
      <Head><title>ShipRight — Servers</title></Head>
      <AppShell>
        <ZestResponsiveLayout
          sidePaneWidth="480px"
          mobileBreakpointPx={720}
          enableBounceAnimation
          closeOnDesktopOverlayClick
          sidePane={{
            visible: paneOpen,
            title: paneTarget?.id ? `Edit: ${paneTarget.name || paneTarget.host}` : 'New Server',
            onClose: closePane,
            content: paneOpen ? (
              <ServerForm initial={paneTarget} onSave={handleSave} onCancel={closePane} />
            ) : undefined,
          }}
        >
          <header className={styles.header}>
            <h1 className={styles.heading}>Servers</h1>
            <div className={styles.actions}>
              <ServerWizardLauncher onFinished={load} />
              <ZestButton onClick={openNew}
                zest={{ visualOptions: { variant: 'standard' }, semanticType: 'add' }}>
                New Server
              </ZestButton>
            </div>
          </header>

          <div className={styles.grid}>
            {loading && [0, 1, 2].map(i => (
              <div key={i} className={`${styles.card} ${styles.skeletonCard}`}>
                <div className={`skeleton ${styles.skeletonTitle}`} />
                <div className={styles.skeletonChips}>
                  <div className={`skeleton ${styles.skeletonChip}`} />
                </div>
                <div className={`skeleton ${styles.skeletonLink}`} />
              </div>
            ))}
            {!loading && servers.map(s => {
              const linked = projectsByServer(s.id!);
              return (
                <div key={s.id} className={styles.card} style={{ cursor: 'pointer' }}
                  onClick={e => { if (!(e.target as HTMLElement).closest('a,button,[role="menu"]')) openDetail(s); }}>
                  <div className={styles.cardTop}>
                    <div>
                      <h3 className={styles.cardTitle}><Link href={detailHref(s)}>{s.name || s.host}</Link></h3>
                      <p className={styles.cardHost}>{s.username}@{s.host}</p>
                      <p className={styles.cardDetail}>Key: {s.sshKeyPath.split('/').pop()}</p>
                    </div>
                    <OverflowMenu items={[
                      { content: 'Open', onClick: () => openDetail(s) },
                      { content: 'Edit', onClick: () => openEdit(s) },
                      { content: 'Test / fix connection', onClick: () => requestConnectionFix(s.id!) },
                      ...(companyCount > 1 ? [{ content: 'Move to another company', onClick: () => setMoving(s) }] : []),
                      { content: 'Delete', onClick: () => handleDelete(s) },
                    ]} />
                  </div>
                  <p className={styles.cardDetail}>
                    {s.deployMode === 'EnvCompose' ? 'Env + Compose' : s.deployMode === 'GitCompose' ? 'Git + Compose' : 'Git + Script'}
                    {s.remoteWorkingDir ? ` · ${s.remoteWorkingDir}` : ''}
                  </p>
                  {linked.length > 0 && (
                    <div className={styles.projectsSection}>
                      <div className={styles.projectsLabel}>Projects ({linked.length})</div>
                      <div>
                        {linked.map(p => (
                          <Link key={p.id} href={`/projects/?detail=${p.id}`} className={styles.projectChip}>
                            {p.name}
                          </Link>
                        ))}
                      </div>
                    </div>
                  )}
                </div>
              );
            })}
          </div>

          {!loading && servers.length === 0 && (
            <p className={styles.empty}>
              No servers registered.{' '}
              <ZestButton onClick={openNew} zest={{ buttonStyle: 'outline', visualOptions: { size: 'sm' } }}>
                Add one
              </ZestButton>.
            </p>
          )}
        </ZestResponsiveLayout>
        {moving && (
          <MoveToCompanyDialog
            kind="server"
            id={moving.id!}
            name={moving.name || moving.host}
            onClose={() => setMoving(null)}
          />
        )}
      </AppShell>
    </>
  );
}

export function ServerForm({ initial, onSave, onCancel, hideDeployActions }: {
  initial: ServerInput;
  onSave: (s: ServerInput) => Promise<void>;
  onCancel: () => void;
  /** Hide Prepare/Deploy inside the form (the detail page has its own Actions tab). */
  hideDeployActions?: boolean;
}) {
  const [form, setForm] = useState<ServerInput>(initial);
  const [saving, setSaving] = useState(false);
  const [tailnets, setTailnets] = useState<{ id: string; name: string; online: boolean }[]>([]);
  // In cloud this machine is not the person's own, so a path picker would browse the wrong disk (and is not offered).
  const mode = useServerMode();

  useEffect(() => {
    api.get<{ id: string; name: string; online: boolean }[]>('/api/tailnets')
      .then(setTailnets)
      .catch(() => setTailnets([]));
  }, []);

  const set = (field: keyof ServerInput, value: string) =>
    setForm(prev => ({ ...prev, [field]: value }));

  const handleSubmit = async () => {
    if (!form.host.trim()) { toast.error('Host is required.'); return; }
    if (!(form.name ?? '').trim()) { toast.error('Server name is required.'); return; }
    const base = (form.baseDomain ?? '').trim().toLowerCase();
    if (base && !/^(?=.{1,253}$)([a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63}$/.test(base)) {
      toast.error('Use a base domain like apps.example.com, without a scheme or a path.');
      return;
    }
    setSaving(true);
    try { await onSave({ ...form, baseDomain: base }); }
    catch { toast.error('Save failed.'); }
    finally { setSaving(false); }
  };

  return (
    <div>
      <div className={styles.formRow}>
        <label className={styles.label}>Display Name <span style={{ color: '#C9A84C' }}>*</span></label>
        <ZestTextbox value={form.name} onChange={e => set('name', e.target.value)}
          placeholder="e.g. Production Web" zest={{ stretch: true }} />
      </div>
      <div className={styles.formRow}>
        <label className={styles.label}>Host</label>
        <ZestTextbox value={form.host} onChange={e => set('host', e.target.value)}
          placeholder="3.130.65.46" zest={{ stretch: true }} />
      </div>
      <div className={styles.formRow}>
        <label className={styles.label}>Username</label>
        <ZestTextbox value={form.username} onChange={e => set('username', e.target.value)}
          placeholder="ubuntu" zest={{ stretch: true }} />
      </div>
      {tailnets.length > 0 && (form.tailnetId ? (
        <div className={styles.formRow}>
          <label className={styles.label}>Network</label>
          <select
            value={form.tailnetId ?? ''}
            onChange={e => set('tailnetId', e.target.value)}
            style={{ width: '100%', minHeight: 44, padding: '8px 10px', borderRadius: 10, border: '1px solid var(--border-medium)', background: 'var(--bg-input)', color: 'var(--text-primary)' }}
          >
            <option value="">Direct network</option>
            {tailnets.map(t => <option key={t.id} value={t.id}>{t.name}{t.online ? '' : ' (offline)'}</option>)}
          </select>
          <Link href="/tailnets#tailscale-setup" style={{ fontSize: 12 }}>Tailscale setup help</Link>
        </div>
      ) : (
        <details style={{ marginTop: 4 }}>
          <summary style={{ cursor: 'pointer', fontSize: 12.5, color: 'var(--text-muted)' }}>
            Using a private network (Tailscale)?
          </summary>
          <div className={styles.formRow} style={{ marginTop: 10 }}>
            <label className={styles.label}>Network</label>
            <select
              value={form.tailnetId ?? ''}
              onChange={e => set('tailnetId', e.target.value)}
              style={{ width: '100%', minHeight: 44, padding: '8px 10px', borderRadius: 10, border: '1px solid var(--border-medium)', background: 'var(--bg-input)', color: 'var(--text-primary)' }}
            >
              <option value="">Direct network</option>
              {tailnets.map(t => <option key={t.id} value={t.id}>{t.name}{t.online ? '' : ' (offline)'}</option>)}
            </select>
            <Link href="/tailnets#tailscale-setup" style={{ fontSize: 12 }}>Tailscale setup help</Link>
          </div>
        </details>
      ))}
      <div className={styles.formRow}>
        <label className={styles.label}>SSH Key Path</label>
        <BrowsePathField value={form.sshKeyPath} onChange={p => set('sshKeyPath', p)}
          placeholder={mode === 'cloud' ? 'Leave empty: ShipRight makes its own key' : '/home/nyingi/.../key.pem'}
          storageKey="ssh-key"
          browseDisabled={mode === 'cloud'}
          disabledReason="ShipRight keeps its own key for this server. Leave this empty unless you are adding a key you already have."
          label="Navigate to your .pem key file" />
      </div>
      <div className={styles.formRow}>
        <label className={styles.label}>Remote Working Directory</label>
        <BrowsePathField dirsOnly value={form.remoteWorkingDir} onChange={p => set('remoteWorkingDir', p)}
          placeholder="/home/ubuntu/jattac-docker"
          sshConfig={{ host: form.host, user: form.username, keyPath: form.sshKeyPath }}
          label={`Browsing ${form.username}@${form.host}`}
          browseDisabled={mode === 'cloud' || !form.host || !form.username || !form.sshKeyPath}
          disabledReason={mode === 'cloud'
            ? 'Type the folder here. Once the server is saved, its own Files tab can browse it.'
            : 'Fill in host, username and SSH key first to browse the server.'} />
      </div>
      {initial.id && (
        <SshKeySection apiBase={`/api/servers/${initial.id}/ssh-key`} allowSavedKeyFile />
      )}
      <div className={styles.formRow}>
        <label className={styles.label}>Base domain for apps (optional)</label>
        <ZestTextbox value={form.baseDomain ?? ''} onChange={e => set('baseDomain', e.target.value)}
          placeholder="apps.example.com" zest={{ stretch: true }} />
        <p style={{ margin: '4px 0 0', fontSize: 11, color: 'var(--text-muted)' }}>
          When set, a project deployed here can be offered <em>project-name.apps.example.com</em> without typing a
          host name. Leave empty to ask per project.
        </p>
      </div>
      <ServerDeploySection serverId={initial.id} values={form} showActions={!hideDeployActions}
        onChange={(field, value) => setForm(prev => ({ ...prev, [field]: value }))} />
      <div className={styles.footer}>
        <ZestButton onClick={handleSubmit} disabled={saving}
          zest={{ visualOptions: { variant: 'standard' }, buttonStyle: 'solid', semanticType: 'save' }}>
          {saving ? 'Saving…' : initial.id ? 'Update Server' : 'Create Server'}
        </ZestButton>
        <ZestButton onClick={onCancel} zest={{ buttonStyle: 'outline', semanticType: 'cancel' }}>
          Cancel
        </ZestButton>
      </div>
    </div>
  );
}
