import { useMemo, useState } from 'react';
import { useApi, useLive, type TaskTemplate } from '../../api';
import { Button } from '../../components/Button';
import { Dialog } from '../../components/Dialog';
import { toast } from '../../components/toast';
import {
  appendRequirementsAndStack,
  BLUEPRINT_CATEGORIES,
  PROJECT_BLUEPRINTS,
  type BlueprintCategory,
  type ProjectBlueprint,
  type SkillLevel,
} from './blueprints';
import { fillTemplate } from './templates';

interface TemplatesDialogProps {
  open: boolean;
  onClose(): void;
  /** Insert assembled prompt text into the composer so the user can edit before running. */
  onPickPrompt?(prompt: string): void;
  /** Optional direct start helper (when opened from EmptyWorkspace). */
  onStartPrompt?(prompt: string): void;
  /** When set, opens straight onto the Create Custom Template form with this body prefilled. */
  initialCustomBody?: string;
}

type Selection =
  | { kind: 'blueprint'; item: ProjectBlueprint }
  | { kind: 'template'; item: TaskTemplate }
  | { kind: 'create' };

function defaultValuesFor(bp: ProjectBlueprint): Record<string, string> {
  return Object.fromEntries(bp.fields.map((f) => [f.id, f.defaultValue ?? '']));
}

function slugSlash(text: string): string {
  const s = text.toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 32);
  return s || 'custom-task';
}

export function TemplatesDialog({ open, onClose, onPickPrompt, onStartPrompt, initialCustomBody }: TemplatesDialogProps) {
  if (!open) return null;
  return (
    <Dialog open={open} onClose={onClose} title="Templates & starter blueprints" width="w-[min(880px,calc(100vw-32px))]">
      <TemplatesDialogBody
        key={initialCustomBody ?? 'browse'}
        onClose={onClose}
        onPickPrompt={onPickPrompt}
        onStartPrompt={onStartPrompt}
        initialCustomBody={initialCustomBody}
      />
    </Dialog>
  );
}

