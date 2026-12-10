import Head from 'next/head';
import { useEffect, useState, useCallback } from 'react';
import AppShell from '@/modules/AppShell/AppShell';
import { api } from '@/shared/ApiService';
import styles from './Styles/WatchBranch.module.css';
import moved from './Styles/watch-branch.moved.module.css';

interface WatchJob {
  scheduleId: string;
  jobName: string;
  projectId: string;
  branchName: string;
  interval: number;
  lastFiredAt: string | null;
  nextFireAt: string | null;
  totalFired: number;
}

interface SchedulesResponse { jobs: WatchJob[]; count: number; capturedAt: string; }

interface HistoryRecord {
  id: string;
  projectId: string;
  projectName: string;
  branchName: string;
  triggeredBuildId: string | null;
  status: string;
  triggeredAt: string;
  errorMessage: string | null;
}

interface HistoryResponse { records: HistoryRecord[]; count: number; }

interface SnapshotResponse {
  totalPending: number;
  totalProcessed: number;
  totalFailures: number;
  healthStatus: string;
  isDispatcherRunning: boolean;
  lastSuccessAt: string | null;
  lastFailureAt: string | null;
  capturedAt: string;
}

interface InflightResponse {
  inflight: { projectId: string; projectName: string; branchName: string; startedAt: string; elapsedMs: number; } | null;
}

function ago(dateStr: string): string {
  const ms = Date.now() - new Date(dateStr).getTime();
  const s = Math.floor(ms / 1000);
  if (s < 60) return `${s}s ago`;
  const m = Math.floor(s / 60);
  if (m < 60) return `${m}m ago`;
  const h = Math.floor(m / 60);
  return h < 24 ? `${h}h ago` : `${Math.floor(h / 24)}d ago`;
}

function fmtInterval(s: number): string {
  if (s < 60) return `${s}s`;
  return s < 3600 ? `${Math.floor(s / 60)}m` : `${Math.floor(s / 3600)}h`;
}

const th: React.CSSProperties = {
  textAlign: 'left', padding: '8px 12px',
  borderBottom: '1px solid rgba(255,255,255,0.08)',
  color: 'var(--text-secondary)', fontWeight: 500, fontSize: 12,
};
const td: React.CSSProperties = {
  padding: '8px 12px', borderBottom: '1px solid rgba(255,255,255,0.06)', fontSize: 13,
};

function StatusBadge({ s }: { s: string }) {
  const color = s === 'triggered' ? '#4CAF79' : s === 'failed' ? '#E05252' : '#C9A84C';
  return (
    <span style={{
      background: `${color}22`, color, borderRadius: 4,
      padding: '2px 8px', fontSize: 12, fontWeight: 500,
    }}>
      {s}
    </span>
  );
}

