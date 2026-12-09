import type { ShowcaseFile } from '../../features/workspace/showcase.ts';
import { titleFromPrompt } from './script.ts';

function escHtml(s: string): string {
  return s
    .replaceAll('&', '&amp;')
    .replaceAll('<', '&lt;')
    .replaceAll('>', '&gt;')
    .replaceAll('"', '&quot;')
    .replaceAll("'", '&#39;');
}

/** Extract a clean human topic phrase from a website/web-page prompt. */
function topicFromPrompt(prompt: string): string {
  const cleaned = prompt
    .trim()
    .replace(/[.?!]+$/, '')
    .replace(/^(?:please\s+)?(?:create|build|make|design|generate|write|develop)\s+(?:a|an|me\s+a)?\s*/i, '')
    .replace(/^(?:simple|modern|responsive|basic|clean|nice|full)\s+/i, '')
    .replace(/\b(?:tourism|travel|portfolio|bakery|company|product|demo)?\s*(?:web ?page|website|landing page|front ?end|frontend|home ?page|web ?app|site)\s*(?:on|for|about|of)?\s*/i, '')
    .trim();
  if (!cleaned) return titleFromPrompt(prompt);
  return cleaned[0].toUpperCase() + cleaned.slice(1);
}

/**
 * Build interactive HTML, CSS, and JS files for simulated web-page runs so
 * both the Site tab and Terminal -> Output Showcase render live visual output.
 */
