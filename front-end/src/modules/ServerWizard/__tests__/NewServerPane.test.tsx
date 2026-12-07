import { render, screen, fireEvent, waitFor, within } from '@testing-library/react';
import React from 'react';
import NewServerPane from '../NewServerPane';
import { api } from '@/shared/ApiService';

jest.mock('@/shared/ApiService', () => ({
  api: { get: jest.fn(), post: jest.fn(), put: jest.fn(), delete: jest.fn() },
}));
jest.mock('jattac.libs.web.zest-button', () => ({
  __esModule: true,
  default: ({ children, onClick, disabled }: {
    children?: React.ReactNode; onClick?: () => void; disabled?: boolean;
  }) => <button type="button" onClick={onClick} disabled={disabled}>{children}</button>,
}));

const mocked = api as jest.Mocked<typeof api>;
const onCreated = jest.fn();
const onCancel = jest.fn();
const KEY = 'ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAI test@shipright';

const fillAndSave = async () => {
  render(<NewServerPane onCreated={onCreated} onCancel={onCancel} />);
  fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Prod' } });
  fireEvent.change(screen.getByLabelText('Address'), { target: { value: '203.0.113.10' } });
  fireEvent.click(screen.getByRole('button', { name: 'Save and make the key' }));
  await screen.findByText(/ShipRight has its own key/);
};

beforeEach(() => {
  jest.clearAllMocks();
  Object.defineProperty(navigator, 'clipboard', {
    configurable: true,
    value: { writeText: jest.fn().mockResolvedValue(undefined) },
  });
  mocked.post.mockImplementation((async (url: string) => {
    if (url === '/api/servers') {
      return {
        id: 's-new', name: 'Prod', host: '203.0.113.10', username: 'ubuntu',
        sshKeyPath: '', remoteWorkingDir: '/home/ubuntu/prod',
        rebuildScript: 'rebuild.sh', deployMode: 'GitScript',
      };
    }
    if (url === '/api/servers/s-new/ssh-key/generate') {
      return { publicKey: KEY, keyPath: '/root/.shipright/ssh/server-s-new' };
    }
    return {};
  }) as never);
});

describe('a new server recorded in a side pane', () => {
  it('shows the whole command to run on the server, not just the key', async () => {
    await fillAndSave();

    const command = screen.getByText(/mkdir -p ~\/\.ssh/);
    expect(command.textContent).toContain(KEY);
    expect(command.textContent).toContain('authorized_keys');
    expect(screen.getByText(/paste it into a terminal on the server/i)).toBeInTheDocument();
  });

  it('copies the command, so pasting it into the server is all that is left', async () => {
    await fillAndSave();

    fireEvent.click(screen.getByRole('button', { name: 'Copy the command' }));

    await waitFor(() => expect(navigator.clipboard.writeText).toHaveBeenCalledTimes(1));
    const copied = (navigator.clipboard.writeText as jest.Mock).mock.calls[0][0] as string;
    expect(copied).toContain('mkdir -p ~/.ssh');
    expect(copied).toContain(KEY);
  });

  it('keeps the bare key available for people who want it', async () => {
    await fillAndSave();

    fireEvent.click(screen.getByText('Just the key'));

    const details = screen.getByText('Just the key').closest('details') as HTMLElement;
    expect(within(details).getByText(KEY)).toBeInTheDocument();
  });

  it('says what happens until the command is run', async () => {
    await fillAndSave();

    expect(screen.getByText(/will say the server is not reachable/i)).toBeInTheDocument();
  });
});
