import { INTRO_SEEN_KEY, LEGACY_INTRO_SEEN_KEY } from '../config';

/** True when the intro already played in this session. Migrates the pre-rename key once. */
export function readIntroSeen(): boolean {
  try {
    const s = window.sessionStorage;
    if (s.getItem(INTRO_SEEN_KEY) === '1') return true;
    if (s.getItem(LEGACY_INTRO_SEEN_KEY) === '1') {
      s.setItem(INTRO_SEEN_KEY, '1');
      s.removeItem(LEGACY_INTRO_SEEN_KEY);
      return true;
    }
  } catch {
    // storage blocked: treat as a first visit
  }
  return false;
}

export function markIntroSeen() {
  try {
    window.sessionStorage.setItem(INTRO_SEEN_KEY, '1');
  } catch {
    // storage blocked: the intro will play again next time, which is harmless
  }
}
