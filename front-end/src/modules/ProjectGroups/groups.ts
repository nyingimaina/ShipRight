import type { IProject, IProjectGroup } from '@/shared/types/IProject';

export interface ProjectGroupNode {
  group: IProjectGroup;
  projects: IProject[];
  children: ProjectGroupNode[];
}

export interface ProjectTree {
  groups: ProjectGroupNode[];
  /** Projects with no group, or with one that no longer exists. */
  ungrouped: IProject[];
}

const byName = (a: string, b: string) => a.localeCompare(b, undefined, { sensitivity: 'base' });

/**
 * Projects are listed under the group they point at. A project pointing at a group that no longer exists is not
 * lost: it appears under Ungrouped, because a dangling id is a data problem, not a place to hide a project.
 * Ordering is alphabetical everywhere, so two loads never reshuffle the page.
 */
export function buildProjectTree(projects: IProject[], groups: IProjectGroup[]): ProjectTree {
  const known = new Set(groups.map(g => g.id));
  const roots = groups.filter(g => !g.parentId || !known.has(g.parentId));
  const childrenOf = (parentId: string) =>
    groups.filter(g => g.parentId === parentId && known.has(g.parentId));

  const projectsOf = (groupId: string) =>
    projects
      .filter(p => p.groupId === groupId)
      .sort((a, b) => byName(a.name, b.name));

  const node = (group: IProjectGroup): ProjectGroupNode => ({
    group,
    projects: projectsOf(group.id),
    children: childrenOf(group.id)
      .sort((a, b) => byName(a.name, b.name))
      .map(node),
  });

  return {
    groups: roots.sort((a, b) => byName(a.name, b.name)).map(node),
    ungrouped: projects
      .filter(p => !p.groupId || !known.has(p.groupId))
      .sort((a, b) => byName(a.name, b.name)),
  };
}

/** Every project a group shows, counting the groups inside it. */
export function projectCount(node: ProjectGroupNode): number {
  return node.projects.length + node.children.reduce((total, child) => total + projectCount(child), 0);
}

const PALETTE = ['1', '2', '3', '4', '5', '6'];

/** A stable colour per group: the same group keeps its colour across reloads and machines. */
export function groupColour(groupId: string): string {
  let hash = 0;
  for (let i = 0; i < groupId.length; i++) hash = ((hash << 5) - hash + groupId.charCodeAt(i)) | 0;
  return PALETTE[Math.abs(hash) % PALETTE.length];
}

export const COLLAPSE_KEY = 'shipright.projectGroups.collapsed';

export function readCollapsed(storage: Pick<Storage, 'getItem'> | null): Set<string> {
  try {
    const raw = storage?.getItem(COLLAPSE_KEY);
    const parsed = raw ? (JSON.parse(raw) as unknown) : [];
    return new Set(Array.isArray(parsed) ? parsed.filter((x): x is string => typeof x === 'string') : []);
  } catch {
    return new Set();
  }
}

export function writeCollapsed(storage: Pick<Storage, 'setItem'> | null, collapsed: Set<string>): void {
  try {
    storage?.setItem(COLLAPSE_KEY, JSON.stringify([...collapsed]));
  } catch {
    // storage blocked: the page still works, it just does not remember
  }
}

export function toggleCollapsed(collapsed: Set<string>, groupId: string): Set<string> {
  const next = new Set(collapsed);
  if (next.has(groupId)) next.delete(groupId); else next.add(groupId);
  return next;
}
