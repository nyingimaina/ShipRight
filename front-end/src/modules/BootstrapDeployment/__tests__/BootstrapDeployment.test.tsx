import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import BootstrapDeployment from '../BootstrapDeployment';
import { api } from '@/shared/ApiService';

const push = jest.fn();

jest.mock('@/shared/ApiService', () => ({ api: { get: jest.fn(), post: jest.fn(), delete: jest.fn() } }));
jest.mock('react-hot-toast', () => ({ __esModule: true, default: { success: jest.fn(), error: jest.fn() } }));
jest.mock('next/router', () => ({ useRouter: () => ({ push }) }));
jest.mock('jattac.libs.web.zest-button', () => ({
  __esModule: true,
  default: ({ children, onClick, disabled }: any) => (
    <button type="button" onClick={onClick} disabled={disabled}>{children}</button>
  ),
}));

const mockApi = api as jest.Mocked<typeof api>;

const plan = (over: Record<string, unknown> = {}) => ({
  server: {},
  project: {},
  jit: {},
  problems: [],
  warnings: [],
  deployBlockers: [],
  deployReady: true,
  steps: [],
  ok: true,
  ...over,
});

const inspection = {
  url: 'https://github.com/acme/shop',
  provider: 'github',
  owner: 'acme',
  name: 'shop',
  defaultBranch: 'main',
  private: false,
  repoId: 123,
  branches: ['main', 'dev'],
  composeFiles: ['deploy/docker-compose.yml'],
  dockerfiles: ['Dockerfile'],
  services: [{ name: 'api', image: 'acme/shop-api', dockerfile: 'Dockerfile', context: '.' }],
  suggestedComposeFile: 'deploy/docker-compose.yml',
  notes: [],
};

const applyResponse = {
  plan: plan(),
  result: {
    ok: true,
    projectId: 'shop',
    serverId: 'srv-1',
    publicKey: 'ssh-ed25519 AAAA test',
    problems: [],
    nextSteps: ['Run a dry run to check the server without changing it.'],
  },
};

const dryRun = {
  ok: true,
  problems: [],
  warnings: [],
  commands: [{ step: 'fetch', command: 'git fetch' }],
};

const auditFor = (path: string, image = 'acme/shop-api', over: Record<string, unknown> = {}) => ({
  path,
  overrideOnly: false,
  ok: true,
  services: [{
    name: 'api',
    image,
    build: { context: '.', dockerfile: 'Dockerfile' },
    ports: [],
    environment: [],
    mounts: [],
    privileged: false,
    networkMode: null,
  }],
  ports: [],
  variables: [],
  warnings: [],
  ...over,
});

const next = () => fireEvent.click(screen.getByRole('button', { name: 'Continue' }));

const fillSource = () => {
  fireEvent.change(screen.getByLabelText(/^project name/i), { target: { value: 'shop' } });
  fireEvent.change(screen.getByLabelText(/^repository/i), { target: { value: 'https://github.com/acme/shop' } });
  fireEvent.change(screen.getByLabelText('Service 1 image'), { target: { value: 'acme/shop-api' } });
};

const toServer = () => {
  fillSource();
  next();
};

const fillAddress = () => {
  fireEvent.change(screen.getByLabelText(/public address/i), { target: { value: 'staging.example.com' } });
  fireEvent.change(screen.getByLabelText(/domain/i), { target: { value: 'shop.example.com' } });
};

