import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import React from 'react';
import ResourcesPage from '../../pages/resources';
import { api } from '@/shared/ApiService';

const replace = jest.fn();
let query: Record<string, string> = {};

jest.mock('next/router', () => ({
  useRouter: () => ({ query, replace: (...args: unknown[]) => replace(...args), push: jest.fn() }),
}));
jest.mock('next/head', () => ({ __esModule: true, default: ({ children }: { children: React.ReactNode }) => <>{children}</> }));
jest.mock('react-hot-toast', () => ({ __esModule: true, default: { success: jest.fn(), error: jest.fn() } }));
jest.mock('@/modules/AppShell/AppShell', () => ({
  __esModule: true,
  default: ({ children }: { children: React.ReactNode }) => <div>{children}</div>,
}));
jest.mock('jattac.libs.web.zest-responsive-layout', () => ({
  ZestResponsiveLayout: ({ children }: { children: React.ReactNode }) => <div>{children}</div>,
}));
jest.mock('jattac.libs.web.overflow-menu', () => ({ __esModule: true, default: () => <div /> }));
jest.mock('@/shared/components/AppTabs', () => ({
  __esModule: true,
  default: ({ items, activeValue, onChange }: {
    items: { label: string; value: string }[];
    activeValue: string;
    onChange: (value: string) => void;
  }) => (
    <div data-testid="tabs">
      {items.map(item => (
        <button key={item.value} type="button" data-active={item.value === activeValue}
          onClick={() => onChange(item.value)}>
          {item.label}
        </button>
      ))}
    </div>
  ),
}));
jest.mock('@/shared/ApiService', () => ({
  api: { get: jest.fn(), post: jest.fn(), put: jest.fn(), delete: jest.fn() },
}));

const mocked = api as jest.Mocked<typeof api>;

beforeEach(() => {
  jest.clearAllMocks();
  query = {};
  mocked.get.mockResolvedValue([] as never);
});

describe('Resources page', () => {
  it('opens the tab a link asks for instead of always starting on registries', async () => {
    query = { tab: 'credentials' };
    render(<ResourcesPage />);

    expect(await screen.findByRole('button', { name: 'Add a credential' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Credentials (0)' })).toHaveAttribute('data-active', 'true');
    expect(screen.getByRole('button', { name: 'Docker Registries (0)' })).toHaveAttribute('data-active', 'false');
  });

  it('ignores a tab that does not exist', async () => {
    query = { tab: 'nonsense' };
    render(<ResourcesPage />);

    expect(await screen.findByRole('button', { name: 'Docker Registries (0)' })).toHaveAttribute('data-active', 'true');
  });

  it('keeps the address in step when the person changes tab, so the link can be shared', async () => {
    render(<ResourcesPage />);
    await screen.findAllByRole('button');

    fireEvent.click(screen.getByRole('button', { name: 'Credentials (0)' }));

    await waitFor(() => expect(replace).toHaveBeenCalledWith('/resources/?tab=credentials', undefined, { shallow: true }));
    expect(screen.getByRole('button', { name: 'Credentials (0)' })).toHaveAttribute('data-active', 'true');
  });

  it('offers no way to write scripts, because ShipRight does not run them', async () => {
    render(<ResourcesPage />);
    await screen.findAllByRole('button');

    expect(screen.queryByRole('button', { name: /script/i })).not.toBeInTheDocument();
  });
});
