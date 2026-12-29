'use strict';
// Stands in for StarMaster: serves the two real pages and answers their requests in the shape of LiveTelemetry.cs (SecondScreen),
// BindsEdit.cs and BindsServer.cs. One per test, on a free port of its own. It never touches StarMaster, the game or any file.
const http = require('http'), fs = require('fs'), path = require('path'), crypto = require('crypto');
const web = path.join(__dirname, '..', '..', 'web'), read = f => fs.readFileSync(path.join(web, f), 'utf8').replace(/\r\n/g, '\n');   // Chrome counts lines that way, whatever git checked out
const VERSION = 'page-test-0001', NEWER = 'page-test-0002';   // as long as __SM_VERSION__, so script offsets stay those of the file
const screenHtml = read('second-screen.html'), editorHtml = read('editor.html');
const stick = side => read('sticks/vkb-gladiator-nxt-evo-space-combat-edition-premium-' + side + '.svg');
const editorPage = editorHtml.replace('<!--STICKS-->', () => '<template data-art="left">' + stick('left') + '</template><template data-art="right">' + stick('right') + '</template><template data-art="virpil-left">' + read('sticks/virpil-constellation-alpha-prime-left.svg') + '</template><template data-art="virpil-right">' + read('sticks/virpil-constellation-alpha-prime-right.svg') + '</template>');   // BindsEdit.Page
const clone = o => JSON.parse(JSON.stringify(o)), hash = o => crypto.createHash('sha256').update(JSON.stringify(o)).digest('hex').slice(0, 24);
const script = html => { const a = html.lastIndexOf('<script>') + 8; return html.slice(a, html.indexOf('</script>', a)); };

// ---- a small game and a small profile for the editor ------------------------------------------------------
const SECTIONS = [['spaceship_movement', 'Flight - Movement', 'S'], ['spaceship_weapons', 'Ship Weapons', 'ST'], ['spaceship_targeting', 'Targeting', 'ST'], ['turret_movement', 'Turret Movement', 'T'],
  ['vehicle_general', 'Ground Vehicle', 'G'], ['player', 'On Foot', 'F'], ['zero_gravity_eva', 'EVA', 'E'], ['zero_gravity_traversal', 'Zero-G Traversal', 'Z'], ['spaceship_mining', 'Mining Mode', 'ST'], ['vehicle_mfd', 'Cockpit MFDs', 'STG'], ['ui_map', 'Star Map', '']];
// [section, name, label, description, press type, the game's own binds, the mode it needs ('' = any, null = not known)]
const ACTIONS = [
  [0, 'v_toggle_landing_system', 'Landing Gear (Toggle)', 'Extends or retracts the landing gear.', 'press', ['kb1_n'], ''],
  [0, 'v_roll', 'Roll', '', 'press', ['js1_rotz'], ''],
  [0, 'v_strafe_forward', 'Strafe Forward', '', 'press', ['kb1_w'], ''],
  [0, 'v_toggle_jump_request', 'Request Jump', '', 'press', ['kb1_j'], 'NAV'],
  [0, 'v_boost', 'Boost', 'Afterburner.', 'press', ['kb1_lshift', 'gp1_a'], ''],
  [0, 'v_unnamed_helper', '', '', 'press', [], ''],
  [1, 'v_attack1', 'Fire Weapon Group 1', 'Fires the guns.', 'press', ['mo1_mouse1', 'gp1_triggerr_btn'], 'SCM GUN'],
  [1, 'v_gimbal', 'Cycle Gimbal Mode', '', 'tap', [], 'SCM GUN'],
  [2, 'v_lock_target', 'Lock Selected Target', '', 'press', ['kb1_1'], ''],
  [2, 'v_unlock_target', 'Unlock Locked Target', '', 'press', [], ''],
  [3, 'turret_recenter', 'Recenter Turret', '', 'press', ['kb1_c'], ''],
  [4, 'v_horn', 'Horn', '', 'press', ['kb1_h'], ''],
  [5, 'toggle_flashlight', 'Flashlight', '', 'press', ['kb1_t'], ''],
  [6, 'eva_brake', 'EVA Brake', '', 'press', ['kb1_x'], ''],
  [7, 'eva_grab', 'Grab Surface', '', 'press', ['kb1_g'], ''],
  [8, 'v_mining_laser', 'Fire Mining Laser', '', 'press', ['mo1_mouse1'], 'mining'],
  [9, 'v_mfd_next', 'Next MFD Page', '', 'press', [], ''],
  [10, 'map_zoom', 'Zoom Map', '', 'press', ['mo1_mwheel_up'], null]];
