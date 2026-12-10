import { useId } from 'react';
import styles from './layout.module.css';

interface ControlProps { id: string; className: string; 'aria-describedby'?: string }

/** A labelled input with an optional line of help, wired up for screen readers. */
export default function AppField({ label, hint, children }: {
  label: string; hint?: string; children: (props: ControlProps) => React.ReactNode;
}) {
  const id = useId();
  const hintId = `${id}-hint`;
  return (
    <div className={styles.field}>
      <label className={styles.label} htmlFor={id}>{label}</label>
      {children({ id, className: styles.control, 'aria-describedby': hint ? hintId : undefined })}
      {hint && <span id={hintId} className={styles.hint}>{hint}</span>}
    </div>
  );
}
