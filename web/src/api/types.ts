/**
 * Domain types shared by every API and every screen.
 *
 * Types that travel between the web app, the API and the worker are generated
 * from contracts/schema (generated/contracts.ts) and re-exported here. The rest
 * (session, settings, chats) are local to the web app for now.
 */

import type { AgentId, DeveloperSubagent } from './generated/contracts.ts';

export type {
  AgentId, ApprovalRule, ApprovalRuleList, Attachment, DeveloperSubagent, DraftProjectNotesResponse, MentionRef, Plan,
  PlanTask, Project, ProjectFile, ProjectMentionEntry, ProjectMentionList, ProjectNotes, ProjectNotesSummary, RunPhase,
  RunSummary, SaveApprovalRuleRequest, SaveTaskTemplateRequest, StartBlock, StartRunResult, TaskTemplate, TaskTemplateList,
  TestResult, TraceAttachment,
} from './generated/contracts.ts';

/** The crew, in the order a run reaches them. Healing is a loop QA and the Developer run, not an agent. */
export const AGENTS: ReadonlyArray<{ id: AgentId; label: string }> = [
  { id: 'prompt_optimizer', label: 'Prompt optimizer' },
  { id: 'architect', label: 'Architect' },
  { id: 'developer', label: 'Developer' },
  { id: 'qa', label: 'QA' },
  { id: 'security', label: 'Security' },
  { id: 'review', label: 'Review' },
  { id: 'devops', label: 'DevOps' },
];

/** The Developer's parts, each run as a subagent. */
export const SUBAGENTS: ReadonlyArray<{ id: DeveloperSubagent; label: string }> = [
  { id: 'db', label: 'DB developer' },
  { id: 'api_backend', label: 'API developer' },
  { id: 'frontend', label: 'Frontend developer' },
  { id: 'test_engineer', label: 'Test engineer' },
];

/** "Architect", or for the Developer the subagent's own name ("API developer"); "You" for the person. */
export const agentLabel = (id: AgentId | 'user', subagent?: DeveloperSubagent): string => {
  if (id === 'user') return 'You';
  if (id === 'developer' && subagent) return SUBAGENTS.find((s) => s.id === subagent)?.label ?? 'Developer';
  return AGENTS.find((a) => a.id === id)?.label ?? id;
};

export type UserRole = 'admin' | 'developer' | 'viewer';

export interface Session {
  userId: string;
  email: string;
  name: string;
  role?: UserRole;
}

export interface UserSummary {
  userId: string;
  email: string;
  name: string;
  role: UserRole;
  disabled: boolean;
  createdAt: string;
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
  /** The gateway the real model's prompts pass through (from the API's model config), or none. Read-only. */
  modelGateway?: string;
  /** Whether the active model config supports image inputs (images: true). Read-only. */
  modelImages?: boolean;
  /** Optional INR conversion rate per 1 USD from config/model.json. Read-only. */
  inrRate?: number;
  /** Optional ghost-text completion inside the embedded sandbox IDE (off by default). */
  ideCompletionEnabled?: boolean;
  /** Optional local approval history hints for Prompt Optimizer (off by default). */
  learnFromApprovals?: boolean;
  /** Days to retain finished run artifacts, screenshots, and rewind snapshots (0 = keep forever). */
  retentionDays?: number;
  dev: DevSwitches;
}

export interface HookSpec {
  id: string;
  phase: 'pre' | 'post';
  toolPattern: string;
  command: string;
  createdAt: string;
}

export interface IdeSessionInfo {
  url: string;
  sessionToken: string;
  startupMs: number;
  imageSizeBytes: number;
  memoryUsage: string;
  containerName: string;
}

export interface IdeSyncState {
  dirty: string[];
  pendingForAgent: string[];
  agentEdited: string[];
}

export interface DiffLineComment {
  path: string;
  line: number;
  body: string;
}

export interface PreviewSessionInfo {
  url: string;
  windowUrl?: string;
  previewToken: string;
  port: number;
  hostPort?: number;
  containerName: string;
}

export interface RunExecResult {
  ok: boolean;
  command: string;
  exitCode: number;
  timedOut: boolean;
  durationMs: number;
  stdout: string;
  stderr: string;
}

export interface SnapshotSummary {
  id: string;
  seq: number;
  step: string;
  at: string;
  fileCount: number;
  totalBytes: number;
}

export interface UndoRunResult {
  ok: boolean;
  runId: string;
  branch: string;
  commitSha: string;
}

export interface AgentProfileSpec {
  instructions: string;
  allowedTools: string[];
  skillHints: string[];
}

export interface CrewProfile {
  id: string;
  name: string;
  version: number;
  builtIn: boolean;
  updatedAt: string;
  agents: Record<AgentId, AgentProfileSpec>;
}

export interface AgentCrewDiff {
  agent: AgentId;
  instructionsChanged: boolean;
  removedTools: string[];
  addedSkillHints: string[];
  removedSkillHints: string[];
}

export interface CrewDiff {
  customized: boolean;
  changes: AgentCrewDiff[];
}

export interface CrewStateResponse {
  profile: CrewProfile;
  builtIn: CrewProfile;
  diff: CrewDiff;
}

export interface CrewDryRunStage {
  agent: AgentId;
  roleSummary: string;
  tools: string[];
  skillHints: string[];
  wouldWrite: boolean;
  needsApproval: boolean;
}

export interface CrewDryRunResult {
  profileId: string;
  version: number;
  cost: number;
  prompt: string;
  stages: CrewDryRunStage[];
}

export const MODEL_CHOICES = ['claude-opus-5-5', 'claude-sonnet-5-5', 'claude-haiku-5-5', 'Local model (Ollama)'] as const;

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
