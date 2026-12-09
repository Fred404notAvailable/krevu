import type { ApprovalRulesApi } from '../interfaces.ts';
import type { ApprovalRule, SaveApprovalRuleRequest } from '../types.ts';
import { Emitter, uid, type KeyValueStore } from './storage.ts';

const ALLOWED_TOOLS = new Set(['shell.run', 'test.run', 'check.run', 'fs.write', 'fs.patch', 'fs.delete', 'mcp.call']);

function validate(tool: string, rawPattern: string): string | null {
  if (!ALLOWED_TOOLS.has(tool)) return 'Approval rules apply only to sandbox/approval tools.';
  const pattern = rawPattern.trim();
  if (!pattern || pattern.length > 240) return 'Pattern is required (at most 240 characters).';
  const star = pattern.indexOf('*');
  if (star >= 0 && (star !== pattern.length - 1 || pattern.slice(0, -1).length < 3)) {
    return 'Only a single trailing wildcard (*) after at least 3 characters is allowed.';
  }
  const sample = pattern.endsWith('*') ? pattern.slice(0, -1) : pattern;
  if (sample.includes('..') || sample.startsWith('/') || sample.startsWith('\\') || /^[a-zA-Z]:/.test(sample)) {
    return 'Pattern cannot traverse or target paths outside the workspace.';
  }
  if (tool === 'shell.run' && /\b(curl|wget|nc|ncat|ssh|sudo|rm\s+-rf\s+\/|git\s+push|--network)\b/i.test(sample)) {
    return 'Approval rules cannot override network or deny protections.';
  }
  if (tool === 'mcp.call' && (!pattern.includes('/') || pattern.startsWith('/') || pattern.endsWith('/'))) {
    return 'MCP rules use <server>/<tool>.';
  }
  return null;
}

export function createMockApprovalRules(store: KeyValueStore, now: () => number): ApprovalRulesApi {
  const KEY = 'approval-rules.v1';
  const changed = new Emitter();
  const read = (): ApprovalRule[] => store.get<ApprovalRule[]>(KEY, []);
  const write = (rules: ApprovalRule[]) => { store.set(KEY, rules); changed.emit(); };

  return {
    list: (projectId?: string) => {
      const all = read();
      return projectId ? all.filter((r) => r.projectId === projectId) : all;
    },
    async create(req: SaveApprovalRuleRequest): Promise<ApprovalRule> {
      const tool = req.tool.trim();
      const pattern = req.pattern.trim();
      const problem = validate(tool, pattern);
      if (problem) throw new Error(problem);
      const all = read();
      if (all.some((r) => r.projectId === req.projectId && r.tool === tool && r.pattern === pattern)) {
        throw new Error('Duplicate approval rule for this project.');
      }
      const created: ApprovalRule = {
        id: uid('rule'),
        projectId: req.projectId,
        tool,
        pattern,
        createdAt: new Date(now()).toISOString(),
      };
      write([...all, created]);
      return created;
    },
    async update(id: string, req: SaveApprovalRuleRequest): Promise<ApprovalRule> {
      const tool = req.tool.trim();
      const pattern = req.pattern.trim();
      const problem = validate(tool, pattern);
      if (problem) throw new Error(problem);
      const all = read();
      const idx = all.findIndex((r) => r.id === id);
      if (idx < 0) throw new Error('Approval rule not found.');
      const updated: ApprovalRule = { ...all[idx], projectId: req.projectId, tool, pattern };
      write(all.map((r, i) => (i === idx ? updated : r)));
      return updated;
    },
    async remove(id: string): Promise<void> {
      write(read().filter((r) => r.id !== id));
    },
    subscribe: (cb) => changed.on(cb),
  };
}