const STICKS = [[1, 'VKBsim Gladiator EVO L', '231d:0201'], [2, 'VKBsim Gladiator EVO R', '231d:0200']];
const nameOf = a => SECTIONS[a[0]][0] + ':' + a[1], slot = d => d === 'mo' ? 'kb' : d;
const PROFILE = { 'spaceship_movement:v_toggle_landing_system': { js: ['js1_button4'] }, 'spaceship_movement:v_roll': { js: ['js2_x'] }, 'spaceship_movement:v_toggle_jump_request': { js: ['js2_button1'] }, 'spaceship_weapons:v_attack1': { js: ['js2_button1'] },
  'spaceship_targeting:v_lock_target': { js: ['js2_button11'] }, 'spaceship_targeting:v_unlock_target': { js: ['js2_button11'] }, 'turret_movement:turret_recenter': { js: ['js2_button3'] }, 'player:toggle_flashlight': { js: ['js2_button3', 'delayed_press'] } };
const GAME = Object.assign(clone(PROFILE), { 'vehicle_mfd:v_mfd_next': { kb: ['kb1_rctrl+f5'] } });
const HOW = { press: 'press', tap: 'tap', delayed_press: 'hold', double_tap: 'double tap' };
const norm = s => { const m = /^(\w\w)(\d+)_(.*)$/.exec(s); return slot(m[1]) + m[2] + '_' + m[3].split('+').sort().join('+'); };
const meet = (a, b) => { if (!a || a === b) return b; if (!b) return a; if (b === 'NAV') [a, b] = [b, a]; return a !== 'NAV' ? null : b === 'SCN' ? 'NAV SCN' : b.startsWith('NAV ') ? b : null; };   // BindRules.Meet
class Refused extends Error {}

