import { render, screen, fireEvent, waitFor, within } from '@testing-library/react';
import JitDeployCard from '../JitDeployCard';
import { api } from '@/shared/ApiService';
import { DEFAULT_JIT_CONFIG, JitConfig } from '../jitDeploy';
import { JitHintsResponse, JitStacksResponse } from '../jitHints';

jest.mock('@/shared/ApiService', () => ({
  api: { get: jest.fn(), post: jest.fn(), put: jest.fn(), getRaw: jest.fn() },
  sseUrl: (p: string) => p,
}));
jest.mock('react-hot-toast', () => ({ __esModule: true, default: { error: jest.fn(), success: jest.fn() } }));

jest.mock('@/modules/FilePicker/FilePicker', () => ({
  __esModule: true,
  default: ({ onSelect, label }: { onSelect: (p: string) => void; label?: string }) =>
    <button type="button" onClick={() => onSelect('D:\\work\\shop\\deploy\\docker-compose.yml')}>{`choose ${label}`}</button>,
}));

const mockApi = api as jest.Mocked<typeof api>;

class FakeEventSource {
  onmessage: ((event: { data: string }) => void) | null = null;
  onerror: (() => void) | null = null;
  readyState = 1;
  constructor(public url: string) { FakeEventSource.last = this; }
  static last: FakeEventSource | null = null;
  close() { this.readyState = 2; }
}
(global as unknown as { EventSource: typeof FakeEventSource }).EventSource = FakeEventSource;

const SSH = 'git@github.com:o/shop.git';
const HTTPS = 'https://github.com/o/shop.git';

const hintsResp = (over: Partial<JitHintsResponse> = {}): JitHintsResponse => ({
  repos: [{ id: 'r1', label: 'Source code (shop)', url: SSH, ssh: SSH, https: HTTPS, source: 'project-repo', branch: 'main', hadCredentials: false }],
  envFile: '/home/u/shop/.env', branch: 'main', composeProject: 'shop', notes: [], ...over,
});

const stacksResp = (over: Partial<JitStacksResponse> = {}): JitStacksResponse => ({
  stacks: [], projectName: 'shop', match: 'none', warnings: [], suggestedName: null, error: null, ...over,
});

let hints: JitHintsResponse | Error = hintsResp();
let stacks: JitStacksResponse | Error = stacksResp();
let credentialList: unknown[] = [];
let serviceHelpResp: unknown = null;
let activeBuildId: string | null = null;
let legacyView: unknown = { containers: [], stopped: [], error: null };
let processView: unknown = { processes: [], deployRunning: false, error: null };
let composeAudit: unknown = { path: 'docker-compose.yml', overrideOnly: false, ok: true, services: [], ports: [], variables: [], warnings: [] };
const composeFound = {
  relativePath: 'deploy/docker-compose.yml', repoRoot: 'D:\\work\\shop',
  services: [{ name: 'api', imageRef: 'shop/api', tagVariable: 'API_TAG', built: true, suggested: true, note: null, dockerfile: 'api/Dockerfile', context: 'api', target: null, args: {}, argsNeedingAValue: [], otherStages: [] }], leftAlone: ['db'], notes: [],
};
let branches: unknown = { branches: ['main', 'dev'], defaultBranch: 'main', error: null };

function setup(config: Partial<JitConfig> = {}) {
  mockApi.get.mockImplementation(async (path: string) => {
    if (path.startsWith('/api/builds?'))
      return { items: activeBuildId ? [{ id: activeBuildId }] : [] } as never;
    if (path.startsWith('/api/builds/')) return { status: 'Deploying', errorSummary: null } as never;
    if (path.endsWith('/legacy')) return legacyView as never;
    if (path.endsWith('/processes')) return processView as never;
    if (path.endsWith('/config')) return { config: { ...DEFAULT_JIT_CONFIG, ...config }, services: [], problems: [], serviceHelp: serviceHelpResp } as never;
    if (path.endsWith('/releases')) return { phase: 'Idle', currentTag: null, previousTag: null, needsAttention: false, attention: null, error: null, releases: [] } as never;
    if (path.endsWith('/dependents')) return { pairs: [], note: null } as never;
    if (path.endsWith('/hints')) { if (hints instanceof Error) throw hints; return hints as never; }
    if (path.endsWith('/stacks')) { if (stacks instanceof Error) throw stacks; return stacks as never; }
    if (path.endsWith('/credentials')) return credentialList as never;
    throw new Error('unexpected GET ' + path);
  });
  mockApi.post.mockImplementation(async (path: string) => {
    if (path === '/api/git/compose') return composeAudit as never;
    if (path.endsWith('/branches')) return branches as never;
    return {} as never;
  });
  mockApi.getRaw.mockResolvedValue('Connecting to ubuntu@host…\n[step] ✓ Server ready (1.0 s)');
  return render(<JitDeployCard projectId="p1" />);
}

