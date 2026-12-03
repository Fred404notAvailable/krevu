import { useState, type ReactNode } from 'react';
import { useNavigate } from 'react-router';
import { useApi, type StartBlock } from '../../api';
import { Button } from '../../components/Button';
import { ParticleRim, StatusDot } from '../../particles/ParticleSurface';
import { useWorkspace } from './store';

interface PromptBoxProps {
  label: string;
  placeholder: string;
  submitLabel: string;
  onSubmit: (text: string) => Promise<boolean> | boolean;
  disabled?: boolean;
  id?: string;
  /** Use the shared draft (the empty Workspace's prompt survives a blocked start). */
  shared?: boolean;
  autoFocus?: boolean;
}

/**
 * The prompt box. One line until focused, then up to 6 lines. Enter sends,
 * Shift+Enter adds a line. Its rim shows only while it is focused: the focused
 * input is one of the few things that earns a rim (CLAUDE.md rule 1).
 */
export function PromptBox({ label, placeholder, submitLabel, onSubmit, disabled, id = 'prompt', shared = false, autoFocus }: PromptBoxProps) {
  const sharedDraft = useWorkspace((s) => s.draft);
  const setShared = useWorkspace((s) => s.setDraft);
  const [local, setLocal] = useState('');
  const text = shared ? sharedDraft : local;
  const setText = shared ? setShared : setLocal;
  const [busy, setBusy] = useState(false);
  const [focused, setFocused] = useState(false);
  const open = focused || text.includes('\n');
  const lines = text.split('\n').length;

  const send = async () => {
    const t = text.trim();
    if (!t || busy || disabled) return;
    setBusy(true);
    const ok = await onSubmit(t);
    setBusy(false);
    if (ok) setText('');
  };

  return (
    <div
      className="relative rounded-[12px] bg-graphite"
      onFocus={() => setFocused(true)}
      onBlur={(e) => { if (!e.currentTarget.contains(e.relatedTarget as Node | null)) setFocused(false); }}
    >
      {focused && <ParticleRim radius={12} aria-hidden="true" className="pointer-events-none absolute inset-0" />}
      <label htmlFor={id} className="sr-only">{label}</label>
      <div className="relative flex items-end gap-2 p-2">
        <textarea
          id={id}
          rows={open ? Math.min(6, Math.max(3, lines)) : 1}
          value={text}
          disabled={disabled}
          autoFocus={autoFocus}
          placeholder={placeholder}
          aria-describedby={`${id}-hint`}
          onChange={(e) => setText(e.target.value)}
          onKeyDown={(e) => {
            if (e.key === 'Enter' && !e.shiftKey && !e.nativeEvent.isComposing) { e.preventDefault(); void send(); }
          }}
          className="block min-h-7 min-w-0 flex-1 resize-none rounded-[8px] bg-transparent px-2 py-1 text-[14px] leading-5 text-bone placeholder:text-mute disabled:text-mute"
        />
        <Button size="sm" variant={text.trim() ? 'primary' : 'secondary'} rim={false} disabled={disabled || busy || !text.trim()} onClick={() => void send()}>
          {submitLabel}
        </Button>
      </div>
      <p id={`${id}-hint`} className={`relative m-0 px-4 pb-2 text-[12px] leading-4 text-mute ${open ? '' : 'sr-only'}`}>Enter to send · Shift+Enter for a new line</p>
    </div>
  );
}

function Notice({ tone, children, actions }: { tone: 'caution' | 'fail' | 'signal'; children: ReactNode; actions?: ReactNode }) {
  return (
    <div role="alert" className="flex flex-wrap items-start gap-3 rounded-[10px] bg-graphite px-4 py-3 text-[13px] leading-5 text-bone">
      <StatusDot tone={tone} className="mt-0.5 h-4 w-4" />
      <div className="min-w-0 flex-1">{children}</div>
      {actions && <div className="flex flex-wrap items-center gap-3">{actions}</div>}
    </div>
  );
}

/** Why a run could not start, and the next action. Words from the UX plan's States table. */
export function StartBlocked({ reason, onRetry }: { reason: StartBlock; onRetry: () => void }) {
  const navigate = useNavigate();
  const api = useApi();
  const [checking, setChecking] = useState(false);
  if (reason === 'docker') {
    return (
      <Notice tone="caution" actions={<>
        <Button size="sm" disabled={checking} onClick={async () => { setChecking(true); const r = await api.settings.checkDocker(); setChecking(false); if (r.running) onRetry(); }}>{checking ? 'Checking…' : 'Retry'}</Button>
        <a className="rounded text-[13px] text-bone underline underline-offset-4" href="https://docs.docker.com/desktop/" target="_blank" rel="noreferrer">Fix guide</a>
      </>}>
        <p className="m-0">Docker isn't running.</p>
        <p className="m-0 mt-0.5 text-mute">Runs are blocked until it starts. The editor still works, and your prompt is kept as a draft.</p>
      </Notice>
    );
  }
  if (reason === 'no-key') {
    return (
      <Notice tone="caution" actions={<Button size="sm" onClick={() => navigate('/settings#models')}>Open Settings</Button>}>
        <p className="m-0">Add a DeepSeek API key to start.</p>
        <p className="m-0 mt-0.5 text-mute">Runs use DeepSeek; a key filed under another provider does not count. Your prompt is kept as a draft.</p>
      </Notice>
    );
  }
  if (reason === 'offline') {
    return (
      <Notice tone="caution" actions={<Button size="sm" onClick={onRetry}>Retry</Button>}>
        <p className="m-0">Can't reach the model API.</p>
        <p className="m-0 mt-0.5 text-mute">The editor, the terminal and your chats still work offline. Your prompt is kept as a draft.</p>
      </Notice>
    );
  }
  return (
    <Notice tone="caution">
      <p className="m-0">Folder not found.</p>
      <p className="m-0 mt-0.5 text-mute">Locate the project folder to run in this chat.</p>
    </Notice>
  );
}
