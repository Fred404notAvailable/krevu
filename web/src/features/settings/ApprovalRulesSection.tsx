import { useState } from 'react';
import { useApi, useLive, useSettings, type ApprovalRule } from '../../api';
import { Button } from '../../components/Button';
import { toast } from '../../components/toast';

const RULE_TOOLS = ['shell.run', 'test.run', 'check.run', 'fs.write', 'fs.patch', 'fs.delete', 'mcp.call'] as const;

export function ApprovalRulesSection() {
  const api = useApi();
  const s = useSettings();
  const projectId = s.projectId;
  const rules = useLive(
    api.approvalRules.subscribe,
    () => (projectId ? api.approvalRules.list(projectId) : api.approvalRules.list()),
    [api, projectId],
  );

  const [tool, setTool] = useState<string>('shell.run');
  const [pattern, setPattern] = useState('');
  const [editingId, setEditingId] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const startEdit = (r: ApprovalRule) => {
    setEditingId(r.id);
    setTool(r.tool);
    setPattern(r.pattern);
  };

  const reset = () => {
    setEditingId(null);
    setTool('shell.run');
    setPattern('');
  };

  const save = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!projectId) {
      toast({ tone: 'fail', text: 'Select a project before adding an approval rule.' });
      return;
    }
    setBusy(true);
    try {
      if (editingId) {
        await api.approvalRules.update(editingId, { projectId, tool, pattern });
        toast({ tone: 'pass', text: 'Approval rule updated.' });
      } else {
        await api.approvalRules.create({ projectId, tool, pattern });
        toast({ tone: 'pass', text: 'Approval rule saved.' });
      }
      reset();
    } catch (err) {
      toast({ tone: 'fail', text: 'Could not save rule.', detail: err instanceof Error ? err.message : String(err) });
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="mt-4 border-t border-line/60 pt-4 space-y-3" data-testid="approval-rules-section">
      <div>
        <h3 className="m-0 text-sm font-medium text-bone">Approval rules for this project</h3>
        <p className="m-0 mt-1 text-xs text-mute">
          Auto-allow calls that otherwise need approval (never overrides deny, never enables network, never widens workspace paths, never runs outside the sandbox). Exact match or a single trailing <code>*</code> after at least 3 characters (for example <code>dotnet test</code> or <code>dotnet test *</code>).
        </p>
      </div>

      {rules.length === 0 ? (
        <p className="m-0 text-xs text-mute">No approval rules for the current project yet.</p>
      ) : (
        <ul className="m-0 flex list-none flex-col gap-2 p-0">
          {rules.map((r) => (
            <li key={r.id} className="flex flex-wrap items-center justify-between gap-2 rounded-[10px] bg-graphite px-3 py-2 text-xs">
              <div className="min-w-0 flex-1 space-x-2">
                <span className="font-mono text-mute">{r.id}</span>
                <span className="rounded bg-ink px-1.5 py-0.5 font-mono text-bone">{r.tool}</span>
                <span className="font-mono text-bone">{r.pattern}</span>
              </div>
              <div className="flex shrink-0 items-center gap-2">
                <Button size="sm" onClick={() => startEdit(r)}>Edit</Button>
                <Button size="sm" onClick={async () => { await api.approvalRules.remove(r.id); toast({ tone: 'pass', text: 'Rule deleted.' }); }}>
                  Delete
                </Button>
              </div>
            </li>
          ))}
        </ul>
      )}

      <form onSubmit={(e) => void save(e)} className="flex flex-wrap items-end gap-2">
        <label className="flex flex-col gap-1 text-xs text-mute">
          <span>Tool</span>
          <select value={tool} onChange={(e) => setTool(e.target.value)} className="h-9 rounded-[8px] bg-graphite px-2.5 font-mono text-xs text-bone">
            {RULE_TOOLS.map((t) => <option key={t} value={t}>{t}</option>)}
          </select>
        </label>
        <label className="flex min-w-52 flex-1 flex-col gap-1 text-xs text-mute">
          <span>Exact command, path, or server/tool (optional trailing *)</span>
          <input
            value={pattern}
            onChange={(e) => setPattern(e.target.value)}
            placeholder="dotnet test"
            className="h-9 rounded-[8px] bg-graphite px-2.5 font-mono text-xs text-bone"
            required
          />
        </label>
        <Button type="submit" size="sm" variant="primary" disabled={busy || !projectId}>
          {editingId ? 'Save rule' : 'Add rule'}
        </Button>
        {editingId && <Button size="sm" onClick={reset}>Cancel</Button>}
      </form>
    </div>
  );
}
