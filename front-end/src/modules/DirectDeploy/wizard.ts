/** Pure rules for the Direct Deploy wizard. They mirror the server's bootstrap rules so a bad step is caught on screen. */

import type {
  BootstrapRequest, BootstrapServiceInput, ComposeAnalysis, DetectedSupport, GitInspection,
} from '@/shared/types/IBootstrap';

export type StepId = 'repo' | 'found' | 'target' | 'review';

export const STEPS: { id: StepId; label: string }[] = [
  { id: 'repo', label: 'Repository' },
  { id: 'found', label: 'What we found' },
  { id: 'target', label: 'Server' },
  { id: 'review', label: 'Review' },
];

export const stepNumber = (step: StepId) => STEPS.findIndex(s => s.id === step) + 1;

export interface RepoForm {
  url: string;
  branch: string;
  /** Read-only token for a private repository, used once and never stored. */
  token: string;
  /** A token already saved under Resources; shared by every repository on the same host. */
  credentialResourceId: string;
}

export interface TargetForm {
  /** Empty means "make a new server". */
  serverId: string;
  serverName: string;
  host: string;
  username: string;
  sshKeyPath: string;
  remoteWorkingDir: string;
}

export interface WizardState {
  repo: RepoForm;
  inspection: GitInspection | null;
  composeFile: string;
  analysis: ComposeAnalysis | null;
  services: BootstrapServiceInput[];
  projectName: string;
  target: TargetForm;
  envText: string;
  networking: NetworkingForm;
  /** The database each detected support service should be generated as, when the evidence allowed a choice. */
  supportChoices: SupportChoice;
}

export interface NetworkingForm {
  enabled: boolean;
  hostname: string;
  service: string;
  port: number;
}

export const emptyNetworking = (): NetworkingForm => ({ enabled: false, hostname: '', service: '', port: 0 });

export const emptyTarget = (): TargetForm => ({
  serverId: '', serverName: '', host: '', username: 'ubuntu', sshKeyPath: '', remoteWorkingDir: '',
});

export const emptyState = (): WizardState => ({
  repo: { url: '', branch: '', token: '', credentialResourceId: '' },
  inspection: null,
  composeFile: '',
  analysis: null,
  services: [],
  projectName: '',
  target: emptyTarget(),
  envText: '',
  networking: emptyNetworking(),
  supportChoices: {},
});

// ── repository ───────────────────────────────────────────────────────────────

const HAS_SECRET = /^(https?:\/\/[^/\s@]+@|ssh:\/\/[^/\s@]+:[^/\s@]*@)/i;

/** Plain words for the address box. A secret in the address is refused, as the server refuses it. */
export function repoProblem(url: string): string | null {
  const value = url.trim();
  if (!value) return 'Paste the address of your repository.';
  if (HAS_SECRET.test(value))
    return 'That address contains a password or token. Remove it, and put the token in the box below instead.';
  if (/\s/.test(value)) return 'A repository address has no spaces.';
  if (!/^(https?:\/\/|git@|ssh:\/\/)/i.test(value))
    return 'Start with https:// (or git@host:owner/repo.git for SSH). This is the address you clone.';
  return null;
}

export function branchProblem(branch: string): string | null {
  const value = branch.trim();
  if (!value) return 'Choose the branch that should go live.';
  if (!/^[A-Za-z0-9][A-Za-z0-9/_.-]*$/.test(value) || value.includes('..') || value.endsWith('/'))
    return 'A branch name uses letters, digits and / . _ - only.';
  return null;
}

/** The host part of an https address, or empty when the address is not one. */
export function hostOf(url: string): string {
  try {
    const parsed = new URL(url.trim());
    return parsed.protocol === 'https:' ? parsed.hostname : '';
  } catch {
    return '';
  }
}

/**
 * Turns anything a person may paste into the plain host that acts as the namespace: a full address, an SSH address,
 * a value with "www." or capitals. Everything after the host (owner, path, port) is dropped.
 */
