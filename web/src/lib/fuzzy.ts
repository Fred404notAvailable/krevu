/** Subsequence fuzzy match: "usts" matches "users.test.ts". Lower is better; -1 is no match. */
export function fuzzyScore(query: string, text: string): number {
  const q = query.toLowerCase().replace(/\s+/g, ''), t = text.toLowerCase();
  if (!q) return 0;
  let ti = 0, score = 0, last = -1;
  for (const ch of q) {
    const i = t.indexOf(ch, ti);
    if (i < 0) return -1;
    score += last >= 0 ? i - last - 1 : i;
    last = i;
    ti = i + 1;
  }
  // Prefer matches in the file name over the folder.
  return score + (t.lastIndexOf('/') > last ? 20 : 0);
}

export function fuzzyFilter<T>(items: ReadonlyArray<T>, query: string, key: (t: T) => string): T[] {
  if (!query.trim()) return [...items];
  return items
    .map((it) => ({ it, s: fuzzyScore(query, key(it)) }))
    .filter((x) => x.s >= 0)
    .sort((a, b) => a.s - b.s)
    .map((x) => x.it);
}

/** Search every file for a plain-text query. */
export function searchFiles(files: ReadonlyArray<{ path: string; content: string }>, query: string, limit = 200) {
  const q = query.trim().toLowerCase();
  const out: Array<{ path: string; line: number; text: string }> = [];
  if (q.length < 2) return out;
  for (const f of files) {
    f.content.split('\n').forEach((text, i) => {
      if (out.length < limit && text.toLowerCase().includes(q)) out.push({ path: f.path, line: i + 1, text: text.trim() });
    });
  }
  return out;
}
