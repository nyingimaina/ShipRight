import {
  branchAfterInspection, branchProblem, buildRequest, buildableServices, composeFromDockerfiles,
  consequenceSummary, credentialNameProblem, detectsDatabase, emptyState, envTemplate, hostOf, hostProblem,
  mergeEnvText, missingDeployFiles, networkProblem, normaliseHost, parseEnv, repoProblem, serverProblem, stepNumber,
  suggestCredentialName, suggestFolder, suggestedHostname, supportServicesFor, useDeployKey, usableAsSavedCredential,
  webCandidate, withSupportChoices,
} from '../wizard';
import type { ComposeAnalysis, GitInspection } from '@/shared/types/IBootstrap';

const inspection = (over: Partial<GitInspection> = {}): GitInspection => ({
  url: 'https://github.com/acme/shop',
  provider: 'github',
  owner: 'acme',
  name: 'shop',
  defaultBranch: 'main',
  readBranch: 'main',
  truncated: false,
  private: false,
  repoId: 1,
  branches: ['main'],
  composeFiles: ['docker-compose.yml'],
  dockerfiles: ['Dockerfile'],
  support: [],
  services: [],
  suggestedComposeFile: 'docker-compose.yml',
  notes: [],
  ...over,
});

const analysis = (over: Partial<ComposeAnalysis> = {}): ComposeAnalysis => ({
  path: 'docker-compose.yml',
  overrideOnly: false,
  ok: true,
  services: [],
  ports: [],
  variables: [],
  warnings: [],
  ...over,
});

describe('repository step', () => {
  it('asks for an address when nothing is typed', () => {
    expect(repoProblem('  ')).toBe('Paste the address of your repository.');
  });

  it('refuses an address that carries a password or token', () => {
    expect(repoProblem('https://user:token@github.com/acme/shop.git')).toContain('contains a password or token');
    expect(repoProblem('ssh://user:pass@github.com/acme/shop.git')).toContain('contains a password or token');
  });

  it('accepts the addresses people actually clone with', () => {
    expect(repoProblem('https://github.com/acme/shop')).toBeNull();
    expect(repoProblem('https://github.com/acme/shop.git')).toBeNull();
    expect(repoProblem('git@github.com:acme/shop.git')).toBeNull();
  });

  it('explains what an address must start with', () => {
    expect(repoProblem('acme/shop')).toContain('Start with https://');
  });

  it('keeps a branch the person typed, and otherwise takes the repository default', () => {
    expect(branchAfterInspection(inspection(), 'release/2')).toBe('release/2');
    expect(branchAfterInspection(inspection({ defaultBranch: 'trunk' }), 'main')).toBe('main');
    expect(branchAfterInspection(inspection({ defaultBranch: 'main' }), '')).toBe('main');
  });

  it('rejects a branch name that cannot exist', () => {
    expect(branchProblem('')).toContain('Choose the branch');
    expect(branchProblem('../main')).toContain('letters, digits');
    expect(branchProblem('release/2.1')).toBeNull();
    expect(branchProblem('with space')).toContain('letters, digits');
  });
});

describe('environment placeholders', () => {
  const withVars = analysis({
    variables: [
      { name: 'DB_PASSWORD', likelySecret: true, hasDefault: false },
      { name: 'PUBLIC_URL', likelySecret: false, hasDefault: true },
    ],
  });

  it('lists the compose variables, keeping a defaulted one optional', () => {
    const text = envTemplate(withVars, [{ kind: 'postgres', service: 'postgres', image: 'postgres:16-alpine', evidence: 'x' }]);
    expect(text).toContain('DB_PASSWORD=');
    expect(text).toContain('# PUBLIC_URL=');
    expect(text).toContain('POSTGRES_PASSWORD=');
  });

  it('adds only the missing keys, never replacing a filled value', () => {
    const merged = mergeEnvText('DB_PASSWORD=already-set\n', withVars,
      [{ kind: 'postgres', service: 'postgres', image: 'postgres:16-alpine', evidence: 'x' }]);

    expect(merged).toContain('DB_PASSWORD=already-set');
    expect(merged.match(/DB_PASSWORD=/g)).toHaveLength(1);
    expect(merged).toContain('POSTGRES_PASSWORD=');
  });
});

