'use strict';
// Starts a headless Chrome with a throw-away profile and drives it over the DevTools protocol. No packages: Node's own WebSocket.
const { spawn, spawnSync } = require('child_process'), fs = require('fs'), os = require('os'), path = require('path');
const sleep = ms => new Promise(r => setTimeout(r, ms));

function findChrome() {
  const E = process.env, list = E.CHROME ? [E.CHROME] : [];
  if (!E.CHROME) for (const d of [E.ProgramFiles, E['ProgramFiles(x86)'], E.LOCALAPPDATA]) if (d) list.push(path.join(d, 'Google/Chrome/Application/chrome.exe'));
  const hit = list.find(p => p && fs.existsSync(p));
  if (!hit) throw new Error('Chrome was not found. Set the CHROME environment variable to chrome.exe.');
  return hit;
}

// Which characters of each page's script have run, over every page and test together
class Coverage {
  constructor() { this.pages = {}; }
  add(name, source) { this.pages[name] = { source, hit: new Uint8Array(source.length) }; }
  take(name, functions) {
    const P = this.pages[name], now = new Uint8Array(P.source.length);
    // the outer function first, so that what is inside it is painted over it
    functions.slice().sort((a, b) => a.ranges[0].startOffset - b.ranges[0].startOffset || b.ranges[0].endOffset - a.ranges[0].endOffset)
      .forEach(f => f.ranges.forEach(r => now.fill(r.count ? 1 : 0, r.startOffset, r.endOffset)));
    now.forEach((v, i) => { if (v) P.hit[i] = 1; });
  }
  percent(name) { const { source, hit } = this.pages[name]; let all = 0, ran = 0; for (let i = 0; i < source.length; i++) if (source.charCodeAt(i) > 32) { all++; ran += hit[i]; } return ran / all * 100; }
  missed(name) {   // [line in the script, text] of what never ran
    const { source, hit } = this.pages[name], out = []; let line = 1;
    for (let i = 0; i < source.length; i++) {
      if (!hit[i]) { let j = i; while (j < source.length && !hit[j]) j++; const t = source.slice(i, j); if (t.trim().length > 25) out.push([line, t.trim().replace(/\s+/g, ' ')]); line += t.split('\n').length - 1; i = j - 1; }
      else if (source[i] === '\n') line++;
    }
    return out;
  }
}

