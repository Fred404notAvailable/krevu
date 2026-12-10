import { lazy, Suspense, useEffect, useState, type ReactNode } from 'react';
import { useLocation, useNavigate } from 'react-router';
import { AGENTS, MODEL_CHOICES, useApi, useSettings, type DevSwitches, type HookSpec, type UserRole, type UserSummary } from '../../api';
import { Button } from '../../components/Button';
import { Dialog } from '../../components/Dialog';
import { Loading } from '../../components/Loading';
import { PasswordField } from '../../components/auth/Field';
import { toast } from '../../components/toast';
import { ParticleRim } from '../../particles/ParticleSurface';
import { mask, money } from '../../lib/format';
import { TopBarContent } from '../shell/TopBar';
import { ProviderNote } from './ProviderNote';
import { TemplatesSection } from './TemplatesSection';
import { ApprovalRulesSection } from './ApprovalRulesSection';
import { useWorkspace } from '../workspace/store';

const CodeEditor = lazy(() => import('../editor/CodeEditor').then((m) => ({ default: m.CodeEditor })));

function Section({ id, title, intro, children }: { id: string; title: string; intro: string; children: ReactNode }) {
  return (
    <ParticleRim radius={14} as="section" aria-labelledby={`${id}-title`} id={id} className="scroll-mt-4 bg-ink p-5">
      <h2 id={`${id}-title`} className="m-0 text-[17px]">{title}</h2>
      <p className="mt-1 text-sm text-mute">{intro}</p>
      <div className="mt-4">{children}</div>
    </ParticleRim>
  );
}

/** An on/off switch with its label and a line of explanation. */
export function Toggle({ id, label, detail, checked, disabled, onChange }: { id: string; label: string; detail?: string; checked: boolean; disabled?: boolean; onChange: (v: boolean) => void }) {
  return (
    <div className="flex items-start gap-3 py-2">
      <button
        id={id}
        type="button"
        role="switch"
        aria-checked={checked}
        aria-describedby={detail ? `${id}-detail` : undefined}
        disabled={disabled}
        onClick={() => onChange(!checked)}
        className={`relative mt-0.5 h-6 w-10 shrink-0 rounded-full transition-colors disabled:opacity-60 ${checked ? 'bg-bone' : 'bg-line'}`}
      >
        <span className={`absolute top-1 h-4 w-4 rounded-full transition-[left] ${checked ? 'left-5 bg-ink' : 'left-1 bg-mute'}`} />
        <span className="sr-only">{label}</span>
      </button>
      <label htmlFor={id} className="min-w-0 flex-1 cursor-pointer">
        <span className="block text-sm text-bone">{label} <span className="text-mute">· {checked ? 'On' : 'Off'}</span></span>
        {detail && <span id={`${id}-detail`} className="block text-[13px] text-mute">{detail}</span>}
      </label>
    </div>
  );
}

const DEV: ReadonlyArray<{ key: keyof DevSwitches; label: string; detail: string }> = [
  { key: 'dockerDown', label: 'Docker down', detail: 'Setup, Sandbox and new runs show "Docker isn\'t running."' },
  { key: 'noModelKey', label: 'No model key', detail: 'New runs show "Add a DeepSeek API key to start."' },
  { key: 'healingExhausted', label: 'Healing exhausted', detail: 'Every heal attempt fails, so the run hands back to you after 5.' },
  { key: 'slowMode', label: 'Slow mode', detail: 'Every simulated step takes three times as long.' },
  { key: 'modelApiOffline', label: 'Model API offline', detail: 'New runs show the connection-lost state.' },
];

