import { readFileSync } from 'fs';
import path from 'path';
import { render, screen } from '@testing-library/react';
import AppHeader from '../AppHeader';
import styles from '../AppHeader.module.css';
import { useSystemStats } from '../useSystemStats';
import { useHostSwap } from '../useHostSwap';

let user: any = { name: 'Ada Lovelace', companyName: 'Analytical Engines', role: 'Operator' };
jest.mock('@/shared/auth', () => ({
  useAuthStore: (selector: (s: any) => unknown) => selector({ user }),
}));
jest.mock('../useSystemStats', () => ({ useSystemStats: jest.fn() }));
jest.mock('../useHostSwap', () => ({ useHostSwap: jest.fn() }));

const statsMock = useSystemStats as jest.Mock;
const swapMock = useHostSwap as jest.Mock;
const stats = (over: object = {}) => ({
  diskUsedPercent: 62, ramUsedPercent: 41, processCpuPercent: 7, processCount: 9,
  available: true, capturedAtUtc: '2026-01-01T00:00:00Z', ...over,
});

describe('AppHeader', () => {
  beforeEach(() => {
    user = { name: 'Ada Lovelace', companyName: 'Analytical Engines', role: 'Operator' };
    statsMock.mockReturnValue({ stats: stats() });
    swapMock.mockReturnValue({ swap: { swapUsedBytes: 512, swapTotalBytes: 2048, swapUsedPercent: 25, available: true, configured: true }, refresh: jest.fn() });
  });

  it('shows who is signed in, their company and their role, with live host percentages', () => {
    render(<AppHeader />);

    const header = screen.getByRole('banner');
    expect(header).toHaveTextContent('Ada Lovelace');
    expect(header).toHaveTextContent('Analytical Engines');
    expect(header).toHaveTextContent('Operator');
    expect(header).toHaveTextContent('Disk 62%');
    expect(header).toHaveTextContent('RAM 41%');
    expect(header).toHaveTextContent('Process 7%');
    expect(header).toHaveTextContent('9 processes');
    expect(header).toHaveTextContent('Swap 25%');
  });

  it('warns when any capacity measure is close to its limit', () => {
    statsMock.mockReturnValue({ stats: stats({ diskUsedPercent: 91 }) });
    render(<AppHeader />);
    expect(screen.getByRole('status')).toHaveTextContent(/near capacity/i);
  });

  it('stays quiet at healthy levels and while the first reading is loading', () => {
    const { rerender } = render(<AppHeader />);
    expect(screen.queryByRole('status')).toBeNull();

    statsMock.mockReturnValue({ stats: null });
    rerender(<AppHeader />);
    expect(screen.queryByRole('status')).toBeNull();
    expect(screen.getByRole('banner')).toHaveTextContent('—');
  });

  it('is a fixed full-width bar layered below the sidekick hamburger', () => {
    const css = readFileSync(path.join(__dirname, '..', 'AppHeader.module.css'), 'utf8');
    const bar = css.match(/\.bar\s*\{([^}]*)\}/)?.[1] ?? '';

    expect(bar).toMatch(/position:\s*fixed/);
    expect(bar).toMatch(/left:\s*0/);
    expect(bar).toMatch(/right:\s*0/);
    expect(bar).toMatch(/z-index:\s*900/);
    // 76px puts the bar's centre on the hamburger's centre (14px offset + 48px height = 38px).
    expect(bar).toMatch(/height:\s*calc\(76px/);
    expect(bar).toMatch(/padding:\s*env\(safe-area-inset-top, 0px\) 20px 0 76px/);

    render(<AppHeader />);
    expect(screen.getByRole('banner')).toHaveClass(styles.bar);
  });
});

describe('AppHeader in plain words', () => {
  beforeEach(() => {
    (useHostSwap as jest.Mock).mockReturnValue({ swap: null, refresh: jest.fn() });
  });

  const reading = (over: object) => (useSystemStats as jest.Mock).mockReturnValue({
    stats: { diskUsedPercent: 10, ramUsedPercent: 10, processCpuPercent: 1, processCount: 1, available: true, capturedAtUtc: '', ...over },
  });

  it('shows no identity on a desktop app, where nobody signs in', () => {
    user = null;
    reading({});
    render(<AppHeader />);
    expect(screen.getByRole('banner')).not.toHaveTextContent('Signed in');
  });

  it('says which thing is running out, not just that something is', () => {
    reading({ diskUsedPercent: 93 });
    render(<AppHeader />);
    expect(screen.getByRole('status')).toHaveTextContent('disk 93% full');
  });
});
