import { isNewerVersion, readVersion, versionParts } from '../versionCheck';

describe('readVersion', () => {
  it('reads a dotted version', () => {
    expect(readVersion({ version: '4.14.9' })).toBe('4.14.9');
  });

  it('trims surrounding whitespace', () => {
    expect(readVersion({ version: ' 4.14.9\n' })).toBe('4.14.9');
  });

  it.each([
    [{ version: 'fourteen' }],
    [{ version: '' }],
    [{ version: 4149 }],
    [{ branch: 'master' }],
    [null],
    ['4.14.9'],
    [undefined],
  ])('refuses anything it cannot trust: %p', (payload) => {
    expect(readVersion(payload)).toBeNull();
  });
});

describe('versionParts', () => {
  it('splits dotted versions', () => {
    expect(versionParts('4.14.9')).toEqual([4, 14, 9]);
  });

  it('rejects non numeric segments', () => {
    expect(versionParts('4.14.9-beta')).toBeNull();
  });
});

describe('isNewerVersion', () => {
  it('is true when the deployed build is newer', () => {
    expect(isNewerVersion('4.14.9', '4.14.8')).toBe(true);
  });

  it('is true across a minor bump', () => {
    expect(isNewerVersion('4.15.0', '4.14.99')).toBe(true);
  });

  it('is false for the same version', () => {
    expect(isNewerVersion('4.14.9', '4.14.9')).toBe(false);
  });

  it('is false for an older version', () => {
    expect(isNewerVersion('4.14.8', '4.14.9')).toBe(false);
  });

  it('treats a shorter version as zero-padded', () => {
    expect(isNewerVersion('4.15', '4.15.0')).toBe(false);
    expect(isNewerVersion('4.15.1', '4.15')).toBe(true);
  });

  it('never prompts without both versions', () => {
    expect(isNewerVersion(null, '4.14.8')).toBe(false);
    expect(isNewerVersion('4.14.9', null)).toBe(false);
    expect(isNewerVersion('', '')).toBe(false);
  });
});