beforeEach(() => {
  jest.clearAllMocks();
  hints = hintsResp(); stacks = stacksResp(); credentialList = []; serviceHelpResp = null;
  activeBuildId = null;
  legacyView = { containers: [], stopped: [], error: null };
  processView = { processes: [], deployRunning: false, error: null };
  composeAudit = { path: 'docker-compose.yml', overrideOnly: false, ok: true, services: [], ports: [], variables: [], warnings: [] };
  branches = { branches: ['main', 'dev'], defaultBranch: 'main', error: null };
});

const TOGGLE = 'Build on the server instead of pushing to a registry';
const ON = { enabled: true, repoUrl: 'git@github.com:o/shop.git', branch: 'main' };

const value = (label: RegExp) => (screen.getByLabelText(label) as HTMLInputElement).value;

describe('turning it on for a project that was never set up', () => {
  it('fills in the address (SSH) and the branch from what ShipRight knows, and leaves the env file path empty', async () => {
    setup();
    fireEvent.click(await screen.findByLabelText(TOGGLE));
    await waitFor(() => expect(value(/^Git address/)).toBe(SSH));
    expect(value(/^Branch/)).toBe('main');
    fireEvent.click(screen.getByRole('button', { name: /advanced settings/i }));
    expect(value(/^Env file on the server/)).toBe('');
    expect(screen.getByText(/you have unsaved changes/i)).toBeInTheDocument();
  });

  it('does not guess an address when the project has several repositories, and explains why', async () => {
    hints = hintsResp({
      repos: [
        { id: 'a', label: 'Source code (shop)', url: SSH, ssh: SSH, https: HTTPS, source: 'project-repo', branch: 'main', hadCredentials: false },
        { id: 'b', label: 'Compose repository', url: 'git@github.com:o/infra.git', ssh: 'git@github.com:o/infra.git', https: 'https://github.com/o/infra.git', source: 'compose-repo', branch: null, hadCredentials: false },
      ],
      notes: ['This project has more than one repository. Pick that one.'],
    });
    setup();
    fireEvent.click(await screen.findByLabelText(TOGGLE));
    await screen.findByText(/more than one repository/i);
    expect(value(/^Git address/)).toBe('');
    const picker = screen.getByLabelText('Addresses ShipRight already knows');
    expect(within(picker).getAllByRole('option').length).toBeGreaterThan(2);
  });

  it('leaves a project that is already configured alone', async () => {
    setup({ ...ON, repoUrl: 'git@x:y/z.git', branch: 'release', enabled: false });
    fireEvent.click(await screen.findByLabelText(TOGGLE));
    await waitFor(() => expect(screen.getByLabelText(/^Git address/)).toBeInTheDocument());
    expect(value(/^Git address/)).toBe('git@x:y/z.git');
    expect(value(/^Branch/)).toBe('release');
  });
});

describe('the git address', () => {
  it('lists both forms of every known address, saying what each needs', async () => {
    setup({ enabled: true });
    const picker = await screen.findByLabelText('Addresses ShipRight already knows');
    expect(within(picker).getByRole('option', { name: /SSH \(needs a deploy key\)/ })).toBeInTheDocument();
    expect(within(picker).getByRole('option', { name: /HTTPS \(needs a token\)/ })).toBeInTheDocument();
  });

  it('picking one fills the address and brings its branch along', async () => {
    setup({ enabled: true });
    const picker = await screen.findByLabelText('Addresses ShipRight already knows');
    fireEvent.change(picker, { target: { value: HTTPS } });
    expect(value(/^Git address/)).toBe(HTTPS);
    expect(value(/^Branch/)).toBe('main');
  });

  it('picking one never replaces a branch the person chose', async () => {
    setup({ enabled: true, branch: 'release' });
    fireEvent.change(await screen.findByLabelText('Addresses ShipRight already knows'), { target: { value: SSH } });
    expect(value(/^Branch/)).toBe('release');
  });

  it('can still be typed by hand', async () => {
    setup({ enabled: true });
    fireEvent.change(await screen.findByLabelText(/^Git address/), { target: { value: 'git@host:me/app.git' } });
    expect(value(/^Git address/)).toBe('git@host:me/app.git');
  });

  it('warns, without repeating it, when a password or token is typed into an address', async () => {
    setup({ enabled: true });
    fireEvent.change(await screen.findByLabelText(/^Git address/), { target: { value: 'https://me:ghp_secret@github.com/o/r.git' } });
    expect(screen.getByText(/contains a password or token/i)).toBeInTheDocument();
    expect(document.body.textContent).not.toContain('ghp_secret@github.com');
  });

  it('shows what it found out about the repositories', async () => {
    hints = hintsResp({ notes: ['The saved address of Source code contained a password or token. ShipRight removed it.'] });
    setup({ enabled: true });
    expect(await screen.findByText(/ShipRight removed it/)).toBeInTheDocument();
  });

  it('shows no picker when nothing is known, and the card still works', async () => {
    hints = hintsResp({ repos: [] });
    setup({ enabled: true });
    await screen.findByLabelText(/^Git address/);
    expect(screen.queryByLabelText('Addresses ShipRight already knows')).not.toBeInTheDocument();
  });

  it('works silently when the hints cannot be loaded', async () => {
    hints = new Error('nope');
    setup({ enabled: true });
    await screen.findByLabelText(/^Git address/);
    expect(screen.queryByLabelText('Addresses ShipRight already knows')).not.toBeInTheDocument();
  });
});

