import ZestButton from 'jattac.libs.web.zest-button';
import { RiStackLine, RiDatabase2Line } from 'react-icons/ri';
import styles from './Styles/DirectDeploy.module.css';

export type ProjectOutcome = 'app' | 'database';

/** The one place a new project starts: an app that deploys, or a database that already runs somewhere. */
export default function StartChoice({ onPick }: { onPick: (outcome: ProjectOutcome) => void }) {
  return (
    <main className={styles.page}>
      <header className={styles.header}>
        <div>
          <p className={styles.eyebrow}>New project</p>
          <h1 className={styles.title}>What are you setting up?</h1>
          <p className={styles.lead}>Each choice creates a project with only the parts it needs. You can add more later.</p>
        </div>
      </header>

      <section className={styles.card}>
        <div className={styles.list2}>
          <button type="button" className={styles.pick} onClick={() => onPick('app')}>
            <span className={styles.pickName}><RiStackLine aria-hidden="true" /> Deploy an app</span>
            <span className={styles.muted}>
              Point ShipRight at a repository. It builds on your server and keeps the previous version for rollback.
            </span>
          </button>
          <button type="button" className={styles.pick} onClick={() => onPick('database')}>
            <span className={styles.pickName}><RiDatabase2Line aria-hidden="true" /> Database</span>
            <span className={styles.muted}>
              A database that already runs on one of your servers. ShipRight records it, backs it up and lets you query it.
            </span>
          </button>
        </div>
        <div className={styles.footer}>
          <ZestButton onClick={() => { window.location.href = '/projects/'; }} zest={{ buttonStyle: 'outline', semanticType: 'cancel' }}>
            Cancel
          </ZestButton>
        </div>
      </section>
    </main>
  );
}
