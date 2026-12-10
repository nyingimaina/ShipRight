import ZestTextbox from 'jattac.libs.web.zest-textbox';
import styles from '../Styles/ProjectSetupWizard.module.css';
import { ProjectType } from '@/shared/types/IProject';
import moved from './ProjectIdentityAtom.moved.module.css';

export interface IdentityState {
  name: string;
  timeZone: string;
  type: ProjectType;
  features: { docker: boolean; git: boolean; deploy: boolean; database: boolean };
}

interface Props {
  state: IdentityState;
  onChange: (patch: Partial<IdentityState>) => void;
  errors: Record<string, string>;
  showModeChoice: boolean;
}

const FEATURES: { key: keyof IdentityState['features']; label: string }[] = [
  { key: 'docker', label: 'Docker build & push — services, version files, build context' },
  { key: 'git', label: 'Git repositories — version control integration' },
  { key: 'deploy', label: 'Deploy server — SSH host, credentials, remote directory' },
  { key: 'database', label: 'Database — backup, restore, SQL queries' },
];

export default function ProjectIdentityAtom({ state, onChange, errors, showModeChoice }: Props) {
  const { type, features } = state;
  return (
    <>
      {showModeChoice && (
        <div className={moved.s1}>
          <button
            type="button"
            onClick={() => onChange({ type: 'Pipeline' })}
            style={{
              flex: 1, cursor: 'pointer', background: type === 'Pipeline'
                ? 'rgba(74,127,168,0.2)' : '#0D1625',
              border: type === 'Pipeline'
                ? '2px solid #4A7FA8' : '1px solid rgba(255,255,255,0.1)',
              borderRadius: 10, padding: '18px 16px', textAlign: 'left',
              transition: 'border-color .15s, background .15s',
            }}>
            <div className={moved.s2}>Pipeline</div>
            <div className={moved.s3}>
              Full guided wizard — detect source code, configure services, set up your server and database.
            </div>
          </button>
          <button
            type="button"
            onClick={() => onChange({ type: 'Freeform' })}
            style={{
              flex: 1, cursor: 'pointer', background: type === 'Freeform'
                ? 'rgba(74,127,168,0.2)' : '#0D1625',
              border: type === 'Freeform'
                ? '2px solid #4A7FA8' : '1px solid rgba(255,255,255,0.1)',
              borderRadius: 10, padding: '18px 16px', textAlign: 'left',
              transition: 'border-color .15s, background .15s',
            }}>
            <div className={moved.s2}>Freeform</div>
            <div className={moved.s3}>
              Pick only what you need — Docker build, Git repos, deployment server, database.
            </div>
          </button>
        </div>
      )}

      <div className={styles.section}>
        <span className={styles.sectionTitle}>Project</span>
        <div className={styles.fieldRow}>
          <label className={styles.fieldLabel}>Name <span className={moved.s4}>*</span></label>
          <ZestTextbox value={state.name} onChange={e => onChange({ name: e.target.value })}
            placeholder="e.g. SMS Gateway" zest={{ stretch: true }} />
          {errors['name'] && <p className={styles.errorText}>{errors['name']}</p>}
        </div>
        <div className={styles.fieldRow}>
          <label className={styles.fieldLabel}>Time Zone</label>
          <ZestTextbox value={state.timeZone} onChange={e => onChange({ timeZone: e.target.value })}
            placeholder="America/New_York" zest={{ stretch: true }} />
          <p className={moved.s5}>
            Defaults to this browser&apos;s timezone. Use an IANA timezone name.
          </p>
        </div>
      </div>

      {type === 'Freeform' && (
        <div className={moved.s6}>
          <div className={moved.s7}>Features</div>
          {FEATURES.map(f => (
            <label key={f.key} className={moved.s8}>
              <input type="checkbox" checked={features[f.key]}
                onChange={e => onChange({ features: { ...features, [f.key]: e.target.checked } })}
                className={moved.s9} />
              {f.label}
            </label>
          ))}
        </div>
      )}
    </>
  );
}