export function normaliseHost(value: string): string {
  let host = (value ?? '').trim().toLowerCase();
  if (!host) return '';

  // git@github.com:owner/repo.git and ssh://git@github.com/owner/repo
  host = host.replace(/^ssh:\/\//, '');
  const at = host.lastIndexOf('@');
  if (at >= 0) host = host.slice(at + 1);
  host = host.replace(/^[a-z]+:\/\//, '');

  // Cut a path, a port or an SSH colon form; a bare hostname has none of these.
  host = host.split('/')[0].split(':')[0];
  host = host.split('?')[0].split('#')[0];
  host = host.replace(/^www\./, '').replace(/\.$/, '');
  return host;
}

/** A token's host is its namespace: it must be a plain domain, with no address around it. */
export function hostProblem(host: string): string | null {
  const value = normaliseHost(host);
  if (!value) return 'Enter the domain this token belongs to, for example github.com.';
  if (/\s/.test(value)) return 'A domain has no spaces.';
  if (!/^[a-z0-9](?:[a-z0-9-]*[a-z0-9])?(?:\.[a-z0-9](?:[a-z0-9-]*[a-z0-9])?)+$/.test(value))
    return 'Use a domain like github.com or git.mycompany.com.';
  return null;
}

/** A saved credential works with an https address; an SSH address uses a deploy key instead. */
export const usableAsSavedCredential = (url: string) => hostOf(url) !== '';

/** The name says which account this token is for; the domain is a separate field, so it is not repeated here. */
export function suggestCredentialName(inspection: GitInspection | null): string {
  const owner = inspection?.owner?.trim();
  return owner || 'token';
}

export function credentialNameProblem(name: string): string | null {
  const value = name.trim();
  if (!value) return 'Give this token a name, so you can recognise it later.';
  if (value.length > 80) return 'Use 80 characters or fewer.';
  return null;
}

/** A deploy key is for an SSH address. An https address uses a saved credential, or nothing when it is public. */
export function useDeployKey(url: string, credentialResourceId: string): boolean {
  const address = url.trim();
  if (credentialResourceId) return false;
  return /^(git@|ssh:\/\/)/i.test(address);
}

const slug = (value: string) =>
  value.toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '') || 'app';

export const suggestProjectName = (inspection: GitInspection | null) => (inspection ? slug(inspection.name) : '');

/** The branch to preselect once the repository answers. A branch the person already typed always wins. */
export function branchAfterInspection(inspection: GitInspection, current: string): string {
  const typed = current.trim();
  if (typed) return typed;
  return inspection.defaultBranch || 'main';
}

// ── what we found ────────────────────────────────────────────────────────────

/** Services the deployment can actually build: those with a Dockerfile, in the chosen compose file. */
export function buildableServices(analysis: ComposeAnalysis | null): BootstrapServiceInput[] {
  if (!analysis) return [];
  return analysis.services
    .filter(service => service.build)
    .map(service => ({
      name: service.name,
      image: service.image ?? '',
      dockerfile: service.build?.dockerfile || 'Dockerfile',
      context: service.build?.context || '.',
      target: service.build?.target ?? null,
    }))
    .map(service => ({ ...service, image: service.image || `${slug(service.name)}` }));
}

export interface MissingFiles {
  compose: string | null;
  reason: string;
}

/**
 * A repository can be read but not deployed: no compose file, or a compose file with nothing to build. In that case
 * the person gets the file ShipRight would need, ready to copy into their repository - never a silent guess.
 */
export function missingDeployFiles(inspection: GitInspection | null, analysis: ComposeAnalysis | null): MissingFiles | null {
  if (!inspection) return { compose: null, reason: 'Look at the repository first.' };
  const branch = inspection.readBranch || inspection.defaultBranch;

  if (inspection.composeFiles.length === 0) {
    if (inspection.dockerfiles.length === 0)
      return {
        compose: null,
        reason: `Nothing to build on ${branch}: that branch has no Dockerfile and no compose file. Choose another branch above, or add a Dockerfile for your app and save it.`,
      };
    return {
      compose: composeFromDockerfiles(inspection),
      reason: `Nothing to build on ${branch} yet. Here is a compose file made from the Dockerfiles found on that branch. Add it to the repository, then read the branch again.`,
    };
  }

  if (analysis && buildableServices(analysis).length === 0)
    return {
      compose: null,
      reason: `${analysis.path} on ${branch} has nothing to build: no service in it has a build: section. Add a build: section for each service ShipRight should build, or choose a compose file that has one.`,
    };

  return null;
}

/** The tag variable the deploy sets, so the running image is the one that was just built. */
export const tagVariable = (service: string) =>
  `${service.toUpperCase().replace(/[^A-Z0-9]+/g, '_')}_TAG`;

/** A compose file for a repository that has Dockerfiles but no compose. Deterministic and plain, nothing ShipRight-only. */
export function composeFromDockerfiles(inspection: GitInspection): string {
  const name = slug(inspection.name);
  const lines = [
    '# Added by ShipRight. It is plain Docker Compose and keeps working without ShipRight.',
    `name: ${name}`,
    '',
    'services:',
  ];

  const services = composeCandidates(inspection);
  if (services.length === 0) {
    lines.push('  app:', '    build:', '      context: .', '      dockerfile: Dockerfile',
      `    image: \${APP_TAG:-${name}:latest}`);
    return lines.join('\n');
  }

  for (const service of services) {
    const image = `${name}-${service.name}`.replace(/[^a-z0-9_.-]+/g, '-');
    lines.push(
      `  ${service.name}:`,
      '    build:',
      `      context: ${service.context}`,
      `      dockerfile: ${service.dockerfile}`,
      `    image: \${${tagVariable(service.name)}:-${image}:latest}`,
      '    restart: unless-stopped',
    );
  }

  for (const block of supportServicesFor(inspection)) lines.push(block);
  return lines.join('\n');
}

export type SupportChoice = Record<string, string>;

/** Plain words for a database kind, for a picker or a label. */
export const supportKindLabel = (kind: string): string =>
  ({ postgres: 'PostgreSQL', mysql: 'MySQL', mariadb: 'MariaDB', mssql: 'SQL Server' } as Record<string, string>)[kind] ?? kind;

/**
 * The inspection with any database choices the person made applied. A signal that names no product stays out until a
 * choice is made, so nothing is generated on a guess.
 */
export function withSupportChoices(inspection: GitInspection, choices: SupportChoice = {}): GitInspection {
  if (!inspection.support?.length) return inspection;
  return {
    ...inspection,
    support: inspection.support.flatMap(support => {
      const kind = choices[support.service] || support.kind;
      const candidate = support.candidates?.find(item => item.kind === kind);
      return [{ ...support, kind, image: candidate?.image ?? support.image }];
    }),
  };
}

/** Compose blocks for the supporting services the manifests point at. No secrets, no host ports. */
export function supportServicesFor(inspection: GitInspection): string[] {
  if (!inspection.support?.length) return [];
  const lines: string[] = [];
  const volumes: string[] = [];
  const used = new Set<string>(composeCandidates(inspection).map(candidate => candidate.name));

  for (const support of inspection.support) {
    if (!support.kind) continue;   // a database nobody has identified yet: generate nothing until a choice is made
    let name = support.service;
    for (let n = 2; used.has(name); n++) name = `${support.service}-${n}`;
    used.add(name);

    lines.push(`  ${name}:`, `    image: ${support.image}`, '    restart: unless-stopped');
    if (support.kind === 'postgres') {
      lines.push('    environment:', '      POSTGRES_PASSWORD: ${POSTGRES_PASSWORD}');
      lines.push(`    volumes:`, `      - ${name}-data:/var/lib/postgresql/data`);
      volumes.push(`  ${name}-data:`);
    } else if (support.kind === 'mysql') {
      lines.push('    environment:', '      MYSQL_ROOT_PASSWORD: ${MYSQL_ROOT_PASSWORD}');
      lines.push(`    volumes:`, `      - ${name}-data:/var/lib/mysql`);
      volumes.push(`  ${name}-data:`);
    } else if (support.kind === 'mariadb') {
      lines.push('    environment:', '      MARIADB_ROOT_PASSWORD: ${MARIADB_ROOT_PASSWORD}');
      lines.push(`    volumes:`, `      - ${name}-data:/var/lib/mysql`);
      volumes.push(`  ${name}-data:`);
    } else if (support.kind === 'mssql') {
      lines.push('    environment:', '      ACCEPT_EULA: "Y"', '      MSSQL_SA_PASSWORD: ${MSSQL_SA_PASSWORD}');
      lines.push(`    volumes:`, `      - ${name}-data:/var/opt/mssql`);
      volumes.push(`  ${name}-data:`);
    } else if (support.kind === 'redis') {
      lines.push(`    volumes:`, `      - ${name}-data:/data`);
      volumes.push(`  ${name}-data:`);
    } else if (support.kind === 'mongo') {
      lines.push(`    volumes:`, `      - ${name}-data:/data/db`);
      volumes.push(`  ${name}-data:`);
    }
  }

  if (volumes.length > 0) lines.push('', 'volumes:', ...volumes);
  return lines;
}

/** One service per Dockerfile, named after its folder (Dockerfile at the root is "app"). */
export function composeCandidates(inspection: GitInspection): { name: string; context: string; dockerfile: string }[] {
  const used = new Set<string>();
  return inspection.dockerfiles.map(file => {
    const parts = file.split('/');
    const filePart = parts.pop() ?? 'Dockerfile';
    const dirs = parts;

    let name = slug(dirs[dirs.length - 1] || 'app').replace(/-/g, '_');
    // Two deep Dockerfiles can share a last folder (services/api and apps/api). Use more of the path so compose
    // keeps both services instead of silently merging them.
    if (used.has(name) && dirs.length > 1) name = slug(dirs.slice(-2).join('-')).replace(/-/g, '_');
    for (let n = 2; used.has(name); n++) name = `${slug(dirs.join('-') || 'app').replace(/-/g, '_')}_${n}`;
    used.add(name);

    return {
      name,
      context: dirs.length > 0 ? dirs.join('/') : '.',
      // Relative to the context, so a Dockerfile one folder down still resolves.
      dockerfile: filePart,
    };
  });
}

// ── target ───────────────────────────────────────────────────────────────────

export function serverProblem(target: TargetForm): string | null {
  if (target.serverId) return null;
  if (!target.host.trim()) return 'Enter the address of the server that will run this app.';
  if (/\s/.test(target.host.trim())) return 'The address has no spaces.';
  if (/^[a-z]+:\/\//i.test(target.host.trim())) return 'Enter just the address, without ssh:// or https://.';
  if (target.host.includes('@')) return 'Enter just the address. The username goes below.';
  if (!target.username.trim()) return 'Enter the user ShipRight signs in as.';
  return null;
}

export function suggestFolder(username: string, projectName: string): string {
  const user = username.trim();
  const name = slug(projectName || 'app');
  if (!user) return '';
  return user === 'root' ? `/root/${name}` : `/home/${user}/${name}`;
}

export function parseEnv(text: string): Record<string, string> {
  const env: Record<string, string> = {};
  for (const raw of text.split('\n')) {
    const line = raw.trim();
    if (!line || line.startsWith('#')) continue;
    const at = line.indexOf('=');
    if (at <= 0) continue;
    env[line.slice(0, at).trim()] = line.slice(at + 1).trim();
  }
  return env;
}

// ── request ──────────────────────────────────────────────────────────────────

/** Everything the reviewed plan needs, and nothing else. A secret never travels in the address. */
export function buildRequest(state: WizardState): BootstrapRequest {
  return {
    preset: 'None',
    projectName: state.projectName.trim(),
    repoUrl: state.repo.url.trim(),
    branch: state.repo.branch.trim(),
    composeFile: state.composeFile.trim(),
    services: state.services,
    env: parseEnv(state.envText),
    serverId: state.target.serverId || undefined,
    serverName: state.target.serverName.trim() || undefined,
    host: state.target.host.trim(),
    username: state.target.username.trim(),
    sshKeyPath: state.target.sshKeyPath.trim(),
    remoteWorkingDir: state.target.remoteWorkingDir.trim(),
    providerRepoId: state.inspection?.repoId ? String(state.inspection.repoId) : undefined,
    credentialResourceId: state.repo.credentialResourceId || undefined,
    useDeployKey: useDeployKey(state.repo.url, state.repo.credentialResourceId),
    proxyEnabled: state.networking.enabled && !!state.networking.hostname.trim(),
    proxyService: state.networking.service,
    proxyPort: state.networking.port,
    domain: state.networking.enabled ? state.networking.hostname.trim() : '',
  };
}

/** A compose file that runs a database: named like one, or built from an image that is one. */
export function detectsDatabase(analysis: ComposeAnalysis | null): boolean {
  if (!analysis) return false;
  return analysis.services.some(service =>
    /(mariadb|mysql|postgres|mssql|sqlserver)/i.test(service.image ?? '')
    || /(^|[-_])db($|[-_])|database/i.test(service.name));
}

const looksLikeDatabase = (service: ComposeAnalysis['services'][number]) =>
  /(mariadb|mysql|postgres|mssql|sqlserver|redis|mongo)/i.test(service.image ?? '')
  || /(^|[-_])(db|database|postgres|mysql|redis|mongo)($|[-_])/i.test(service.name);

const portNumber = (value: string | null): number | null => {
  const number = Number((value ?? '').split('/')[0]);
  return Number.isInteger(number) && number > 0 && number <= 65535 ? number : null;
};

/**
 * The service the wizard offers to put HTTPS in front of. It must be built, publish a port, and not look like a
 * database or cache; when several qualify, a web-shaped name wins, otherwise the first one. Guessing is visible and
 * overridable, never silent.
 */
export function webCandidate(analysis: ComposeAnalysis | null): { service: string; port: number } | null {
  if (!analysis) return null;
  const usable = analysis.services
    .filter(service => service.build && !looksLikeDatabase(service) && service.networkMode !== 'host')
    .map(service => {
      const port = service.ports.map(p => portNumber(p.container)).find((p): p is number => p !== null);
      return port ? { service: service.name, port } : null;
    })
    .filter((candidate): candidate is { service: string; port: number } => candidate !== null);

  const preferred = usable.find(candidate => /^(web|app|site|frontend|api|www)$/i.test(candidate.service));
  return preferred ?? usable[0] ?? null;
}

/** The hostname offered when a server has a base domain: app-name.apps.example.com. */
export function suggestedHostname(projectName: string, baseDomain?: string | null): string {
  const base = (baseDomain ?? '').trim().toLowerCase().replace(/^\.+|\.+$/g, '');
  if (!base) return '';
  const label = slug(projectName || 'app');
  return `${label}.${base}`;
}

export function networkProblem(networking: NetworkingForm): string | null {
  if (!networking.enabled) return null;
  const host = networking.hostname.trim().toLowerCase();
  if (!host) return 'Enter the public address, for example shop.example.com.';
  if (host.includes('://') || host.includes('/') || host.includes(' '))
    return 'Use a host name, not a URL or a path.';
  if (!/^(?=.{1,253}$)([a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63}$/.test(host))
    return 'Use a host name like shop.example.com, with no port.';
  if (!networking.service.trim()) return 'Choose the service the proxy should reach.';
  if (!(networking.port > 0 && networking.port <= 65535)) return 'Enter the port the app listens on inside its container.';
  return null;
}

/** Env keys the generated supporting services need; the compose file references them but does not set them. */
const SUPPORT_ENV: Record<string, string[]> = {
  postgres: ['POSTGRES_PASSWORD'],
  mysql: ['MYSQL_ROOT_PASSWORD'],
  mariadb: ['MARIADB_ROOT_PASSWORD'],
  mssql: ['MSSQL_SA_PASSWORD'],
};

/**
 * The environment lines the compose file expects. Variables with a compose default are shown as comments so an empty
 * value cannot accidentally override the default; everything else is a real blank line ready to fill.
 */
export function envTemplate(analysis: ComposeAnalysis | null, support: DetectedSupport[] = []): string {
  if (!analysis) return '';
  const lines: string[] = [];
  for (const variable of analysis.variables) {
    lines.push(variable.hasDefault
      ? `# ${variable.name}=   (optional; compose has a default)`
      : `${variable.name}=`);
  }
  for (const item of support) {
    for (const name of SUPPORT_ENV[item.kind] ?? []) {
      if (!lines.some(line => line.startsWith(`${name}=`))) lines.push(`${name}=`);
    }
  }
  return lines.join('\n');
}

/** Adds only the missing keys to what the person already typed; a filled value is never replaced. */
export function mergeEnvText(existing: string, analysis: ComposeAnalysis | null, support: DetectedSupport[] = []): string {
  const template = envTemplate(analysis, support);
  if (!template) return existing;
  const present = new Set(Object.keys(parseEnv(existing)));
  const missing = template.split('\n').filter(line => {
    if (line.startsWith('#') || !line.includes('=')) return false;
    return !present.has(line.slice(0, line.indexOf('=')).trim());
  });
  if (missing.length === 0) return existing;
  return [existing.trimEnd(), ...missing].filter(Boolean).join('\n');
}

/** A warning about what will happen, in plain words, before anything is created. */
export function consequenceSummary(state: WizardState): string[] {
  const lines: string[] = [];
  const count = state.services.length;
  lines.push(`${count} ${count === 1 ? 'service' : 'services'} will be built on the server from ${state.repo.url.trim() || 'your repository'}.`);
  lines.push(`Branch: ${state.repo.branch.trim() || 'not chosen'}.`);
  lines.push('The previous version stays on the server, so you can go back to it.');
  if (state.networking.enabled && state.networking.hostname.trim())
    lines.push(`It will be reachable at https://${state.networking.hostname.trim()} with an automatic certificate.`);
  else
    lines.push('It will stay private: no public address is opened for it.');
  lines.push('Your database and its data are never rolled back.');
  return lines;
}
