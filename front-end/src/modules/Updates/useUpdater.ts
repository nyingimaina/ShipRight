import { useCallback, useEffect, useRef, useState } from 'react';
import { api } from '@/shared/ApiService';

export interface UpdateAvailable {
  version: string;
  notes: string;
  size: number;
  sha256: string;
}

export type UpdatePhase = 'idle' | 'checking' | 'downloading' | 'ready' | 'installing';

export interface UpdateStatus {
  supported: boolean;
  currentVersion: string;
  phase: UpdatePhase;
  autoCheck: boolean;
  skippedVersion: string | null;
  available: UpdateAvailable | null;
  checkedAtUtc: string | null;
  downloaded: number;
  total: number;
  error: string | null;
  upToDate: boolean;
  blockers: string[];
}

const POLL_MS = 1000;
const REFRESH_MS = 5 * 60 * 1000;

function messageOf(error: unknown, fallback: string): string {
  const message = (error as { message?: string })?.message;
  return message && message.trim().length > 0 ? message : fallback;
}

/**
 * Self-update state for the Windows desktop app. The server owns the signed manifest, download and installer; this
 * hook only mirrors its status and sends the person's decisions. Nothing here installs or restarts on its own.
 */
export function useUpdater(enabled: boolean) {
  const [status, setStatus] = useState<UpdateStatus | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [laterFor, setLaterFor] = useState<string | null>(null);
  const mounted = useRef(true);

  useEffect(() => {
    mounted.current = true;
    return () => { mounted.current = false; };
  }, []);

  const refresh = useCallback(async () => {
    if (!enabled) return;
    try {
      const next = await api.get<UpdateStatus>('/api/update/status');
      if (mounted.current) setStatus(next);
    } catch {
      // Desktop-only endpoint: an older or cloud server simply has no update card.
    }
  }, [enabled]);

  useEffect(() => {
    if (!enabled) return;
    void refresh();
    const onFocus = () => { void refresh(); };
    window.addEventListener('focus', onFocus);
    const timer = window.setInterval(() => {
      if (document.visibilityState !== 'hidden') void refresh();
    }, REFRESH_MS);
    return () => {
      window.removeEventListener('focus', onFocus);
      window.clearInterval(timer);
    };
  }, [enabled, refresh]);

  const phase = status?.phase;
  useEffect(() => {
    if (!enabled || (phase !== 'checking' && phase !== 'downloading' && phase !== 'installing')) return;
    const timer = window.setInterval(() => { void refresh(); }, POLL_MS);
    return () => window.clearInterval(timer);
  }, [enabled, phase, refresh]);

  const checkNow = useCallback(async () => {
    if (!enabled) return;
    setError(null);
    try {
      setStatus(await api.post<UpdateStatus>('/api/update/check', {}));
    } catch (failure) {
      setError(messageOf(failure, 'Could not check for updates.'));
    }
  }, [enabled]);

  const save = useCallback(async (patch: { autoCheck?: boolean; skippedVersion?: string | null }) => {
    if (!enabled || !status) return;
    setError(null);
    try {
      setStatus(await api.put<UpdateStatus>('/api/update/settings', {
        autoCheck: status.autoCheck,
        skippedVersion: status.skippedVersion,
        ...patch,
      }));
    } catch (failure) {
      setError(messageOf(failure, 'Could not save the update setting.'));
    }
  }, [enabled, status]);

  const download = useCallback(async () => {
    if (!enabled) return;
    setError(null);
    try {
      setStatus(await api.post<UpdateStatus>('/api/update/download', {}));
    } catch (failure) {
      setError(messageOf(failure, 'Could not download the update.'));
    }
  }, [enabled]);

  const install = useCallback(async () => {
    if (!enabled) return false;
    setError(null);
    try {
      setStatus(await api.post<UpdateStatus>('/api/update/install', {}));
      return true;
    } catch (failure) {
      setError(messageOf(failure, 'Could not start the update.'));
      return false;
    }
  }, [enabled]);

  const skip = useCallback(async () => {
    if (status?.available) await save({ skippedVersion: status.available.version });
  }, [save, status]);

  const clearSkip = useCallback(async () => { await save({ skippedVersion: null }); }, [save]);
  const later = useCallback(() => {
    if (status?.available) setLaterFor(status.available.version);
  }, [status]);

  const available = status?.available ?? null;
  const visible = enabled && !!status?.supported && !!available && status.phase !== 'installing'
    && laterFor !== available.version && status.skippedVersion !== available.version;

  return { status, error, available, visible, refresh, checkNow, save, download, install, skip, clearSkip, later };
}
