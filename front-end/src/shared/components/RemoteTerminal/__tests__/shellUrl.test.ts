import { shellPath, shellUrl } from '../shellUrl';

describe('terminal socket address', () => {
  it('uses the server route for a server and the project route for a project', () => {
    expect(shellPath(undefined, 's1')).toBe('/api/servers/s1/ssh/shell');
    expect(shellPath('p1', undefined)).toBe('/api/projects/p1/ssh/shell');
    expect(shellPath()).toBeNull();
  });

  it('upgrades to wss on an https page, and stays ws locally', () => {
    expect(shellUrl('/api/servers/s1/ssh/shell', 'https:', 'shipright.example.com'))
      .toBe('wss://shipright.example.com/api/servers/s1/ssh/shell');
    expect(shellUrl('/api/projects/p1/ssh/shell', 'http:', '127.0.0.1:5200'))
      .toBe('ws://127.0.0.1:5200/api/projects/p1/ssh/shell');
  });
});
