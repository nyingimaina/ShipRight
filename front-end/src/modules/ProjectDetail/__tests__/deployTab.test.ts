import { withDeployTab, showsBuildMachineCards } from '../deployTab';

const tabs = (...values: string[]) => values.map(v => ({ label: v, value: v }));
const project = (serverId?: string, deploy?: boolean) => ({ serverId, features: deploy === undefined ? {} : { deploy } } as any);

describe('withDeployTab', () => {
  it('adds a Deploy tab straight after Build & Deploy when the project has a server', () => {
    const result = withDeployTab(tabs('overview', 'build', 'logs'), project('srv-1', true));
    expect(result.map(t => t.value)).toEqual(['overview', 'build', 'deploy', 'logs']);
    expect(result[2].label).toBe('Deploy');
  });

  it('puts Deploy after Overview when there is no Build & Deploy tab', () => {
    const result = withDeployTab(tabs('overview', 'logs'), project('srv-1', true));
    expect(result.map(t => t.value)).toEqual(['overview', 'deploy', 'logs']);
  });

  it('leaves the tabs alone when the project has no server', () => {
    const input = tabs('overview', 'build');
    expect(withDeployTab(input, project(undefined, true))).toEqual(input);
    expect(withDeployTab(input, project('', true))).toEqual(input);
  });

  it('hides the legacy Deploy tab for a project that is not a deploy project', () => {
    const input = tabs('overview', 'fast-deploy', 'logs');
    expect(withDeployTab(input, project('srv-1', false))).toEqual(input);
  });

  it('hides the legacy Deploy tab once Direct Deploy is configured for the project', () => {
    const input = tabs('overview', 'fast-deploy', 'build', 'logs');
    const result = withDeployTab(input, project('srv-1', true), { hideLegacyDeploy: true });
    expect(result).toEqual(input);
  });

  it('keeps the legacy Deploy tab when Direct Deploy is not configured', () => {
    const input = tabs('overview', 'fast-deploy', 'build', 'logs');
    const result = withDeployTab(input, project('srv-1', true), { hideLegacyDeploy: false });
    expect(result.map(t => t.value)).toEqual(['overview', 'fast-deploy', 'build', 'deploy', 'logs']);
  });

  it('still needs a server before it offers Deploy', () => {
    const input = tabs('overview', 'build');
    expect(withDeployTab(input, project(undefined, true), { hideLegacyDeploy: false })).toEqual(input);
  });

  it('does not change the list it was given', () => {
    const input = tabs('overview', 'build');
    withDeployTab(input, project('srv-1', true));
    expect(input).toHaveLength(2);
  });
});

describe('showsBuildMachineCards', () => {
  it('hides the build-machine cards for a project that deploys Direct from its repository', () => {
    // Compose repo, clean-copy, image clean-up and space all describe this machine's build folder; a Direct Deploy
    // project builds on its own server and has none of them here.
    expect(showsBuildMachineCards('on')).toBe(false);
  });

  it('keeps them while Direct Deploy is off or still being read', () => {
    expect(showsBuildMachineCards('off')).toBe(true);
    expect(showsBuildMachineCards('unknown')).toBe(true);
  });
});