/** Settings (M1): models and keys, approvals, cost cap, and the simulator switches. */
export function SettingsPage() {
  const api = useApi();
  const s = useSettings();
  const navigate = useNavigate();
  const { hash } = useLocation();
  const [key, setKey] = useState('');
  const [provider, setProvider] = useState('DeepSeek');
  const [keyBusy, setKeyBusy] = useState(false);
  const session = api.auth.current();
  const canManageKeys = !session?.role || session.role === 'admin';
  const [cap, setCap] = useState(String(s.costCap));
  const [capErr, setCapErr] = useState<string | undefined>();
  const [confirmReset, setConfirmReset] = useState(false);
  const [notesDraft, setNotesDraft] = useState('');
  const [notesSaved, setNotesSaved] = useState('');
  const [loadedFor, setLoadedFor] = useState<string | null | undefined>(undefined);
  const [notesBusy, setNotesBusy] = useState(false);
  const notesLoaded = loadedFor === (s.projectId ?? null);

  useEffect(() => { document.title = 'Settings – Krevu'; }, []);
  useEffect(() => {
    if (hash) document.getElementById(hash.slice(1))?.scrollIntoView({ block: 'start' });
  }, [hash]);
  useEffect(() => {
    let alive = true;
    const pid = s.projectId ?? null;
    if (!pid) {
      Promise.resolve().then(() => {
        if (!alive) return;
        setNotesDraft('');
        setNotesSaved('');
        setLoadedFor(null);
      });
      return () => { alive = false; };
    }
    api.projects.notes(pid).then((n) => {
      if (!alive) return;
      setNotesDraft(n.content);
      setNotesSaved(n.content);
      setLoadedFor(pid);
    }).catch(() => { if (alive) setLoadedFor(pid); });
    return () => { alive = false; };
  }, [api, s.projectId]);

  return (
    <div className="h-full overflow-y-auto">
      <TopBarContent><span className="font-mono text-[13px] text-mute">Settings</span></TopBarContent>
      <div className="mx-auto flex max-w-[760px] flex-col gap-4 p-4 min-[900px]:p-6">
        <div>
          <h1 className="m-0 text-xl">Settings</h1>
          <p className="mt-1 text-mute">Everything here is stored on this machine.</p>
        </div>

        <Section id="models" title="Models and keys" intro="Choose a model for each agent. Keys stay on this machine and are shown masked.">
          <div className="grid gap-3 min-[600px]:grid-cols-2">
            {AGENTS.map((a) => (
              <div key={a.id} className="flex flex-col gap-1.5">
                <label htmlFor={`model-${a.id}`} className="font-mono text-[11px] uppercase text-mute">{a.label}</label>
                <select id={`model-${a.id}`} value={s.models[a.id]} onChange={(e) => api.settings.update({ models: { [a.id]: e.target.value } })} className="h-10 rounded-[10px] bg-graphite px-3 text-sm text-bone">
                  {MODEL_CHOICES.map((m) => <option key={m} value={m}>{m}</option>)}
                </select>
              </div>
            ))}
          </div>
          <ProviderNote gateway={s.modelGateway} />
          <h3 className="mb-2 mt-6 font-sans text-sm font-semibold tracking-normal">Keys</h3>
          <ul className="m-0 list-none space-y-2 p-0">
            {s.modelKeys.map((k) => (
              <li key={k.id} className="flex items-center gap-3 rounded-[10px] bg-graphite px-3 py-2 text-sm">
                <span className="text-bone">{k.provider}</span>
                <span className="font-mono text-[12px] text-mute">{mask(k.key)}</span>
                <span className="ml-auto"><Button size="sm" onClick={() => api.settings.removeModelKey(k.id)}>Remove</Button></span>
              </li>
            ))}
            {!s.modelKeys.length && <li className="text-sm text-mute">No keys yet. Runs need at least one.</li>}
          </ul>
          {!canManageKeys && (
            <p className="m-0 mt-3 text-sm text-warn">
              Signed in as {session?.email} ({session?.role}). Only an <span className="font-mono">admin</span> account can test or save model keys.
            </p>
          )}
          <form className="mt-4 grid gap-3 min-[600px]:grid-cols-[160px_1fr_auto] min-[600px]:items-end" onSubmit={async (e) => {
            e.preventDefault();
            if (!key.trim() || keyBusy) return;
            setKeyBusy(true);
            try {
              const r = await api.settings.testModelKey(key);
              if (r.ok) {
                api.settings.addModelKey(provider, key.trim());
                setKey('');
                toast({ tone: 'pass', text: `${provider} key saved.`, detail: r.message });
              } else {
                toast({ tone: 'fail', text: `${provider} key not saved.`, detail: r.message });
              }
            } catch (err) {
              toast({ tone: 'fail', text: `${provider} key not saved.`, detail: err instanceof Error ? err.message : String(err) });
            } finally {
              setKeyBusy(false);
            }
          }}>
            <div className="flex flex-col gap-1.5">
              <label htmlFor="key-provider" className="font-mono text-[11px] uppercase text-mute">Provider</label>
              <select id="key-provider" value={provider} onChange={(e) => setProvider(e.target.value)} className="h-11 rounded-[10px] bg-graphite px-3 text-sm text-bone">
                {['DeepSeek', 'Groq', 'OpenAI', 'Local (Ollama)'].map((p) => <option key={p}>{p}</option>)}
              </select>
            </div>
            <PasswordField id="new-key" label="Key" placeholder="Paste a key" autoComplete="off" value={key} onChange={(e) => setKey(e.target.value)} />
            <Button variant="primary" type="submit" disabled={!key.trim() || keyBusy}>{keyBusy ? 'Testing…' : 'Test and save'}</Button>
          </form>
        </Section>

        <Section id="project-notes" title="Project notes (KREVU.md)" intro="Plain Markdown guidance read by the Prompt Optimizer, Architect, and Developer. Never overrides tool rules, gates, or caps.">
          {!s.projectId ? (
            <p className="m-0 text-sm text-mute">Open a project first to view or edit its KREVU.md.</p>
          ) : (
            <div className="flex flex-col gap-3" data-testid="project-notes-editor">
              <div className="h-64 overflow-hidden rounded-[10px] border border-line bg-ink">
                {notesLoaded ? (
                  <Suspense fallback={<Loading label="Loading notes editor" />}>
                    <CodeEditor path="KREVU.md" value={notesDraft} onChange={setNotesDraft} />
                  </Suspense>
                ) : (
                  <Loading label="Loading KREVU.md" />
                )}
              </div>
              <div className="flex flex-wrap items-center gap-2">
                <Button
                  size="sm"
                  variant="primary"
                  disabled={notesBusy || !notesLoaded}
                  onClick={async () => {
                    if (!s.projectId) return;
                    setNotesBusy(true);
                    try {
                      const saved = await api.projects.saveNotes(s.projectId, notesDraft);
                      setNotesSaved(saved.content);
                      setNotesDraft(saved.content);
                      toast({ tone: 'pass', text: 'Project notes saved.', detail: `${saved.sizeBytes} B written to KREVU.md.` });
                    } catch (e) {
                      toast({ tone: 'fail', text: 'Could not save KREVU.md.', detail: e instanceof Error ? e.message : String(e) });
                    } finally {
                      setNotesBusy(false);
                    }
                  }}
                >
                  Save KREVU.md
                </Button>
                <Button
                  size="sm"
                  disabled={notesBusy || !notesLoaded}
                  onClick={async () => {
                    if (!s.projectId) return;
                    setNotesBusy(true);
                    try {
                      const draft = await api.projects.draftNotes(s.projectId);
                      setNotesDraft(draft.content);
                      toast({ tone: 'pass', text: 'Draft ready in the editor.', detail: 'Review it and click Save KREVU.md to write it.' });
                    } catch (e) {
                      toast({ tone: 'fail', text: 'Could not generate draft.', detail: e instanceof Error ? e.message : String(e) });
                    } finally {
                      setNotesBusy(false);
                    }
                  }}
                >
                  Generate from this project
                </Button>
                {notesDraft !== notesSaved && (
                  <span className="text-[12px] text-mute" data-testid="notes-unsaved">Unsaved draft — nothing is saved until you click Save.</span>
                )}
              </div>
            </div>
          )}
        </Section>

        <Section id="templates" title="Task templates" intro="Plain-text prompts listed when you type / in the prompt box. Templates fill the box for you to edit; they never run on their own.">
          <TemplatesSection />
        </Section>

        <Section id="approvals" title="Approvals" intro="Where the crew stops and waits for you.">
          <Toggle id="appr-plan" label="Approve every plan" detail="Always on. The crew writes no code until you approve the plan." checked disabled onChange={() => {}} />
          <Toggle id="appr-write" label="Approve each file write" detail="The crew asks before it creates or changes each file. Switch off once you trust it." checked={s.approvals.gateBeforeWrite} onChange={(v) => api.settings.update({ approvals: { gateBeforeWrite: v } })} />
          <Toggle
            id="learn-approvals"
            label="Learn from my approvals"
            detail="Optional local hints from your past plan and diff decisions (skill names and counts only, never prompts or file contents). Clearable anytime."
            checked={!!s.learnFromApprovals}
            onChange={(v) => api.settings.update({ learnFromApprovals: v })}
          />
          {api.settings.clearLearning && (
            <div className="mb-3">
              <Button size="sm" onClick={async () => {
                await api.settings.clearLearning?.();
                toast({ tone: 'pass', text: 'Cleared learned approval history.' });
              }}>Clear learned hints</Button>
            </div>
          )}
          <ApprovalRulesSection />
        </Section>

        <Section id="ide" title="Embedded IDE" intro="Sandboxed VS Code for the current run's working copy.">
          <Toggle
            id="ide-completion"
            label="IDE ghost-text completion"
            detail="Optional inline suggestions in the IDE tab. Off by default; each suggestion makes one cost-checked model call under the run's cap."
            checked={!!s.ideCompletionEnabled}
            onChange={(v) => api.settings.update({ ideCompletionEnabled: v })}
          />
        </Section>

        {api.settings.hooks && (
          <Section id="hooks" title="Sandbox hooks" intro="Commands you choose here to run before or after matching tools inside the offline container. Hooks can never alter tool decisions or bypass gates.">
            <HooksSection />
          </Section>
        )}

        <Section id="cost" title="Cost cap" intro="A run pauses when it reaches this cost, so you can raise the cap or stop.">
          <form className="flex flex-wrap items-end gap-3" onSubmit={(e) => {
            e.preventDefault();
            const v = Number(cap);
            if (!Number.isFinite(v) || v <= 0) { setCapErr('Enter an amount above $0.'); return; }
            setCapErr(undefined);
            api.settings.update({ costCap: Math.round(v * 100) / 100 });
            toast({ tone: 'pass', text: `Cost cap set to ${money(v)} per run.` });
          }}>
            <div className="flex flex-col gap-1.5">
              <label htmlFor="cost-cap" className="font-mono text-[11px] uppercase text-mute">US dollars per run</label>
              <input id="cost-cap" inputMode="decimal" value={cap} onChange={(e) => setCap(e.target.value)} aria-invalid={capErr ? true : undefined} aria-describedby={capErr ? 'cost-cap-err' : undefined} className="h-11 w-40 rounded-[10px] bg-graphite px-3 font-mono text-sm text-bone" />
            </div>
            <Button type="submit">Save</Button>
            <span className="text-sm text-mute">Now {money(s.costCap)}</span>
          </form>
          {capErr && <p id="cost-cap-err" role="alert" className="m-0 mt-2 text-sm text-bone">{capErr}</p>}
        </Section>

        <Section id="developer" title="Developer" intro="Simulator switches for reviewing every state. They only affect this mock backend.">
          {DEV.map((d) => (
            <Toggle key={d.key} id={`dev-${d.key}`} label={d.label} detail={d.detail} checked={s.dev[d.key]} onChange={(v) => api.settings.update({ dev: { [d.key]: v } })} />
          ))}
          {/* Only the mock backend can replace its data with examples. */}
          {api.settings.resetDemoData && (
            <div className="mt-4 border-t border-line pt-4">
              <Button onClick={() => setConfirmReset(true)}>Reset demo data</Button>
              <p className="m-0 mt-2 text-[13px] text-mute">Replaces every chat and run with five example chats (Needs you, Done, Failed, folder missing, a long chat).</p>
            </div>
          )}
        </Section>

        <Section id="account" title="Account" intro="You are signed in on this machine.">
          <AccountSummaryBadge />
          <Button onClick={() => { api.auth.signOut(); navigate('/login'); }}>Sign out</Button>
          {api.auth.passcodeStatus && <PasscodeControl />}
          {api.auth.listUsers && <TeamRolesControl />}
          <div className="mt-5 border-t border-line pt-4" data-testid="retention-settings">
            <label htmlFor="retention-days" className="block font-mono text-[11px] uppercase text-mute">
              Data retention (days · 0 keeps forever)
            </label>
            <div className="mt-1.5 flex items-center gap-2">
              <input
                id="retention-days"
                type="number"
                min={0}
                value={s.retentionDays ?? 30}
                onChange={(e) => {
                  const n = Number(e.target.value);
                  if (Number.isInteger(n) && n >= 0) api.settings.update({ retentionDays: n });
                }}
                className="h-9 w-28 rounded-[8px] bg-graphite px-3 font-mono text-sm text-bone"
              />
              <span className="text-xs text-mute">Controls pruning of old run screenshots and rewind snapshots.</span>
            </div>
          </div>
        </Section>
      </div>

      <Dialog open={confirmReset} onClose={() => setConfirmReset(false)} title="Reset demo data">
        <h2 className="m-0 text-lg">Reset demo data?</h2>
        <p className="mt-2 text-sm text-mute">This deletes every chat and run on this machine and loads five example chats. It can't be undone.</p>
        <div className="mt-5 flex justify-end gap-3">
          <Button onClick={() => setConfirmReset(false)}>Cancel</Button>
          <Button variant="primary" onClick={() => {
            api.settings.resetDemoData?.();
            const p = api.settings.get().projectId;
            if (p) useWorkspace.getState().setChat(p, null);
            setConfirmReset(false);
            toast({ tone: 'pass', text: 'Demo data loaded.', detail: 'Five example chats are in Chats.' });
          }}>Reset</Button>
        </div>
      </Dialog>
    </div>
  );
}

