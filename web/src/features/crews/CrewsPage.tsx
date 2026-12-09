import { useEffect, useState } from 'react';
import {
  AGENTS,
  agentLabel,
  useApi,
  type AgentId,
  type CrewDiff,
  type CrewDryRunResult,
  type CrewProfile,
} from '../../api';
import { Button } from '../../components/Button';
import { Loading } from '../../components/Loading';
import { toast } from '../../components/toast';
import { ParticleRim } from '../../particles/ParticleSurface';
import { TopBarContent } from '../shell/TopBar';

/**
 * Crew Builder (/crews, Part F): edit agent instructions, narrow allowed tools,
 * set skill hints, compare against built-in, reset with one click, and run a $0 dry run.
 * Tool gate, cost caps, approval gates, PathGuard, and sandbox policy are read-only and never editable.
 */
export function CrewsPage() {
  const api = useApi();
  const [profile, setProfile] = useState<CrewProfile | null>(null);
  const [builtIn, setBuiltIn] = useState<CrewProfile | null>(null);
  const [diff, setDiff] = useState<CrewDiff | null>(null);
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState<string | null>(null);
  const [dryPrompt, setDryPrompt] = useState('');
  const [dryResult, setDryResult] = useState<CrewDryRunResult | null>(null);

  useEffect(() => {
    let alive = true;
    api.crew?.get().then((res) => {
      if (!alive) return;
      setProfile(res.profile);
      setBuiltIn(res.builtIn);
      setDiff(res.diff);
    }).catch((e) => {
      if (alive) setErr(e instanceof Error ? e.message : String(e));
    });
    return () => { alive = false; };
  }, [api]);

  if (!api.crew) {
    return (
      <div className="mx-auto max-w-[820px] px-8 py-12 text-sm text-mute">
        Crew builder is unavailable in this mode.
      </div>
    );
  }

  if (!profile || !builtIn) {
    return (
      <div className="mx-auto max-w-[820px] px-8 py-12">
        {err ? <p role="alert" className="text-sm text-fail">{err}</p> : <Loading label="Loading crew profile" />}
      </div>
    );
  }

  const updateAgent = (agent: AgentId, patch: Partial<CrewProfile['agents'][AgentId]>) => {
    setProfile((prev) => prev ? ({
      ...prev,
      agents: { ...prev.agents, [agent]: { ...prev.agents[agent], ...patch } },
    }) : prev);
  };

  const toggleTool = (agent: AgentId, tool: string, checked: boolean) => {
    const allowedByRole = new Set(builtIn.agents[agent]?.allowedTools ?? []);
    if (!allowedByRole.has(tool)) return;
    const current = new Set(profile.agents[agent]?.allowedTools ?? []);
    if (checked) current.add(tool);
    else current.delete(tool);
    updateAgent(agent, {
      allowedTools: (builtIn.agents[agent]?.allowedTools ?? []).filter((t) => current.has(t)),
    });
  };

  const saveProfile = async () => {
    setBusy(true);
    setErr(null);
    try {
      const res = await api.crew!.save(profile);
      setProfile(res.profile);
      setBuiltIn(res.builtIn);
      setDiff(res.diff);
      toast({ tone: 'pass', text: `Saved crew profile v${res.profile.version}.`, detail: `Profile ID: ${res.profile.id}` });
    } catch (e) {
      const msg = e instanceof Error ? e.message : String(e);
      setErr(msg);
      toast({ tone: 'fail', text: 'Could not save crew profile.', detail: msg });
    } finally {
      setBusy(false);
    }
  };

  const resetProfile = async () => {
    setBusy(true);
    setErr(null);
    try {
      const res = await api.crew!.reset();
      setProfile(res.profile);
      setBuiltIn(res.builtIn);
      setDiff(res.diff);
      setDryResult(null);
      toast({ tone: 'pass', text: 'Restored built-in crew.' });
    } finally {
      setBusy(false);
    }
  };

  const runDry = async () => {
    if (!dryPrompt.trim()) return;
    setBusy(true);
    setErr(null);
    try {
      const res = await api.crew!.dryRun(dryPrompt);
      setDryResult(res);
    } catch (e) {
      setErr(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="h-full overflow-y-auto" data-testid="crews-page">
      <div className="mx-auto max-w-[900px] px-8 pb-24 pt-10">
        <TopBarContent>
        <span className="truncate font-mono text-[12px] text-mute">
          Crew · {profile.name} ({profile.builtIn ? 'built-in' : `v${profile.version}`})
        </span>
      </TopBarContent>

      <div className="flex flex-wrap items-start justify-between gap-4">
        <div>
          <h1 className="m-0 text-xl font-medium text-bone">Crew builder</h1>
          <p className="mt-1 text-sm text-mute">
            Customize instructions, narrow per-agent tools, and suggest skill hints. Tool gates, cost caps, PathGuard, and sandbox rules stay locked.
          </p>
        </div>
        <div className="flex flex-wrap items-center gap-2">
          <Button onClick={() => void resetProfile()} disabled={busy || profile.builtIn} data-testid="crew-reset-btn">
            Reset to built-in
          </Button>
          <Button variant="primary" onClick={() => void saveProfile()} disabled={busy} data-testid="crew-save-btn">
            Save profile
          </Button>
        </div>
      </div>

      {err && <p role="alert" className="mt-4 rounded-[10px] border border-line bg-graphite px-3 py-2 text-xs text-fail">{err}</p>}

      <ParticleRim radius={14} className="mt-6 bg-ink p-5">
        <div className="flex flex-wrap items-center justify-between gap-3">
          <div className="flex flex-col gap-1">
            <label htmlFor="crew-name" className="font-mono text-[11px] uppercase text-mute">Profile name</label>
            <input
              id="crew-name"
              value={profile.name}
              onChange={(e) => setProfile({ ...profile, name: e.target.value })}
              className="h-9 w-72 rounded-[8px] bg-graphite px-3 text-sm text-bone"
            />
          </div>
          <div className="text-right font-mono text-[11px] text-mute">
            <div>ID: {profile.id}</div>
            <div>{diff?.customized ? `${diff.changes.length} agent(s) customized` : 'Matches built-in baseline'}</div>
          </div>
        </div>
      </ParticleRim>

      {diff && diff.customized && (
        <ParticleRim radius={14} className="mt-4 bg-ink p-5" data-testid="crew-diff">
          <h2 className="m-0 text-[15px] text-bone">Diff vs. built-in crew</h2>
          <ul className="mt-3 list-none space-y-2 p-0 text-xs text-mute">
            {diff.changes.map((c) => (
              <li key={c.agent} className="rounded-[8px] bg-graphite px-3 py-2">
                <span className="font-mono text-bone">{agentLabel(c.agent)}</span>
                {c.instructionsChanged && <span> · instructions edited</span>}
                {c.removedTools.length > 0 && <span> · removed tools: <code className="text-bone">{c.removedTools.join(', ')}</code></span>}
                {c.addedSkillHints.length > 0 && <span> · skill hints: <code className="text-bone">{c.addedSkillHints.join(', ')}</code></span>}
              </li>
            ))}
          </ul>
        </ParticleRim>
      )}

      <div className="mt-6 space-y-4">
        {AGENTS.map(({ id: agent, label }) => {
          const spec = profile.agents[agent];
          const allowedMax = builtIn.agents[agent]?.allowedTools ?? [];
          return (
            <ParticleRim key={agent} radius={14} className="bg-ink p-5" data-testid={`crew-agent-${agent}`}>
              <div className="flex items-baseline justify-between gap-2">
                <h2 className="m-0 text-[16px] text-bone">{label}</h2>
                <span className="font-mono text-[11px] text-mute">{agent}</span>
              </div>
              <div className="mt-3">
                <label htmlFor={`instr-${agent}`} className="block font-mono text-[11px] uppercase text-mute">Instructions (data hint only)</label>
                <textarea
                  id={`instr-${agent}`}
                  rows={2}
                  value={spec.instructions}
                  onChange={(e) => updateAgent(agent, { instructions: e.target.value })}
                  className="mt-1 w-full rounded-[8px] bg-graphite p-2.5 text-sm text-bone"
                />
              </div>
              <div className="mt-3">
                <span className="block font-mono text-[11px] uppercase text-mute">Allowed tools (narrow only)</span>
                <div className="mt-1.5 flex flex-wrap gap-2">
                  {allowedMax.map((tool) => {
                    const active = spec.allowedTools.includes(tool);
                    return (
                      <label key={tool} className="flex cursor-pointer items-center gap-1.5 rounded-[6px] bg-graphite px-2.5 py-1 font-mono text-xs text-bone">
                        <input
                          type="checkbox"
                          checked={active}
                          onChange={(e) => toggleTool(agent, tool, e.target.checked)}
                        />
                        <span>{tool}</span>
                      </label>
                    );
                  })}
                </div>
              </div>
              <div className="mt-3">
                <label htmlFor={`hints-${agent}`} className="block font-mono text-[11px] uppercase text-mute">Skill hints (comma-separated)</label>
                <input
                  id={`hints-${agent}`}
                  value={spec.skillHints.join(', ')}
                  onChange={(e) => updateAgent(agent, {
                    skillHints: e.target.value.split(',').map((s) => s.trim()).filter(Boolean),
                  })}
                  placeholder="e.g. clean-api, strict-types"
                  className="mt-1 h-9 w-full rounded-[8px] bg-graphite px-3 font-mono text-xs text-bone"
                />
              </div>
            </ParticleRim>
          );
        })}
      </div>

      <ParticleRim radius={14} className="mt-6 bg-ink p-5" data-testid="crew-dry-run">
        <h2 className="m-0 text-[16px] text-bone">Dry run ($0 scripted preview)</h2>
        <p className="mt-1 text-xs text-mute">
          Preview which agents and narrowed tools a prompt would touch without starting a run or spending budget.
        </p>
        <div className="mt-3 flex gap-2">
          <input
            aria-label="Dry run prompt"
            value={dryPrompt}
            onChange={(e) => setDryPrompt(e.target.value)}
            placeholder="Describe a task to preview..."
            className="h-9 flex-1 rounded-[8px] bg-graphite px-3 text-sm text-bone"
          />
          <Button onClick={() => void runDry()} disabled={busy || !dryPrompt.trim()}>Preview ($0)</Button>
        </div>
        {dryResult && (
          <div className="mt-4 space-y-2 text-xs" data-testid="crew-dry-run-result">
            <div className="font-mono text-mute">
              Profile: {dryResult.profileId} · Spend: ${dryResult.cost.toFixed(2)}
            </div>
            {dryResult.stages.map((st) => (
              <div key={st.agent} className="rounded-[8px] bg-graphite px-3 py-2">
                <div className="flex items-center justify-between">
                  <span className="font-medium text-bone">{agentLabel(st.agent)}</span>
                  <span className="font-mono text-[11px] text-mute">
                    {st.wouldWrite ? 'writes inside sandbox' : 'read-only / scoped'}{st.needsApproval ? ' · approval gate' : ''}
                  </span>
                </div>
                <div className="mt-1 font-mono text-[11px] text-mute">Tools: {st.tools.length ? st.tools.join(', ') : '(none)'}</div>
              </div>
            ))}
          </div>
        )}
      </ParticleRim>
      </div>
    </div>
  );
}