describe('public address', () => {
  it('offers a name under the server base domain, and leaves it empty without one', () => {
    expect(suggestedHostname('Online Shop', 'apps.example.com')).toBe('online-shop.apps.example.com');
    expect(suggestedHostname('shop', '')).toBe('');
  });

  it('picks a web service with a port, never a database', () => {
    const found = webCandidate(analysis({
      services: [
        { name: 'db', image: 'postgres:16', build: null, ports: [{ service: 'db', hostIp: null, published: null, container: '5432' }], environment: [], mounts: [], privileged: false, networkMode: null },
        { name: 'web', image: '', build: { context: '.', dockerfile: 'Dockerfile' }, ports: [{ service: 'web', hostIp: null, published: null, container: '3000' }], environment: [], mounts: [], privileged: false, networkMode: null },
      ],
    }));

    expect(found).toEqual({ service: 'web', port: 3000 });
  });

  it('needs a real host name and a real port when publishing is on', () => {
    expect(networkProblem({ enabled: false, hostname: '', service: '', port: 0 })).toBeNull();
    expect(networkProblem({ enabled: true, hostname: '', service: 'web', port: 3000 })).toContain('Enter the public address');
    expect(networkProblem({ enabled: true, hostname: 'https://shop.example.com', service: 'web', port: 3000 })).toContain('not a URL');
    expect(networkProblem({ enabled: true, hostname: 'shop.example.com', service: '', port: 3000 })).toContain('Choose the service');
    expect(networkProblem({ enabled: true, hostname: 'shop.example.com', service: 'web', port: 3000 })).toBeNull();
  });
});

describe('what we found', () => {
  it('takes only the services the compose file says can be built', () => {
    const found = buildableServices(analysis({
      services: [
        { name: 'web', image: '', build: { context: '.', dockerfile: 'web/Dockerfile' }, ports: [], environment: [], mounts: [], privileged: false, networkMode: null },
        { name: 'db', image: 'mariadb:11', build: null, ports: [], environment: [], mounts: [], privileged: false, networkMode: null },
      ],
    }));

    expect(found).toHaveLength(1);
    expect(found[0]).toMatchObject({ name: 'web', dockerfile: 'web/Dockerfile', context: '.' });
  });

  it('offers a compose file when the repository has Dockerfiles but none', () => {
    const missing = missingDeployFiles(inspection({ composeFiles: [], dockerfiles: ['Dockerfile'] }), null);

    expect(missing?.compose).toContain('services:');
    expect(missing?.compose).toContain('${APP_TAG:-shop-app:latest}');
    expect(missing?.reason).toContain('Dockerfiles found on that branch');
  });

  it('adds detected supporting services with a volume and no published port', () => {
    const compose = composeFromDockerfiles(inspection({
      support: [
        { kind: 'postgres', service: 'postgres', image: 'postgres:16-alpine', evidence: '.env.example mentions postgres://' },
        { kind: 'redis', service: 'redis', image: 'redis:7-alpine', evidence: 'package.json lists ioredis' },
      ],
    }));

    expect(compose).toContain('  postgres:');
    expect(compose).toContain('image: postgres:16-alpine');
    expect(compose).toContain('POSTGRES_PASSWORD: ${POSTGRES_PASSWORD}');
    expect(compose).toContain('  redis:');
    expect(compose).toContain('volumes:');
    expect(compose).not.toContain('0.0.0.0:');
    expect(compose).not.toContain(':5432');
  });

  it('offers MariaDB in place of MySQL and writes the MariaDB block when chosen', () => {
    const mysql = inspection({
      composeFiles: [], dockerfiles: ['Dockerfile'],
      support: [{
        kind: 'mysql', service: 'mysql', image: 'mysql:8', evidence: 'package.json mentions mysql2',
        candidates: [{ kind: 'mysql', image: 'mysql:8' }, { kind: 'mariadb', image: 'mariadb:11' }],
      }],
    });

    expect(withSupportChoices(mysql).support[0]).toMatchObject({ kind: 'mysql', image: 'mysql:8' });
    const asMariaDb = withSupportChoices(mysql, { mysql: 'mariadb' });
    expect(asMariaDb.support[0]).toMatchObject({ kind: 'mariadb', image: 'mariadb:11' });

    const compose = composeFromDockerfiles(asMariaDb);
    expect(compose).toContain('image: mariadb:11');
    expect(compose).toContain('MARIADB_ROOT_PASSWORD: ${MARIADB_ROOT_PASSWORD}');
    expect(compose).toContain('/var/lib/mysql');
  });

  it('writes nothing for a database nobody has identified, until the person picks one', () => {
    const ambiguous = inspection({
      composeFiles: [], dockerfiles: ['Dockerfile'],
      support: [{
        kind: '', service: 'db', image: '', evidence: 'could be SQL Server, MySQL, MariaDB or PostgreSQL',
        candidates: [
          { kind: 'mssql', image: 'mcr.microsoft.com/mssql/server:2022-latest' },
          { kind: 'mysql', image: 'mysql:8' },
          { kind: 'mariadb', image: 'mariadb:11' },
          { kind: 'postgres', image: 'postgres:16-alpine' },
        ],
      }],
    });

    const undecided = composeFromDockerfiles(ambiguous);
    expect(undecided).not.toContain('mysql:8');
    expect(undecided).not.toContain('db-data');

    const chosen = composeFromDockerfiles(withSupportChoices(ambiguous, { db: 'postgres' }));
    expect(chosen).toContain('image: postgres:16-alpine');
    expect(chosen).toContain('POSTGRES_PASSWORD: ${POSTGRES_PASSWORD}');
  });

  it('gives one service per Dockerfile, named after its folder', () => {
    const compose = composeFromDockerfiles(inspection({
      name: 'shop',
      dockerfiles: ['Dockerfile', 'web/Dockerfile', 'api/Dockerfile'],
    }));

    expect(compose).toContain('  app:');
    expect(compose).toContain('  web:');
    expect(compose).toContain('  api:');
    expect(compose).toContain('      context: web');
    expect(compose).toContain('${WEB_TAG:-shop-web:latest}');
  });

  it('explains an empty repository instead of guessing a stack', () => {
    const missing = missingDeployFiles(inspection({ composeFiles: [], dockerfiles: [] }), null);

    expect(missing?.compose).toBeNull();
    expect(missing?.reason).toContain('no Dockerfile and no compose file');
  });

  it('stops when the chosen compose file has nothing to build', () => {
    const missing = missingDeployFiles(inspection(), analysis({
      services: [{ name: 'db', image: 'mariadb:11', build: null, ports: [], environment: [], mounts: [], privileged: false, networkMode: null }],
    }));

    expect(missing?.reason).toContain('nothing to build');
  });

  it('has nothing missing when the compose file can be built', () => {
    const missing = missingDeployFiles(inspection(), analysis({
      services: [{ name: 'web', image: '', build: { context: '.', dockerfile: 'Dockerfile' }, ports: [], environment: [], mounts: [], privileged: false, networkMode: null }],
    }));

    expect(missing).toBeNull();
  });
});

