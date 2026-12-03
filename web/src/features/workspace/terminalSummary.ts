import type { Tone } from '../../particles/surfaceEngine';
import type { RunView } from '../runs/runView';

/** The words and dot the collapsed terminal bar shows. */
export function terminalSummary(v: RunView | null): { tone: Tone | null; text: string } {
  if (!v) return { tone: null, text: 'Logs appear here when a run starts.' };
  const total = v.tests.length;
  const failing = v.tests.filter((t) => t.status === 'fail').length;
  const passing = v.tests.filter((t) => t.status === 'pass').length;
  if (v.status === 'healing' && failing) return { tone: 'caution', text: `${failing} failed · healing${v.heal ? `, attempt ${v.heal.attempt} of ${v.heal.max}` : ''}` };
  if (v.status === 'handback') return { tone: 'fail', text: `${failing || 1} failed · ${v.handback?.reason === 'stopped' ? 'healing stopped' : v.handback?.reason === 'rounds' ? `all ${v.handback.attempts} Developer rounds used` : `healing gave up after ${v.handback?.attempts ?? 5} attempts`}` };
  if (total && v.tests.some((t) => t.status === 'pending')) return { tone: 'caution', text: 'Running tests…' };
  if (total && passing === total) return { tone: 'pass', text: `${passing} of ${total} tests passing` };
  if (total && failing) return { tone: 'fail', text: `${failing} of ${total} tests failing` };
  const last = v.logs.at(-1);
  return { tone: null, text: last ? `${v.logs.length} log lines · ${last.text.split('\n')[0]}` : 'No output yet.' };
}

