import type { ReactNode } from 'react';
import styles from './ui.module.css';

/** Keeps secondary actions one tap away, so each screen has a single primary action. */
export default function AppMoreMenu({ children, label = 'More' }: { children: ReactNode; label?: string }) {
  return (
    <details className={styles.more}>
      <summary>{label}</summary>
      <div className={styles.moreItems}>{children}</div>
    </details>
  );
}
