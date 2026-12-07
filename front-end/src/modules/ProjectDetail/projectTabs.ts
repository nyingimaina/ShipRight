import type { ZestTabItem } from 'jattac.libs.web.zest-tabs';
import type { IProject } from '@/shared/types/IProject';

export type ProjectTab = 'overview' | 'fast-deploy' | 'build' | 'deploy' | 'database' | 'logs' | 'terminal';

/**
 * The tabs a project shows. Direct Deploy is its own place: it is a complete workflow (connect, check, build, release,
 * roll back), so it does not belong in the middle of the overview. It appears only when the project actually has code
 * to deploy: a database-only project has a server but nothing to build, and an empty Direct Deploy tab would lie.
 */
export function projectTabs(
  project: Pick<IProject, 'server' | 'services' | 'database' | 'gitRepos' | 'source' | 'type'>,
): ZestTabItem<ProjectTab>[] {
  const hasServer = !!project.server.host;
  const hasServices = project.services.length > 0;
  const hasCode = hasServices
    || (project.gitRepos?.length ?? 0) > 0
    || project.source?.kind === 'GitRepository'
    || (hasServer && project.type !== 'Freeform');

  const tabs: ZestTabItem<ProjectTab>[] = [{ label: 'Overview', value: 'overview' }];
  if (hasServer && hasCode) tabs.push({ label: 'Direct Deploy', value: 'fast-deploy' });
  if (hasServices) tabs.push({ label: 'Build & Deploy', value: 'build' });
  if (project.database) tabs.push({ label: 'Database', value: 'database' });
  if (hasServer) tabs.push({ label: 'Logs', value: 'logs' });
  if (hasServer) tabs.push({ label: 'Terminal', value: 'terminal' });
  return tabs;
}
