import Head from 'next/head';
import { useEffect, useMemo, useState } from 'react';
import { useRouter } from 'next/router';
import toast from 'react-hot-toast';
import { ZestResponsiveLayout } from 'jattac.libs.web.zest-responsive-layout';
import AppShell from '@/modules/AppShell/AppShell';
import OverflowMenu from 'jattac.libs.web.overflow-menu';
import ZestButton from 'jattac.libs.web.zest-button';
import ProjectPane from '@/modules/ProjectConfig/QuickSetup/ProjectPane';
import AdoptLauncher from '@/modules/AdoptSetup/AdoptLauncher';
import ProjectDetailPanel from '@/modules/ProjectDetail/ProjectDetailPanel';
import ImportBundleDialog from '@/modules/ProjectTransfer/ImportBundleDialog';
import ExportProjectDialog from '@/modules/ProjectTransfer/ExportProjectDialog';
import { exportProject } from '@/modules/ProjectTransfer/exportProject';
import {
  buildProjectTree, groupColour, ProjectGroupNode, projectCount,
  readCollapsed, toggleCollapsed, writeCollapsed,
} from '@/modules/ProjectGroups/groups';
import { api } from '@/shared/ApiService';
import { useServerMode } from '@/shared/serverInfo';
import { IProject, IProjectGroup } from '@/shared/types/IProject';
import styles from './Styles/ProjectList.module.css';
import AppMoreMenu from '@/shared/components/ui/AppMoreMenu';
import { useConfirm } from '@/shared/components/ui/confirm';
import ProjectHealth, { HealthBackup } from '@/modules/Projects/ProjectHealth';
import ScriptDeployBanner from '@/modules/Projects/ScriptDeployBanner';

// undefined = pane closed | IProject = editing an existing project. A new project is its own full page.
type WizardTarget = IProject | undefined;

type GroupPane =
  | { mode: 'new' }
  | { mode: 'rename'; group: IProjectGroup }
  | { mode: 'delete'; group: IProjectGroup }
  | { mode: 'move'; project: IProject };

const UNGROUPED = 'ungrouped';

const plural = (n: number, word: string) => `${n} ${word}${n === 1 ? '' : 's'}`;

/** "Direct Deploy · Prod", or "Pipeline · 3 services · Prod": what kind of project it is, and where it deploys. */
const summary = (p: IProject) =>
  p.source?.kind === 'GitRepository'
    ? ['Direct Deploy', p.server?.name || p.server?.host].filter(Boolean).join(' · ')
    : [p.type === 'Freeform' ? 'Freeform' : 'Pipeline', plural(p.services.length, 'service'), p.server?.name || p.server?.host]
        .filter(Boolean).join(' · ');

const MAX_CHIPS = 4;

const messageOf = (e: unknown, fallback: string): string => {
  const list = Array.isArray(e) ? e : [e];
  const messages = (list as { message?: string }[]).map(x => x?.message).filter(Boolean);
  return messages.length > 0 ? messages.join('\n') : fallback;
};

