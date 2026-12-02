import { expect, test } from 'vitest';
import type { RunEvent } from '../events.ts';
import { RunStream, type SequencedEvent, type SocketLike } from './stream.ts';

const ev = (seq: number): SequencedEvent => ({ seq, event: { type: 'log', runId: 'r1', at: '', payload: { n: seq } } as unknown as RunEvent });
const seqs = (list: RunEvent[]) => list.map((e) => (e.payload as unknown as { n: number }).n);

class FakeSocket implements SocketLike {
  onmessage: SocketLike['onmessage'] = null;
  onclose: SocketLike['onclose'] = null;
  onerror: SocketLike['onerror'] = null;
  closed = false;
  send(e: SequencedEvent) { this.onmessage?.({ data: JSON.stringify(e) }); }
  drop() { this.onclose?.(); }
  close() { this.closed = true; }
}

function setup(server: SequencedEvent[]) {
  const sockets: { afterSeq: number; s: FakeSocket }[] = [];
  const timers: (() => void)[] = [];
  const fetched: number[] = [];
  const got: RunEvent[] = [];
  const stream = new RunStream('r1', {
    connect(_id, afterSeq) { const s = new FakeSocket(); sockets.push({ afterSeq, s }); return s; },
    async fetchAfter(_id, afterSeq) { fetched.push(afterSeq); return server.filter((e) => e.seq > afterSeq); },
    schedule: (fn) => timers.push(fn),
  }, (batch) => got.push(...batch));
  return { stream, sockets, timers, fetched, got };
}

test('reconnects with the last seq and drops repeats', () => {
  const all = [1, 2, 3, 4, 5].map(ev);
  const t = setup(all);
  t.stream.open();
  t.sockets[0].s.send(all[0]);
  t.sockets[0].s.send(all[1]);
  t.sockets[0].s.drop();
  expect(t.timers).toHaveLength(1);
  t.timers[0]();
  expect(t.sockets[1].afterSeq).toBe(2);
  // The server may send 2 again around the reconnect: it is dropped.
  for (const e of [all[1], all[2], all[3], all[4]]) t.sockets[1].s.send(e);
  expect(seqs(t.got)).toEqual([1, 2, 3, 4, 5]);
});

test('fills a gap over REST before going on', async () => {
  const all = [1, 2, 3, 4, 5, 6].map(ev);
  const t = setup(all);
  t.stream.open();
  t.sockets[0].s.send(all[0]);
  t.sockets[0].s.send(all[4]); // 2-4 missed
  t.sockets[0].s.send(all[5]);
  expect(seqs(t.got)).toEqual([1]);
  await Promise.resolve();
  await Promise.resolve();
  expect(t.fetched).toEqual([1]);
  expect(seqs(t.got)).toEqual([1, 2, 3, 4, 5, 6]);
  expect(t.stream.lastSeq).toBe(6);
});

test('backs off between reconnects and stops after close', () => {
  const t = setup([]);
  t.stream.open();
  t.sockets[0].s.drop();
  t.timers.shift()!();
  t.sockets[1].s.drop();
  expect(t.timers).toHaveLength(1);
  t.stream.close();
  t.timers.shift()!();
  expect(t.sockets).toHaveLength(2);
});
