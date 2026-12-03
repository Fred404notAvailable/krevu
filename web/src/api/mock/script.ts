/**
 * The content of the simulated run: the demo project's files, the plan, what
 * each agent writes, the tests, the failing test and the two heal patches.
 * Deterministic: the same prompt always produces the same run.
 */

import type { AgentId, DeveloperSubagent, Plan, ProjectFile } from '../types.ts';
import demoProject from './demoProject.json';
import demoStory from './demoStory.json';

export const DEMO_PROJECT = { name: 'krevu-demo', folder: '~/code/krevu-demo', branch: 'main' };

// The demo project and the story's code are the same ones the real API and the worker use
// (contracts/demo-project.json and contracts/demo-story.json); these are checked copies.
const SERVER_BEFORE: string = demoProject['src/server.ts'];

export const DEMO_FILES: ProjectFile[] = Object.entries(demoProject as Record<string, string>).map(([path, content]) => ({ path, content }));

export const SERVER_AFTER: string = demoStory.files['src/server.ts'];
const DB: string = demoStory.files['src/db.ts'];
const AUTH: string = demoStory.files['src/auth.ts'];
export const USERS_V1: string = demoStory.users.v1;
/** The first heal attempt, which still fails (the 404 check after the 403 check). */
export const USERS_V2: string = demoStory.users.partial;
export const USERS_V3: string = demoStory.users.fixed;
const TESTS_FILE: string = demoStory.files['tests/users.test.ts'];

export const TEST_NAMES: string[] = demoStory.tests;

export const FAILING_TEST = { ...demoStory.failingTest };

export const HEAL_PATH = 'src/users.ts';

/** What each build step writes. Order is the order the Developer's subagents finish, interleaved. */
export interface BuildWrite {
  agent: AgentId;
  subagent?: DeveloperSubagent;
  path: string;
  before: string | null;
  after: string;
  tool: string;
}

export const BUILD_WRITES: Record<string, BuildWrite> = {
  db: { agent: 'developer', subagent: 'db', path: 'src/db.ts', before: null, after: DB, tool: 'write_file src/db.ts' },
  users: { agent: 'developer', subagent: 'api_backend', path: 'src/users.ts', before: null, after: USERS_V1, tool: 'write_file src/users.ts' },
  auth: { agent: 'developer', subagent: 'api_backend', path: 'src/auth.ts', before: null, after: AUTH, tool: 'write_file src/auth.ts' },
  server: { agent: 'developer', subagent: 'api_backend', path: 'src/server.ts', before: SERVER_BEFORE, after: SERVER_AFTER, tool: 'edit_file src/server.ts' },
  tests: { agent: 'developer', subagent: 'test_engineer', path: 'tests/users.test.ts', before: null, after: TESTS_FILE, tool: 'write_file tests/users.test.ts' },
};

export const PLAN_FILES = ['src/server.ts', 'src/db.ts', 'src/auth.ts', 'src/users.ts', 'tests/users.test.ts'];

export const ESTIMATED_COST = 0.38;

/** The vault skills the Prompt optimizer picks for the demo prompt. */
export const SKILLS = [
  { name: 'api-design-principles', reason: 'The prompt asks for a REST API: routes, status codes and errors.' },
  { name: 'owasp-audit', reason: 'The prompt adds auth, so the crew checks it against the OWASP list.' },
];

/**
 * The same plan in its strict form (contracts/schema/plan.schema.json). The DB
 * and auth tasks run in parallel; their files do not overlap.
 */
export const PLAN: Plan = {
  summary: 'A users API guarded by signed tokens, on a users table (in memory in the demo), with tests.',
  risks: ['Deleting a user who does not exist must answer 404, not crash.', 'Tokens are signed with a development secret until JWT_SECRET is set.'],
  tasks: [
    { id: 'db', title: 'Users table and queries', description: 'A users table and the queries: find, list and delete a user.',
      subagent: 'db', filesAllowed: ['src/db.ts'], dependsOn: [], acceptance: ['findUser returns undefined for an unknown id'] },
    { id: 'auth', title: 'JWT middleware', description: 'requireAuth checks the bearer token; signToken issues one for 15 minutes.',
      subagent: 'api_backend', filesAllowed: ['src/auth.ts'], dependsOn: [], acceptance: ['A missing token gets 401'] },
    { id: 'routes', title: 'Users routes', description: 'GET and DELETE /users/:id behind requireAuth, wired into the server.',
      subagent: 'api_backend', filesAllowed: ['src/users.ts', 'src/server.ts'], dependsOn: ['db', 'auth'],
      acceptance: ['DELETE /users/:id answers 404 for an unknown user', 'Users can only delete themselves'] },
    { id: 'tests', title: 'Tests for users and auth', description: 'Five tests covering sign-in, reading and deleting users.',
      subagent: 'test_engineer', filesAllowed: ['tests/users.test.ts'], dependsOn: ['routes'], acceptance: ['All five tests pass'] },
  ],
};

/** A short chat title from the first prompt. */
export function titleFromPrompt(prompt: string): string {
  const t = prompt.trim().replace(/\s+/g, ' ').replace(/[.?!]+$/, '');
  const short = t.length > 48 ? `${t.slice(0, 45).replace(/\s+\S*$/, '')}…` : t;
  return short ? short[0].toUpperCase() + short.slice(1) : 'New chat';
}

export function planMarkdown(prompt: string, version: number, cap: number, reason?: string): string {
  const lines = [
    `# Plan: ${titleFromPrompt(prompt)}`,
    '',
    `Version ${version} · Architect`,
    '',
    '## What will be built',
    '- REST routes for users: `GET /users/:id` and `DELETE /users/:id`',
    '- JWT auth middleware that guards `/users`',
    '- A `users` table (in memory) and its queries',
  ];
  if (reason) {
    lines.push('', '## Changed after your note', `> ${reason}`, '', '- Revised the routes and checks to follow your note.', '- Kept the same files, so the estimate is unchanged.');
  }
  lines.push(
    '',
    '## Files',
    '- `src/server.ts` (change)',
    '- `src/db.ts` (new)',
    '- `src/auth.ts` (new)',
    '- `src/users.ts` (new)',
    '- `tests/users.test.ts` (new)',
    '',
    '## Crew',
    '- API developer: auth in `src/auth.ts`, routes in `src/users.ts` and `src/server.ts`',
    '- DB developer: `src/db.ts`',
    '- Test engineer: 5 tests in `tests/users.test.ts`',
    '- QA runs the tests; Security checks the change; Review and you approve it; DevOps commits it',
    '',
    '## Estimate',
    `About 42,000 tokens, $${ESTIMATED_COST.toFixed(2)}. Your cap is $${cap.toFixed(2)} per run.`,
    '',
  );
  return lines.join('\n');
}

/** How many waves the plan runs in: tasks whose dependencies are done run together (fake/script.py plan_waves). */
export function planWaves(plan: Plan): number {
  const done = new Set<string>();
  let waves = 0;
  while (done.size < plan.tasks.length) {
    const wave = plan.tasks.filter((t) => !done.has(t.id) && t.dependsOn.every((d) => done.has(d))).map((t) => t.id);
    if (!wave.length) break;
    wave.forEach((id) => done.add(id));
    waves += 1;
  }
  return waves;
}
