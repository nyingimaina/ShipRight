import { useCallback, useEffect, useRef, useState } from 'react';
import { Terminal } from '@xterm/xterm';
import { FitAddon } from '@xterm/addon-fit';
import { presetsFor } from './presets';
import { shellPath, shellUrl } from './shellUrl';
import styles from './RemoteTerminal.module.css';

interface Props {
  /** Run on a project's server. */
  projectId?: string;
  /** Run on a registered server. */
  serverId?: string;
  serverLabel: string;
  /** Compose folder on the server; enables folder-based quick commands and is where the shell opens. */
  startDir?: string;
}

type Status = 'connecting' | 'live' | 'closed' | 'error';

const STATUS_TEXT: Record<Status, string> = {
  connecting: 'Connecting…',
  live: 'Live',
  closed: 'Connection closed',
  error: 'Not connected',
};

function token(name: string, fallback: string): string {
  if (typeof window === 'undefined') return fallback;
  const value = getComputedStyle(document.documentElement).getPropertyValue(name).trim();
  return value || fallback;
}

/**
 * A real SSH terminal: an xterm.js screen over one shell channel on the server. It behaves like ssh — prompts,
 * colours, curses, Tab completion, Ctrl-C — instead of running one command per request. Quick commands type into
 * that same shell, so what they leave behind (a directory, an env var) is still there for the next thing typed.
 */
