import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import AiSettings from '../AiSettings';
import { api } from '@/shared/ApiService';

jest.mock('@/shared/ApiService', () => ({ api: { get: jest.fn(), post: jest.fn(), put: jest.fn(), delete: jest.fn() } }));
jest.mock('react-hot-toast', () => ({ __esModule: true, default: { success: jest.fn(), error: jest.fn() } }));
jest.mock('jattac.libs.web.zest-button', () => ({
  __esModule: true,
  default: ({ children, onClick, disabled }: any) => (
    <button type="button" onClick={onClick} disabled={disabled}>{children}</button>
  ),
}));

const mockApi = api as jest.Mocked<typeof api>;

const status = {
  enabled: true,
  encryptionConfigured: true,
  encryptionSource: 'server',
  encryptionProblem: null,
  ready: true,
  summary: 'Using opencode.',
  storedKeys: 1,
  tools: [],
};

const storedKey = {
  id: 'k1',
  companyId: 'c1',
  scope: 'Company',
  scopeId: 'c1',
  provider: 'openai-compatible',
  label: 'Team key',
  baseUrl: 'https://api.openai.com/v1',
  model: 'gpt-4o-mini',
  keyPrefix: '…cdef',
  created: '2026-11-30T00:00:00Z',
  rotatedAt: null,
  lastUsedAt: null,
  disabled: false,
};

const models = {
  tools: [{ id: 'opencode', title: 'opencode', found: true, listsModels: true, models: ['a/b', 'c/d'], error: null }],
};

const me = { user: { id: 'u1', companyId: 'c1' } };

const wire = () => {
  mockApi.get.mockImplementation(async (path: string) => {
    if (path === '/api/ai/status') return status as never;
    if (path === '/api/ai/keys') return [storedKey] as never;
    if (path === '/api/ai/models') return models as never;
    if (path === '/api/auth/me') return me as never;
    return {} as never;
  });
};

