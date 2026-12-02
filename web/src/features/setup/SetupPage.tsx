import { useEffect, useRef, useState, type ReactNode } from 'react';
import { useNavigate } from 'react-router';
import { useApi, useSettings } from '../../api';
import { Button } from '../../components/Button';
import { Wordmark } from '../../components/Wordmark';
import { Field, PasswordField } from '../../components/auth/Field';
import { ParticleLoader, ParticleRim, StatusDot } from '../../particles/ParticleSurface';
import type { Tone } from '../../particles/surfaceEngine';

import { mask } from '../../lib/format';
import { parseFolder } from '../../lib/folder';

function Line({ tone, children, role = 'status' }: { tone: Tone; children: ReactNode; role?: 'status' | 'alert' }) {
  return (
    <p role={role} className="m-0 mt-3 flex items-center gap-2.5 text-sm text-bone">
      <StatusDot tone={tone} />
      <span>{children}</span>
    </p>
  );
}

function Step({ n, title, done, disabled, children }: { n: number; title: string; done: boolean; disabled: boolean; children: ReactNode }) {
  return (
    <section aria-labelledby={`step-${n}`} className={`border-t border-line pt-5 first:border-t-0 first:pt-0 ${disabled ? 'opacity-60' : ''}`}>
      <h2 id={`step-${n}`} className="m-0 flex items-center gap-3 text-[15px]">
        <span className="font-mono text-[11px] text-mute">{n} / 3</span>
        {title}
        {done && <span className="ml-auto flex items-center gap-2 font-sans text-[13px] font-normal text-mute"><StatusDot tone="pass" />Done</span>}
      </h2>
      <div className="mt-3" inert={disabled}>{children}</div>
    </section>
  );
}