function PasscodeControl() {
  const { auth } = useApi();
  const [status, setStatus] = useState(() => auth.passcodeStatus?.() ?? { enabled: false, authenticated: true });
  const [current, setCurrent] = useState('');
  const [nextPass, setNextPass] = useState('');
  const [msg, setMsg] = useState<string | null>(null);

  useEffect(() => auth.subscribe(() => setStatus(auth.passcodeStatus?.() ?? { enabled: false, authenticated: true })), [auth]);

  return (
    <div className="mt-5 border-t border-line pt-4" data-testid="passcode-settings">
      <p className="m-0 text-sm font-medium text-bone">Local passcode · <span className="text-mute">{status.enabled ? 'On' : 'Off'}</span></p>
      <p className="m-0 mt-1 text-[13px] text-mute">
        Optional single-user lock (PBKDF2 hash on disk). The API still listens on 127.0.0.1 only. Reset on this machine with <code className="font-mono text-bone">dotnet run --project api/Krevu.Api -- --reset-passcode</code>.
      </p>
      <form className="mt-3 flex flex-wrap items-end gap-2" onSubmit={async (e) => {
        e.preventDefault();
        if (!auth.setPasscode) return;
        const r = await auth.setPasscode(status.enabled ? current : undefined, nextPass);
        setMsg(r.message ?? (r.ok ? 'Saved.' : 'Failed.'));
        if (r.ok) { setCurrent(''); setNextPass(''); }
      }}>
        {status.enabled && (
          <div className="flex flex-col gap-1">
            <label htmlFor="pass-current" className="font-mono text-[11px] uppercase text-mute">Current</label>
            <input id="pass-current" type="password" value={current} onChange={(e) => setCurrent(e.target.value)} className="h-9 w-40 rounded-[8px] bg-graphite px-2.5 text-sm text-bone" />
          </div>
        )}
        <div className="flex flex-col gap-1">
          <label htmlFor="pass-new" className="font-mono text-[11px] uppercase text-mute">{status.enabled ? 'New passcode' : 'Set passcode'}</label>
          <input id="pass-new" type="password" value={nextPass} onChange={(e) => setNextPass(e.target.value)} placeholder="4+ characters" className="h-9 w-44 rounded-[8px] bg-graphite px-2.5 text-sm text-bone" />
        </div>
        <Button type="submit" disabled={nextPass.length < 4 || (status.enabled && !current)}>{status.enabled ? 'Change' : 'Enable passcode'}</Button>
        {status.enabled && auth.disablePasscode && (
          <Button type="button" disabled={!current} onClick={async () => {
            const r = await auth.disablePasscode!(current);
            setMsg(r.message ?? (r.ok ? 'Passcode turned off.' : 'Failed.'));
            if (r.ok) { setCurrent(''); setNextPass(''); }
          }}>Turn off</Button>
        )}
      </form>
      {msg && <p role="status" className="m-0 mt-2 text-[12px] text-mute">{msg}</p>}
    </div>
  );
}

