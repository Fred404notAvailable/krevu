import { useEffect, useRef } from 'react';
import { useApi } from '../../api';
import { isTyping } from '../../lib/keys';
import type { RunView } from '../runs/runView';
import { planDraft, useWorkspace } from './store';

/** Debounce edits so a burst of keystrokes is one change on the run's timeline. */
export function useDebouncedWrite(write: (path: string, content: string) => void, ms = 350) {
  const t = useRef(0);
  const pending = useRef<[string, string] | null>(null);
  useEffect(() => () => {
    window.clearTimeout(t.current);
    if (pending.current) write(...pending.current);
  }, [write]);
  return (path: string, content: string) => {
    pending.current = [path, content];
    window.clearTimeout(t.current);
    t.current = window.setTimeout(() => { pending.current = null; write(path, content); }, ms);
  };
}

/** Keyboard shortcuts for the open gate. */
export function useGateShortcuts(view: RunView | null) {
  const { runs } = useApi();
  useEffect(() => {
    const gate = view?.gate;
    if (!gate || !view) return;
    const onKey = (e: KeyboardEvent) => {
      if (e.ctrlKey || e.metaKey || e.altKey || isTyping(e) || document.querySelector('[aria-modal="true"]')) return;
      const ws = useWorkspace.getState();
      const k = e.key.toLowerCase();
      if (k === 'a') {
        e.preventDefault();
        const button = gate.kind === 'review' ? document.querySelector<HTMLButtonElement>('[data-testid="gate-approve"]') : null;
        if (button) { if (!button.disabled) button.click(); return; }
        runs.approve(view.runId, gate.gateId, gate.kind === 'plan' && ws.editingPlan ? ws.planDraft : undefined);
        ws.stopEditPlan();
      } else if (k === 'r') {
        e.preventDefault();
        ws.setRejecting(true);
        ws.setNarrowPane('run');
      } else if (k === 'e' && gate.kind === 'plan') {
        e.preventDefault();
        if (view.plan) ws.startEditPlan(planDraft(runs.planEditFormat, view.plan.markdown, view.plan.structured));
      }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [view, runs]);
}