export default function WatchBranchPage() {
  const [schedules, setSchedules] = useState<WatchJob[]>([]);
  const [history, setHistory] = useState<HistoryRecord[]>([]);
  const [snapshot, setSnapshot] = useState<SnapshotResponse | null>(null);
  const [inflight, setInflight] = useState<InflightResponse['inflight']>(null);
  const [loading, setLoading] = useState(true);
  const [statusFilter, setStatusFilter] = useState('');

  const load = useCallback(async () => {
    try {
      const [sched, hist, snap, infl] = await Promise.all([
        api.get<SchedulesResponse>('/api/watch-branch/schedules').catch(() => ({ jobs: [], count: 0, capturedAt: '' })),
        api.get<HistoryResponse>('/api/watch-branch/history?limit=50').catch(() => ({ records: [], count: 0 })),
        api.get<SnapshotResponse>('/api/watch-branch/snapshot').catch(() => null),
        api.get<InflightResponse>('/api/watch-branch/inflight').catch(() => ({ inflight: null })),
      ]);
      setSchedules(sched.jobs);
      setHistory(hist.records);
      setSnapshot(snap);
      setInflight(infl.inflight);
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => { load(); const t = setInterval(load, 30_000); return () => clearInterval(t); }, [load]);

  const filteredHistory = statusFilter ? history.filter(r => r.status === statusFilter) : history;

  const triggeredCount = history.filter(r => r.status === 'triggered').length;
  const failedCount    = history.filter(r => r.status === 'failed').length;

  return (
    <>
      <Head><title>Watch Branch — ShipRight</title></Head>
      <AppShell>
        <div className={styles.page}>
          <div className={styles.header}>
            <h1 className={styles.title}>Watch Branch</h1>
            <p className={styles.subtitle}>
              Automatic build triggers on remote branch SHA changes.
            </p>
          </div>

          {inflight && (
            <div className={styles.inflightBanner}>
              <span className={styles.inflightDot} />
              Polling <strong>{inflight.branchName}</strong> for <strong>{inflight.projectName}</strong>
              &nbsp;— {Math.round(inflight.elapsedMs / 1000)}s elapsed
            </div>
          )}

          {/* Stat cards */}
          <div className={styles.statCards}>
            <div className={styles.statCard}>
              <span className={styles.statValue}>{schedules.length}</span>
              <span className={styles.statLabel}>Active watches</span>
            </div>
            <div className={styles.statCard}>
              <span className={styles.statValue}>{triggeredCount}</span>
              <span className={styles.statLabel}>Builds triggered</span>
            </div>
            <div className={styles.statCard}>
              <span className={styles.statValue}>{failedCount}</span>
              <span className={styles.statLabel}>Failures</span>
            </div>
            {snapshot && (
              <div className={styles.statCard}>
                <span className={styles.statValue} style={{ color: snapshot.healthStatus === 'Healthy' ? '#4CAF79' : '#E05252' }}>
                  {snapshot.healthStatus}
                </span>
                <span className={styles.statLabel}>Dispatcher</span>
              </div>
            )}
          </div>

          {/* Schedules */}
          {schedules.length > 0 && (
            <section className={styles.section}>
              <h2 className={styles.sectionTitle}>Active Schedules</h2>
              <div className={styles.tableWrapper}>
                <table className={[styles.table, moved.s1].filter(Boolean).join(' ')}>
                  <thead>
                    <tr>
                      <th className={moved.s2}>Job</th>
                      <th className={moved.s2}>Interval</th>
                      <th className={moved.s2}>Last polled</th>
                      <th className={moved.s2}>Next poll</th>
                      <th className={moved.s2}>Total fired</th>
                    </tr>
                  </thead>
                  <tbody>
                    {schedules.map(j => (
                      <tr key={j.scheduleId}>
                        <td className={moved.s3}>{j.jobName.replace('WatchBranch-', '')}</td>
                        <td className={moved.s3}>{fmtInterval(j.interval)}</td>
                        <td className={moved.s3}>{j.lastFiredAt ? ago(j.lastFiredAt) : '—'}</td>
                        <td className={moved.s3}>{j.nextFireAt ? ago(j.nextFireAt) : '—'}</td>
                        <td className={moved.s3}>{j.totalFired}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </section>
          )}

          {/* History */}
          <section className={styles.section}>
            <div className={styles.sectionHeader}>
              <h2 className={styles.sectionTitle}>Run History</h2>
              <select
                value={statusFilter}
                onChange={e => setStatusFilter(e.target.value)}
                className={moved.s4}
              >
                <option value="">All</option>
                <option value="triggered">Triggered</option>
                <option value="skipped">Skipped</option>
                <option value="failed">Failed</option>
              </select>
            </div>
            {loading && <p className={styles.emptyText}>Loading...</p>}
            {!loading && filteredHistory.length === 0 && (
              <p className={styles.emptyText}>
                No watch runs recorded yet.
                {schedules.length === 0 && ' Enable branch watching in project config to get started.'}
              </p>
            )}
            {filteredHistory.length > 0 && (
              <div className={styles.tableWrapper}>
                <table className={[styles.table, moved.s1].filter(Boolean).join(' ')}>
                  <thead>
                    <tr>
                      <th className={moved.s2}>Project / Branch</th>
                      <th className={moved.s2}>Status</th>
                      <th className={moved.s2}>Build</th>
                      <th className={moved.s2}>When</th>
                    </tr>
                  </thead>
                  <tbody>
                    {filteredHistory.map(r => (
                      <tr key={r.id}>
                        <td className={moved.s3}>{r.projectName} / <code>{r.branchName}</code></td>
                        <td className={moved.s3}><StatusBadge s={r.status} /></td>
                        <td className={moved.s3}>{r.triggeredBuildId
                          ? <code className={moved.s5}>{r.triggeredBuildId.slice(0, 8)}</code>
                          : '—'}
                        </td>
                        <td className={moved.s3}>{ago(r.triggeredAt)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </section>
        </div>
      </AppShell>
    </>
  );
}
