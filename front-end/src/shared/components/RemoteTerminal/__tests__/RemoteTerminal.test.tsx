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

beforeEach(() => {
  jest.clearAllMocks();
  FakeSocket.all = [];
  Object.defineProperty(navigator, 'clipboard', {
    configurable: true,
    value: { writeText: jest.fn().mockResolvedValue(undefined) },
  });
});

describe('RemoteTerminal', () => {
  it('opens the server socket or the project socket, upgraded from the page scheme', async () => {
    const { unmount } = render(<RemoteTerminal serverId="s1" serverLabel="u@h" />);
    await waitFor(() => expect(FakeSocket.last.url).toBe('ws://localhost/api/servers/s1/ssh/shell'));
    unmount();

    render(<RemoteTerminal projectId="p1" serverLabel="u@h" />);
    await waitFor(() => expect(FakeSocket.last.url).toBe('ws://localhost/api/projects/p1/ssh/shell'));
  });

  it('is a real screen: it reports live, sends its size, and writes binary output as it arrives', async () => {
    render(<RemoteTerminal serverId="s1" serverLabel="u@h" />);
    await waitFor(() => expect(FakeSocket.last).toBeDefined());

    act(() => FakeSocket.last.open());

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
    act(() => FakeSocket.last.open());

    fireEvent.click(screen.getByRole('button', { name: 'Images to deploy' }));

    expect(sentText().filter(t => !t.startsWith('{')).join('')).toBe("cd '/srv/app' && docker compose config --images\r");
  });

  it('says when the connection closed and offers a reconnect', async () => {
    render(<RemoteTerminal serverId="s1" serverLabel="u@h" />);
    await waitFor(() => expect(FakeSocket.last).toBeDefined());
    act(() => FakeSocket.last.open());

    act(() => FakeSocket.last.close());
    expect(screen.getByText('Connection closed')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Reconnect' }));
    await waitFor(() => expect(FakeSocket.all).toHaveLength(2));
    expect(FakeSocket.last.url).toBe('ws://localhost/api/servers/s1/ssh/shell');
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
