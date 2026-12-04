import type { ChatSummary } from '../../api';
import { unifiedDiff } from '../../lib/diff';
import { duration, money } from '../../lib/format';
import type { RunView } from '../runs/runView';

/** The markdown report for Export: summary, files with diffs, tests and the timeline. */
export function runReport(chat: ChatSummary, v: RunView): string {
  const s = v.finished;
  const lines = [
    `# ${chat.title}`,
    '',
    `Project: ${chat.projectName} · Prompt: "${v.prompt}"`,
    '',
    '## Summary',
    s ? `- ${s.filesChanged} files changed\n- ${s.testsPassing} of ${s.testsTotal} tests passing\n- Cost ${money(s.cost)}\n- Time ${duration(s.durationMs)}` : `- Status: ${v.status}`,
    '',
    '## Files',
  ];
  for (const [path, f] of Object.entries(v.files)) {
    lines.push('', `### ${path}`, '', '```diff', unifiedDiff(path, f.original, f.current), '```');
  }
  if (v.acknowledgements.length) {
    lines.push('', '## Accepted security findings', ...v.acknowledgements.map((a) => `- ${a.id}: ${a.reason}`));
  }
  lines.push('', '## Tests', ...v.tests.map((t) => `- ${t.status === 'pass' ? 'Passed' : t.status === 'fail' ? 'Failed' : 'Pending'}: ${t.name}`));
  lines.push('', '## Timeline', ...v.activity.map((a) => `- ${new Date(a.at).toISOString().slice(11, 19)} ${a.text}`), '');
  return lines.join('\n');
}

/** Hand the viewer a file to save (stays on this machine). */
export function download(name: string, text: string, type = 'text/markdown') {
  const url = URL.createObjectURL(new Blob([text], { type }));
  const a = document.createElement('a');
  a.href = url;
  a.download = name;
  document.body.appendChild(a);
  a.click();
  a.remove();
  window.setTimeout(() => URL.revokeObjectURL(url), 1000);
}

export const slug = (s: string) => s.toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-|-$/g, '').slice(0, 48) || 'chat';
