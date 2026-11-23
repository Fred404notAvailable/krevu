// Acceptance checks for the Krevu sign-in page (section 4 of the brief).
// Usage: npm run build && npx vite preview --port 4173, then
//        node scripts/verify-krevu.mjs [baseUrl]
// Needs Google Chrome; set CHROME_PATH to override the default location.
import puppeteer from 'puppeteer-core';
import fs from 'node:fs';
import path from 'node:path';

const CHROME = process.env.CHROME_PATH || 'C:/Program Files/Google/Chrome/Application/chrome.exe';
const BASE = process.argv[2] || 'http://localhost:4173/';
const OUT = path.resolve('screenshots');
fs.mkdirSync(OUT, { recursive: true });

const results = [];
const check = (name, ok, detail = '') => {
  results.push({ name, ok, detail });
  console.log(`${ok ? 'PASS' : 'FAIL'}  ${name}${detail ? `  — ${detail}` : ''}`);
};
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

const browser = await puppeteer.launch({ executablePath: CHROME, headless: true, args: ['--no-sandbox'] });

async function open({ width, height, mobile = false, reduced = false, seen = false }) {
  const page = await browser.newPage();
  const errors = [];
  page.on('console', (m) => { if (m.type() === 'error') errors.push(m.text()); });
  page.on('pageerror', (e) => errors.push(String(e)));
  page.on('dialog', (d) => d.dismiss());
  await page.setViewport({ width, height, isMobile: mobile, hasTouch: mobile, deviceScaleFactor: mobile ? 2 : 1 });
  if (reduced) await page.emulateMediaFeatures([{ name: 'prefers-reduced-motion', value: 'reduce' }]);
  await page.evaluateOnNewDocument((seen) => {
    sessionStorage.clear();
    if (seen) sessionStorage.setItem('krevuIntroSeen', '1');
    // Count animation frames (to prove when nothing animates) and time the
    // script work done in each frame (summed over every callback in it).
    window.__raf = 0;
    window.__work = {};
    const raf = window.requestAnimationFrame.bind(window);
    window.requestAnimationFrame = (cb) => raf((t) => {
      window.__raf++;
      const s = performance.now();
      cb(t);
      window.__work[t] = (window.__work[t] || 0) + performance.now() - s;
    });
  }, seen);
  const t0 = Date.now();
  await page.goto(BASE, { waitUntil: 'domcontentloaded' });
  return { page, errors, t0 };
}

const at = async (t0, s) => { const w = t0 + s * 1000 - Date.now(); if (w > 0) await sleep(w); };
const particles = (page) => page.evaluate(() => [...document.querySelectorAll('canvas[data-particles]')]
  .filter((c) => c.offsetParent !== null || getComputedStyle(c).position === 'fixed')
  .reduce((a, c) => a + Number(c.dataset.particles), 0));
const sceneLive = (page) => page.evaluate(() => {
  const c = [...document.querySelectorAll('canvas[data-particles]')].find((c) => !c.classList.contains('p-canvas'));
  return c ? Number(c.dataset.particles) : -1;
});
const panelInert = (page) => page.evaluate(() => {
  const p = document.querySelector('[inert]');
  return !!p && !!p.querySelector('#email');
});
const caption = (page) => page.evaluate(() => document.querySelector('[aria-live="polite"]')?.textContent ?? '');
/** Alpha channel of the particle canvas belonging to the host around `sel`. */
const rimAlpha = (page, sel) => page.evaluate((sel) => {
  const c = document.querySelector(sel).closest('.p-host').querySelector('canvas.p-canvas');
  const d = c.getContext('2d').getImageData(0, 0, c.width, c.height).data;
  const a = [];
  for (let i = 3; i < d.length; i += 4) a.push(d[i]);
  return a;
}, sel);
/** Share of lit pixels that changed between two alpha snapshots. */
const changed = (a, b) => {
  let lit = 0, diff = 0;
  for (let i = 0; i < a.length; i++) {
    if (a[i] > 40 || b[i] > 40) { lit++; if (Math.abs(a[i] - b[i]) > 60) diff++; }
  }
  return lit ? diff / lit : 0;
};
/** Indigo pixels in the scene canvas. */
const sceneIndigo = (page) => page.evaluate(() => {
  const c = [...document.querySelectorAll('canvas[data-particles]')].find((c) => !c.classList.contains('p-canvas'));
  const d = c.getContext('2d').getImageData(0, 0, c.width, c.height).data;
  let n = 0;
  for (let i = 0; i < d.length; i += 4) if (d[i + 3] > 80 && d[i + 2] > 200 && d[i] < 170 && d[i] > 90) n++;
  return n;
});

