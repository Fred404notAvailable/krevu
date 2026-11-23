import type { AgentId, ChatMessage } from '../../api';
import type { ActivityItem } from '../runs/runView';

export type FeedEntry =
  | { kind: 'user'; key: string; at: number; text: string }
  | { kind: 'system'; key: string; at: number; text: string }
  | { kind: 'group'; key: string; at: number; agent: AgentId; items: ActivityItem[] };

/**
 * The activity feed, grouped (density brief, step 7):
 * - your messages stay as bubbles;
 * - crew and system lines ("Run started.", "Plan ready for your review.") are quiet one-liners;
 * - agent steps between two such lines are grouped by agent, in the order each agent first appears,
 *   so the three devs building in parallel read as three groups, not as a stream of interleaved lines.
 */
export function buildFeed(messages: ReadonlyArray<ChatMessage>, activity: ReadonlyArray<ActivityItem>, only: AgentId | null = null): FeedEntry[] {
  type Raw = { at: number; order: number; msg?: ChatMessage; act?: ActivityItem };
  const raw: Raw[] = [
    ...messages.map((m, i) => ({ at: m.at, order: i, msg: m })),
    ...activity.map((a, i) => ({ at: a.at, order: 1e6 + i, act: a })),
  ].sort((x, y) => x.at - y.at || x.order - y.order);

  const out: FeedEntry[] = [];
  let segment = new Map<AgentId, Extract<FeedEntry, { kind: 'group' }>>();
  const cut = () => { segment = new Map(); };

  for (const r of raw) {
    if (r.msg) {
      if (only) continue;
      out.push(r.msg.role === 'user'
        ? { kind: 'user', key: r.msg.id, at: r.at, text: r.msg.text }
        : { kind: 'system', key: r.msg.id, at: r.at, text: r.msg.text });
      cut();
      continue;
    }
    const a = r.act as ActivityItem;
    // Approvals already show as the gate closing; keep the feed to what happened.
    if (a.kind === 'user' && a.text.startsWith('You approved')) continue;
    if (!a.agent || a.agent === 'user' || a.kind === 'system' || a.kind === 'gate') {
      if (only) continue;
      out.push({ kind: a.agent === 'user' ? 'user' : 'system', key: `a${a.id}`, at: a.at, text: a.text });
      cut();
      continue;
    }
    if (only && a.agent !== only) continue;
    const g = segment.get(a.agent);
    if (g) { g.items.push(a); g.at = a.at; }
    else {
      const ng: Extract<FeedEntry, { kind: 'group' }> = { kind: 'group', key: `g${a.id}`, at: a.at, agent: a.agent, items: [a] };
      segment.set(a.agent, ng);
      out.push(ng);
    }
  }
  return out.slice(-200);
}
