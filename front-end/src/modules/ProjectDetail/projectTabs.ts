import type { ZestTabItem } from 'jattac.libs.web.zest-tabs';
import type { IProject } from '@/shared/types/IProject';

export type ProjectTab = 'overview' | 'fast-deploy' | 'build' | 'deploy' | 'database' | 'logs' | 'terminal';

/**
 * The tabs a project shows. Direct Deploy is its own place: it is a complete workflow (connect, check, build, release,
 * roll back), so it does not belong in the middle of the overview. A project without a server has nothing to deploy
 * to, so it does not get the tab.
 */
export function projectTabs(project: Pick<IProject, 'server' | 'services' | 'database'>): ZestTabItem<ProjectTab>[] {
  const hasServer = !!project.server.host;
  const hasServices = project.services.length > 0;
  const tabs: ZestTabItem<ProjectTab>[] = [{ label: 'Overview', value: 'overview' }];
  if (hasServer) tabs.push({ label: 'Direct Deploy', value: 'fast-deploy' });
  if (hasServices) tabs.push({ label: 'Build & Deploy', value: 'build' });
  if (project.database) tabs.push({ label: 'Database', value: 'database' });
  if (hasServer) tabs.push({ label: 'Logs', value: 'logs' });
  if (hasServer) tabs.push({ label: 'Terminal', value: 'terminal' });
  return tabs;
}