function AccountSummaryBadge() {
  const { auth } = useApi();
  const [session, setSession] = useState(() => auth.current());
  useEffect(() => auth.subscribe(() => setSession(auth.current())), [auth]);
  if (!session) return null;
  return (
    <p className="m-0 mb-3 text-sm text-bone" data-testid="account-role-summary">
      {session.name} <span className="text-mute">({session.email})</span> ·{' '}
      <span className="rounded bg-graphite px-2 py-0.5 font-mono text-[11px] uppercase text-bone">
        {session.role ?? 'admin'}
      </span>
    </p>
  );
}

function TeamRolesControl() {
  const { auth } = useApi();
  const me = auth.current();
  const isAdmin = (me?.role ?? 'admin') === 'admin';
  const [users, setUsers] = useState<UserSummary[]>([]);
  const [err, setErr] = useState<string | null>(null);

  useEffect(() => {
    if (!isAdmin || !auth.listUsers) return;
    let alive = true;
    auth.listUsers().then((list) => { if (alive) setUsers(list); }).catch((e) => { if (alive) setErr(e instanceof Error ? e.message : String(e)); });
    return () => { alive = false; };
  }, [auth, isAdmin]);

  if (!isAdmin || !auth.listUsers || users.length === 0) return null;

  return (
    <div className="mt-5 border-t border-line pt-4" data-testid="team-roles-settings">
      <p className="m-0 text-sm font-medium text-bone">Users &amp; roles</p>
      <p className="m-0 mt-1 text-[13px] text-mute">
        Admins manage keys, backups, and roles. Developers run tasks and templates. Viewers have read-only access.
      </p>
      {err && <p role="alert" className="m-0 mt-2 text-xs text-fail">{err}</p>}
      <ul className="m-0 mt-3 list-none space-y-2 p-0">
        {users.map((u) => (
          <li key={u.userId} className="flex flex-wrap items-center gap-2 rounded-[10px] bg-graphite px-3 py-2 text-xs">
            <div className="min-w-0 flex-1">
              <span className="font-medium text-bone">{u.name}</span>{' '}
              <span className="text-mute">{u.email}</span>
              {u.disabled && <span className="ml-2 rounded bg-ink px-1.5 py-0.5 text-[10px] uppercase text-fail">Disabled</span>}
            </div>
            <select
              aria-label={`Role for ${u.email}`}
              value={u.role}
              disabled={!auth.updateUserRole}
              onChange={async (e) => {
                if (!auth.updateUserRole) return;
                try {
                  const updated = await auth.updateUserRole(u.userId, { role: e.target.value as UserRole });
                  setUsers((prev) => prev.map((x) => (x.userId === u.userId ? updated : x)));
                  toast({ tone: 'pass', text: `Updated ${u.email} to ${updated.role}.` });
                } catch (ex) {
                  toast({ tone: 'fail', text: 'Could not update role.', detail: ex instanceof Error ? ex.message : String(ex) });
                }
              }}
              className="h-8 rounded-[8px] bg-ink px-2 font-mono text-xs text-bone"
            >
              <option value="admin">admin</option>
              <option value="developer">developer</option>
              <option value="viewer">viewer</option>
            </select>
            <Button
              size="sm"
              disabled={!auth.updateUserRole || me?.userId === u.userId}
              onClick={async () => {
                if (!auth.updateUserRole) return;
                try {
                  const updated = await auth.updateUserRole(u.userId, { disabled: !u.disabled });
                  setUsers((prev) => prev.map((x) => (x.userId === u.userId ? updated : x)));
                  toast({ tone: 'pass', text: updated.disabled ? `Disabled ${u.email}.` : `Re-enabled ${u.email}.` });
                } catch (ex) {
                  toast({ tone: 'fail', text: 'Could not update account.', detail: ex instanceof Error ? ex.message : String(ex) });
                }
              }}
            >
              {u.disabled ? 'Enable' : 'Disable'}
            </Button>
          </li>
        ))}
      </ul>
    </div>
  );
}