describe('the variables', () => {
  const VARS = /^Variables for compose/;

  it('never offers to paste the server\'s variables into the env file path', async () => {
    hints = hintsResp({ envFile: 'DB=a\nLOG=info' });
    setup({ ...ON });
    fireEvent.click(await screen.findByRole('button', { name: /advanced settings/i }));
    await screen.findByLabelText(/^Env file on the server/);
    expect(screen.queryByRole('button', { name: /from your server settings/i })).not.toBeInTheDocument();
    expect(value(/^Env file on the server/)).toBe('');
  });

  it('shows the names (never the values) the server settings supply', async () => {
    hints = hintsResp({ envFile: 'DB_PASS=topsecret\nLOG=info' });
    setup({ ...ON });
    await screen.findByLabelText(VARS);
    await waitFor(() => expect(screen.getByText(/2 from the server settings/)).toBeInTheDocument());
    expect(screen.getByText(/DB_PASS/)).toBeInTheDocument();
    expect(document.body.textContent).not.toMatch(/topsecret/);
  });

  it('shows what this project replaces as the person types, with the project winning', async () => {
    hints = hintsResp({ envFile: 'DB=a\nLOG=info' });
    setup({ ...ON });
    fireEvent.change(await screen.findByLabelText(VARS), { target: { value: 'LOG=debug' } });
    expect(screen.getByText(/1 from the server settings, 1 from this project \(overriding: LOG\)/)).toBeInTheDocument();
    expect(screen.getByText(/you have unsaved changes/i)).toBeInTheDocument();
  });

  it('warns about a value Docker Compose would read as something else, without repeating it', async () => {
    setup({ ...ON });
    fireEvent.change(await screen.findByLabelText(VARS), { target: { value: 'DB_PASS=ab$mK2xyz' } });
    expect(screen.getByRole('status')).toHaveTextContent(/DB_PASS/);
    expect(screen.getByRole('status')).not.toHaveTextContent(/mK2xyz/);
  });

  it('saves them with the rest of the settings', async () => {
    setup({ ...ON });
    mockApi.put.mockResolvedValue({ config: {} } as never);
    fireEvent.change(await screen.findByLabelText(VARS), { target: { value: 'LOG=debug' } });
    fireEvent.click(screen.getByRole('button', { name: /^save/i }));
    await waitFor(() => expect(mockApi.put).toHaveBeenCalled());
    expect(mockApi.put.mock.calls[0][1]).toMatchObject({ envText: 'LOG=debug' });
  });

  it('explains that a file named by path replaces them', async () => {
    setup({ ...ON, envFile: '/mine/.env', envText: 'LOG=debug' });
    await screen.findByLabelText(VARS);
    expect(screen.getByText(/not used because an env file on the server is named/i)).toBeInTheDocument();
  });

  it('only offers to read a compose file once one is chosen', async () => {
    setup({ ...ON });
    await screen.findByLabelText(VARS);
    expect(screen.queryByRole('button', { name: /add names from the compose file/i })).not.toBeInTheDocument();
  });

  it('pulls the names a hand-edited compose file expects, keeping values already typed', async () => {
    setup({ ...ON, composeFile: 'deploy/docker-compose.yml', envText: 'LOG=debug' });
    const vars = await screen.findByLabelText(VARS);
    mockApi.post.mockImplementation(async (path: string) => {
      if (path === '/api/git/compose') return {
        path: 'deploy/docker-compose.yml', overrideOnly: false, ok: true, services: [], ports: [],
        variables: [
          { name: 'LOG', likelySecret: false, hasDefault: false },
          { name: 'DB_PASSWORD', likelySecret: true, hasDefault: false },
          { name: 'PUBLIC_URL', likelySecret: false, hasDefault: true },
        ],
        warnings: [],
      } as never;
      return {} as never;
    });

    fireEvent.click(screen.getByRole('button', { name: /add names from the compose file/i }));

    await waitFor(() => expect((vars as HTMLTextAreaElement).value).toContain('DB_PASSWORD='));
    expect((vars as HTMLTextAreaElement).value).toContain('LOG=debug');
    expect((vars as HTMLTextAreaElement).value.match(/LOG=/g)).toHaveLength(1);
    expect(screen.getByRole('status')).toHaveTextContent(/Added 1 name from deploy\/docker-compose\.yml/);
  });

  it('adds nothing when the compose file cannot be read', async () => {
    setup({ ...ON, composeFile: 'deploy/docker-compose.yml', envText: 'LOG=debug' });
    await screen.findByLabelText(VARS);
    mockApi.post.mockResolvedValue({
      path: 'deploy/docker-compose.yml', overrideOnly: false, ok: false,
      services: [], ports: [], variables: [], warnings: [],
    } as never);

    fireEvent.click(screen.getByRole('button', { name: /add names from the compose file/i }));

    expect(await screen.findByText(/could not be read/i)).toBeInTheDocument();
    expect((screen.getByLabelText(VARS) as HTMLTextAreaElement).value).toBe('LOG=debug');
  });
});

