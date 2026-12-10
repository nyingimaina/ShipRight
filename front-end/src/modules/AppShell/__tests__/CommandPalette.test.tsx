import { fireEvent, render, screen } from '@testing-library/react';
import CommandPalette from '../CommandPalette';

const push = jest.fn();
jest.mock('next/router', () => ({ useRouter: () => ({ push }) }));

const open = () => fireEvent.keyDown(window, { key: 'k', ctrlKey: true });
const view = () => render(<CommandPalette mode="cloud" isAdmin />);

beforeEach(() => jest.clearAllMocks());

it('opens with Ctrl+K and closes with Escape', () => {
  view();
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  open();
  expect(screen.getByRole('dialog', { name: 'Search ShipRight' })).toBeInTheDocument();
  fireEvent.keyDown(screen.getByRole('textbox'), { key: 'Escape' });
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
});

it('opens from the visible search button too', () => {
  view();
  fireEvent.click(screen.getByRole('button', { name: /search/i }));
  expect(screen.getByRole('dialog')).toBeInTheDocument();
});

it('finds tools hidden under Advanced and goes to the first match on Enter', () => {
  view();
  open();
  fireEvent.change(screen.getByRole('textbox'), { target: { value: 'shell' } });
  fireEvent.keyDown(screen.getByRole('textbox'), { key: 'Enter' });
  expect(push).toHaveBeenCalledWith('/terminal');
});

it('offers actions, not only pages', () => {
  view();
  open();
  fireEvent.click(screen.getByRole('button', { name: 'Put an app live' }));
  expect(push).toHaveBeenCalledWith('/projects/new');
});

it('says what to try when nothing matches', () => {
  view();
  open();
  fireEvent.change(screen.getByRole('textbox'), { target: { value: 'zzzz' } });
  expect(screen.getByText(/nothing matches/i)).toBeInTheDocument();
});

it('leaves Ctrl+K alone inside the terminal, where it means something else', () => {
  render(<><div className="xterm"><textarea aria-label="shell" /></div><CommandPalette mode="cloud" isAdmin /></>);
  fireEvent.keyDown(screen.getByLabelText('shell'), { key: 'k', ctrlKey: true });
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
});
