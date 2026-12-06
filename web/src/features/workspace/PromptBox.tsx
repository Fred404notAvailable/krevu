import { useEffect, useRef, useState, type ReactNode } from 'react';
import { useNavigate } from 'react-router';
import { useApi, useSettings, type ProjectMentionEntry, type StartBlock } from '../../api';
import { mentionPathProblem } from '../../api/mock/mockProjects';
import { Button } from '../../components/Button';
import { ParticleRim, StatusDot } from '../../particles/ParticleSurface';
import { useWorkspace } from './store';
import { activeMentionQuery, extractMentions } from './mentions';
import type { StartPromptExtras } from './useStartRun';

interface PromptBoxProps {
  label: string;
  placeholder: string;
  submitLabel: string;
  onSubmit: (text: string, extras?: StartPromptExtras) => Promise<boolean> | boolean;
  disabled?: boolean;
  id?: string;
  /** Use the shared draft (the empty Workspace's prompt survives a blocked start). */
  shared?: boolean;
  autoFocus?: boolean;
}

/**
 * The prompt box. One line until focused, then up to 6 lines. Enter sends,
 * Shift+Enter adds a line. Typing `@` opens project file/folder mentions.
 */
export function PromptBox({ label, placeholder, submitLabel, onSubmit, disabled, id = 'prompt', shared = false, autoFocus }: PromptBoxProps) {
  const api = useApi();
  const settings = useSettings();
  const sharedDraft = useWorkspace((s) => s.draft);
  const setShared = useWorkspace((s) => s.setDraft);
  const [local, setLocal] = useState('');
  const text = shared ? sharedDraft : local;
  const setText = shared ? setShared : setLocal;
  const [busy, setBusy] = useState(false);
  const [focused, setFocused] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [mentionAt, setMentionAt] = useState<{ start: number; query: string } | null>(null);
  const [mentionEnd, setMentionEnd] = useState(0);
  const [candidates, setCandidates] = useState<ProjectMentionEntry[]>([]);
  const [activeIdx, setActiveIdx] = useState(0);
  const areaRef = useRef<HTMLTextAreaElement>(null);

  const open = focused || text.includes('\n');
  const lines = text.split('\n').length;

  useEffect(() => {
    const pid = settings.projectId;
    if (!mentionAt || !pid) { return undefined; }
    let alive = true;
    api.projects.searchFiles(pid, mentionAt.query).then((res) => {
      if (!alive) return;
      setCandidates(res.entries);
      setActiveIdx(0);
    }).catch(() => { if (alive) setCandidates([]); });
    return () => { alive = false; };
  }, [api, settings.projectId, mentionAt]);

  const showMenu = focused && mentionAt !== null && candidates.length > 0;

  const pickMention = (entry: ProjectMentionEntry) => {
    if (!mentionAt) return;
    const prefix = text.slice(0, mentionAt.start);
    const suffix = text.slice(mentionEnd);
    const inserted = `@${entry.path}${suffix.startsWith(' ') ? '' : ' '}`;
    const next = `${prefix}${inserted}${suffix}`;
    setText(next);
    setMentionAt(null);
    setCandidates([]);
    setError(null);
    const pos = prefix.length + inserted.length;
    requestAnimationFrame(() => {
      areaRef.current?.focus();
      areaRef.current?.setSelectionRange(pos, pos);
    });
  };

  const send = async () => {
    const t = text.trim();
    if (!t || busy || disabled) return;
    const mentions = extractMentions(t);
    for (const m of mentions) {
      const bad = mentionPathProblem(m);
      if (bad) { setError(bad); return; }
    }
    setError(null);
    setBusy(true);
    try {
      const ok = await onSubmit(t, mentions.length ? { mentions } : undefined);
      if (ok) {
        setText('');
        setMentionAt(null);
        setCandidates([]);
      }
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  };

  return (
    <div
      className="relative rounded-[12px] bg-graphite"
      onFocus={() => setFocused(true)}
      onBlur={(e) => {
        if (!e.currentTarget.contains(e.relatedTarget as Node | null)) {
          setFocused(false);
          setMentionAt(null);
        }
      }}
    >
      {focused && <ParticleRim radius={12} aria-hidden="true" className="pointer-events-none absolute inset-0" />}
      {showMenu && (
        <ul
          role="listbox"
          aria-label="Project files and folders"
          data-testid="mention-menu"
          className="absolute bottom-full left-0 right-0 z-20 mb-2 max-h-56 overflow-y-auto rounded-[10px] border border-line bg-ink p-1 shadow-lg"
        >
          {candidates.map((c, idx) => (
            <li key={`${c.kind}:${c.path}`} role="option" aria-selected={idx === activeIdx}>
              <button
                type="button"
                onMouseDown={(e) => { e.preventDefault(); pickMention(c); }}
                className={`flex w-full items-center justify-between rounded-[7px] px-2.5 py-1.5 text-left font-mono text-[12px] ${idx === activeIdx ? 'bg-graphite text-bone' : 'text-mute hover:text-bone'}`}
              >
                <span className="truncate">{c.path}{c.kind === 'folder' ? '/' : ''}</span>
                <span className="ml-2 shrink-0 text-[10px] uppercase text-mute">{c.kind}</span>
              </button>
            </li>
          ))}
        </ul>
      )}
      <label htmlFor={id} className="sr-only">{label}</label>
      <div className="relative flex items-end gap-2 p-2">
        <textarea
          ref={areaRef}
          id={id}
          rows={open ? Math.min(6, Math.max(3, lines)) : 1}
          value={text}
          disabled={disabled}
          autoFocus={autoFocus}
          placeholder={placeholder}
          aria-describedby={`${id}-hint`}
          onChange={(e) => {
            const val = e.target.value;
            const cur = e.target.selectionStart ?? val.length;
            setText(val);
            setError(null);
            const active = activeMentionQuery(val, cur);
            setMentionAt(active);
            setMentionEnd(cur);
            if (!active) setCandidates([]);
          }}
          onKeyDown={(e) => {
            if (showMenu) {
              if (e.key === 'ArrowDown') { e.preventDefault(); setActiveIdx((i) => (i + 1) % candidates.length); return; }
              if (e.key === 'ArrowUp') { e.preventDefault(); setActiveIdx((i) => (i - 1 + candidates.length) % candidates.length); return; }
              if ((e.key === 'Enter' && !e.shiftKey) || e.key === 'Tab') { e.preventDefault(); pickMention(candidates[activeIdx]); return; }
              if (e.key === 'Escape') { e.preventDefault(); setMentionAt(null); setCandidates([]); return; }
            }
            if (e.key === 'Enter' && !e.shiftKey && !e.nativeEvent.isComposing) { e.preventDefault(); void send(); }
          }}
          className="block min-h-7 min-w-0 flex-1 resize-none rounded-[8px] bg-transparent px-2 py-1 text-[14px] leading-5 text-bone placeholder:text-mute disabled:text-mute"
        />
        <Button size="sm" variant={text.trim() ? 'primary' : 'secondary'} rim={false} disabled={disabled || busy || !text.trim()} onClick={() => void send()}>
          {submitLabel}
        </Button>
      </div>
      {error && (
        <p role="alert" data-testid="prompt-error" className="relative m-0 px-4 pb-2 text-[12px] leading-4 text-fail">
          {error}
        </p>
      )}
      <p id={`${id}-hint`} className={`relative m-0 px-4 pb-2 text-[12px] leading-4 text-mute ${open ? '' : 'sr-only'}`}>Enter to send · Shift+Enter for a new line · @ to mention a file</p>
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
