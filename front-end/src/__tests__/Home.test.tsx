import { render, screen } from '@testing-library/react';
import Home from '@/pages/index';

const replace = jest.fn();
const mockRouter = { pathname: '/', replace };
jest.mock('next/router', () => ({ useRouter: () => mockRouter }));
jest.mock('next/head', () => ({ __esModule: true, default: () => null }));
jest.mock('@/modules/AppShell/AppShell', () => ({ __esModule: true, default: ({ children }: { children: React.ReactNode }) => <>{children}</> }));
jest.mock('@/modules/Home/HomeChecklist', () => ({ __esModule: true, default: () => <div>checklist</div> }));

describe('Home', () => {
  beforeEach(() => replace.mockClear());

  it('shows the setup checklist on the root page', () => {
    mockRouter.pathname = '/';
    render(<Home />);
    expect(screen.getByText('checklist')).toBeInTheDocument();
  });

  it('never hijacks a mis-served deep link', () => {
    mockRouter.pathname = '/servers/';
    render(<Home />);
    expect(screen.queryByText('checklist')).not.toBeInTheDocument();
    expect(replace).not.toHaveBeenCalled();
  });
});