function TemplatesDialogBody({ onClose, onPickPrompt, onStartPrompt, initialCustomBody }: Omit<TemplatesDialogProps, 'open'>) {
  const api = useApi();
  const savedTemplates = useLive(api.templates.subscribe, () => api.templates.list().filter((t) => !t.hidden), [api]);

  const [level, setLevel] = useState<SkillLevel>('beginner');
  const [category, setCategory] = useState<BlueprintCategory | 'all' | 'custom'>('all');
  const [selection, setSelection] = useState<Selection>(() =>
    initialCustomBody ? { kind: 'create' } : { kind: 'blueprint', item: PROJECT_BLUEPRINTS[0] },
  );
  const [bpValues, setBpValues] = useState<Record<string, string>>(() => defaultValuesFor(PROJECT_BLUEPRINTS[0]));
  const [tplValues, setTplValues] = useState<Record<string, string>>({});
  const [techStack, setTechStack] = useState(() =>
    initialCustomBody ? '' : PROJECT_BLUEPRINTS[0].defaultSpecs.techStack,
  );
  const [systemRequirements, setSystemRequirements] = useState(() =>
    initialCustomBody ? '' : PROJECT_BLUEPRINTS[0].defaultSpecs.systemRequirements,
  );

  // Custom template form state
  const [newSlash, setNewSlash] = useState(() =>
    initialCustomBody ? slugSlash(initialCustomBody.split(/\s+/).slice(0, 4).join(' ')) : '',
  );
  const [newTitle, setNewTitle] = useState(() => (initialCustomBody ? 'Saved workflow' : ''));
  const [newDesc, setNewDesc] = useState('');
  const [newBody, setNewBody] = useState(initialCustomBody ?? '');
  const [newTechStack, setNewTechStack] = useState('');
  const [newSysReq, setNewSysReq] = useState('');
  const [saving, setSaving] = useState(false);

  const visibleBlueprints = useMemo(() => {
    if (category === 'custom') return [];
    return PROJECT_BLUEPRINTS.filter((bp) => category === 'all' || bp.category === category);
  }, [category]);

  const visibleSaved = useMemo(() => {
    if (category !== 'all' && category !== 'custom') return [];
    // Show user custom templates before built-in slash tasks.
    return [...savedTemplates].sort((a, b) => Number(a.builtIn) - Number(b.builtIn));
  }, [category, savedTemplates]);

  const selectBlueprint = (bp: ProjectBlueprint) => {
    setSelection({ kind: 'blueprint', item: bp });
    setBpValues(defaultValuesFor(bp));
    setTechStack(bp.defaultSpecs.techStack);
    setSystemRequirements(bp.defaultSpecs.systemRequirements);
  };

  const selectTemplate = (tpl: TaskTemplate) => {
    setSelection({ kind: 'template', item: tpl });
    setTplValues(Object.fromEntries(tpl.placeholders.map((p) => [p, ''])));
    setTechStack('');
    setSystemRequirements('');
  };

  const assembledPrompt = useMemo(() => {
    if (selection.kind === 'blueprint') {
      return appendRequirementsAndStack(
        selection.item.buildPrompt(bpValues, level),
        techStack,
        systemRequirements,
      );
    }
    if (selection.kind === 'template') {
      return appendRequirementsAndStack(
        fillTemplate(selection.item.body, tplValues),
        techStack,
        systemRequirements,
      );
    }
    return '';
  }, [selection, bpValues, level, tplValues, techStack, systemRequirements]);

  const applyPrompt = (startNow: boolean) => {
    const prompt = assembledPrompt.trim();
    if (!prompt) return;
    onClose();
    if (startNow && onStartPrompt) onStartPrompt(prompt);
    else onPickPrompt?.(prompt);
  };

  const createTemplate = async (e: React.FormEvent) => {
    e.preventDefault();
    setSaving(true);
    try {
      const created = await api.templates.create({
        slash: newSlash.trim(),
        title: newTitle.trim(),
        description: newDesc.trim() || undefined,
        body: appendRequirementsAndStack(newBody.trim(), newTechStack, newSysReq),
      });
      toast({ tone: 'pass', text: `Saved /${created.slash}`, detail: 'Available in Templates and via / in the prompt box.' });
      setCategory('custom');
      selectTemplate(created);
      setNewSlash('');
      setNewTitle('');
      setNewDesc('');
      setNewBody('');
      setNewTechStack('');
      setNewSysReq('');
    } catch (err) {
      toast({ tone: 'fail', text: 'Could not save template.', detail: err instanceof Error ? err.message : String(err) });
    } finally {
      setSaving(false);
    }
  };

  return (
    <>
      <div className="flex flex-wrap items-start justify-between gap-3 border-b border-line pb-3">
        <div>
          <h2 className="m-0 text-base font-semibold text-bone">Templates &amp; starter blueprints</h2>
          <p className="m-0 mt-0.5 text-xs text-mute">Pick a guided blueprint, use a slash command, or save your own reusable template.</p>
        </div>
        <div className="flex items-center gap-2">
          <div role="group" aria-label="Experience mode" className="flex rounded-[8px] bg-graphite p-0.5 text-xs">
            <button
              type="button"
              aria-pressed={level === 'beginner'}
              onClick={() => setLevel('beginner')}
              className={`rounded-[6px] px-2.5 py-1 ${level === 'beginner' ? 'bg-ink text-bone' : 'text-mute hover:text-bone'}`}
            >
              Guided (Simple)
            </button>
            <button
              type="button"
              aria-pressed={level === 'technical'}
              onClick={() => setLevel('technical')}
              className={`rounded-[6px] px-2.5 py-1 ${level === 'technical' ? 'bg-ink text-bone' : 'text-mute hover:text-bone'}`}
            >
              Technical (Pro)
            </button>
          </div>
          <Button size="sm" variant="primary" onClick={() => setSelection({ kind: 'create' })}>+ New template</Button>
        </div>
      </div>

      <div className="mt-3 flex flex-wrap gap-1.5" role="tablist" aria-label="Template categories">
        {BLUEPRINT_CATEGORIES.map((c) => (
          <button
            key={c.id}
            type="button"
            role="tab"
            aria-selected={category === c.id}
            onClick={() => setCategory(c.id)}
            className={`h-7 rounded-full border px-3 text-xs ${category === c.id ? 'border-bone bg-graphite text-bone' : 'border-line text-mute hover:text-bone'}`}
          >
            {c.label}
          </button>
        ))}
      </div>

      <div className="mt-3 grid gap-4 md:grid-cols-[260px_minmax(0,1fr)]">
        <div className="max-h-[420px] space-y-1.5 overflow-y-auto pr-1" aria-label="Template list">
          {visibleBlueprints.map((bp) => {
            const active = selection.kind === 'blueprint' && selection.item.id === bp.id;
            return (
              <button
                key={bp.id}
                type="button"
                onClick={() => selectBlueprint(bp)}
                className={`block w-full rounded-[10px] border p-2.5 text-left ${active ? 'border-bone bg-graphite' : 'border-line/70 bg-ink hover:border-mute'}`}
              >
                <div className="flex items-center justify-between gap-2">
                  <span className="text-[13px] font-medium text-bone">{bp.title}</span>
                  <span className="rounded bg-void px-1.5 py-0.5 text-[10px] uppercase text-mute">{bp.category}</span>
                </div>
                <p className="m-0 mt-1 text-[11px] leading-4 text-mute">{level === 'beginner' ? bp.beginnerHint : bp.summary}</p>
              </button>
            );
          })}

          {visibleSaved.map((t) => {
            const active = selection.kind === 'template' && selection.item.id === t.id;
            return (
              <button
                key={t.id}
                type="button"
                onClick={() => selectTemplate(t)}
                className={`block w-full rounded-[10px] border p-2.5 text-left ${active ? 'border-bone bg-graphite' : 'border-line/70 bg-ink hover:border-mute'}`}
              >
                <div className="flex items-center justify-between gap-2">
                  <span className="text-[13px] font-medium text-bone">{t.title}</span>
                  <span className="rounded bg-void px-1.5 py-0.5 font-mono text-[10px] text-mute">/{t.slash}</span>
                </div>
                <p className="m-0 mt-1 truncate text-[11px] text-mute">{t.description || t.body}</p>
              </button>
            );
          })}
        </div>

        <div className="min-w-0 rounded-[12px] border border-line/70 bg-graphite/40 p-4">
          {selection.kind === 'create' ? (
            <form onSubmit={(e) => void createTemplate(e)} className="space-y-3" data-testid="create-template-form">
              <h3 className="m-0 text-sm font-semibold text-bone">Create custom template</h3>
              <p className="m-0 text-xs text-mute">Use <code className="font-mono text-bone">{'{placeholder}'}</code> tokens if you want guided fill-in fields later.</p>
              <div className="grid gap-2.5 sm:grid-cols-2">
                <label className="flex flex-col gap-1 text-xs text-mute">
                  <span>Title</span>
                  <input value={newTitle} onChange={(e) => setNewTitle(e.target.value)} placeholder="e.g. Storefront website" required className="h-9 rounded-[8px] bg-ink px-2.5 text-sm text-bone" />
                </label>
                <label className="flex flex-col gap-1 text-xs text-mute">
                  <span>Slash command (/name)</span>
                  <input value={newSlash} onChange={(e) => setNewSlash(e.target.value)} placeholder="e.g. storefront" pattern="^[a-z0-9][a-z0-9-]{0,39}$" required className="h-9 rounded-[8px] bg-ink px-2.5 font-mono text-sm text-bone" />
                </label>
              </div>
              <label className="flex flex-col gap-1 text-xs text-mute">
                <span>Short description (optional)</span>
                <input value={newDesc} onChange={(e) => setNewDesc(e.target.value)} placeholder="What this template builds" className="h-9 rounded-[8px] bg-ink px-2.5 text-sm text-bone" />
              </label>
              <label className="flex flex-col gap-1 text-xs text-mute">
                <span>Prompt template</span>
                <textarea rows={3} value={newBody} onChange={(e) => setNewBody(e.target.value)} placeholder="Build a {category} website for {brand} with responsive layout and tests." required className="w-full rounded-[8px] bg-ink p-2.5 text-sm text-bone" />
              </label>
              <SpecsEditor
                techStack={newTechStack}
                onTechStack={setNewTechStack}
                systemRequirements={newSysReq}
                onSystemRequirements={setNewSysReq}
              />
              <div className="flex justify-end gap-2">
                <Button size="sm" variant="ghost" type="button" onClick={() => selectBlueprint(PROJECT_BLUEPRINTS[0])}>Cancel</Button>
                <Button size="sm" variant="primary" type="submit" disabled={saving}>{saving ? 'Saving…' : 'Save template'}</Button>
              </div>
            </form>
          ) : selection.kind === 'blueprint' ? (
            <div className="space-y-3" data-testid="blueprint-configurator">
              <div>
                <h3 className="m-0 text-sm font-semibold text-bone">{selection.item.title}</h3>
                <p className="m-0 mt-0.5 text-xs text-mute">{selection.item.summary}</p>
              </div>
              <div className="space-y-2.5">
                {selection.item.fields
                  .filter((f) => level === 'technical' || !f.technicalOnly)
                  .map((f) => (
                    <label key={f.id} className="flex flex-col gap-1 text-xs text-mute">
                      <span>{f.label}</span>
                      {f.options ? (
                        <select
                          value={bpValues[f.id] ?? f.defaultValue ?? f.options[0]}
                          onChange={(e) => setBpValues((prev) => ({ ...prev, [f.id]: e.target.value }))}
                          className="h-9 rounded-[8px] bg-ink px-2.5 text-sm text-bone"
                        >
                          {f.options.map((opt) => <option key={opt} value={opt}>{opt}</option>)}
                        </select>
                      ) : (
                        <input
                          value={bpValues[f.id] ?? ''}
                          onChange={(e) => setBpValues((prev) => ({ ...prev, [f.id]: e.target.value }))}
                          placeholder={f.placeholder}
                          className="h-9 rounded-[8px] bg-ink px-2.5 text-sm text-bone"
                        />
                      )}
                    </label>
                  ))}
              </div>
              <SpecsEditor
                techStack={techStack}
                onTechStack={setTechStack}
                systemRequirements={systemRequirements}
                onSystemRequirements={setSystemRequirements}
                presets={selection.item.defaultSpecs.stackPresets}
                onReset={() => {
                  setTechStack(selection.item.defaultSpecs.techStack);
                  setSystemRequirements(selection.item.defaultSpecs.systemRequirements);
                }}
              />
              <div className="rounded-[8px] bg-ink p-2.5">
                <div className="text-[11px] uppercase tracking-[0.06em] text-mute">Generated prompt preview</div>
                <p className="m-0 mt-1 text-xs leading-5 text-bone">{assembledPrompt}</p>
              </div>
              <div className="flex flex-wrap justify-end gap-2">
                {onPickPrompt && <Button size="sm" variant="secondary" onClick={() => applyPrompt(false)}>Insert into prompt</Button>}
                {onStartPrompt && <Button size="sm" variant="primary" onClick={() => applyPrompt(true)}>Start with template</Button>}
              </div>
            </div>
          ) : (
            <div className="space-y-3" data-testid="saved-template-configurator">
              <div className="flex items-start justify-between gap-2">
                <div>
                  <h3 className="m-0 text-sm font-semibold text-bone">{selection.item.title}</h3>
                  <p className="m-0 mt-0.5 font-mono text-[11px] text-mute">/{selection.item.slash}</p>
                </div>
                {!selection.item.builtIn && (
                  <Button
                    size="sm"
                    variant="ghost"
                    onClick={async () => {
                      await api.templates.remove(selection.item.id);
                      toast({ tone: 'pass', text: 'Template deleted.' });
                      selectBlueprint(PROJECT_BLUEPRINTS[0]);
                    }}
                  >
                    Delete
                  </Button>
                )}
              </div>
              {selection.item.placeholders.length > 0 && (
                <div className="grid gap-2 sm:grid-cols-2">
                  {selection.item.placeholders.map((ph) => (
                    <label key={ph} className="flex flex-col gap-1 text-xs text-mute">
                      <span>{ph}</span>
                      <input
                        value={tplValues[ph] ?? ''}
                        onChange={(e) => setTplValues((prev) => ({ ...prev, [ph]: e.target.value }))}
                        placeholder={`{${ph}}`}
                        className="h-9 rounded-[8px] bg-ink px-2.5 text-sm text-bone"
                      />
                    </label>
                  ))}
                </div>
              )}
              <SpecsEditor
                techStack={techStack}
                onTechStack={setTechStack}
                systemRequirements={systemRequirements}
                onSystemRequirements={setSystemRequirements}
              />
              <div className="rounded-[8px] bg-ink p-2.5">
                <div className="text-[11px] uppercase tracking-[0.06em] text-mute">Prompt</div>
                <p className="m-0 mt-1 text-xs leading-5 text-bone">{assembledPrompt}</p>
              </div>
              <div className="flex flex-wrap justify-end gap-2">
                {onPickPrompt && <Button size="sm" variant="secondary" onClick={() => applyPrompt(false)}>Insert into prompt</Button>}
                {onStartPrompt && <Button size="sm" variant="primary" onClick={() => applyPrompt(true)}>Start with template</Button>}
              </div>
            </div>
          )}
        </div>
      </div>

      <div className="mt-3 flex justify-end">
        <Button size="sm" variant="ghost" onClick={onClose}>Close</Button>
      </div>
    </>
  );
}

