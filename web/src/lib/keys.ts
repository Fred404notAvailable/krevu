import type { KeyboardEvent as ReactKeyboardEvent } from 'react';

export function isMac(): boolean {
  return typeof navigator !== 'undefined' && /Mac|iPhone|iPad/.test(navigator.platform || navigator.userAgent);
}

/** Ctrl on Windows and Linux, Cmd on a Mac. */
export function isMod(e: KeyboardEvent | ReactKeyboardEvent): boolean {
  return isMac() ? e.metaKey : e.ctrlKey;
}

/** True when the key press is going into a text field or the code editor. */
export function isTyping(e: KeyboardEvent): boolean {
  const t = e.target as HTMLElement | null;
  if (!t || typeof t.closest !== 'function') return false;
  return t.isContentEditable || ['INPUT', 'TEXTAREA', 'SELECT'].includes(t.tagName) || !!t.closest('.monaco-editor');
}

export const modLabel = () => (isMac() ? '⌘' : 'Ctrl');