async function start(coverage) {
  const exe = findChrome(), dir = fs.mkdtempSync(path.join(os.tmpdir(), 'starmaster-pages-'));
  const proc = spawn(exe, ['--headless=new', '--disable-gpu', '--no-first-run', '--no-default-browser-check', '--disable-extensions', '--disable-component-update', '--disable-background-networking', '--disable-sync',
    '--disable-background-timer-throttling', '--disable-renderer-backgrounding', '--disable-backgrounding-occluded-windows', '--hide-scrollbars', '--remote-debugging-port=0', '--user-data-dir=' + path.join(dir, 'profile'), 'about:blank'], { stdio: 'ignore' });
  let gone = null; proc.on('error', e => gone = e); proc.on('exit', c => gone = gone || new Error('Chrome closed by itself (' + c + ')'));
  let ws;
  const stop = async () => {
    // only our own Chrome: ask it to close, and end this one process tree if it doesn't
    if (!gone) { try { ws.send(JSON.stringify({ id: 0, method: 'Browser.close' })); } catch {} for (let i = 0; i < 50 && !gone; i++) await sleep(100); }
    if (!gone) { if (process.platform === 'win32') spawnSync('taskkill', ['/PID', String(proc.pid), '/T', '/F'], { stdio: 'ignore' }); else proc.kill('SIGKILL'); }
    for (let i = 0; i < 120; i++) { try { fs.rmSync(dir, { recursive: true, force: true }); return; } catch { await sleep(250); } }
    console.log('note: ' + dir + ' could not be removed');
  };
  try {
    let at; const file = path.join(dir, 'profile', 'DevToolsActivePort');
    for (let i = 0; i < 300 && !at; i++) { if (gone) throw gone; try { const l = fs.readFileSync(file, 'utf8').split('\n'); if (l[1]) at = l; } catch {} if (!at) await sleep(100); }
    if (!at) throw new Error('Chrome did not start within 30 seconds');
    for (let i = 0; ; i++) { ws = new WebSocket('ws://127.0.0.1:' + at[0].trim() + at[1].trim()); if (await new Promise(r => { ws.onopen = () => r(true); ws.onerror = () => r(false); })) break; if (gone || i > 50) throw gone || new Error('No link to Chrome'); await sleep(200); }
  } catch (e) { await stop(); throw e; }

  let id = 0; const waiting = new Map(), pages = new Map();
  ws.onmessage = m => { const d = JSON.parse(m.data);
    if (d.id) { const w = waiting.get(d.id); if (!w) return; waiting.delete(d.id); clearTimeout(w.t); d.error ? w.no(new Error(w.method + ': ' + d.error.message)) : w.ok(d.result); }
    else if (pages.has(d.sessionId)) pages.get(d.sessionId)._event(d.method, d.params); };
  const send = (method, params, sessionId) => new Promise((ok, no) => { const n = ++id; waiting.set(n, { ok, no, method, t: setTimeout(() => { waiting.delete(n); no(new Error(method + ' got no answer from Chrome')); }, 30000) }); ws.send(JSON.stringify({ id: n, method, params: params || {}, sessionId })); });

  // One tab, in a browser context of its own: nothing it stores is seen by another test
  async function open(covName, { width = 1180, height = 820, swallowed = true, inject = '' } = {}) {
    const { browserContextId } = await send('Target.createBrowserContext'), { targetId } = await send('Target.createTarget', { url: 'about:blank', browserContextId, width, height });
    const { sessionId } = await send('Target.attachToTarget', { targetId, flatten: true }), S = (m, p) => send(m, p, sessionId);
    const p = { errors: [], S,
      _event(m, d) {
        if (m === 'Runtime.exceptionThrown') { const x = d.exceptionDetails; p.errors.push((x.exception && x.exception.description || x.text).split('\n').slice(0, 2).join(' ')); }
        if (m === 'Page.javascriptDialogOpening') { if (d.type !== 'beforeunload') p.errors.push('a popup: ' + d.message); S('Page.handleJavaScriptDialog', { accept: true }).catch(() => {}); }
        if (m === 'Debugger.paused') { if (d.reason === 'exception' && d.callFrames.length && d.callFrames[0].url.startsWith('http')) { const f = d.callFrames[0], t = d.data && d.data.description || ''; p.errors.push(t.split('\n')[0] + ' (in ' + (f.functionName || 'the page') + ', script line ' + (f.location.lineNumber + 1) + ', caught by the page)'); } S('Debugger.resume').catch(() => {}); }
      },
      async eval(expression) {
        const r = await S('Runtime.evaluate', { expression, returnByValue: true, awaitPromise: true, userGesture: true });
        if (r.exceptionDetails) throw new Error((r.exceptionDetails.exception && r.exceptionDetails.exception.description || r.exceptionDetails.text).split('\n').slice(0, 2).join(' ') + ' <- ' + expression.slice(0, 120));
        return r.result.value;
      },
      // Runs f in the page with these arguments
      run(f, ...args) { return p.eval('(' + f + ')(' + args.map(a => JSON.stringify(a === undefined ? null : a)).join(',') + ')'); },
      // Waits until f (in the page) gives something truthy, and gives that back
      async until(what, f, ...args) {
        const end = Date.now() + 15000; let last;
        for (;;) { try { const v = await p.run(f, ...args); if (v) return v; last = null; } catch (e) { last = e; } if (Date.now() > end) throw new Error('waited 15 s for ' + what + (last ? ' (' + last.message + ')' : '')); await sleep(30); }
      },
      async cov() { const r = await S('Profiler.takePreciseCoverage'); for (const s of r.result) if (/^http/.test(s.url)) coverage.take(covName, s.functions); },
      // The old page may reload itself (it saw a change) just as we leave it, and that cancels the move: then move again
      async go(url) {
        await p.cov(); await S('Page.navigate', { url });
        for (let i = 0; i < 20 && await p.run(() => location.href).catch(() => '') !== url; i++) { await sleep(200); if (await p.run(() => location.href).catch(() => url) !== url) await S('Page.navigate', { url }); }
        await p.until(url + ' to load', u => location.href === u && document.readyState === 'complete', url);
      },
      async size(w, h) { await S('Emulation.setDeviceMetricsOverride', { width: w, height: h, deviceScaleFactor: 1, mobile: false }); await p.until(w + 'x' + h, (w, h) => innerWidth === w && innerHeight === h && new Promise(r => requestAnimationFrame(() => requestAnimationFrame(() => r(true)))), w, h); },
      mouse(type, x, y, more) { return S('Input.dispatchMouseEvent', { type, x, y, button: type === 'mouseMoved' ? 'none' : 'left', buttons: type === 'mousePressed' ? 1 : 0, clickCount: type === 'mouseWheel' ? 0 : 1, ...more }); },
      // A press of the real mouse in the middle of an element, so anything lying on top of it is found out
      async click(sel, text) {
        const at = await p.until('something to click: ' + sel + (text ? ' "' + text + '"' : ''), (sel, text) => {
          const e = [...document.querySelectorAll(sel)].find(e => (text == null || e.textContent.trim() === text || e.getAttribute('aria-label') === text) && e.getClientRects().length); if (!e) return null;
          e.scrollIntoView({ block: 'nearest', inline: 'nearest' }); const r = e.getBoundingClientRect(), x = r.left + r.width / 2, y = r.top + r.height / 2, t = document.elementFromPoint(x, y);
          return e === t || e.contains(t) ? [x, y] : null; }, sel, text);
        await p.mouse('mouseMoved', ...at); await p.mouse('mousePressed', ...at); await p.mouse('mouseReleased', ...at);
      },
      async drag(from, to) {
        await p.mouse('mouseMoved', ...from); await p.mouse('mousePressed', ...from);
        for (let i = 1; i <= 4; i++) await p.mouse('mouseMoved', from[0] + (to[0] - from[0]) * i / 4, from[1] + (to[1] - from[1]) * i / 4, { button: 'left', buttons: 1 });
        return () => p.mouse('mouseReleased', ...to);
      },
      async key(code, key, modifiers = 0, vk = 0) { const k = { code, key, modifiers, windowsVirtualKeyCode: vk }; await S('Input.dispatchKeyEvent', { type: 'rawKeyDown', ...k }); await S('Input.dispatchKeyEvent', { type: 'keyUp', ...k }); },
      type(text) { return S('Input.insertText', { text }); },
      async files(sel, list) { const r = await S('Runtime.evaluate', { expression: 'document.querySelector(' + JSON.stringify(sel) + ')' }); await S('DOM.setFileInputFiles', { objectId: r.result.objectId, files: list }); },
      async close() { try { await p.cov(); } catch {} pages.delete(sessionId); await send('Target.disposeBrowserContext', { browserContextId }).catch(() => {}); }
    };
    pages.set(sessionId, p);
    await S('Page.enable'); await S('Runtime.enable'); await S('Profiler.enable'); await S('Profiler.startPreciseCoverage', { callCount: true, detailed: true });
    if (swallowed) { await S('Debugger.enable'); await S('Debugger.setPauseOnExceptions', { state: 'all' }); }   // the second screen hides its own errors (try / catch round render)
    await S('Emulation.setFocusEmulationEnabled', { enabled: true });
    await S('Emulation.setEmulatedMedia', { features: [{ name: 'prefers-reduced-motion', value: 'no-preference' }] });   // whatever this PC's own setting
    if (inject) await S('Page.addScriptToEvaluateOnNewDocument', { source: inject });
    await S('Emulation.setDeviceMetricsOverride', { width, height, deviceScaleFactor: 1, mobile: false });
    return p;
  }
  return { open, stop, dir };
}
module.exports = { start, Coverage, sleep };
