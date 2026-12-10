import toast from 'react-hot-toast';
import { api } from '@/shared/ApiService';
import AppInlineAlert from '@/shared/components/ui/AppInlineAlert';
import { useConfirm } from '@/shared/components/ui/confirm';
import { IProject } from '@/shared/types/IProject';

const affected = (p: IProject) =>
  p.source?.kind !== 'GitRepository' && p.services.length > 0 && p.server?.deployMode === 'GitScript';

/** Apps still set to release by running a script, which ShipRight no longer does. One app is fixed at a time. */
export default function ScriptDeployBanner({ projects, onSwitched }: { projects: IProject[]; onSwitched: () => void }) {
  const confirm = useConfirm();
  const waiting = projects.filter(affected);
  const first = waiting[0];
  if (!first) return null;

  const switchOver = async () => {
    const yes = await confirm({
      title: `Switch how ${first.name} is released?`,
      points: [
        'From the next release, ShipRight updates the compose file and starts the app itself, without your script.',
        'Anything else your script did, such as database changes or copying files, will no longer happen.',
        'Nothing changes on your server now.',
      ],
      confirmLabel: 'Switch',
    });
    if (!yes) return;
    try {
      await api.put(`/api/projects/${first.id}`, { ...first, server: { ...first.server, deployMode: 'GitCompose' } });
      toast.success(`'${first.name}' switched.`);
      onSwitched();
    } catch {
      toast.error('Could not switch it. Only an admin can change a project.');
    }
  };

  return (
    <AppInlineAlert
      title={waiting.length === 1 ? `${first.name} can’t be released yet` : `${waiting.length} apps can’t be released yet`}
      action={{ label: `Switch ${first.name}`, onClick: () => void switchOver() }}
    >
      {waiting.map(p => p.name).join(', ')} still {waiting.length === 1 ? 'releases' : 'release'} by running a script, which
      ShipRight no longer does, for safety.
    </AppInlineAlert>
  );
}
