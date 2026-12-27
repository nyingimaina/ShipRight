import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import UpdateSettingsPanel from '../UpdateSettingsPanel';
import { api } from '@/shared/ApiService';

jest.mock('@/shared/ApiService', () => ({
  api: { get: jest.fn(), post: jest.fn(), put: jest.fn() },
}));
jest.mock('jattac.libs.web.zest-button', () => ({
  __esModule: true,
  default: ({ children, onClick, disabled }: any) => (
    <button type="button" onClick={onClick} disabled={disabled}>{children}</button>
  ),
}));

const mocked = api as jest.Mocked<typeof api>;
const status = (over: Record<string, unknown> = {}) => ({
  supported: true,
  currentVersion: '4.34.0',
  phase: 'idle',
  autoCheck: true,
  skippedVersion: null as string | null,
  available: null,
  checkedAtUtc: '2026-12-27T12:00:00Z',
  downloaded: 0,
  total: 0,
  error: null,
  upToDate: true,
  blockers: [],
  ...over,
});

beforeEach(() => {
  jest.clearAllMocks();
  mocked.get.mockResolvedValue(status() as never);
  mocked.post.mockResolvedValue(status() as never);
  mocked.put.mockImplementation(async (_path, body) => status(body as Record<string, unknown>) as never);
});

describe('UpdateSettingsPanel', () => {
  it('shows the installed version and that ShipRight is up to date', async () => {
    render(<UpdateSettingsPanel />);
    expect(await screen.findByText('Installed version 4.34.0.')).toBeInTheDocument();
    expect(screen.getByText('You are up to date.')).toBeInTheDocument();
    expect(screen.getByRole('checkbox', { name: /Check for updates automatically/i })).toBeChecked();
  });

  it('Check now asks the server to check and shows an available version', async () => {
    mocked.post.mockResolvedValueOnce(status({
      upToDate: false,
      available: { version: '4.35.0', notes: 'Notes', size: 1024, sha256: 'a'.repeat(64) },
    }) as never);
    render(<UpdateSettingsPanel />);
    fireEvent.click(await screen.findByRole('button', { name: 'Check now' }));

    await waitFor(() => expect(mocked.post).toHaveBeenCalledWith('/api/update/check', {}));
    expect(await screen.findByText('Version 4.35.0 is available.')).toBeInTheDocument();
  });

  it('saves the automatic check choice', async () => {
    render(<UpdateSettingsPanel />);
    const checkbox = await screen.findByRole('checkbox', { name: /Check for updates automatically/i });
    fireEvent.click(checkbox);
    await waitFor(() => expect(mocked.put).toHaveBeenCalledWith('/api/update/settings', { autoCheck: false, skippedVersion: null }));
  });

  it('names a skipped version and lets the person bring it back', async () => {
    mocked.get.mockResolvedValueOnce(status({ skippedVersion: '4.35.0', upToDate: false }) as never);
    render(<UpdateSettingsPanel />);
    expect(await screen.findByText(/Version 4\.35\.0 is skipped\./)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Show it again' }));
    await waitFor(() => expect(mocked.put).toHaveBeenCalledWith('/api/update/settings', { autoCheck: true, skippedVersion: null }));
  });

  it('hides itself when the server does not support self-updates', async () => {
    mocked.get.mockResolvedValueOnce(status({ supported: false }) as never);
    const { container } = render(<UpdateSettingsPanel />);
    await waitFor(() => expect(mocked.get).toHaveBeenCalled());
    expect(container).toBeEmptyDOMElement();
  });
});
