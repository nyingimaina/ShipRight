import { useCallback, useEffect, useState } from 'react';
import { useRouter } from 'next/router';
import { api } from '@/shared/ApiService';
import AppInlineAlert from '@/shared/components/ui/AppInlineAlert';
import styles from './HomeChecklist.module.css';

interface Progress { server: boolean; live: boolean; backups: boolean; firstProjectId?: string }

const list = <T,>(value: unknown): T[] => (Array.isArray(value) ? (value as T[]) : []);

async function readProgress(): Promise<Progress> {
  const [servers, projects, coverage] = await Promise.all([
    api.get<unknown>('/api/servers'),
    api.get<unknown>('/api/projects'),
    api.get<{ projects?: { scheduleId?: string | null; backupCount?: number }[] } | null>('/api/backups/coverage'),
  ]);
  const apps = list<{ id: string }>(projects);
  const summaries = await Promise.all(apps.map(p =>
    api.get<{ lastDeployedAt?: string | null } | null>(`/api/projects/${p.id}/summary`).catch(() => null)));
  return {
    server: list(servers).length > 0,
    live: summaries.some(s => !!s?.lastDeployedAt),
    backups: list<{ scheduleId?: string | null; backupCount?: number }>(coverage?.projects)
      .some(p => !!p.scheduleId || (p.backupCount ?? 0) > 0),
    firstProjectId: apps[0]?.id,
  };
}

/** The first screen: what is left to set up, and the one next thing to do. */
export default function HomeChecklist() {
  const router = useRouter();
  const [progress, setProgress] = useState<Progress | null>(null);
  const [failed, setFailed] = useState(false);

  const load = useCallback(() => {
    setFailed(false);
    readProgress().then(setProgress).catch(() => setFailed(true));
  }, []);
  useEffect(load, [load]);

  if (failed) {
    return (
      <div className={styles.home}>
        <AppInlineAlert title="We couldn’t check your setup" action={{ label: 'Try again', onClick: load }}>
          ShipRight did not answer. Check that it is still running.
        </AppInlineAlert>
      </div>
    );
  }
  if (!progress) return <div className={styles.home}><p className={styles.sub}>Checking your setup…</p></div>;

  const steps = [
    {
      done: progress.server, title: 'Add a server', action: 'Add a server', path: '/servers',
      text: 'The computer your app will run on. ShipRight tests the connection as part of adding it.',
    },
    {
      done: progress.live, title: 'Put an app live', action: 'Put an app live',
      path: progress.firstProjectId ? `/projects/?detail=${progress.firstProjectId}` : '/projects/new',
      text: 'Point ShipRight at your code and it builds it and starts it on your server.',
    },
    {
      done: progress.backups, title: 'Turn on backups', action: 'Turn on backups', path: '/backups',
      text: 'Keep copies of your database so a mistake can be undone.',
    },
  ];
  const done = steps.filter(s => s.done).length;
  const next = steps.find(s => !s.done);

  return (
    <div className={styles.home}>
      <h1 className={styles.heading}>{next ? 'Let’s get your app online' : 'You’re set up'}</h1>
      <p className={styles.sub}>
        {next ? `${done} of ${steps.length} done` : 'Your app is live and backed up. Check on it from Projects.'}
      </p>
      <ol className={styles.steps}>
        {steps.map((step, index) => (
          <li key={step.title} className={styles.step} data-done={step.done}>
            <span className={styles.mark} aria-hidden="true">{step.done ? '✓' : index + 1}</span>
            <div className={styles.body}>
              <h2 className={styles.title}>{step.title}</h2>
              <p className={styles.text}>{step.done ? 'Done' : step.text}</p>
            </div>
            {step === next && (
              <button type="button" className={styles.action} onClick={() => void router.push(step.path)}>
                {step.action}
              </button>
            )}
          </li>
        ))}
      </ol>
    </div>
  );
}
