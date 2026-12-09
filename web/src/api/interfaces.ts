/**
 * The contract between the screens and a backend. Screens import these
 * interfaces (through useApi) and never a mock. M2 swaps in a real backend.
 *
 * Reads are synchronous over a local cache; every API has `subscribe` so a
 * real backend can push changes into that cache (local first). Writes that\n * return something new (a chat, a project) are async.
 */

import type { Acknowledgement, AuditExport, RunTrace } from './generated/contracts';
import type { RunEvent } from './events.ts';
import type {
  ApprovalRule, Attachment, Chat, ChatMessage, ChatSummary, CrewDryRunResult, CrewProfile, CrewStateResponse, DiffLineComment, DraftProjectNotesResponse, HookSpec, IdeSessionInfo, IdeSyncState,
  PreviewSessionInfo, Project, ProjectFile, ProjectMentionList, ProjectNotes, RunExecResult, RunSummary, SaveApprovalRuleRequest, SaveTaskTemplateRequest,
  Session, Settings, SnapshotSummary, StartRunResult, TaskTemplate, UndoRunResult, UserRole, UserSummary,
} from './types.ts';

export type Unsubscribe = () => void;

export interface SignInResult {
  ok: boolean;
  error?: string;
  user?: { email: string; name: string; role?: UserRole };
}

export interface AuthApi {
  current(): Session | null;
  signIn(p: { email: string; password: string; remember: boolean }): Promise<SignInResult>;
  signUp?(p: { name?: string; email: string; password: string; remember: boolean }): Promise<SignInResult>;
  signOut(): void;
  oauthRedirect(provider: 'github' | 'google'): void;
  subscribe(cb: () => void): Unsubscribe;
  listUsers?: () => Promise<UserSummary[]>;
  updateUserRole?: (userId: string, patch: { role?: UserRole; disabled?: boolean }) => Promise<UserSummary>;
  passcodeStatus?: () => { enabled: boolean; authenticated: boolean; lockedUntil?: string; retryAfterSeconds?: number };
  unlockPasscode?: (passcode: string) => Promise<{ ok: boolean; message?: string; retryAfterSeconds?: number }>;
  setPasscode?: (currentPasscode: string | undefined, newPasscode: string) => Promise<{ ok: boolean; message?: string }>;
  disablePasscode?: (currentPasscode: string) => Promise<{ ok: boolean; message?: string }>;
}

export type SettingsPatch = Partial<Omit<Settings, 'dev' | 'approvals' | 'models'>> & {
  dev?: Partial<Settings['dev']>;
  approvals?: Partial<Settings['approvals']>;
  models?: Partial<Settings['models']>;
};

export interface SettingsApi {
  get(): Settings;
  update(patch: SettingsPatch): void;
  addModelKey(provider: string, key: string): void;
  removeModelKey(id: string): void;
  testModelKey(key: string): Promise<{ ok: boolean; message: string }>;
  checkDocker(): Promise<{ running: boolean }>;
  /** Clears chats and runs and loads the example chats. Only the mock has it; the screens hide the button otherwise. */
  resetDemoData?: () => void;
  clearLearning?: () => Promise<void>;
  hooks?: () => Promise<HookSpec[]>;
  addHook?: (hook: { phase: 'pre' | 'post'; toolPattern: string; command: string }) => Promise<HookSpec>;
  removeHook?: (id: string) => Promise<void>;
  subscribe(cb: () => void): Unsubscribe;
}

export interface ProjectsApi {
  list(): Project[];
  get(id: string): Project | undefined;
  add(folder: string): Promise<Project>;
  addDemo(): Promise<Project>;
  locate(id: string, folder: string): void;
  files(id: string): ProjectFile[];
  searchFiles(id: string, query: string): Promise<ProjectMentionList>;
  writeFile(id: string, path: string, content: string): void;
  notes(id: string): Promise<ProjectNotes>;
  saveNotes(id: string, content: string): Promise<ProjectNotes>;
  draftNotes(id: string): Promise<DraftProjectNotesResponse>;
  subscribe(cb: () => void): Unsubscribe;
}

export interface ChatFilter {
  query?: string;
  projectId?: string;
  status?: ChatSummary['status'];
  includeArchived?: boolean;
}

export interface ChatsApi {
  list(filter?: ChatFilter): ChatSummary[];
  get(id: string): ChatSummary | undefined;
  create(p: { projectId: string; prompt: string }): Promise<Chat>;
  append(id: string, msg: Omit<ChatMessage, 'id' | 'at'>): void;
  rename(id: string, title: string): void;
  pin(id: string, pinned: boolean): void;
  archive(id: string, archived: boolean): void;
  remove(id: string): void;
  /** Undo a remove. */
  restore(id: string): void;
  duplicate(id: string): Promise<Chat>;
  exportMarkdown(id: string): string;
  /** Long chats: replace the history with a short summary and keep going. */
  summarize(id: string, mode: 'continue' | 'new'): Promise<Chat>;
  subscribe(cb: () => void): Unsubscribe;
}


