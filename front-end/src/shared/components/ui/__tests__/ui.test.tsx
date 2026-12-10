import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { ConfirmProvider, useConfirm } from '../confirm';
import AppEmptyState from '../AppEmptyState';

function Trigger({ onAnswer }: { onAnswer: (yes: boolean) => void }) {
  const confirm = useConfirm();
  return (
    <button onClick={async () => onAnswer(await confirm({
      title: 'Restore this backup?', points: ['Current data is replaced.', 'It cannot be undone.'], confirmLabel: 'Restore',
    }))}>go</button>
  );
}

describe('confirmation with consequences', () => {
  it('lists what will happen and acts only after the person agrees', async () => {
    const answer = jest.fn();
    render(<ConfirmProvider><Trigger onAnswer={answer} /></ConfirmProvider>);
    fireEvent.click(screen.getByText('go'));

    expect(screen.getByRole('dialog', { name: 'Restore this backup?' })).toHaveTextContent('It cannot be undone.');
    expect(answer).not.toHaveBeenCalled();
    await act(async () => { fireEvent.click(screen.getByRole('button', { name: 'Restore' })); });
    expect(answer).toHaveBeenCalledWith(true);
    expect(screen.queryByRole('dialog')).toBeNull();
  });

  it('treats Escape as no, and starts with the safe choice focused', async () => {
    const answer = jest.fn();
    render(<ConfirmProvider><Trigger onAnswer={answer} /></ConfirmProvider>);
    fireEvent.click(screen.getByText('go'));

    expect(screen.getByRole('button', { name: 'Cancel' })).toHaveFocus();
    fireEvent.keyDown(screen.getByRole('dialog'), { key: 'Escape' });
    await waitFor(() => expect(answer).toHaveBeenCalledWith(false));
  });

  it('still asks when no provider is mounted', async () => {
    const answer = jest.fn();
    const native = jest.spyOn(window, 'confirm').mockReturnValue(false);
    render(<Trigger onAnswer={answer} />);
    await act(async () => { fireEvent.click(screen.getByText('go')); });

    expect(native).toHaveBeenCalledWith(expect.stringContaining('Current data is replaced.'));
    expect(answer).toHaveBeenCalledWith(false);
    native.mockRestore();
  });
});

describe('empty state', () => {
  it('says what this is, why it matters and offers one action', () => {
    const act1 = jest.fn();
    render(<AppEmptyState title="No servers yet" action={{ label: 'Add a server', onClick: act1 }}>A server runs your app.</AppEmptyState>);

    expect(screen.getByRole('heading', { name: 'No servers yet' })).toBeInTheDocument();
    expect(screen.getByText('A server runs your app.')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Add a server' }));
    expect(act1).toHaveBeenCalled();
  });
});
