import type { ReactNode } from 'react';
import styles from './ui.module.css';

export default function AppInlineAlert({ title, children, action }: {
  title: string;
  children: ReactNode;
  action?: { label: string; onClick: () => void };
}) {
  return (
    <div className={styles.alert} role="alert">
      <div>
        <strong className={styles.alertTitle}>{title}</strong>
        <span className={styles.alertText}>{children}</span>
      </div>
      {action && <button type="button" className={styles.button} onClick={action.onClick}>{action.label}</button>}
    </div>
  );
}
