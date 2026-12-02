import { useCallback, useEffect, useRef, useState } from 'react';
import { RiCloseLine, RiRefreshLine } from 'react-icons/ri';
import { isNewerVersion, readVersion } from './versionCheck';
import styles from './UpdateBanner.module.css';

const DISMISS_KEY = 'shipright.update.dismissed';
const RECHECK_MS = 15 * 60 * 1000;

/**
 * A deploy replaces the files a page is running from, so an open tab can end up asking for bundles that no longer
 * exist. This watches `/version.json` and offers a reload only when it can prove the server is ahead: a banner that
 * fires without proof would train people to ignore it.
 */
export default function UpdateBanner({ onReload }: { onReload?: () => void } = {}) {
  const [available, setAvailable] = useState<string | null>(null);
  const running = useRef<string | null>(null);
  const dismissed = useRef<string | null>(null);

  const readDeployed = useCallback(async (): Promise<string | null> => {
    try {
      const response = await fetch('/version.json', { cache: 'no-store' });
      if (!response.ok) return null;
      return readVersion(await response.json());
    } catch {
      return null;
    }
  }, []);

  const check = useCallback(async () => {
    const deployed = await readDeployed();
    if (!deployed) return;
    if (running.current === null) {
      running.current = deployed;
      return;
    }
    if (!isNewerVersion(deployed, running.current)) return;
    if (dismissed.current === deployed) return;
    setAvailable(deployed);
  }, [readDeployed]);

  useEffect(() => {
    let stored: string | null = null;
    try { stored = window.localStorage.getItem(DISMISS_KEY); } catch { /* preference only */ }
    dismissed.current = stored;
    void check();
  }, [check]);

  useEffect(() => {
    const whenVisible = () => {
      if (document.visibilityState !== 'hidden') void check();
    };
    const whenAnnounced = (event: MessageEvent) => {
      if (event.data?.type === 'shipright:updated') void check();
    };

    document.addEventListener('visibilitychange', whenVisible);
    window.addEventListener('focus', whenVisible);
    window.addEventListener('message', whenAnnounced);
    const timer = window.setInterval(whenVisible, RECHECK_MS);

    return () => {
      document.removeEventListener('visibilitychange', whenVisible);
      window.removeEventListener('focus', whenVisible);
      window.removeEventListener('message', whenAnnounced);
      window.clearInterval(timer);
    };
  }, [check]);

  if (!available) return null;

  const close = () => {
    dismissed.current = available;
    try { window.localStorage.setItem(DISMISS_KEY, available); } catch { /* preference only */ }
    setAvailable(null);
  };

  const reload = () => {
    if (onReload) onReload();
    else window.location.reload();
  };

  return (
    <aside className={styles.banner} role="dialog" aria-label="ShipRight update ready">
      <div className={styles.icon} aria-hidden="true"><RiRefreshLine size={18} /></div>
      <div className={styles.copy}>
        <span className={styles.title}>ShipRight {available} is ready</span>
        <span className={styles.text}>Reload to pick up the new version. Nothing you have saved is lost.</span>
      </div>
      <div className={styles.actions}>
        <button type="button" className={styles.reload} onClick={reload}>Reload</button>
        <button type="button" className={styles.later} onClick={close}>Not now</button>
      </div>
      <button type="button" className={styles.close} onClick={close} aria-label="Dismiss update notice">
        <RiCloseLine size={16} />
      </button>
    </aside>
  );
}
