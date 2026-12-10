import Head from 'next/head';
import { useEffect, useState } from 'react';
import { useRouter } from 'next/router';
import toast from 'react-hot-toast';
import { ZestResponsiveLayout } from 'jattac.libs.web.zest-responsive-layout';
import ZestButton from 'jattac.libs.web.zest-button';
import ZestTextbox from 'jattac.libs.web.zest-textbox';
import OverflowMenu from 'jattac.libs.web.overflow-menu';
import AppShell from '@/modules/AppShell/AppShell';
import AppTabs, { ZestTabItem } from '@/shared/components/AppTabs';
import { api } from '@/shared/ApiService';
import { IDockerRegistryResource, ICredentialResource, IAwsProfileResource, IAwsProfileValidationResult, RegistryAuthType, } from '@/shared/types/IProject';
import TagsInput from '@/shared/components/TagsInput';
import InfoTip from '@/shared/components/InfoTip';
import AwsCliInstallButton from '@/shared/components/AwsCliInstallButton';
import { guidedErrorFor } from '@/shared/awsGuided';
import { useServerMode } from '@/shared/serverInfo';
import AwsProfileWizard from '@/modules/Resources/AwsProfileWizard';
import KeyFilesPanel from '@/modules/Resources/KeyFilesPanel';
import styles from './Styles/Resources.module.css';
import AppEmptyState from '@/shared/components/ui/AppEmptyState';
import { useConfirm } from '@/shared/components/ui/confirm';
import moved from './Styles/resources.moved.module.css';

type Tab = 'registries' | 'credentials' | 'aws-profiles' | 'key-files' | 'wsl-disk';

const TABS: Tab[] = ['registries', 'credentials', 'aws-profiles', 'key-files', 'wsl-disk'];

const isTab = (value: unknown): value is Tab => typeof value === 'string' && (TABS as string[]).includes(value);

type RegistryInput = {
  id?: string;
  name: string;
  registry: string;
  username: string;
  password?: string;
  authType?: RegistryAuthType;
  awsRegion?: string;
  awsProfileResourceId?: string;
  tags?: string[];
};

type AwsProfileInput = {
  id?: string;
  name: string;
  profileName?: string;
  accessKeyId?: string;
  secretAccessKey?: string;
  sessionToken?: string;
  defaultRegion?: string;
  tags?: string[];
};
type CredentialInput = { id?: string; name: string; value: string; hostPattern?: string; projectId?: string; tags?: string[] };

type WslDiskReport = {
  vhdxFiles: { path: string; sizeBytes: number }[];
  distros: { name: string; state: string }[];
  dockerDfSummary?: string | null;
  error?: string | null;
};

type WslCompactResult = {
  succeeded: boolean;
  blockedReason?: string | null;
  files: { path: string; beforeBytes: number; afterBytes: number }[];
  messages: string[];
};

const formatBytes = (bytes: number): string => {
  if (!bytes || bytes <= 0) return '0 B';
  const units = ['B', 'KB', 'MB', 'GB', 'TB'];
  let idx = 0;
  let value = bytes;
  while (value >= 1024 && idx < units.length - 1) { value /= 1024; idx++; }
  return `${value.toFixed(value >= 100 ? 0 : 1)} ${units[idx]}`;
};

const emptyCredential = (): CredentialInput => ({
  name: '',
  value: '',
  hostPattern: '',
});

const emptyAwsProfile = (): AwsProfileInput => ({
  name: '',
  profileName: '',
  accessKeyId: '',
  secretAccessKey: '',
  sessionToken: '',
  defaultRegion: '',
});

const commonAwsRegions = [
  'us-east-1', 'us-east-2', 'us-west-1', 'us-west-2',
  'eu-west-1', 'eu-west-2', 'eu-west-3', 'eu-central-1',
  'ap-southeast-1', 'ap-southeast-2', 'ap-northeast-1', 'ap-south-1',
  'sa-east-1', 'ca-central-1',
];

