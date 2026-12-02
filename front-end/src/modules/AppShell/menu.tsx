import type { ISidekickMenuItem } from 'jattac.libs.web.zest-sidekick-menu';
import {
  RiBox3Line,
  RiCalendarCheckLine,
  RiDatabase2Line,
  RiGitBranchLine,
  RiHardDriveLine,
  RiHeartPulseLine,
  RiLinksLine,
  RiListCheck,
  RiPlayCircleLine,
  RiRobot2Line,
  RiServerLine,
  RiSettings3Line,
  RiStackLine,
  RiTeamLine,
  RiTerminalBoxLine,
  RiTimeLine,
} from 'react-icons/ri';

/**
 * The navigation, as data.
 *
 * Six destinations, each answering one question a person actually asks: what am I building (Projects), what is it
 * running on (Servers), how did it get there (Deploy), what is happening now (Operate), who and what do I share
 * (Workspace), and how is the app set up (Settings). Anything that used to sit beside those — AI keys, shared
 * resources, the Windows-only utilities — is a setting or a shared asset, so it lives inside the group that owns it
 * instead of competing for attention at the top level.
 */

export interface MenuInput {
  /** 'cloud' | 'desktop' | null while the server info is still loading. */
  mode: string | null;
  isAdmin: boolean;
  go: (path: string) => () => void;
}

type Icon = React.ReactNode;

interface Copy {
  searchTerms: string;
  description?: string;
}

const leaf = (
  id: string,
  label: string,
  icon: Icon,
  path: string,
  go: MenuInput['go'],
  copy: Copy,
): ISidekickMenuItem => ({ id, label, icon, onClick: go(path), ...copy });

const group = (
  id: string,
  label: string,
  icon: Icon,
  copy: Copy,
  children: ISidekickMenuItem[],
): ISidekickMenuItem => ({ id, label, icon, ...copy, children });

function allowed(id: string, mode: string | null, isAdmin: boolean): boolean {
  // Team and Tailscale are administration; a member has no reason to see them.
  if (!isAdmin && (id === 'team' || id === 'tailnets' || id === 'ai')) return false;
  // The utilities page manages the Windows build machine (WSL, diskpart): it has no meaning in cloud mode.
  if (mode === 'cloud' && id === 'utilities') return false;
  // AI keys are per company and need the cloud database; desktop has only the environment.
  if (mode === 'desktop' && id === 'ai') return false;
  // Preferences hold a person's sign-in details; desktop mode has no signed-in person.
  if (mode === 'desktop' && id === 'preferences') return false;
  return true;
}

export function visibleMenu({ mode, isAdmin, go }: MenuInput): ISidekickMenuItem[] {
  const groups: ISidekickMenuItem[] = [
    leaf('projects', 'Projects', <RiStackLine size={18} />, '/projects', go, {
      searchTerms: 'projects apps environments',
      description: 'What runs on your servers',
    }),
    leaf('servers', 'Servers', <RiServerLine size={18} />, '/servers', go, {
      searchTerms: 'servers hosts ssh machines',
      description: 'The machines ShipRight owns',
    }),
    group('deploy', 'Deploy', <RiListCheck size={18} />, {
      searchTerms: 'deploy build pipelines history watch bootstrap release',
      description: 'How code gets built and released',
    }, [
      leaf('pipelines', 'Pipelines', <RiListCheck size={17} />, '/pipelines', go, {
        searchTerms: 'pipelines build deploy scripts',
      }),
      leaf('watch-branch', 'Watch Branch', <RiGitBranchLine size={17} />, '/watch-branch', go, {
        searchTerms: 'watch branch auto build ci',
      }),
      leaf('history', 'History', <RiTimeLine size={17} />, '/history', go, {
        searchTerms: 'history builds deploys',
      }),
      leaf('bootstrap', 'Bootstrap', <RiPlayCircleLine size={17} />, '/bootstrap', go, {
        searchTerms: 'bootstrap self deploy staging first deployment from scratch',
      }),
    ]),
    group('operate', 'Operate', <RiHeartPulseLine size={18} />, {
      searchTerms: 'operate monitoring terminal databases backups health data',
      description: 'Look inside, back up and fix what is running',
    }, [
      leaf('monitoring', 'Monitoring', <RiHeartPulseLine size={17} />, '/monitoring', go, {
        searchTerms: 'monitoring health cpu ram disk',
      }),
      leaf('terminal', 'Terminal', <RiTerminalBoxLine size={17} />, '/terminal', go, {
        searchTerms: 'terminal ssh shell',
      }),
      leaf('backups', 'Backups', <RiCalendarCheckLine size={17} />, '/backups', go, {
        searchTerms: 'backups schedules databases restore decrypt',
      }),
      leaf('databases', 'Databases', <RiDatabase2Line size={17} />, '/databases', go, {
        searchTerms: 'databases db sql query',
      }),
    ]),
    group('workspace', 'Workspace', <RiBox3Line size={18} />, {
      searchTerms: 'workspace tailscale team people resources keys registries scripts',
      description: 'The people and shared assets you work with',
    }, [
      leaf('team', 'Team', <RiTeamLine size={17} />, '/team', go, {
        searchTerms: 'team people teammates roles',
      }),
      leaf('tailnets', 'Tailscale', <RiLinksLine size={17} />, '/tailnets', go, {
        searchTerms: 'tailscale tailnet vpn private network',
      }),
      leaf('resources', 'Resources', <RiBox3Line size={17} />, '/resources', go, {
        searchTerms: 'resources shared registry script credential keys',
      }),
    ]),
    group('settings', 'Settings', <RiSettings3Line size={18} />, {
      searchTerms: 'settings preferences ai models keys time zone companies appearance utilities',
      description: 'How ShipRight itself is set up',
    }, [
      leaf('preferences', 'Preferences', <RiSettings3Line size={17} />, '/settings', go, {
        searchTerms: 'settings preferences time zone companies appearance account install',
      }),
      leaf('ai', 'AI', <RiRobot2Line size={17} />, '/ai', go, {
        searchTerms: 'ai hakiri keys models provider explain',
      }),
      leaf('utilities', 'Utilities', <RiHardDriveLine size={17} />, '/utilities', go, {
        searchTerms: 'utilities disk space clean prune docker free storage',
      }),
    ]),
  ];

  // A group whose children are all hidden disappears; a lone item stays as it is.
  const result: ISidekickMenuItem[] = [];
  for (const entry of groups) {
    if (!('children' in entry) || !entry.children) {
      if (allowed(entry.id, mode, isAdmin)) result.push(entry);
      continue;
    }
    const shown = entry.children.filter((child) => allowed(child.id, mode, isAdmin));
    if (shown.length === 0) continue;
    result.push({
      id: entry.id,
      label: entry.label,
      icon: entry.icon,
      searchTerms: entry.searchTerms,
      description: entry.description,
      children: shown,
    });
  }
  return result;
}
