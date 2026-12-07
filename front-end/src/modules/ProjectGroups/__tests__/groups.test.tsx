import { buildProjectTree, groupColour, projectCount, readCollapsed, toggleCollapsed, writeCollapsed } from '../groups';
import type { IProject, IProjectGroup } from '@/shared/types/IProject';

const project = (name: string, groupId: string | null = null): IProject => ({
  id: name.toLowerCase(), name, groupId, services: [], gitRepos: [], wsl: { workingDir: '' },
  server: { host: '', username: 'ubuntu', sshKeyPath: '', remoteWorkingDir: '', rebuildScript: 'rebuild.sh', deployMode: 'GitScript' },
  createdAt: '', modifiedAt: '',
});

const group = (id: string, name: string, parentId: string | null = null): IProjectGroup => ({
  id, name, parentId, createdAt: '', modifiedAt: '',
});

describe('buildProjectTree', () => {
  it('puts each project under the group it points at, alphabetically', () => {
    const tree = buildProjectTree(
      [project('Web', 'acme'), project('Api', 'acme')],
      [group('acme', 'Acme')],
    );

    expect(tree.groups).toHaveLength(1);
    expect(tree.groups[0].group.name).toBe('Acme');
    expect(tree.groups[0].projects.map(p => p.name)).toEqual(['Api', 'Web']);
    expect(tree.ungrouped).toEqual([]);
  });

  it('keeps an empty group, so a new place can be made before there is anything in it', () => {
    const tree = buildProjectTree([], [group('acme', 'Acme')]);

    expect(tree.groups[0].projects).toEqual([]);
  });

  it('nests one level and keeps the parent order alphabetical', () => {
    const tree = buildProjectTree(
      [project('Shop', 'shop')],
      [group('shop', 'Shop', 'acme'), group('acme', 'Acme')],
    );

    expect(tree.groups.map(n => n.group.name)).toEqual(['Acme']);
    expect(tree.groups[0].children.map(n => n.group.name)).toEqual(['Shop']);
    expect(tree.groups[0].children[0].projects.map(p => p.name)).toEqual(['Shop']);
    expect(projectCount(tree.groups[0])).toBe(1);
  });

  it('shows a project whose group is gone under Ungrouped instead of losing it', () => {
    const tree = buildProjectTree([project('Orphan', 'deleted-group')], []);

    expect(tree.groups).toEqual([]);
    expect(tree.ungrouped.map(p => p.name)).toEqual(['Orphan']);
  });

  it('treats no group and an empty group the same', () => {
    const tree = buildProjectTree([project('A', null), project('B', '')], [group('acme', 'Acme')]);

    expect(tree.ungrouped.map(p => p.name)).toEqual(['A', 'B']);
  });
});

describe('groupColour', () => {
  it('gives the same group the same colour every time, from a small fixed palette', () => {
    expect(groupColour('acme')).toBe(groupColour('acme'));
    expect(['1', '2', '3', '4', '5', '6']).toContain(groupColour('acme'));
  });
});

describe('collapse', () => {
  const storage = (initial: string | null = null) => {
    let value = initial;
    return {
      getItem: () => value,
      setItem: (_key: string, next: string) => { value = next; },
    };
  };

  it('reads a saved set and ignores anything that is not a list of ids', () => {
    expect([...readCollapsed(storage('["a","b"]'))]).toEqual(['a', 'b']);
    expect([...readCollapsed(storage('not json'))]).toEqual([]);
    expect([...readCollapsed(storage('{"a":1}'))]).toEqual([]);
  });

  it('toggles a group open and closed, and writes the result', () => {
    const store = storage();
    const closed = toggleCollapsed(new Set(), 'acme');
    expect(closed.has('acme')).toBe(true);
    writeCollapsed(store, closed);
    expect(readCollapsed(store).has('acme')).toBe(true);

    const reopened = toggleCollapsed(closed, 'acme');
    expect(reopened.has('acme')).toBe(false);
  });
});