function editorMock(m) {
  const E = m.editor = { profile: clone(PROFILE), game: clone(GAME), hasProfile: true, sticks: STICKS, running: false, dead: [], warnings: [], notes: [], cant: '', devices: {} };
  const file = src => src === 'game' || !E.hasProfile ? E.game : E.profile;
  function apply(binds, changes, single) {
    const out = clone(binds);
    for (const c of changes) {
      const a = ACTIONS.find(a => nameOf(a) === c.section + ':' + c.action), k = c.section + ':' + c.action;
      if (!a) { if (c.input === null) continue; throw new Refused('This version of the game has no action ' + k + '.'); }
      if (c.input && !/^(kb|mo|gp|js)([1-9]\d?)_([a-z0-9_+\[\]]{1,60})$/.test(c.input)) throw new Refused('"' + c.input + '" is not an input the game knows.');
      const o = out[k] || {}; delete o[slot(c.dev)]; if (single && c.input) for (const s in o) delete o[s];
      if (c.input !== null) { if (single && c.input === '' && Object.keys(o).length) throw new Refused("A profile holds one bind per action, and this action's is on another device. Clear or move that one instead."); o[slot(c.dev)] = c.mode ? [c.input, c.mode] : [c.input]; }
      if (Object.keys(o).length) out[k] = o; else delete out[k];
    }
    return out;
  }
  const text = (a, s) => !s ? null : !s[0] ? '' : s[0] + '|' + (s[1] || a[4]), plain = (a, sl, t) => t !== null || a[5].some(d => slot(d.slice(0, 2)) === sl) ? t : '';
  function diffs(from, to) { const l = []; ACTIONS.forEach((a, i) => { const x = from[nameOf(a)] || {}, y = to[nameOf(a)] || {}; for (const s of ['kb', 'gp', 'js']) { const p = plain(a, s, text(a, x[s])), q = plain(a, s, text(a, y[s])); if (p !== q) l.push([i, p, q, s]); } }); return l; }
  function view(binds, prof) {
    const L = [], clashes = [];
    ACTIONS.forEach((a, i) => { const o = binds[nameOf(a)] || {}; for (const s in o) if (o[s][0]) L.push([i, o[s][0], HOW[o[s][1] || a[4]], o[s][1] || null, 0]); for (const d of a[5]) if (!o[slot(d.slice(0, 2))]) L.push([i, d, HOW[a[4]], null, 1]); });
    L.forEach((x, i) => L.forEach((y, j) => { if (j <= i || norm(x[1]) !== norm(y[1]) || x[4] && y[4]) return; const a = ACTIONS[x[0]], b = ACTIONS[y[0]], p = SECTIONS[a[0]][2], q = SECTIONS[b[0]][2];
      if (![...p].some(c => q.includes(c)) || /tap/.test(x[2]) !== /tap/.test(y[2])) return; const w = meet(a[6], b[6]); if (w !== null) clashes.push([i, j, w]); }));
    const r = { binds: L, clashes, dead: E.dead }; if (prof) { r.pending = E.cant ? 0 : diffs(E.game, merged(binds)).length; if (E.cant) r.cantReach = E.cant; } return r;
  }
  const merged = p => { const o = clone(E.game); for (const k in p) o[k] = Object.assign({}, o[k], p[k]); return o; };
  return (what, q, b) => {
    const src = (q ? q.get('source') : b.source) === 'game' || !E.hasProfile ? 'game' : 'profile', prof = src === 'profile', cur = file(src);
    if (what === 'open') return Object.assign({ ok: true, channels: [['LIVE', '5.0'], ['HOTFIX', '4.8']], channel: q.get('channel') || 'LIVE', source: src, hasProfile: E.hasProfile, file: 'C:\\binds.xml', fileExists: true, hash: hash(cur), running: E.running, sections: SECTIONS, actions: ACTIONS, modes: ['press', 'tap', 'delayed_press', 'double_tap'], sticks: E.sticks }, view(cur, prof));
    if (what === 'view') return Object.assign({ ok: true, changed: hash(cur) !== b.hash, running: E.running }, view(apply(cur, b.changes, prof), prof));
    if (hash(cur) !== b.hash) throw new Refused('The binds changed outside this page since it was opened, so nothing was saved. Reload to see them.');
    if (what === 'save') { if (E.running) throw new Refused('Close Star Citizen first: it writes its binds file when it exits and would undo this.'); E.game = apply(E.game, b.changes, false); return { ok: true, hash: hash(E.game) }; }
    // "game": the first time it only says what would happen
    const next = apply(E.profile, b.changes, true);
    if (E.running || E.cant) { E.profile = next; return Object.assign({ ok: true, hash: hash(next) }, E.running ? { running: true } : { cant: E.cant }); }
    const all = merged(next), d = diffs(E.game, all), mine = diffs(E.profile, next).map(x => x.slice(0, 3)), other = d.filter(x => !b.changes.some(c => c.section + ':' + c.action === nameOf(ACTIONS[x[0]]) && slot(c.dev) === x[3])).map(x => x.slice(0, 3));
    if (b.ok !== hash(all)) return { ok: true, ask: hash(all), mine, other, kept: ACTIONS.flatMap((a, i) => Object.entries(E.game[nameOf(a)] || {}).filter(([s, v]) => v[0] && !(next[nameOf(a)] || {})[s]).map(([, v]) => [i, text(a, v)])), warnings: E.warnings };
    E.profile = next; E.game = all; return { ok: true, hash: hash(next), changed: d.length, notes: E.notes };
  };
}