export default function ResourcesPage() {
  const confirm = useConfirm();
  const router = useRouter();
  // ?tab=credentials is how the rest of the app points at one part of this page.
  const [tab, setTab] = useState<Tab>(() => (isTab(router.query.tab) ? router.query.tab : 'registries'));
  const [registries, setRegistries] = useState<IDockerRegistryResource[]>([]);
  const [credentials, setCredentials] = useState<ICredentialResource[]>([]);
  const [awsProfiles, setAwsProfiles] = useState<IAwsProfileResource[]>([]);
  const [wslReport, setWslReport] = useState<WslDiskReport | null>(null);
  const [compactResult, setCompactResult] = useState<WslCompactResult | null>(null);
  const [compacting, setCompacting] = useState(false);
  const [loading, setLoading] = useState(true);
  const [paneTarget, setPaneTarget] = useState<'new-registry' | 'edit-registry' | 'new-credential' | 'edit-credential' | 'new-aws-profile' | 'edit-aws-profile' | undefined>(undefined);
  const [editItem, setEditItem] = useState<RegistryInput | CredentialInput | AwsProfileInput | null>(null);

  const load = async () => {
    setLoading(true);
    try {
      const [r, c, a] = await Promise.all([
        api.get<IDockerRegistryResource[]>('/api/resources/registries'),
        api.get<ICredentialResource[]>('/api/resources/credentials'),
        api.get<IAwsProfileResource[]>('/api/resources/aws-profiles'),
      ]);
      setRegistries(r);
      setCredentials(c);
      setAwsProfiles(a);
    } catch { toast.error('Failed to load resources.'); }
    finally { setLoading(false); }
  };

  useEffect(() => { load(); }, []);

  // A link may arrive after the first render (a client-side push), so follow the query too.
  useEffect(() => {
    if (isTab(router.query.tab)) setTab(router.query.tab);
  }, [router.query.tab]);

  const changeTab = (next: Tab) => {
    setTab(next);
    void router.replace(`/resources/?tab=${next}`, undefined, { shallow: true });
  };

  useEffect(() => {
    if (tab === 'wsl-disk') refreshWslReport();
  }, [tab]);

  const refreshWslReport = async () => {
    try {
      setWslReport(await api.get<WslDiskReport>('/api/system/wsl-disk'));
    } catch {
      setWslReport(null);
      toast.error('Failed to read WSL disk state.');
    }
  };

  const compactWslDisk = async () => {
    if (!await confirm({
      title: 'Compact the WSL disks?',
      points: ['This stops all running WSL distros (wsl --shutdown), then compacts every WSL2 virtual disk.', 'Anything running in WSL is unavailable until it finishes.'],
      confirmLabel: 'Stop and compact', danger: true,
    })) return;
    setCompacting(true);
    setCompactResult(null);
    try {
      const res = await api.post<WslCompactResult>('/api/system/wsl-disk/compact', {});
      setCompactResult(res);
      toast.success('WSL disk compaction complete.');
    } catch (e: any) {
      setCompactResult({
        succeeded: false,
        blockedReason: e?.error ?? e?.message ?? 'Compaction blocked.',
        files: [],
        messages: [],
      });
      toast.error(e?.error ?? e?.message ?? 'Compaction failed.');
    } finally {
      setCompacting(false);
      refreshWslReport();
    }
  };

  const openNewRegistry = () => { setPaneTarget('new-registry'); setEditItem(null); };
  const openEditRegistry = (r: IDockerRegistryResource) => { setPaneTarget('edit-registry'); setEditItem(r); };
  const openNewCredential = () => { setPaneTarget('new-credential'); setEditItem(null); };
  const openEditCredential = (c: ICredentialResource) => { setPaneTarget('edit-credential'); setEditItem(c as CredentialInput); };
  const openNewAwsProfile = () => { setPaneTarget('new-aws-profile'); setEditItem(null); };
  const openEditAwsProfile = (a: IAwsProfileResource) => { setPaneTarget('edit-aws-profile'); setEditItem(a); };
  const closePane = () => { setPaneTarget(undefined); setEditItem(null); };

  const handleSaveRegistry = async (input: RegistryInput) => {
    try {
      if (input.id) {
        await api.put(`/api/resources/registries/${input.id}`, input);
        toast.success('Registry updated.');
      } else {
        await api.post('/api/resources/registries', input);
        toast.success('Registry created.');
      }
      closePane();
      load();
    } catch (e: any) {
      toast.error(e?.message || 'Save failed.');
    }
  };

  const handleSaveCredential = async (input: CredentialInput) => {
    try {
      if (input.id) {
        await api.put(`/api/resources/credentials/${input.id}`, input);
        toast.success('Credential updated.');
      } else {
        await api.post('/api/resources/credentials', input);
        toast.success('Credential created.');
      }
      closePane();
      load();
    } catch (e: any) {
      toast.error(e?.message || 'Save failed.');
    }
  };

  const handleSaveAwsProfile = async (input: AwsProfileInput) => {
    try {
      if (input.id) {
        await api.put(`/api/resources/aws-profiles/${input.id}`, input);
        toast.success('AWS profile updated.');
      } else {
        await api.post('/api/resources/aws-profiles', input);
        toast.success('AWS profile created.');
      }
      closePane();
      load();
    } catch (e: any) {
      toast.error(e?.message || 'Save failed.');
    }
  };

  const handleDeleteRegistry = async (r: IDockerRegistryResource) => {
    try {
      await api.delete(`/api/resources/registries/${r.id}`);
      toast.success(`'${r.name}' deleted.`);
      setRegistries(prev => prev.filter(x => x.id !== r.id));
    } catch (e: any) {
      if (e?.status === 409) {
        toast.error(e.message || 'Cannot delete — resource is in use by projects.');
      } else {
        toast.error('Failed to delete.');
      }
    }
  };

  const handleDeleteCredential = async (c: ICredentialResource) => {
    try {
      await api.delete(`/api/resources/credentials/${c.id}`);
      toast.success(`'${c.name}' deleted.`);
      setCredentials(prev => prev.filter(x => x.id !== c.id));
    } catch (e: any) {
      if (e?.status === 409) {
        toast.error(e.message || 'Cannot delete — credential is in use by projects.');
      } else {
        toast.error('Failed to delete.');
      }
    }
  };

  const handleDeleteAwsProfile = async (a: IAwsProfileResource) => {
    try {
      await api.delete(`/api/resources/aws-profiles/${a.id}`);
      toast.success(`'${a.name}' deleted.`);
      setAwsProfiles(prev => prev.filter(x => x.id !== a.id));
    } catch (e: any) {
      if (e?.status === 409) {
        toast.error(e.message || 'Cannot delete — AWS profile is in use by registries.');
      } else {
        toast.error('Failed to delete.');
      }
    }
  };

  const paneOpen = paneTarget !== undefined;

  const allTags = Array.from(new Set([
    ...registries.flatMap(r => r.tags ?? []),
    ...credentials.flatMap(c => c.tags ?? []),
    ...awsProfiles.flatMap(p => p.tags ?? []),
  ]));

  const paneTitle = paneTarget === 'new-registry' ? 'New Registry Resource'
    : paneTarget === 'edit-registry' ? `Edit: ${(editItem as IDockerRegistryResource)?.name || ''}`
    : paneTarget === 'new-credential' ? 'New Credential Resource'
    : paneTarget === 'edit-credential' ? `Edit: ${(editItem as ICredentialResource)?.name || ''}`
    : paneTarget === 'new-aws-profile' ? 'New AWS Profile Resource'
    : paneTarget === 'edit-aws-profile' ? `Edit: ${(editItem as IAwsProfileResource)?.name || ''}`
    : '';

  const paneContent = paneOpen && paneTarget?.includes('registry') ? (
    <RegistryForm
      initial={paneTarget === 'edit-registry' ? editItem as RegistryInput : { name: '', registry: '', username: '', password: '', authType: 'Password' }}
      isEdit={paneTarget === 'edit-registry'}
      awsProfiles={awsProfiles}
      allTags={allTags}
      onSave={handleSaveRegistry}
      onCancel={closePane}
    />
  ) : paneOpen && paneTarget?.includes('credential') ? (
    <CredentialForm
      initial={paneTarget === 'edit-credential' ? editItem as CredentialInput : emptyCredential()}
      isEdit={paneTarget === 'edit-credential'}
      allTags={allTags}
      onSave={handleSaveCredential}
      onCancel={closePane}
    />
  ) : paneOpen && paneTarget?.includes('aws-profile') ? (
    <AwsProfileWizard
      initial={paneTarget === 'edit-aws-profile' ? editItem as AwsProfileInput : emptyAwsProfile()}
      isEdit={paneTarget === 'edit-aws-profile'}
      allTags={allTags}
      onSave={handleSaveAwsProfile}
      onCancel={closePane}
    />
  ) : undefined;

  return (
    <>
      <Head><title>ShipRight — Resources</title></Head>
      <AppShell>
        <ZestResponsiveLayout
          sidePaneWidth="480px"
          mobileBreakpointPx={720}
          enableBounceAnimation
          closeOnDesktopOverlayClick
          sidePane={{
            visible: paneOpen,
            title: paneTitle,
            onClose: closePane,
            content: paneContent,
          }}
        >
          <header className={styles.header}>
            <h1 className={styles.heading}>Resources</h1>
            <div className={styles.actions}>
              {tab === 'registries' ? (
                <ZestButton onClick={openNewRegistry}
                  zest={{ visualOptions: { variant: 'standard' }, semanticType: 'add' }}>
                  New Registry
                </ZestButton>
              ) : tab === 'credentials' ? (
                <ZestButton onClick={openNewCredential}
                  zest={{ visualOptions: { variant: 'standard' }, semanticType: 'add' }}>
                  New Credential
                </ZestButton>
              ) : tab === 'aws-profiles' ? (
                <ZestButton onClick={openNewAwsProfile}
                  zest={{ visualOptions: { variant: 'standard' }, semanticType: 'add' }}>
                  New AWS Profile
                </ZestButton>
              ) : null}
            </div>
          </header>

          <AppTabs
            id="resources"
            className={styles.resourceTabs}
            activeValue={tab}
            onChange={changeTab}
            items={[
              { label: `Docker Registries (${registries.length})`, value: 'registries' },
              { label: `Credentials (${credentials.length})`, value: 'credentials' },
              { label: `AWS Profiles (${awsProfiles.length})`, value: 'aws-profiles' },
              { label: 'Key Files', value: 'key-files' },
              { label: 'WSL Disk', value: 'wsl-disk' },
            ] as ZestTabItem<Tab>[]}
          />

          {tab === 'registries' && (
            <div className={styles.grid}>
              {loading && [0, 1, 2].map(i => (
                <div key={i} className={`${styles.card} ${styles.skeletonCard}`}>
                  <div className={`skeleton ${styles.skeletonTitle}`} />
                </div>
              ))}
              {!loading && registries.map(r => (
                <div key={r.id} className={styles.card}>
                  <div className={styles.cardTop}>
                    <div>
                      <h3 className={styles.cardTitle}>{r.name}</h3>
                      <p className={styles.cardDetail}>{r.registry}</p>
                      {r.authType === 'AwsEcr' ? (
                        <p className={styles.cardDetail}>
                          ECR{r.awsRegion ? ` · ${r.awsRegion}` : ''}
                          {r.awsProfileResourceId && awsProfiles.find(p => p.id === r.awsProfileResourceId) &&
                            ` · ${awsProfiles.find(p => p.id === r.awsProfileResourceId)!.name}`}
                        </p>
                      ) : (
                        <p className={styles.cardDetail}>User: {r.username}</p>
                      )}
                      {r.tags && r.tags.length > 0 && (
                        <div className={moved.s1}>
                          {r.tags.map(tag => (
                            <span key={tag} className={moved.s2}>
                              {tag}
                            </span>
                          ))}
                        </div>
                      )}
                    </div>
                    <OverflowMenu items={[
                      { content: 'Edit', onClick: () => openEditRegistry(r) },
                      { content: 'Delete', onClick: () => handleDeleteRegistry(r) },
                    ]} />
                  </div>
                </div>
              ))}
              {!loading && registries.length === 0 && (
                <AppEmptyState title="No registries yet" action={{ label: 'Add a registry', onClick: openNewRegistry }}>
                  A registry stores the app images you build, such as Docker Hub. Save its sign-in once and use it in any project.
                </AppEmptyState>
              )}
            </div>
          )}

          {tab === 'credentials' && (
            <div className={styles.grid}>
              {loading && [0, 1, 2].map(i => (
                <div key={i} className={`${styles.card} ${styles.skeletonCard}`}>
                  <div className={`skeleton ${styles.skeletonTitle}`} />
                </div>
              ))}
              {!loading && credentials.map(c => (
                <div key={c.id} className={styles.card}>
                  <div className={styles.cardTop}>
                    <div>
                      <h3 className={styles.cardTitle}>{c.name}</h3>
                      <p className={styles.cardDetail}>Value: {'•'.repeat(Math.min(20, c.name.length + 8))}</p>
                      {c.hostPattern && <p className={styles.cardDetail}>Host: {c.hostPattern}</p>}
                      {c.tags && c.tags.length > 0 && (
                        <div className={moved.s1}>
                          {c.tags.map(tag => (
                            <span key={tag} className={moved.s2}>
                              {tag}
                            </span>
                          ))}
                        </div>
                      )}
                    </div>
                    <OverflowMenu items={[
                      { content: 'Edit', onClick: () => openEditCredential(c) },
                      { content: 'Delete', onClick: () => handleDeleteCredential(c) },
                    ]} />
                  </div>
                </div>
              ))}
              {!loading && credentials.length === 0 && (
                <AppEmptyState title="No credentials yet" action={{ label: 'Add a credential', onClick: openNewCredential }}>
                  A credential is a saved token, for example to read a private repository. Save it once and pick it by name.
                </AppEmptyState>
              )}
            </div>
          )}

          {tab === 'aws-profiles' && (
            <div className={styles.grid}>
              {loading && [0, 1, 2].map(i => (
                <div key={i} className={`${styles.card} ${styles.skeletonCard}`}>
                  <div className={`skeleton ${styles.skeletonTitle}`} />
                </div>
              ))}
              {!loading && awsProfiles.map(a => (
                <div key={a.id} className={styles.card}>
                  <div className={styles.cardTop}>
                    <div>
                      <h3 className={styles.cardTitle}>{a.name}</h3>
                      <p className={styles.cardDetail}>
                        {a.profileName ? `Profile: ${a.profileName}` : 'Explicit keys'}
                        {a.defaultRegion && ` · ${a.defaultRegion}`}
                      </p>
                      {a.tags && a.tags.length > 0 && (
                        <div className={moved.s1}>
                          {a.tags.map(tag => (
                            <span key={tag} className={moved.s2}>
                              {tag}
                            </span>
                          ))}
                        </div>
                      )}
                    </div>
                    <OverflowMenu items={[
                      { content: 'Edit', onClick: () => openEditAwsProfile(a) },
                      { content: 'Delete', onClick: () => handleDeleteAwsProfile(a) },
                    ]} />
                  </div>
                </div>
              ))}
              {!loading && awsProfiles.length === 0 && (
                <AppEmptyState title="No AWS profiles yet" action={{ label: 'Add an AWS profile', onClick: openNewAwsProfile }}>
                  An AWS profile is only needed if your images are kept in Amazon’s registry.
                </AppEmptyState>
              )}
            </div>
          )}

          {tab === 'key-files' && <KeyFilesPanel />}

          {tab === 'wsl-disk' && (
            <div className={[styles.grid, moved.s3].filter(Boolean).join(' ')}>
              <div className={styles.card}>
                <div className={styles.cardTop}>
                  <div>
                    <h3 className={styles.cardTitle}>WSL Virtual Disk</h3>
                    <p className={styles.cardDetail}>
                      Docker prune frees space inside the WSL ext4.vhdx, but the Windows-side file only
                      shrinks after <code>wsl --shutdown</code> + <code>Optimize-VHD -Mode Full</code>.
                      Compaction stops all running WSL distros and is blocked while any build is active.
                    </p>
                  </div>
                  <div className={moved.s4}>
                    <ZestButton onClick={refreshWslReport}
                      zest={{ buttonStyle: 'outline', visualOptions: { size: 'sm' } }}>
                      Refresh
                    </ZestButton>
                    <ZestButton onClick={compactWslDisk} disabled={compacting}
                      zest={{ visualOptions: { variant: 'danger', size: 'sm' } }}>
                      {compacting ? 'Compacting…' : 'Compact Disk'}
                    </ZestButton>
                  </div>
                </div>

                {wslReport?.error && (
                  <p className={[styles.cardDetail, moved.s5].filter(Boolean).join(' ')}>
                    {wslReport.error}
                  </p>
                )}

                {wslReport && wslReport.distros.length > 0 && (
                  <div className={moved.s6}>
                    <p className={[styles.cardDetail, moved.s7].filter(Boolean).join(' ')}>Distros</p>
                    {wslReport.distros.map(d => (
                      <span key={d.name} className={[styles.cardDetail, moved.s8].filter(Boolean).join(' ')}>
                        {d.name} · {d.state}
                      </span>
                    ))}
                  </div>
                )}

                {wslReport && wslReport.vhdxFiles.length > 0 && (
                  <div className={moved.s6}>
                    <p className={[styles.cardDetail, moved.s7].filter(Boolean).join(' ')}>Virtual disks</p>
                    {wslReport.vhdxFiles.map(f => (
                      <div key={f.path} className={[styles.cardDetail, moved.s9].filter(Boolean).join(' ')}>
                        <span className={moved.s10}>{f.path}</span>
                        <span className={moved.s11}>{formatBytes(f.sizeBytes)}</span>
                      </div>
                    ))}
                  </div>
                )}

                {compactResult && (
                  <div className={moved.s6}>
                    <p className={styles.cardDetail} style={{ fontWeight: 600, color: compactResult.succeeded ? '#6FCF97' : '#e8a838' }}>
                      {compactResult.succeeded ? 'Compaction complete' : compactResult.blockedReason}
                    </p>
                    {compactResult.messages.map((m, i) => (
                      <p key={i} className={[styles.cardDetail, moved.s12].filter(Boolean).join(' ')}>{m}</p>
                    ))}
                  </div>
                )}
              </div>
            </div>
          )}
        </ZestResponsiveLayout>
      </AppShell>
    </>
  );
}

