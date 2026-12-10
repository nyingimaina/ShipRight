import { fireEvent, render, screen } from '@testing-library/react';
import AppShell from '../AppShell';

// A closed side menu renders nothing, header included. Search must not live inside it.
jest.mock('jattac.libs.web.zest-sidekick-menu', () => ({ __esModule: true, default: () => null }));
jest.mock('next/router', () => ({ useRouter: () => ({ push: jest.fn() }) }));
jest.mock('@/shared/theme/ThemeContext', () => ({ useTheme: () => ({ theme: 'dark' }) }));
jest.mock('@/shared/theme/ThemeToggle', () => ({ __esModule: true, default: () => null }));
jest.mock('@/shared/auth', () => ({ authApi: {}, useAuthStore: () => undefined }));
jest.mock('@/shared/serverInfo', () => ({ useServerVersion: () => '1', useServerMode: () => 'desktop' }));
jest.mock('../CompanySwitcher', () => ({ __esModule: true, default: () => null }));
jest.mock('@/shared/pwa/InstallBanner', () => ({ __esModule: true, default: () => null }));

it('searches with Ctrl+K while the side menu is closed', () => {
  render(<AppShell>page</AppShell>);
  expect(screen.getByRole('button', { name: /search/i })).toBeInTheDocument();
  fireEvent.keyDown(window, { key: 'k', ctrlKey: true });
  expect(screen.getByRole('dialog', { name: 'Search ShipRight' })).toBeInTheDocument();
});
