import { render, screen, fireEvent, waitFor, within } from '@testing-library/react';
import React from 'react';
import DirectDeployWizard from '../DirectDeployWizard';
import { api } from '@/shared/ApiService';

const push = jest.fn();

jest.mock('next/router', () => ({
  useRouter: () => ({ push: (...args: unknown[]) => push(...args), replace: jest.fn(), query: {} }),
}));
jest.mock('@/shared/ApiService', () => ({ api: { get: jest.fn(), post: jest.fn(), put: jest.fn(), delete: jest.fn() } }));
jest.mock('react-hot-toast', () => ({ __esModule: true, default: { success: jest.fn(), error: jest.fn() } }));
jest.mock('jattac.libs.web.zest-button', () => ({
  __esModule: true,
  default: ({ children, onClick, disabled, zest }: {
    children?: React.ReactNode; onClick?: () => void; disabled?: boolean; zest?: { semanticType?: string };
  }) => <button type="button" onClick={onClick} disabled={disabled} data-semantic={zest?.semanticType}>{children}</button>,
}));
jest.mock('jattac.libs.web.zest-responsive-layout', () => ({
  ZestResponsiveLayout: ({ children, sidePane }: {
    children: React.ReactNode;
    sidePane?: { visible: boolean; title: string; content?: React.ReactNode };
  }) => (
    <div>
      {children}
      {sidePane?.visible && (
        <aside aria-label="side pane">
          <h2>{sidePane.title}</h2>
          {sidePane.content}
        </aside>
      )}
    </div>
  ),
}));

const mocked = api as jest.Mocked<typeof api>;

const inspection = {
  url: 'https://github.com/acme/shop', provider: 'github', owner: 'acme', name: 'shop',
  defaultBranch: 'main', readBranch: 'main', truncated: false, private: false, repoId: 12, branches: ['main'],
  composeFiles: ['docker-compose.yml'], dockerfiles: ['Dockerfile'],
  support: [], services: [],
  suggestedComposeFile: 'docker-compose.yml', notes: [],
};

const analysis = {
  path: 'docker-compose.yml', overrideOnly: false, ok: true,
  services: [{
    name: 'web', image: '', build: { context: '.', dockerfile: 'Dockerfile' },
    ports: [], environment: [], mounts: [], privileged: false, networkMode: null,
  }],
  ports: [], variables: [], warnings: [],
};

const plan = {
  server: {}, project: {}, jit: {}, problems: [], warnings: [], deployBlockers: [],
  deployReady: false, steps: [], ok: true,
};

const apply = {
  result: {
    ok: true, projectId: 'p1', serverId: 's1', publicKey: null,
    problems: [], nextSteps: [],
  },
  plan,
};

beforeEach(() => {
  jest.clearAllMocks();
  window.scrollTo = jest.fn();
  mocked.get.mockResolvedValue([] as never);
  mocked.post.mockImplementation((async (url: string) => {
    if (url === '/api/git/inspect') return inspection;
    if (url === '/api/git/compose') return analysis;
    if (url === '/api/bootstrap/plan') return plan;
    if (url === '/api/bootstrap/apply') return apply;
    throw { isError: true, message: `unexpected ${url}` };
  }) as never);
});