function RegistryForm({ initial, isEdit, onSave, onCancel, awsProfiles, allTags }: {
  initial: RegistryInput;
  isEdit: boolean;
  awsProfiles: IAwsProfileResource[];
  allTags: string[];
  onSave: (r: RegistryInput) => Promise<void>;
  onCancel: () => void;
}) {
  const [form, setForm] = useState(initial);
  const [saving, setSaving] = useState(false);
  const [checking, setChecking] = useState(false);
  const [checkResult, setCheckResult] = useState<IAwsProfileValidationResult | null>(null);
  const serverMode = useServerMode();

  const set = (field: string, value: string) => setForm(prev => ({ ...prev, [field]: value }));
  const setTags = (tags: string[]) => setForm(prev => ({ ...prev, tags }));

  const isEcr = form.authType === 'AwsEcr';
  const whereLabel = serverMode === 'cloud' ? 'the server' : 'this machine';

  const testProfile = async () => {
    if (!form.awsProfileResourceId) return;
    setChecking(true);
    setCheckResult(null);
    try {
      const r = await api.post<IAwsProfileValidationResult>('/api/resources/aws-profiles/validate', {
        profileId: form.awsProfileResourceId,
        profile: null,
      });
      setCheckResult(r);
      if (r.ok) toast.success('Profile connection OK');
    } catch {
      toast.error('Profile test failed.');
    } finally {
      setChecking(false);
    }
  };

  const profileGuide = checkResult ? guidedErrorFor(checkResult) : null;

  const handleSubmit = async () => {
    if (!form.name.trim()) { toast.error('Name is required.'); return; }
    if (!form.registry.trim()) { toast.error('Registry is required.'); return; }
    if (isEcr && !form.awsRegion?.trim() && !form.awsProfileResourceId) {
      toast.error('Set an AWS region or choose an AWS profile for ECR auth.');
      return;
    }
    setSaving(true);
    try { await onSave(form); }
    catch { toast.error('Save failed.'); }
    finally { setSaving(false); }
  };

  return (
    <div>
      <div className={styles.formRow}>
        <label className={styles.label}>Name <span className={moved.s13}>*</span></label>
        <ZestTextbox value={form.name} onChange={e => set('name', e.target.value)}
          placeholder="e.g. Company GHCR" zest={{ stretch: true }} />
      </div>
      <div className={styles.formRow}>
        <label className={styles.label}>Registry <span className={moved.s13}>*</span></label>
        <ZestTextbox value={form.registry} onChange={e => set('registry', e.target.value)}
          placeholder="ghcr.io or 123456789012.dkr.ecr.us-east-1.amazonaws.com" zest={{ stretch: true }} />
      </div>
      <div className={styles.formRow}>
        <label className={styles.label}>Auth Type</label>
        <select
          value={form.authType ?? 'Password'}
          onChange={e => set('authType', e.target.value)}
          className={moved.s14}
        >
          <option value="Password">Password / Token</option>
          <option value="AwsEcr">AWS ECR</option>
        </select>
      </div>
      {isEcr && (
        <>
          <div className={styles.formRow}>
            <label className={styles.label}>AWS Profile</label>
            <select
              value={form.awsProfileResourceId ?? ''}
              onChange={e => set('awsProfileResourceId', e.target.value)}
              className={moved.s14}
            >
              <option value="">— None (use region + AWS CLI env) —</option>
              {awsProfiles.map(p => (
                <option key={p.id} value={p.id}>{p.name}</option>
              ))}
            </select>
            <div className={moved.s15}>
              Optional — a saved AWS credential used for{' '}
              <code>aws ecr get-login-password</code> on {whereLabel}.
            </div>
            {form.awsProfileResourceId && (
              <>
                <button
                  type="button"
                  onClick={testProfile}
                  disabled={checking}
                  className={moved.s16}
                >
                  {checking ? 'Testing…' : 'Validate profile — does it work?'}
                </button>
                {checkResult?.ok && (
                  <div className={moved.s17}>
                    ✓ Connected{checkResult.arn ? ` (${checkResult.arn})` : ''}
                  </div>
                )}
                {profileGuide && (
                  <div className={moved.s18}>
                    <div className={moved.s19}>{profileGuide.title}</div>
                    {profileGuide.hint && <div className={moved.s20}>{profileGuide.hint}</div>}
                    {checkResult?.errorCode === 'aws-cli-missing' && <AwsCliInstallButton onInstalled={() => testProfile()} />}
                  </div>
                )}
              </>
            )}
            <InfoTip title="What does this do?" id="reg-profile-tip">
              {`When a build pushes to this registry, ShipRight runs "aws ecr get-login-password" on ${whereLabel} to mint a temporary token. This profile decides which keys that command uses.`}
            </InfoTip>
          </div>
          <div className={styles.formRow}>
            <label className={styles.label}>AWS Region {!form.awsProfileResourceId ? <span className={moved.s13}>*</span> : ''}</label>
            <ZestTextbox value={form.awsRegion ?? ''} onChange={e => set('awsRegion', e.target.value)}
              placeholder="us-east-1" zest={{ stretch: true }} list="aws-region-suggestions" />
            <InfoTip title="Which region?" id="reg-region-tip">
              The AWS region of your ECR registry (from the registry URL, e.g. 123456789012.dkr.ecr.us-east-1.amazonaws.com → us-east-1).
            </InfoTip>
          </div>
          <div className={styles.formRow}>
            <label className={styles.label}>Tags</label>
            <TagsInput value={form.tags ?? []} onChange={setTags} allTags={allTags} id="cregistry-tags" />
          </div>
        </>
      )}
      {!isEcr && (
        <>
          <div className={styles.formRow}>
            <label className={styles.label}>Username</label>
            <ZestTextbox value={form.username} onChange={e => set('username', e.target.value)}
              placeholder="docker username" zest={{ stretch: true }} />
          </div>
          <div className={styles.formRow}>
            <label className={styles.label}>Password / Token</label>
            <ZestTextbox value={form.password ?? ''} onChange={e => set('password', e.target.value)}
              placeholder="ghp_xxxx or registry token" zest={{ stretch: true }} />
          </div>
        </>
      )}
      {!isEcr && (
        <div className={styles.formRow}>
          <label className={styles.label}>Tags</label>
          <TagsInput value={form.tags ?? []} onChange={setTags} allTags={allTags} id="cregistry-tags" />
        </div>
      )}
      <div className={styles.footer}>
        <ZestButton onClick={handleSubmit} disabled={saving}
          zest={{ visualOptions: { variant: 'standard' }, buttonStyle: 'solid', semanticType: 'save' }}>
          {saving ? 'Saving…' : isEdit ? 'Update Registry' : 'Create Registry'}
        </ZestButton>
        <ZestButton onClick={onCancel} zest={{ buttonStyle: 'outline', semanticType: 'cancel' }}>
          Cancel
        </ZestButton>
      </div>
      <datalist id="aws-region-suggestions">
        {commonAwsRegions.map(r => <option key={r} value={r} />)}
      </datalist>
    </div>
  );
}

