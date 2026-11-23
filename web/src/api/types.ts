/** Domain types shared by every API and every screen. */

export type AgentId = 'architect' | 'apiDev' | 'dbDev' | 'authDev' | 'tests' | 'review';

export const AGENTS: ReadonlyArray<{ id: AgentId; label: string }> = [
  { id: 'architect', label: 'Architect' },
  { id: 'apiDev', label: 'API dev' },
  { id: 'dbDev', label: 'DB dev' },
  { id: 'authDev', label: 'Auth dev' },
  { id: 'tests', label: 'Tests' },
  { id: 'review', label: 'Review' },
];

export const agentLabel = (id: AgentId | 'user'): string =>
  id === 'user' ? 'You' : AGENTS.find((a) => a.id === id)?.label ?? id;

export interface Session {
  userId: string;
  email: string;
  name: string;
}

export interface ModelKey {
  id: string;
  provider: string;
  /** Stored on this machine only. Shown masked. */
  key: string;
  addedAt: number;
}

/** Simulator switches (Settings → Developer). */
export interface DevSwitches {
  dockerDown: boolean;
  noModelKey: boolean;
  healingExhausted: boolean;
  slowMode: boolean;
  modelApiOffline: boolean;
}

export interface Settings {
  setupComplete: boolean;
  modelKeys: ModelKey[];
  /** Current project. */
  projectId: string | null;
  /** Cost cap per run, in US dollars. */
  costCap: number;
  models: Record<AgentId, string>;
  approvals: { gateBeforeWrite: boolean };
  dev: DevSwitches;
}

export const MODEL_CHOICES = ['claude-opus-5-5', 'claude-sonnet-5-5', 'claude-haiku-5-5', 'Local model (Ollama)'] as const;

export interface Project {
  id: string;
  name: string;
  folder: string;
  folderExists: boolean;
  branch: string;
}

export interface ProjectFile {
  path: string;
  content: string;
}

/** The status word every list shows. */
export type ChatStatus = 'running' | 'needs-you' | 'done' | 'failed' | 'idle';

export const STATUS_WORD: Record<ChatStatus, string> = {
  running: 'Running',
  'needs-you': 'Needs you',
  done: 'Done',
  failed: 'Failed',
  idle: 'No run',
};

export interface ChatMessage {
  id: string;
  role: 'user' | 'crew' | 'system';
  text: string;
  at: number;
}

export interface Chat {
  id: string;
  title: string;
  projectId: string;
  createdAt: number;
  updatedAt: number;
  pinned: boolean;
  archived: boolean;
  messages: ChatMessage[];
  runIds: string[];
}

export interface ChatSummary extends Chat {
  status: ChatStatus;
  lastMessage: string;
  projectName: string;
  /** The project folder can't be found: open read-only. */
  folderMissing: boolean;
}

export type RunPhase =
  | 'planning' | 'plan-gate' | 'building' | 'write-gate' | 'testing' | 'healing' | 'handback'
  | 'review-gate' | 'done' | 'failed';

export interface RunSummary {
  id: string;
  chatId: string;
  projectId: string;
  prompt: string;
  phase: RunPhase;
  paused: boolean;
  startedAt: number;
  finishedAt?: number;
  cost: number;
}

export interface TestResult {
  name: string;
  status: 'pass' | 'fail' | 'pending';
  ms?: number;
}
