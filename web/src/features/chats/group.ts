import type { ChatSummary } from '../../api';

export type GroupName = 'Pinned' | 'Today' | 'Yesterday' | 'Last 7 days' | 'Older';

/** Pinned chats first, then by day: Today, Yesterday, Last 7 days, Older. */
export function groupChats(chats: ReadonlyArray<ChatSummary>, now = Date.now()): Array<{ name: GroupName; chats: ChatSummary[] }> {
  const start = new Date(now);
  start.setHours(0, 0, 0, 0);
  const today = start.getTime();
  const yesterday = today - 86_400_000;
  const week = today - 6 * 86_400_000;
  const groups: Record<GroupName, ChatSummary[]> = { Pinned: [], Today: [], Yesterday: [], 'Last 7 days': [], Older: [] };
  for (const c of chats) {
    if (c.pinned) groups.Pinned.push(c);
    else if (c.updatedAt >= today) groups.Today.push(c);
    else if (c.updatedAt >= yesterday) groups.Yesterday.push(c);
    else if (c.updatedAt >= week) groups['Last 7 days'].push(c);
    else groups.Older.push(c);
  }
  return (Object.keys(groups) as GroupName[]).filter((g) => groups[g].length).map((name) => ({ name, chats: groups[name] }));
}
