import { visibleMenu } from '../menu';

const go = () => () => undefined;
const menu = (mode: string | null, isAdmin = true) => visibleMenu({ mode, isAdmin, go });
const ids = (items: any[]) => items.map((item) => item.id);
const childrenOf = (items: any[], id: string) => ids(items.find((item) => item.id === id)?.children ?? []);

describe('navigation', () => {
  it('offers six destinations, each answering one question', () => {
    expect(ids(menu('cloud'))).toEqual(['projects', 'servers', 'deploy', 'operate', 'workspace', 'settings']);
  });

  it('keeps everything about shipping under Deploy, with no second way to set up a project', () => {
    expect(childrenOf(menu('cloud'), 'deploy')).toEqual(['pipelines', 'watch-branch', 'history']);
  });

  it('keeps everything about looking after what runs under Operate', () => {
    expect(childrenOf(menu('cloud'), 'operate')).toEqual(['monitoring', 'terminal', 'backups', 'databases']);
  });

  it('keeps people and shared assets under Workspace', () => {
    expect(childrenOf(menu('cloud'), 'workspace')).toEqual(['team', 'tailnets', 'resources']);
  });

  it('puts AI under Settings instead of its own top-level entry', () => {
    expect(ids(menu('cloud'))).not.toContain('ai');
    expect(childrenOf(menu('cloud'), 'settings')).toContain('ai');
  });

  it('never shows the Windows-only utilities in cloud mode', () => {
    expect(childrenOf(menu('cloud'), 'settings')).not.toContain('utilities');
    expect(childrenOf(menu('desktop'), 'settings')).toEqual(['utilities']);
  });

  it('hides preferences and AI from a desktop app, which has no signed-in person', () => {
    const desktop = childrenOf(menu('desktop'), 'settings');
    expect(desktop).not.toContain('preferences');
    expect(desktop).not.toContain('ai');
  });

  it('hides administration from a member but keeps the rest', () => {
    const member = menu('cloud', false);
    expect(childrenOf(member, 'workspace')).toEqual(['resources']);
    expect(childrenOf(member, 'settings')).toEqual(['preferences']);
  });

  it('gives every leaf a unique path', () => {
    const paths = menu('cloud')
      .flatMap((item: any) => (item.children ? item.children : [item]))
      .map((leaf: any) => leaf.onClick)
      .filter(Boolean);
    expect(paths).toHaveLength(new Set(paths).size);
  });
});
