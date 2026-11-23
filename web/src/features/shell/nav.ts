import type { IconName } from '../../particles/surfaceShapes';

export interface NavItem {
  to: string;
  label: string;
  icon: IconName;
  /** One sentence of purpose, from the UX plan's screen map. */
  purpose: string;
  /** Shown in the bottom bar on narrow screens (the rest go under More). */
  primary: boolean;
}

export const NAV: ReadonlyArray<NavItem> = [
  { to: '/', label: 'Workspace', icon: 'workspace', purpose: 'Prompt, pipeline, editor, terminal and approvals on one screen.', primary: true },
  { to: '/ide', label: 'IDE', icon: 'ide', purpose: 'Full-screen editor with file tree, tabs, search, git, terminal and the crew’s changes.', primary: true },
  { to: '/chats', label: 'Chats', icon: 'chats', purpose: 'Past chats. Open one to see its history and run state, then continue it.', primary: true },
  { to: '/runs', label: 'Runs', icon: 'runs', purpose: 'History of runs with status, cost and duration.', primary: true },
  { to: '/crews', label: 'Crews', icon: 'crews', purpose: 'Build or edit a crew as a graph of agents.', primary: false },
  { to: '/vault', label: 'Vault', icon: 'vault', purpose: 'Browse and search the 100 skills, and see which agents use them.', primary: false },
  { to: '/sandbox', label: 'Sandbox', icon: 'sandbox', purpose: 'Containers, images, resource limits and live logs.', primary: false },
  { to: '/settings', label: 'Settings', icon: 'settings', purpose: 'Models and keys, approvals, the cost cap and simulator switches.', primary: true },
];

export function navFor(pathname: string): NavItem | undefined {
  if (pathname === '/' || pathname === '') return NAV[0];
  return NAV.find((n) => n.to !== '/' && (pathname === n.to || pathname.startsWith(`${n.to}/`)));
}
