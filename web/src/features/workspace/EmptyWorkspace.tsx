import { useState } from 'react';
import { Scene } from '../../particles/Scene';
import { prefersReducedMotion } from '../../particles/loop';
import { useMedia } from '../../lib/useMedia';
import { NARROW_QUERY, PARTICLE_BUDGET } from '../shell/store';
import { OpenFolderDialog } from './OpenFolderDialog';
import { PromptBox, StartBlocked } from './PromptBox';
import { TemplatesDialog } from './TemplatesDialog';
import { useWorkspace } from './store';
import { useStartRun } from './useStartRun';
import { EXAMPLE_PROMPTS } from './constants';

/** No chat yet: one prompt box, three example prompts, "Open an existing folder", and the Ring. */
export function EmptyWorkspace({ projectName }: { projectName?: string }) {
  const narrow = useMedia(NARROW_QUERY);
  const { startNew } = useStartRun();
  const blocked = useWorkspace((s) => s.blocked);
  const draft = useWorkspace((s) => s.draft);
  const setDraft = useWorkspace((s) => s.setDraft);
  const [folderOpen, setFolderOpen] = useState(false);
  const [templatesOpen, setTemplatesOpen] = useState(false);
  const [start] = useState(() => (prefersReducedMotion() ? 'still' : 'idle') as 'still' | 'idle');

  return (
    <section aria-labelledby="empty-title" className="flex h-full min-h-0 flex-col">
      {/* The Ring fills the empty area above; the prompt box sits below it, never on it. */}
      <Scene
        start={start}
        docked
        count={narrow ? 1200 : 3000}
        budget={narrow ? PARTICLE_BUDGET.narrow : PARTICLE_BUDGET.desktop}
        className="min-h-[140px] flex-1"
      />
      <div className="mx-auto w-full max-w-[640px] shrink-0 px-4 pb-6 pt-2">
        <h1 id="empty-title" className="m-0 text-xl">What should the crew build?</h1>
        <p className="mt-1 text-sm text-mute">{projectName ? `In ${projectName}. ` : ''}Describe it in plain words. The Architect returns a plan for you to approve before any code is written.</p>
        <div className="mt-4">
          <PromptBox id="first-prompt" label="Describe what to build" placeholder="Build a REST API with auth…" submitLabel="Start" shared onSubmit={startNew} autoFocus={!narrow} />
        </div>
        {blocked && <div className="mt-3"><StartBlocked reason={blocked} onRetry={() => void startNew(draft)} /></div>}
        <div className="mt-4 flex flex-wrap items-center gap-2" role="group" aria-label="Example prompts">
          {EXAMPLE_PROMPTS.map((p) => (
            <button key={p} type="button" onClick={() => { setDraft(p); void startNew(p); }} className="h-8 rounded-full border border-line px-3 text-[13px] text-bone hover:border-mute">
              {p}
            </button>
          ))}
        </div>
        <div className="mt-4 flex flex-wrap items-center gap-4">
          <button type="button" onClick={() => setFolderOpen(true)} className="rounded text-sm text-bone underline underline-offset-4">Open an existing folder</button>
          <button type="button" onClick={() => setTemplatesOpen(true)} data-testid="open-templates-button" className="rounded text-sm text-bone underline underline-offset-4">Browse templates (Web, App, Backend)</button>
        </div>
      </div>
      <OpenFolderDialog open={folderOpen} onClose={() => setFolderOpen(false)} />
      <TemplatesDialog
        open={templatesOpen}
        onClose={() => setTemplatesOpen(false)}
        onPickPrompt={(prompt) => setDraft(prompt)}
        onStartPrompt={(prompt) => { setDraft(prompt); void startNew(prompt); }}
      />
    </section>
  );
}
