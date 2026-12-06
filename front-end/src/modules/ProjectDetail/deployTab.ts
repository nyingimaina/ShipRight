import type { ZestTabItem } from 'jattac.libs.web.zest-tabs';
import type { IProject } from '@/shared/types/IProject';

export interface DeployTabOptions {
  /**
   * True when the project's Direct Deploy is configured. Two deploy surfaces on one project is a decision the person
   * should never have to make, so the legacy tab steps aside once Direct Deploy owns deploying.
   */
  hideLegacyDeploy?: boolean;
}

/**
 * Whether the overview should show the build-machine cards (compose repo, clean-copy switch, image clean-up and the
 * space images take on this machine). A project deployed Direct from its repository has none of those on this
 * machine: its builds happen on its own server, so the cards would describe something that does not exist.
 */
export const showsBuildMachineCards = (directDeploy: 'on' | 'off' | 'unknown') => directDeploy !== 'on';

/**
 * Adds the "Deploy" tab (streams the project's server deploy) right after "Build & Deploy".
 * A project with no server has nothing to deploy to; a project that is not a deploy project (features.deploy is
 * false) or one that has Direct Deploy configured hides the legacy tab entirely, so Direct Deploy is the only deploy
 * surface a novice sees.
 */
export function withDeployTab<T extends string>(
  tabs: ZestTabItem<T>[],
  project: Pick<IProject, 'serverId' | 'features'>,
  options: DeployTabOptions = {},
): ZestTabItem<T | 'deploy'>[] {
  if (options.hideLegacyDeploy) return tabs;
  if (!project.serverId || project.features?.deploy === false) return tabs;
  const after = tabs.findIndex(t => t.value === 'build');
  const at = after >= 0 ? after + 1 : Math.min(1, tabs.length);
  return [...tabs.slice(0, at), { label: 'Deploy', value: 'deploy' as const }, ...tabs.slice(at)];
}