/**
 * Starts an in-page watch: every third frame, every rim canvas is scanned and any
 * lit pixel more than 6 px inside its host's rounded box is counted.
 * (Rim particles are held within 2.5 px of the edge; 6 px allows for the dot radius.)
 */
const startIntrusionWatch = (page) => page.evaluate(() => {
  window.__intr = { max: 0, where: '', scans: 0 };
  window.__intrStop = false;
  const sdf = (px, py, w, h, r) => {
    const qx = Math.abs(px - w / 2) - (w / 2 - r), qy = Math.abs(py - h / 2) - (h / 2 - r);
    return Math.hypot(Math.max(qx, 0), Math.max(qy, 0)) + Math.min(Math.max(qx, qy), 0) - r;
  };
  let k = 0;
  const scan = () => {
    if (window.__intrStop) return;
    if (k++ % 3 === 0) {
      for (const host of document.querySelectorAll('.p-host')) {
        const w = host.clientWidth, h = host.clientHeight;
        const c = host.querySelector(':scope > canvas.p-canvas');
        if (w < 40 || h < 24 || !c || c.hidden) continue;
        const pad = 5, dpr = c.width / (w + pad * 2);
        // The box just changed size and its ResizeObserver has not redrawn the rim
        // yet. That happens before paint, so this state is never on screen.
        if (parseFloat(c.style.width) !== w + pad * 2 || parseFloat(c.style.height) !== h + pad * 2) continue;
        const r = Math.min(parseFloat(getComputedStyle(host).borderTopLeftRadius) || 0, w / 2 - 1, h / 2 - 1);
        const d = c.getContext('2d', { willReadFrequently: true }).getImageData(0, 0, c.width, c.height).data;
        let n = 0;
        for (let y = 0; y < c.height; y++) {
          for (let x = 0; x < c.width; x++) {
            if (d[(y * c.width + x) * 4 + 3] < 60) continue;
            if (sdf(x / dpr - pad, y / dpr - pad, w, h, r) < -6) n++;
          }
        }
        if (n > window.__intr.max) {
          window.__intr.max = n;
          window.__intr.where = host.querySelector('input')?.id || host.querySelector('h1')?.textContent || host.textContent.trim().slice(0, 24);
        }
      }
      window.__intr.scans++;
    }
    requestAnimationFrame(scan);
  };
  requestAnimationFrame(scan);
});

/* ---------------- repo: no user-facing DevCrew ---------------- */
{
  const roots = ['index.html', 'README.md', 'package.json', 'src', 'public'];
  const hits = [];
  const walk = (p) => {
    if (fs.statSync(p).isDirectory()) { for (const f of fs.readdirSync(p)) walk(path.join(p, f)); return; }
    fs.readFileSync(p, 'utf8').split('\n').forEach((line, i) => {
      // The pre-rename sessionStorage key is read once to migrate it; it is never shown.
      if (/devcrew/i.test(line) && !/LEGACY_INTRO_SEEN_KEY = 'devcrewIntroSeen'/.test(line)) hits.push(`${p}:${i + 1}`);
    });
  };
  roots.forEach(walk);
  check('No user-facing DevCrew / devcrew / DEVCREW', hits.length === 0, hits.join(', '));
}

