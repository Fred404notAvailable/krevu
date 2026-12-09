import { renderToStaticMarkup } from 'react-dom/server';
import { MemoryRouter } from 'react-router';
import { describe, expect, it } from 'vitest';
import { ApiContext } from '../../api';
import { createMockApi } from '../../api/mock';
import { memoryStore } from '../../api/mock/storage';
import { CrewsPage } from './CrewsPage';
import { VaultPage } from '../vault/VaultPage';
import { SandboxPage } from '../sandbox/SandboxPage';

describe('Crew Builder (Part F)', () => {
  it('renders Crew builder route and enforces narrowed profiles, $0 dry run, and reset', async () => {
    const api = createMockApi({ store: memoryStore() });
    const html = renderToStaticMarkup(
      <MemoryRouter>
        <ApiContext.Provider value={api}>
          <CrewsPage />
        </ApiContext.Provider>
      </MemoryRouter>,
    );
    expect(html).toContain('Loading crew profile');

    const vaultHtml = renderToStaticMarkup(
      <MemoryRouter>
        <ApiContext.Provider value={api}>
          <VaultPage />
        </ApiContext.Provider>
      </MemoryRouter>,
    );
    expect(vaultHtml).toContain('Vault');

    const sandboxHtml = renderToStaticMarkup(
      <MemoryRouter>
        <ApiContext.Provider value={api}>
          <SandboxPage />
        </ApiContext.Provider>
      </MemoryRouter>,
    );
    expect(sandboxHtml).toContain('Sandbox');

    const initial = await api.crew!.get();
    expect(initial.profile.id).toBe('builtin');
    expect(initial.diff.customized).toBe(false);

    // Narrowing developer tools works and records diff.
    const next = structuredClone(initial.profile);
    next.agents.developer.allowedTools = next.agents.developer.allowedTools.filter((t) => t !== 'fs.delete');
    next.agents.developer.instructions = 'Keep edits focused.';
    const saved = await api.crew!.save(next);
    expect(saved.diff.customized).toBe(true);
    expect(saved.diff.changes[0]?.removedTools).toEqual(['fs.delete']);

    // Trying to widen qa with fs.write is rejected.
    const widened = structuredClone(saved.profile);
    widened.agents.qa.allowedTools = [...widened.agents.qa.allowedTools, 'fs.write'];
    await expect(api.crew!.save(widened)).rejects.toThrow(/cannot add tool/i);

    // Dry run spends $0 and reflects narrowed tool list.
    const dry = await api.crew!.dryRun('Add health endpoint');
    expect(dry.cost).toBe(0);
    const devStage = dry.stages.find((s) => s.agent === 'developer')!;
    expect(devStage.tools).not.toContain('fs.delete');

    // One-click reset restores built-in baseline.
    const reset = await api.crew!.reset();
    expect(reset.profile.id).toBe('builtin');
    expect(reset.diff.customized).toBe(false);
  });
});