describe('the stack name', () => {

  it('warns about a second copy, and offers to take the running stack over', async () => {
    stacks = stacksResp({
      stacks: [{ name: 'shop-old', status: 'running(2)', configFiles: ['/home/u/shop/docker-compose.yml'] }],
      match: 'different', suggestedName: 'shop-old',
      warnings: ["A stack named 'shop-old' already runs from your project folder. That would start a second copy of everything."],
    });
    setup({ ...ON });
    expect(await screen.findByText(/second copy of everything/i)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /take over 'shop-old'/i }));
    fireEvent.click(screen.getByRole('button', { name: /advanced settings/i }));
    expect(value(/^Compose project name/)).toBe('shop-old');
  });

  it('shows the warning about relative paths when adopting a stack from another folder', async () => {
    stacks = stacksResp({ match: 'same', warnings: ['relative paths in your compose file will point at the new folder'] });
    setup({ ...ON });
    expect(await screen.findByText(/relative paths/i)).toBeInTheDocument();
  });

  it('suggests the default name as a placeholder', async () => {
    setup({ ...ON });
    fireEvent.click(await screen.findByRole('button', { name: /advanced settings/i }));
    expect(await screen.findByPlaceholderText('shop')).toBeInTheDocument();
  });

  it('does not look at the server before building on the server is switched on and saved', async () => {
    setup({ enabled: false });
    await screen.findByLabelText(TOGGLE);
    expect(mockApi.get.mock.calls.some(c => String(c[0]).endsWith('/stacks'))).toBe(false);
  });
});

