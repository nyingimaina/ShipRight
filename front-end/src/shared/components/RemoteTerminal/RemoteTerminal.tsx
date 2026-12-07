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

type Status = 'connecting' | 'live' | 'reconnecting' | 'closed' | 'error';

/** How long the client waits for any frame before treating the socket as dead. */
const IDLE_LIMIT_MS = 70_000;
const HEARTBEAT_MS = 25_000;
/** First retry is immediate; the rest back off. Five attempts is enough to ride out a blip without spinning. */
const RETRY_DELAYS_MS = [0, 2_000, 5_000, 10_000, 20_000];

function token(name: string, fallback: string): string {
  if (typeof window === 'undefined') return fallback;
  const value = getComputedStyle(document.documentElement).getPropertyValue(name).trim();
  return value || fallback;
}

/**
 * A real SSH terminal: an xterm.js screen over one shell channel on the server. It behaves like ssh — prompts,
 * colours, curses, Tab completion, Ctrl-C — instead of running one command per request. Quick commands type into
 * that same shell, so what they leave behind (a directory, an env var) is still there for the next thing typed.
 *
 * The connection is kept alive with an SSH keepalive and a small ping; if it still drops, the terminal reconnects on
 * its own (immediately, then backing off), keeping the scrollback on screen.
 */
export default function RemoteTerminal({ projectId, serverId, serverLabel, startDir }: Props) {
  const path = shellPath(projectId, serverId);
  const presets = presetsFor(startDir);

  const hostRef = useRef<HTMLDivElement>(null);
  const termRef = useRef<Terminal | null>(null);
  const socketRef = useRef<WebSocket | null>(null);
  const attemptRef = useRef(0);
  const retryRef = useRef(0);
  const manualRef = useRef(false);
  const fatalRef = useRef(false);
  const lastSeenRef = useRef(Date.now());

  const [status, setStatus] = useState<Status>('connecting');
  const [retryIn, setRetryIn] = useState(0);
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

  // The wire. One socket per attempt; an unexpected drop reconnects with a short backoff.
  useEffect(() => {
    if (!path) return;
    manualRef.current = false;
    let cancelled = false;
    let retryTimer: ReturnType<typeof setTimeout> | undefined;
    let countdown: ReturnType<typeof setInterval> | undefined;

    const clearTimers = () => {
      if (retryTimer) clearTimeout(retryTimer);
      if (countdown) clearInterval(countdown);
      retryTimer = undefined;
      countdown = undefined;
    };

    const connect = () => {
      if (cancelled) return;
      clearTimers();
      setError(null);
      setRetryIn(0);
      setStatus('connecting');
      lastSeenRef.current = Date.now();

      const ws = new WebSocket(shellUrl(path, window.location.protocol, window.location.host));
      ws.binaryType = 'arraybuffer';
      socketRef.current = ws;

      ws.onopen = () => {
        if (cancelled) return;
        retryRef.current = 0;
        const term = termRef.current;
        if (term) sendControl(term.cols, term.rows);
        termRef.current?.focus();
      };
      ws.onmessage = (event) => {
        if (cancelled) return;
        lastSeenRef.current = Date.now();
        if (typeof event.data === 'string') {
          try {
            const message = JSON.parse(event.data);
            if (message.type === 'ready') setStatus('live');
            else if (message.type === 'error') {
              fatalRef.current = true;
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
        if (manualRef.current) { setStatus('closed'); return; }
        if (fatalRef.current) { setStatus('error'); return; }
        if (retryRef.current >= RETRY_DELAYS_MS.length) { setStatus('closed'); return; }

        const delay = RETRY_DELAYS_MS[retryRef.current];
        retryRef.current += 1;
        setStatus('reconnecting');
        setRetryIn(Math.ceil(delay / 1000));

        if (delay <= 0) { connect(); return; }

        let left = Math.ceil(delay / 1000);
        countdown = setInterval(() => {
          left -= 1;
          setRetryIn(Math.max(0, left));
          if (left <= 0 && countdown) { clearInterval(countdown); countdown = undefined; }
        }, 1000);
        retryTimer = setTimeout(() => { clearTimers(); connect(); }, delay);
      };
    };

    connect();
    return () => {
      cancelled = true;
      clearTimers();
      const ws = socketRef.current;
      if (ws) {
        manualRef.current = true;
        ws.close();
      }
      socketRef.current = null;
    };
  }, [path, attempt, sendControl]);

  // Liveness. A ping every 25s; if nothing at all arrives for 70s the socket is treated as dead and closed, which
  // hands it to the reconnect logic above. This catches half-open connections that never fire onclose.
  useEffect(() => {
    const timer = setInterval(() => {
      const ws = socketRef.current;
      if (ws?.readyState !== WebSocket.OPEN) return;
      if (Date.now() - lastSeenRef.current > IDLE_LIMIT_MS) { ws.close(); return; }
      ws.send(JSON.stringify({ type: 'ping' }));
    }, HEARTBEAT_MS);
    return () => clearInterval(timer);
  }, []);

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
    manualRef.current = false;
    fatalRef.current = false;
    retryRef.current = 0;
    attemptRef.current += 1;
    setAttempt(attemptRef.current);
  };

  const disconnect = () => {
    manualRef.current = true;
    socketRef.current?.close();
    setStatus('closed');
  };

  const statusText =
    status === 'connecting' ? 'Opening…'
      : status === 'live' ? 'Live'
        : status === 'reconnecting' ? `Reconnecting in ${retryIn}s…`
          : status === 'closed' ? 'Connection closed'
            : 'Not connected';

  return (
    <div className={styles.terminal}>
      <div className={styles.bar}>
        <span className={styles.target}>{serverLabel}</span>
        <span className={`${styles.status} ${styles[status]}`} role="status" aria-live="polite">{statusText}</span>
        <span className={styles.barActions}>
          {status === 'live' && (
            <button type="button" className={styles.action} onClick={disconnect}>Disconnect</button>
          )}
          {status !== 'live' && status !== 'reconnecting' && status !== 'connecting' && (
            <button type="button" className={styles.action} onClick={reconnect}>Reconnect</button>
          )}
          {status === 'reconnecting' && (
            <button type="button" className={styles.action} onClick={reconnect}>Reconnect now</button>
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

      <div className={styles.screenWrap}>
        <div ref={hostRef} className={styles.screen} data-status={status} />
        {(status === 'connecting' || status === 'reconnecting') && (
          <div className={styles.overlay} role="status" aria-live="polite">
            <span className={styles.spinner} aria-hidden="true" />
            <p className={styles.overlayTitle}>
              {status === 'connecting' ? `Opening a terminal on ${serverLabel}…` : 'Reconnecting…'}
            </p>
            <span className={styles.overlayHint}>
              {status === 'connecting'
                ? 'Signing in to the server. This usually takes a few seconds.'
                : `Trying again in ${retryIn}s. Your screen is kept.`}
            </span>
            {status === 'reconnecting' && (
              <button type="button" className={styles.overlayAction} onClick={reconnect}>Reconnect now</button>
            )}
          </div>
        )}
      </div>

      {error && <p className={styles.error} role="alert">{error}</p>}

      <p className={styles.hint}>
        Type directly in the terminal. It is a live shell on the server, so the prompt, colours and keys behave as
        they would in ssh. The session is kept alive while the page is open.
      </p>
    </div>
  );
}
