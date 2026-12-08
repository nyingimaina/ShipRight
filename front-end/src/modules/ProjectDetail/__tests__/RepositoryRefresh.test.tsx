import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import React from 'react';
import RepositoryRefresh from '../RepositoryRefresh';
import { api } from '@/shared/ApiService';

jest.mock('@/shared/ApiService', () => ({
  api: { get: jest.fn(), post: jest.fn(), put: jest.fn() },
}));
jest.mock('jattac.libs.web.zest-button', () => ({
  __esModule: true,
  default: ({ children, onClick, disabled }: {
    children?: React.ReactNode; onClick?: () => void; disabled?: boolean;
  }) => <button type="button" onClick={onClick} disabled={disabled}>{children}</button>,
}));
jest.mock('react-hot-toast', () => ({ __esModule: true, default: { success: jest.fn(), error: jest.fn() } }));

const mocked = api as jest.Mocked<typeof api>;
const CFG = { config: { enabled: true, repoUrl: 'https://github.com/acme/shop', branch: 'main', credentialResourceId: null, envText: 'EXISTING=1' } };
const INSPECTION = {
  url: 'https://github.com/acme/shop', provider: 'github', owner: 'acme', name: 'shop',
  defaultBranch: 'main', readBranch: 'main', truncated: false, private: false, repoId: 1,
  branches: ['main'], composeFiles: ['docker-compose.yml'], dockerfiles: ['Dockerfile'],
  support: [{ kind: 'postgres', service: 'postgres', image: 'postgres:16-alpine', evidence: '.env.example mentions DATABASE_URL=postgres' }],
  services: [{ name: 'web', image: 'shop/web', dockerfile: 'Dockerfile', context: '.' }],
  suggestedComposeFile: 'docker-compose.yml', notes: [],
};

beforeEach(() => {
  jest.clearAllMocks();
  mocked.get.mockResolvedValue(CFG as never);
  mocked.post.mockResolvedValue(INSPECTION as never);
});