describe('the compose file and a saved credential', () => {
  const credentials = [{ id: 'c1', name: 'GitHub PAT', hostPattern: 'github.com' }];

  const withCredentials = () => { credentialList = credentials; };

  it('shows the compose file chosen so far, and cannot be typed into: it is picked with Browse', async () => {
    setup({ ...ON, composeFile: 'deploy/docker-compose.yml' });
    const field = await screen.findByLabelText(/^Compose file in your repository/);
    expect(field).toHaveValue('deploy/docker-compose.yml');
    expect(field).toHaveAttribute('readonly');
  });

  it('keeps the picked compose file in the settings', async () => {
    setup({ ...ON });
    await screen.findByLabelText(/^Compose file in your repository/);
    mockApi.post.mockImplementation(async (path: string) => (path.endsWith('/compose-file') ? composeFound as never : {} as never));
    fireEvent.click(screen.getByRole('button', { name: /browse for the compose file/i }));
    fireEvent.click(screen.getByRole('button', { name: /choose your compose file/i }));
    fireEvent.click(await screen.findByRole('button', { name: /use this compose file$/i }));
    expect(screen.getByText(/you have unsaved changes/i)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /save settings/i }));
    await waitFor(() => expect(mockApi.put).toHaveBeenCalledWith('/api/jit/p1/config', expect.objectContaining({ composeFile: 'deploy/docker-compose.yml' })));
  });

  it('offers the saved credentials for an https address, and choosing one is an unsaved change', async () => {
    withCredentials();
    setup({ enabled: true, repoUrl: 'https://github.com/o/shop.git', branch: 'main' });
    const select = await screen.findByLabelText('Saved credential');
    await screen.findByRole('option', { name: /GitHub PAT/ });
    fireEvent.change(select, { target: { value: 'c1' } });
    expect(screen.getByText(/you have unsaved changes/i)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /save settings/i }));
    await waitFor(() => expect(mockApi.put).toHaveBeenCalledWith('/api/jit/p1/config', expect.objectContaining({ credentialResourceId: 'c1' })));
  });

  it('does not offer them for an SSH address', async () => {
    withCredentials();
    setup({ ...ON });
    await screen.findByLabelText(/^Git address/);
    expect(screen.queryByLabelText('Saved credential')).not.toBeInTheDocument();
  });

  it('forgets the chosen credential when the address stops being https', async () => {
    withCredentials();
    setup({ enabled: true, repoUrl: 'https://github.com/o/shop.git', branch: 'main', credentialResourceId: 'c1' });
    await screen.findByLabelText('Saved credential');
    fireEvent.change(screen.getByLabelText(/^Git address/), { target: { value: 'git@github.com:o/shop.git' } });
    fireEvent.click(screen.getByRole('button', { name: /save settings/i }));
    await waitFor(() => expect(mockApi.put).toHaveBeenCalledWith('/api/jit/p1/config', expect.objectContaining({ repoUrl: 'git@github.com:o/shop.git', credentialResourceId: null })));
  });

  it('chooses either a credential or a deploy key, never both', async () => {
    withCredentials();
    mockApi.post.mockImplementation(async (path: string) => {
      if (path.endsWith('/git-access')) return { ok: false, usesDeployKey: false, message: 'Cannot reach the git repository.' } as never;
      if (path.endsWith('/deploy-key')) return { publicKey: 'ssh-ed25519 AAAAexample deploy_shop@box', created: true, keyName: 'deploy_shop', hostLabel: 'GitHub', pageUrl: null, error: null } as never;
      return {} as never;
    });
    setup({ enabled: true, repoUrl: 'https://github.com/o/shop.git', branch: 'main', credentialResourceId: 'c1' });
    await screen.findByLabelText('Saved credential');
    mockApi.post.mockImplementation(async (path: string) => {
      if (path.endsWith('/git-access')) return { ok: false, usesDeployKey: false, message: 'Cannot reach the git repository.' } as never;
      return { publicKey: 'ssh-ed25519 AAAAexample deploy_shop@box', created: true, keyName: 'deploy_shop', hostLabel: 'GitHub', pageUrl: null, error: null } as never;
    });
    fireEvent.click(screen.getByRole('button', { name: /check access/i }));
    fireEvent.click(await screen.findByRole('button', { name: /create a deploy key/i }));
    await screen.findByText('ssh-ed25519 AAAAexample deploy_shop@box');
    expect(screen.getByLabelText('Saved credential')).toHaveValue('');
  });

  it('uses the chosen credential when checking access', async () => {
    withCredentials();
    setup({ enabled: true, repoUrl: 'https://github.com/o/shop.git', branch: 'main', credentialResourceId: 'c1' });
    await screen.findByLabelText('Saved credential');
    mockApi.post.mockImplementation(async (path: string) => {
      if (path.endsWith('/git-access')) return { ok: true, usesDeployKey: false, message: 'The server can read your repository.' } as never;
      return { branches: ['main'], defaultBranch: 'main', error: null } as never;
    });
    fireEvent.click(screen.getByRole('button', { name: /check access/i }));
    await waitFor(() => expect(mockApi.post).toHaveBeenCalledWith('/api/jit/p1/git-access', { repoUrl: 'https://github.com/o/shop.git', useDeployKey: false, credentialId: 'c1' }));
  });
});