/** First-run setup: a model key, a project folder, and a check that Docker is running. */
export function SetupPage() {
  const api = useApi();
  const settings = useSettings();
  const navigate = useNavigate();

  const savedKey = settings.modelKeys[0];
  const [key, setKey] = useState('');
  const [keyErr, setKeyErr] = useState<string | undefined>();
  const [keyTest, setKeyTest] = useState<'idle' | 'testing' | 'ok'>('idle');
  const [keyTestMessage, setKeyTestMessage] = useState('');

  const project = settings.projectId ? api.projects.get(settings.projectId) : undefined;
  const [folder, setFolder] = useState('');
  const [folderErr, setFolderErr] = useState<string | undefined>();

  const [docker, setDocker] = useState<'idle' | 'checking' | 'running' | 'down'>('idle');
  const checkSeq = useRef(0);

  useEffect(() => { document.title = 'Krevu – Setup'; }, []);

  const check = async () => {
    const seq = ++checkSeq.current;
    setDocker('checking');
    const r = await api.settings.checkDocker();
    if (seq === checkSeq.current) setDocker(r.running ? 'running' : 'down');
  };

  // The Docker check runs as soon as a project is chosen.
  useEffect(() => {
    if (project && docker === 'idle') void check();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [project]);

  const testKey = async () => {
    if (!key.trim()) { setKeyErr('Enter a key first.'); return; }
    setKeyErr(undefined);
    setKeyTest('testing');
    const r = await api.settings.testModelKey(key);
    setKeyTest(r.ok ? 'ok' : 'idle');
    setKeyTestMessage(r.message);
    if (!r.ok) setKeyErr(r.message);
  };

  const saveKey = () => {
    if (!key.trim()) { setKeyErr('Enter a key first.'); return; }
    api.settings.addModelKey('Anthropic', key.trim());
    setKey('');
    setKeyTest('idle');
  };

  const chooseFolder = async () => {
    if (!folder.trim()) { setFolderErr('Enter a folder path, or use the demo project.'); return; }
    const r = parseFolder(folder);
    if (!r.ok) { setFolderErr(r.error); return; }
    setFolderErr(undefined);
    try {
      api.settings.update({ projectId: (await api.projects.add(r.path)).id });
    } catch (e) {
      setFolderErr(e instanceof Error ? e.message : 'That folder could not be opened.');
    }
  };
  const pickDemo = async () => api.settings.update({ projectId: (await api.projects.addDemo()).id });

  const finish = () => {
    api.settings.update({ setupComplete: true });
    navigate('/', { replace: true });
  };

  return (
    <div className="min-h-dvh bg-void text-bone">
      <header className="flex h-16 items-center px-4 min-[900px]:px-8"><Wordmark /></header>
      <main className="mx-auto w-full max-w-[580px] px-4 pb-16">
        <h1 className="m-0 text-2xl">Set up Krevu</h1>
        <p className="mt-2 text-mute">Three things before the first run. Everything stays on this machine.</p>
        <ParticleRim radius={20} className="mt-6 flex flex-col gap-6 bg-ink p-5 min-[900px]:p-8">
          <Step n={1} title="Add a model key" done={!!savedKey} disabled={false}>
            {savedKey ? (
              <div className="flex flex-wrap items-center gap-3 text-sm">
                <span className="font-mono text-[13px] text-bone">{savedKey.provider} · {mask(savedKey.key)}</span>
                <Line tone="pass">Key saved on this machine.</Line>
              </div>
            ) : (
              <>
                <PasswordField
                  id="model-key" label="Anthropic API key" placeholder="sk-ant-…" autoComplete="off" spellCheck={false}
                  value={key} error={keyErr}
                  onChange={(e) => { setKey(e.target.value); setKeyTest('idle'); }}
                />
                <p className="m-0 mt-2 text-[13px] text-mute">Stored only on this machine. You can add keys for other providers in Settings.</p>
                <div className="mt-4 flex flex-wrap gap-3">
                  <Button onClick={() => void testKey()} disabled={keyTest === 'testing'}>
                    {keyTest === 'testing' ? <><ParticleLoader /> Testing…</> : 'Test'}
                  </Button>
                  <Button variant="primary" onClick={saveKey}>Save key</Button>
                </div>
                {keyTest === 'ok' && <Line tone="pass">{keyTestMessage}</Line>}
              </>
            )}
          </Step>

          <Step n={2} title="Choose a project folder" done={!!project} disabled={!savedKey}>
            {project ? (
              <div className="flex flex-wrap items-center gap-3 text-sm">
                <span className="font-mono text-[13px]">{project.name}</span>
                <span className="text-mute">{project.folder}</span>
                <button type="button" className="ml-auto rounded text-sm text-bone underline underline-offset-4" onClick={() => { api.settings.update({ projectId: null }); setDocker('idle'); }}>Change</button>
              </div>
            ) : (
              <>
                <Field id="folder" label="Folder" placeholder="~/code/my-app" value={folder} error={folderErr} onChange={(e) => setFolder(e.target.value)} onKeyDown={(e) => { if (e.key === 'Enter') void chooseFolder(); }} />
                <div className="mt-4 flex flex-wrap gap-3">
                  <Button onClick={() => void chooseFolder()}>Use this folder</Button>
                  <Button variant="primary" onClick={() => void pickDemo()}>Use demo project</Button>
                </div>
              </>
            )}
          </Step>

          <Step n={3} title="Check Docker" done={docker === 'running'} disabled={!project}>
            {docker === 'checking' && (
              <p role="status" className="m-0 flex items-center gap-2.5 text-sm text-bone"><ParticleLoader /> Checking Docker…</p>
            )}
            {docker === 'running' && <Line tone="pass">Docker is running.</Line>}
            {docker === 'down' && (
              <>
                <Line tone="caution" role="alert">Docker isn't running.</Line>
                <p className="m-0 mt-2 text-[13px] text-mute">Start Docker Desktop, then retry. Until then runs are blocked; the editor still works.</p>
                <div className="mt-3 flex flex-wrap items-center gap-4">
                  <Button onClick={() => void check()}>Retry</Button>
                  <a className="rounded text-sm text-bone underline underline-offset-4" href="https://docs.docker.com/desktop/" target="_blank" rel="noreferrer">How to fix this</a>
                </div>
              </>
            )}
            {docker === 'idle' && <p className="m-0 text-sm text-mute">Runs after you choose a project.</p>}
          </Step>

          <div className="border-t border-line pt-5">
            <Button variant="primary" block disabled={!savedKey || !project || docker === 'checking' || docker === 'idle'} onClick={finish}>
              {docker === 'down' ? 'Finish without Docker' : 'Finish setup'}
            </Button>
          </div>
        </ParticleRim>
      </main>
    </div>
  );
}
