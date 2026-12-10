import { useEffect, useMemo, useState } from 'react';
import { useRouter } from 'next/router';
import toast from 'react-hot-toast';
import ZestButton from 'jattac.libs.web.zest-button';
import { ZestResponsiveLayout } from 'jattac.libs.web.zest-responsive-layout';
import { api } from '@/shared/ApiService';
import { getBrowserTimeZone } from '@/shared/timeZone';
import { IDatabaseConfig, IProject, IServerConfig } from '@/shared/types/IProject';
import NewServerPane from '@/modules/ServerWizard/NewServerPane';
import styles from './Styles/DirectDeploy.module.css';

interface Container { name: string; image: string }

const isDatabaseImage = (image: string) =>
  /(mariadb|mysql|mssql|sqlserver|postgres)/i.test(image);

const providerOf = (image: string): 'MariaDb' | 'SqlServer' => (/sqlserver|mssql/i.test(image) ? 'SqlServer' : 'MariaDb');

const messageOf = (e: unknown, fallback: string): string => {
  const list = Array.isArray(e) ? e : [e];
  const messages = (list as { message?: string }[]).map(x => x?.message).filter(Boolean);
  return messages.length > 0 ? messages.join('\n') : fallback;
};

const slug = (value: string) =>
  value.toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '') || 'app';

/**
 * Records a database that is already running on a server. It deliberately does not install anything: ShipRight
 * backs up, queries and watches a database; the database itself stays where its owner put it.
 */
