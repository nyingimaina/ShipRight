import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import ScriptDeployBanner from '../ScriptDeployBanner';
import { api } from '@/shared/ApiService';

jest.mock('@/shared/ApiService', () => ({ api: { put: jest.fn() } }));
jest.mock('react-hot-toast', () => ({ __esModule: true, default: { success: jest.fn(), error: jest.fn() } }));
const put = api.put as jest.Mock;

const old = { id: 'p1', name: 'Shop', services: [{ name: 'api' }], server: { deployMode: 'GitScript' } } as any;
const fine = { id: 'p2', name: 'Blog', services: [{ name: 'site' }], server: { deployMode: 'GitCompose' } } as any;

beforeEach(() => { jest.clearAllMocks(); put.mockResolvedValue({}); window.confirm = jest.fn(() => true); });

it('stays away when no app is affected', () => {
  const { container } = render(<ScriptDeployBanner projects={[fine]} onSwitched={jest.fn()} />);
  expect(container).toBeEmptyDOMElement();
});

it('names the affected app and switches it after a yes', async () => {
  const done = jest.fn();
  render(<ScriptDeployBanner projects={[old, fine]} onSwitched={done} />);
  expect(screen.getByRole('alert')).toHaveTextContent('Shop');
  fireEvent.click(screen.getByRole('button', { name: 'Switch Shop' }));
  await waitFor(() => expect(put).toHaveBeenCalledWith('/api/projects/p1', { ...old, server: { deployMode: 'GitCompose' } }));
  await waitFor(() => expect(done).toHaveBeenCalled());
});

it('changes nothing after a no', async () => {
  window.confirm = jest.fn(() => false);
  render(<ScriptDeployBanner projects={[old]} onSwitched={jest.fn()} />);
  fireEvent.click(screen.getByRole('button', { name: 'Switch Shop' }));
  await Promise.resolve();
  expect(put).not.toHaveBeenCalled();
});
