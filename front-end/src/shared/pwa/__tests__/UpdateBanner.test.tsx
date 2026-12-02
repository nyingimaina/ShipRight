import { act, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import UpdateBanner from '../UpdateBanner';

const DISMISS_KEY = 'shipright.update.dismissed';

type Reply = { version: string } | Error;

function mockVersions(...replies: Reply[]) {
  const queue = [...replies];
  const fetchMock = jest.fn(async () => {
    const next = queue.length > 1 ? queue.shift()! : queue[0];
    if (next instanceof Error) throw next;
    return { ok: true, json: async () => next } as Response;
  });
  (global as any).fetch = fetchMock;
  return fetchMock;
}

async function checkForUpdate() {
  await act(async () => {
    document.dispatchEvent(new Event('visibilitychange'));
  });
}

describe('UpdateBanner', () => {
  const reload = jest.fn();

  beforeEach(() => {
    window.localStorage.clear();
    reload.mockClear();
  });

  afterEach(() => {
    jest.clearAllMocks();
  });

  const show = () => render(<UpdateBanner onReload={reload} />);

  it('stays quiet when the deployed version matches the running page', async () => {
    mockVersions({ version: '4.14.8' }, { version: '4.14.8' });

    show();
    await checkForUpdate();

    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  it('offers a reload once the deployed build is newer', async () => {
    mockVersions({ version: '4.14.8' }, { version: '4.14.9' });

    show();
    await checkForUpdate();

    const dialog = await screen.findByRole('dialog');
    expect(dialog).toHaveTextContent('4.14.9');
    expect(screen.getByRole('button', { name: /reload/i })).toBeInTheDocument();
  });

  it('reloads the page when the person accepts', async () => {
    mockVersions({ version: '4.14.8' }, { version: '4.14.9' });
    const user = userEvent.setup();

    show();
    await checkForUpdate();
    await user.click(await screen.findByRole('button', { name: /reload/i }));

    expect(reload).toHaveBeenCalledTimes(1);
  });

  it('remembers a dismissal for that version but still speaks up for the next one', async () => {
    mockVersions({ version: '4.14.8' }, { version: '4.14.9' }, { version: '4.14.9' }, { version: '4.15.0' });
    const user = userEvent.setup();

    show();
    await checkForUpdate();
    await user.click(await screen.findByRole('button', { name: /not now/i }));

    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(window.localStorage.getItem(DISMISS_KEY)).toBe('4.14.9');

    await checkForUpdate();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();

    await checkForUpdate();
    expect(await screen.findByRole('dialog')).toHaveTextContent('4.15.0');
  });

  it('says nothing when the version file cannot be read', async () => {
    mockVersions(new Error('offline'), new Error('offline'));

    show();
    await checkForUpdate();

    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  it('checks again when the tab becomes visible', async () => {
    const fetchMock = mockVersions({ version: '4.14.8' }, { version: '4.14.8' }, { version: '4.14.10' });

    show();
    await waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(1));

    await checkForUpdate();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();

    await checkForUpdate();
    expect(await screen.findByRole('dialog')).toHaveTextContent('4.14.10');
  });

  it('reacts when the service worker announces a takeover', async () => {
    mockVersions({ version: '4.14.8' }, { version: '4.14.9' });

    show();
    await waitFor(() => expect((global as any).fetch).toHaveBeenCalledTimes(1));

    await act(async () => {
      window.dispatchEvent(new MessageEvent('message', { data: { type: 'shipright:updated' } }));
    });

    expect(await screen.findByRole('dialog')).toHaveTextContent('4.14.9');
  });
});
