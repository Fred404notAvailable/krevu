import { useCallback, useEffect, useState } from 'react';
import { useNavigate } from 'react-router';
import { useApi, useSettings } from '../../api';
import { Button } from '../../components/Button';
import { toast } from '../../components/toast';
import { ParticleRim, StatusDot } from '../../particles/ParticleSurface';
import { TopBarContent } from '../shell/TopBar';

/**
 * Sandbox (/sandbox): real Docker engine check + active run containers.
 */
export function SandboxPage() {
  const api = useApi();
  const s = useSettings();
  const navigate = useNavigate();
  const [dockerRunning, setDockerRunning] = useState<boolean | null>(null);
  const [containers, setContainers] = useState<string[]>([]);
  const [checking, setChecking] = useState(false);

  const refresh = useCallback(async (showToast = false) => {
    setChecking(true);
    try {
      if (api.sandbox) {
        const st = await api.sandbox.status();
        const effective = st.dockerRunning && !s.dev.dockerDown;
        setDockerRunning(effective);
        setContainers(st.containers);
        if (showToast) {
          toast(effective
            ? { tone: 'pass', text: 'Docker is running.' }
            : { tone: 'caution', text: "Docker isn't running.", detail: s.dev.dockerDown ? 'Settings → Developer → "Docker down" simulator is ON.' : 'Start Docker Desktop, then retry.' });
        }
      } else {
        const r = await api.settings.checkDocker();
        setDockerRunning(r.running);
        setContainers([]);
      }
    } finally {
      setChecking(false);
    }
  }, [api, s.dev.dockerDown]);

  useEffect(() => {
    let alive = true;
    const load = async () => {
      if (api.sandbox) {
        const st = await api.sandbox.status();
        if (!alive) return;
        setDockerRunning(st.dockerRunning && !s.dev.dockerDown);
        setContainers(st.containers);
      } else {
        const r = await api.settings.checkDocker();
        if (!alive) return;
        setDockerRunning(r.running);
        setContainers([]);
      }
    };
    void load();
    return () => { alive = false; };
  }, [api, s.dev.dockerDown]);

  return (
    <div className="h-full overflow-y-auto" data-testid="sandbox-page">
      <div className="mx-auto max-w-[900px] px-8 pb-24 pt-10">
        <TopBarContent>
          <span className="truncate font-mono text-[12px] text-mute">
            Sandbox · {dockerRunning === null ? 'Checking Docker' : dockerRunning ? 'Docker ready' : 'Docker unavailable'}
          </span>
        </TopBarContent>

        <div className="flex flex-wrap items-start justify-between gap-4">
          <div>
            <h1 className="m-0 text-xl font-medium text-bone">Sandbox</h1>
            <p className="mt-1 text-sm text-mute">
              Isolated offline Docker containers created for active runs, builds, tests, scans, and embedded VS Code.
            </p>
          </div>
          <Button size="sm" onClick={() => void refresh(true)} disabled={checking}>
            {checking ? 'Checking…' : 'Refresh status'}
          </Button>
        </div>

        {dockerRunning === false && (
          <div role="alert" className="mt-5 flex flex-wrap items-center gap-3 rounded-[10px] bg-graphite px-4 py-3 text-sm text-bone">
            <StatusDot tone="caution" />
            <div className="min-w-0 flex-1">
              <div>Docker isn't running. Runs are blocked; the editor still works.</div>
              {s.dev.dockerDown && (
                <div className="mt-0.5 text-xs text-mute">
                  Note: <code className="text-bone">Settings → Developer → Docker down</code> simulator switch is turned on.
                </div>
              )}
            </div>
            {s.dev.dockerDown && (
              <Button size="sm" onClick={() => { api.settings.update({ dev: { dockerDown: false } }); void navigate('/settings#developer'); }}>
                Turn off simulator
              </Button>
            )}
            <a className="text-bone underline underline-offset-4" href="https://docs.docker.com/desktop/" target="_blank" rel="noreferrer">Fix guide</a>
          </div>
        )}

        <ParticleRim radius={14} className="mt-6 bg-ink p-5">
          <div className="flex items-center gap-2 text-sm text-bone">
            <StatusDot tone={dockerRunning ? 'pass' : 'caution'} />
            <span>
              {dockerRunning === null
                ? 'Checking Docker daemon…'
                : dockerRunning
                  ? 'Docker daemon is running (--network none sandboxes ready).'
                  : 'Docker daemon unavailable.'}
            </span>
          </div>
          <p className="m-0 mt-3 text-xs text-mute">
            {containers.length === 0
              ? 'No active run containers right now. Each run starts its own disposable container and removes it cleanly when done.'
              : `Active containers (${containers.length}):`}
          </p>
          {containers.length > 0 && (
            <ul className="mt-2 list-none space-y-1 p-0 font-mono text-xs text-bone">
              {containers.map((name) => (
                <li key={name} className="rounded-[6px] bg-graphite px-2.5 py-1.5">{name}</li>
              ))}
            </ul>
          )}
        </ParticleRim>
      </div>
    </div>
  );
}