/* ---------------- 1440×900 intro ---------------- */
{
  const { page, errors, t0 } = await open({ width: 1440, height: 900 });
  const shots = [[0.9, 'beat1_drift'], [2.8, 'beat2_flow'], [5.9, 'beat4_handoff'], [8.7, 'beat5_ring']];
  const caps = {};
  let inertEarly = null;
  for (const [s, name] of shots) {
    await at(t0, s);
    if (s < 6) inertEarly = inertEarly === false ? false : await panelInert(page);
    caps[name] = await caption(page);
    await page.screenshot({ path: path.join(OUT, `desktop_${name}.png`) });
  }
  check('Intro captions in order', caps.beat1_drift === '// waiting' && caps.beat2_flow === '// one prompt, a whole crew'
    && caps.beat4_handoff === '// your move' && caps.beat5_ring === '// krevu', JSON.stringify(caps));
  check('Form inert until the Ring beat', inertEarly === true);
  const inertAfter = await panelInert(page);
  check('Form interactive at the Ring beat', inertAfter === false);
  await at(t0, 9.6);
  const docked = await page.evaluate(() => !!document.querySelector('canvas.absolute:not(.p-canvas)'));
  check('Intro over by 9 s (scene docked on the right)', docked);
  const total = await particles(page), live = await sceneLive(page);
  check('Desktop particles ≤ 6,000', total <= 6000, `total ${total}, scene ${live}`);

  // Scene canvas sits right of the 480 px column, below the header.
  const box = await page.evaluate(() => {
    const c = [...document.querySelectorAll('canvas[data-particles]')].find((c) => !c.classList.contains('p-canvas'));
    const r = c.getBoundingClientRect();
    const h = document.querySelector('header').getBoundingClientRect();
    return { left: r.left, top: r.top, headerBottom: h.bottom };
  });
  check('Scene never behind the panel or header', box.left >= 480 && box.top >= box.headerBottom, JSON.stringify(box));

  // First Tab after the intro lands on the email field.
  await page.keyboard.press('Tab');
  check('First Tab focuses the email field', (await page.evaluate(() => document.activeElement?.id)) === 'email');

  // Focus: the email rim turns indigo.
  const indigoPixels = (sel) => page.evaluate((sel) => {
    const c = document.querySelector(sel).closest('.p-host').querySelector('canvas.p-canvas');
    const d = c.getContext('2d').getImageData(0, 0, c.width, c.height).data;
    let n = 0;
    for (let i = 0; i < d.length; i += 4) if (d[i + 3] > 80 && d[i + 2] > 200 && d[i] < 170 && d[i] > 90) n++;
    return n;
  }, sel);
  await sleep(300);
  check('Focused email rim is indigo', (await indigoPixels('#email')) > 50, `${await indigoPixels('#email')} indigo px`);
  await page.screenshot({ path: path.join(OUT, 'desktop_focus_email.png') });

  // Keyboard only: walk the form with Tab; every stop needs a visible 2 px focus ring.
  const stop = () => page.evaluate(() => {
    const el = document.activeElement;
    const cs = getComputedStyle(el);
    const name = el.id || el.getAttribute('aria-label') || el.textContent.trim() || el.type;
    return { name, ring: el.matches(':focus-visible') && cs.outlineStyle !== 'none' && parseFloat(cs.outlineWidth) >= 2 };
  });
  const order = [await stop()];
  for (let i = 0; i < 10; i++) { await page.keyboard.press('Tab'); order.push(await stop()); }
  const names = order.map((o) => o.name);
  const want = ['email', 'password', 'Show password', 'checkbox', 'Forgot password?', 'Sign in',
    'Continue with GitHub', 'Continue with Google', 'Create one', 'Terms', 'Privacy Policy'];
  check('Tab order is logical', JSON.stringify(names) === JSON.stringify(want), names.join(' → '));
  check('Every control shows a focus ring', order.every((o) => o.ring), order.filter((o) => !o.ring).map((o) => o.name).join(', '));
  await page.focus('#email');

  // Cursor across the Ring: particles part, then settle back.
  const ring = await page.evaluate(() => {
    const c = [...document.querySelectorAll('canvas[data-particles]')].find((c) => !c.classList.contains('p-canvas'));
    const r = c.getBoundingClientRect();
    const sc = Math.min(r.width, r.height) / 2 * 0.9;
    // a point on the bright lower-left of the ring
    return { x: r.left + r.width / 2 - 0.47 * sc, y: r.top + r.height / 2 + 0.47 * sc, cx: r.left, cy: r.top };
  });
  const density = () => page.evaluate(({ x, y, cx, cy }) => {
    const c = [...document.querySelectorAll('canvas[data-particles]')].find((c) => !c.classList.contains('p-canvas'));
    const k = c.width / c.getBoundingClientRect().width;
    const d = c.getContext('2d').getImageData((x - cx - 30) * k, (y - cy - 30) * k, 60 * k, 60 * k).data;
    let s = 0;
    for (let i = 3; i < d.length; i += 4) s += d[i];
    return s;
  }, ring);
  const before = await density();
  await page.mouse.move(ring.x - 80, ring.y);
  await page.mouse.move(ring.x, ring.y, { steps: 8 });
  await sleep(350);
  const during = await density();
  await page.screenshot({ path: path.join(OUT, 'desktop_cursor_repel.png') });
  await page.mouse.move(5, 300, { steps: 4 });
  await sleep(1200);
  const after = await density();
  check('Cursor parts the Ring', during < before * 0.6, `before ${before}, during ${during}`);
  check('Ring settles back within ~1 s', after > before * 0.8, `after ${after}`);

  // Frame time on the idle Ring.
  const frames = await page.evaluate(() => new Promise((res) => {
    const ts = [];
    const f = (t) => { ts.push(t); if (ts.length < 180) requestAnimationFrame(f); else res(ts); };
    requestAnimationFrame(f);
  }));
  const dts = frames.slice(1).map((t, i) => t - frames[i]);
  const avg = dts.reduce((a, b) => a + b, 0) / dts.length;
  const work = await page.evaluate(() => {
    const t = performance.now();
    return new Promise((res) => requestAnimationFrame(() => requestAnimationFrame(() => res(performance.now() - t))));
  });
  check('Idle frame interval ≈ 16.7 ms', avg < 18, `avg ${avg.toFixed(2)} ms over ${dts.length} frames (2-frame probe ${work.toFixed(1)} ms)`);
  const perFrame = await page.evaluate((ts) => ts.map((t) => window.__work[t] || 0), frames);
  const sorted = [...perFrame].sort((a, b) => a - b);
  const p95 = sorted[Math.floor(sorted.length * 0.95)];
  const mean = perFrame.reduce((a, b) => a + b, 0) / perFrame.length;
  check('Idle Ring script work ≤ 16 ms per frame', p95 <= 16, `mean ${mean.toFixed(2)} ms, p95 ${p95.toFixed(2)} ms, max ${sorted.at(-1).toFixed(2)} ms`);

  // Click Sign in with empty fields: rim bursts and re-forms, words say what is missing.
  const rim0 = await rimAlpha(page, 'button[type="submit"]');
  await page.click('button[type="submit"]');
  await sleep(120);
  const rim1 = await rimAlpha(page, 'button[type="submit"]');
  await page.screenshot({ path: path.join(OUT, 'desktop_signin_click.png') });
  await sleep(1200);
  const rim2 = await rimAlpha(page, 'button[type="submit"]');
  const burst = changed(rim0, rim1), settled = changed(rim0, rim2);
  check('Sign in rim bursts and re-forms', burst > 0.5 && settled < burst / 2, `changed ${(burst * 100).toFixed(0)} % at 120 ms, ${(settled * 100).toFixed(0)} % at 1.3 s`);
  const emailErr = await page.evaluate(() => document.querySelector('#email-error')?.textContent);
  check('Empty submit explains in words', emailErr === 'Enter your email address.', emailErr);

  // From here on, watch every rim each few frames: no rim particle may sit inside
  // its box, where the text and inputs are (rule 1). Started only now because the
  // pixel scan slows frames, which would skew the timing and burst checks above.
  await startIntrusionWatch(page);
  // Sweep the cursor over the fields and along the panel's outer edge, then click.
  for (const sel of ['#email', '#password', 'button[type="submit"]']) {
    const b = await page.$eval(sel, (e) => { const r = e.getBoundingClientRect(); return [r.left, r.top, r.width, r.height]; });
    await page.mouse.move(b[0] - 20, b[1] + b[3] / 2);
    await page.mouse.move(b[0] + b[2] + 20, b[1] + b[3] / 2, { steps: 12 });
    await page.mouse.move(b[0] + b[2] / 2, b[1] - 18, { steps: 6 });
  }
  await page.mouse.move(482, 120);
  await page.mouse.move(482, 760, { steps: 16 });
  await page.click('button[type="submit"]');
  await page.mouse.move(5, 300, { steps: 4 });
  await sleep(600);

  // Wrong credentials.
  await page.type('#email', 'someone@example.com');
  await page.type('#password', 'wrong-password');
  const indigoIdle = await sceneIndigo(page);
  await page.keyboard.press('Enter');
  await sleep(300);
  const submittingLabel = await page.evaluate(() => document.querySelector('button[type="submit"]').textContent);
  check('Submitting says "Signing in…"', submittingLabel.includes('Signing in…'), submittingLabel);
  await page.screenshot({ path: path.join(OUT, 'desktop_submitting.png') });
  await sleep(900);
  const alert = await page.evaluate(() => document.querySelector('[role="alert"]')?.textContent);
  check('Wrong credentials alert text', alert === 'Email or password is incorrect.', alert);
  const redDot = await page.evaluate(() => {
    const c = document.querySelector('[role="alert"] canvas');
    const d = c.getContext('2d').getImageData(0, 0, c.width, c.height).data;
    let n = 0;
    for (let i = 0; i < d.length; i += 4) if (d[i + 3] > 80 && d[i] > 200 && d[i + 1] < 140) n++;
    return n;
  });
  check('Alert has a red status dot', redDot > 10, `${redDot} red px`);
  const panel1 = await rimAlpha(page, '#signin-title');
  await sleep(500);
  await page.screenshot({ path: path.join(OUT, 'desktop_wrong_heal.png') });
  await sleep(1300);
  const indigoHeal = await sceneIndigo(page);
  const panel2 = await rimAlpha(page, '#signin-title');
  await page.screenshot({ path: path.join(OUT, 'desktop_wrong_heal_closed.png') });
  check('Scene plays the Heal disc (indigo crack)', indigoHeal > indigoIdle * 3 && indigoHeal > 100, `indigo px idle ${indigoIdle}, healing ${indigoHeal}`);
  await sleep(1500);
  const indigoAfter = await sceneIndigo(page);
  const panel3 = await rimAlpha(page, '#signin-title');
  // The alert changes the panel's height, so compare only snapshots taken after it appeared.
  const scat = changed(panel1, panel2), rest = changed(panel2, panel3);
  check('Panel rim scatters and re-forms', scat > 0.4 && rest < scat / 2, `${(scat * 100).toFixed(0)} % of the rim moved between the scatter and 1.8 s later, ${(rest * 100).toFixed(0)} % once re-formed`);
  check('Scene returns to the Ring after Heal', indigoAfter < indigoHeal / 3, `indigo px ${indigoAfter}`);

  // Network error (offline).
  await page.setOfflineMode(true);
  await page.click('button[type="submit"]');
  await sleep(300);
  const net = await page.evaluate(() => document.querySelector('[role="alert"]')?.textContent);
  check('Network error words and Retry', net?.startsWith("Can't reach Krevu. Check your connection.") && net.includes('Retry'), net);
  await page.setOfflineMode(false);
  await sleep(1000); // let the network-error scatter play out under the watch
  const intr = await page.evaluate(() => { window.__intrStop = true; return window.__intr; });
  check('No rim particle inside its box (hover, clicks, scatters)', intr.max === 0 && intr.scans > 20,
    `${intr.scans} scans, worst ${intr.max} px${intr.where ? ` in ${intr.where}` : ''}`);

  // Success.
  const setVal = async (sel, v) => {
    await page.click(sel, { clickCount: 3 });
    await page.keyboard.down('Control'); await page.keyboard.press('KeyA'); await page.keyboard.up('Control');
    await page.keyboard.press('Backspace');
    await page.type(sel, v);
  };
  await setVal('#email', 'dev@krevu.ai');
  await setVal('#password', 'secret123');
  await page.keyboard.press('Enter');
  await sleep(1500); // 800 ms mock auth + 700 ms of the Handoff, before the 900 ms route
  const welcome = await page.evaluate(() => document.querySelector('[role="status"]')?.textContent);
  check('Success says "Welcome back."', welcome === 'Welcome back.', welcome);
  await page.screenshot({ path: path.join(OUT, 'desktop_success_handoff.png') });
  await sleep(600);
  check('Routes to the app after success', (await page.evaluate(() => location.pathname)) === '/setup', 'first sign-in goes to first-run setup');

  check('Desktop: zero console errors', errors.length === 0, errors.join(' | '));

  // Hidden tab: the loop stops.
  await page.goto(BASE, { waitUntil: 'domcontentloaded' });
  await sleep(1500);
  const other = await browser.newPage();
  await other.bringToFront();
  await sleep(300);
  const hidden = await page.evaluate(() => document.visibilityState);
  const r0 = await page.evaluate(() => window.__raf);
  await sleep(1500);
  const r1 = await page.evaluate(() => window.__raf);
  check('No frames while the tab is hidden', hidden !== 'hidden' || r1 - r0 === 0, `visibility ${hidden}, frames ${r1 - r0}`);
  await other.close();
  await page.close();
}

