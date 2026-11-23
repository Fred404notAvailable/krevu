import { expect, test } from 'vitest';
import type { ChatMessage } from '../../api';
import type { ActivityItem } from '../runs/runView';
import { buildFeed } from './feed';

const msg = (id: string, at: number, role: ChatMessage['role'], text: string): ChatMessage => ({ id, at, role, text });
const act = (id: number, at: number, agent: ActivityItem['agent'], text: string, kind: ActivityItem['kind'] = 'message', tool?: string): ActivityItem => ({ id, at, agent, text, kind, tool });

test('groups parallel agents in one segment and keeps messages as their own lines', () => {
  const feed = buildFeed(
    [msg('m1', 1, 'user', 'Build it'), msg('m2', 10, 'crew', 'Plan approved.')],
    [
      act(1, 2, 'architect', 'Reading'), act(2, 3, 'architect', 'Read package.json', 'tool', 'read_file'),
      act(3, 11, 'apiDev', 'Writing the routes'), act(4, 12, 'dbDev', 'Writing the schema'),
      act(5, 13, 'apiDev', 'Created src/users.ts', 'tool', 'write_file'), act(6, 14, 'system' as never, 'x', 'system'),
      act(7, 15, undefined, 'Paused.', 'system'),
    ],
  );
  expect(feed.map((e) => (e.kind === 'group' ? `${e.agent}:${e.items.length}` : `${e.kind}:${e.text}`))).toEqual([
    'user:Build it', 'architect:2', 'system:Plan approved.', 'apiDev:2', 'dbDev:1', 'system:x', 'system:Paused.',
  ]);
});

test('filtering to one agent keeps only its groups', () => {
  const feed = buildFeed([msg('m1', 1, 'user', 'Go')], [act(1, 2, 'apiDev', 'a'), act(2, 3, 'dbDev', 'b')], 'dbDev');
  expect(feed).toHaveLength(1);
  expect(feed[0].kind === 'group' && feed[0].agent).toBe('dbDev');
});
