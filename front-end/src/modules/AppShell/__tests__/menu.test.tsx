import { visibleMenu } from '../menu';

const go = () => () => undefined;
const menu = (mode: string | null, isAdmin = true) => visibleMenu({ mode, isAdmin, go });
const ids = (items: any[]) => items.map((item) => item.id);
const childrenOf = (items: any[], id: string) => ids(items.find((item) => item.id === id)?.children ?? []);

describe('navigation', () => {
  it('leads with the four things people come to do', () => {
    expect(ids(menu('cloud'))).toEqual(['home', 'projects', 'servers', 'backups', 'advanced', 'settings']);
  });

  it('tucks the specialist tools under Advanced', () => {
    expect(childrenOf(menu('cloud'), 'advanced')).toEqual(
      ['pipelines', 'watch-branch', 'history', 'monitoring', 'terminal', 'databases', 'tailnets', 'resources']);
  });

  it('puts AI under Settings instead of its own top-level entry', () => {
    expect(ids(menu('cloud'))).not.toContain('ai');
    expect(childrenOf(menu('cloud'), 'settings')).toContain('ai');
  });

  it('never shows the Windows-only utilities in cloud mode', () => {
    expect(childrenOf(menu('cloud'), 'settings')).not.toContain('utilities');
    expect(childrenOf(menu('desktop'), 'settings')).toEqual(['team', 'utilities']);
  });

  it('hides preferences and AI from a desktop app, which has no signed-in person', () => {
    const desktop = childrenOf(menu('desktop'), 'settings');
    expect(desktop).not.toContain('preferences');
    expect(desktop).not.toContain('ai');
  });

  it('hides administration from a member but keeps the rest', () => {
    const member = menu('cloud', false);
    expect(childrenOf(member, 'advanced')).not.toContain('tailnets');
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