/* ---------------- Escape skips, lockout ---------------- */
{
  const { page, t0 } = await open({ width: 1440, height: 900 });
  await at(t0, 1.2);
  await page.keyboard.press('Escape');
  await sleep(100);
  check('Escape skips the intro', (await panelInert(page)) === false);
  await sleep(1500);
  await page.screenshot({ path: path.join(OUT, 'desktop_after_skip.png') });
  await page.type('#email', 'a@b.co');
  await page.type('#password', 'nope');
  for (let i = 0; i < 5; i++) {
    await page.keyboard.press('Enter');
    await sleep(1000);
  }
  const lock = await page.evaluate(() => document.querySelector('[role="alert"] span[aria-hidden="true"]:not(.p-host)')?.textContent);
  check('Lockout countdown text', /^Too many attempts\. Try again in (30|29|28) s\.$/.test(lock ?? ''), lock);
  await sleep(1100);
  const lock2 = await page.evaluate(() => document.querySelector('[role="alert"] span[aria-hidden="true"]:not(.p-host)')?.textContent);
  check('Lockout counts down', lock2 !== lock, lock2);
  await page.close();
}

/* ---------------- 390×844 mobile ---------------- */
for (const [w, h] of [[390, 844], [360, 740]]) {
  const { page, errors, t0 } = await open({ width: w, height: h, mobile: true });
  await at(t0, 4.0);
  await page.screenshot({ path: path.join(OUT, `mobile_${w}_intro.png`) });
  await at(t0, 9.8);
  const m = await page.evaluate(() => ({
    sw: document.documentElement.scrollWidth, iw: window.innerWidth,
    header: !!document.querySelector('header img') && getComputedStyle(document.querySelector('header')).display !== 'none'
      && document.querySelector('header').textContent.includes('krevu'),
  }));
  check(`${w}px: no horizontal scroll`, m.sw <= m.iw, `scrollWidth ${m.sw}, innerWidth ${m.iw}`);
  check(`${w}px: header shows mark and wordmark`, m.header);
  const total = await particles(page), live = await sceneLive(page);
  check(`${w}px: particles ≤ 3,000`, total <= 3000, `total ${total}, scene ${live}`);
  await page.screenshot({ path: path.join(OUT, `mobile_${w}_idle.png`) });
  await page.screenshot({ path: path.join(OUT, `mobile_${w}_full.png`), fullPage: true });
  await page.tap('#email');
  await page.type('#email', 'dev@krevu.ai');
  check(`${w}px: form usable`, (await page.evaluate(() => document.querySelector('#email').value)) === 'dev@krevu.ai');
  check(`${w}px: zero console errors`, errors.length === 0, errors.join(' | '));
  await page.close();
}