async function mock() {
  const m = { requests: [], frame: { connected: false, status: 'Waiting for the game (test)' }, silent: false, refuse: {}, version: VERSION, stamp: 0, layouts: {}, seq: 0,
    keys: { gear: { k: 'N', ok: true }, doors: { k: '', ok: false } }, names: { ESPR_BallisticCannon_S4: { n: 'Deadbolt IV Cannon', s: 'Deadbolt-4' } }, enums: { 'vehicle.state.flight.state.vtol': { 1: 'RETRACTED', 3: 'DEPLOYED' } },
    theme: { name: 'Orchid', bg: '#120c14', card: '#1b141d', card2: '#241b27', line: '#3a2f40', line2: '#4d4057', text: '#f6eef7', dim: '#bcaec4', faint: '#918599', accent: '#f08bd8', accent2: '#c96bd0', ink: '#1a0f1c', inset: '#0e0910', gradA: '#ff9fd8', gradB: '#9b7bff' }, press: () => null };
  const streams = new Set(), editor = editorMock(m), sockets = new Set();
  const line = () => 'data: ' + JSON.stringify(Object.assign({ schema: 'built in', events: [], version: m.version, layouts: String(m.stamp) }, m.frame, { time: 'frame-' + m.seq })) + '\n\n';
  const push = () => { if (!m.silent) for (const r of streams) r.write(line()); };
  const server = http.createServer(async (q, r) => {
    const u = new URL(q.url, 'http://x'), P = u.pathname, chunks = []; for await (const c of q) chunks.push(c); const body = Buffer.concat(chunks).toString('utf8'), head = q.headers['x-starmaster'];
    const rec = { method: q.method, path: P, id: u.searchParams.get('id'), query: u.search, header: head, body, at: Date.now() }; m.requests.push(rec);
    const send = (code, type, t) => { r.writeHead(code, { 'Content-Type': type, 'Cache-Control': 'no-store', 'X-Content-Type-Options': 'nosniff' }); r.end(t); }, json = (code, o) => send(code, 'application/json', JSON.stringify(o)), no = (code, msg) => json(code, { ok: false, msg });
    if (m.refuse[P]) return no(400, m.refuse[P]);
    if (P === '/api/press') { if (q.method !== 'POST') return json(405, { error: 'POST only' }); if (head !== 'press') return json(403, { error: 'refused' }); const why = m.press(rec.id); return why == null ? json(200, { ok: true }) : no(200, why); }
    if (P === '/api/layouts' && q.method === 'POST') { if (head !== 'layouts') return json(403, { error: 'refused' }); try { m.layouts = JSON.parse(body); } catch { return no(400, 'not a layout'); } if (!m.sameStamp) m.stamp++; if (m.slowSave) { push(); await m.slowSave; } return json(200, { ok: true }); }   // slowSave: the new stamp is out before the answer
    if (P === '/api/layouts' && m.slowRead) { const was = JSON.stringify(m.layouts); await m.slowRead; return send(200, 'application/json', was); }   // slowRead: the answer is old news when it arrives
    if (P.startsWith('/api/editor/')) {
      const what = P.slice(12);
      try {
        if (q.method === 'GET' && what === 'open') return json(200, editor(what, u.searchParams));
        if (q.method === 'GET' && what === 'devices') return json(200, m.editor.devices);
        if (q.method !== 'POST' || !['view', 'save', 'game', 'devices'].includes(what)) return no(404, 'not found');
        if (head !== 'binds') return no(403, 'refused');
        const b = JSON.parse(body); if (what !== 'devices') return json(200, editor(what, null, b));
        for (const k in b) if (b[k] === null) delete m.editor.devices[k]; else m.editor.devices[k] = b[k]; return json(200, { ok: true });
      } catch (e) { return no(e instanceof Refused ? 400 : 500, e.message); }
    }
    if (q.method !== 'GET') return send(405, 'text/plain', 'GET only');
    if (P === '/' || P === '/index.html') return send(200, 'text/html; charset=utf-8', screenHtml.replaceAll('__SM_VERSION__', m.version));
    if (P === '/editor/') return send(200, 'text/html; charset=utf-8', editorPage);
    if (P === '/favicon.ico') return r.writeHead(204).end();
    if (P === '/api/layouts') return json(200, m.layouts);
    if (P === '/api/keys') return json(200, m.keys);
    if (P === '/api/enums') return json(200, m.enums);
    if (P === '/api/theme') return json(200, m.theme);
    if (P === '/api/names') { const o = {}; for (const c of (u.searchParams.get('c') || '').split(',')) if (m.names[c]) o[c] = m.names[c]; return json(200, o); }
    if (P === '/api/stream') { r.writeHead(200, { 'Content-Type': 'text/event-stream', 'Cache-Control': 'no-store' }); r.flushHeaders(); streams.add(r); q.on('close', () => streams.delete(r)); r.on('close', () => streams.delete(r)); if (!m.silent) r.write(line()); return; }
    send(404, 'text/plain', 'not found');
  });
  server.keepAliveTimeout = 120000;   // like the real one (http.sys): connections stay open
  server.on('connection', s => { sockets.add(s); s.on('close', () => sockets.delete(s)); });
  await new Promise(r => server.listen(0, '127.0.0.1', r));
  const beat = setInterval(push, 200);
  m.url = 'http://127.0.0.1:' + server.address().port;
  m.feed = frame => { m.frame = frame; m.seq++; push(); return 'frame-' + m.seq; };
  m.sent = (path, method = 'POST') => m.requests.filter(r => r.path === path && r.method === method);
  m.streams = () => m.requests.filter(r => r.path === '/api/stream').length;
  m.dropStreams = () => { for (const r of streams) r.destroy(); };
  m.close = () => { clearInterval(beat); for (const s of sockets) s.destroy(); server.close(); };
  return m;
}
module.exports = { mock, NEWER, screenScript: script(screenHtml).replaceAll('__SM_VERSION__', VERSION), editorScript: script(editorHtml), screenHtml, editorHtml };