export default function DatabaseProjectWizard() {
  const router = useRouter();
  const [servers, setServers] = useState<IServerConfig[]>([]);
  const [serverId, setServerId] = useState('');
  const [serverPaneOpen, setServerPaneOpen] = useState(false);
  const [containers, setContainers] = useState<Container[] | null>(null);
  const [looking, setLooking] = useState(false);
  const [container, setContainer] = useState('');
  const [projectName, setProjectName] = useState('');
  const [databaseName, setDatabaseName] = useState('');
  const [rootUser, setRootUser] = useState('root');
  const [retain, setRetain] = useState(10);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    api.get<IServerConfig[]>('/api/servers')
      .then(list => {
        setServers(list);
        if (list.length > 0) setServerId(list[0].id ?? '');
      })
      .catch(() => setServers([]));
  }, []);

  const selectedServer = useMemo(
    () => servers.find(s => s.id === serverId) ?? null,
    [servers, serverId]);

  const chosen = useMemo(
    () => containers?.find(c => c.name === container) ?? null,
    [containers, container]);

  const look = async () => {
    if (!serverId) { setError('Choose the server the database runs on.'); return; }
    setLooking(true);
    setError(null);
    try {
      const all = await api.get<Container[]>(`/api/servers/${serverId}/db/containers`);
      const databases = all.filter(c => isDatabaseImage(c.image));
      setContainers(databases);
      const first = databases[0]?.name ?? '';
      setContainer(first);
      if (first) applyContainer(first, all);
      if (databases.length === 0)
        setError('No database container was found on that server. ShipRight records and backs up a database; it does not install one.');
    } catch (e) {
      setContainers(null);
      setError(messageOf(e, 'ShipRight could not read the containers on that server.'));
    } finally {
      setLooking(false);
    }
  };

  const applyContainer = (name: string, all: Container[] | null = containers) => {
    const found = all?.find(c => c.name === name) ?? null;
    if (found) setProjectName(prev => prev || name);
    if (found) setDatabaseName(prev => prev || name.replace(/[^A-Za-z0-9_]/g, '_'));
  };

  const create = async () => {    if (!selectedServer) { setError('Choose the server the database runs on.'); return; }
    if (!projectName.trim()) { setError('Give this database a name.'); return; }
    if (!container.trim()) { setError('Choose the database container.'); return; }

    setBusy(true);
    setError(null);
    try {
      const database: IDatabaseConfig = {
        provider: chosen ? providerOf(chosen.image) : 'MariaDb',
        containerName: container.trim(),
        databaseName: databaseName.trim(),
        rootUser: rootUser.trim() || 'root',
        backupRetainCount: retain,
        backupRetainDays: 0,
        backupCompressionLevel: 12,
        backupEncrypt: true,
      };

      await api.post<IProject>('/api/projects', {
        name: projectName.trim(),
        type: 'Freeform',
        features: { docker: false, git: false, deploy: false, database: true },
        serverId: selectedServer.id,
        server: {
          host: selectedServer.host,
          username: selectedServer.username,
          sshKeyPath: selectedServer.sshKeyPath,
          remoteWorkingDir: selectedServer.remoteWorkingDir,
          rebuildScript: selectedServer.rebuildScript,
          deployMode: 'GitCompose',
        },
        database,
        services: [],
        gitRepos: [],
        wsl: { workingDir: '' },
        timeZone: getBrowserTimeZone(),
        groupId: '',
      });

      toast.success('Database project created.');
      await router.push('/projects/');
    } catch (e) {
      setError(messageOf(e, 'ShipRight could not create the database project.'));
    } finally {
      setBusy(false);
    }
  };

  return (
    <ZestResponsiveLayout
      sidePaneWidth="460px"
      mobileBreakpointPx={720}
      enableBounceAnimation
      closeOnDesktopOverlayClick
      sidePane={{
        visible: serverPaneOpen,
        title: 'New server',
        onClose: () => setServerPaneOpen(false),
        content: serverPaneOpen ? (
          <NewServerPane
            onCancel={() => setServerPaneOpen(false)}
            onCreated={server => {
              setServers(prev => [...prev, server]);
              setServerId(server.id ?? '');
              setContainers(null);
              setContainer('');
              setServerPaneOpen(false);
            }}
          />
        ) : undefined,
      }}
    >
    <main className={styles.page}>
      <header className={styles.header}>
        <div>
          <p className={styles.eyebrow}>New project · Database</p>
          <h1 className={styles.title}>Adopt a database</h1>
          <p className={styles.lead}>
            Choose a database already running on one of your servers. ShipRight records it, then backs it up and lets
            you query it. It does not install or change the database.
          </p>
        </div>
      </header>

      <section className={styles.card}>
        {servers.length === 0 ? (
          <>
            <p className={styles.muted}>There is no server yet. A database project needs one.</p>
            <div className={styles.footer}>
              <ZestButton onClick={() => setServerPaneOpen(true)} zest={{ visualOptions: { variant: 'standard' }, semanticType: 'add' }}>
                Add a server
              </ZestButton>
              <ZestButton onClick={() => router.push('/projects')} zest={{ buttonStyle: 'outline', semanticType: 'cancel' }}>
                Cancel
              </ZestButton>
            </div>
          </>
        ) : (
          <>
            <div>
              <label className={styles.fieldLabel} htmlFor="db-server">Server</label>
              <select id="db-server" className={styles.input} value={serverId}
                onChange={e => { setServerId(e.target.value); setContainers(null); setContainer(''); }}>
                {servers.map(server => (
                  <option key={server.id} value={server.id}>
                    {server.name || server.host} ({server.username}@{server.host})
                  </option>
                ))}
              </select>
              <button type="button" className={styles.linkButton} onClick={() => setServerPaneOpen(true)}>
                Add a new server instead
              </button>
            </div>

            <div>
              <ZestButton onClick={look} disabled={looking} zest={{ buttonStyle: 'outline', semanticType: 'search' }}>
                {looking ? 'Looking…' : containers ? 'Look again' : 'Look for databases'}
              </ZestButton>
            </div>

            {containers && containers.length > 0 && (
              <div>
                <span className={styles.fieldLabel}>Database</span>
                <div className={styles.list2}>
                  {containers.map(item => (
                    <button key={item.name} type="button"
                      className={item.name === container ? styles.pickOn : styles.pick}
                      onClick={() => { setContainer(item.name); applyContainer(item.name); }}>
                      <span className={styles.pickName}>{item.name}</span>
                      <span className={styles.meta}>{item.image}</span>
                    </button>
                  ))}
                </div>
              </div>
            )}

            <div className={styles.grid2}>
              <div>
                <label className={styles.fieldLabel} htmlFor="db-project">Project name</label>
                <input id="db-project" className={styles.input} value={projectName}
                  onChange={e => setProjectName(e.target.value)} placeholder="Acme database" />
              </div>
              <div>
                <label className={styles.fieldLabel} htmlFor="db-name">Database name</label>
                <input id="db-name" className={styles.input} value={databaseName}
                  onChange={e => setDatabaseName(e.target.value)} placeholder="acme" />
              </div>
              <div>
                <label className={styles.fieldLabel} htmlFor="db-user">Root user</label>
                <input id="db-user" className={styles.input} value={rootUser}
                  onChange={e => setRootUser(e.target.value)} />
              </div>
              <div>
                <label className={styles.fieldLabel} htmlFor="db-keep">Backups to keep</label>
                <input id="db-keep" type="number" className={styles.input} value={retain}
                  onChange={e => setRetain(Number(e.target.value))} />
              </div>
            </div>

            <p className={styles.hint}>
              {chosen ? `Container ${chosen.name} · ${chosen.image}` : 'Nothing is chosen yet.'}
              {selectedServer ? ` · ${selectedServer.host}` : ''}
            </p>

            {error && <p className={styles.error}>{error}</p>}

            <div className={styles.footer}>
              <ZestButton onClick={create} disabled={busy}
                zest={{ visualOptions: { variant: 'standard' }, semanticType: 'save' }}>
                {busy ? 'Creating…' : 'Create database project'}
              </ZestButton>
              <ZestButton onClick={() => router.push('/projects')} zest={{ buttonStyle: 'outline', semanticType: 'cancel' }}>
                Cancel
              </ZestButton>
            </div>
          </>
        )}
      </section>
    </main>
    </ZestResponsiveLayout>
  );
}
