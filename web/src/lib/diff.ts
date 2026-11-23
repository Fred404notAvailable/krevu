/** Line diffs for patches, the review gate and the IDE's gutter marks. */

export type DiffOp = { kind: 'same' | 'add' | 'del'; text: string; oldLine?: number; newLine?: number };

/** Longest-common-subsequence line diff. Fine for the small files a run touches. */
export function diffLines(before: string, after: string): DiffOp[] {
  const a = before === '' ? [] : before.split('\n');
  const b = after === '' ? [] : after.split('\n');
  const n = a.length, m = b.length;
  const L: Uint16Array[] = Array.from({ length: n + 1 }, () => new Uint16Array(m + 1));
  for (let i = n - 1; i >= 0; i--) {
    for (let j = m - 1; j >= 0; j--) L[i][j] = a[i] === b[j] ? L[i + 1][j + 1] + 1 : Math.max(L[i + 1][j], L[i][j + 1]);
  }
  const ops: DiffOp[] = [];
  let i = 0, j = 0;
  while (i < n || j < m) {
    if (i < n && j < m && a[i] === b[j]) { ops.push({ kind: 'same', text: a[i], oldLine: i + 1, newLine: j + 1 }); i++; j++; }
    else if (j < m && (i >= n || L[i][j + 1] >= L[i + 1][j])) { ops.push({ kind: 'add', text: b[j], newLine: j + 1 }); j++; }
    else { ops.push({ kind: 'del', text: a[i], oldLine: i + 1 }); i++; }
  }
  return ops;
}

/** A unified diff with 2 lines of context, as text. */
export function unifiedDiff(path: string, before: string | null, after: string, context = 2): string {
  const ops = diffLines(before ?? '', after);
  const changed = ops.map((o) => o.kind !== 'same');
  const keep = ops.map((_, k) => {
    for (let d = -context; d <= context; d++) if (changed[k + d]) return true;
    return false;
  });
  const out = [before === null ? `--- /dev/null` : `--- a/${path}`, `+++ b/${path}`];
  let last = -2;
  ops.forEach((o, k) => {
    if (!keep[k]) return;
    if (k !== last + 1) out.push(`@@ line ${o.newLine ?? o.oldLine ?? 1} @@`);
    out.push(`${o.kind === 'add' ? '+' : o.kind === 'del' ? '-' : ' '}${o.text}`);
    last = k;
  });
  return out.join('\n');
}

/** Line numbers (1-based, in `after`) that were added or changed. */
export function changedLines(before: string | null, after: string): number[] {
  if (before === null) return after.split('\n').map((_, k) => k + 1);
  return diffLines(before, after).filter((o) => o.kind === 'add').map((o) => o.newLine as number);
}

export function countChanges(before: string | null, after: string): { added: number; removed: number } {
  const ops = diffLines(before ?? '', after);
  return { added: ops.filter((o) => o.kind === 'add').length, removed: ops.filter((o) => o.kind === 'del').length };
}
