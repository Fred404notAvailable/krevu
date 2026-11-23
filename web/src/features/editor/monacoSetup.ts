/**
 * Monaco, bundled locally (no CDN: local first). Only the editor worker and
 * syntax colouring for TypeScript, JavaScript and Markdown are loaded; no
 * language servers in M1.
 */
import * as monaco from 'monaco-editor/editor/editor.api';
import 'monaco-editor/languages/definitions/typescript/register';
import 'monaco-editor/languages/definitions/javascript/register';
import 'monaco-editor/languages/definitions/markdown/register';
import EditorWorker from 'monaco-editor/editor/editor.worker?worker';
import { loader } from '@monaco-editor/react';

declare global {
  interface Window {
    MonacoEnvironment?: { getWorker(id: string, label: string): Worker };
  }
}

window.MonacoEnvironment = { getWorker: () => new EditorWorker() };
loader.config({ monaco });

// The Krevu tokens only. Code sits on solid ink; text is at least 4.5:1.
monaco.editor.defineTheme('krevu', {
  base: 'vs-dark',
  inherit: true,
  rules: [
    { token: '', foreground: 'f5f5f5' },
    { token: 'comment', foreground: '9a9a9a', fontStyle: 'italic' },
    { token: 'keyword', foreground: '818cf8' },
    { token: 'string', foreground: '34d399' },
    { token: 'number', foreground: 'fbbf24' },
    { token: 'type', foreground: 'f5f5f5' },
    { token: 'delimiter', foreground: '9a9a9a' },
  ],
  colors: {
    'editor.background': '#0a0a0a',
    'editor.foreground': '#f5f5f5',
    'editorLineNumber.foreground': '#9a9a9a',
    'editorLineNumber.activeForeground': '#f5f5f5',
    'editor.lineHighlightBackground': '#141414',
    'editor.selectionBackground': '#262626',
    'editorCursor.foreground': '#f5f5f5',
    'editorGutter.background': '#0a0a0a',
    'diffEditor.insertedTextBackground': '#34d39940',
    'diffEditor.removedTextBackground': '#f8717140',
    'diffEditor.insertedLineBackground': '#34d39926',
    'diffEditor.removedLineBackground': '#f8717126',
    'editorWidget.background': '#141414',
    'editorWidget.border': '#262626',
    'scrollbarSlider.background': '#26262680',
  },
});

export { monaco };

export function languageFor(path: string): string {
  if (/\.(ts|tsx|mts|cts)$/.test(path)) return 'typescript';
  if (/\.(js|jsx|mjs|cjs|json)$/.test(path)) return 'javascript';
  if (/\.mdx?$/.test(path)) return 'markdown';
  return 'plaintext';
}
