import type { AgentId, ChatMessage, DeveloperSubagent } from '../../api';
import type { ActivityItem } from '../runs/runView';

export type FeedEntry =
  | { kind: 'user'; key: string; at: number; text: string }
  | { kind: 'system'; key: string; at: number; text: string }
  | { kind: 'group'; key: string; at: number; agent: AgentId; subagent?: DeveloperSubagent; items: ActivityItem[] };

/**
 * The activity feed, grouped (density brief, step 7):
 * - your messages stay as bubbles;
 * - crew and system lines ("Run started.", "Plan ready for your review.") are quiet one-liners;
 * - agent steps between two such lines are grouped by agent (and, for the Developer, by subagent),
 *   in the order each first appears, so subagents building in parallel read as separate groups,
 *   not as a stream of interleaved lines.
 */
export function buildFeed(messages: ReadonlyArray<ChatMessage>, activity: ReadonlyArray<ActivityItem>, only: AgentId | null = null): FeedEntry[] {
  type Raw = { at: number; order: number; msg?: ChatMessage; act?: ActivityItem };
  const raw: Raw[] = [
    ...messages.map((m, i) => ({ at: m.at, order: i, msg: m })),
    ...activity.map((a, i) => ({ at: a.at, order: 1e6 + i, act: a })),
  ].sort((x, y) => x.at - y.at || x.order - y.order);

  const out: FeedEntry[] = [];
  let segment = new Map<string, Extract<FeedEntry, { kind: 'group' }>>();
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
    const who = `${a.agent}/${a.subagent ?? ''}`;
    const g = segment.get(who);
    if (g) { g.items.push(a); g.at = a.at; }
    else {
      const ng: Extract<FeedEntry, { kind: 'group' }> = { kind: 'group', key: `g${a.id}`, at: a.at, agent: a.agent, subagent: a.subagent, items: [a] };
      segment.set(who, ng);
      out.push(ng);
    }
  }
  return out.slice(-200);
}