function HooksSection() {
  const { settings } = useApi();
  const [hooks, setHooks] = useState<HookSpec[]>([]);
  const [phase, setPhase] = useState<'pre' | 'post'>('post');
  const [toolPattern, setToolPattern] = useState('fs.write');
  const [command, setCommand] = useState('');
  const [err, setErr] = useState<string | null>(null);

  useEffect(() => {
    void settings.hooks?.().then(setHooks).catch(() => {});
  }, [settings]);

  return (
    <div data-testid="hooks-settings">
      {hooks.length > 0 && (
        <ul className="mb-3 space-y-2 p-0 list-none">
          {hooks.map((h) => (
            <li key={h.id} className="flex items-center justify-between gap-2 rounded-[8px] bg-graphite px-3 py-2 text-xs">
              <div className="min-w-0 flex-1 font-mono text-bone truncate">
                <span className="uppercase text-mute">{h.phase}</span> {h.toolPattern} → {h.command}
              </div>
              <Button size="sm" onClick={async () => {
                await settings.removeHook?.(h.id);
                setHooks((prev) => prev.filter((x) => x.id !== h.id));
              }}>Remove</Button>
            </li>
          ))}
        </ul>
      )}
      <form className="flex flex-wrap items-end gap-2" onSubmit={async (e) => {
        e.preventDefault();
        if (!settings.addHook) return;
        setErr(null);
        try {
          const created = await settings.addHook({ phase, toolPattern, command });
          setHooks((prev) => [...prev, created]);
          setCommand('');
        } catch (ex) {
          setErr(ex instanceof Error ? ex.message : String(ex));
        }
      }}>
        <div className="flex flex-col gap-1">
          <label htmlFor="hook-phase" className="font-mono text-[11px] uppercase text-mute">Phase</label>
          <select id="hook-phase" value={phase} onChange={(e) => setPhase(e.target.value as 'pre' | 'post')} className="h-9 rounded-[8px] bg-graphite px-2.5 text-sm text-bone">
            <option value="pre">pre</option>
            <option value="post">post</option>
          </select>
        </div>
        <div className="flex flex-col gap-1">
          <label htmlFor="hook-pattern" className="font-mono text-[11px] uppercase text-mute">Tool</label>
          <input id="hook-pattern" value={toolPattern} onChange={(e) => setToolPattern(e.target.value)} className="h-9 w-36 rounded-[8px] bg-graphite px-2.5 font-mono text-sm text-bone" />
        </div>
        <div className="flex flex-col gap-1 flex-1 min-w-48">
          <label htmlFor="hook-command" className="font-mono text-[11px] uppercase text-mute">Command</label>
          <input id="hook-command" value={command} onChange={(e) => setCommand(e.target.value)} placeholder="e.g. pytest -q" className="h-9 rounded-[8px] bg-graphite px-2.5 font-mono text-sm text-bone" />
        </div>
        <Button type="submit" disabled={!toolPattern.trim() || !command.trim()}>Add hook</Button>
      </form>
      {err && <p role="alert" className="m-0 mt-2 text-[12px] text-fail">{err}</p>}
    </div>
  );
}
