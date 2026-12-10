import { useEffect, useState } from 'react';
import { useRouter } from 'next/router';
import { visibleMenu } from './menu';
import styles from './Styles/CommandPalette.module.css';

interface Entry { label: string; terms: string; path: string }

interface Props { mode: string | null; isAdmin: boolean }

/** Ctrl+K (or the Search button): jump to any page or start a common task by typing what you want. */
export default function CommandPalette({ mode, isAdmin }: Props) {
  const router = useRouter();
  const [open, setOpen] = useState(false);
  const [query, setQuery] = useState('');

  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      if (event.key.toLowerCase() !== 'k' || !(event.ctrlKey || event.metaKey)) return;
      if (event.target instanceof Element && event.target.closest('.xterm')) return;
      event.preventDefault();
      setQuery('');
      setOpen(true);
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, []);

  // The menu is the single list of destinations; capture each one's path instead of navigating.
  const paths = new Map<() => void, string>();
  const capture = (path: string) => {
    const handle = () => undefined;
    paths.set(handle, path);
    return handle;
  };
  const pages: Entry[] = visibleMenu({ mode, isAdmin, go: capture })
    .flatMap(item => ('children' in item && item.children ? item.children : [item]))
    .map(item => ({
      label: String(item.label),
      terms: String(item.searchTerms ?? ''),
      path: paths.get((item as { onClick: () => void }).onClick) ?? '/',
    }));
  const entries: Entry[] = [
    { label: 'Add a server', terms: 'new server connect machine', path: '/servers' },
    { label: 'Put an app live', terms: 'new project deploy release', path: '/projects/new' },
    ...pages,
  ];

  const wanted = query.trim().toLowerCase();
  const matches = entries.filter(e => `${e.label} ${e.terms}`.toLowerCase().includes(wanted));

  const choose = (entry: Entry) => {
    setOpen(false);
    void router.push(entry.path);
  };

  return (
    <>
      <button type="button" className={styles.trigger} onClick={() => { setQuery(''); setOpen(true); }}>
        Search <kbd>Ctrl K</kbd>
      </button>
      {open && (
        <div className={styles.overlay} onClick={() => setOpen(false)}>
          <div className={styles.panel} role="dialog" aria-modal="true" aria-label="Search ShipRight"
            onClick={e => e.stopPropagation()}
            onKeyDown={e => { if (e.key === 'Escape') setOpen(false); }}>
            <input className={styles.input} autoFocus value={query} aria-label="What do you want to do?"
              placeholder="What do you want to do?"
              onChange={e => setQuery(e.target.value)}
              onKeyDown={e => { if (e.key === 'Enter' && matches[0]) choose(matches[0]); }} />
            {matches.length === 0 ? (
              <p className={styles.none}>Nothing matches. Try “server”, “backup” or “deploy”.</p>
            ) : (
              <ul className={styles.results}>
                {matches.map(entry => (
                  <li key={entry.label}>
                    <button type="button" className={styles.result} onClick={() => choose(entry)}>{entry.label}</button>
                  </li>
                ))}
              </ul>
            )}
          </div>
        </div>
      )}
    </>
  );
}