describe('Direct Deploy wizard', () => {
  it('starts at the repository, with the progress rail visible', async () => {
    render(<DirectDeployWizard />);

    expect(screen.getByRole('heading', { name: 'Put an app live' })).toBeInTheDocument();
    expect(screen.getByLabelText('Repository address')).toBeInTheDocument();
    expect(screen.getByText('Repository')).toBeInTheDocument();
    expect(screen.getByText('Review')).toBeInTheDocument();
  });

  it('refuses an address that carries a token before it ever calls the server', async () => {
    render(<DirectDeployWizard />);

    fireEvent.change(screen.getByLabelText('Repository address'), {
      target: { value: 'https://me:secret@github.com/acme/shop.git' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Look at my repository' }));

    expect(await screen.findByText(/contains a password or token/i)).toBeInTheDocument();
    expect(mocked.post).not.toHaveBeenCalled();
  });

  it('reads the repository, shows what will be built, and reaches review without asking for a folder', async () => {
    render(<DirectDeployWizard />);

    fireEvent.change(screen.getByLabelText('Repository address'), {
      target: { value: 'https://github.com/acme/shop' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Look at my repository' }));

    const built = await screen.findAllByText('web');
    expect(built.length).toBeGreaterThan(0);
    expect(screen.getAllByText(/Dockerfile/).length).toBeGreaterThan(0);
    expect(mocked.post).toHaveBeenCalledWith('/api/git/inspect', {
      url: 'https://github.com/acme/shop',
      branch: null,
      token: null,
      credentialResourceId: null,
    });
    // The compose file the inspector suggested was read for services.
    expect(mocked.post).toHaveBeenCalledWith('/api/git/compose', expect.objectContaining({ path: 'docker-compose.yml' }));

    fireEvent.click(screen.getByRole('button', { name: 'Choose where it runs' }));
    expect(screen.getByLabelText('Server address')).toBeInTheDocument();

    fireEvent.change(screen.getByLabelText('Server address'), { target: { value: '203.0.113.10' } });
    fireEvent.click(screen.getByRole('button', { name: 'Review' }));

    await waitFor(() => expect(screen.getByText('What will happen')).toBeInTheDocument());
    expect(await screen.findByText(/will be built on the server/)).toBeInTheDocument();
    expect(screen.getByText(/database and its data are never rolled back/)).toBeInTheDocument();
  });

  it('explains a repository with nothing to build instead of offering to continue', async () => {
    mocked.post.mockImplementation((async (url: string) => {
      if (url === '/api/git/inspect') return { ...inspection, composeFiles: [], suggestedComposeFile: null };
      if (url === '/api/git/compose') throw { isError: true, message: 'no compose' };
      throw { isError: true, message: `unexpected ${url}` };
    }) as never);

    render(<DirectDeployWizard />);
    fireEvent.change(screen.getByLabelText('Repository address'), {
      target: { value: 'https://github.com/acme/shop' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Look at my repository' }));

    expect(await screen.findByText('This repository cannot be deployed yet')).toBeInTheDocument();
    expect(screen.getByText(/Nothing to build on main/i)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Choose where it runs' })).toBeDisabled();
    expect(screen.getAllByText(/Dockerfiles found/i).length).toBeGreaterThan(0);

    fireEvent.click(screen.getByRole('button', { name: 'Add it to my repository' }));
    const pane = await screen.findByLabelText('side pane');
    expect(within(pane).getByText('Add the compose file')).toBeInTheDocument();
    expect(within(pane).getByText(/Open a pull request/i)).toBeInTheDocument();
  });

  it('offers to save a pasted token so other repositories can share it', async () => {
    mocked.post.mockImplementation((async (url: string) => {
      if (url === '/api/resources/credentials') {
        return { id: 'cred-1', name: 'acme', hostPattern: 'github.com', createdAt: '', modifiedAt: '' };
      }
      if (url === '/api/git/inspect') return inspection;
      if (url === '/api/git/compose') return analysis;
      throw { isError: true, message: `unexpected ${url}` };
    }) as never);

    render(<DirectDeployWizard />);
    fireEvent.change(screen.getByLabelText('Repository address'), {
      target: { value: 'https://github.com/acme/shop' },
    });
    fireEvent.change(screen.getByLabelText('Access token (only for a private repository)'), {
      target: { value: 'ghp_exampletoken1234567890' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Save it so other repositories can use it' }));

    const pane = await screen.findByLabelText('side pane');
    expect(within(pane).getByRole('heading', { name: 'Save this token' })).toBeInTheDocument();
    expect(screen.getByLabelText('Domain')).toHaveValue('github.com');
    expect(screen.getByLabelText('What account is it for?')).toHaveValue('token');

    // Whatever is pasted into the domain becomes just the domain.
    fireEvent.change(screen.getByLabelText('Domain'), { target: { value: 'https://GitHub.com/acme/shop' } });
    fireEvent.blur(screen.getByLabelText('Domain'));
    expect(screen.getByLabelText('Domain')).toHaveValue('github.com');

    fireEvent.change(screen.getByLabelText('What account is it for?'), { target: { value: 'acme' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save the token' }));

    await waitFor(() => expect(mocked.post).toHaveBeenCalledWith('/api/resources/credentials', {
      name: 'acme',
      value: 'ghp_exampletoken1234567890',
      hostPattern: 'github.com',
    }));

    // The pasted token is gone: the saved one is chosen instead, and the read uses its id.
    expect(await screen.findByText('acme')).toBeInTheDocument();
    expect(screen.queryByLabelText('Access token (only for a private repository)')).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Look at my repository' }));
    await waitFor(() => expect(mocked.post).toHaveBeenCalledWith('/api/git/inspect', {
      url: 'https://github.com/acme/shop',
      branch: null,
      token: null,
      credentialResourceId: 'cred-1',
    }));
  });

  it('offers a token that is already saved, so a second repository can reuse it', async () => {
    mocked.get.mockImplementation((async (url: string) => (url === '/api/resources/credentials'
      ? [{ id: 'cred-9', name: 'acme', hostPattern: 'github.com', createdAt: '', modifiedAt: '' }]
      : [])) as never);

    render(<DirectDeployWizard />);
    fireEvent.change(screen.getByLabelText('Repository address'), {
      target: { value: 'https://github.com/acme/shop' },
    });
    fireEvent.click(await screen.findByRole('button', { name: /acme/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Look at my repository' }));

    await waitFor(() => expect(mocked.post).toHaveBeenCalledWith('/api/git/inspect', {
      url: 'https://github.com/acme/shop',
      branch: null,
      token: null,
      credentialResourceId: 'cred-9',
    }));
  });

  it('creates the project from the review, and says it is not deployed', async () => {
    render(<DirectDeployWizard />);

    fireEvent.change(screen.getByLabelText('Repository address'), {
      target: { value: 'https://github.com/acme/shop' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Look at my repository' }));
    await screen.findAllByText('web');

    fireEvent.click(screen.getByRole('button', { name: 'Choose where it runs' }));
    fireEvent.change(screen.getByLabelText('Server address'), { target: { value: '203.0.113.10' } });
    fireEvent.click(screen.getByRole('button', { name: 'Review' }));

    const create = await screen.findByRole('button', { name: 'Create this project' });
    await waitFor(() => expect(create).not.toBeDisabled());
    fireEvent.click(create);

    expect(await screen.findByRole('heading', { name: 'Project created' })).toBeInTheDocument();
    expect(screen.getByText(/Nothing has run on the server yet/)).toBeInTheDocument();
    expect(mocked.post).toHaveBeenCalledWith('/api/bootstrap/apply', expect.objectContaining({
      repoUrl: 'https://github.com/acme/shop',
      branch: 'main',
      host: '203.0.113.10',
    }));
  });
});
