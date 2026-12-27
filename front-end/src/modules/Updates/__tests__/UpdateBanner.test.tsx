import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import UpdateBanner from '../UpdateBanner';
import { api } from '@/shared/ApiService';

jest.mock('@/shared/ApiService', () => ({
  api: { get: jest.fn(), post: jest.fn(), put: jest.fn() },
}));

const mocked = api as jest.Mocked<typeof api>;
const MB = 1024 * 1024;

const status = (over: Record<string, unknown> = {}) => ({
  supported: true,
  currentVersion: '4.34.0',
  phase: 'idle',
  autoCheck: true,
  skippedVersion: null as string | null,
  available: { version: '4.35.0', notes: 'Faster backups and clearer errors.', size: 10 * MB, sha256: 'a'.repeat(64) },
  checkedAtUtc: '2026-12-27T12:00:00Z',
  downloaded: 0,
  total: 10 * MB,
  error: null,
  upToDate: false,
  blockers: [] as string[],
  ...over,
});

beforeEach(() => {
  jest.resetAllMocks();
  mocked.get.mockResolvedValue(status() as never);
  mocked.put.mockImplementation(async (_path, body) => status(body as Record<string, unknown>) as never);
  mocked.post.mockResolvedValue(status() as never);
});

describe('UpdateBanner', () => {
  it('offers a new desktop version with one update action, Later and Skip', async () => {
    render(<UpdateBanner enabled />);
    expect(await screen.findByText('ShipRight 4.35.0 is available')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Update now' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Later' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Skip this version' })).toBeInTheDocument();
  });

  it('stays silent in cloud mode or when the server does not offer updates', async () => {
    const { rerender } = render(<UpdateBanner enabled={false} />);
    expect(mocked.get).not.toHaveBeenCalled();
    rerender(<UpdateBanner enabled />);
    mocked.get.mockResolvedValueOnce(status({ supported: false, available: null }) as never);
    expect(screen.queryByText(/is available/)).not.toBeInTheDocument();
  });

  it('stays silent when up to date or when this version was skipped', async () => {
    mocked.get.mockResolvedValueOnce(status({ available: null, upToDate: true, checkedAtUtc: '2026-12-27T12:00:00Z' }) as never);
    const { unmount } = render(<UpdateBanner enabled />);
    await waitFor(() => expect(mocked.get).toHaveBeenCalled());
    expect(screen.queryByText(/is available/)).not.toBeInTheDocument();
    unmount();

    mocked.get.mockResolvedValueOnce(status({ skippedVersion: '4.35.0' }) as never);
    render(<UpdateBanner enabled />);
    await waitFor(() => expect(mocked.get).toHaveBeenCalled());
    expect(screen.queryByText(/is available/)).not.toBeInTheDocument();
  });

  it('Later hides the banner for this session without saving anything', async () => {
    render(<UpdateBanner enabled />);
    fireEvent.click(await screen.findByRole('button', { name: 'Later' }));
    expect(screen.queryByText('ShipRight 4.35.0 is available')).not.toBeInTheDocument();
    expect(mocked.put).not.toHaveBeenCalled();
  });

  it('Skip this version saves the skipped version on the server', async () => {
    render(<UpdateBanner enabled />);
    fireEvent.click(await screen.findByRole('button', { name: 'Skip this version' }));
    await waitFor(() => expect(mocked.put).toHaveBeenCalledWith('/api/update/settings', { autoCheck: true, skippedVersion: '4.35.0' }));
  });

  it('Update now opens the notes and size without downloading yet', async () => {
    render(<UpdateBanner enabled />);
    fireEvent.click(await screen.findByRole('button', { name: 'Update now' }));

    const dialog = await screen.findByRole('dialog', { name: 'Update ShipRight' });
    expect(dialog).toHaveTextContent('Update to 4.35.0');
    expect(dialog).toHaveTextContent('Faster backups and clearer errors.');
    expect(dialog).toHaveTextContent('10.0 MB');
    expect(mocked.post).not.toHaveBeenCalled();
  });

  it('names work that must finish first and disables Update and restart until it clears', async () => {
    mocked.get.mockResolvedValue(status({ blockers: ['a build or deploy is running for Shop', 'a database operation is running for Shop'] }) as never);
    render(<UpdateBanner enabled />);
    fireEvent.click(await screen.findByRole('button', { name: 'Update now' }));

    expect(await screen.findByText('Finish or cancel these first')).toBeInTheDocument();
    expect(screen.getByText('a build or deploy is running for Shop')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Update and restart' })).toBeDisabled();
  });

  it('Update and restart installs straight away when the installer is already downloaded', async () => {
    mocked.get.mockResolvedValue(status({ phase: 'ready', downloaded: 10 * MB }) as never);
    mocked.post.mockResolvedValue(status({ phase: 'installing', downloaded: 10 * MB }) as never);
    render(<UpdateBanner enabled />);
    fireEvent.click(await screen.findByRole('button', { name: 'Update now' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Update and restart' }));

    await waitFor(() => expect(mocked.post).toHaveBeenCalledWith('/api/update/install', {}));
    expect(await screen.findByText(/Installing\. ShipRight will close and open again/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Cancel' })).not.toBeInTheDocument();
  });

  it('downloads first, then installs once the download is verified', async () => {
    const downloading = status({ phase: 'downloading', downloaded: 5 * MB });
    const ready = status({ phase: 'ready', downloaded: 10 * MB });
    const installing = status({ phase: 'installing', downloaded: 10 * MB });
    mocked.get
      .mockResolvedValueOnce(status() as never)
      .mockResolvedValue(ready as never);
    mocked.post.mockImplementation(async (path: string) =>
      (path.endsWith('/download') ? downloading : installing) as never);

    render(<UpdateBanner enabled />);
    fireEvent.click(await screen.findByRole('button', { name: 'Update now' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Update and restart' }));

    await waitFor(() => expect(mocked.post).toHaveBeenCalledWith('/api/update/download', {}));
    await waitFor(() => expect(mocked.post).toHaveBeenCalledWith('/api/update/install', {}), { timeout: 4000 });
  });

  it('shows a download in progress with its percentage', async () => {
    mocked.get.mockResolvedValue(status({ phase: 'downloading', downloaded: 5 * MB }) as never);
    render(<UpdateBanner enabled />);
    fireEvent.click(await screen.findByRole('button', { name: 'Update now' }));
    expect(await screen.findByRole('progressbar', { name: 'Downloading update' })).toBeInTheDocument();
    expect(screen.getByText(/50% · 5\.0 MB of 10\.0 MB/)).toBeInTheDocument();
  });

  it('shows why an install was refused instead of failing silently', async () => {
    mocked.get.mockResolvedValue(status({ phase: 'ready', downloaded: 10 * MB }) as never);
    mocked.post.mockRejectedValueOnce({ isError: true, message: 'Finish or cancel these first: a backup is running.' });
    render(<UpdateBanner enabled />);
    fireEvent.click(await screen.findByRole('button', { name: 'Update now' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Update and restart' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('Finish or cancel these first: a backup is running.');
  });
});
