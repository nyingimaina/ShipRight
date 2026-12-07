import { presetsFor, TERMINAL_PRESETS } from '../presets';

describe('terminal quick commands', () => {
  it('does not name ShipRight containers or images', () => {
    const text = TERMINAL_PRESETS.map(p => `${p.label} ${p.command}`).join('\n');
    expect(text).not.toMatch(/shipright-(db|app)/i);
  });

  it('picks the container to look at instead of hard-coding one', () => {
    const newest = TERMINAL_PRESETS.find(p => p.label === 'Logs from the newest container');
    const stopped = TERMINAL_PRESETS.find(p => p.label === 'Logs from the last stopped container');

    expect(newest?.command).toContain('docker ps -lq');
    expect(stopped?.command).toContain('status=exited');
    expect(stopped?.command).toContain('docker logs');
  });

  it('adapts to whichever stack is in the folder, using compose rather than an image name', () => {
    const services = TERMINAL_PRESETS.find(p => p.label === 'Compose services');
    expect(services?.command).toContain("cd '{dir}' && docker compose ps");
  });

  it('hides folder-based commands when no folder is known, and resolves them when one is', () => {
    expect(presetsFor().map(p => p.label)).not.toContain('Compose services');
    const withDir = presetsFor('/srv/app/');
    expect(withDir.find(p => p.label === 'Compose services')?.resolved)
      .toBe("cd '/srv/app' && docker compose ps");
  });

  it('keeps generic diagnostics that work on any server', () => {
    const labels = TERMINAL_PRESETS.map(p => p.label);
    expect(labels).toEqual(expect.arrayContaining(['What is running?', 'Memory and disk', 'Listening ports']));
  });
});