describe('services from the compose file', () => {
  const found = {
    relativePath: 'deploy/docker-compose.yml', repoRoot: 'D:\\work\\shop',
    services: [{ name: 'api', imageRef: 'shop/api', tagVariable: 'API_TAG', built: true, suggested: true, note: null, dockerfile: 'api/Dockerfile', context: 'api', target: null, args: {}, argsNeedingAValue: [], otherStages: [] }], leftAlone: ['db'], notes: [],
  };

  it('explains why there are no services, with the fix, and uses the services found in the project folder', async () => {
    serviceHelpResp = {
      explanation: 'Building on the server needs to know which parts of your compose file to build and tag.',
      steps: ['ShipRight read deploy/docker-compose.yml in your project folder and found these services it can build: api.'], found,
    };
    setup({ ...ON });
    expect(await screen.findByText(/needs to know which parts of your compose file/i)).toBeInTheDocument();
    expect(screen.getByText(/found these services it can build: api/i)).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: /^use these services$/i }));
    expect(screen.getByLabelText(/^Compose file in your repository/)).toHaveValue('deploy/docker-compose.yml');
    expect(screen.getByText(/you have unsaved changes/i)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /save settings/i }));
    await waitFor(() => expect(mockApi.put).toHaveBeenCalledWith('/api/jit/p1/config', expect.objectContaining({
      composeFile: 'deploy/docker-compose.yml',
      composeServices: [{ name: 'api', imageRef: 'shop/api', tagVariable: 'API_TAG', dockerfile: 'api/Dockerfile', context: 'api', target: null, args: {} }],
    })));
  });

  it('picks the compose file with the file picker, and takes its services when the project has none', async () => {
    serviceHelpResp = { explanation: 'Building on the server needs to know which parts of your compose file to build and tag.', steps: ['Pick your compose file with Browse.'], found: null };
    setup({ ...ON });
    await screen.findByText(/needs to know which parts of your compose file/i);
    mockApi.post.mockImplementation(async (path: string) => (path.endsWith('/compose-file') ? found as never : {} as never));

    fireEvent.click(screen.getByRole('button', { name: /browse for the compose file/i }));
    fireEvent.click(screen.getByRole('button', { name: /choose your compose file/i }));
    await screen.findByRole('checkbox', { name: 'Build api' });
    fireEvent.click(screen.getByRole('button', { name: /use this compose file and these services/i }));
    expect(screen.getByLabelText(/^Compose file in your repository/)).toHaveValue('deploy/docker-compose.yml');
    expect(screen.getByText(/services to build, from your compose file: api/i)).toBeInTheDocument();
  });

  it('only sets the path when the project has services of its own', async () => {
    setup({ ...ON });
    await screen.findByLabelText(/^Compose file in your repository/);
    expect(screen.queryByText(/needs to know which parts of your compose file/i)).not.toBeInTheDocument();
    mockApi.post.mockImplementation(async (path: string) => (path.endsWith('/compose-file') ? found as never : {} as never));

    fireEvent.click(screen.getByRole('button', { name: /browse for the compose file/i }));
    fireEvent.click(screen.getByRole('button', { name: /choose your compose file/i }));
    fireEvent.click(await screen.findByRole('button', { name: /use this compose file$/i }));
    expect(screen.getByLabelText(/^Compose file in your repository/)).toHaveValue('deploy/docker-compose.yml');
    expect(screen.queryByText(/services to build, from your compose file/i)).not.toBeInTheDocument();
  });

  it('clears the services taken from the compose file', async () => {
    setup({ ...ON, composeFile: 'docker-compose.yml', composeServices: [{ name: 'api', imageRef: 'shop/api', tagVariable: 'API_TAG', dockerfile: 'api/Dockerfile', context: 'api' }] });
    fireEvent.click(await screen.findByRole('button', { name: /clear these services/i }));
    expect(screen.queryByText(/services to build, from your compose file/i)).not.toBeInTheDocument();
    expect(screen.getByText(/you have unsaved changes/i)).toBeInTheDocument();
  });
});

describe('the Dockerfile and image name of each service', () => {
  it('shows each service with its Dockerfile, and a change is an unsaved change that is saved with the settings', async () => {
    setup({ ...ON, composeFile: 'docker-compose.yml', composeServices: [{ name: 'api', imageRef: 'shop/api', tagVariable: 'API_TAG', dockerfile: 'api/Dockerfile', context: 'api' }] });
    expect(await screen.findByText('Dockerfile: api/Dockerfile')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Details for api' }));
    fireEvent.change(screen.getByLabelText('Image name for api'), { target: { value: 'shop/api2' } });
    expect(screen.getByText(/you have unsaved changes/i)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /save settings/i }));
    await waitFor(() => expect(mockApi.put).toHaveBeenCalledWith('/api/jit/p1/config', expect.objectContaining({
      composeServices: [expect.objectContaining({ name: 'api', imageRef: 'shop/api2', dockerfile: 'api/Dockerfile' })],
    })));
  });

  it('will not save a service that has no Dockerfile yet, and says which', async () => {
    setup({ ...ON, composeFile: 'docker-compose.yml', composeServices: [{ name: 'api', imageRef: 'shop/api', tagVariable: 'API_TAG' }] });
    fireEvent.click(await screen.findByRole('button', { name: /save settings/i }));
    expect(await screen.findByText(/pick the dockerfile for 'api'/i)).toBeInTheDocument();
    expect(mockApi.put).not.toHaveBeenCalled();
  });
});

