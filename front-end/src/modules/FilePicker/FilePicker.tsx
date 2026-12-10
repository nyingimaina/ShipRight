import { useEffect, useRef, useState } from 'react';
import {
  RiFolderLine, RiFileLine, RiArrowLeftLine,
  RiHomeLine, RiComputerLine, RiFileTextLine, RiDownloadLine,
  RiHardDriveLine, RiTerminalLine, RiLoader2Line, RiFolderAddLine, RiUpload2Line,
} from 'react-icons/ri';
import ZestButton from 'jattac.libs.web.zest-button';
import { api } from '@/shared/ApiService';
import { IFsListing, IFsShortcuts, ISshConfig } from '@/shared/types/IFs';
import styles from './Styles/FilePicker.module.css';
import moved from './FilePicker.moved.module.css';

interface Props {
  initialPath?: string;
  onSelect: (path: string) => void;
  dirsOnly?: boolean;
  label?: string;
  sshConfig?: ISshConfig;
  storageKey?: string;
}

const LOCAL_KEY = 'filePicker.lastLocalPath';
const remoteKey = (host: string) => `filePicker.lastRemotePath:${host}`;
const localKey = (storageKey?: string) => (storageKey ? `${LOCAL_KEY}:${storageKey}` : LOCAL_KEY);

const COMMON_ICONS: Record<string, React.ReactNode> = {
  Home:      <RiHomeLine />,
  Desktop:   <RiComputerLine />,
  Documents: <RiFileTextLine />,
  Downloads: <RiDownloadLine />,
};

function parseBreadcrumbs(path: string): { label: string; path: string }[] {
  if (!path) return [];

  if (path.startsWith('\\\\')) {
    // UNC: \\wsl.localhost\Ubuntu\home\...
    const parts = path.split('\\').filter(Boolean);
    return parts.map((part, i) => ({
      label: part,
      path: '\\\\' + parts.slice(0, i + 1).join('\\'),
    }));
  }

  if (/^[A-Za-z]:/.test(path)) {
    // Windows absolute: C:\Users\...
    const parts = path.split('\\').filter(Boolean);
    return parts.map((part, i) => ({
      label: part,
      path: i === 0 ? part + '\\' : parts.slice(0, i + 1).join('\\'),
    }));
  }

  // Unix (local or remote)
  const parts = path.split('/').filter(Boolean);
  return [
    { label: '/', path: '/' },
    ...parts.map((part, i) => ({
      label: part,
      path: '/' + parts.slice(0, i + 1).join('/'),
    })),
  ];
}

