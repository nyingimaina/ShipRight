import { render, screen, fireEvent, waitFor, act } from '@testing-library/react';
import React from 'react';

jest.mock('@xterm/xterm', () => {
  class Terminal {
    static last: Terminal;
    cols = 100;
    rows = 30;
    written = '';
    selected = '';
    textarea = { setAttribute: jest.fn() };
    buffer = { active: { length: 0, getLine: () => null } };
    dataFn: ((data: string) => void) | null = null;
    resizeFn: ((size: { cols: number; rows: number }) => void) | null = null;

    constructor() { Terminal.last = this; }
    loadAddon() {}
    open() {}
    focus() {}
    write(data: string | Uint8Array) {
      this.written += typeof data === 'string' ? data : new TextDecoder().decode(data);
    }
    writeln(text: string) { this.written += text + '\n'; }
    onData(fn: (data: string) => void) { this.dataFn = fn; return { dispose() {} }; }
    onResize(fn: (size: { cols: number; rows: number }) => void) { this.resizeFn = fn; return { dispose() {} }; }
    selectAll() { this.selected = this.written; }
    getSelection() { return this.selected; }
    clearSelection() { this.selected = ''; }
    clear() { this.written = ''; }
    dispose() {}
  }
  return { Terminal };
});
jest.mock('@xterm/addon-fit', () => ({ FitAddon: class { fit() {} } }));

import RemoteTerminal from '../RemoteTerminal';
import { Terminal } from '@xterm/xterm';

class FakeSocket {
  static last: FakeSocket;
  static all: FakeSocket[] = [];
  static OPEN = 1;
  static CLOSED = 3;
  readyState = 0;
  binaryType = '';
  sent: (string | Uint8Array)[] = [];
  onopen: (() => void) | null = null;
  onmessage: ((event: { data: string | ArrayBuffer }) => void) | null = null;
  onclose: (() => void) | null = null;
  onerror: (() => void) | null = null;

  constructor(public url: string) { FakeSocket.last = this; FakeSocket.all.push(this); }
  send(data: string | Uint8Array) { this.sent.push(data); }
  close() { this.readyState = FakeSocket.CLOSED; this.onclose?.(); }
  open() { this.readyState = FakeSocket.OPEN; this.onopen?.(); }
  deliver(data: string | ArrayBuffer) { this.onmessage?.({ data }); }
}

(global as any).WebSocket = FakeSocket;

type FakeTerm = {
  written: string;
  selected: string;
  textarea: { setAttribute: jest.Mock };
  dataFn: ((data: string) => void) | null;
  resizeFn: ((size: { cols: number; rows: number }) => void) | null;
};
const term = () => (Terminal as unknown as { last: FakeTerm }).last;
const written = () => term().written;
const sentText = (socket = FakeSocket.last) =>
  socket.sent.map(item => typeof item === 'string' ? item : new TextDecoder().decode(item));

/** The server opens the shell, then says it is ready; only then is the terminal usable. */
const connect = (socket = FakeSocket.last) => {
  socket.open();
  socket.deliver(JSON.stringify({ type: 'ready' }));
};

beforeEach(() => {
  jest.clearAllMocks();
  FakeSocket.all = [];
  Object.defineProperty(navigator, 'clipboard', {
    configurable: true,
    value: { writeText: jest.fn().mockResolvedValue(undefined) },
  });
});

afterEach(() => jest.useRealTimers());

