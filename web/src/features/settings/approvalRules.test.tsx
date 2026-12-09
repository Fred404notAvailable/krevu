import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it } from 'vitest';
import { MemoryRouter } from 'react-router';
import { ApiContext } from '../../api';
import { createMockApi } from '../../api/mock';
import { memoryStore } from '../../api/mock/storage';
import { ApprovalRulesSection } from './ApprovalRulesSection';
import { TracePanel } from '../workspace/TracePanel';

describe('approval rules (Phase 8 Step 5)', () => {
  it('validates wildcard bounds and manages per-project rules in Settings', async () => {
    const api = createMockApi({ store: memoryStore() });
    const p1 = await api.projects.addDemo();
    api.settings.update({ projectId: p1.id });

    // Refuses bare wildcard, short prefix, mid-string wildcard, .. escapes, and network commands.
    await expect(api.approvalRules.create({ projectId: p1.id, tool: 'shell.run', pattern: '*' })).rejects.toThrow(/trailing wildcard/i);
    await expect(api.approvalRules.create({ projectId: p1.id, tool: 'shell.run', pattern: 'do*' })).rejects.toThrow(/3 characters/i);
    await expect(api.approvalRules.create({ projectId: p1.id, tool: 'shell.run', pattern: 'dot*test' })).rejects.toThrow(/trailing wildcard/i);
    await expect(api.approvalRules.create({ projectId: p1.id, tool: 'fs.write', pattern: '../secret.txt' })).rejects.toThrow(/workspace/i);
    await expect(api.approvalRules.create({ projectId: p1.id, tool: 'shell.run', pattern: 'curl https://example.com' })).rejects.toThrow(/network|deny/i);

    const rule = await api.approvalRules.create({ projectId: p1.id, tool: 'shell.run', pattern: 'dotnet test' });
    expect(api.approvalRules.list(p1.id)).toHaveLength(1);

    const updated = await api.approvalRules.update(rule.id, { projectId: p1.id, tool: 'shell.run', pattern: 'dotnet test *' });
    expect(updated.pattern).toBe('dotnet test *');

    const html = renderToStaticMarkup(
      <MemoryRouter>
        <ApiContext.Provider value={api}><ApprovalRulesSection /></ApiContext.Provider>
      </MemoryRouter>,
    );
    expect(html).toContain('data-testid="approval-rules-section"');
    expect(html).toContain('dotnet test *');
    expect(html).toContain(rule.id);

    await api.approvalRules.remove(rule.id);
    expect(api.approvalRules.list(p1.id)).toHaveLength(0);
  });

  it('renders TracePanel cleanly without breaking existing traces', () => {
    const api = createMockApi({ store: memoryStore() });
    const html = renderToStaticMarkup(
      <MemoryRouter>
        <ApiContext.Provider value={api}><TracePanel view={null} /></ApiContext.Provider>
      </MemoryRouter>,
    );
    expect(html).toContain('The trace appears when the run has finished.');
  });
});