export default function RemoteTerminal({ projectId, serverId, serverLabel, startDir }: Props) {
  const path = shellPath(projectId, serverId);
  const presets = presetsFor(startDir);

  const hostRef = useRef<HTMLDivElement>(null);
  const termRef = useRef<Terminal | null>(null);
  const socketRef = useRef<WebSocket | null>(null);
  const attemptRef = useRef(0);

  const [status, setStatus] = useState<Status>('connecting');
  const [error, setError] = useState<string | null>(null);
  const [attempt, setAttempt] = useState(0);

  const sendControl = useCallback((cols: number, rows: number) => {
    const ws = socketRef.current;
    if (ws?.readyState === WebSocket.OPEN)
      ws.send(JSON.stringify({ type: 'resize', cols, rows }));
  }, []);

  // The screen. Created once; reconnects reuse it, so scrollback survives a network blip.
  useEffect(() => {
    const host = hostRef.current;
    if (!host) return;

    const term = new Terminal({
      cursorBlink: true,
      fontFamily: "'Cascadia Code', 'Fira Code', 'SF Mono', Consolas, monospace",
      fontSize: 13,
      lineHeight: 1.25,
      scrollback: 5000,
      theme: {
        background: token('--bg-input', '#0F1825'),
        foreground: token('--text-primary', '#F0F2F5'),
        cursor: token('--accent', '#C9A84C'),
        cursorAccent: token('--bg-input', '#0F1825'),
        selectionBackground: token('--accent-dim', 'rgba(201, 168, 76, 0.28)'),
      },
    });
    const fit = new FitAddon();
    term.loadAddon(fit);
    term.open(host);
    term.textarea?.setAttribute('aria-label', 'Terminal input');
    termRef.current = term;

    const resize = () => {
      try { fit.fit(); } catch { /* the pane may be hidden while it measures */ }
    };
    resize();

    const observer = typeof ResizeObserver !== 'undefined' ? new ResizeObserver(resize) : null;
    observer?.observe(host);

    const data = term.onData(text => {
      const ws = socketRef.current;
      if (ws?.readyState === WebSocket.OPEN) ws.send(new TextEncoder().encode(text));
    });
    const sized = term.onResize(({ cols, rows }) => sendControl(cols, rows));

    return () => {
      observer?.disconnect();
      data.dispose();
      sized.dispose();
      term.dispose();
      termRef.current = null;
    };
  }, [sendControl]);

  // The wire. One socket per attempt; the terminal itself is untouched.
  useEffect(() => {
    if (!path) return;
    let cancelled = false;
    setStatus('connecting');
    setError(null);

    const ws = new WebSocket(shellUrl(path, window.location.protocol, window.location.host));
    ws.binaryType = 'arraybuffer';
    socketRef.current = ws;

    ws.onopen = () => {
      if (cancelled) return;
      setStatus('live');
      const term = termRef.current;
      if (term) sendControl(term.cols, term.rows);
      termRef.current?.focus();
    };
    ws.onmessage = (event) => {
      if (cancelled) return;
      if (typeof event.data === 'string') {
        try {
          const message = JSON.parse(event.data);
          if (message.type === 'ready') setStatus('live');
          else if (message.type === 'error') {
            setError(message.message ?? 'The terminal could not start.');
            setStatus('error');
            termRef.current?.writeln(`\r\n\x1b[31m${message.message ?? 'The terminal could not start.'}\x1b[0m`);
          }
        } catch { /* ignore malformed control text */ }
        return;
      }
      termRef.current?.write(new Uint8Array(event.data as ArrayBuffer));
    };
    ws.onerror = () => { if (!cancelled) setStatus('error'); };
    ws.onclose = () => {
      if (cancelled) return;
      setStatus(current => current === 'error' ? 'error' : 'closed');
    };

    return () => {
      cancelled = true;
      ws.close();
      if (socketRef.current === ws) socketRef.current = null;
    };
  }, [path, attempt, sendControl]);

  const run = (command: string) => {
    const ws = socketRef.current;
    if (ws?.readyState !== WebSocket.OPEN) return;
    ws.send(new TextEncoder().encode(`${command}\r`));
    termRef.current?.focus();
  };

  const copyOutput = () => {
    const term = termRef.current;
    if (!term) return;
    term.selectAll();
    const text = term.getSelection();
    term.clearSelection();
    void navigator.clipboard?.writeText(text);
  };

  const downloadOutput = () => {
    const term = termRef.current;
    if (!term) return;
    const buffer = term.buffer.active;
    const lines: string[] = [];
    for (let i = 0; i < buffer.length; i++) lines.push(buffer.getLine(i)?.translateToString(true) ?? '');
    const url = URL.createObjectURL(new Blob([lines.join('\n')], { type: 'text/plain' }));
    const link = document.createElement('a');
    link.href = url;
    link.download = 'terminal-output.log';
    link.click();
    URL.revokeObjectURL(url);
  };

  const reconnect = () => {
    attemptRef.current += 1;
    setAttempt(attemptRef.current);
  };

  return (
    <div className={styles.terminal}>
      <div className={styles.bar}>
        <span className={styles.target}>{serverLabel}</span>
        <span className={`${styles.status} ${styles[status]}`}>{STATUS_TEXT[status]}</span>
        <span className={styles.barActions}>
          {status !== 'live' && (
            <button type="button" className={styles.action} onClick={reconnect}>Reconnect</button>
          )}
          <button type="button" className={styles.action} onClick={copyOutput}>Copy</button>
          <button type="button" className={styles.action} onClick={downloadOutput}>Download</button>
          <button type="button" className={styles.action} onClick={() => termRef.current?.clear()}>Clear</button>
        </span>
      </div>

      <div className={styles.presets} aria-label="Quick commands">
        <span className={styles.presetsLabel}>Quick commands</span>
        {presets.map(p => (
          <button key={p.label} type="button" className={styles.chip} title={`${p.hint}\n\n${p.resolved}`}
            onClick={() => run(p.resolved)} disabled={status !== 'live'}>
            {p.label}
          </button>
        ))}
      </div>

      <div ref={hostRef} className={styles.screen} data-status={status} />

      {error && <p className={styles.error} role="alert">{error}</p>}

      <p className={styles.hint}>
        Type directly in the terminal. It is a live shell on the server, so the prompt, colours and keys behave as
        they would in ssh.
      </p>
    </div>
  );
}
