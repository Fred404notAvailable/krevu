import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it } from 'vitest';
import { MemoryRouter } from 'react-router';
import { ApiContext } from '../../api';
import { createMockApi } from '../../api/mock';
import { memoryStore } from '../../api/mock/storage';
import { buildTrace } from '../runs/trace';
import { emptyRun, reduceRun } from '../runs/runView';
import { attachmentValidationProblem, CANNOT_VIEW_IMAGE_MESSAGE } from './attachments';
import { RunPanel } from './RunPanel';
import { TracePanel } from './TracePanel';
import type { Current } from './useCurrent';

describe('file attachments (Phase 8 Step 3)', () => {
  it('validates file limits and types before upload', () => {
    expect(attachmentValidationProblem({ name: 'report.pdf', size: 1024 }, 0)).toBeNull();
    expect(attachmentValidationProblem({ name: 'malware.exe', size: 100 }, 0)).toContain('unsupported');
    expect(attachmentValidationProblem({ name: 'huge.txt', size: 20 * 1024 * 1024 + 1 }, 0)).toContain('20 MB');
    expect(attachmentValidationProblem({ name: 'eleventh.txt', size: 10 }, 10)).toContain('10');
  });

  it('reduces attachment.added into RunPanel (showing image notice) and names/sizes only into TracePanel', async () => {
    const api = createMockApi({ store: memoryStore() });
    const proj = await api.projects.addDemo();
    api.settings.addModelKey('DeepSeek', 'sk-test-123');

    const txtFile = new File(['hello attachment\nSECRET_CONTENT_NOT_IN_TRACE'], 'spec.txt', { type: 'text/plain' });
    const imgFile = new File([new Uint8Array([0x89, 0x50, 0x4e, 0x47])], 'screen.png', { type: 'image/png' });
    const att1 = await api.runs.uploadAttachment(txtFile);
    const att2 = await api.runs.uploadAttachment(imgFile);

    const chat = await api.chats.create({ projectId: proj.id, prompt: 'Inspect attached files' });
    const started = await api.runs.start({
      chatId: chat.id,
      prompt: 'Inspect attached files',
      attachments: [att1.id, att2.id],
    });
    expect(started.ok).toBe(true);
    if (!started.ok) return;

    const events = api.runs.events(started.runId);
    let view = emptyRun(started.runId);
    for (const e of events) view = reduceRun(view, e);
    expect(view.attachments).toHaveLength(2);
    expect(view.attachments[0].extractionStatus).toBe('extracted');
    expect(view.attachments[1].extractionStatus).toBe('image');

    const cur: Current = {
      project: proj, chat: undefined, runId: started.runId, view, files: [], file: () => undefined, readOnly: false, write: () => {},
    };
    const panelHtml = renderToStaticMarkup(
      <MemoryRouter>
        <ApiContext.Provider value={api}><RunPanel cur={cur} /></ApiContext.Provider>
      </MemoryRouter>,
    );
    expect(panelHtml).toContain('data-testid="run-attachments"');
    expect(panelHtml).toContain('spec.txt');
    expect(panelHtml).toContain('screen.png');
    expect(panelHtml).toContain(CANNOT_VIEW_IMAGE_MESSAGE);

    const trace = buildTrace(started.runId, 'done', events);
    expect(trace.attachments).toEqual([
      { name: 'spec.txt', sizeBytes: att1.sizeBytes },
      { name: 'screen.png', sizeBytes: att2.sizeBytes },
    ]);
    expect(JSON.stringify(trace)).not.toContain('SECRET_CONTENT_NOT_IN_TRACE');
    const mockTrace = await api.runs.trace(started.runId);
    expect(mockTrace.attachments).toEqual(trace.attachments);
    const traceHtml = renderToStaticMarkup(
      <MemoryRouter>
        <ApiContext.Provider value={api}><TracePanel view={view} /></ApiContext.Provider>
      </MemoryRouter>,
    );
    expect(traceHtml).toContain('The trace appears when the run has finished.');
  });
});