describe('BootstrapDeployment', () => {
  beforeEach(() => jest.resetAllMocks());

  it('opens the wizard in either mode', () => {
    render(<BootstrapDeployment />);

    expect(screen.getByLabelText(/^repository/i)).toBeInTheDocument();
    expect(screen.queryByText(/bootstrap runs in the desktop app/i)).toBeNull();
  });

  it('previews at the review step and shows what needs attention', async () => {
    mockApi.post.mockResolvedValue(plan({ ok: false, problems: ['Add a repository.'] }) as never);
    render(<BootstrapDeployment />);

    toServer();
    fillAddress();
    next();

    expect((await screen.findAllByText('Add a repository.')).length).toBeGreaterThan(0);
    expect(mockApi.post).toHaveBeenCalledWith('/api/bootstrap/plan', expect.objectContaining({
      preset: 'None',
      projectName: 'shop',
      host: 'staging.example.com',
      username: '',
      remoteWorkingDir: '',
      domain: 'shop.example.com',
    }));
  });

  it('will not write anything before a clean preview', async () => {
    mockApi.post.mockResolvedValue(plan({ ok: false, problems: ['Add a repository.'] }) as never);
    render(<BootstrapDeployment />);

    expect(screen.queryByRole('button', { name: 'Create deployment' })).toBeNull();

    toServer();
    fillAddress();
    next();

    await waitFor(() => expect(screen.getByRole('button', { name: 'Create deployment' })).toBeDisabled());
    expect(screen.getByText(/writes nothing until the preview is clean/i)).toBeInTheDocument();
  });

  it('accepts a public address alone and shows what is deferred', async () => {
    mockApi.post.mockResolvedValue(plan({
      deployReady: false,
      deployBlockers: ['Add the user ShipRight signs in as.'],
    }) as never);
    render(<BootstrapDeployment />);

    toServer();
    fireEvent.change(screen.getByLabelText(/public address/i), { target: { value: '203.0.113.10' } });
    next();

    expect(await screen.findByText('Saved now, deploy later')).toBeInTheDocument();
    expect(screen.getByText('Add the user ShipRight signs in as.')).toBeInTheDocument();
    expect(mockApi.post).toHaveBeenCalledWith('/api/bootstrap/plan', expect.objectContaining({
      host: '203.0.113.10',
      username: '',
      remoteWorkingDir: '',
      domain: '',
    }));
  });

  it('reads a repository, fills the source and carries its identity', async () => {
    mockApi.post
      .mockResolvedValueOnce(inspection as never)
      .mockResolvedValueOnce(auditFor('deploy/docker-compose.yml') as never)
      .mockResolvedValueOnce(plan() as never);
    render(<BootstrapDeployment />);

    fireEvent.change(screen.getByLabelText(/^repository/i), { target: { value: 'https://github.com/acme/shop' } });
    fireEvent.click(screen.getByRole('button', { name: 'Check repository' }));

    expect(await screen.findByText(/acme\/shop/)).toBeInTheDocument();
    expect(screen.getByLabelText(/^project name/i)).toHaveValue('shop');
    expect(screen.getByLabelText(/^compose project/i)).toHaveValue('shop');
    expect(screen.getByLabelText(/^branch/i)).toHaveValue('main');
    expect(screen.getByLabelText(/^compose file/i)).toHaveValue('deploy/docker-compose.yml');
    expect(screen.getByLabelText('Service 1 name')).toHaveValue('api');
    expect(screen.getByLabelText('Service 1 image')).toHaveValue('acme/shop-api');
    expect(mockApi.post).toHaveBeenCalledWith('/api/git/inspect', { url: 'https://github.com/acme/shop' });

    fireEvent.change(screen.getByLabelText(/path prefix/i), { target: { value: 'apps/shop' } });
    next();
    fireEvent.change(screen.getByLabelText(/public address/i), { target: { value: '203.0.113.10' } });
    next();

    await waitFor(() => expect(mockApi.post).toHaveBeenLastCalledWith('/api/bootstrap/plan', expect.objectContaining({
      providerRepoId: '123',
      pathPrefix: 'apps/shop',
    })));
  });

  it('offers every compose file it found and re-reads the chosen one', async () => {
    mockApi.post
      .mockResolvedValueOnce({
        ...inspection,
        composeFiles: ['deploy/docker-compose.yml', 'apps/shop/compose.yml'],
        suggestedComposeFile: 'deploy/docker-compose.yml',
      } as never)
      .mockResolvedValueOnce(auditFor('deploy/docker-compose.yml', 'acme/first') as never)
      .mockResolvedValueOnce(auditFor('apps/shop/compose.yml', 'acme/second') as never);
    render(<BootstrapDeployment />);

    fireEvent.change(screen.getByLabelText(/^repository/i), { target: { value: 'https://github.com/acme/shop' } });
    fireEvent.click(screen.getByRole('button', { name: 'Check repository' }));

    const picker = await screen.findByRole('combobox', { name: /compose file/i });
    expect(picker.tagName).toBe('SELECT');
    expect((picker as HTMLSelectElement).value).toBe('deploy/docker-compose.yml');

    fireEvent.change(picker, { target: { value: 'apps/shop/compose.yml' } });

    await waitFor(() => expect(screen.getByLabelText('Service 1 image')).toHaveValue('acme/second'));
    expect(mockApi.post).toHaveBeenCalledWith('/api/git/compose',
      expect.objectContaining({ path: 'apps/shop/compose.yml' }));
  });

  it('warns about what the compose file does and refuses an override-only file', async () => {
    mockApi.post
      .mockResolvedValueOnce(inspection as never)
      .mockResolvedValueOnce(auditFor('deploy/docker-compose.yml', 'acme/shop-api', {
        overrideOnly: true,
        warnings: ['Service api publishes port 8080 on every interface, not just this machine.'],
      }) as never);
    render(<BootstrapDeployment />);

    fireEvent.change(screen.getByLabelText(/^repository/i), { target: { value: 'https://github.com/acme/shop' } });
    fireEvent.click(screen.getByRole('button', { name: 'Check repository' }));

    expect(await screen.findByText(/only overrides another compose file/i)).toBeInTheDocument();
    expect(screen.getByText(/every interface/i)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Continue' })).toBeDisabled();
  });

  it('refuses an image name Docker would reject, inline', () => {
    render(<BootstrapDeployment />);
    fillSource();

    fireEvent.change(screen.getByLabelText('Service 1 image'), {
      target: { value: '${WEB_TAG:-shipright/hello:latest}' },
    });

    expect(screen.getByText(/not a \$\{variable\}/i)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Continue' })).toBeDisabled();

    fireEvent.change(screen.getByLabelText('Service 1 image'), { target: { value: 'acme/Shop' } });
    expect(screen.getByText(/lower-case letters/i)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Continue' })).toBeDisabled();
  });

  it('shows the server error behind a request id, without logs', async () => {
    mockApi.post
      .mockResolvedValueOnce(plan() as never)
      .mockRejectedValueOnce({ message: 'An unexpected error occurred. Check logs for request ID req-1.' } as never);
    mockApi.get.mockResolvedValue({
      type: 'Win32Exception',
      message: 'ssh-keygen was not found on this computer.',
      path: '/api/bootstrap/apply',
      at: '2026-11-30T10:00:00Z',
    } as never);
    render(<BootstrapDeployment />);

    toServer();
    fillAddress();
    next();
    await waitFor(() => expect(screen.getByRole('button', { name: 'Create deployment' })).toBeEnabled());
    fireEvent.click(screen.getByRole('button', { name: 'Create deployment' }));

    expect(await screen.findByText(/request ID req-1/i)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'What happened?' }));

    expect(await screen.findByText('ssh-keygen was not found on this computer.')).toBeInTheDocument();
    expect(mockApi.get).toHaveBeenCalledWith('/api/system/errors/req-1');
  });

  it('will not take a key until it knows the user', () => {
    render(<BootstrapDeployment />);
    toServer();

    const key = screen.getByLabelText(/ssh key/i);
    expect(key).toBeDisabled();

    fireEvent.change(screen.getByLabelText(/^user/i), { target: { value: 'deploy' } });
    expect(key).toBeEnabled();

    fireEvent.change(key, { target: { value: '/home/deploy/.ssh/shop.pem' } });
    fireEvent.change(screen.getByLabelText(/^user/i), { target: { value: '' } });

    expect(screen.getByText(/user this key belongs to/i)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Continue' })).toBeDisabled();
  });

  it('rejects dirty optional connection values inline', () => {
    render(<BootstrapDeployment />);
    toServer();
    fireEvent.change(screen.getByLabelText(/public address/i), { target: { value: '203.0.113.10' } });

    fireEvent.change(screen.getByLabelText(/^user/i), { target: { value: 'Deploy User' } });
    expect(screen.getByText(/lower-case letters, digits, _/i)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Continue' })).toBeDisabled();

    fireEvent.change(screen.getByLabelText(/^user/i), { target: { value: 'deploy' } });
    fireEvent.change(screen.getByLabelText(/folder on the server/i), { target: { value: 'home/deploy' } });
    expect(screen.getByText(/absolute path/i)).toBeInTheDocument();

    fireEvent.change(screen.getByLabelText(/folder on the server/i), { target: { value: '/home/deploy/shop' } });
    fireEvent.change(screen.getByLabelText(/^domain/i), { target: { value: 'https://shop.example.com' } });
    expect(screen.getByText(/hostname, not a URL/i)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Continue' })).toBeDisabled();
  });

  it('keeps the folder in step with the user until it is edited', () => {
    render(<BootstrapDeployment />);
    toServer();

    fireEvent.change(screen.getByLabelText(/^user/i), { target: { value: 'deploy' } });
    expect(screen.getByLabelText(/folder on the server/i)).toHaveValue('/home/deploy/shop');

    fireEvent.change(screen.getByLabelText(/folder on the server/i), { target: { value: '/srv/shop' } });
    fireEvent.change(screen.getByLabelText(/^user/i), { target: { value: 'ubuntu' } });

    expect(screen.getByLabelText(/folder on the server/i)).toHaveValue('/srv/shop');
  });

  it('fills the folder from the user and leaves it editable', () => {
    render(<BootstrapDeployment />);

    toServer();
    fireEvent.change(screen.getByLabelText(/^user/i), { target: { value: 'deploy' } });

    expect(screen.getByLabelText(/folder on the server/i)).toHaveValue('/home/deploy/shop');
  });

  it('creates the deployment after a clean preview and checks the server', async () => {
    mockApi.post
      .mockResolvedValueOnce(plan() as never)
      .mockResolvedValueOnce(applyResponse as never)
      .mockResolvedValueOnce(dryRun as never);
    render(<BootstrapDeployment />);

    toServer();
    fillAddress();
    next();

    await waitFor(() => expect(screen.getByRole('button', { name: 'Create deployment' })).toBeEnabled());
    fireEvent.click(screen.getByRole('button', { name: 'Create deployment' }));

    expect(await screen.findByText('Deployment written')).toBeInTheDocument();
    expect(screen.getByText('ssh-ed25519 AAAA test')).toBeInTheDocument();
    expect(screen.getByText(/check the server without changing it/i)).toBeInTheDocument();
    expect(mockApi.post).toHaveBeenLastCalledWith('/api/bootstrap/apply', expect.objectContaining({
      preset: 'None',
      projectName: 'shop',
      host: 'staging.example.com',
    }));

    fireEvent.click(screen.getByRole('button', { name: 'Check the server' }));

    expect(await screen.findByText('The server is ready')).toBeInTheDocument();
    expect(mockApi.post).toHaveBeenLastCalledWith('/api/jit/shop/dry-run', {});
  });

  it('says what happened and what to do when writing fails', async () => {
    mockApi.post
      .mockResolvedValueOnce(plan() as never)
      .mockRejectedValueOnce({ message: 'ShipRight could not write that deployment.' });
    render(<BootstrapDeployment />);

    toServer();
    fillAddress();
    next();

    await waitFor(() => expect(screen.getByRole('button', { name: 'Create deployment' })).toBeEnabled());
    fireEvent.click(screen.getByRole('button', { name: 'Create deployment' }));

    expect(await screen.findByText(/could not write that deployment/i)).toBeInTheDocument();
    expect(screen.getByText(/fix the field, then try again/i)).toBeInTheDocument();
  });
});
