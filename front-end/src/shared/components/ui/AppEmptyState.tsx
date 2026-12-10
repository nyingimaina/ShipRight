import type { ReactNode } from 'react';
import styles from './ui.module.css';

interface Props {
  title: string;
  /** What this thing is and why someone would want it, in plain words. */
  children: ReactNode;
  action?: { label: string; onClick: () => void };
}

export default function AppEmptyState({ title, children, action }: Props) {
  return (
    <section className={styles.empty}>
      <h2 className={styles.emptyTitle}>{title}</h2>
      <p className={styles.emptyText}>{children}</p>
      {action && (
        <button type="button" className={`${styles.button} ${styles.primary}`} onClick={action.onClick}>{action.label}</button>
      )}
    </section>
  );
}