describe('checking an existing project repository', () => {
  it('shows new services and supporting services, with the blocks to add', async () => {
    render(<RepositoryRefresh projectId="p1" currentServiceNames={[]} />);
    fireEvent.click(await screen.findByRole('button', { name: 'Check now' }));

    expect(await screen.findByText('New buildable services')).toBeInTheDocument();
    expect(screen.getByText(/\.env\.example mentions DATABASE_URL=postgres/)).toBeInTheDocument();
    expect(screen.getByText(/Add these services to your compose file/)).toBeInTheDocument();
    expect(screen.getAllByText(/postgres:16-alpine/).length).toBeGreaterThan(0);
    expect(mocked.post).toHaveBeenCalledWith('/api/git/inspect', {
      url: 'https://github.com/acme/shop', branch: 'main', credentialResourceId: null,
    });
  });

  it('offers a full compose file when the branch has none', async () => {
    mocked.post.mockResolvedValue({ ...INSPECTION, composeFiles: [], suggestedComposeFile: null } as never);
    render(<RepositoryRefresh projectId="p1" currentServiceNames={[]} />);
    fireEvent.click(await screen.findByRole('button', { name: 'Check now' }));

    expect(await screen.findByText('A compose file for this branch')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Download' })).toBeInTheDocument();
    expect(screen.getAllByText(/postgres:16-alpine/).length).toBeGreaterThan(0);
  });

  it('adds the compose variable names to the project env without replacing values', async () => {
    mocked.post.mockImplementation((async (url: string) => {
      if (url === '/api/git/inspect') return INSPECTION;
      return {
        path: 'docker-compose.yml', overrideOnly: false, ok: true, services: [], ports: [],
        variables: [
          { name: 'DB_PASSWORD', likelySecret: true, hasDefault: false },
          { name: 'NODE_VERSION', likelySecret: false, hasDefault: false, buildOnly: true },
          { name: 'PUBLIC_URL', likelySecret: false, hasDefault: true },
        ], warnings: [],
      };
    }) as never);
    mocked.put.mockResolvedValue({ config: { ...CFG.config, envText: 'EXISTING=1\nDB_PASSWORD=' } } as never);

    render(<RepositoryRefresh projectId="p1" currentServiceNames={[]} />);
    fireEvent.click(await screen.findByRole('button', { name: 'Check now' }));

    expect(await screen.findByText('Environment names the compose file expects')).toBeInTheDocument();
    expect(screen.getByText('DB_PASSWORD')).toBeInTheDocument();
    expect(screen.getByText(/read while the image is built/)).toBeInTheDocument();
    expect(screen.getAllByText('New · fill in').length).toBeGreaterThan(0);
    expect(screen.getByText('Optional · compose has a default')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /add .*missing name/i }));

    await waitFor(() => expect(mocked.put).toHaveBeenCalledWith(
      '/api/jit/p1/config',
      expect.objectContaining({ envText: expect.stringContaining('EXISTING=1') })));
    expect((mocked.put.mock.calls[0][1] as { envText: string }).envText).toContain('DB_PASSWORD=');
  });

  it('keeps a value that is already set and shows it beside the names still to add', async () => {
    mocked.get.mockResolvedValue({
      config: { ...CFG.config, envText: 'DB_PASSWORD=already-set' },
    } as never);
    mocked.post.mockImplementation((async (url: string) => {
      if (url === '/api/git/inspect') return INSPECTION;
      return {
        path: 'docker-compose.yml', overrideOnly: false, ok: true, services: [], ports: [],
        variables: [
          { name: 'DB_PASSWORD', likelySecret: true, hasDefault: false },
          { name: 'PUBLIC_URL', likelySecret: false, hasDefault: false },
        ], warnings: [],
      };
    }) as never);
    mocked.put.mockResolvedValue({ config: { ...CFG.config, envText: 'DB_PASSWORD=already-set\nPUBLIC_URL=' } } as never);

    render(<RepositoryRefresh projectId="p1" currentServiceNames={[]} />);
    fireEvent.click(await screen.findByRole('button', { name: 'Check now' }));

    expect(await screen.findByText('Kept · value set')).toBeInTheDocument();
    expect(screen.getByText(/1 already set and kept as they are\./)).toBeInTheDocument();
    expect(screen.getByText(/1 new name can be added; nothing is replaced\./)).toBeInTheDocument();
    fireEvent.click(screen.getByText('See what will be added'));
    expect(screen.getByText('PUBLIC_URL=')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: /add 1 missing name/i }));
    await waitFor(() => expect(mocked.put).toHaveBeenCalled());
    const saved = (mocked.put.mock.calls[0][1] as { envText: string }).envText;
    expect(saved).toContain('DB_PASSWORD=already-set');
    expect(saved.match(/DB_PASSWORD=/g)).toHaveLength(1);
  });

  it('offers MariaDB when the app uses MySQL, and writes the MariaDB block', async () => {
    mocked.post.mockImplementation((async (url: string) => {
      if (url === '/api/git/inspect') return {
        ...INSPECTION,
        support: [{
          kind: 'mysql', service: 'mysql', image: 'mysql:8', evidence: 'package.json mentions mysql2',
          candidates: [{ kind: 'mysql', image: 'mysql:8' }, { kind: 'mariadb', image: 'mariadb:11' }],
        }],
      };
      throw new Error('unexpected ' + url);
    }) as never);

    render(<RepositoryRefresh projectId="p1" currentServiceNames={[]} />);
    fireEvent.click(await screen.findByRole('button', { name: 'Check now' }));
    await screen.findByText(/mysql2/);

    fireEvent.change(screen.getByLabelText('Database for mysql'), { target: { value: 'mariadb' } });
    await waitFor(() => expect(screen.getAllByText(/mariadb:11/).length).toBeGreaterThan(0));
    expect(screen.getByText(/MARIADB_ROOT_PASSWORD/)).toBeInTheDocument();
  });

  it('asks which database a bare connection string is, and writes nothing until answered', async () => {
    const candidates = [
      { kind: 'mssql', image: 'mcr.microsoft.com/mssql/server:2022-latest' },
      { kind: 'mysql', image: 'mysql:8' },
      { kind: 'mariadb', image: 'mariadb:11' },
      { kind: 'postgres', image: 'postgres:16-alpine' },
    ];
    mocked.post.mockImplementation((async (url: string) => {
      if (url === '/api/git/inspect') return {
        ...INSPECTION,
        support: [{ kind: '', service: 'db', image: '', evidence: 'appsettings.json could be SQL Server, MySQL, MariaDB or PostgreSQL', candidates }],
      };
      throw new Error('unexpected ' + url);
    }) as never);

    render(<RepositoryRefresh projectId="p1" currentServiceNames={[]} />);
    fireEvent.click(await screen.findByRole('button', { name: 'Check now' }));
    await screen.findByText(/could be SQL Server/);

    expect(screen.getByText(/never on a guess/)).toBeInTheDocument();
    expect(screen.queryByText(/Add these services to your compose file/)).not.toBeInTheDocument();

    fireEvent.change(screen.getByLabelText('Database for db'), { target: { value: 'postgres' } });
    await waitFor(() => expect(screen.getAllByText(/postgres:16-alpine/).length).toBeGreaterThan(0));
  });

  it('does not call the repository when the project has none', async () => {
    mocked.get.mockResolvedValue({ config: { enabled: false, repoUrl: '' } } as never);
    render(<RepositoryRefresh projectId="p1" currentServiceNames={[]} />);
    await waitFor(() => expect(mocked.get).toHaveBeenCalled());
    expect(screen.queryByRole('button', { name: 'Check now' })).not.toBeInTheDocument();
  });
});
