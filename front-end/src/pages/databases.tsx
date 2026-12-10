import Head from 'next/head';
import { useEffect, useState } from 'react';
import ReactSelect from 'react-select';
import ZestButton from 'jattac.libs.web.zest-button';
import AppShell from '@/modules/AppShell/AppShell';
import DbOperationsPanel from '@/modules/Database/DbOperationsPanel';
import { api } from '@/shared/ApiService';
import { IServerConfig, IDatabaseConfig, emptyDatabaseConfig, DbProviderType } from '@/shared/types/IProject';
import styles from './Styles/Databases.module.css';
import { useRouter } from 'next/router';
import AppEmptyState from '@/shared/components/ui/AppEmptyState';
import AppInlineAlert from '@/shared/components/ui/AppInlineAlert';
import AppPageHeader from '@/shared/components/ui/AppPageHeader';
import AppCard from '@/shared/components/ui/AppCard';
import AppField from '@/shared/components/ui/AppField';
import { selectStyles } from '@/shared/components/ui/selectStyles';

interface ContainerInfo { name: string; image: string; status: string; }

export default function DatabasesPage() {
  const router = useRouter();
  const [servers, setServers] = useState<IServerConfig[]>([]);
  const [selected, setSelected] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);
  const [containers, setContainers] = useState<ContainerInfo[] | null>(null);
  const [busy, setBusy] = useState(false);
  const [listError, setListError] = useState('');
  const [dbConfig, setDbConfig] = useState<IDatabaseConfig>(emptyDatabaseConfig());
  const [managing, setManaging] = useState(false);

  useEffect(() => {
    api.get<IServerConfig[]>('/api/servers')
      .then(s => { setServers(s); if (!selected && s.length > 0) setSelected(s[0].id!); })
      .catch(() => {})
      .finally(() => setLoading(false));
  }, []);

  const current = servers.find(s => s.id === selected);
  const options = servers.map(s => ({ value: s.id!, label: s.name || s.host }));

  const listContainers = async () => {
    if (!selected) return;
    setBusy(true);
    setContainers(null);
    setManaging(false);
    setListError('');
    try {
      const c = await api.get<ContainerInfo[]>(`/api/servers/${selected}/db/containers`);
      setContainers(c);
    } catch (e) {
      const first = (Array.isArray(e) ? e[0] : e) as { message?: string } | undefined;
      setListError(first?.message ?? 'The server did not answer.');
    }
    finally { setBusy(false); }
  };

  const startManaging = (container: string, image: string) => {
    const img = image.toLowerCase();
    const provider: DbProviderType = (img.includes('mssql') || img.includes('mcr.microsoft')) ? 'SqlServer' : 'MariaDb';
    setDbConfig({
      provider,
      containerName: container,
      databaseName: '',
      rootUser: provider === 'MariaDb' ? 'root' : 'sa',
      backupRetainCount: 10,
    backupRetainDays: 0,
    backupCompressionLevel: 12,
    backupEncrypt: true,
    });
    setManaging(true);
  };

  const setCfg = <K extends keyof IDatabaseConfig>(key: K, value: IDatabaseConfig[K]) =>
    setDbConfig(prev => ({ ...prev, [key]: value }));

  return (
    <>
      <Head><title>ShipRight — Databases</title></Head>
      <AppShell>
        <AppPageHeader title="Databases">
          Back up, restore and look inside a database on one of your servers.
        </AppPageHeader>

        {!loading && servers.length === 0 && (
          <AppEmptyState title="Add a server first" action={{ label: 'Go to Servers', onClick: () => void router.push('/servers') }}>
            Databases live on your servers. Once one is connected you can back it up, restore it and run queries here.
          </AppEmptyState>
        )}

        <div className={styles.serverSelect}>
          <span className={styles.selectLabel}>Server</span>
          <ReactSelect
            options={options}
            styles={selectStyles}
            placeholder={loading ? 'Loading…' : 'Select a server'}
            value={options.find(o => o.value === selected) ?? null}
            onChange={opt => { setSelected(opt?.value ?? null); setContainers(null); setManaging(false); setListError(''); }}
            isDisabled={loading}
          />
        </div>

        {current && !managing && (
          <div className={styles.actions}>
            <ZestButton onClick={listContainers} disabled={busy} zest={{ visualOptions: { variant: 'standard' } }}>
              {busy ? 'Looking…' : 'Find databases'}
            </ZestButton>
          </div>
        )}

        {listError && (
          <AppInlineAlert title="We couldn’t look inside this server" action={{ label: 'Try again', onClick: () => void listContainers() }}>
            {listError} Check the server is on and its connection works under Servers.
          </AppInlineAlert>
        )}

        {containers && containers.length > 0 && !managing && (
          <AppCard title="Choose the database to work with">
            <ul className={styles.list}>
              {containers.map(c => (
                <li key={c.name} className={styles.row}>
                  <div className={styles.rowText}>
                    <strong>{c.name}</strong>
                    <span className={styles.rowDetail}>{c.image} · {c.status}</span>
                  </div>
                  <ZestButton aria-label={`Manage ${c.name}`}
                    onClick={() => startManaging(c.name, c.image)}
                    zest={{ buttonStyle: 'outline' }}>
                    Manage
                  </ZestButton>
                </li>
              ))}
            </ul>
          </AppCard>
        )}

        {containers && containers.length === 0 && !managing && (
          <AppEmptyState title="No databases found">
            Nothing is running in a container on this server. Release an app that has a database, then look again.
          </AppEmptyState>
        )}

        {managing && (
          <>
            <AppCard title={`Connect to ${dbConfig.containerName}`}>
              <div className={styles.fields}>
                <AppField label="Database name" hint="The name your app uses, for example myapp.">
                  {props => <input {...props} value={dbConfig.databaseName}
                    onChange={e => setCfg('databaseName', e.target.value)} />}
                </AppField>
                <AppField label="Database type">
                  {props => <select {...props} value={dbConfig.provider}
                    onChange={e => setCfg('provider', e.target.value as DbProviderType)}>
                    <option value="MariaDb">MariaDB</option>
                    <option value="SqlServer">SQL Server</option>
                  </select>}
                </AppField>
                <AppField label="Sign-in user">
                  {props => <input {...props} value={dbConfig.rootUser}
                    onChange={e => setCfg('rootUser', e.target.value)} />}
                </AppField>
                <AppField label="Password" hint="Leave empty to use the one already set on the server.">
                  {props => <input {...props} type="password" value={dbConfig.rootPassword ?? ''}
                    onChange={e => setCfg('rootPassword', e.target.value)} />}
                </AppField>
              </div>
              <details className={styles.more}>
                <summary>Backup settings</summary>
                <div className={styles.fields}>
                  <AppField label="Backups to keep">
                    {props => <input {...props} type="number" min={1} value={dbConfig.backupRetainCount}
                      onChange={e => setCfg('backupRetainCount', Math.max(1, parseInt(e.target.value) || 10))} />}
                  </AppField>
                  <AppField label="Delete after (days)" hint="0 keeps them regardless of age.">
                    {props => <input {...props} type="number" min={0} value={dbConfig.backupRetainDays ?? 0}
                      onChange={e => setCfg('backupRetainDays', Math.max(0, parseInt(e.target.value) || 0))} />}
                  </AppField>
                  <AppField label="Compression (0–19)" hint="Higher makes smaller files, more slowly.">
                    {props => <input {...props} type="number" min={0} max={19} value={dbConfig.backupCompressionLevel ?? 12}
                      onChange={e => setCfg('backupCompressionLevel', Math.max(0, Math.min(19, parseInt(e.target.value) || 12)))} />}
                  </AppField>
                  <label className={styles.check}>
                    <input type="checkbox" checked={dbConfig.backupEncrypt ?? true}
                      onChange={e => setCfg('backupEncrypt', e.target.checked)} />
                    Encrypt backup files
                  </label>
                </div>
              </details>
              <ZestButton zest={{ buttonStyle: 'outline' }} onClick={() => setManaging(false)}>
                Choose a different database
              </ZestButton>
            </AppCard>

            {dbConfig.databaseName ? (
              <DbOperationsPanel apiBase={`/api/servers/${selected}/db`} dbConfig={dbConfig} />
            ) : (
              <p className={styles.next}>Enter the database name to back it up, restore it or query it.</p>
            )}
          </>
        )}
      </AppShell>
    </>
  );
}