describe('RemoteTerminal', () => {
  it('opens the server socket or the project socket, upgraded from the page scheme', async () => {
    const { unmount } = render(<RemoteTerminal serverId="s1" serverLabel="u@h" />);
    await waitFor(() => expect(FakeSocket.last.url).toBe('ws://localhost/api/servers/s1/ssh/shell'));
    unmount();

    render(<RemoteTerminal projectId="p1" serverLabel="u@h" />);
    await waitFor(() => expect(FakeSocket.last.url).toBe('ws://localhost/api/projects/p1/ssh/shell'));
  });

  it('shows that a terminal is opening, then gets out of the way', async () => {
    render(<RemoteTerminal serverId="s1" serverLabel="u@h" />);
    await waitFor(() => expect(FakeSocket.last).toBeDefined());

    expect(screen.getByText(/Opening a terminal on u@h/)).toBeInTheDocument();
    expect(screen.getByText(/usually takes a few seconds/i)).toBeInTheDocument();

    act(() => FakeSocket.last.open());

    expect(screen.getByText(/Opening a terminal on u@h/)).toBeInTheDocument();

    act(() => FakeSocket.last.deliver(JSON.stringify({ type: 'ready' })));

    expect(screen.queryByText(/Opening a terminal on u@h/)).not.toBeInTheDocument();
  });

  it('is a real screen: it reports live, sends its size, and writes binary output as it arrives', async () => {
    render(<RemoteTerminal serverId="s1" serverLabel="u@h" />);
    await waitFor(() => expect(FakeSocket.last).toBeDefined());

    act(() => connect());

    expect(screen.getByText('Live')).toBeInTheDocument();
    expect(JSON.parse(sentText()[0])).toEqual({ type: 'resize', cols: 100, rows: 30 });

    act(() => FakeSocket.last.deliver(new TextEncoder().encode('total 0\r\n').buffer));
    expect(written()).toContain('total 0');
  });

  it('sends what is typed straight to the shell', async () => {
    render(<RemoteTerminal serverId="s1" serverLabel="u@h" />);
    await waitFor(() => expect(FakeSocket.last).toBeDefined());
    act(() => FakeSocket.last.open());

    act(() => term().dataFn?.('docker ps\r'));

    expect(sentText().filter(t => !t.startsWith('{')).join('')).toBe('docker ps\r');
  });

  it('sends a resize when the terminal is resized', async () => {
    render(<RemoteTerminal serverId="s1" serverLabel="u@h" />);
    await waitFor(() => expect(FakeSocket.last).toBeDefined());
    act(() => FakeSocket.last.open());

    act(() => term().resizeFn?.({ cols: 132, rows: 43 }));

    expect(JSON.parse(sentText()[sentText().length - 1])).toEqual({ type: 'resize', cols: 132, rows: 43 });
  });

  it('runs a quick command in the same shell, and offers it only once connected', async () => {
    render(<RemoteTerminal serverId="s1" serverLabel="u@h" startDir="/srv/app" />);
    await waitFor(() => expect(FakeSocket.last).toBeDefined());

    expect(screen.getByRole('button', { name: 'Images to deploy' })).toBeDisabled();
    act(() => connect());

    fireEvent.click(screen.getByRole('button', { name: 'Images to deploy' }));

    expect(sentText().filter(t => !t.startsWith('{')).join('')).toBe("cd '/srv/app' && docker compose config --images\r");
  });

  it('reconnects on its own after an unexpected drop, keeping the screen', async () => {
    render(<RemoteTerminal serverId="s1" serverLabel="u@h" />);
    await waitFor(() => expect(FakeSocket.last).toBeDefined());
    act(() => connect());
    act(() => FakeSocket.last.deliver(new TextEncoder().encode('kept\r\n').buffer));

    act(() => FakeSocket.last.close());

    expect(FakeSocket.all).toHaveLength(2);
    expect(screen.getByText(/Opening a terminal on u@h/)).toBeInTheDocument();
    expect(written()).toContain('kept');

    act(() => connect());
    expect(screen.getByText('Live')).toBeInTheDocument();
  });

  it('stays disconnected when the person asks it to', async () => {
    render(<RemoteTerminal serverId="s1" serverLabel="u@h" />);
    await waitFor(() => expect(FakeSocket.last).toBeDefined());
    act(() => connect());

    fireEvent.click(screen.getByRole('button', { name: 'Disconnect' }));

    expect(screen.getByText('Connection closed')).toBeInTheDocument();
    expect(FakeSocket.all).toHaveLength(1);
    expect(screen.getByRole('button', { name: 'Reconnect' })).toBeInTheDocument();
  });

  it('does not retry forever when the server says why it cannot start', async () => {
    render(<RemoteTerminal serverId="s1" serverLabel="u@h" />);
    await waitFor(() => expect(FakeSocket.last).toBeDefined());
    act(() => connect());

    act(() => FakeSocket.last.deliver(JSON.stringify({ type: 'error', message: 'No key for this server.' })));
    act(() => FakeSocket.last.close());

    expect(screen.getByRole('alert')).toHaveTextContent('No key for this server.');
    expect(FakeSocket.all).toHaveLength(1);
  });

  it('sends a heartbeat while idle, and reconnects if the link goes quiet', async () => {
    jest.useFakeTimers();
    render(<RemoteTerminal serverId="s1" serverLabel="u@h" />);
    act(() => FakeSocket.last.open());

    act(() => jest.advanceTimersByTime(25_000));
    expect(sentText().some(item => item.includes('"type":"ping"'))).toBe(true);

    act(() => jest.advanceTimersByTime(50_000));
    expect(FakeSocket.all).toHaveLength(2);

    jest.useRealTimers();
  });

  it('shows the reason the shell could not start', async () => {
    render(<RemoteTerminal serverId="s1" serverLabel="u@h" />);
    await waitFor(() => expect(FakeSocket.last).toBeDefined());
    act(() => FakeSocket.last.open());

    act(() => FakeSocket.last.deliver(JSON.stringify({ type: 'error', message: 'No key for this server.' })));

    expect(screen.getByRole('alert')).toHaveTextContent('No key for this server.');
    expect(written()).toContain('No key for this server.');
  });

  it('copies the whole screen', async () => {
    render(<RemoteTerminal serverId="s1" serverLabel="u@h" />);
    await waitFor(() => expect(FakeSocket.last).toBeDefined());
    act(() => FakeSocket.last.open());
    act(() => FakeSocket.last.deliver(new TextEncoder().encode('hello\r\n').buffer));

    fireEvent.click(screen.getByRole('button', { name: 'Copy' }));

    await waitFor(() => expect(navigator.clipboard.writeText).toHaveBeenCalledWith(expect.stringContaining('hello')));
  });

  it('labels the terminal input for assistive technology', async () => {
    render(<RemoteTerminal serverId="s1" serverLabel="u@h" />);
    await waitFor(() => expect(term()).toBeDefined());
    expect(term().textarea.setAttribute).toHaveBeenCalledWith('aria-label', 'Terminal input');
  });
});
