import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import React from 'react';
import RepositoryRefresh from '../RepositoryRefresh';
import { api } from '@/shared/ApiService';

jest.mock('@/shared/ApiService', () => ({
  api: { get: jest.fn(), post: jest.fn() },
}));
jest.mock('jattac.libs.web.zest-button', () => ({
  __esModule: true,
  default: ({ children, onClick, disabled }: {
    children?: React.ReactNode; onClick?: () => void; disabled?: boolean;
  }) => <button type="button" onClick={onClick} disabled={disabled}>{children}</button>,
}));
jest.mock('react-hot-toast', () => ({ __esModule: true, default: { success: jest.fn(), error: jest.fn() } }));

const mocked = api as jest.Mocked<typeof api>;
const CFG = { config: { enabled: true, repoUrl: 'https://github.com/acme/shop', branch: 'main', credentialResourceId: null } };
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
    expect(screen.getByText(/postgres:16-alpine/)).toBeInTheDocument();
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
    expect(screen.getByText(/postgres:16-alpine/)).toBeInTheDocument();
  });

  it('does not call the repository when the project has none', async () => {
    mocked.get.mockResolvedValue({ config: { enabled: false, repoUrl: '' } } as never);
    render(<RepositoryRefresh projectId="p1" currentServiceNames={[]} />);
    await waitFor(() => expect(mocked.get).toHaveBeenCalled());
    expect(screen.queryByRole('button', { name: 'Check now' })).not.toBeInTheDocument();
  });
});
