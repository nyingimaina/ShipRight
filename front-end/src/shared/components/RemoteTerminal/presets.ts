export interface TerminalPreset {
  label: string;
  /** Plain-language hover text for non-technical users. */
  hint: string;
  /** `{dir}` is replaced by the compose folder; presets that use it are hidden when no folder is known. */
  command: string;
}

/**
 * Quick commands describe what a server or a stack is doing, not what ShipRight happens to run. Nothing here names a
 * container or an image: where a container is needed, the shell picks the newest, or the one that stopped last, so it
 * works for any compose project, database or app.
 */
export const TERMINAL_PRESETS: TerminalPreset[] = [
  {
    label: 'What is running?',
    hint: 'Every container on this server, with the image it runs and whether it is healthy.',
    command: "docker ps -a --format 'table {{.Names}}\\t{{.Image}}\\t{{.Status}}'",
  },
  {
    label: 'Logs from the newest container',
    hint: 'The last 40 lines from the container that started most recently — whichever stack it belongs to.',
    command: `id=$(docker ps -lq); [ -n "$id" ] && docker logs --tail 40 "$id" || echo 'No running containers.'`,
  },
  {
    label: 'Logs from the last stopped container',
    hint: 'The last 40 lines from the container that stopped most recently. Useful when something died.',
    command: `id=$(docker ps -aq --filter status=exited | head -1); [ -n "$id" ] && docker logs --tail 40 "$id" || echo 'No stopped containers.'`,
  },
  {
    label: 'Why did it stop?',
    hint: 'Each container’s name, exit code (0 = clean) and whether the server killed it for using too much memory.',
    command: `ids=$(docker ps -aq); [ -n "$ids" ] && docker inspect -f '{{.Name}} exit={{.State.ExitCode}} oom={{.State.OOMKilled}}' $ids || echo 'No containers.'`,
  },
  { label: 'Memory and disk', hint: 'Free memory and free disk space on this server.', command: 'free -m; df -h /' },
  { label: 'Listening ports', hint: 'The TCP and UDP ports this server is listening on.', command: 'ss -tuln' },
  {
    label: 'Compose services',
    hint: 'The services in the compose file in this project folder, with their state and ports.',
    command: `cd '{dir}' && docker compose ps`,
  },
  {
    label: 'Images to deploy',
    hint: 'The image versions this project’s compose file would pull right now.',
    command: `cd '{dir}' && docker compose config --images`,
  },
];

/** Presets usable right now: those needing the compose folder are dropped when it is unknown. */
export function presetsFor(dir?: string): (TerminalPreset & { resolved: string })[] {
  const d = dir?.trim().replace(/\/+$/, '');
  return TERMINAL_PRESETS
    .filter(p => !p.command.includes('{dir}') || !!d)
    .map(p => ({ ...p, resolved: p.command.replace('{dir}', d ?? '') }));
}
