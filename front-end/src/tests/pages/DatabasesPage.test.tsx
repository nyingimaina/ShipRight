import { fireEvent, render, screen } from '@testing-library/react';
import DatabasesPage from '@/pages/databases';
import { api } from '@/shared/ApiService';

jest.mock('next/router', () => ({ useRouter: () => ({ push: jest.fn() }) }));
jest.mock('next/head', () => ({ __esModule: true, default: () => null }));
jest.mock('@/modules/AppShell/AppShell', () => ({ __esModule: true, default: ({ children }: { children: React.ReactNode }) => <>{children}</> }));
jest.mock('@/shared/ApiService', () => ({ api: { get: jest.fn(), post: jest.fn() }, sseUrl: (p: string) => p }));
jest.mock('jattac.libs.web.zest-button', () => ({
  __esModule: true,
  default: ({ children, onClick, ...rest }: any) => <button type="button" aria-label={rest['aria-label']} onClick={onClick}>{children}</button>,
}));

it('says why the containers could not be listed, instead of claiming there are none', async () => {
  (api.get as jest.Mock).mockImplementation((url: string) => (url === '/api/servers'
    ? Promise.resolve([{ id: 's1', name: 'Prod', host: '203.0.113.10' }])
    : Promise.reject({ message: 'Connection timed out' })));
  render(<DatabasesPage />);
  fireEvent.click(await screen.findByRole('button', { name: 'Find databases' }));
  expect(await screen.findByRole('alert')).toHaveTextContent('Connection timed out');
  expect(screen.queryByText(/no containers found/i)).not.toBeInTheDocument();
});

it('offers each container to manage, with labelled settings and no inline styles', async () => {
  (api.get as jest.Mock).mockImplementation((url: string) => Promise.resolve(url === '/api/servers'
    ? [{ id: 's1', name: 'Prod', host: '203.0.113.10' }]
    : [{ name: 'shop-db', image: 'mariadb:11', status: 'Up 2 days' }]));
  const { container } = render(<DatabasesPage />);
  fireEvent.click(await screen.findByRole('button', { name: 'Find databases' }));
  fireEvent.click(await screen.findByRole('button', { name: 'Manage shop-db' }));
  expect(screen.getByLabelText('Database name')).toBeInTheDocument();
  expect(screen.getByLabelText('Sign-in user')).toHaveValue('root');
  expect(Array.from(container.querySelectorAll('[style]:not([style*="grid-area"])')).map(e => e.outerHTML.slice(0, 90))).toEqual([]);
});
