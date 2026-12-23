import { render, screen, act, fireEvent, waitFor } from '@testing-library/react';
import FilePicker from '../FilePicker';
import { api } from '@/shared/ApiService';

jest.mock('@/shared/ApiService', () => ({
  api: { get: jest.fn(), post: jest.fn(), uploadForm: jest.fn() },
}));
jest.mock('jattac.libs.web.zest-button', () => ({
  __esModule: true,
  default: ({ children, onClick, disabled }: any) => <button onClick={onClick} disabled={disabled}>{children}</button>,
}));

const mocked = api as jest.Mocked<typeof api>;
const listing = { path: '/tmp', parent: '/', entries: [] };
const uploadInput = () =>
  screen.getByText('Upload a file').parentElement!.querySelector('input[type="file"]') as HTMLInputElement;

beforeEach(() => {
  jest.clearAllMocks();
  localStorage.clear();
  mocked.get.mockResolvedValue(listing as any);
});

describe('FilePicker — uploading from this computer', () => {
  it('offers Upload when browsing the app’s own filesystem', async () => {
    await act(async () => { render(<FilePicker onSelect={jest.fn()} />); });
    expect(screen.getByText('Upload a file')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /drag file here to upload/i })).toBeInTheDocument();
  });

  it('does not offer Upload when picking a directory', async () => {
    await act(async () => { render(<FilePicker dirsOnly onSelect={jest.fn()} />); });
    expect(screen.queryByText('Upload a file')).toBeNull();
  });

  it('does not offer Upload when browsing a server over SSH', async () => {
    await act(async () => {
      render(<FilePicker sshConfig={{ host: 'h', user: 'u', keyPath: '/k' }} onSelect={jest.fn()} />);
    });
    expect(screen.queryByText('Upload a file')).toBeNull();
  });

  it('uploads into the folder being viewed and hands back the new path', async () => {
    mocked.uploadForm.mockResolvedValue({ path: '/tmp/002_sync.sql' } as any);
    const onSelect = jest.fn();

    await act(async () => { render(<FilePicker onSelect={onSelect} />); });

    const file = new File(['SELECT 1;'], '002_sync.sql', { type: 'text/plain' });
    await act(async () => {
      fireEvent.change(uploadInput(), { target: { files: [file] } });
    });

    await waitFor(() => expect(onSelect).toHaveBeenCalledWith('/tmp/002_sync.sql'));

    const [path, form] = mocked.uploadForm.mock.calls[0];
    expect(path).toBe('/api/fs/upload');
    expect((form as FormData).get('directory')).toBe('/tmp');
    expect(((form as FormData).get('file') as File).name).toBe('002_sync.sql');
  });

  it('says what went wrong instead of silently doing nothing', async () => {
    mocked.uploadForm.mockRejectedValue({ message: 'That file is larger than 64 MB.' } as any);
    const onSelect = jest.fn();

    await act(async () => { render(<FilePicker onSelect={onSelect} />); });
    const file = new File(['x'], 'big.sql');
    await act(async () => {
      fireEvent.change(uploadInput(), { target: { files: [file] } });
    });

    expect(await screen.findByText('That file is larger than 64 MB.')).toBeInTheDocument();
    expect(onSelect).not.toHaveBeenCalled();
  });
});
