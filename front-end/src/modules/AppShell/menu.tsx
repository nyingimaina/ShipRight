import type { ISidekickMenuItem } from 'jattac.libs.web.zest-sidekick-menu';
import {
  RiBox3Line,
  RiCalendarCheckLine,
  RiDatabase2Line,
  RiGitBranchLine,
  RiHardDriveLine,
  RiHeartPulseLine,
  RiHome5Line,
  RiLinksLine,
  RiListCheck,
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
 * The top level is what people come to do: see what is left to set up (Home), work with their apps (Projects), the
 * machines those run on (Servers) and keeping the data safe (Backups). Specialist tools sit under Advanced so they
 * can be found without competing for a newcomer's attention.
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
    leaf('home', 'Home', <RiHome5Line size={18} />, '/', go, {
      searchTerms: 'home start setup checklist',
      description: 'What to do next',
    }),
    leaf('projects', 'Projects', <RiStackLine size={18} />, '/projects', go, {
      searchTerms: 'projects apps environments',
      description: 'Your apps',
    }),
    leaf('servers', 'Servers', <RiServerLine size={18} />, '/servers', go, {
      searchTerms: 'servers hosts ssh machines',
      description: 'Where your apps run',
    }),
    leaf('backups', 'Backups', <RiCalendarCheckLine size={18} />, '/backups', go, {
      searchTerms: 'backups schedules databases restore decrypt',
      description: 'Copies of your data',
    }),
    group('advanced', 'Advanced', <RiBox3Line size={18} />, {
      searchTerms: 'advanced pipelines history watch monitoring terminal databases tailscale resources',
      description: 'Specialist tools',
    }, [
      leaf('pipelines', 'Pipelines', <RiListCheck size={17} />, '/pipelines', go, {
        searchTerms: 'pipelines build deploy steps release',
      }),
      leaf('watch-branch', 'Watch Branch', <RiGitBranchLine size={17} />, '/watch-branch', go, {
        searchTerms: 'watch branch auto build ci',
      }),
      leaf('history', 'History', <RiTimeLine size={17} />, '/history', go, {
        searchTerms: 'history builds deploys',
      }),
      leaf('monitoring', 'Monitoring', <RiHeartPulseLine size={17} />, '/monitoring', go, {
        searchTerms: 'monitoring health cpu ram disk',
      }),
      leaf('terminal', 'Terminal', <RiTerminalBoxLine size={17} />, '/terminal', go, {
        searchTerms: 'terminal ssh shell',
      }),
      leaf('databases', 'Databases', <RiDatabase2Line size={17} />, '/databases', go, {
        searchTerms: 'databases db sql query',
      }),
      leaf('tailnets', 'Tailscale', <RiLinksLine size={17} />, '/tailnets', go, {
        searchTerms: 'tailscale tailnet vpn private network',
      }),
      leaf('resources', 'Resources', <RiBox3Line size={17} />, '/resources', go, {
        searchTerms: 'resources shared registry credential keys',
      }),
    ]),
    group('settings', 'Settings', <RiSettings3Line size={18} />, {
      searchTerms: 'settings preferences ai models keys time zone companies appearance utilities',
      description: 'How ShipRight itself is set up',
    }, [
      leaf('preferences', 'Preferences', <RiSettings3Line size={17} />, '/settings', go, {
        searchTerms: 'settings preferences time zone companies appearance account install',
      }),
      leaf('team', 'Team', <RiTeamLine size={17} />, '/team', go, {
        searchTerms: 'team people teammates roles',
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
