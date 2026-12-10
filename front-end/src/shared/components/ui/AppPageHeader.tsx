import styles from './layout.module.css';

/** The top of a page: its name, one line saying what it is for, and at most one primary action. */
export default function AppPageHeader({ title, children, action }: {
  title: string; children?: React.ReactNode; action?: React.ReactNode;
}) {
  return (
    <header className={styles.pageHeader}>
      <div>
        <h1 className={styles.pageTitle}>{title}</h1>
        {children && <p className={styles.pageText}>{children}</p>}
      </div>
      {action}
    </header>
  );
}