/* ---------------- reduced motion ---------------- */
{
  const { page, errors } = await open({ width: 1440, height: 900, reduced: true });
  await sleep(600);
  check('Reduced motion: form usable at once', (await panelInert(page)) === false);
  const r0 = await page.evaluate(() => window.__raf);
  await sleep(1500);
  const r1 = await page.evaluate(() => window.__raf);
  check('Reduced motion: no continuous animation', r1 - r0 === 0, `${r1 - r0} frames in 1.5 s`);
  const drawn = await page.evaluate(() => {
    const c = [...document.querySelectorAll('canvas[data-particles]')].find((c) => !c.classList.contains('p-canvas'));
    const d = c.getContext('2d').getImageData(0, 0, c.width, c.height).data;
    let n = 0;
    for (let i = 3; i < d.length; i += 4) if (d[i] > 0) n++;
    const rim = document.querySelector('#email').closest('.p-host').querySelector('canvas');
    const e = rim.getContext('2d').getImageData(0, 0, rim.width, rim.height).data;
    let k = 0;
    for (let i = 3; i < e.length; i += 4) if (e[i] > 0) k++;
    return { scene: n, rim: k };
  });
  check('Reduced motion: still Ring and rims drawn once', drawn.scene > 1000 && drawn.rim > 100, JSON.stringify(drawn));
  await page.screenshot({ path: path.join(OUT, 'desktop_reduced_motion.png') });
  check('Reduced motion: zero console errors', errors.length === 0, errors.join(' | '));
  await page.close();
}

/* ---------------- returning visitor ---------------- */
{
  const { page } = await open({ width: 1440, height: 900, seen: true });
  await sleep(300);
  check('Returning visitor skips the intro', (await panelInert(page)) === false);
  await page.close();
}

await browser.close();
const failed = results.filter((r) => !r.ok);
console.log(`\n${results.length - failed.length}/${results.length} checks passed`);
fs.writeFileSync(path.join(OUT, 'results.json'), JSON.stringify(results, null, 2));
process.exit(failed.length ? 1 : 0);
