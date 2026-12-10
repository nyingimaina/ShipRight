import { useAuthStore } from '@/shared/auth';
import { useSystemStats } from './useSystemStats';
import { useHostSwap } from './useHostSwap';
import HostSwapMetric from './HostSwapMetric';
import styles from './AppHeader.module.css';

/** Global account and host strip, kept cheap enough to poll every few seconds. */
export default function AppHeader() {
  const user = useAuthStore((s) => s.user);
  const { stats } = useSystemStats();
  const { swap, refresh: refreshSwap } = useHostSwap();

  // Name what is running out, so the warning can be acted on.
  const problems = stats === null ? [] : [
    !stats.available && 'readings are unavailable',
    stats.diskUsedPercent >= 80 && `disk ${Math.round(stats.diskUsedPercent)}% full`,
    stats.ramUsedPercent >= 85 && `memory ${Math.round(stats.ramUsedPercent)}% used`,
    stats.processCpuPercent >= 80 && `ShipRight is using ${Math.round(stats.processCpuPercent)}% of the processor`,
  ].filter(Boolean);

  return (
    <header aria-label="Account and host status" className={styles.bar}>
      {user && (
        <div className={styles.identity}>
          <span className={styles.name}>{user.name ?? 'Signed in'}</span>
          <span className={styles.sub}>{user.companyName || '—'} · {user.role ?? '—'}</span>
        </div>
      )}
      {problems.length > 0 && (
        <span role="status" aria-label="Near capacity" className={styles.warn}>Near capacity: {problems.join(', ')}</span>
      )}
      <details className={styles.machine}>
        <summary>Server health</summary>
        <div className={styles.machinePanel}>
          <span className={styles.metric}>Disk {stats ? `${Math.round(stats.diskUsedPercent)}%` : '—'}</span>
          <span className={styles.metric}>RAM {stats ? `${Math.round(stats.ramUsedPercent)}%` : '—'}</span>
          <span className={`${styles.metric} ${styles.processMetric}`}>Process {stats ? `${Math.round(stats.processCpuPercent)}%` : '—'}</span>
          <span className={`${styles.metric} ${styles.processCount}`}>{stats ? `${stats.processCount} processes` : '—'}</span>
          <HostSwapMetric swap={swap} canCreate={user?.role === 'Admin'} onChanged={refreshSwap} />
        </div>
      </details>
    </header>
  );
}
