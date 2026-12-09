'use strict';

const fs = require('node:fs');
const http = require('node:http');
const path = require('node:path');
const vscode = require('vscode');

const AGENT_EDITED_FILE = '/tmp/.krevu-agent-edited.json';
const IDE_STATE_FILE = '/tmp/.krevu-ide-state.json';
const TOKEN_FILE = '/tmp/.krevu-ide.token';
const BRIDGE_PORT = 8081;
const WORKSPACE_ROOT = '/workspace';

function relPath(uri) {
  if (!uri || uri.scheme !== 'file') return null;
  const rel = path.posix.relative(WORKSPACE_ROOT, uri.fsPath.replace(/\\/g, '/'));
  if (!rel || rel.startsWith('..') || path.posix.isAbsolute(rel)) return null;
  return rel;
}

function readAgentEditedSet() {
  try {
    const raw = fs.readFileSync(AGENT_EDITED_FILE, 'utf8');
    const parsed = JSON.parse(raw);
    return new Set(Array.isArray(parsed.paths) ? parsed.paths.map(String) : []);
  } catch {
    return new Set();
  }
}

function readToken() {
  try {
    return fs.readFileSync(TOKEN_FILE, 'utf8').trim();
  } catch {
    return '';
  }
}

function writeIdeState(dirtyPaths, savedPaths) {
  try {
    const tmp = `${IDE_STATE_FILE}.tmp`;
    fs.writeFileSync(tmp, JSON.stringify({ dirty: [...dirtyPaths], saved: [...savedPaths] }));
    fs.renameSync(tmp, IDE_STATE_FILE);
  } catch {
    // Non-fatal in read-only edge cases.
  }
}

function callBridge(route, payload, timeoutMs = 4000) {
  return new Promise((resolve) => {
    const token = readToken();
    const body = JSON.stringify(payload);
    const req = http.request({
      host: '127.0.0.1',
      port: BRIDGE_PORT,
      path: route,
      method: 'POST',
      headers: {
        'Content-Type': 'application/json',
        'Content-Length': Buffer.byteLength(body),
        ...(token ? { 'X-Krevu-Ide-Token': token } : {}),
      },
      timeout: timeoutMs,
    }, (res) => {
      const chunks = [];
      res.on('data', (c) => chunks.push(c));
      res.on('end', () => {
        try {
          resolve({ status: res.statusCode || 500, json: JSON.parse(Buffer.concat(chunks).toString('utf8')) });
        } catch {
          resolve({ status: res.statusCode || 500, json: null });
        }
      });
    });
    req.on('error', () => resolve({ status: 0, json: null }));
    req.on('timeout', () => { req.destroy(); resolve({ status: 408, json: null }); });
    req.write(body);
    req.end();
  });
}

function activate(context) {
  let agentEdited = readAgentEditedSet();
  const dirtyPaths = new Set();
  const savedPaths = new Set();

  const decEmitter = new vscode.EventEmitter();
  const decorationProvider = {
    onDidChangeFileDecorations: decEmitter.event,
    provideFileDecoration(uri) {
      const rel = relPath(uri);
      if (rel && agentEdited.has(rel)) {
        return new vscode.FileDecoration('A', 'Edited by Krevu crew');
      }
      return undefined;
    },
  };
  context.subscriptions.push(decEmitter, vscode.window.registerFileDecorationProvider(decorationProvider));

  const syncWatcher = () => {
    const prev = agentEdited;
    agentEdited = readAgentEditedSet();
    const changed = new Set([...prev, ...agentEdited]);
    if (changed.size > 0) {
      decEmitter.fire([...changed].map((p) => vscode.Uri.file(path.posix.join(WORKSPACE_ROOT, p))));
    }
  };

  let fsWatcher = null;
  try {
    fsWatcher = fs.watch('/tmp', (_ev, fname) => {
      if (fname === path.posix.basename(AGENT_EDITED_FILE)) syncWatcher();
    });
  } catch {
    const timer = setInterval(syncWatcher, 1000);
    context.subscriptions.push({ dispose: () => clearInterval(timer) });
  }
  if (fsWatcher) context.subscriptions.push({ dispose: () => fsWatcher.close() });

  const refreshDirty = () => {
    dirtyPaths.clear();
    for (const doc of vscode.workspace.textDocuments) {
      if (!doc.isDirty) continue;
      const rel = relPath(doc.uri);
      if (rel) dirtyPaths.add(rel);
    }
    writeIdeState(dirtyPaths, savedPaths);
    void callBridge('/ide-state', { dirty: [...dirtyPaths], saved: [...savedPaths] }, 2000);
  };

  context.subscriptions.push(
    vscode.workspace.onDidChangeTextDocument(() => refreshDirty()),
    vscode.workspace.onDidCloseTextDocument(() => refreshDirty()),
    vscode.workspace.onDidSaveTextDocument((doc) => {
      const rel = relPath(doc.uri);
      if (rel) savedPaths.add(rel);
      refreshDirty();
    }),
  );

  // Ghost-text completion provider: off by default, debounced, gated through Krevu API.
  let pendingTimer = null;
  const inlineProvider = {
    provideInlineCompletionItems(document, position, _ctx, token) {
      const cfg = vscode.workspace.getConfiguration('krevu');
      if (!cfg.get('completion.enabled', false)) return [];
      const rel = relPath(document.uri);
      if (!rel) return [];

      if (pendingTimer) clearTimeout(pendingTimer);
      return new Promise((resolve) => {
        pendingTimer = setTimeout(async () => {
          pendingTimer = null;
          if (token.isCancellationRequested) return resolve([]);
          const startLine = Math.max(0, position.line - 40);
          const prefix = document.getText(new vscode.Range(startLine, 0, position.line, position.character)).slice(-2000);
          const endLine = Math.min(document.lineCount - 1, position.line + 15);
          const suffix = document.getText(new vscode.Range(position.line, position.character, endLine, document.lineAt(endLine).text.length)).slice(0, 500);
          const res = await callBridge('/ide-complete', {
            path: rel,
            languageId: document.languageId,
            prefix,
            suffix,
          });
          if (token.isCancellationRequested || res.status !== 200 || !res.json || !res.json.completion) {
            return resolve([]);
          }
          return resolve([new vscode.InlineCompletionItem(String(res.json.completion))]);
        }, 350);
        token.onCancellationRequested(() => {
          if (pendingTimer) { clearTimeout(pendingTimer); pendingTimer = null; }
          resolve([]);
        });
      });
    },
  };
  context.subscriptions.push(
    vscode.languages.registerInlineCompletionItemProvider({ pattern: '**/*' }, inlineProvider),
  );
}

function deactivate() {}

module.exports = { activate, deactivate };
