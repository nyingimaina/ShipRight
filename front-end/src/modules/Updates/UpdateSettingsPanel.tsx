import ZestButton from 'jattac.libs.web.zest-button';
import { useUpdater } from './useUpdater';
import styles from './Updates.module.css';

/** Settings block for the desktop app's self-update: version, automatic checks, Check now and skipped version. */
export default function UpdateSettingsPanel({ enabled = true }: { enabled?: boolean }) {
  const { status, error, checkNow, save, clearSkip } = useUpdater(enabled);
  if (!status?.supported) return null;

  const checking = status.phase === 'checking';
  const downloading = status.phase === 'downloading';
  const line = error ? ''
    : checking ? 'Checking for updates.'
    : status.available ? `Version ${status.available.version} is available.`
    : status.upToDate ? 'You are up to date.'
    : status.checkedAtUtc ? 'Checked.' : '';

  return (
    <section className={styles.panel} aria-label="ShipRight updates">
      <div className={styles.panelHead}>
        <div>
          <h2>ShipRight updates</h2>
          <p className={styles.panelSub}>Installed version {status.currentVersion}.</p>
        </div>
        <ZestButton
          onClick={() => void checkNow()}
          disabled={checking || downloading}
          zest={{ buttonStyle: 'outline', semanticType: 'refresh', visualOptions: { size: 'sm' } }}
        >
          {checking ? 'Checking…' : 'Check now'}
        </ZestButton>
      </div>

      <div className={styles.panelRow}>
        <label>
          <input
            type="checkbox"
            checked={status.autoCheck}
            onChange={e => void save({ autoCheck: e.target.checked })}
          />
          Check for updates automatically
        </label>
      </div>

      {line && (
        <p className={`${styles.panelNote} ${status.available ? styles.available : ''}`} role="status">{line}</p>
      )}
      {error && <p className={styles.panelError} role="alert">{error}</p>}

      {status.skippedVersion && (
        <p className={styles.panelNote}>
          Version {status.skippedVersion} is skipped.{' '}
          <button type="button" className={styles.link} onClick={() => void clearSkip()}>Show it again</button>
        </p>
      )}
    </section>
  );
}