describe('server step', () => {
  it('needs nothing when an existing server is chosen', () => {
    expect(serverProblem({ ...emptyState().target, serverId: 'srv-1' })).toBeNull();
  });

  it('asks for an address and a user for a new server', () => {
    expect(serverProblem(emptyState().target)).toContain('address of the server');
    expect(serverProblem({ ...emptyState().target, host: 'ssh://1.2.3.4' })).toContain('without ssh://');
    expect(serverProblem({ ...emptyState().target, host: '1.2.3.4', username: '' })).toContain('user ShipRight');
    expect(serverProblem({ ...emptyState().target, host: '1.2.3.4' })).toBeNull();
  });

  it('suggests a folder that belongs to the user', () => {
    expect(suggestFolder('ubuntu', 'Online Shop')).toBe('/home/ubuntu/online-shop');
    expect(suggestFolder('root', 'shop')).toBe('/root/shop');
    expect(suggestFolder('', 'shop')).toBe('');
  });
});

describe('saved tokens', () => {  it('reads the host from an https address and refuses anything else', () => {
    expect(hostOf('https://github.com/acme/shop.git')).toBe('github.com');
    expect(hostOf('https://user@github.com/acme/shop')).toBe('github.com');
    expect(hostOf('git@github.com:acme/shop.git')).toBe('');
    expect(hostOf('not an address')).toBe('');
  });

  it('only offers to save a token for an https address', () => {
    expect(usableAsSavedCredential('https://github.com/acme/shop')).toBe(true);
    expect(usableAsSavedCredential('git@github.com:acme/shop.git')).toBe(false);
  });

  it('suggests the account as the name, because the domain is its own field', () => {
    expect(suggestCredentialName(inspection({ owner: 'acme' }))).toBe('acme');
    expect(suggestCredentialName(null)).toBe('token');
  });

  it('normalises whatever is pasted into a plain domain', () => {
    expect(normaliseHost('https://github.com/acme/shop')).toBe('github.com');
    expect(normaliseHost('https://user@github.com/acme/shop')).toBe('github.com');
    expect(normaliseHost('git@github.com:acme/shop.git')).toBe('github.com');
    expect(normaliseHost('ssh://git@github.com/acme/shop')).toBe('github.com');
    expect(normaliseHost('  GitHub.com  ')).toBe('github.com');
    expect(normaliseHost('www.github.com')).toBe('github.com');
    expect(normaliseHost('https://github.com:443/acme')).toBe('github.com');
    expect(normaliseHost('')).toBe('');
  });

  it('needs a real domain for the namespace', () => {
    expect(hostProblem('')).toContain('Enter the domain');
    expect(hostProblem('github com')).toContain('no spaces');
    expect(hostProblem('github')).toContain('Use a domain');
    expect(hostProblem('https://github.com/acme')).toBeNull();
    expect(hostProblem('git.mycompany.com')).toBeNull();
  });

  it('needs a name, and a short one', () => {
    expect(credentialNameProblem('  ')).toContain('Give this token a name');
    expect(credentialNameProblem('x'.repeat(81))).toContain('80 characters');
    expect(credentialNameProblem('GitHub — acme')).toBeNull();
  });

  it('uses a deploy key only for an SSH address that has no saved token', () => {
    expect(useDeployKey('git@github.com:acme/shop.git', '')).toBe(true);
    expect(useDeployKey('ssh://git@github.com/acme/shop.git', '')).toBe(true);
    expect(useDeployKey('https://github.com/acme/shop', '')).toBe(false);
    expect(useDeployKey('git@github.com:acme/shop.git', 'cred-1')).toBe(false);
  });

  it('sends the chosen token and turns the deploy key off', () => {
    const request = buildRequest({
      ...emptyState(),
      projectName: 'shop',
      repo: { url: 'https://github.com/acme/shop', branch: 'main', token: '', credentialResourceId: 'cred-1' },
      composeFile: 'docker-compose.yml',
      services: [{ name: 'web', image: 'shop-web', dockerfile: 'Dockerfile', context: '.' }],
    });

    expect(request.credentialResourceId).toBe('cred-1');
    expect(request.useDeployKey).toBe(false);
  });

  it('keeps the deploy key for an SSH repository with no saved token', () => {
    const request = buildRequest({
      ...emptyState(),
      repo: { url: 'git@github.com:acme/shop.git', branch: 'main', token: '', credentialResourceId: '' },
    });

    expect(request.credentialResourceId).toBeUndefined();
    expect(request.useDeployKey).toBe(true);
  });
});