describe('giving the server access to the code', () => {
  it('shows the access panel under the address, and a created key turns the setting on as an unsaved change', async () => {
    setup({ ...ON });
    mockApi.post.mockImplementation(async (path: string) => {
      if (path.endsWith('/git-access')) return { ok: false, usesDeployKey: false, message: 'Cannot reach the git repository.' } as never;
      if (path.endsWith('/deploy-key')) return { publicKey: 'ssh-ed25519 AAAAexample deploy_shop@box', created: true, keyName: 'deploy_shop', hostLabel: 'GitHub', pageUrl: 'https://github.com/o/shop/settings/keys', error: null } as never;
      return {} as never;
    });
    expect(await screen.findByText(/can the server read your code/i)).toBeInTheDocument();
    expect(screen.queryByText(/you have unsaved changes/i)).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: /check access/i }));
    fireEvent.click(await screen.findByRole('button', { name: /create a deploy key/i }));
    await screen.findByText('ssh-ed25519 AAAAexample deploy_shop@box');
    expect(screen.getByText(/you have unsaved changes/i)).toBeInTheDocument();
  });
});

describe('after a hard refresh', () => {
  it('reattaches to the deploy that is already running and shows its log', async () => {
    activeBuildId = 'build-1';
    setup({ ...ON });

    expect(await screen.findByText(/Connecting to ubuntu@host/)).toBeInTheDocument();
    expect(mockApi.get).toHaveBeenCalledWith('/api/builds?projectId=p1&status=Deploying&pageSize=1');
    expect(mockApi.getRaw).toHaveBeenCalledWith('/api/builds/build-1/log');
  });

  it('does not ask for a build when nothing is running', async () => {
    setup({ ...ON });
    await screen.findByLabelText(/^Git address/);
    await waitFor(() => expect(mockApi.get).toHaveBeenCalledWith('/api/builds?projectId=p1&status=Deploying&pageSize=1'));
    expect(mockApi.getRaw).not.toHaveBeenCalled();
  });
});

describe('containers that ran before ShipRight', () => {
  const withCompose = { ...ON, repoUrl: 'git@github.com:o/shop.git', composeFile: 'docker-compose.yml' };

  it('ticks the ones whose ports the compose file needs, and sends them with the deploy', async () => {
    legacyView = {
      containers: [{ name: 'lucent-nginx', image: 'nginx:1.16.0', state: 'running', publishedPorts: [80] }],
      stopped: [], error: null,
    };
    composeAudit = {
      path: 'docker-compose.yml', overrideOnly: false, ok: true, services: [], variables: [], warnings: [],
      ports: [{ service: 'caddy', hostIp: null, published: '80', container: '80' }],
    };
    setup(withCompose);

    const box = await screen.findByRole('checkbox', { name: /lucent-nginx/ });
    expect(box).toBeChecked();
    fireEvent.click(screen.getByRole('button', { name: /deploy now/i }));

    await waitFor(() => {
      const call = mockApi.post.mock.calls.find(call => call[0] === '/api/jit/p1/deploy');
      expect(call?.[1]).toMatchObject({ legacyToStop: ['lucent-nginx'] });
    });
  });

  it('offers one click to start the ones a deploy stopped', async () => {
    legacyView = {
      containers: [],
      stopped: [{ name: 'lucent-nginx', image: 'nginx:1.16.0', stoppedUtc: '2026-12-13T10:00:00Z' }],
      error: null,
    };
    setup({ ...ON });

    expect(await screen.findByText(/ShipRight stopped these for the current release/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /turn legacy back on/i }));
    await waitFor(() => expect(mockApi.post).toHaveBeenCalledWith('/api/jit/p1/legacy/start', {}));
  });
});

describe('the setup guide', () => {
  it('starts with the repository when the project is not set up', async () => {
    setup();
    expect(await screen.findByText(/Start with the repository address/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /open setup/i })).toBeInTheDocument();
  });

  it('asks for the compose file next', async () => {
    setup({ ...ON });
    expect(await screen.findByText(/Choose the compose file under Deploy settings/)).toBeInTheDocument();
  });

  it('says it is ready once the repository, compose file and setting are in place', async () => {
    setup({ ...ON, composeFile: 'docker-compose.yml' });
    expect(await screen.findByText(/Ready\. Press Deploy to ship the latest commit\./)).toBeInTheDocument();
  });

  it('shows where the project is before the settings form', async () => {
    setup();
    const guide = await screen.findByLabelText('Deploy setup');
    const settings = screen.getByText('Deploy settings');
    expect(guide.compareDocumentPosition(settings) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });
});