function CredentialForm({ initial, isEdit, onSave, onCancel, allTags }: {
  initial: CredentialInput;
  isEdit: boolean;
  allTags: string[];
  onSave: (c: CredentialInput) => Promise<void>;
  onCancel: () => void;
}) {
  const [form, setForm] = useState(initial);
  const [saving, setSaving] = useState(false);

  const set = (field: string, value: string) => setForm(prev => ({ ...prev, [field]: value }));
  const setTags = (tags: string[]) => setForm(prev => ({ ...prev, tags }));

  const handleSubmit = async () => {
    if (!form.name.trim()) { toast.error('Name is required.'); return; }
    if (!form.value.trim()) { toast.error('Value is required.'); return; }
    setSaving(true);
    try { await onSave(form); }
    catch { toast.error('Save failed.'); }
    finally { setSaving(false); }
  };

  return (
    <div>
      <div className={styles.formRow}>
        <label className={styles.label}>Name <span className={moved.s13}>*</span></label>
        <ZestTextbox value={form.name} onChange={e => set('name', e.target.value)}
          placeholder="e.g. Azure DevOps PAT" zest={{ stretch: true }} />
      </div>
      <div className={styles.formRow}>
        <label className={styles.label}>Value (PAT / Token / Password) <span className={moved.s13}>*</span></label>
        <ZestTextbox value={form.value} onChange={e => set('value', e.target.value)}
          placeholder="ghp_xxxxxxxxxxxxxx" zest={{ stretch: true }} />
      </div>
      <div className={styles.formRow}>
        <label className={styles.label}>Host Pattern (optional)</label>
        <ZestTextbox value={form.hostPattern ?? ''} onChange={e => set('hostPattern', e.target.value || '')}
          placeholder="e.g. dev.azure.com or github.com" zest={{ stretch: true }} />
        <div className={moved.s15}>
          Used to select this credential automatically. Leave empty for manual assignment.
        </div>
      </div>
      <div className={styles.formRow}>
        <label className={styles.label}>Tags</label>
        <TagsInput value={form.tags ?? []} onChange={setTags} allTags={allTags} id="ccred-tags" />
      </div>
      <div className={styles.footer}>
        <ZestButton onClick={handleSubmit} disabled={saving}
          zest={{ visualOptions: { variant: 'standard' }, buttonStyle: 'solid', semanticType: 'save' }}>
          {saving ? 'Saving…' : isEdit ? 'Update Credential' : 'Create Credential'}
        </ZestButton>
        <ZestButton onClick={onCancel} zest={{ buttonStyle: 'outline', semanticType: 'cancel' }}>
          Cancel
        </ZestButton>
      </div>
    </div>
  );
}
