import type { SettingsApi, SettingsPatch } from '../interfaces.ts';
import type { Settings } from '../types.ts';
import { Emitter, uid, type KeyValueStore } from './storage.ts';

export const DEFAULT_SETTINGS: Settings = {
  setupComplete: false,
  modelKeys: [],
  projectId: null,
  costCap: 2,
  models: {
    prompt_optimizer: 'claude-haiku-5-5',
    architect: 'claude-opus-5-5',
    developer: 'claude-sonnet-5-5',
    qa: 'claude-haiku-5-5',
    security: 'claude-sonnet-5-5',
    review: 'claude-opus-5-5',
    devops: 'claude-haiku-5-5',
  },
  approvals: { gateBeforeWrite: false },
  ideCompletionEnabled: false,
  learnFromApprovals: false,
  retentionDays: 30,
  dev: { dockerDown: false, noModelKey: false, healingExhausted: false, slowMode: false, modelApiOffline: false },
};

export function createMockSettings(store: KeyValueStore, opts: { onReset?: () => void; dockerDelayMs?: number } = {}): SettingsApi {
  const changed = new Emitter();
  const load = (): Settings => {
    const s = store.get<Partial<Settings>>('settings', {});
    return {
      ...DEFAULT_SETTINGS,
      ...s,
      models: { ...DEFAULT_SETTINGS.models, ...s.models },
      approvals: { ...DEFAULT_SETTINGS.approvals, ...s.approvals },
      dev: { ...DEFAULT_SETTINGS.dev, ...s.dev },
    };
  };
  let state = load();
  const save = (next: Settings) => {
    state = next;
    store.set('settings', state);
    changed.emit();
  };

  return {
    get: () => state,
    update(p: SettingsPatch) {
      save({
        ...state,
        ...p,
        dev: { ...state.dev, ...p.dev },
        approvals: { ...state.approvals, ...p.approvals },
        models: { ...state.models, ...p.models },
      });
    },
    addModelKey(provider, key) {
      save({ ...state, modelKeys: [...state.modelKeys, { id: uid('key'), provider, key, addedAt: Date.now() }] });
    },
    removeModelKey(id) {
      save({ ...state, modelKeys: state.modelKeys.filter((k) => k.id !== id) });
    },
    async testModelKey(key) {
      await new Promise((r) => setTimeout(r, 500));
      return key.trim() ? { ok: true, message: 'Key works.' } : { ok: false, message: 'Enter a key first.' };
    },
    async checkDocker() {
      await new Promise((r) => setTimeout(r, opts.dockerDelayMs ?? 1000));
      return { running: !state.dev.dockerDown };
    },
    resetDemoData() {
      opts.onReset?.();
      changed.emit();
    },
    subscribe: (cb) => changed.on(cb),
  };
}
