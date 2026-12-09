/** Extract unique @path mentions (at start or after whitespace, ignoring email addresses). */
export function extractMentions(text: string): string[] {
  const out: string[] = [];
  const seen = new Set<string>();
  const re = /(?:^|\s)@([^\s]+)/g;
  for (const m of text.matchAll(re)) {
    const raw = m[1].replace(/[),.;!?]+$/, '');
    if (raw && !seen.has(raw)) {
      seen.add(raw);
      out.push(raw);
    }
  }
  return out;
}

/** Find active @query token right before cursor, or null. */
export function activeMentionQuery(text: string, cursor: number): { start: number; query: string } | null {
  const before = text.slice(0, cursor);
  const m = /(?:^|\s)@([^\s@]*)$/.exec(before);
  if (!m) return null;
  const atIdx = before.lastIndexOf('@');
  return { start: atIdx, query: m[1] };
}