interface SpecsEditorProps {
  techStack: string;
  onTechStack(v: string): void;
  systemRequirements: string;
  onSystemRequirements(v: string): void;
  presets?: ReadonlyArray<string>;
  onReset?(): void;
}

function SpecsEditor({ techStack, onTechStack, systemRequirements, onSystemRequirements, presets, onReset }: SpecsEditorProps) {
  return (
    <div className="space-y-2 rounded-[10px] border border-line/70 bg-ink/70 p-3" data-testid="template-specs-block">
      <div className="flex items-center justify-between gap-2">
        <span className="text-[11px] font-medium uppercase tracking-[0.06em] text-mute">
          System requirements &amp; tech stack
        </span>
        {onReset && (
          <button
            type="button"
            onClick={onReset}
            className="border-0 bg-transparent p-0 text-[11px] text-mute underline underline-offset-2 hover:text-bone cursor-pointer"
          >
            Reset defaults
          </button>
        )}
      </div>

      {presets && presets.length > 0 && (
        <div className="flex flex-wrap gap-1.5" aria-label="Tech stack presets">
          {presets.map((p) => {
            const active = techStack.trim() === p;
            return (
              <button
                key={p}
                type="button"
                onClick={() => onTechStack(p)}
                className={`rounded-full border px-2 py-0.5 text-[11px] ${active ? 'border-bone bg-graphite text-bone' : 'border-line text-mute hover:text-bone'}`}
              >
                {p}
              </button>
            );
          })}
        </div>
      )}

      <label className="flex flex-col gap-1 text-xs text-mute">
        <span>Tech stack</span>
        <input
          value={techStack}
          onChange={(e) => onTechStack(e.target.value)}
          placeholder="e.g. React + Vite + Node.js API + PostgreSQL (modify or clear)"
          className="h-8 rounded-[8px] bg-graphite px-2.5 text-xs text-bone"
        />
      </label>

      <label className="flex flex-col gap-1 text-xs text-mute">
        <span>System requirements</span>
        <textarea
          rows={2}
          value={systemRequirements}
          onChange={(e) => onSystemRequirements(e.target.value)}
          placeholder="e.g. Node.js 20+, Docker healthcheck, responsive 390px–1280px, automated tests"
          className="w-full rounded-[8px] bg-graphite p-2 text-xs text-bone"
        />
      </label>
    </div>
  );
}
