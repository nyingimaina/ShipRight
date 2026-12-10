import { fireEvent, render, screen } from '@testing-library/react';
import HomeChecklist from '../HomeChecklist';
import { api } from '@/shared/ApiService';

const push = jest.fn();
jest.mock('next/router', () => ({ useRouter: () => ({ push }) }));
jest.mock('@/shared/ApiService', () => ({ api: { get: jest.fn() } }));
const get = api.get as jest.Mock;

const serve = ({ servers = [] as object[], projects = [] as object[], deployedAt = null as string | null, coverage = [] as object[] }) =>
  get.mockImplementation((url: string) => {
    if (url === '/api/servers') return Promise.resolve(servers);
    if (url === '/api/projects') return Promise.resolve(projects);
    if (url.endsWith('/summary')) return Promise.resolve({ lastDeployedAt: deployedAt });
    return Promise.resolve({ projects: coverage });
  });

beforeEach(() => jest.clearAllMocks());

it('starts a newcomer on adding a server, with one button', async () => {
  serve({});
  render(<HomeChecklist />);
  fireEvent.click(await screen.findByRole('button', { name: 'Add a server' }));
  expect(push).toHaveBeenCalledWith('/servers');
  expect(screen.getAllByRole('button')).toHaveLength(1);
  expect(screen.getByText('0 of 3 done')).toBeInTheDocument();
});

it('moves on to putting an app live once there is a server', async () => {
  serve({ servers: [{ id: 's1' }] });
  render(<HomeChecklist />);
  fireEvent.click(await screen.findByRole('button', { name: 'Put an app live' }));
  expect(push).toHaveBeenCalledWith('/projects/new');
});

it('opens the existing project when it has not gone live yet', async () => {
  serve({ servers: [{ id: 's1' }], projects: [{ id: 'p1' }] });
  render(<HomeChecklist />);
  fireEvent.click(await screen.findByRole('button', { name: 'Put an app live' }));
  expect(push).toHaveBeenCalledWith('/projects/?detail=p1');
});

it('says so when everything is done', async () => {
  serve({ servers: [{ id: 's1' }], projects: [{ id: 'p1' }], deployedAt: '2026-01-01', coverage: [{ scheduleId: 'x', backupCount: 0 }] });
  render(<HomeChecklist />);
  expect(await screen.findByText('You’re set up')).toBeInTheDocument();
});

it('offers to try again when it cannot reach ShipRight', async () => {
  get.mockRejectedValue(new Error('down'));
  render(<HomeChecklist />);
  expect(await screen.findByRole('button', { name: 'Try again' })).toBeInTheDocument();
});
