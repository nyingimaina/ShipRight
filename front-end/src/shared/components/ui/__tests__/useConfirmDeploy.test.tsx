import { fireEvent, render, screen } from '@testing-library/react';
import ProjectDeployTab from '@/modules/ProjectDetail/ProjectDeployTab';

const start = jest.fn();
jest.mock('@/modules/ServerDetail/useServerOperation', () => ({
  useServerOperation: () => ({ lines: [], running: false, action: null, start, clear: jest.fn() }),
}));
jest.mock('@/shared/components/StreamLog/StreamLog', () => ({ __esModule: true, default: () => null }));
jest.mock('jattac.libs.web.zest-button', () => ({
  __esModule: true,
  default: ({ children, onClick }: any) => <button type="button" onClick={onClick}>{children}</button>,
}));

it('does not deploy when the person says no', async () => {
  window.confirm = jest.fn(() => false);
  render(<ProjectDeployTab serverId="s1" projectName="Shop" />);
  fireEvent.click(screen.getByRole('button', { name: 'Deploy now' }));
  await Promise.resolve();
  expect(window.confirm).toHaveBeenCalled();
  expect(start).not.toHaveBeenCalled();
});
