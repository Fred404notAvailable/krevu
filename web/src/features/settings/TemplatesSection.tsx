import { useState } from 'react';
import { useApi, useLive, type TaskTemplate } from '../../api';
import { Button } from '../../components/Button';
import { toast } from '../../components/toast';

export function TemplatesSection() {
  const api = useApi();
  const templates = useLive(api.templates.subscribe, () => api.templates.list(), [api]);
  const [slash, setSlash] = useState('');
  const [title, setTitle] = useState('');
  const [body, setBody] = useState('');
  const [editing, setEditing] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const startEdit = (t: TaskTemplate) => {
    setEditing(t.id);
    setSlash(t.slash);
    setTitle(t.title);
    setBody(t.body);
  };

  const resetForm = () => {
    setEditing(null);
    setSlash('');
    setTitle('');
    setBody('');
  };

  const save = async (e: React.FormEvent) => {
    e.preventDefault();
    setBusy(true);
    try {
      if (editing) {
        await api.templates.update(editing, { slash, title, body });
        toast({ tone: 'pass', text: 'Template updated.' });
      } else {
        await api.templates.create({ slash, title, body });
        toast({ tone: 'pass', text: 'Template saved.' });
      }
      resetForm();
    } catch (err) {
      toast({ tone: 'fail', text: 'Could not save template.', detail: err instanceof Error ? err.message : String(err) });
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="space-y-4" data-testid="templates-section">
      <ul className="m-0 flex list-none flex-col gap-2 p-0">
        {templates.map((t) => (
          <li key={t.id} className="flex flex-wrap items-start justify-between gap-3 rounded-[10px] bg-graphite px-3.5 py-2.5 text-sm">
            <div className="min-w-0 flex-1">
              <div className="flex flex-wrap items-center gap-2">
                <span className="font-mono text-xs text-bone">/{t.slash}</span>
                <span className="font-medium text-bone">{t.title}</span>
                {t.builtIn && <span className="rounded bg-ink px-1.5 py-0.5 text-[10px] uppercase text-mute">Built-in</span>}
                {t.hidden && <span className="rounded bg-ink px-1.5 py-0.5 text-[10px] uppercase text-caution">Hidden</span>}
              </div>
              <p className="m-0 mt-1 text-xs text-mute">{t.body}</p>
            </div>
            <div className="flex shrink-0 items-center gap-2">
              <Button size="sm" onClick={() => startEdit(t)}>Edit</Button>
              {t.builtIn ? (
                <Button size="sm" onClick={async () => { await api.templates.update(t.id, { hidden: !t.hidden }); }}>
                  {t.hidden ? 'Show' : 'Hide'}
                </Button>
              ) : (
                <Button size="sm" onClick={async () => { await api.templates.remove(t.id); toast({ tone: 'pass', text: 'Template deleted.' }); }}>
                  Delete
                </Button>
              )}
            </div>
          </li>
        ))}
      </ul>

      <form onSubmit={(e) => void save(e)} className="space-y-3 rounded-[10px] border border-line/60 p-3.5">
        <div className="text-xs font-medium uppercase tracking-[0.06em] text-mute">
          {editing ? 'Edit template' : 'Add custom template'}
        </div>
        <div className="grid gap-3 sm:grid-cols-2">
          <label className="flex flex-col gap-1 text-xs text-mute">
            <span>Slash name (letters, digits, -)</span>
            <input
              value={slash}
              onChange={(e) => setSlash(e.target.value)}
              placeholder="my-task"
              className="h-9 rounded-[8px] bg-graphite px-2.5 font-mono text-sm text-bone"
              required
            />
          </label>
          <label className="flex flex-col gap-1 text-xs text-mute">
            <span>Title</span>
            <input
              value={title}
              onChange={(e) => setTitle(e.target.value)}
              placeholder="Short label"
              className="h-9 rounded-[8px] bg-graphite px-2.5 text-sm text-bone"
              required
            />
          </label>
        </div>
        <label className="flex flex-col gap-1 text-xs text-mute">
          <span>Prompt text (plain text with optional {'{file}'} placeholders)</span>
          <textarea
            rows={3}
            value={body}
            onChange={(e) => setBody(e.target.value)}
            placeholder="Describe what to change in {file}..."
            className="rounded-[8px] bg-graphite px-2.5 py-2 text-sm text-bone"
            required
          />
        </label>
        <div className="flex items-center gap-2">
          <Button type="submit" size="sm" variant="primary" disabled={busy}>
            {editing ? 'Save changes' : 'Add template'}
          </Button>
          {editing && <Button size="sm" onClick={resetForm}>Cancel</Button>}
        </div>
      </form>
    </div>
  );
}