export default function ProjectList() {
  const router = useRouter();
  const mode = useServerMode();
  const confirm = useConfirm();
  const [backups, setBackups] = useState<Record<string, HealthBackup>>({});
  const [projects, setProjects] = useState<IProject[]>([]);
  const [groups, setGroups] = useState<IProjectGroup[]>([]);
  const [loading, setLoading] = useState(true);
  const [wizardTarget, setWizardTarget] = useState<WizardTarget>(undefined);
  const [groupPane, setGroupPane] = useState<GroupPane | undefined>(undefined);
  const [importOpen, setImportOpen] = useState(false);
  const [secretExport, setSecretExport] = useState<IProject | null>(null);
  const [collapsed, setCollapsed] = useState<Set<string>>(() =>
    typeof window === 'undefined' ? new Set() : readCollapsed(window.localStorage));

  const detailId = router.query.detail as string | undefined;

  const load = () => Promise.all([
    api.get<IProject[]>('/api/projects'),
    api.get<IProjectGroup[]>('/api/project-groups'),
  ])
    .then(([loadedProjects, loadedGroups]) => { setProjects(loadedProjects); setGroups(loadedGroups); })
    .catch(() => toast.error('Failed to load projects'))
    .finally(() => setLoading(false));

  useEffect(() => { load(); }, []);

  useEffect(() => {
    Promise.resolve(api.get<{ projects?: (HealthBackup & { projectId: string })[] }>('/api/backups/coverage'))
      .then(c => setBackups(Object.fromEntries((c?.projects ?? []).map(x => [x.projectId, x]))))
      .catch(() => undefined);
  }, []);

  // The old ?new=true link opens the one wizard, on its own page, with no history entry left behind.
  useEffect(() => {
    if (router.query.new === 'true') void router.replace('/projects/new');
  }, [router.query.new]);

  const tree = useMemo(() => buildProjectTree(projects, groups), [projects, groups]);

  const openNew = () => router.push('/projects/new');
  const closePane = () => { setWizardTarget(undefined); setGroupPane(undefined); };
  const openDetail = (id: string) => router.push(`/projects/?detail=${id}`, undefined, { shallow: true });
  const closeDetail = () => router.push('/projects/', undefined, { shallow: true });

  if (detailId) return <ProjectDetailPanel projectId={detailId} onBack={closeDetail} />;

  const handleDelete = async (id: string, name: string) => {
    const yes = await confirm({
      title: `Delete ${name}?`,
      points: [
        'ShipRight forgets this project and its settings. This cannot be undone.',
        'The app keeps running on your server, with no downtime.',
        'To keep a copy first, choose Export.',
      ],
      confirmLabel: 'Delete project',
      danger: true,
    });
    if (!yes) return;
    try {
      await api.delete(`/api/projects/${id}`);
      toast.success(`'${name}' deleted.`);
      setProjects(prev => prev.filter(p => p.id !== id));
    } catch {
      toast.error('Failed to delete project.');
    }
  };

  const handleExport = async (id: string, name: string) => {
    try {
      await exportProject(id);
      toast.success(`'${name}' exported. Secrets are not included.`);
    } catch (e) {
      toast.error((e as Error).message || 'Export failed.');
    }
  };

  const toggleGroup = (id: string) => {
    setCollapsed(previous => {
      const next = toggleCollapsed(previous, id);
      if (typeof window !== 'undefined') writeCollapsed(window.localStorage, next);
      return next;
    });
  };

  const isCollapsed = (id: string) => collapsed.has(id);

  const renderCard = (p: IProject) => (
    <article key={p.id} className={styles.card} onClick={() => openDetail(p.id)}>
      <div className={styles.cardTop}>
        <h3 className={styles.cardTitle}>
          <a
            className={styles.titleLink}
            href={`/projects/?detail=${p.id}`}
            onClick={e => { e.preventDefault(); e.stopPropagation(); openDetail(p.id); }}
          >{p.name}</a>
        </h3>
        <div className={styles.menu} onClick={e => e.stopPropagation()}>
          <OverflowMenu items={[
            ...(p.serverId ? [{ content: 'Open server', onClick: () => router.push(`/servers/detail?id=${p.serverId}`) }] : []),
            { content: 'Move to group…', onClick: () => setGroupPane({ mode: 'move', project: p }) },
            { content: 'Edit', onClick: () => setWizardTarget(p) },
            { content: 'Export', onClick: () => handleExport(p.id, p.name) },
            { content: 'Export with secrets…', onClick: () => setSecretExport(p) },
            { content: 'Delete', onClick: () => handleDelete(p.id, p.name) },
          ]} />
        </div>
      </div>
      <p className={styles.meta}>{summary(p)}</p>
      <ProjectHealth projectId={p.id} backup={backups[p.id]} />
      <div className={styles.chips}>
        {p.services.slice(0, MAX_CHIPS).map(s => <span key={s.name} className={styles.chip}>{s.name}</span>)}
        {p.services.length > MAX_CHIPS && <span className={styles.chipMore}>+{p.services.length - MAX_CHIPS}</span>}
      </div>
      <span className={styles.chevron} aria-hidden="true">›</span>
    </article>
  );

  const groupChevron = (open: boolean) => (
    <span className={styles.groupChevron} data-open={open} aria-hidden="true">
      <svg viewBox="0 0 12 12" width="12" height="12" fill="none">
        <path d="M4.4 2.6 7.8 6l-3.4 3.4" stroke="currentColor" strokeWidth="1.7"
          strokeLinecap="round" strokeLinejoin="round" />
      </svg>
    </span>
  );

  const renderNode = (node: ProjectGroupNode, depth = 0) => (
    <section key={node.group.id} className={depth === 0 ? styles.group : styles.groupNested}>
      <div className={styles.groupHeader}>
        <button type="button" className={styles.groupToggle}
          aria-expanded={!isCollapsed(node.group.id)}
          onClick={() => toggleGroup(node.group.id)}>
          <span className={styles.groupDot} data-colour={groupColour(node.group.id)} aria-hidden="true" />
          <span className={styles.groupName}>{node.group.name}</span>
          <span className={styles.groupCount}>{plural(projectCount(node), 'project')}</span>
          {groupChevron(!isCollapsed(node.group.id))}
        </button>
        <div className={styles.menu}>
          <OverflowMenu items={[
            { content: 'Rename', onClick: () => setGroupPane({ mode: 'rename', group: node.group }) },
            { content: 'Delete', onClick: () => setGroupPane({ mode: 'delete', group: node.group }) },
          ]} />
        </div>
      </div>
      {!isCollapsed(node.group.id) && (
        <div className={styles.groupBody}>
          {node.projects.length > 0 && <div className={styles.grid}>{node.projects.map(renderCard)}</div>}
          {node.children.map(child => renderNode(child, depth + 1))}
        </div>
      )}
    </section>
  );

  const paneTitle = wizardTarget
    ? `Edit: ${wizardTarget.name}`
    : groupPane?.mode === 'new' ? 'New group'
      : groupPane?.mode === 'rename' ? `Rename ${groupPane.group.name}`
        : groupPane?.mode === 'delete' ? `Delete ${groupPane.group.name}`
          : groupPane?.mode === 'move' ? `Move ${groupPane.project.name}`
            : '';

  const paneOpen = wizardTarget !== undefined || groupPane !== undefined;

  return (
    <>
      <Head><title>ShipRight — Projects</title></Head>
      <AppShell>
        <ZestResponsiveLayout
          sidePaneWidth="540px"
          mobileBreakpointPx={720}
          enableBounceAnimation
          closeOnDesktopOverlayClick
          sidePane={{
            visible: paneOpen,
            title: paneTitle,
            onClose: closePane,
            content: paneOpen ? (
              wizardTarget ? (
                <ProjectPane
                  existing={wizardTarget}
                  onSaved={project => {
                    closePane();
                    toast.success(`'${project.name}' updated.`);
                    setProjects(prev => prev.map(p => p.id === project.id ? project : p));
                    load();
                  }}
                  onCancel={closePane}
                />
              ) : groupPane ? (
                <GroupPaneContent
                  pane={groupPane}
                  projects={projects}
                  groups={groups}
                  onDone={async message => { closePane(); toast.success(message); await load(); }}
                  onCancel={closePane}
                />
              ) : undefined
            ) : undefined,
          }}
        >
          <header className={styles.header}>
            <div>
              <h1 className={styles.heading}>Projects</h1>
              <p className={styles.subtitle}>
                {loading ? 'Loading your projects…' : projects.length === 0 ? 'Nothing here yet' : plural(projects.length, 'project')}
              </p>
            </div>
            <div className={styles.actions}>
              <AppMoreMenu>
                {mode !== 'cloud' && <AdoptLauncher onSaved={load} />}
                <ZestButton onClick={() => setGroupPane({ mode: 'new' })} zest={{ buttonStyle: 'outline', semanticType: 'add' }}>
                  New group
                </ZestButton>
                {(loading || projects.length > 0) && (
                  <ZestButton onClick={() => setImportOpen(true)} zest={{ buttonStyle: 'outline', semanticType: 'import' }}>
                    Import
                  </ZestButton>
                )}
              </AppMoreMenu>
              {(loading || projects.length > 0) && (
                <ZestButton onClick={openNew} zest={{ semanticType: 'new' }}>
                  New Project
                </ZestButton>
              )}
            </div>
          </header>

          <ScriptDeployBanner projects={projects} onSwitched={() => void load()} />

          {!loading && projects.length === 0 && (
            <section className={styles.empty}>
              <h2 className={styles.emptyTitle}>No projects yet</h2>
              <p className={styles.emptyText}>
                A project tells ShipRight how to build and ship your app. Create one to get started, or bring in one you exported earlier.
              </p>
              <div className={styles.emptyActions}>
                <ZestButton onClick={openNew} zest={{ semanticType: 'new' }}>New project</ZestButton>
                <ZestButton onClick={() => setImportOpen(true)} zest={{ buttonStyle: 'outline', semanticType: 'import' }}>Import</ZestButton>
              </div>
            </section>
          )}

          {loading && (
            <div className={styles.grid}>
              {[0, 1, 2].map(i => (
                <div key={i} className={`${styles.card} ${styles.skeletonCard}`}>
                  <div className={`skeleton ${styles.skeletonTitle}`} />
                  <div className={`skeleton ${styles.skeletonMeta}`} />
                  <div className={styles.skeletonChips}>
                    <div className={`skeleton ${styles.skeletonChip}`} />
                    <div className={`skeleton ${styles.skeletonChip}`} />
                  </div>
                </div>
              ))}
            </div>
          )}

          {!loading && projects.length > 0 && (
            groups.length > 0 ? (
              <>
                {tree.groups.map(node => renderNode(node))}
                {tree.ungrouped.length > 0 && (
                  <section className={styles.group}>
                    <div className={styles.groupHeader}>
                      <button type="button" className={styles.groupToggle}
                        aria-expanded={!isCollapsed(UNGROUPED)}
                        onClick={() => toggleGroup(UNGROUPED)}>
                        <span className={styles.groupDot} data-colour="none" aria-hidden="true" />
                        <span className={styles.groupName}>Ungrouped</span>
                        <span className={styles.groupCount}>{plural(tree.ungrouped.length, 'project')}</span>
                        {groupChevron(!isCollapsed(UNGROUPED))}
                      </button>
                    </div>
                    {!isCollapsed(UNGROUPED) && (
                      <div className={styles.groupBody}>
                        <div className={styles.grid}>{tree.ungrouped.map(renderCard)}</div>
                      </div>
                    )}
                  </section>
                )}
              </>
            ) : (
              <div className={styles.grid}>{projects.map(renderCard)}</div>
            )
          )}
        </ZestResponsiveLayout>
        {importOpen && (
          <ImportBundleDialog
            onClose={() => setImportOpen(false)}
            onImported={() => load()}
          />
        )}
        {secretExport && (
          <ExportProjectDialog
            projectId={secretExport.id!}
            projectName={secretExport.name}
            onClose={() => setSecretExport(null)}
            onExported={() => toast.success(`'${secretExport.name}' exported with secrets. Keep the file and passphrase safe.`)}
          />
        )}
      </AppShell>
    </>
  );
}

