'use strict';
// Tests for StarMaster's two web pages: node tests/pages/run.js [part of a test's name] [--missed]
// Needs Node 22 and Chrome (or CHROME=path), nothing else. --missed lists the code that never ran.
const { start, Coverage } = require('./chrome'), { mock, screenScript, editorScript, screenHtml, editorHtml } = require('./mock');
const only = process.argv.slice(2).find(a => !a.startsWith('--')), missed = process.argv.includes('--missed'), AT_ONCE = 4;

(async () => {
  const began = Date.now(), tests = [...require('./second-screen'), ...require('./editor')].filter(t => !only || t.name.includes(only)), cov = new Coverage(); let checks = 0, failed = 0, next = 0;
  cov.add('second-screen.html', screenScript); cov.add('editor.html', editorScript);
  const chrome = await start(cov); let stopping = null; const stop = () => stopping = stopping || chrome.stop();
  for (const s of ['SIGINT', 'SIGTERM']) process.on(s, () => stop().then(() => process.exit(1)));
  const one = async test => {
    const at = Date.now(), fail = msg => { failed++; console.log('FAIL ' + test.name + ': ' + String(msg).replace(/\s*\n\s*/g, ' ')); }, opt = test.opt || {};
    const t = { ok(v, msg) { checks++; if (!v) fail(msg); }, eq(got, want, msg) { checks++; const g = JSON.stringify(got), w = JSON.stringify(want); if (g !== w) fail(msg + ': got ' + g + ', expected ' + w); } };
    let m, p;
    try { m = await mock(); p = await chrome.open(test.page, { swallowed: test.page === 'second-screen.html', ...opt }); await test.fn(p, m, t, chrome.dir); } catch (e) { checks++; fail(e.message); }
    const errors = p ? [...new Set(p.errors)].filter(e => !(opt.allow && opt.allow.test(e))) : []; t.eq(errors, [], 'script errors');
    if (p) await p.close().catch(e => fail(e.message)); if (m) m.close(); if (process.env.TIMES) console.log((Date.now() - at) + ' ms  ' + test.name);
  };
  try { await Promise.all(Array.from({ length: AT_ONCE }, async () => { while (next < tests.length) await one(tests[next++]); })); } finally { await stop(); }
  for (const [name, html, script] of [['second-screen.html', screenHtml, screenScript], ['editor.html', editorHtml, editorScript]]) {
    if (!tests.some(t => t.page === name)) continue;
    console.log(name + ': ' + cov.percent(name).toFixed(1) + ' % of the script ran');
    if (missed) { const first = html.slice(0, html.lastIndexOf('<script>')).split('\n').length; for (const [line, text] of cov.missed(name)) console.log('  ' + (first + line - 1) + ': ' + text.slice(0, 170)); }
  }
  console.log(tests.length + ' tests, ' + checks + ' checks, ' + failed + ' failed, ' + Math.round((Date.now() - began) / 1000) + ' s'); process.exitCode = failed || !tests.length ? 1 : 0;
})().catch(e => { console.log('FAIL ' + e.message); process.exitCode = 1; }).finally(() => process.stdout.write('', () => process.exit()));   // no waiting for timers that are still running
