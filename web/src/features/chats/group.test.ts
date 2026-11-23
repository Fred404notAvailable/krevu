import { expect, test } from 'vitest';
import type { ChatSummary } from '../../api';
import { groupChats } from './group';

const now = new Date('2026-11-10T15:00:00').getTime();
const DAY = 86_400_000;
const chat = (id: string, updatedAt: number, pinned = false) => ({ id, updatedAt, pinned }) as ChatSummary;

test('groups chats as Pinned, Today, Yesterday, Last 7 days, Older', () => {
  const g = groupChats([
    chat('a', now - 60_000), chat('b', now - DAY), chat('c', now - 3 * DAY), chat('d', now - 30 * DAY), chat('e', now - 40 * DAY, true),
  ], now);
  expect(g.map((x) => x.name)).toEqual(['Pinned', 'Today', 'Yesterday', 'Last 7 days', 'Older']);
  expect(g.map((x) => x.chats.map((c) => c.id))).toEqual([['e'], ['a'], ['b'], ['c'], ['d']]);
});

test('empty groups are left out', () => {
  expect(groupChats([chat('a', now)], now).map((x) => x.name)).toEqual(['Today']);
});
