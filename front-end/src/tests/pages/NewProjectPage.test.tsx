import { render, screen, fireEvent, waitFor, within } from '@testing-library/react';
import React from 'react';
import NewProjectPage from '../../pages/projects/new';
import { api } from '@/shared/ApiService';

const push = jest.fn();

jest.mock('next/router', () => ({
  useRouter: () => ({ push: (...args: unknown[]) => push(...args), replace: jest.fn(), query: {} }),
}));
jest.mock('next/head', () => ({ __esModule: true, default: ({ children }: { children: React.ReactNode }) => <>{children}</> }));
jest.mock('react-hot-toast', () => ({ __esModule: true, default: { success: jest.fn(), error: jest.fn() } }));
jest.mock('@/modules/AppShell/AppShell', () => ({
  __esModule: true,
  default: ({ children }: { children: React.ReactNode }) => <div>{children}</div>,
}));
jest.mock('@/shared/ApiService', () => ({
  api: { get: jest.fn(), post: jest.fn(), put: jest.fn(), delete: jest.fn() },
}));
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
    <div>{children}{sidePane?.visible && <aside aria-label="side pane">{sidePane.title}{sidePane.content}</aside>}</div>
  ),
}));

const mocked = api as jest.Mocked<typeof api>;

const SERVER = {
  id: 's1', name: 'Prod', host: '203.0.113.10', username: 'ubuntu',
  sshKeyPath: '/home/ubuntu/.ssh/shipright', remoteWorkingDir: '/home/ubuntu/apps',
  rebuildScript: 'rebuild.sh', deployMode: 'GitScript',
};

beforeEach(() => {
  jest.clearAllMocks();
  mocked.get.mockImplementation((async (url: string) => (url === '/api/servers' ? [SERVER] : [])) as never);
  mocked.post.mockResolvedValue({} as never);
});

describe('new project', () => {
  it('asks what is being set up, instead of assuming an app', async () => {
    render(<NewProjectPage />);

    expect(screen.getByRole('heading', { name: 'What are you setting up?' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Deploy an app/ })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Database/ })).toBeInTheDocument();
  });

  it('opens the app wizard when an app is chosen', async () => {
    render(<NewProjectPage />);
    fireEvent.click(screen.getByRole('button', { name: /Deploy an app/ }));

    expect(screen.getByRole('heading', { name: 'Put an app live' })).toBeInTheDocument();
  });

  it('opens the database flow, which adopts a database that is already running', async () => {
    render(<NewProjectPage />);
    fireEvent.click(screen.getByRole('button', { name: /Database/ }));

    expect(screen.getByRole('heading', { name: 'Adopt a database' })).toBeInTheDocument();
    expect(screen.getByText(/does not install or change the database/)).toBeInTheDocument();
  });

  it('creates a database project from a container on the chosen server', async () => {
    mocked.get.mockImplementation((async (url: string) => {
      if (url === '/api/servers') return [SERVER];
      if (url === '/api/servers/s1/db/containers') return [{ name: 'shop-db', image: 'mariadb:11' }];
      return [];
    }) as never);

    render(<NewProjectPage />);
    fireEvent.click(screen.getByRole('button', { name: /Database/ }));
    const look = await screen.findByRole('button', { name: 'Look for databases' });
    fireEvent.click(look);

    expect(await screen.findByText('shop-db')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Create database project' }));

    await waitFor(() => expect(mocked.post).toHaveBeenCalledWith('/api/projects', expect.objectContaining({
      name: 'shop-db',
      type: 'Freeform',
      services: [],
      gitRepos: [],
      database: expect.objectContaining({ containerName: 'shop-db', provider: 'MariaDb' }),
    })));
    expect(push).toHaveBeenCalledWith('/projects/');
  });

  it('says a database project needs a server when there is none', async () => {
    mocked.get.mockImplementation((async () => []) as never);
    render(<NewProjectPage />);
    fireEvent.click(screen.getByRole('button', { name: /Database/ }));

    expect(await screen.findByText(/There is no server yet/)).toBeInTheDocument();
  });
});

describe('a new server while setting up a database', () => {
  it('records the server and its key in the side pane, then uses it', async () => {
    mocked.get.mockImplementation((async () => []) as never);
    mocked.post.mockImplementation((async (url: string) => {
      if (url === '/api/servers') {
        return {
          id: 's-new', name: 'Prod', host: '203.0.113.10', username: 'ubuntu',
          sshKeyPath: '', remoteWorkingDir: '/home/ubuntu/db',
          rebuildScript: 'rebuild.sh', deployMode: 'GitScript',
        };
      }
      if (url === '/api/servers/s-new/ssh-key/generate') {
        return { publicKey: 'ssh-ed25519 AAAAC3NzaC1 test', keyPath: '/root/.shipright/ssh/server-s-new' };
      }
      return {};
    }) as never);

    render(<NewProjectPage />);
    fireEvent.click(screen.getByRole('button', { name: /Database/ }));

    fireEvent.click(await screen.findByRole('button', { name: 'Add a server' }));
    const pane = await screen.findByLabelText('side pane');
    fireEvent.change(within(pane).getByLabelText('Name'), { target: { value: 'Prod' } });
    fireEvent.change(within(pane).getByLabelText('Address'), { target: { value: '203.0.113.10' } });
    fireEvent.click(within(pane).getByRole('button', { name: 'Save and make the key' }));

    expect(await within(pane).findByText(/ShipRight has its own key/)).toBeInTheDocument();
    expect(mocked.post).toHaveBeenCalledWith('/api/servers/s-new/ssh-key/generate', {});

    fireEvent.click(within(pane).getByRole('button', { name: 'Use this server' }));

    expect(await screen.findByRole('option', { name: /Prod/ })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Add a new server instead' })).toBeInTheDocument();
  });
});
