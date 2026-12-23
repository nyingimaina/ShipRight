import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import ImportBundleDialog from '../ImportBundleDialog';
import { api } from '@/shared/ApiService';

jest.mock('@/shared/ApiService', () => ({ api: { upload: jest.fn() } }));
jest.mock('jattac.libs.web.zest-button', () => ({
  __esModule: true,
  default: ({ children, onClick, disabled, zest }: any) => (
    <button type="button" data-semantic={zest?.semanticType} onClick={(e: any) => { void Promise.resolve(onClick(e)).catch(() => undefined); }} disabled={disabled}>{children}</button>
  ),
}));
const upload = (api as any).upload as jest.Mock;

const inspection = (over: object = {}) => ({
  projectName: 'App', importable: true, errors: [],
  counts: { servers: 1 },
  warnings: [],
  ...over,
});

const file = new File(['zip'], 'app.shrsec', { type: 'application/octet-stream' });
const exportInput = () =>
  screen.getByText('Export file').parentElement!.querySelector('input[type="file"]') as HTMLInputElement;
const choose = () => fireEvent.change(exportInput(), { target: { files: [file] } });
const passphrase = () => screen.getByLabelText('Bundle passphrase');
const read = () => fireEvent.click(screen.getByRole('button', { name: 'Read bundle' }));

describe('ImportBundleDialog', () => {
  beforeEach(() => jest.clearAllMocks());

  it('uses the shared Zest upload control instead of a raw browser file input', () => {
    render(<ImportBundleDialog onClose={jest.fn()} onImported={jest.fn()} />);

    expect(screen.getByText('Export file')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /drag file here to upload/i })).toBeInTheDocument();
  });

  it('accepts a passphrase after a protected file was chosen and then reads and imports it', async () => {
    upload.mockRejectedValueOnce({ isError: true, message: 'This export is encrypted. Enter its passphrase to inspect or import it.' });
    upload.mockResolvedValueOnce(inspection({ secretsIncluded: true }));
    upload.mockResolvedValueOnce({ projectId: 'app-2', projectName: 'App 2', warnings: [] });
    render(<ImportBundleDialog onClose={jest.fn()} onImported={jest.fn()} />);

    choose();
    await waitFor(() => expect(screen.getByText(/encrypted/)).toBeInTheDocument());
    expect(screen.queryByRole('button', { name: 'Import project' })).toBeNull();

    fireEvent.change(passphrase(), { target: { value: 's3cret' } });
    expect(screen.queryByText(/encrypted/)).toBeNull();

    read();
    await waitFor(() => expect(screen.getByText('App')).toBeInTheDocument());
    expect(upload).toHaveBeenCalledWith('/api/projects/import/inspect', file, { 'X-ShipRight-Passphrase': 's3cret' });

    fireEvent.click(screen.getByRole('button', { name: 'Import project' }));
    await waitFor(() => expect(upload).toHaveBeenLastCalledWith('/api/projects/import', file, { 'X-ShipRight-Passphrase': 's3cret' }));
  });

  it('does not reuse an inspection after the passphrase changes', async () => {
    upload.mockResolvedValue(inspection());
    render(<ImportBundleDialog onClose={jest.fn()} onImported={jest.fn()} />);

    choose();
    await waitFor(() => expect(screen.getByText('App')).toBeInTheDocument());
    expect(screen.getByRole('button', { name: 'Import project' })).toBeEnabled();

    fireEvent.change(passphrase(), { target: { value: 'new-passphrase' } });
    expect(screen.queryByText('App')).toBeNull();
    expect(screen.queryByRole('button', { name: 'Import project' })).toBeNull();

    read();
    await waitFor(() => expect(screen.getByText('App')).toBeInTheDocument());
    expect(upload).toHaveBeenLastCalledWith('/api/projects/import/inspect', file, { 'X-ShipRight-Passphrase': 'new-passphrase' });
  });

  it('still reads an ordinary zip as soon as it is chosen', async () => {
    upload.mockResolvedValue(inspection());
    render(<ImportBundleDialog onClose={jest.fn()} onImported={jest.fn()} />);

    choose();
    await waitFor(() => expect(screen.getByText('App')).toBeInTheDocument());
    expect(upload).toHaveBeenCalledWith('/api/projects/import/inspect', file);
  });

  it('shows the real failure message, marks it as an alert and scrolls to it after a pause', async () => {
    jest.useFakeTimers();
    const scrollIntoView = jest.fn();
    HTMLElement.prototype.scrollIntoView = scrollIntoView;
    upload.mockResolvedValueOnce(inspection());
    upload.mockRejectedValueOnce(new Error('Import rejected. Check logs for request ID abc.'));
    render(<ImportBundleDialog onClose={jest.fn()} onImported={jest.fn()} />);

    choose();
    await waitFor(() => expect(screen.getByText('App')).toBeInTheDocument());
    fireEvent.click(screen.getByRole('button', { name: 'Import project' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Import rejected. Check logs for request ID abc.');
    expect(scrollIntoView).not.toHaveBeenCalled();
    jest.advanceTimersByTime(250);
    expect(scrollIntoView).toHaveBeenCalledWith({ behavior: 'smooth', block: 'nearest' });
    jest.useRealTimers();
  });

  it('gives the async buttons import semantics so Zest shows busy, success and fail states', async () => {
    upload.mockResolvedValue(inspection());
    render(<ImportBundleDialog onClose={jest.fn()} onImported={jest.fn()} />);

    choose();
    await waitFor(() => expect(screen.getByText('App')).toBeInTheDocument());
    expect(screen.getByRole('button', { name: 'Read bundle' })).toHaveAttribute('data-semantic', 'import');
    expect(screen.getByRole('button', { name: 'Import project' })).toHaveAttribute('data-semantic', 'import');
  });

  it('imports a protected bundle with a destination root', async () => {
    upload.mockResolvedValueOnce(inspection({ requiredInputs: ['project.services[0].buildContextPath'] }));
    upload.mockResolvedValueOnce({ projectId: 'app-3', projectName: 'App 3', warnings: [] });
    render(<ImportBundleDialog onClose={jest.fn()} onImported={jest.fn()} />);

    choose();
    fireEvent.change(passphrase(), { target: { value: 's3cret' } });
    read();
    const root = await screen.findByLabelText('Destination project root');
    fireEvent.change(root, { target: { value: '/opt/app' } });
    fireEvent.click(screen.getByRole('button', { name: 'Import project' }));

    await waitFor(() => expect(upload).toHaveBeenLastCalledWith('/api/projects/import', file, {
      'X-ShipRight-Passphrase': 's3cret',
      'X-ShipRight-Target-Root': '/opt/app',
    }));
  });
});