/** The side pane for a group: create, rename, delete (ungrouping its projects) or move a project into one. */
function GroupPaneContent({ pane, projects, groups, onDone, onCancel }: {
  pane: GroupPane;
  projects: IProject[];
  groups: IProjectGroup[];
  onDone: (message: string) => Promise<void>;
  onCancel: () => void;
}) {
  const [name, setName] = useState(pane.mode === 'rename' ? pane.group.name : '');
  const [target, setTarget] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const held = pane.mode === 'delete'
    ? projects.filter(p => p.groupId === pane.group.id).length
    : 0;

  const save = async () => {
    setBusy(true);
    setError(null);
    try {
      if (pane.mode === 'new' || pane.mode === 'rename') {
        if (!name.trim()) { setError('Give this group a name.'); return; }
        if (pane.mode === 'new') await api.post('/api/project-groups', { name: name.trim() });
        else await api.put(`/api/project-groups/${pane.group.id}`, { name: name.trim() });
        await onDone(pane.mode === 'new' ? `Group '${name.trim()}' created.` : `Group renamed to '${name.trim()}'.`);
      } else if (pane.mode === 'move') {
        await api.put(`/api/projects/${pane.project.id}`, { ...pane.project, groupId: target || '' });
        await onDone(target
          ? `'${pane.project.name}' moved.`
          : `'${pane.project.name}' is now ungrouped.`);
      } else {
        const query = held > 0 ? '?moveTo=none' : '';
        await api.delete(`/api/project-groups/${pane.group.id}${query}`);
        await onDone(held > 0
          ? `Group deleted; ${plural(held, 'project')} moved to Ungrouped.`
          : 'Group deleted.');
      }
    } catch (e) {
      setError(messageOf(e, 'That did not work. Try again.'));
    } finally {
      setBusy(false);
    }
  };

  if (pane.mode === 'delete') {
    return (
      <div className={styles.paneBody}>
        <p className={styles.paneText}>
          {held > 0
            ? `This group holds ${plural(held, 'project')}. Deleting it moves them to Ungrouped; nothing is deleted.`
            : 'This group is empty. Deleting it cannot be undone.'}
        </p>
        {error && <p className={styles.paneError}>{error}</p>}
        <div className={styles.paneActions}>
          <ZestButton onClick={save} disabled={busy} zest={{ semanticType: 'delete' }}>
            {busy ? 'Deleting…' : held > 0 ? 'Delete and ungroup' : 'Delete group'}
          </ZestButton>
          <ZestButton onClick={onCancel} zest={{ buttonStyle: 'outline', semanticType: 'cancel' }}>Cancel</ZestButton>
        </div>
      </div>
    );
  }

  if (pane.mode === 'move') {
    const roots = groups.filter(g => !g.parentId);
    return (
      <div className={styles.paneBody}>
        <p className={styles.paneText}>Choose where <strong>{pane.project.name}</strong> should be listed.</p>
        <label className={styles.paneLabel} htmlFor="move-group">Group</label>
        <select id="move-group" className={styles.paneInput} value={target} onChange={e => setTarget(e.target.value)}>
          <option value="">Ungrouped</option>
          {roots.map(group => <option key={group.id} value={group.id}>{group.name}</option>)}
        </select>
        {error && <p className={styles.paneError}>{error}</p>}
        <div className={styles.paneActions}>
          <ZestButton onClick={save} disabled={busy} zest={{ semanticType: 'save' }}>
            {busy ? 'Moving…' : 'Move'}
          </ZestButton>
          <ZestButton onClick={onCancel} zest={{ buttonStyle: 'outline', semanticType: 'cancel' }}>Cancel</ZestButton>
        </div>
      </div>
    );
  }

  return (
    <div className={styles.paneBody}>
      <p className={styles.paneText}>
        Groups are places to list projects. They never change a project's settings, secrets or who can see it.
      </p>
      <label className={styles.paneLabel} htmlFor="group-name">Name</label>
      <input
        id="group-name" className={styles.paneInput} value={name} autoFocus
        onChange={e => { setName(e.target.value); setError(null); }}
        onKeyDown={e => { if (e.key === 'Enter') void save(); }}
        placeholder="Acme" />
      {error && <p className={styles.paneError}>{error}</p>}
      <div className={styles.paneActions}>
        <ZestButton onClick={save} disabled={busy} zest={{ semanticType: 'save' }}>
          {busy ? 'Saving…' : pane.mode === 'new' ? 'Create group' : 'Save'}
        </ZestButton>
        <ZestButton onClick={onCancel} zest={{ buttonStyle: 'outline', semanticType: 'cancel' }}>Cancel</ZestButton>
      </div>
    </div>
  );
}