export function buildMockWebFiles(prompt: string): ShowcaseFile[] {
  const title = titleFromPrompt(prompt);
  const topic = topicFromPrompt(prompt);
  const safeTitle = escHtml(title);
  const safeTopic = escHtml(topic);

  const indexHtml = `<!doctype html>
<html lang="en">
  <head>
    <meta charset="utf-8" />
    <meta name="viewport" content="width=device-width, initial-scale=1" />
    <title>${safeTopic} — ${safeTitle}</title>
    <link rel="stylesheet" href="./styles.css" />
  </head>
  <body>
    <header class="topbar">
      <div class="brand">
        <span class="dot" aria-hidden="true"></span>
        <span>${safeTopic}</span>
      </div>
      <nav class="nav" aria-label="Primary sections">
        <button type="button" class="nav-btn active" data-filter="all">Overview</button>
        <button type="button" class="nav-btn" data-filter="highlights">Highlights</button>
        <button type="button" class="nav-btn" data-filter="guide">Visitor Guide</button>
        <button type="button" id="theme-toggle" class="nav-btn outline">Light Mode</button>
      </nav>
    </header>

    <main class="shell">
      <section class="hero">
        <div class="hero-copy">
          <p class="eyebrow">Featured Showcase · ${safeTopic}</p>
          <h1>Explore ${safeTopic}</h1>
          <p class="subtitle">Built from your prompt: &ldquo;${safeTitle}&rdquo;. Responsive layout verified across 390 px, 768 px, and 1280 px viewports.</p>
          <div class="hero-actions">
            <button type="button" id="explore-btn" class="cta primary">Explore Highlights</button>
            <button type="button" id="bookmark-btn" class="cta">Save Itinerary (0)</button>
          </div>
        </div>
        <div class="hero-art" aria-hidden="true">
          <svg viewBox="0 0 320 220" width="100%" height="100%">
            <defs>
              <linearGradient id="sky" x1="0" x2="1" y1="0" y2="1">
                <stop offset="0%" stop-color="#0ea5e9" stop-opacity="0.32" />
                <stop offset="100%" stop-color="#f59e0b" stop-opacity="0.28" />
              </linearGradient>
              <linearGradient id="sea" x1="0" x2="0" y1="0" y2="1">
                <stop offset="0%" stop-color="#0284c7" stop-opacity="0.65" />
                <stop offset="100%" stop-color="#0f172a" stop-opacity="0.95" />
              </linearGradient>
            </defs>
            <rect width="320" height="220" rx="16" fill="url(#sky)" />
            <circle cx="242" cy="64" r="28" fill="#fbbf24" opacity="0.88" />
            <path d="M0 135 Q80 112 160 132 T320 128 L320 220 L0 220 Z" fill="url(#sea)" />
            <path d="M30 142 L78 96 L124 142 Z" fill="#1e293b" opacity="0.85" />
            <path d="M105 142 L152 88 L206 142 Z" fill="#334155" opacity="0.85" />
            <path d="M20 176 Q90 164 160 176 T300 176" stroke="#bae6fd" stroke-width="2" fill="none" opacity="0.55" />
          </svg>
        </div>
      </section>

      <section class="grid" aria-label="Featured cards">
        <article class="card" data-category="highlights">
          <span class="tag">01 · Landmark</span>
          <h2>Coastal Horizon &amp; Heritage</h2>
          <p>Curated scenic viewpoint tailored for ${safeTopic}, with sunrise timings, local routes, and cultural highlights.</p>
          <button type="button" class="card-action" data-item="${safeTopic} Horizon">Add to plan</button>
        </article>

        <article class="card" data-category="highlights">
          <span class="tag">02 · Experience</span>
          <h2>Culture, Food &amp; Walks</h2>
          <p>Local culinary stops, coastal promenades, and artisan markets organized into a half-day route.</p>
          <button type="button" class="card-action" data-item="${safeTopic} Market Walk">Add to plan</button>
        </article>

        <article class="card" data-category="guide">
          <span class="tag">03 · Practical Info</span>
          <h2>Best Season &amp; Transit</h2>
          <p>November through February offers clear views. Accessible by rail, road, and coastal shuttle links.</p>
          <button type="button" class="card-action" data-item="${safeTopic} Travel Pass">Add to plan</button>
        </article>
      </section>

      <section class="status-strip" aria-live="polite">
        <span id="status-text">Interactive showcase ready. Click any card or button to test live console events.</span>
      </section>
    </main>

    <script src="./app.js"></script>
  </body>
</html>
`;

  const stylesCss = `:root {
  --bg: #0b111b;
  --surface: #131c2b;
  --border: rgba(148, 163, 184, 0.22);
  --text: #f1f5f9;
  --muted: #94a3b8;
  --accent: #38bdf8;
  --accent-ink: #082f49;
}

body.light {
  --bg: #f8fafc;
  --surface: #ffffff;
  --border: rgba(15, 23, 42, 0.14);
  --text: #0f172a;
  --muted: #475569;
  --accent: #0284c7;
  --accent-ink: #ffffff;
}

* { box-sizing: border-box; }

body {
  margin: 0;
  font-family: Inter, ui-sans-serif, system-ui, -apple-system, sans-serif;
  background: radial-gradient(circle at top right, rgba(56, 189, 248, 0.12), transparent 45%), var(--bg);
  color: var(--text);
  line-height: 1.5;
}

.topbar {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: 12px;
  padding: 14px 20px;
  border-bottom: 1px solid var(--border);
  background: rgba(15, 23, 42, 0.45);
  backdrop-filter: blur(8px);
}

.brand {
  display: flex;
  align-items: center;
  gap: 10px;
  font-weight: 700;
  font-size: 15px;
}

.dot {
  width: 10px;
  height: 10px;
  border-radius: 999px;
  background: var(--accent);
}

.nav {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
}

.nav-btn {
  border: 1px solid transparent;
  background: transparent;
  color: var(--muted);
  padding: 6px 12px;
  border-radius: 8px;
  font-size: 13px;
  cursor: pointer;
}

.nav-btn.active {
  background: var(--surface);
  color: var(--text);
  border-color: var(--border);
}

.nav-btn.outline {
  border-color: var(--border);
  color: var(--text);
}

.shell {
  max-width: 1040px;
  margin: 0 auto;
  padding: 24px 20px 36px;
  display: grid;
  gap: 20px;
}

.hero {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(260px, 1fr));
  gap: 20px;
  align-items: center;
  padding: 24px;
  border-radius: 16px;
  background: var(--surface);
  border: 1px solid var(--border);
}

.eyebrow {
  margin: 0 0 6px;
  font-size: 12px;
  text-transform: uppercase;
  letter-spacing: 0.08em;
  color: var(--accent);
  font-weight: 600;
}

h1 {
  margin: 0 0 10px;
  font-size: clamp(24px, 4vw, 34px);
  line-height: 1.15;
}

.subtitle {
  margin: 0 0 18px;
  color: var(--muted);
  font-size: 14px;
}

.hero-actions {
  display: flex;
  flex-wrap: wrap;
  gap: 10px;
}

.cta {
  border: 1px solid var(--border);
  background: transparent;
  color: var(--text);
  padding: 9px 15px;
  border-radius: 10px;
  font-size: 13px;
  font-weight: 600;
  cursor: pointer;
}

.cta.primary {
  background: var(--accent);
  color: var(--accent-ink);
  border-color: transparent;
}

.hero-art {
  border-radius: 12px;
  overflow: hidden;
  border: 1px solid var(--border);
}

.grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(230px, 1fr));
  gap: 16px;
}

.card {
  background: var(--surface);
  border: 1px solid var(--border);
  border-radius: 14px;
  padding: 18px;
  display: flex;
  flex-direction: column;
  gap: 8px;
}

.card.hidden { display: none; }

.tag {
  font-size: 11px;
  font-family: ui-monospace, SFMono-Regular, monospace;
  color: var(--accent);
}

.card h2 {
  margin: 0;
  font-size: 16px;
}

.card p {
  margin: 0;
  font-size: 13px;
  color: var(--muted);
  flex: 1;
}

.card-action {
  align-self: flex-start;
  margin-top: 6px;
  border: 1px solid var(--border);
  background: transparent;
  color: var(--text);
  border-radius: 8px;
  padding: 6px 11px;
  font-size: 12px;
  cursor: pointer;
}

.status-strip {
  border-radius: 10px;
  border: 1px dashed var(--border);
  padding: 10px 14px;
  font-size: 12px;
  color: var(--muted);
}
`;

  const appJs = `const saved = new Set();
const statusEl = document.getElementById('status-text');
const bookmarkBtn = document.getElementById('bookmark-btn');
const themeBtn = document.getElementById('theme-toggle');
const cards = [...document.querySelectorAll('.card')];
const navBtns = [...document.querySelectorAll('.nav-btn[data-filter]')];

function setStatus(msg) {
  if (statusEl) statusEl.textContent = msg;
  console.log('[Showcase]', msg);
}

for (const btn of navBtns) {
  btn.addEventListener('click', () => {
    const filter = btn.dataset.filter || 'all';
    navBtns.forEach((b) => b.classList.toggle('active', b === btn));
    cards.forEach((c) => c.classList.toggle('hidden', filter !== 'all' && c.dataset.category !== filter));
    setStatus('Showing section: ' + filter);
  });
}

document.getElementById('explore-btn')?.addEventListener('click', () => {
  const highlightsBtn = document.querySelector('.nav-btn[data-filter="highlights"]');
  if (highlightsBtn instanceof HTMLElement) highlightsBtn.click();
});

for (const btn of document.querySelectorAll('.card-action')) {
  btn.addEventListener('click', () => {
    const item = btn.getAttribute('data-item') || 'Stop';
    if (saved.has(item)) saved.delete(item);
    else saved.add(item);
    btn.textContent = saved.has(item) ? 'Added to plan' : 'Add to plan';
    if (bookmarkBtn) bookmarkBtn.textContent = 'Save Itinerary (' + saved.size + ')';
    setStatus((saved.has(item) ? 'Added ' : 'Removed ') + item + ' (' + saved.size + ' saved)');
  });
}

themeBtn?.addEventListener('click', () => {
  const light = document.body.classList.toggle('light');
  themeBtn.textContent = light ? 'Dark Mode' : 'Light Mode';
  setStatus('Switched theme to ' + (light ? 'light' : 'dark'));
});

console.log('Loaded ${safeTopic.replaceAll("'", "\\'")} showcase successfully.');
`;

  return [
    { path: 'index.html', content: indexHtml },
    { path: 'styles.css', content: stylesCss },
    { path: 'app.js', content: appJs },
  ];
}