describe('request and review', () => {
  it('reads KEY=value lines and ignores comments', () => {
    expect(parseEnv('# a note\nDB_HOST=db\n\nPORT = 8080\nbad\n')).toEqual({ DB_HOST: 'db', PORT: '8080' });
  });

  it('reuses the chosen server instead of writing a new one', () => {
    const state = {
      ...emptyState(),
      projectName: 'shop',
      repo: { url: 'https://github.com/acme/shop', branch: 'main', token: '', credentialResourceId: '' },
      composeFile: 'docker-compose.yml',
      services: [{ name: 'web', image: 'shop-web', dockerfile: 'Dockerfile', context: '.' }],
      target: { ...emptyState().target, serverId: 'srv-1', host: 'shop.example.com', username: 'ubuntu' },
    };

    const request = buildRequest(state);

    expect(request.serverId).toBe('srv-1');
    expect(request.services).toEqual(state.services);
    expect(request.branch).toBe('main');
  });

  it('says what will happen, including that data is not rolled back', () => {
    const lines = consequenceSummary({ ...emptyState(), projectName: 'shop' }).join(' ');

    expect(lines).toContain('previous version stays');
    expect(lines).toContain('database and its data are never rolled back');
  });

  it('numbers the steps for the progress rail', () => {
    expect(stepNumber('repo')).toBe(1);
    expect(stepNumber('review')).toBe(4);
  });
});

describe('database detection', () => {
  it('notices a database service by its image or its name', () => {
    const byImage = analysis({
      services: [{ name: 'store', image: 'mariadb:11', build: null, ports: [], environment: [], mounts: [], privileged: false, networkMode: null }],
    });
    const byName = analysis({
      services: [{ name: 'postgres-db', image: 'custom:1', build: null, ports: [], environment: [], mounts: [], privileged: false, networkMode: null }],
    });

    expect(detectsDatabase(byImage)).toBe(true);
    expect(detectsDatabase(byName)).toBe(true);
    expect(detectsDatabase(analysis())).toBe(false);
    expect(detectsDatabase(null)).toBe(false);
  });
});