export default function FilePicker({ initialPath, onSelect, dirsOnly = false, label, sshConfig, storageKey }: Props) {
  const [listing, setListing] = useState<IFsListing | null>(null);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [selected, setSelected] = useState<string>(initialPath ?? '');
  const [shortcuts, setShortcuts] = useState<IFsShortcuts | null>(null);

  const navigate = (path: string) => {
    setLoading(true);
    setError(null);

    const fetchListing = sshConfig
      ? api.get<IFsListing>(`/api/fs/remote/list?${new URLSearchParams({
          host: sshConfig.host, user: sshConfig.user, keyPath: sshConfig.keyPath, path,
        })}`)
      : api.get<IFsListing>(`/api/fs/list?${new URLSearchParams({ path })}`);

    fetchListing
      .then(l => {
        setListing(l);
        if (!selected) setSelected(l.path);
        if (sshConfig) localStorage.setItem(remoteKey(sshConfig.host), l.path);
        else           localStorage.setItem(localKey(storageKey), l.path);
      })
      .catch(e => setError(e?.message ?? 'Failed to list directory'))
      .finally(() => setLoading(false));
  };

  useEffect(() => {
    const defaultPath = sshConfig
      ? (initialPath || localStorage.getItem(remoteKey(sshConfig.host)) || `/home/${sshConfig.user}`)
      : (initialPath ?? localStorage.getItem(localKey(storageKey)) ?? '');
    navigate(defaultPath);

    if (!sshConfig) {
      api.get<IFsShortcuts>('/api/fs/shortcuts').then(setShortcuts).catch(() => {});
    }
  }, []);

  // "New folder" (server browsing only): creates one folder in the directory being viewed, then opens it.
  const [newName, setNewName] = useState<string | null>(null);
  const [creating, setCreating] = useState(false);
  const [createError, setCreateError] = useState<string | null>(null);

  // Upload (the app's own filesystem only): the cloud app cannot see the person's computer, so a file has to be sent
  // to it before anything can open it. The uploaded file is selected straight away — that is why they came here.
  const uploadInput = useRef<HTMLInputElement | null>(null);
  const [uploading, setUploading] = useState(false);
  const [uploadError, setUploadError] = useState<string | null>(null);

  const uploadFile = async (file: File) => {
    const directory = listing?.path;
    if (!directory || uploading) return;
    setUploading(true);
    setUploadError(null);
    try {
      const form = new FormData();
      form.append('directory', directory);
      form.append('file', file);
      const { path } = await api.uploadForm<{ path: string }>('/api/fs/upload', form);
      setSelected(path);
      onSelect(path);
    } catch (e) {
      setUploadError((e as { message?: string })?.message ?? 'Could not upload that file.');
    } finally {
      setUploading(false);
    }
  };

  const createFolder = async () => {
    const name = (newName ?? '').trim();
    if (!sshConfig || !listing?.path || !name || creating) return;
    setCreating(true);
    setCreateError(null);
    try {
      const { path } = await api.post<{ path: string }>('/api/fs/remote/mkdir', {
        host: sshConfig.host, user: sshConfig.user, keyPath: sshConfig.keyPath, parent: listing.path, name,
      });
      setNewName(null);
      navigate(path);
    } catch (e) {
      setCreateError((e as { message?: string })?.message ?? 'Could not create the folder.');
    } finally {
      setCreating(false);
    }
  };

  const breadcrumbs = listing?.path ? parseBreadcrumbs(listing.path) : [];
  const entries = (listing?.entries ?? []).filter(e => dirsOnly ? e.isDirectory : true);
  const cur = listing?.path ?? '';

  const driveActive = (drivePath: string) => {
    const letter = drivePath.replace(/\\+$/, '').toUpperCase();
    return cur.toUpperCase().startsWith(letter);
  };

  const showSidebar = !sshConfig;

  return (
    <div>
      {label && <p className={moved.s1}>{label}</p>}
      <div className={styles.wrap}>
        <div className={styles.layout}>

          {/* Sidebar — local browsing only */}
          {showSidebar && (
            <div className={styles.sidebar}>
              {!!shortcuts?.commonFolders?.length && (
                <div className={styles.sidebarGroup}>
                  <div className={styles.sidebarLabel}>Quick Access</div>
                  {shortcuts.commonFolders.map(s => (
                    <button
                      key={s.path}
                      className={`${styles.sidebarItem} ${cur === s.path ? styles.sidebarItemActive : ''}`}
                      onClick={() => navigate(s.path)}
                      title={s.path}
                    >
                      <span className={styles.sidebarIcon}>{COMMON_ICONS[s.label] ?? <RiFolderLine />}</span>
                      <span className={styles.sidebarItemName}>{s.label}</span>
                    </button>
                  ))}
                </div>
              )}

              {!!shortcuts?.drives?.length && (
                <div className={styles.sidebarGroup}>
                  <div className={styles.sidebarLabel}>Drives</div>
                  {shortcuts.drives.map(s => (
                    <button
                      key={s.path}
                      className={`${styles.sidebarItem} ${driveActive(s.path) ? styles.sidebarItemActive : ''}`}
                      onClick={() => navigate(s.path)}
                      title={s.path}
                    >
                      <span className={styles.sidebarIcon}><RiHardDriveLine /></span>
                      <span className={styles.sidebarItemName}>{s.label}</span>
                    </button>
                  ))}
                </div>
              )}

              {!!shortcuts?.wsl?.length && (
                <div className={styles.sidebarGroup}>
                  <div className={styles.sidebarLabel}>WSL</div>
                  {shortcuts.wsl.map(s => (
                    <button
                      key={s.path}
                      className={`${styles.sidebarItem} ${cur.toLowerCase().startsWith(s.path.toLowerCase()) ? styles.sidebarItemActive : ''}`}
                      onClick={() => navigate(s.path)}
                      title={s.path}
                    >
                      <span className={styles.sidebarIcon}><RiTerminalLine /></span>
                      <span className={styles.sidebarItemName}>{s.label}</span>
                    </button>
                  ))}
                </div>
              )}
            </div>
          )}

          {/* Main panel */}
          <div className={styles.main}>
            {/* Breadcrumb */}
            <div className={styles.breadcrumb}>
              {breadcrumbs.map((crumb, i) => (
                <span key={crumb.path}>
                  {i > 0 && <span className={styles.crumbSep}>/</span>}
                  {i < breadcrumbs.length - 1
                    ? <button className={styles.crumbPart} onClick={() => navigate(crumb.path)}>{crumb.label}</button>
                    : <span className={styles.crumbCurrent}>{crumb.label}</span>
                  }
                </span>
              ))}
            </div>

            {!sshConfig && !dirsOnly && (
              <div className={styles.newFolderBar}>
                <button type="button" className={styles.newFolderBtn} disabled={uploading || loading || !listing?.path}
                  title="Upload a file into the folder you are viewing"
                  onClick={() => uploadInput.current?.click()}>
                  <RiUpload2Line /> {uploading ? 'Uploading…' : 'Upload'}
                </button>
                <input ref={uploadInput} type="file" aria-label="Upload a file" className={moved.s2}
                  onChange={e => {
                    const file = e.target.files?.[0];
                    e.currentTarget.value = '';
                    if (file) void uploadFile(file);
                  }} />
                {uploadError && <span className={styles.newFolderError}>{uploadError}</span>}
              </div>
            )}

            {sshConfig && (
              <div className={styles.newFolderBar}>
                {newName === null ? (
                  <button type="button" className={styles.newFolderBtn} disabled={loading || !listing?.path}
                    title="Make a new folder inside the folder you are viewing"
                    onClick={() => { setNewName(''); setCreateError(null); }}>
                    <RiFolderAddLine /> New folder
                  </button>
                ) : (
                  <>
                    <input className={styles.newFolderInput} aria-label="New folder name" autoFocus
                      value={newName} placeholder={`Name, created in ${listing?.path ?? ''}`} disabled={creating}
                      onChange={e => setNewName(e.target.value)}
                      onKeyDown={e => { if (e.key === 'Enter') createFolder(); if (e.key === 'Escape') setNewName(null); }} />
                    <button type="button" className={styles.newFolderBtn} onClick={createFolder}
                      disabled={!newName.trim() || creating}>Create</button>
                    <button type="button" className={styles.newFolderBtn} onClick={() => setNewName(null)} disabled={creating}>Cancel</button>
                  </>
                )}
                {createError && <span className={styles.newFolderError}>{createError}</span>}
              </div>
            )}

            {/* Entries */}
            <div className={styles.list}>
              {loading && <span className={styles.spinnerRow}><RiLoader2Line className={styles.spinnerIcon} /> Loading…</span>}
              {error && <div className={styles.error}>{error}</div>}

              {!loading && !error && listing?.parent && (
                <div className={`${styles.entry} ${styles.entryDir}`} onClick={() => navigate(listing.parent!)}>
                  <RiArrowLeftLine className={styles.entryIcon} />
                  <span className={styles.entryName}>..</span>
                </div>
              )}

              {!loading && !error && entries.length === 0 && (
                <div className={styles.empty}>Empty directory</div>
              )}

              {!loading && !error && entries.map(e => (
                <div
                  key={e.path}
                  className={`${styles.entry} ${e.isDirectory ? styles.entryDir : ''} ${!e.isDirectory && selected === e.path ? styles.entrySelected : ''}`}
                  onClick={() => {
                    if (e.isDirectory) navigate(e.path);
                    else setSelected(e.path);
                  }}
                >
                  {e.isDirectory
                    ? <RiFolderLine className={styles.entryIcon} />
                    : <RiFileLine className={styles.entryIcon} />
                  }
                  <span className={styles.entryName}>{e.name}</span>
                </div>
              ))}
            </div>

            {/* Footer */}
            <div className={styles.footer}>
              <span className={styles.selectedPath} title={dirsOnly ? listing?.path : (selected || listing?.path)}>
                {dirsOnly ? (listing?.path ?? '—') : (selected || listing?.path || '—')}
              </span>
              <ZestButton
                onClick={() => onSelect(dirsOnly ? (listing?.path ?? selected) : (selected || (listing?.path ?? '')))}
                zest={{ visualOptions: { variant: 'standard', size: 'sm' } }}>
                Select
              </ZestButton>
            </div>
          </div>

        </div>
      </div>
    </div>
  );
}
