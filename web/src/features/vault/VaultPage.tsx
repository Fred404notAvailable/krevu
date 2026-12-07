import { useEffect, useState } from 'react';
import { useApi, type VaultSkillItem } from '../../api';
import { Loading } from '../../components/Loading';
import { ParticleRim } from '../../particles/ParticleSurface';
import { TopBarContent } from '../shell/TopBar';

/**
 * Vault (/vault): read-only browser & FTS5 search over selected, licensed, validated skills
 * in registry.db. Agents reach these via vault.search_skills / vault.read_skill behind ToolPolicy.
 */
export function VaultPage() {
  const api = useApi();
  const [query, setQuery] = useState('');
  const [skills, setSkills] = useState<VaultSkillItem[] | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (!api.vault) return;
    let alive = true;
    const t = setTimeout(() => {
      void api.vault!.skills(query)
        .then((res) => {
          if (!alive) return;
          setSkills(res.skills);
          setError(res.error ?? null);
        })
        .catch((e) => {
          if (alive) {
            setError(e instanceof Error ? e.message : String(e));
            setSkills([]);
          }
        });
    }, query ? 150 : 0);
    return () => { alive = false; clearTimeout(t); };
  }, [api, query]);

  return (
    <div className="h-full overflow-y-auto" data-testid="vault-page">
      <div className="mx-auto max-w-[900px] px-8 pb-24 pt-10">
        <TopBarContent>
          <span className="truncate font-mono text-[12px] text-mute">
            Vault · {skills ? `${skills.length} skill${skills.length === 1 ? '' : 's'}` : 'Loading'}
          </span>
        </TopBarContent>

        <h1 className="m-0 text-xl font-medium text-bone">Vault</h1>
        <p className="mt-1 text-sm text-mute">
          Browse and search approved skills selected in the registry. Curated offline via <code className="font-mono text-bone">vault-tools</code>; agents read them only through the API tool gate.
        </p>

        <div className="mt-5">
          <label htmlFor="vault-search" className="sr-only">Search vault skills</label>
          <input
            id="vault-search"
            value={query}
            onChange={(e) => setQuery(e.target.value)}
            placeholder="Search selected skills by keyword (e.g. react, security, fastapi, dotnet)..."
            className="h-10 w-full rounded-[10px] border border-line bg-graphite px-3 text-sm text-bone placeholder:text-mute"
          />
        </div>

        {error && (
          <p role="alert" className="mt-4 rounded-[10px] border border-line bg-ink px-3 py-2 text-xs text-fail">
            {error}
          </p>
        )}

        {!skills ? (
          <div className="mt-6"><Loading label="Loading Vault skills" /></div>
        ) : skills.length === 0 ? (
          <ParticleRim radius={14} className="mt-6 bg-ink p-6">
            <p className="m-0 text-sm text-mute">
              {query.trim() ? `No approved skills matched "${query}".` : 'No selected skills found in the vault registry.'}
            </p>
          </ParticleRim>
        ) : (
          <div className="mt-5 grid gap-3 sm:grid-cols-2">
            {skills.map((s) => (
              <ParticleRim key={s.name} radius={12} className="bg-ink p-4">
                <div className="font-mono text-xs font-medium text-bone">{s.name}</div>
                <p className="m-0 mt-1.5 text-xs leading-relaxed text-mute">{s.description || 'No description.'}</p>
              </ParticleRim>
            ))}
          </div>
        )}
      </div>
    </div>
  );
}
