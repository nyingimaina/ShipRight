/** Pure helpers for the "a new build is live" check. Kept apart from React so the rules are testable on their own. */

const VERSION_PATTERN = /^\d+(?:\.\d+)*$/;

/** Reads `{ "version": "4.14.9" }` from an untrusted payload. Anything else is "unknown", never an update. */
export function readVersion(payload: unknown): string | null {
  if (typeof payload !== 'object' || payload === null) return null;
  const value = (payload as { version?: unknown }).version;
  if (typeof value !== 'string') return null;
  const trimmed = value.trim();
  return VERSION_PATTERN.test(trimmed) ? trimmed : null;
}

/** Splits a dotted version into numbers, or null when it is not a dotted number sequence. */
export function versionParts(version: string): number[] | null {
  if (!VERSION_PATTERN.test(version)) return null;
  return version.split('.').map((part) => Number(part));
}

/**
 * True only when the deployed version is provably newer than the one the page loaded with. A missing, equal or older
 * version never prompts: a banner that cannot be trusted is worse than no banner.
 */
export function isNewerVersion(deployed: string | null, current: string | null): boolean {
  if (!deployed || !current) return false;
  const a = versionParts(deployed);
  const b = versionParts(current);
  if (!a || !b) return false;
  const length = Math.max(a.length, b.length);
  for (let i = 0; i < length; i += 1) {
    const left = a[i] ?? 0;
    const right = b[i] ?? 0;
    if (left !== right) return left > right;
  }
  return false;
}
