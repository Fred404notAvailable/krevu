export interface ShowcaseFile {
  path: string;
  content: string;
}

function normPath(p: string): string {
  return p.replace(/\\/g, '/').replace(/^\.\//, '').replace(/^\/+/, '');
}

function resolveRef(entryDir: string, rawRef: string): string {
  const clean = rawRef.split('?')[0].split('#')[0].trim();
  if (!clean || /^(https?:|data:|blob:|\/\/)/i.test(clean)) return '';
  if (clean.startsWith('/')) return normPath(clean);
  const parts = [...(entryDir ? entryDir.split('/') : []), ...clean.split('/')];
  const out: string[] = [];
  for (const part of parts) {
    if (!part || part === '.') continue;
    if (part === '..') out.pop();
    else out.push(part);
  }
  return out.join('/');
}

function bridgeScript(token: string): string {
  const safeToken = JSON.stringify(token);
  return `<script>(function(){var T=${safeToken};function send(l,a){try{var s=Array.prototype.slice.call(a).map(function(x){if(typeof x==='string')return x;try{return JSON.stringify(x);}catch(_){return String(x);}}).join(' ');window.parent.postMessage({source:'krevu-showcase',token:T,level:l,text:s},'*');}catch(_){}}['log','info','warn','error'].forEach(function(k){var o=console[k];console[k]=function(){send(k,arguments);if(o)return o.apply(console,arguments);};});window.addEventListener('error',function(e){send('error',[e.message||(e.error&&e.error.message)||'Script error']);});window.addEventListener('unhandledrejection',function(e){send('error',['Unhandled rejection: '+(e.reason&&e.reason.message?e.reason.message:String(e.reason))]);});})();</script>`;
}

/**
 * Builds a self-contained HTML srcDoc from workspace files (inlining relative CSS and JS)
 * with a console capture bridge for the Output showcase panel.
 */
export function buildShowcaseHtml(files: ReadonlyArray<ShowcaseFile>, token = 'krevu'): { entry: string | null; html: string | null } {
  const map = new Map<string, string>();
  for (const f of files) map.set(normPath(f.path), f.content);

  const candidates = ['index.html', 'public/index.html', 'dist/index.html'];
  const entry = candidates.find((c) => map.has(c))
    ?? [...map.keys()].find((k) => /\.html?$/i.test(k))
    ?? null;
  if (!entry) return { entry: null, html: null };

  const dir = entry.includes('/') ? entry.slice(0, entry.lastIndexOf('/')) : '';
  let html = map.get(entry) ?? '';

  html = html.replace(/<link\b[^>]*rel=["']?stylesheet["']?[^>]*href=["']([^"']+)["'][^>]*>/gi, (tag, href: string) => {
    const resolved = resolveRef(dir, href);
    const css = resolved ? map.get(resolved) : undefined;
    return css !== undefined ? `<style>\n${css}\n</style>` : tag;
  });

  html = html.replace(/<script\b[^>]*src=["']([^"']+)["'][^>]*>\s*<\/script>/gi, (tag, src: string) => {
    const resolved = resolveRef(dir, src);
    const js = resolved ? map.get(resolved) : undefined;
    return js !== undefined ? `<script>\n${js.replace(/<\/script>/gi, '<\\/script>')}\n</script>` : tag;
  });

  const bridge = bridgeScript(token);
  if (/<head[^>]*>/i.test(html)) {
    html = html.replace(/<head[^>]*>/i, (m) => `${m}\n${bridge}`);
  } else {
    html = `${bridge}\n${html}`;
  }
  return { entry, html };
}
