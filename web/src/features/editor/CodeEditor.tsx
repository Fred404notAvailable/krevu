import { useEffect, useRef } from 'react';
import Editor, { DiffEditor, type DiffOnMount, type OnMount } from '@monaco-editor/react';
import { languageFor, monaco } from './monacoSetup';
import { Loading } from '../../components/Loading';

const OPTIONS = {
  fontFamily: '"Martian Mono Variable", "Martian Mono", ui-monospace, Consolas, monospace',
  fontSize: 13,
  lineHeight: 20,
  minimap: { enabled: false },
  scrollBeyondLastLine: false,
  automaticLayout: true,
  renderLineHighlight: 'line' as const,
  glyphMargin: true,
  tabSize: 2,
  padding: { top: 8 },
  // Monaco's rainbow brackets use colours outside the Krevu tokens.
  bracketPairColorization: { enabled: false },
  ariaLabel: 'Code editor',
};

interface CodeEditorProps {
  path: string;
  value: string;
  readOnly?: boolean;
  /** 1-based lines the crew changed: gutter marks. */
  marks?: number[];
  onChange?: (value: string) => void;
  /** Reveal and highlight a line (search results, quick open). */
  line?: number;
}

/** Monaco over solid ink. Edits go back through onChange (debounced by the caller). */
export function CodeEditor({ path, value, readOnly = false, marks = [], onChange, line }: CodeEditorProps) {
  const ed = useRef<Parameters<OnMount>[0] | null>(null);
  const deco = useRef<string[]>([]);

  const apply = () => {
    const e = ed.current;
    if (!e) return;
    deco.current = e.deltaDecorations(deco.current, marks.map((l) => ({
      range: new monaco.Range(l, 1, l, 1),
      options: { isWholeLine: true, glyphMarginClassName: 'crew-mark', glyphMarginHoverMessage: { value: 'Changed by the crew' } },
    })));
  };

  useEffect(apply);
  useEffect(() => {
    if (line && ed.current) { ed.current.revealLineInCenter(line); ed.current.setPosition({ lineNumber: line, column: 1 }); }
  }, [line, path]);

  return (
    <div className="h-full min-h-0 bg-ink" data-testid="code-editor" data-path={path}>
      <Editor
        path={path}
        value={value}
        language={languageFor(path)}
        theme="krevu"
        loading={<Loading label="Loading the editor" />}
        options={{ ...OPTIONS, readOnly, readOnlyMessage: { value: 'This chat is read-only: its project folder was not found.' } }}
        onMount={(e) => { ed.current = e; apply(); if (line) e.revealLineInCenter(line); }}
        onChange={(v) => { if (v !== undefined && v !== value) onChange?.(v); }}
      />
    </div>
  );
}

export function DiffView({ path, original, modified }: { path: string; original: string; modified: string }) {
  // The library disposes the text models before the diff widget lets go of them when the view unmounts
  // (switching to another tab), and Monaco logs an error. Keep them, then release them in that order here.
  const diff = useRef<Parameters<DiffOnMount>[0] | null>(null);
  useEffect(() => () => {
    const ed = diff.current;
    const models = ed?.getModel();
    ed?.setModel(null);
    models?.original.dispose();
    models?.modified.dispose();
  }, []);
  return (
    <div className="h-full min-h-0 bg-ink" data-testid="diff-view">
      <DiffEditor
        keepCurrentOriginalModel
        keepCurrentModifiedModel
        onMount={(e) => { diff.current = e; }}
        original={original}
        modified={modified}
        language={languageFor(path)}
        theme="krevu"
        loading={<Loading label="Loading the diff" />}
        options={{ ...OPTIONS, readOnly: true, renderSideBySide: false, originalEditable: false, glyphMargin: false, folding: false, renderMarginRevertIcon: false, lineNumbersMinChars: 3, renderOverviewRuler: false, ariaLabel: `Diff of ${path}` }}
      />
    </div>
  );
}
