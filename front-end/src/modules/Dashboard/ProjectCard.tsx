import Link from 'next/link';
import TimeAgo from 'timeago-react';
import ZestButton from 'jattac.libs.web.zest-button';
import styles from './Styles/ProjectCard.module.css';
import moved from './ProjectCard.moved.module.css';

interface CurrentVersion { serviceName: string; version: string | null; }
interface LastBuild { id: string; status: string; gitTag: string; startedAt: string; completedAt: string | null; }

export interface ProjectSummary {
  projectId: string;
  projectName: string;
  currentVersions: CurrentVersion[];
  lastBuild: LastBuild | null;
  lastDeployedAt: string | null;
  lastDeployedTag: string | null;
  buildSuccessRate: number;
  recentBuildCount: number;
  hasDatabase?: boolean;
  databaseName?: string;
}

interface Props {
  summary: ProjectSummary;
  onBuild: () => void;
  onPush?: () => void;
  onDeploy?: () => void;
}

function StatusBadge({ status }: { status: string }) {
  const cls = styles[`status${status}`] ?? '';
  return <span className={`${styles.statusBadge} ${cls}`}>{status}</span>;
}

const ACTIONABLE_STATUSES = ['ImageBuilt', 'PushSucceeded', 'BuildSucceeded', 'PushFailed'];

export default function ProjectCard({ summary, onBuild, onPush, onDeploy }: Props) {
  return (
    <div className={styles.card}>
      <div className={styles.cardHeader}>
        <Link href={`/projects/?detail=${summary.projectId}`} className={styles.projectName}>
          {summary.projectName}
        </Link>
        <div className={styles.buildBtn}>
          <ZestButton
            onClick={e => { e.preventDefault(); onBuild(); }}
            zest={{ visualOptions: { variant: 'standard', size: 'sm' } }}>
            Build
          </ZestButton>
        </div>
      </div>

      {/* Version chips + DB chip */}
      <div className={styles.chips}>
        {summary.currentVersions.map(v => (
          <span key={v.serviceName} className={`${styles.chip} ${v.version ? '' : styles.chipUnknown}`}>
            {v.serviceName} {v.version ? `v${v.version}` : '?'}
          </span>
        ))}
        {summary.hasDatabase && (
          <Link href={`/projects/?detail=${summary.projectId}`}
            className={styles.chipDb}>
            DB{summary.databaseName ? ` · ${summary.databaseName}` : ''}
          </Link>
        )}
      </div>

      {/* Success rate bar */}
      {summary.recentBuildCount > 0 && (
        <div>
          <div className={styles.successBar}>
            <div className={styles.successFill} style={{ width: `${summary.buildSuccessRate}%` }} />
          </div>
        </div>
      )}

      {/* Meta */}
      <div className={styles.meta}>
        {summary.lastBuild && (
          <div className={styles.metaRow}>
            <span className={styles.metaLabel}>Last build</span>
            <StatusBadge status={summary.lastBuild.status} />
            {summary.lastBuild.gitTag && (
              <span className={styles.tagMono}>{summary.lastBuild.gitTag}</span>
            )}
            <TimeAgo datetime={summary.lastBuild.startedAt} />
          </div>
        )}
        <div className={styles.metaRow}>
          <span className={styles.metaLabel}>Last deploy</span>
          {summary.lastDeployedAt
            ? <><TimeAgo datetime={summary.lastDeployedAt} />
                {summary.lastDeployedTag && <span className={styles.tagMono}>{summary.lastDeployedTag}</span>}
              </>
            : <span className={moved.s1}>Never deployed</span>
          }
        </div>
      </div>

      {/* Quick actions — shown when last build is in an actionable state */}
      {summary.lastBuild && ACTIONABLE_STATUSES.includes(summary.lastBuild.status) && (
        <div className={styles.quickActions}>
          {(summary.lastBuild.status === 'ImageBuilt') && onPush && (
            <ZestButton onClick={e => { e.preventDefault(); onPush(); }}
              zest={{ visualOptions: { variant: 'standard', size: 'sm' } }}>
              Push to Registry
            </ZestButton>
          )}
          {(summary.lastBuild.status === 'PushFailed') && onPush && (
            <ZestButton onClick={e => { e.preventDefault(); onPush(); }}
              zest={{ visualOptions: { variant: 'standard', size: 'sm' } }}>
              Retry Push
            </ZestButton>
          )}
          {(summary.lastBuild.status === 'PushSucceeded' || summary.lastBuild.status === 'BuildSucceeded') && onDeploy && (
            <ZestButton onClick={e => { e.preventDefault(); onDeploy(); }}
              zest={{ visualOptions: { variant: 'standard', size: 'sm' } }}>
              Deploy to Production
            </ZestButton>
          )}
        </div>
      )}
    </div>
  );
}