describe('AI settings', () => {
  beforeEach(() => jest.resetAllMocks());

  it('shows the status, the stored keys and the models', async () => {
    wire();
    render(<AiSettings />);

    expect(await screen.findByText('Explanations on')).toBeInTheDocument();
    expect(screen.getByText('Encryption configured')).toBeInTheDocument();
    expect(screen.getByText('A tool is ready')).toBeInTheDocument();
    expect(screen.getByText('Team key')).toBeInTheDocument();
    expect(screen.getByText('opencode')).toBeInTheDocument();
    expect(screen.getByText(/2 models/)).toBeInTheDocument();
  });

  it('saves a company key against the signed-in company', async () => {
    wire();
    mockApi.post.mockResolvedValue({} as never);
    render(<AiSettings />);

    fireEvent.change(await screen.findByLabelText('Key'), { target: { value: 'sk-live-1234' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save key' }));

    await waitFor(() => expect(mockApi.post).toHaveBeenCalledWith('/api/ai/keys', expect.objectContaining({
      scope: 'company',
      scopeId: 'c1',
      provider: 'openai-compatible',
      secret: 'sk-live-1234',
    })));
    expect(mockApi.get).toHaveBeenCalledWith('/api/ai/keys');
  });

  it('switches a key off', async () => {
    wire();
    mockApi.delete.mockResolvedValue({} as never);
    render(<AiSettings />);

    fireEvent.click(await screen.findByRole('button', { name: 'Switch off' }));

    await waitFor(() => expect(mockApi.delete).toHaveBeenCalledWith('/api/ai/keys/k1'));
  });

  it('runs a test call and shows the answer', async () => {
    wire();
    mockApi.post.mockResolvedValue({ ok: true, text: 'ok', via: 'opencode' } as never);
    render(<AiSettings />);

    fireEvent.click(await screen.findByRole('button', { name: 'Test the AI' }));

    expect(await screen.findByRole('status')).toHaveTextContent('ok');
    expect(mockApi.post).toHaveBeenCalledWith('/api/ai/test', expect.objectContaining({ prompt: expect.any(String) }));
  });

  it('explains why a missing encryption key matters', async () => {
    mockApi.get.mockImplementation(async (path: string) => {
      if (path === '/api/ai/status') return { ...status, encryptionConfigured: false, encryptionSource: null } as never;
      if (path === '/api/ai/keys') return [] as never;
      if (path === '/api/ai/models') return { tools: [] } as never;
      if (path === '/api/auth/me') return me as never;
      return {} as never;
    });
    render(<AiSettings />);

    expect(await screen.findByText('Encryption key missing')).toBeInTheDocument();
    expect(screen.getByText(/No key is stored yet/)).toBeInTheDocument();
  });

  it('offers OpenCode Go as a preset and fills its address', async () => {
    wire();
    render(<AiSettings />);

    fireEvent.change(await screen.findByLabelText('Provider'), { target: { value: 'opencode-go' } });

    expect(screen.getByLabelText('Base URL')).toHaveValue('https://opencode.ai/inference/go/openai/v1');
  });

  it('loads the model list with the key being typed, so nobody has to remember names', async () => {
    wire();
    mockApi.post.mockResolvedValue({ ok: true, models: ['deepseek-v4.1-flash', 'gpt-6-luna'] } as never);
    render(<AiSettings />);

    fireEvent.change(await screen.findByLabelText('Provider'), { target: { value: 'opencode-go' } });
    await waitFor(() => expect(mockApi.post).toHaveBeenCalledWith('/api/ai/models/discover', {
      baseUrl: 'https://opencode.ai/inference/go/openai/v1',
      secret: null,
      provider: 'opencode-go',
    }));

    fireEvent.change(screen.getByLabelText('Key'), { target: { value: 'sk-live-1234' } });
    fireEvent.blur(screen.getByLabelText('Key'));

    await waitFor(() => expect(mockApi.post).toHaveBeenCalledWith('/api/ai/models/discover', {
      baseUrl: 'https://opencode.ai/inference/go/openai/v1',
      secret: 'sk-live-1234',
      provider: 'opencode-go',
    }));
    expect(await screen.findByText(/2 models found/)).toBeInTheDocument();
    expect(screen.getByLabelText('Model')).toHaveValue('deepseek-v4.1-flash');
  });

  it('fetches the list as soon as the key field is left, without another click', async () => {
    wire();
    mockApi.post.mockResolvedValue({ ok: true, models: ['deepseek-v4.1-flash'] } as never);
    render(<AiSettings />);

    fireEvent.change(await screen.findByLabelText('Provider'), { target: { value: 'opencode-go' } });
    fireEvent.change(screen.getByLabelText('Key'), { target: { value: 'sk-live-1234' } });
    fireEvent.blur(screen.getByLabelText('Key'));

    await waitFor(() => expect(mockApi.post).toHaveBeenCalledWith('/api/ai/models/discover', expect.objectContaining({
      baseUrl: 'https://opencode.ai/inference/go/openai/v1',
      secret: 'sk-live-1234',
      provider: 'opencode-go',
    })));
  });

  it('still shows the list when the provider rejects the key for listing, and says so', async () => {
    wire();
    mockApi.post.mockResolvedValue({
      ok: true,
      models: ['deepseek-v4.1-flash', 'gpt-6-luna'],
      warning: 'The provider rejected this key for the model list, so its public list was used.',
    } as never);
    render(<AiSettings />);

    fireEvent.change(await screen.findByLabelText('Provider'), { target: { value: 'opencode-go' } });

    expect(await screen.findByText(/rejected this key/i)).toBeInTheDocument();
    expect(screen.getByRole('option', { name: 'gpt-6-luna' })).toBeInTheDocument();
  });

  it('turns explanations on and off from the screen, not an environment variable', async () => {
    wire();
    mockApi.put.mockResolvedValue({ explain: false } as never);
    render(<AiSettings />);

    fireEvent.click(await screen.findByLabelText('Explain failed deployments'));

    await waitFor(() => expect(mockApi.put).toHaveBeenCalledWith('/api/ai/settings', { explain: false }));
  });

  it('creates the encryption key with one button when it is missing', async () => {
    mockApi.get.mockImplementation(async (path: string) => {
      if (path === '/api/ai/status') return { ...status, encryptionConfigured: false, encryptionSource: null } as never;
      if (path === '/api/ai/keys') return [] as never;
      if (path === '/api/ai/models') return { tools: [] } as never;
      if (path === '/api/auth/me') return me as never;
      return {} as never;
    });
    mockApi.post.mockResolvedValue({ configured: true, generated: true } as never);
    render(<AiSettings />);

    fireEvent.click(await screen.findByRole('button', { name: 'Create encryption key' }));

    await waitFor(() => expect(mockApi.post).toHaveBeenCalledWith('/api/ai/encryption/ensure', {}));
  });

  it('tests a saved key and reports how many models it can see', async () => {
    wire();
    mockApi.post.mockResolvedValue({ ok: true, models: 7, sample: 'deepseek-v4.1-flash' } as never);
    render(<AiSettings />);

    fireEvent.click(await screen.findByRole('button', { name: 'Test' }));

    await waitFor(() => expect(mockApi.post).toHaveBeenCalledWith('/api/ai/keys/k1/test', {}));
  });
});
