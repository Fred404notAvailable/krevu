import type { ReactNode } from 'react';

/** Inline `code` and **bold**; everything else stays plain text (no HTML is ever injected). */
function inline(text: string): ReactNode[] {
  const out: ReactNode[] = [];
  const re = /(`[^`]+`|\*\*[^*]+\*\*)/g;
  let last = 0, m: RegExpExecArray | null, k = 0;
  while ((m = re.exec(text))) {
    if (m.index > last) out.push(text.slice(last, m.index));
    const t = m[0];
    out.push(t.startsWith('`')
      ? <code key={k++} className="rounded bg-graphite px-1 py-px font-mono text-[12px]">{t.slice(1, -1)}</code>
      : <strong key={k++} className="font-semibold">{t.slice(2, -2)}</strong>);
    last = m.index + t.length;
  }
  if (last < text.length) out.push(text.slice(last));
  return out;
}

/**
 * A small, safe Markdown renderer for plans and reports. Type follows the
 * Workspace scale: title 16/24, section 14/20, body 13/20, all Instrument Sans;
 * only inline code is mono.
 */
export function Markdown({ source }: { source: string }) {
  const blocks: ReactNode[] = [];
  const lines = source.split('\n');
  let i = 0, k = 0;
  while (i < lines.length) {
    const l = lines[i];
    if (l.startsWith('```')) {
      const body: string[] = [];
      i++;
      while (i < lines.length && !lines[i].startsWith('```')) body.push(lines[i++]);
      i++;
      blocks.push(<pre key={k++} className="my-3 overflow-x-auto rounded-[8px] bg-graphite p-3 font-mono text-[12px] leading-5">{body.join('\n')}</pre>);
      continue;
    }
    const h = /^(#{1,3})\s+(.*)$/.exec(l);
    if (h) {
      blocks.push(h[1].length === 1
        ? <h3 key={k++} className="mb-1 mt-0 text-[16px] font-semibold leading-6 text-bone">{inline(h[2])}</h3>
        : <h4 key={k++} className="mb-1 mt-4 text-[14px] font-semibold leading-5 text-bone">{inline(h[2])}</h4>);
      i++;
      continue;
    }
    if (l.startsWith('- ')) {
      const items: string[] = [];
      while (i < lines.length && lines[i].startsWith('- ')) items.push(lines[i++].slice(2));
      blocks.push(<ul key={k++} className="my-1 list-disc space-y-1 pl-5 text-[13px] leading-5 text-bone marker:text-mute">{items.map((t, j) => <li key={j}>{inline(t)}</li>)}</ul>);
      continue;
    }
    if (l.startsWith('> ')) {
      const q: string[] = [];
      while (i < lines.length && lines[i].startsWith('> ')) q.push(lines[i++].slice(2));
      blocks.push(<blockquote key={k++} className="my-2 border-l-2 border-line pl-3 text-[13px] leading-5 text-mute">{inline(q.join(' '))}</blockquote>);
      continue;
    }
    if (l.trim()) blocks.push(<p key={k++} className="my-1 text-[13px] leading-5 text-mute">{inline(l)}</p>);
    i++;
  }
  return <div className="max-w-[72ch]">{blocks}</div>;
}
