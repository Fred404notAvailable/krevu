const SLASH_TOKEN = /(?:^|\s)\/([a-z0-9-]*)$/;
const PLACEHOLDER = /\{([a-zA-Z_][a-zA-Z0-9_]{0,31})\}/g;

/** Returns the active `/query` immediately before the cursor, or null if not inside a slash trigger. */
export function activeSlashQuery(text: string, cursor: number): { start: number; query: string } | null {
  const before = text.slice(0, cursor);
  const m = SLASH_TOKEN.exec(before);
  if (!m) return null;
  const slashOffset = before.lastIndexOf('/');
  return { start: slashOffset, query: m[1] };
}

/** Extract unique placeholder names like `file` from `{file}` in a template body. */
export function extractPlaceholders(body: string): string[] {
  const seen = new Set<string>();
  for (const m of body.matchAll(PLACEHOLDER)) seen.add(m[1]);
  return [...seen];
}

/** Plain-text substitution for named `{placeholder}` tokens (never evaluates expressions). */
export function fillTemplate(body: string, values: Record<string, string>): string {
  return body.replace(PLACEHOLDER, (full, name: string) => (name in values ? values[name] : full));
}