describe('the build cache', () => {
  it('is cleaned from the advanced settings, quietly', async () => {
    setup({ ...ON });
    fireEvent.click(await screen.findByRole('button', { name: /advanced settings/i }));
    mockApi.post.mockImplementation(async (path: string) =>
      (path.endsWith('/clean-cache') ? { message: 'Total reclaimed space: 2GB' } as never : {} as never));

    fireEvent.click(screen.getByRole('button', { name: /clean build cache/i }));

    await waitFor(() => expect(mockApi.post).toHaveBeenCalledWith('/api/jit/p1/clean-cache', {}));
  });
});

describe('cancelling a deploy', () => {
  it('is two clicks, and asks the server to stop at a safe point', async () => {
    setup({ ...ON });
    mockApi.post.mockImplementation(async (path: string) =>
      (path.endsWith('/cancel') ? { message: 'Cancelling the deploy.' } as never : { buildId: 'b1' } as never));

    fireEvent.click(await screen.findByRole('button', { name: /deploy now/i }));
    fireEvent.click(await screen.findByRole('button', { name: /cancel deploy/i }));
    fireEvent.click(screen.getByRole('button', { name: /yes, cancel/i }));

    await waitFor(() => expect(mockApi.post).toHaveBeenCalledWith('/api/jit/p1/cancel', {}));
  });
});

describe('server build processes', () => {
  it('keeps Deploy disabled until the server reports no build', async () => {
    processView = {
      processes: [{ pid: 77, pgid: 77, command: 'docker compose -p p1 build', ageSeconds: 1200, orphan: true }],
      deployRunning: false, error: null,
    };
    setup({ ...ON });

    expect(await screen.findByText(/A build is still running on the server/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /deploy now/i })).toBeDisabled();
  });

  it('lists the build and offers to stop it right where Deploy is blocked, without opening settings', async () => {
    processView = {
      processes: [{ pid: 77, pgid: 77, command: 'docker compose -p p1 build', ageSeconds: 1200, orphan: true }],
      deployRunning: false, error: null,
    };
    setup({ ...ON });
    mockApi.post.mockImplementation(async (path: string) =>
      (path.endsWith('/processes/stop') ? { message: 'Stopped the build process 77.' } as never : {} as never));

    // The build is named, with its age, on the card itself: no menu to find first.
    const blocker = await screen.findByRole('status', { name: /build running on the server/i });
    expect(blocker).toHaveTextContent(/PID 77/);
    expect(blocker).toHaveTextContent(/20 min/);
    expect(blocker).not.toHaveTextContent(/under Show server activity/i);

    fireEvent.click(within(blocker).getByRole('button', { name: /^stop$/i }));
    fireEvent.click(within(blocker).getByRole('button', { name: /stop it/i }));

    await waitFor(() => expect(mockApi.post).toHaveBeenCalledWith('/api/jit/p1/processes/stop', { pid: 77 }));
  });

  it('ignores a second click while the deploy is starting', async () => {
    setup({ ...ON });
    const deploy = await screen.findByRole('button', { name: /deploy now/i });
    await waitFor(() => expect(deploy).toBeEnabled());

    fireEvent.click(deploy);
    fireEvent.click(deploy);

    await waitFor(() => expect(
      mockApi.post.mock.calls.filter(call => call[0] === '/api/jit/p1/deploy')).toHaveLength(1));
  });

  it('are listed as orphans and can be stopped, two clicks', async () => {
    processView = {
      processes: [{
        pid: 42, pgid: 42, command: 'docker compose -p p1 -f /home/u/app/docker-compose.yml build --progress=plain',
        ageSeconds: 600, orphan: true,
      }],
      deployRunning: false, error: null,
    };
    setup({ ...ON });
    mockApi.post.mockImplementation(async (path: string) =>
      (path.endsWith('/processes/stop') ? { message: 'Stopped the build process 42.' } as never : {} as never));

    fireEvent.click(await screen.findByRole('button', { name: /advanced settings/i }));
    fireEvent.click(screen.getByRole('button', { name: /show server activity/i }));
    expect((await screen.findAllByText(/PID 42/)).length).toBeGreaterThan(0);
    expect(screen.getAllByText(/orphan/).length).toBeGreaterThan(0);

    fireEvent.click(screen.getByRole('button', { name: /^stop$/i }));
    fireEvent.click(screen.getByRole('button', { name: /stop it/i }));

    await waitFor(() => expect(mockApi.post).toHaveBeenCalledWith('/api/jit/p1/processes/stop', { pid: 42 }));
  });
});

