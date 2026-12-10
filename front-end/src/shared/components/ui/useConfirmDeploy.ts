import { useConfirm } from './confirm';

/** The warning shown before a server pulls and restarts its apps. */
export function useConfirmDeploy() {
  const confirm = useConfirm();
  return () => confirm({
    title: 'Deploy to this server now?',
    points: [
      'The server downloads the latest version and restarts what changed. People may notice a short interruption.',
      'To go back, open the project and choose “Roll back” on an earlier release.',
      'Rolling back does not change your database.',
    ],
    confirmLabel: 'Deploy',
  });
}
