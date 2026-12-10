import { useEffect, useState } from 'react';
import { api } from '@/shared/ApiService';
import styles from './Projects.module.css';

export interface HealthSummary { lastDeployedAt?: string | null; lastBuild?: { status: string } | null }
export interface HealthBackup { lastBackupAt?: string | null }

const ago = (iso: string): string => {
  const minutes = Math.max(0, Math.round((Date.now() - new Date(iso).getTime()) / 60000));
  const [count, unit] = minutes < 60 ? [minutes, 'minute']
    : minutes < 1440 ? [Math.round(minutes / 60), 'hour'] : [Math.round(minutes / 1440), 'day'];
  return count === 0 ? 'just now' : `${count} ${unit}${count === 1 ? '' : 's'} ago`;
};

/** One plain sentence about an app. Only claims what is known; empty when nothing is. */
export function healthSentence(summary: HealthSummary | null, backup: HealthBackup | undefined): string {
  if (!summary || summary.lastDeployedAt === undefined) return '';
  const release = summary.lastBuild?.status.endsWith('Failed') ? 'Last release failed'
    : summary.lastDeployedAt ? `Released ${ago(summary.lastDeployedAt)}` : 'Not released yet';
  if (!backup) return release;
  return `${release} · ${backup.lastBackupAt ? `backed up ${ago(backup.lastBackupAt)}` : 'never backed up'}`;
}

export default function ProjectHealth({ projectId, backup }: { projectId: string; backup?: HealthBackup }) {
  const [summary, setSummary] = useState<HealthSummary | null>(null);

  useEffect(() => {
    let live = true;
    Promise.resolve(api.get<HealthSummary>(`/api/projects/${projectId}/summary`))
      .then(result => { if (live) setSummary(result ?? null); })
      .catch(() => undefined);
    return () => { live = false; };
  }, [projectId]);

  const sentence = healthSentence(summary, backup);
  if (!sentence) return null;
  return <p className={sentence.includes('failed') || sentence.includes('never') ? styles.attention : styles.health}>{sentence}</p>;
}