export interface RunsApi {
  uploadAttachment(file: File): Promise<Attachment>;
  start(p: {
    chatId: string; prompt: string; mentions?: string[]; attachments?: string[];
    testFirst?: boolean; secondOpinion?: boolean; generateDocs?: boolean;
  }): Promise<StartRunResult>;
  get(runId: string): RunSummary | undefined;
  list(): RunSummary[];
  /** Past events, oldest first. */
  events(runId: string): RunEvent[];
  /** New events for one run (call events() first for the history). */
  subscribe(runId: string, cb: (e: RunEvent) => void): Unsubscribe;
  /** Any change to any run (lists, badges). */
  subscribeAll(cb: () => void): Unsubscribe;
  /** approvedPaths: at Gate 2, the changed files to keep (all when not given). */
  /** acknowledged: critical findings accepted at Gate 2, each with the person's reason. */
  approve(runId: string, gateId: string, editedPlan?: string, approvedPaths?: string[], acknowledged?: Acknowledgement[],
    commit?: { choice?: 'create_repository' | 'skip'; author?: { name: string; email: string } }): void;
  reject(runId: string, gateId: string, reason: string): void;
  /** Gate 2: ask the crew for changes (at most 3 rounds). Only the real backend has it. */
  requestChanges?: (runId: string, gateId: string, comment: string, lineComments?: DiffLineComment[]) => void;
  pause(runId: string): void;
  resume(runId: string): void;
  stop(runId: string): void;
  stopHealing(runId: string): void;
  retryWithHint(runId: string, hint: string): void;
  rollBack(runId: string): void;
  /** The developer edited a file: pause at the next safe step and record it. */
  userEdit(runId: string, path: string, content: string): void;
  steer(runId: string, text: string): void;
  raiseCap(runId: string, by: number): void;
  /**
   * What "Edit" at the plan gate edits: the plan's Markdown (the mock), or the plan itself as JSON
   * (the real backend, which validates it with the Architect's rules). Markdown when not set.
   */
  planEditFormat?: 'markdown' | 'json';
  /** Resume an interrupted run from its checkpoint. Only the real backend has it. */
  recover?: (runId: string) => void;
  /** Where a run's time, calls and money went (docs/tracing.md): names, counts, durations and costs only. */
  trace(runId: string): Promise<RunTrace>;
  /** The run's ToolAudit, redacted: names and sizes, never contents or secrets. */
  audit(runId: string): Promise<AuditExport>;
  /** One of the run's own files (a visual-check screenshot), by its ID, as an object URL the caller revokes. */
  file(runId: string, fileId: string): Promise<string>;
  /** Start or attach to the run's isolated sandboxed VS Code session. Only the real backend has it. */
  startIdeSession?: (runId: string) => Promise<IdeSessionInfo>;
  /** Current dirty/saved user edits and agent-edited paths in the run's sandboxed IDE. */
  ideState?: (runId: string) => Promise<IdeSyncState>;
  /** Start or attach to a live web preview inside the run's sandbox. Only the real backend has it. */
  startPreviewSession?: (runId: string) => Promise<PreviewSessionInfo>;
  /** Execute a command/test/check inside the run's active sandbox container. */
  exec?: (runId: string, req: { action: 'test' | 'check' | 'custom'; command?: string }) => Promise<RunExecResult>;
  /** Stop the running preview server and release its ephemeral preview host. */
  stopPreviewSession?: (runId: string) => Promise<{ ok: boolean }>;
  /** List size-capped per-step workspace snapshots for rewind. */
  snapshots?: (runId: string) => Promise<SnapshotSummary[]>;
  /** Restore sandbox workspace to a chosen completed-step snapshot and pause. */
  rewind?: (runId: string, snapshotId: string) => Promise<{ ok: boolean; restored?: SnapshotSummary }>;
  /** Post-export non-force undo of a committed run on a new revert branch. */
  undoRun?: (runId: string) => Promise<UndoRunResult>;
  /** Fetch mapped existing-project summary and optionally save it into KREVU.md. */
  projectMap?: (runId: string) => Promise<{ exists: boolean; content: string }>;
  saveProjectMapNotes?: (runId: string) => Promise<ProjectNotes>;
}

export interface TemplatesApi {
  list(): TaskTemplate[];
  create(req: SaveTaskTemplateRequest): Promise<TaskTemplate>;
  update(id: string, req: SaveTaskTemplateRequest): Promise<TaskTemplate>;
  remove(id: string): Promise<void>;
  subscribe(cb: () => void): Unsubscribe;
}

export interface ApprovalRulesApi {
  list(projectId?: string): ApprovalRule[];
  create(req: SaveApprovalRuleRequest): Promise<ApprovalRule>;
  update(id: string, req: SaveApprovalRuleRequest): Promise<ApprovalRule>;
  remove(id: string): Promise<void>;
  subscribe(cb: () => void): Unsubscribe;
}

export interface CrewApi {
  get(): Promise<CrewStateResponse>;
  save(profile: CrewProfile): Promise<CrewStateResponse>;
  reset(): Promise<CrewStateResponse>;
  dryRun(prompt: string): Promise<CrewDryRunResult>;
  runProfile?: (runId: string) => Promise<{ runId: string; profileId: string }>;
}

export interface VaultSkillItem {
  name: string;
  description: string;
}

export interface VaultApi {
  skills(query?: string): Promise<{ skills: VaultSkillItem[]; error?: string }>;
}

export interface SandboxApi {
  status(): Promise<{ dockerRunning: boolean; containers: string[] }>;
}

export interface Api {
  auth: AuthApi;
  settings: SettingsApi;
  projects: ProjectsApi;
  chats: ChatsApi;
  runs: RunsApi;
  templates: TemplatesApi;
  approvalRules: ApprovalRulesApi;
  crew?: CrewApi;
  vault?: VaultApi;
  sandbox?: SandboxApi;
}
