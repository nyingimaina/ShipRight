/** Where a terminal's socket lives. kept out of the component so the scheme and path can be checked on their own. */
export function shellPath(projectId?: string, serverId?: string): string | null {
  if (serverId) return `/api/servers/${serverId}/ssh/shell`;
  if (projectId) return `/api/projects/${projectId}/ssh/shell`;
  return null;
}

export function shellUrl(path: string, protocol: string, host: string): string {
  return `${protocol === 'https:' ? 'wss:' : 'ws:'}//${host}${path}`;
}
