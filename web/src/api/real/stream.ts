/**
 * One run's event stream from the API: WS /api/runs/{id}/stream?afterSeq=n.
 *
 * The stream keeps the last seq it applied. Every (re)connect asks for the events
 * after it, so nothing is lost; an event at or below it is a repeat and is dropped;
 * an event that skips ahead means something was missed, so the gap is fetched over
 * REST before going on. Events therefore reach `onEvents` once each, in seq order.
 */
import type { RunEvent } from '../events.ts';

export interface SequencedEvent {
  seq: number;
  event: RunEvent;
}

/** The part of WebSocket the stream uses (a fake in tests). */
export interface SocketLike {
  onmessage: ((e: { data: unknown }) => void) | null;
  onclose: ((e?: unknown) => void) | null;
  onerror: ((e?: unknown) => void) | null;
  close(): void;
}

export interface StreamDeps {
  connect(runId: string, afterSeq: number): SocketLike;
  /** GET /api/runs/{id}/events?afterSeq=n */
  fetchAfter(runId: string, afterSeq: number): Promise<SequencedEvent[]>;
  schedule?: (fn: () => void, ms: number) => unknown;
}

export class RunStream {
  lastSeq = 0;
  private socket: SocketLike | null = null;
  private closed = false;
  private retryMs = 250;
  private catchingUp: Promise<void> | null = null;
  private pending: SequencedEvent[] = [];

  readonly runId: string;
  private readonly deps: StreamDeps;
  private readonly onEvents: (events: RunEvent[]) => void;

  constructor(runId: string, deps: StreamDeps, onEvents: (events: RunEvent[]) => void) {
    this.runId = runId;
    this.deps = deps;
    this.onEvents = onEvents;
  }

  open() {
    if (this.closed || this.socket) return;
    const s = this.deps.connect(this.runId, this.lastSeq);
    this.socket = s;
    s.onmessage = (m) => {
      this.retryMs = 250;
      this.receive([JSON.parse(String(m.data)) as SequencedEvent]);
    };
    s.onerror = () => { /* onclose follows */ };
    s.onclose = () => {
      if (this.socket !== s) return;
      this.socket = null;
      if (this.closed) return;
      const wait = this.retryMs;
      this.retryMs = Math.min(this.retryMs * 2, 5000);
      (this.deps.schedule ?? ((fn, ms) => setTimeout(fn, ms)))(() => this.open(), wait);
    };
  }

  close() {
    this.closed = true;
    const s = this.socket;
    this.socket = null;
    s?.close();
  }

  /** Apply events in order: drop repeats, fill gaps over REST first. */
  receive(batch: SequencedEvent[]) {
    this.pending.push(...batch);
    if (this.catchingUp) return;
    this.drain();
  }

  private drain() {
    this.pending.sort((a, b) => a.seq - b.seq);
    const ready: RunEvent[] = [];
    while (this.pending.length) {
      const next = this.pending[0];
      if (next.seq <= this.lastSeq) { this.pending.shift(); continue; }        // a repeat
      if (next.seq > this.lastSeq + 1) {                                       // a gap: fetch it
        this.flush(ready);
        const want = this.lastSeq + 1;
        this.catchingUp = this.deps.fetchAfter(this.runId, this.lastSeq).then(
          (missed) => {
            this.catchingUp = null;
            this.pending.push(...missed);
            // Only go on if the fetch filled the gap; otherwise the next message or reconnect tries again.
            if (missed.some((e) => e.seq === want)) this.drain();
          },
          () => { this.catchingUp = null; },
        );
        return;
      }
      this.pending.shift();
      this.lastSeq = next.seq;
      ready.push(next.event);
    }
    this.flush(ready);
  }

  private flush(ready: RunEvent[]) {
    if (ready.length) this.onEvents(ready.splice(0));
  }
}
