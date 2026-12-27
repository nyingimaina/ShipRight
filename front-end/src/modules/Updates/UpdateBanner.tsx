import { useCallback, useEffect, useRef, useState } from 'react';
import { RiCloseLine, RiDownloadCloud2Line } from 'react-icons/ri';
import { useUpdater } from './useUpdater';
import styles from './Updates.module.css';

const mb = (bytes: number) => `${(bytes / 1024 / 1024).toFixed(1)} MB`;

/**
 * Desktop self-update notice and dialog. It never restarts or installs on its own: the person presses Update now,
 * sees the notes, size and anything that must finish first, and presses Update and restart.
 */
export default function UpdateBanner({ enabled }: { enabled: boolean }) {
  const { status, error, available, visible, download, install, skip, later } = useUpdater(enabled);
  const [open, setOpen] = useState(false);
  const [pending, setPending] = useState(false);
  const installStarted = useRef(false);

  useEffect(() => {
    if (!open) {
      installStarted.current = false;
      setPending(false);
    }
  }, [open]);

  useEffect(() => {
    if (pending && error) setPending(false);
  }, [pending, error]);

  const runInstall = useCallback(async () => {
    if (installStarted.current) return;
    installStarted.current = true;
    setPending(false);
    const started = await install();
    if (!started) installStarted.current = false;
  }, [install]);

  useEffect(() => {
    if (open && pending && status?.phase === 'ready') void runInstall();
  }, [open, pending, status?.phase, runInstall]);

  const begin = async () => {
    if (!status) return;
    setOpen(true);
    if (status.phase === 'ready') {
      await runInstall();
      return;
    }
    setPending(true);
    await download();
  };

  if (!visible && !open) return null;
  if (!status || !available) return null;

  const phase = status.phase;
  const downloading = phase === 'downloading';
  const installing = phase === 'installing';
  const percent = status.total > 0 ? Math.min(100, Math.round((status.downloaded / status.total) * 100)) : 0;
  const blockers = status.blockers ?? [];

  return (
    <>
      {visible && (
        <aside className={styles.banner} role="region" aria-label="ShipRight update available">
          <div className={styles.icon} aria-hidden="true"><RiDownloadCloud2Line size={18} /></div>
          <div className={styles.copy}>
            <span className={styles.title}>ShipRight {available.version} is available</span>
            <span className={styles.text}>
              Download and install the new version. ShipRight closes and opens again when it is done.
            </span>
            <div className={styles.actions}>
              <button type="button" className={styles.primary} onClick={() => setOpen(true)}>Update now</button>
              <button type="button" className={styles.secondary} onClick={later}>Later</button>
              <button type="button" className={styles.link} onClick={() => void skip()}>Skip this version</button>
            </div>
          </div>
          <button type="button" className={styles.close} onClick={later} aria-label="Dismiss update notice">
            <RiCloseLine size={16} />
          </button>
        </aside>
      )}

      {open && (
        <div className={styles.overlay}>
          <div className={styles.dialog} role="dialog" aria-modal="true" aria-label="Update ShipRight">
            <h2>Update to {available.version}</h2>
            <p className={styles.dialogMeta}>
              Installed version {status.currentVersion}. Download size {mb(available.size)}. The update is checked
              against a signed checksum before it runs.
            </p>
            {available.notes
              ? <pre className={styles.notes}>{available.notes}</pre>
              : <p className={styles.statusLine}>This version has no release notes.</p>}

            {blockers.length > 0 && !installing && (
              <div className={styles.blockers} role="alert">
                <strong>Finish or cancel these first</strong>
                <ul>{blockers.map(blocker => <li key={blocker}>{blocker}</li>)}</ul>
              </div>
            )}

            {downloading && (
              <div className={styles.progress}>
                <progress max={Math.max(1, status.total)} value={status.downloaded} aria-label="Downloading update" />
                <span>{percent}% · {mb(status.downloaded)} of {mb(status.total)}</span>
              </div>
            )}

            {installing && (
              <p className={styles.statusLine} role="status">Installing. ShipRight will close and open again in a moment.</p>
            )}

            {error && <p className={styles.error} role="alert">{error}</p>}

            <div className={styles.dialogActions}>
              {!installing && (
                <>
                  <button type="button" className={styles.secondary} onClick={() => setOpen(false)}>Cancel</button>
                  <button
                    type="button"
                    className={styles.primary}
                    onClick={() => void begin()}
                    disabled={downloading || pending || blockers.length > 0}
                  >
                    Update and restart
                  </button>
                </>
              )}
            </div>
          </div>
        </div>
      )}
    </>
  );
}
