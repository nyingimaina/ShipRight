import { projectTabs } from '../projectTabs';

const project = (over: Record<string, unknown> = {}) => ({
  server: { host: '203.0.113.10' },
  services: [],
  database: null,
  ...over,
} as never);

describe('projectTabs', () => {
  it('gives a project with a server its own Direct Deploy tab, before the other tabs', () => {
    const tabs = projectTabs(project());

    expect(tabs.map((tab) => tab.value)).toEqual(['overview', 'fast-deploy', 'logs', 'terminal']);
    expect(tabs.find((tab) => tab.value === 'fast-deploy')?.label).toBe('Direct Deploy');
  });

  it('does not offer Direct Deploy when there is no server to deploy to', () => {
    const values = projectTabs(project({ server: { host: '' } })).map((tab) => tab.value);

    expect(values).not.toContain('fast-deploy');
  });

  it('keeps the build and database tabs where they belong', () => {
    const values = projectTabs(project({
      services: [{ name: 'web' }],
      database: { databaseName: 'shop' },
    })).map((tab) => tab.value);

    expect(values).toEqual(['overview', 'fast-deploy', 'build', 'database', 'logs', 'terminal']);
  });
});
