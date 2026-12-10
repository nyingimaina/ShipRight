import { createContext, useCallback, useContext, useEffect, useRef, useState, type ReactNode } from 'react';
import styles from './ui.module.css';

export interface ConfirmRequest {
  title: string;
  /** The consequences: what changes, what it costs, and how to undo it. */
  points: string[];
  confirmLabel: string;
  danger?: boolean;
}

type Confirm = (request: ConfirmRequest) => Promise<boolean>;

// Without a provider (isolated rendering) the browser's own dialog still asks, so nothing runs unconfirmed.
const native: Confirm = async (r) => window.confirm([r.title, ...r.points].join('\n\n'));

const ConfirmContext = createContext<Confirm>(native);

export const useConfirm = () => useContext(ConfirmContext);

export function ConfirmProvider({ children }: { children: ReactNode }) {
  const [pending, setPending] = useState<{ request: ConfirmRequest; resolve: (yes: boolean) => void } | null>(null);
  const cancel = useRef<HTMLButtonElement>(null);
  const confirm = useCallback<Confirm>(
    (request) => new Promise<boolean>((resolve) => setPending({ request, resolve })), []);

  useEffect(() => {
    if (!pending) return;
    const before = document.activeElement as HTMLElement | null;
    cancel.current?.focus();
    return () => before?.focus?.();
  }, [pending]);

  const answer = (yes: boolean) => { pending?.resolve(yes); setPending(null); };

  return (
    <ConfirmContext.Provider value={confirm}>
      {children}
      {pending && (
        <div className={styles.overlay} onClick={() => answer(false)}>
          <div className={styles.dialog} role="dialog" aria-modal="true" aria-label={pending.request.title}
            onClick={(e) => e.stopPropagation()}
            onKeyDown={(e) => { if (e.key === 'Escape') answer(false); }}>
            <h2 className={styles.title}>{pending.request.title}</h2>
            <ul className={styles.points}>{pending.request.points.map((p) => <li key={p}>{p}</li>)}</ul>
            <div className={styles.actions}>
              <button ref={cancel} type="button" className={styles.button} onClick={() => answer(false)}>Cancel</button>
              <button type="button" className={`${styles.button} ${pending.request.danger ? styles.danger : styles.primary}`}
                onClick={() => answer(true)}>{pending.request.confirmLabel}</button>
            </div>
          </div>
        </div>
      )}
    </ConfirmContext.Provider>
  );
}
