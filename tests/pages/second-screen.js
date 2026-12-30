'use strict';
// The second screen, fed through the mock's event stream like the real one
const zlib = require('zlib'), fs = require('fs'), path = require('path'), { NEWER } = require('./mock');
const SIZES = [[1180, 820], [820, 1180], [600, 1006], [1006, 600], [390, 844]], SCREENS = ['', 'left', 'center', 'right', 'mfd'];
const on = { enabled: true, active: true }, vital = (current, max = 100) => ({ current, max });
const actor = (state, vitals) => ({ vitals: { health: vital(96), oxygen: vital(1, 1), hunger: vital(80), thirst: vital(70), body_temperature: { current: 36.6 }, heart_rate: 72, gravity: 1, pressure: 1, ...vitals },
  state: { locomotion: 3, crew_role: 1, uec_balance: 1234567, location: { hierarchy: [{ display_name: 'Stanton' }, { display_name: 'Hurston' }, { display_name: 'Lorville' }], jurisdiction: { display_name: 'Hurston Dynamics' }, armistice_zone: true }, ...state }, environment: { external_temperature: 21, breathable_atmosphere: true } });
const perf = { fps: 118, cpu: 41, gpu: 87, cpuTemp: 66, gpuTemp: 61, cpuW: 88, gpuW: 312, cpuName: 'Ryzen 7 9800X3D', gpuName: 'RTX 5090', ramUsed: 38, ramTotal: 64, vramUsed: 17, vramTotal: 32 };
const contract = more => ({ tracked_contract: { revision: 1, details: { title: 'Eliminate the Nine Tails', giver_name: 'Crusader Security', current_objective: { text: 'Hostiles Remaining' }, objectives_completed: 1, objectives_total: 4, ends_at_unix_ms: Date.now() + 7500000, ...more } } });
const ship = (state = {}, more = {}) => ({ connected: true, status: 'Live', perf, actor: actor(contract()), contract_main: 'Eliminate Hostiles at Daymar',
  vehicle: { state: { name: 'ANVL_Hornet_F7CM_Mk2_973048174189', class_name: 'ANVL_Hornet_F7CM_Mk2', lights_enabled: true, doors: { open_state: 2, lock_state: 2 }, annunciators: { pwr: 1, wpn: 1, thr: 1, shld: 2, cool: 2, qdrv: 1, radr: 4, prox: 1, hit: 1, misl: 5 },
    flight: { state: { is_landed: false, gear: 1, vtol: 1 }, settings: { ifcs_coupled: on, ifcs_esp: on, ifcs_g_safe: on, ifcs_cruise_mode: {}, ifcs_proximity_assist: { enabled: true } },
      instruments: { speed: 200, hydrogen_fuel: .74, quantum_fuel: .91, g_meter: { current: 1.6, max: 8.4 }, boost: { reserves: .6 }, altitude: 2400, radar_altitude: 300, vertical_speed_indicator: 12.4, atmospheric_density: .62, heading: 92 } },
    power: { powerplants: true, engines: true, weapons: true, coolers: true, life_support: true, sensors: true, shield_generators: true, shield_emitters: true }, shields: { level: .8, faces: [.9, .4, .7, .2] }, health: .83, master_mode: { mode: 'SCM' }, ...state } },
  weapons: { settings: { staggered_fire: true }, preset_name: 'All guns', weapons: [1, 2, 3, 4, 5, 6].map(i => ({ name: 'ESPR_BallisticCannon_S' + (i < 3 ? 4 : 3) + '_97213356090' + i, is_powered: true, ready_to_fire: i !== 6 })), countermeasures: [{ type: 1, amount: 96 }, { type: 2, amount: 0 }] }, ...more });
const foot = (state, vitals, more) => ({ connected: true, status: 'Live', perf, actor: actor({ locomotion: 1, crew_role: 0, ...contract(), ...state }, vitals), ...more });

const show = async (p, m, frame) => { const f = m.feed(frame); await p.until('a new frame to be shown', f => document.getElementById('clock').textContent === f, f); };
const open = async (p, m, screen, frame = ship()) => { m.frame = frame; await p.go(m.url + '/' + (screen ? '?' + screen : '')); await show(p, m, frame); };
const text = (p, id) => p.run(id => document.getElementById(id).textContent, id);
const panels = p => p.run(() => [...document.querySelectorAll('main:not(.hidden) > .card')].filter(e => e.getClientRects().length).map(e => e.id).sort());
const where = (p, id) => p.run(id => { const r = document.getElementById(id).getBoundingClientRect(); return [r.left, r.top, r.right, r.bottom].map(Math.round); }, id);

// What is wrong with the page as a screen: scrolling, panels outside the window or on top of each other, buttons nobody could press.
// All-in-one on a phone (the short side under 500) is the one page that scrolls, downwards only (owner, #228): its panels may go below the window.
const fitProblems = () => {
  const out = [], W = innerWidth, H = innerHeight, seen = e => e.getClientRects().length > 0, nm = e => e.id || e.textContent.trim().slice(0, 20), R = e => e.getBoundingClientRect(), outside = (r, a) => r.left < a.left - 1 || r.top < a.top - 1 || r.right > a.right + 1 || r.bottom > a.bottom + 1;
  const scrolls = Math.min(W, H) < 500 && document.body.classList.contains('scr-all'), page = document.scrollingElement;
  scrollTo(500, 500); if (scrollX || page.scrollWidth > W) out.push('the page scrolls sideways');
  if (scrolls) { if (!scrollY) out.push('the page does not scroll'); } else if (scrollY || page.scrollHeight > H) out.push('the page scrolls');
  const tall = page.scrollHeight; scrollTo(0, 0);
  const cards = [...document.querySelectorAll('main:not(.hidden) > .card')].filter(seen), all = [...document.querySelectorAll('header > .pill')].filter(seen).concat(cards), win = { left: 0, top: 0, right: W, bottom: scrolls ? tall : H };
  all.forEach((a, i) => { const r = R(a); if (outside(r, win)) out.push(nm(a) + ' sticks out of the window'); if (r.width < 40 || r.height < 20) out.push(nm(a) + ' is only ' + Math.round(r.width) + ' x ' + Math.round(r.height));
    all.slice(i + 1).forEach(b => { const q = R(b); if (Math.min(r.right, q.right) - Math.max(r.left, q.left) > 1 && Math.min(r.bottom, q.bottom) - Math.max(r.top, q.top) > 1) out.push(nm(a) + ' overlaps ' + nm(b)); }); });
  cards.forEach(c => c.querySelectorAll('button[data-act]').forEach(b => { if (!seen(b)) return; const r = R(b); if (outside(r, R(c)) || r.height < 14 || r.width < 20) out.push('the ' + b.textContent.trim() + ' button in ' + c.id + ' is cut off'); }));
  return out;
};
// Text somebody could not read: cut off by the box it is in, on top of other text, or an ellipsis after too few letters.
// Longer names may end in an ellipsis (or stop after a line) as long as the start can be read; state words, values and labels may not.
const textProblems = sel => {
  const NAMES = '.n, .sub, #ctTitle, #ctMain, #ctObj, #locName, #locPath, #locLaw, #connText, #plrText, .phd small, .newList *, .vpe *', out = [], R = e => e.getBoundingClientRect(), ink = document.createElement('canvas').getContext('2d');
  for (const card of document.querySelectorAll(sel)) { if (!card.getClientRects().length) continue;
    const lines = [], walk = document.createTreeWalker(card, NodeFilter.SHOW_TEXT);
    for (let n; (n = walk.nextNode());) { const e = n.parentElement, s = getComputedStyle(e), says = n.textContent.replace(/\s+/g, ' ').trim(); if (!says || e.closest('svg') || s.visibility === 'hidden' || !e.getClientRects().length) continue;
      const g = document.createRange(); g.selectNodeContents(n); const rects = [...g.getClientRects()].filter(r => r.width > 1), name = e.closest(NAMES), full = rects.reduce((a, r) => a + r.width, 0); let seen = 0, cut = '';
      ink.font = s.font; const m = ink.measureText(s.textTransform === 'uppercase' ? says.toUpperCase() : says);
      rects.forEach((r, i) => { const base = r.top + (r.height + m.fontBoundingBoxAscent - m.fontBoundingBoxDescent) / 2, q = { l: r.left, r: r.right, t: base - m.actualBoundingBoxAscent, b: base + m.actualBoundingBoxDescent }, was = { ...q };   // the letters themselves, not the line they stand on
        for (let a = e; a && a !== document.documentElement; a = a.parentElement) { const c = getComputedStyle(a); if (a !== document.body && (c.display === 'inline' || c.overflow === 'visible')) continue; const b = R(a); q.l = Math.max(q.l, b.left); q.r = Math.min(q.r, b.right); q.t = Math.max(q.t, b.top); q.b = Math.min(q.b, b.bottom); }
        const h = Math.max(0, q.b - q.t), w = Math.max(0, q.r - q.l), tall = was.b - was.t, wide = was.r - was.l;
        if (h < tall - 1 || !w) { if (!name || !i) cut = cut || (h && w ? 'cut ' + Math.round(100 - h / tall * 100) + ' % in height' : 'not to be seen'); return; }
        seen += w; if (wide - w > 1.5 && !name) cut = cut || 'cut ' + Math.round(wide - w) + ' px';
        lines.push({ says, e, ...q }); });
      if (!cut && name && full - seen > 1.5) { const letters = says.length * seen / full; if (letters < Math.min(says.length, 9)) cut = 'only about ' + Math.floor(letters) + ' letters'; }
      if (cut) out.push((card.id || e.closest('[id]').id) + ' "' + says.slice(0, 40) + '" ' + cut); }
    card.querySelectorAll('.ic').forEach(e => { const r = R(e); if (r.width) lines.push({ says: 'the ' + e.dataset.ic + ' icon', e, l: r.left, r: r.right, t: r.top, b: r.bottom }); });
    lines.forEach((a, i) => lines.slice(i + 1).forEach(b => { if (a.e === b.e) return; if (Math.min(a.r, b.r) - Math.max(a.l, b.l) > 2 && Math.min(a.b, b.b) - Math.max(a.t, b.t) > 1.5) out.push(card.id + ' "' + a.says.slice(0, 30) + '" lies on "' + b.says.slice(0, 30) + '"'); })); }
  return [...new Set(out)];
};
const CARDS = 'main:not(.hidden) > .card', TOP = 'header > .pill';
const DEFAULT = { '': ['cAssist', 'cControls', 'cEvents', 'cFlight', 'cFuel', 'cLamps', 'cPerf', 'cPilot', 'cPower', 'cShields', 'cWeapons'], center: ['cAssist', 'cControls', 'cFuel', 'cPerf', 'cPilot', 'cShields'],
  left: ['cContract', 'cEvents', 'cFlight', 'mPips', 'mPower', 'mShields'], right: ['cLamps', 'cWeapons', 'mMfd', 'rCm'], mfd: ['mMfd', 'mPips', 'mPower', 'mShields'] };
const FOOT = ['fCtlCard', 'fDrugCard', 'fEnvCard', 'fHealthCard', 'fHeartCard', 'fHungerCard', 'fOxyCard', 'fPerfCard', 'fStatusCard', 'fTempCard', 'fThirstCard'];

const T = [], test = (name, fn, opt) => T.push({ name: 'second screen: ' + name, page: 'second-screen.html', fn, opt });

for (const s of SCREENS) test((s || 'all-in-one') + ' fits every size', async (p, m, t) => {
  await open(p, m, s);
  for (const [w, h] of SIZES) { await p.size(w, h);
    for (const [kind, frame, want] of [['in a ship', ship(), DEFAULT[s]], ['on foot', foot(), s === '' || s === 'center' ? FOOT : DEFAULT[s]]]) {
      await show(p, m, frame); const at = w + 'x' + h + ' ' + kind;
      t.eq(await panels(p), want, at + ': the panels'); t.eq(await p.run(fitProblems), [], at); } }
});

// the ship tiles with their longest state words
const chips = () => { const f = ship({ master_mode: { mode: 'QUANTUM', spooled: true }, doors: { open_state: 2, lock_state: 1 } }); f.vehicle.state.flight.state = { is_landed: false, gear: 4, vtol: 4 }; return f; };
test('every flight tile shows its name and its state', async (p, m, t) => {
  await open(p, m, '');
  for (const [w, h] of SIZES.slice(0, 4)) { await p.size(w, h); await show(p, m, chips()); const at = w + 'x' + h;
    t.eq(await p.run(() => [...document.querySelectorAll('#shipChips > div')].map(e => e.innerText.toLowerCase().replace(/\s+/g, ' ').trim())), ['ship airborne', 'mode quantum · spooled', 'landing gear retracting', 'vtol retracting', 'lights on', 'lamp off', 'doors closed', 'door locks unlocked'], at + ': the tiles');
    t.eq(await p.run(textProblems, '#cFlight'), [], at); }
});

// ... and with every flight assist
const everything = () => { const f = chips(); f.vehicle.state.flight.settings = Object.fromEntries(['coupled', 'esp', 'g_safe', 'speed_limiter', 'cruise_mode', 'proximity_assist', 'stability', 'gravity_compensation', 'wind_compensation'].map((k, i) => ['ifcs_' + k, { enabled: true, active: i % 2 === 1 }])); return f; };
// ... and with the longest names the game has, big numbers and long state words
const LONG_GUNS = { GATS_BallisticGatling_S3: { n: 'Tarantula GT-870 Mark 3 Cannon', s: 'GT-870 Mk3' }, KLWE_LaserRepeater_S5: { n: 'CF-557 Galdereen Laser Repeater', s: 'CF-557' }, TALN_Missile_S3: { n: 'Thunderbolt III Cross Section Missile', s: 'Thunderbolt' } };
const long = f => { Object.assign(f.perf, { fps: 240, cpu: 100, gpu: 100, cpuTemp: 101, gpuTemp: 100, cpuW: 253, gpuW: 575, cpuName: 'Ryzen Threadripper PRO 7995WX', gpuName: 'GeForce RTX 4070 Ti SUPER', ramUsed: 128, ramTotal: 192 });
  Object.assign(f.actor.vitals, { heart_rate: 187, body_temperature: { current: 38.6 }, pressure: 12.34, health: vital(100) }); f.actor.environment = { external_temperature: -273, ambient_radiation_rate: 1234.5 };
  Object.assign(f.actor.state, { uec_balance: 1234567890, crime_stat: 5, location: { hierarchy: [{ display_name: 'Stanton System' }, { display_name: 'microTech' }, { display_name: 'Shubin Mining Facility SMCa-8' }], jurisdiction: { display_name: 'microTech Protection Services' }, armistice_zone: true } },
    contract({ title: 'Veteran Rank - Eliminate the Nine Tails Boss at Shubin Mining Facility SMCa-8', giver_name: 'microTech Protection Services', current_objective: { text: 'Defend the comm array from the incoming waves of hostiles until the upload of the data is complete' }, objectives_completed: 11, objectives_total: 12, ends_at_unix_ms: Date.now() + 86e6 }));
  return { ...f, contract_main: 'Eliminate every hostile inside Shubin Mining Facility SMCa-8 and its surroundings', contract_hostiles: { down: 27, left: 13 } }; };
const longShip = () => { const f = everything(), s = f.vehicle.state, i = s.flight.instruments; f.perf = { ...f.perf }; Object.assign(s, { name: 'AEGS_Hammerhead_Best_In_Show_Edition_2949_973048174189', class_name: 'AEGS_Hammerhead_Best_In_Show_Edition_2949', annunciators: { pwr: 5, wpn: 3, thr: 5, shld: 5, cool: 3, qdrv: 5, radr: 5, prox: 3, hit: 5, misl: 5 }, shields: { level: 1, faces: [1, 1, 1, 1] }, quantum_travel: { spool_ratio: 1, calibration_ratio: .5 }, health: 1 });
  Object.assign(i, { speed: 1234, altitude: -9876, radar_altitude: 9876, heading: 359, vertical_speed_indicator: -1234.5, g_meter: { current: -12.4, max: 14.5 }, atmospheric_density: 12.34, hydrogen_fuel: 1, boost: { reserves: 1, engaged: true, output: 1 } });
  f.weapons = { settings: { staggered_fire: true }, preset_name: 'Gimballed laser repeaters', weapons: [1, 2, 3, 4, 5, 6, 7, 8].map(i => ({ name: (i < 5 ? 'GATS_BallisticGatling_S3' : i < 7 ? 'KLWE_LaserRepeater_S5' : 'TALN_Missile_S3') + '_97213356090' + i, is_powered: true, ready_to_fire: i !== 6 })), countermeasures: [{ type: 1, amount: 128 }, { type: 2, amount: 128 }] }; return long(f); };
const longFoot = () => { const f = foot(); f.perf = { ...f.perf }; f.actor.environment = {}; return long(f); };
// #228 (owner): on a phone All-in-one scrolls, so nothing in it has to be smaller than 12; tablets and the split screens stay one screen
const small = sel => [...document.querySelectorAll(sel)].flatMap(card => { const out = [], walk = document.createTreeWalker(card, NodeFilter.SHOW_TEXT);
  for (let n; (n = walk.nextNode());) { const e = n.parentElement, s = getComputedStyle(e), size = parseFloat(s.fontSize), says = n.textContent.trim();
    if (says && !e.closest('svg') && s.visibility !== 'hidden' && e.getClientRects().length && size && size < 11.9) out.push((card.id || e.closest('[id]').id) + ' "' + says.slice(0, 30) + '" is ' + size.toFixed(1) + ' px'); }
  return out; });
test('all-in-one on a phone: it scrolls and no text is smaller than 12', async (p, m, t) => {
  await open(p, m, '');
  for (const [w, h] of [[390, 844], [360, 740], [844, 390]]) { await p.size(w, h); for (const [kind, frame] of [['in a ship', ship], ['with long names', longShip], ['on foot', foot], ['on foot, long names', longFoot]]) {
    await show(p, m, frame()); const at = w + 'x' + h + ' ' + kind;
    t.eq(await p.run(fitProblems), [], at); t.eq(await p.run(textProblems, CARDS + ', ' + TOP), [], at); t.eq(await p.run(small, CARDS + ', ' + TOP), [], at + ': text under 12'); } }
  await p.size(600, 1006); await show(p, m, ship()); t.eq(await p.run(() => document.scrollingElement.scrollHeight <= innerHeight), true, 'a 600-wide tablet stays one screen');
});
test('everything can be read on a phone', async (p, m, t) => {
  await p.size(390, 844); await open(p, m, '');
  for (const [what, frame, assists] of [['a fighter', ship(), ['Coupled ON', 'ESP ON', 'G-Safe ON', 'Speed Limiter N/A', 'Cruise Control N/A', 'Proximity Assist OFF', 'Stability N/A', 'Gravity N/A', 'Wind N/A']], ['a ship with everything', everything(), ['Coupled', 'ESP', 'G-Safe', 'Speed Limiter', 'Cruise Control', 'Proximity Assist', 'Stability', 'Gravity', 'Wind']]]) {
    await show(p, m, frame); t.eq(await p.run(fitProblems), [], what); t.eq(await p.run(textProblems, CARDS), [], what);
    const seen = sel => p.run(sel => [...document.querySelectorAll(sel)].filter(e => e.getClientRects().length).map(e => [...e.querySelectorAll('b, em')].filter(x => x.getClientRects().length).sort((a, b) => a.tagName < b.tagName ? -1 : 1).map(x => x.textContent).join(' ')), sel);
    t.eq((await seen('#power > div')).map(x => x.split(' ')[0]), ['Power', 'Engines', 'Weapons', 'Shields', 'Cooler', 'Radar', 'Life'], what + ': the power systems'); const l = await seen('#assists > div'); t.eq(assists[0].includes(' ') ? l : l.map(x => x.replace(/ (ON|OFF)$/, '')), assists, what + ': the flight assists it has'); }
});

for (const s of SCREENS) test((s || 'all-in-one') + ': no text is cut off or covered', async (p, m, t) => {
  Object.assign(m.names, LONG_GUNS); await open(p, m, s, longShip());
  for (const [w, h] of SIZES) { await p.size(w, h); for (const [kind, frame] of [['in a ship', ship], ['with long names', longShip], ['on foot', foot], ['on foot, long names', longFoot]]) {
    if (/foot/.test(kind) && s !== '' && s !== 'center') continue; await show(p, m, frame()); await p.until('the names of the guns', () => [...document.querySelectorAll('#weapons .n')].every(e => !/GATS|KLWE|TALN|Gatling/.test(e.title))); await show(p, m, frame());
    const at = w + 'x' + h + ' ' + kind; t.eq(await p.run(textProblems, CARDS + ', ' + TOP), [], at); if (/long/.test(kind)) t.eq(await p.run(fitProblems), [], at); } }
});

test('a trend leaves a gap where readings stopped (design guide: missing data is a gap)', async (p, m, t) => {
  await open(p, m, '');
  const starts = await p.run(() => {
    const real = Date.now, host = document.createElement('div'); let now = 1e12; Date.now = () => now; document.body.appendChild(host);
    try {
      const up = vpEl({ type: 'trend', rect: [0, 0, 1, 1], bind: 'perf.gaptest', span: 60 }, host), at = (s, v) => { now = 1e12 + s * 1000; up({ perf: { gaptest: v } }); };
      const lines = () => (host.querySelector('path.vptrend').getAttribute('d').match(/M/g) || []).length;
      at(0, 10); at(1, 20); at(2, 15); const unbroken = lines(); at(12, 30); at(13, 25);
      return [unbroken, lines()];
    } finally { Date.now = real; host.remove(); }
  });
  t.eq(starts, [1, 2], 'one line while readings come every second, a second line after a 10 s pause');
});

test('values in a ship', async (p, m, t) => {
  await open(p, m, '');
  for (const [id, want] of Object.entries({ speed: '200', speedKmh: '720 km/h', alt: '2400', heading: '92°', compass: 'E', vH: '74%', vQ: '91%', vB: '60%', nB: 'recharging', decoy: '96', noise: '0', wFire: 'Staggered', powerSub: '7 of 7 on', plrText: 'Seated · Pilot', connText: 'Live', smText: 'Connected', locName: 'Lorville', locPath: 'Stanton › Hurston', locLaw: 'armistice · Hurston Dynamics', uec: '1,234,567 aUEC', shState: 'online', shLevel: '80%', vHealth: '96%' })) t.eq(await text(p, id), want, id);
  t.eq(await p.run(() => [0, 1, 2, 3].map(i => document.getElementById('shF' + i).innerText.replace(/\s+/g, ' '))), ['Front 90%', 'Left 70%', 'Right 20%', 'Rear 40%'], 'the shield faces (the game sends front, back, left, right)');
  t.eq(await p.run(() => [...document.querySelectorAll('#lamps .lamp')].filter(e => /minor|major/.test(e.className)).map(e => e.title)), ['Radar: Warning', 'Missile lock: Critical'], 'the lamps that warn');
  t.eq(await p.until('real weapon names', () => { const l = [...document.querySelectorAll('#weapons .weapon')].map(e => e.querySelector('.sz').textContent + ' ' + e.querySelector('.n').title + ' ' + e.querySelector('.st').textContent); return /Deadbolt/.test(l[0]) && [l[0], l[5], l.length]; }), ['S4 Deadbolt IV Cannon ready', 'S3 ESPR Ballistic Cannon S3 powered', 6], 'the weapon rows');
  t.eq(await p.run(() => ['fps', 'cpu', 'gpuT', 'vRam', 'uRam'].map(k => document.querySelector('#cPerf [data-p=' + k + ']').textContent)), ['118', '41', '61', '38', '/64 GB'], 'performance');
  t.eq(await p.run(() => [...document.querySelectorAll('#assists > div')].filter(e => e.className === 'na').length), 5, 'assists this ship does not have');
  // the game leaves fields out: engines off, no hydrogen; and a different number of shield faces
  const off = ship({ power: { powerplants: true }, shields: { level: .5, faces: [.5] } }); delete off.vehicle.state.flight.instruments.hydrogen_fuel; delete off.vehicle.state.flight.instruments.quantum_fuel; off.weapons.weapons = [];
  await show(p, m, off); t.eq([await text(p, 'vH'), await text(p, 'nH'), await text(p, 'nQ'), await text(p, 'shState'), await text(p, 'shSub')], ['74%', 'last seen', 'last seen', 'offline', 'bubble shield'], 'engines and shields off');
  t.eq(await text(p, 'weapons'), 'No weapons reported.', 'no weapons');
  const jump = ship({ quantum_travel: { spool_ratio: 1, calibration_ratio: .5 }, master_mode: { mode: 'NAVIGATION', spooled: true }, shields: { level: 1, faces: [1, .5] } }); jump.vehicle.state.flight.instruments.altitude = 25000; jump.vehicle.state.flight.instruments.hydrogen_fuel = .05; jump.vehicle.state.flight.state = { is_landed: true, gear: 3 };
  await show(p, m, jump); t.eq([await text(p, 'nQ'), await text(p, 'alt') + await text(p, 'altUnit'), await text(p, 'nH'), await text(p, 'shSub')], ['calibrating 50%', '25.0km', 'nearly empty', 'front / back'], 'a jump, high up, short of fuel');
  t.ok((await text(p, 'shipChips')).includes('ModeNAV · Spooled') && (await text(p, 'shipChips')).includes('ShipLanded'), 'the ship tiles: ' + await text(p, 'shipChips'));
  await show(p, m, ship({}, { game: { state: 'FRONT_END' } })); t.eq(await text(p, 'connText'), 'Main menu', 'at the main menu');
  await show(p, m, ship({}, { game: { state: 2 } })); t.eq(await text(p, 'connText'), 'Loading', 'while loading');
});

test('values on foot', async (p, m, t) => {
  await open(p, m, '', foot()); const words = ks => p.run(ks => ks.map(k => document.getElementById(k).textContent), ks);
  t.eq(await words(['fHealth', 'fwHealth', 'fwHunger', 'fwThirst', 'fwOxy', 'fHeart', 'fwHeart', 'fwBody', 'fwOut', 'fwGrav', 'fwAir', 'fwPress', 'fLoco', 'fUec', 'plrText']), ['96%', 'healthy', 'fed', 'hydrated', 'OK', '72bpm', 'resting', 'normal', 'mild', 'normal', 'breathable', 'normal', 'On foot', '1,234,567', 'On foot'], 'a healthy player');
  const eva = foot({ locomotion: 2, crime_stat: 3 }, { heart_rate: 155, body_temperature: { current: 34 }, gravity: 0, pressure: 0 }); eva.actor.environment = { external_temperature: -60, ambient_radiation_rate: 2 };
  await show(p, m, eva); t.eq(await words(['fwHeart', 'fwBody', 'fwOut', 'fwGrav', 'fwAir', 'fwRad', 'fwPress', 'fLoco', 'fwLoco']), ['high', 'cold', 'freezing', 'zero g', 'helmet', 'exposed', 'vacuum', 'EVA', 'in space'], 'out in space');
  t.ok((await text(p, 'locLaw')).startsWith('CrimeStat 3'), 'CrimeStat comes first');
  await show(p, m, ship()); t.eq(await panels(p), DEFAULT[''], 'getting in a ship brings the ship panels back');
});

test('the four pills at the top are the same size', async (p, m, t) => {
  const sizes = () => p.run(() => [...new Set([...document.querySelectorAll('header > .pill')].map(e => e.getBoundingClientRect()).filter(r => r.width).map(r => Math.round(r.width) + 'x' + Math.round(r.height)))]);
  for (const s of ['', 'center', 'left']) { await open(p, m, s, foot()); for (const [w, h] of [[1180, 820], [600, 1006], [390, 844]]) { await p.size(w, h); t.eq((await sizes()).length, 1, (s || 'all-in-one') + ' ' + w + 'x' + h + ': ' + await sizes()); } }
});

test('the Performance numbers keep clear of the edge of their tile', async (p, m, t) => {
  const tight = () => p.run(() => [...document.querySelectorAll('main:not(.hidden) .pgrid > div:not(.phd) > b')].filter(b => b.getClientRects().length && b.parentNode.clientWidth).filter(b => { const r = document.createRange(); r.selectNodeContents(b); const a = r.getBoundingClientRect(), c = b.parentNode.getBoundingClientRect(); return a.left < c.left + 1 || a.right > c.right - 1; }).map(b => b.textContent));
  await open(p, m, 'center', ship()); await p.size(1180, 820);
  for (const [f, what] of [[ship(), 'in a ship'], [foot(), 'on foot'], [longShip(), 'in a ship, big numbers'], [longFoot(), 'on foot, big numbers']]) { await show(p, m, f); t.eq(await tight(), [], what); }
});

test('drug level', async (p, m, t) => {
  const card = async (vitals) => { await show(p, m, foot({}, vitals)); return [await text(p, 'fDrug'), await p.run(() => document.querySelectorAll('#fbDrug i.full').length), await p.run(() => document.getElementById('fDrugCard').classList.contains('low'))]; };
  await open(p, m, '', foot());
  t.eq(await card({}), ['Sober', 0, false], 'the game leaves out a zero');
  t.eq(await card({ intoxication_level: 1 }), ['Mild', 1, false], 'one step');
  t.eq(await card({ intoxication_level: 2 }), ['Intoxicated', 2, false], 'two steps');
  t.eq(await card({ intoxication_level: 3 }), ['Overdosed', 3, true], 'an overdose flashes');
  const off = foot(); delete off.actor; await show(p, m, off); t.eq(await text(p, 'fDrug'), '—', 'no player data');
});

test('flashing is smooth and never starts over', async (p, m, t) => {
  const fl = () => p.run(() => document.getAnimations().filter(a => a.animationName === 'flash').map(a => [a.startTime, a.effect.getTiming().duration, getComputedStyle(a.effect.target).animationTimingFunction].join(' ')));
  await open(p, m, ''); const f = ship(); f.vehicle.state.flight.state.gear = 3; f.vehicle.state.annunciators = { pwr: 5 }; f.actor.vitals.health = vital(10);
  await show(p, m, f); const one = await fl(); t.ok(one.length >= 3, 'lamp, landing gear and health flash: ' + one.length); t.eq([...new Set(one)], ['0 700 ease-in-out'], 'all together, smooth');
  await show(p, m, f); t.eq(await fl(), one, 'the next message does not restart them');
});

test('low vitals alert', async (p, m, t) => {
  const red = (p, sel) => p.run(sel => [...document.querySelectorAll(sel)].filter(e => { const b = document.createElement('b'); b.style.color = getComputedStyle(e).getPropertyValue('--bad'); document.body.append(b); const bad = getComputedStyle(b).color; b.remove(); const s = getComputedStyle(e); return s.backgroundColor === bad && s.animationName !== 'none'; }).map(e => e.textContent.replace(/\s+/g, ' ').trim()), sel);
  await open(p, m, ''); t.eq(await red(p, '.vt'), [], 'nothing flashes at first');
  const f = ship(); Object.assign(f.actor.vitals, { health: vital(20), oxygen: vital(.1, 1), hunger: vital(24), thirst: vital(25) }); await show(p, m, f);
  t.eq(await red(p, '.vt'), ['Health20%', 'Oxygen10%', 'Hunger24%'], 'under 25 % flashes red, 25 % does not');
  const gear = ship(); gear.vehicle.state.flight.state.gear = 3; await show(p, m, gear); t.eq(await red(p, '#shipChips > div'), ['Landing GearDeployed'], 'landing gear down in the air');
  await show(p, m, foot({}, { health: vital(60), thirst: vital(10) })); t.eq(await red(p, '#footView .vital'), ['Thirst 10%dehydrated'], 'on foot'); t.eq(await text(p, 'fwHealth'), 'healthy', 'health at 60 %');
  await show(p, m, foot({}, { health: vital(40) }, { events: [{ type: 6 }] })); t.eq([await text(p, 'fwHealth'), await text(p, 'fLoco')], ['downed', 'Downed'], 'downed');
  await show(p, m, foot({}, { health: vital(0) }, { events: [{ type: 2 }] })); t.eq([await text(p, 'fwHealth'), await text(p, 'fwLoco')], ['dead', 'respawn'], 'dead');
  await show(p, m, foot({}, { health: vital(100) }, { events: [{ type: 2 }, { type: 6 }] })); t.eq([await text(p, 'fwHealth'), await red(p, '#footView .vital')], ['healthy', []], 'back at full health after a respawn');
});

test('offline is black', async (p, m, t) => {
  await p.size(600, 1006); await open(p, m, 'left', { connected: false, status: 'The game is not running' });
  const look = () => p.run(() => ({ back: getComputedStyle(document.body).backgroundColor + getComputedStyle(document.documentElement).backgroundColor + getComputedStyle(document.body).backgroundImage, cards: [...document.querySelectorAll('.card')].filter(e => e.getClientRects().length).length, says: [...document.querySelectorAll('header > *')].filter(e => e.getClientRects().length).map(e => e.innerText.replace(/\s+/g, ' ').trim().toLowerCase()) }));
  const black = 'rgb(0, 0, 0)rgb(0, 0, 0)none'; t.eq(await look(), { back: black, cards: 0, says: ['starmaster connected', 'star citizen offline', 'customise'] }, 'no game');
  await p.click('#connPill'); t.eq(await text(p, 'connText'), 'The game is not running', 'tapping the pill says why');
  await show(p, m, ship()); t.eq(await panels(p), DEFAULT.left, 'the panels come back with the game');
  await p.until('the pill to say Live', () => document.getElementById('connText').textContent === 'Live');
  m.layouts = { _theme: 'kawaii' }; await open(p, m, 'left', { connected: false }); t.eq((await look()).back, black, 'black with another theme too');
  await p.cov(); await p.click('#dzOpen'); await p.until('the Screen Designer', () => location.search === '?left&design' && document.querySelectorAll('.dz').length); t.eq(await p.run(() => document.querySelectorAll('.dz').length), 6, 'Customise opens the designer without the game');
});

test('reconnects by itself', async (p, m, t) => {
  await open(p, m, 'left'); const before = m.streams(); m.silent = true;   // the tablet slept: the stream stays open but nothing comes
  await p.until('Reconnecting', () => document.getElementById('smText').textContent === 'Reconnecting'); t.ok(await p.run(() => document.body.classList.contains('dark')), 'black while there is no link'); t.eq(await text(p, 'connText'), '—', 'the game state is not known');
  await p.until('a new stream', () => new Promise(r => setTimeout(() => r(true), 50))); t.ok(m.streams() > before, 'the page opened a new stream');
  m.silent = false; await show(p, m, ship()); t.eq([await text(p, 'smText'), await text(p, 'connText'), (await panels(p)).length], ['Connected', 'Live', 6], 'live again without a reload');
  m.silent = true; m.dropStreams(); await p.until('Reconnecting after a dropped link', () => document.getElementById('smText').textContent === 'Reconnecting'); m.silent = false; await show(p, m, ship()); t.eq(await text(p, 'smText'), 'Connected', 'and after a dropped link');
});

test('a StarMaster update reloads the page once', async (p, m, t) => {
  await open(p, m, ''); await p.run(() => { window.old = true; }); m.version = NEWER; m.frame = ship();
  await p.until('the page to reload', () => !window.old && document.readyState === 'complete'); await show(p, m, ship()); await p.run(() => { window.old = true; }); for (let i = 0; i < 3; i++) await show(p, m, ship()); t.ok(await p.run(() => window.old), 'it stays put after that');
});

test('contract panel', async (p, m, t) => {
  await p.size(600, 1006); await open(p, m, 'left'); const seen = () => p.run(() => { const c = document.getElementById('cContract'), v = id => { const e = document.getElementById(id); return e.getClientRects().length ? e.innerText.replace(/\s+/g, ' ').trim() : ''; }; return [v('ctGiver'), v('ctTitle'), v('ctMain'), v('ctObj'), v('ctDone').toLowerCase(), v('ctTime').toLowerCase()]; });
  const with_ = (c, more) => ship({}, { actor: actor(c), ...more });
  let s = await seen(); t.eq(s.slice(0, 5), ['Crusader Security', 'Eliminate the Nine Tails', 'Eliminate Hostiles at Daymar', 'Hostiles Remaining', '1 of 4 steps done'], 'title, giver, main objective, objective, steps'); t.ok(/^2h 0[45]m left$/.test(s[5]), 'time left: ' + s[5]);
  await show(p, m, ship({}, { contract_hostiles: { down: 3 } })); t.eq((await seen())[3], 'Hostiles Remaining 3 killed', 'how many are down');
  await show(p, m, ship({}, { contract_hostiles: { down: 3, left: 2 } })); t.eq((await seen())[3], 'Hostiles Remaining 2 left', 'how many are left, once known');
  await show(p, m, ship({}, { contract_hostiles: { down: 5, left: 0 } })); t.eq((await seen())[3], 'Hostiles Remaining 0 left', 'none left');
  t.ok(await p.run(() => { const r = document.querySelector('#ctObj strong').getBoundingClientRect(), b = document.getElementById('ctBox').getBoundingClientRect(); return r.bottom <= b.bottom && r.right <= b.right && document.elementFromPoint(r.left + 2, r.top + r.height / 2).closest('#ctObj'); }), 'the count can be seen');
  const time = async ms => { await show(p, m, with_(contract({ ends_at_unix_ms: ms && Date.now() + ms }))); return p.run(() => { const e = document.getElementById('ctTime'); return [e.textContent.replace(/\d+s/, 'Ns'), e.className]; }); };
  t.eq(await time(600500), ['10m Ns left', 'stw warn'], 'under 15 minutes'); t.eq(await time(125000), ['2m Ns left', 'stw bad'], 'under 5 minutes'); t.eq(await time(-1000), ['Time is up', 'stw bad'], 'time is up'); t.eq((await time(0))[0], '', 'no time limit');
  await show(p, m, with_(contract({ objectives_completed: 4 }), { contract_main: undefined })); s = await seen(); t.eq([s[2], s[4]], ['', '4 of 4 steps done'], 'all steps done, no main objective');
  await show(p, m, with_({ tracked_contract: { revision: 2 } }, { contract_main: undefined })); t.eq((await seen())[1], 'Waiting for the contract\'s details', 'details not here yet');
  await show(p, m, with_({}, { contract_main: undefined })); t.eq((await seen()).slice(0, 4), ['', 'No contract tracked', '', 'Track one in your mobiGlas and it shows here.'], 'no contract');
});

test('themes', async (p, m, t) => {
  await open(p, m, ''); const look = () => p.run(() => ['--bg', '--card', '--text', '--accent'].map(k => getComputedStyle(document.documentElement).getPropertyValue(k).trim()).join()), orchid = await look();
  // how well the text stands out from a panel over the page's background
  const contrast = () => p.run(() => { const c = document.createElement('canvas').getContext('2d', { willReadFrequently: true }), s = getComputedStyle(document.documentElement), v = k => s.getPropertyValue(k), px = l => { c.clearRect(0, 0, 1, 1); l.forEach(k => { c.fillStyle = v(k); c.fillRect(0, 0, 1, 1); }); return [...c.getImageData(0, 0, 1, 1).data]; }, lum = d => d.slice(0, 3).map(x => (x /= 255) <= .04045 ? x / 12.92 : ((x + .055) / 1.055) ** 2.4).reduce((a, x, i) => a + x * [.2126, .7152, .0722][i], 0), a = lum(px(['--bg', '--card'])), b = lum(px(['--bg', '--card', '--text'])); return (Math.max(a, b) + .05) / (Math.min(a, b) + .05); });
  await p.click('#viewLink'); const ids = await p.run(() => [...document.querySelectorAll('#thGrid button')].map(b => b.dataset.th)); t.ok(ids.length > 3 && ids[0] === 'orchid', 'a choice of themes: ' + ids); const looks = new Map();
  for (const id of ids.slice(1).concat('orchid')) {
    const n = m.sent('/api/layouts').length; await p.click('#thGrid button[data-th="' + id + '"]'); await p.until(id + ' to be the current one', id => [...document.querySelectorAll('#thGrid .cur')].map(b => b.dataset.th).join() === id, id);
    for (let i = 0; i < 750 && m.sent('/api/layouts').length === n; i++) await new Promise(r => setTimeout(r, 20));
    const l = await look(), r = m.sent('/api/layouts').pop(); t.ok(!looks.has(l), id + ' looks like ' + looks.get(l)); looks.set(l, id); t.eq([r && r.header, r && JSON.parse(r.body)._theme], ['layouts', id], id + ' is saved for every screen'); const c = await contrast(); t.ok(c >= 4.5, id + ': text is hard to read (contrast ' + c.toFixed(1) + ')');
  }
  t.eq(await look(), orchid, 'Orchid is back as it was');
  for (const id of ids.slice(1)) { m.layouts = { _theme: id }; await open(p, m, 'right'); await p.until('the saved theme', o => getComputedStyle(document.documentElement).getPropertyValue('--bg') + '' && document.querySelector('#thGrid .cur').dataset.th === o, id); t.eq(looks.get(await look()), id, 'a saved ' + id + ' shows on another screen'); t.eq(await p.run(fitProblems), [], id); }
  for (const bad of ['no-such-theme', 7, null]) { m.layouts = { _theme: bad }; await open(p, m, 'right'); await p.until('Orchid instead of ' + bad, () => document.querySelector('#thGrid .cur').dataset.th === 'orchid'); t.eq(await look(), orchid, 'Orchid instead of ' + bad); }
});

test('the power card shows the systems without a switch', async (p, m, t) => {
  const seen = () => p.run(() => [...document.querySelectorAll('#pwrInfo > div')].map(e => e.innerText.replace(/\s+/g, ' ').toUpperCase() + (e.className ? ' *' : ''))), at = async (power, state) => { await show(p, m, ship({ power, quantum_travel: state && { state } })); return seen(); };
  await open(p, m, 'left'); t.eq(await at({ coolers: true, life_support: true }, 'IDLE'), ['QUANTUM ON *', 'RADAR OFF', 'LIFE SUPPORT ON *', 'COOLERS ON *'], 'what the game leaves out is off');
  t.eq(await at({ sensors: true }, 'OFF'), ['QUANTUM OFF', 'RADAR ON *', 'LIFE SUPPORT OFF', 'COOLERS OFF'], 'the drive is off');
  t.eq([(await at({}, 'TRAVELING'))[0], (await at({}, 'COOLDOWN'))[0], (await at({}, 'UNSPECIFIED'))[0], (await at({}, undefined))[0]], ['QUANTUM TRAVEL *', 'QUANTUM COOLDOWN *', 'QUANTUM —', 'QUANTUM —'], 'what the drive is doing');
  t.eq(await at(undefined, undefined), ['QUANTUM —', 'RADAR —', 'LIFE SUPPORT —', 'COOLERS —'], 'nothing sent');
  const drive = async q => { await show(p, m, ship({ quantum_travel: q })); return p.run(() => document.querySelector('#nQ').textContent); };
  t.eq([await drive({ state: 'IDLE', spool_ratio: .4 }), await drive({ state: 'IDLE', spool_ratio: 1, calibration_ratio: .5 }), await drive({ state: 'ALIGNING' }), await drive({ state: 'IDLE', spool_ratio: 1, calibration_ratio: 1 }), await drive({ state: 'TRAVELING', spool_ratio: 1, calibration_ratio: 1 }), await drive({ state: 'TRAVELING' }), await drive({ state: 'COOLDOWN', spool_ratio: 1, calibration_ratio: 1 }), await drive({ state: 'IDLE' })],
    ['spooling 40%', 'calibrating 50%', 'aligning', 'ready to jump', 'in quantum', 'in quantum', 'cooling down', 'ok'], 'the Quantum row says what the drive is doing, also during the jump itself');
  t.eq(await p.run(() => document.querySelectorAll('#pwrInfo button').length), 0, 'they are not buttons');
});

test('a save does not reload the page it was done on', async (p, m, t) => {
  await open(p, m, ''); const stays = async what => { for (let i = 0; i < 4; i++) await show(p, m, ship()); t.ok(await p.run(() => window.old), what); }, follows = async (what, sel) => { await p.until(what, sel => !window.old && document.readyState === 'complete' && document.querySelector(sel), sel); await p.run(() => { window.old = true; }); await stays('it stays put after that'); };
  await p.run(() => { window.old = true; }); await p.click('#viewLink'); const pick = async id => { const n = m.sent('/api/layouts').length; await p.click('#thGrid button[data-th=' + id + ']'); for (let i = 0; i < 750 && m.sent('/api/layouts').length === n; i++) await new Promise(r => setTimeout(r, 20)); };
  let answer; m.slowSave = new Promise(r => answer = r); await pick('polaris'); await stays('the news of the save came before the answer'); answer(); m.slowSave = null; await stays('and then the answer');
  m.sameStamp = true; await pick('dusk'); await stays('the answer came first'); m.stamp++; await stays('and then the news'); m.sameStamp = false;
  await pick('aurora'); await pick('polaris'); await stays('two picks after each other');
  let read; m.slowRead = new Promise(r => read = r); const reads = m.sent('/api/layouts', 'GET').length; await pick('dusk'); for (let i = 0; i < 750 && m.sent('/api/layouts', 'GET').length === reads; i++) await new Promise(r => setTimeout(r, 20));
  await pick('polaris'); await new Promise(r => setTimeout(r, 300)); m.slowRead = null; read(); await stays('a pick while the page reads what the one before it saved'); t.eq(m.layouts._theme, 'polaris', 'the last pick counts');
  m.layouts = { ...m.layouts, _theme: 'aurora' }; m.stamp++; await follows('a theme picked on another screen', '#thGrid .cur[data-th=aurora]');
  m.layouts = { '': { pages: [{ id: 'ship', when: 'ship', view: 'shipView', land: { cols: 1, rows: [1] }, panels: [['cFuel', [1, 1, 1, 1]]] }] } }; m.stamp++; await follows('a layout saved on another screen', '#shipView > .card:only-of-type'); t.eq(await panels(p), ['cFuel'], 'that layout');
});

test('saved layouts that cannot be read are asked for again', async (p, m, t) => {
  const mine = { '': { pages: [{ id: 'ship', when: 'ship', view: 'shipView', land: { cols: 1, rows: [1] }, panels: [['cFuel', [1, 1, 1, 1]]] }] }, left: { pages: [] }, _theme: 'dusk' }, asked = () => m.sent('/api/layouts', 'GET'), wait = async n => { for (let i = 0; i < 750 && asked().length < n; i++) await new Promise(r => setTimeout(r, 20)); };
  m.layouts = mine; m.refuse['/api/layouts'] = 'busy'; await open(p, m, ''); await p.click('#viewLink'); await p.click('#thGrid button[data-th=polaris]'); await wait(3);
  const at = asked().map(r => r.at); t.ok(at.length === 3 && at[1] - at[0] > 900 && at[2] - at[1] > 1800, 'asked again after a second, then two: ' + at.map(x => x - at[0])); t.eq(m.sent('/api/layouts').length, 0, 'nothing is saved over layouts the page has not seen');
  t.eq(await panels(p), DEFAULT[''], 'the default until then'); m.refuse = {}; await p.until('the saved layout', () => document.querySelectorAll('#shipView > .card').length === 1);
  await p.until('the theme that was picked', () => document.querySelector('#thGrid .cur').dataset.th === 'polaris'); for (let i = 0; i < 750 && !m.sent('/api/layouts').length; i++) await new Promise(r => setTimeout(r, 20)); t.eq(m.layouts, { ...mine, _theme: 'polaris' }, 'the pick is saved, the layouts are kept'); const n = asked().length; for (let i = 0; i < 4; i++) await show(p, m, ship()); t.ok(asked().length <= n + 1, 'no more asking');
  m.refuse['/api/layouts'] = 'busy'; await p.go(m.url + '/?center&design'); await p.until('a word about waiting', () => /Waiting for the saved layouts/.test(document.body.innerText)); t.eq(await p.run(() => document.querySelectorAll('.dz').length), 0, 'the designer waits for the saved layouts'); m.refuse = {}; await p.until('the designer', () => document.querySelectorAll('.dz').length === 6 && document.querySelectorAll('#dzBar').length === 1);
});

test('screen setup', async (p, m, t) => {
  await open(p, m, ''); await p.click('#viewLink'); await p.cov(); await p.click('#scrMenu a[data-scr=right]'); await p.until('the right screen', () => location.search === '?right' && document.readyState === 'complete');
  await open(p, m, ''); t.eq(await panels(p), DEFAULT.right, 'the choice is remembered on this device'); t.eq(await p.run(() => document.getElementById('viewLink').textContent), 'Right', 'its name is in the header');
  await open(p, m, 'centre'); t.eq(await panels(p), DEFAULT.center, 'the address wins, also spelled "centre"');
  await p.click('#viewLink'); await p.mouse('mousePressed', 5, 5); await p.mouse('mouseReleased', 5, 5); t.ok(await p.run(() => document.getElementById('scrMenu').classList.contains('hidden')), 'a tap beside the menu closes it');
});

test('control buttons', async (p, m, t) => {
  const quiet = () => p.until('the last press to be answered', () => !document.querySelector('.controls .sent, .controls .fail'));
  const press = async (sel, want) => { const n = m.sent('/api/press').length; await p.click(sel); await p.until(sel + ' to say sent', sel => document.querySelector(sel).classList.contains('sent'), sel); const l = m.sent('/api/press').slice(n); t.eq(l.map(r => r.id), want, sel); t.ok(l.every(r => r.header === 'press'), sel + ' sends StarMaster\'s header'); };
  for (const s of SCREENS) { await open(p, m, s); const acts = await p.run(() => [...document.querySelectorAll('main:not(.hidden) .controls button[data-act]:not([data-mfd])')].filter(b => b.getClientRects().length).map(b => b.dataset.act)); t.ok(acts.length >= (s === 'right' ? 2 : 8), (s || 'all-in-one') + ' has its buttons: ' + acts);
    for (const a of acts) await press('main:not(.hidden) button[data-act=' + a + ']', [a]); }
  await press('#mMfd button[data-mfd="2"][data-act=mfd_scanning]', ['mfd_sel2', 'mfd_scanning']); await press('#mMfd button[data-mfd="3"][data-act=mfd_shields]', ['mfd_sel3', 'mfd_self_status', 'mfd_prev']);
  m.press = id => id.startsWith('mfd_sel') ? 'no key' : null; await quiet(); await press('#mMfd button[data-mfd="1"][data-act=mfd_comms]', ['mfd_sel1', 'mfd_comms']); m.press = () => null;
  await p.click('#mMfd [data-mfdn="1"]'); t.eq(await p.run(() => document.querySelectorAll('#mMfd .mfdcol').length), 4, 'a fourth MFD'); await p.click('#mMfd [data-mfdn="1"]'); t.eq(await text(p, 'mfdN'), '4', 'four is the most');
  await open(p, m, 'mfd'); t.eq(await p.run(() => document.querySelectorAll('#mMfd .mfdcol').length), 4, 'the number of MFDs is remembered');
  await open(p, m, 'center'); await quiet(); m.press = () => "Star Citizen isn't the active window"; await p.click('#cControls button[data-act=gear]');
  t.eq(await p.until('the refusal', () => { const b = document.querySelector('#cControls button[data-act=gear]'); return b.classList.contains('fail') && document.querySelector('#cControls .ctlMsg').textContent; }), "Star Citizen isn't the active window", 'a refusal says why');
  m.refuse['/api/press'] = 'refused'; await quiet(); await p.click('#cControls button[data-act=doors]'); await p.until('a failure to show', () => /refused/.test(document.querySelector('#cControls .ctlMsg').textContent));
  t.eq(await p.run(() => ['gear', 'lights', 'doors', 'lamp'].map(a => document.querySelector('#cControls button[data-act=' + a + '] em').textContent)), ['retracted', 'on', 'closed · locked', 'off'], 'the state under each button');
  await open(p, m, '', foot()); m.refuse = {}; m.press = () => null; for (const a of ['visor', 'flashlight', 'helmet']) await press('#fCtlCard button[data-act=' + a + ']', [a]);
});

// ---- Screen Designer
const middle = (p, name) => p.until('the ' + name + ' panel in the designer', name => { const e = [...document.querySelectorAll('.dz')].find(e => e.querySelector('span').textContent === name); if (!e) return null; const r = e.getBoundingClientRect(); return [r.left + r.width / 2, r.top + r.height / 2, r.right, r.bottom]; }, name);
const design = async (p, m, s) => { await p.go(m.url + '/?' + s + '&design'); await p.until('the designer', () => document.querySelectorAll('.dz').length); };
const save = async (p, m) => { const n = m.sent('/api/layouts').length; await p.cov(); await p.click('#dzBar button', 'Save'); await p.until('the designer to close', () => !/design/.test(location.search) && document.readyState === 'complete'); await show(p, m, ship()); const l = m.sent('/api/layouts').slice(n); return l.length === 1 && l[0].header === 'layouts' ? JSON.parse(l[0].body) : null; };
const rects = (o, s, shape = 0) => Object.fromEntries(o[s].pages[0].panels.map(x => [x[0], x[1 + shape]]));

test('designer: move, swap, save', async (p, m, t) => {
  m.frame = ship(); await design(p, m, 'center'); const says = f => p.until('the designer to say ' + f, f => { const e = document.getElementById('dzMsg'); return e && e.textContent.includes(f); }, f);
  // Fuel (column 3) dropped on Shields (columns 1-2): they swap
  let [x, y] = await middle(p, 'Fuel & boost'), [x2, y2] = await middle(p, 'Shields'), up = await p.drag([x, y], [x2 - 100, y2]); t.eq(await p.run(() => [...document.querySelectorAll('.swapT span')].map(e => e.textContent)), ['Shields'], 'the panel that will swap is outlined'); await up();
  // take Performance out and put Flight assists in its place
  await p.click('.dz:nth-last-child(2) button.x'); await p.until('the panel to be gone', () => document.querySelectorAll('.dz').length === 5); [x, y] = await middle(p, 'Flight assists'); const gap = await where(p, 'cAssist'); await (await p.drag([x, y], [x + gap[2] - gap[0], y]))();
  // a resize onto another panel is refused
  let c = await middle(p, 'Shields'); await (await p.drag([c[2] - 12, c[3] - 12], [c[2] + 150, c[3] - 12]))(); await says("can't overlap");
  let o = await save(p, m); t.eq(o && rects(o, 'center'), { cShields: [2, 1, 2, 1], cFuel: [1, 1, 1, 1], cPilot: [4, 1, 1, 1], cAssist: [2, 2, 1, 1], cControls: [3, 2, 2, 1] }, 'what is saved'); t.eq(o && rects(o, 'center', 1).cFuel, [3, 1, 1, 1], 'the upright layout is not touched');
  t.eq(await panels(p), ['cAssist', 'cControls', 'cFuel', 'cPilot', 'cShields'], 'the screen shows it'); const f = await where(p, 'cFuel'), sh = await where(p, 'cShields'); t.ok(f[2] <= sh[0] && f[1] === sh[1], 'Fuel is now left of Shields'); t.eq(await p.run(fitProblems), [], 'the new layout');
  await p.size(820, 1180); await show(p, m, ship()); t.eq(await p.run(fitProblems), [], 'upright');
});

test('designer: add, rows, columns, reset', async (p, m, t) => {
  m.frame = ship(); m.layouts = { mfd: { pages: [] } }; await design(p, m, 'center'); const btn = (l, s) => p.click('#dzBar ' + (s || 'button'), l), bar = () => p.run(() => [...document.querySelectorAll('#dzBar .grp > b')].map(b => b.textContent).join());
  await btn('Add panel'); await p.click('#dzAdd button', 'Contract'); await p.until('no room', () => /No free space/.test(document.getElementById('dzMsg').textContent)); await p.click('#dzBar .grp:nth-of-type(2) button', '−'); await p.until('a refusal', () => /last column/.test(document.getElementById('dzMsg').textContent));
  await p.click('#dzBar .grp:nth-of-type(3) button', '+'); await p.click('#dzBar .grp:nth-of-type(2) button', '+'); t.eq(await bar(), '5,3', 'columns, rows'); await p.click('#dzBar .grp:nth-of-type(2) button', '−'); await btn('Even rows');
  await btn('Add panel'); t.ok(!(await p.run(() => [...document.querySelectorAll('.dzList button')].some(b => /Hunger|Shields$/.test(b.textContent)))), 'only panels that are not here yet, and none for on foot'); await p.click('#dzAdd button', 'Contract'); await middle(p, 'Contract');
  await btn('On foot'); await middle(p, 'Hunger'); await btn('In a ship'); let o = await save(p, m); t.eq(o && [rects(o, 'center').cContract, o.center.pages[0].land.rows, o.mfd], [[1, 3, 1, 1], [1, 1, 1], { pages: [] }], 'the new panel on the new row, other screens kept');
  for (const [w, h] of SIZES) { await p.size(w, h); await show(p, m, ship()); t.eq(await p.run(fitProblems), [], 'with the extra panel at ' + w + 'x' + h); t.ok((await panels(p)).includes('cContract'), 'Contract is there at ' + w + 'x' + h); }
  await p.size(1180, 820); await design(p, m, 'center'); await btn('Reset to default'); await btn('Tap again to reset'); await p.until('the designer to close', () => !/design/.test(location.search) && document.readyState === 'complete'); await show(p, m, ship()); t.eq([await panels(p), 'center' in m.layouts], [DEFAULT.center, false], 'back to the default');
  m.refuse['/api/layouts'] = null; await design(p, m, 'center'); m.refuse['/api/layouts'] = 'too big'; await btn('Save'); await p.until('the reason', () => /Couldn't save: too big/.test(document.getElementById('dzMsg').textContent)); m.refuse = {}; await btn('Cancel'); await p.until('the designer to close', () => !/design/.test(location.search));
}, { allow: /too big/ });

test('designer: saved layouts', async (p, m, t) => {
  const page = more => ({ id: 'ship', when: 'ship', view: 'shipView', land: { cols: 2, rows: [1, 1] }, panels: [['cFuel', [1, 1, 1, 1]], ['cShields', [2, 1, 1, 2]]], ...more });
  m.layouts = { '': { pages: [page()] } }; m.stamp = 5; await open(p, m, ''); await p.until('the saved layout', () => document.querySelectorAll('#shipView > .card').length === 2); t.eq([await panels(p), await p.run(fitProblems)], [['cFuel', 'cShields'], []], 'a good layout is used');
  // saved on another device: this one follows
  m.layouts = { '': { pages: [page({ panels: [['cPilot', [1, 1, 2, 2]]] })] } }; m.stamp = 6; await show(p, m, ship()).catch(() => {}); await p.until('the layout saved elsewhere', () => document.querySelectorAll('#shipView > .card').length === 1); t.eq(await panels(p), ['cPilot'], 'a layout saved on another device');
  for (const [what, bad] of Object.entries({ 'no pages': { pages: [] }, text: 'x', 'zero columns': { pages: [page({ land: { cols: 0, rows: [1] } })] }, 'a row of nothing': { pages: [page({ land: { cols: 2, rows: [0] } })] }, 'a panel without a place': { pages: [page({ panels: [['cFuel']] })] }, 'a place outside the grid': { pages: [page({ panels: [['cFuel', [0, 1, 1, 1]]] })] }, 'an unknown view': { pages: [page({ view: 'body' })] }, 'no panel list': { pages: [page({ panels: null })] } })) {
    m.layouts = { '': bad, _theme: 'no-such-theme' }; await open(p, m, ''); await p.until('the layouts to be read', () => document.readyState === 'complete'); await show(p, m, ship()); t.eq([await panels(p), await p.run(fitProblems)], [DEFAULT[''], []], 'broken (' + what + '): the default shows'); }
  m.layouts = { '': { pages: [page({ panels: [['noSuchPanel', [1, 1, 1, 1]], ['cNew', [2, 1, 1, 2]]] })] } }; await open(p, m, '', ship({ brand_new: { thing: 4.25, list: [1, 2] } }, { game: { state: 'IN_GAME', build: 7 }, actor: actor({ crime_stat: 2, squad: 4 }) })); await p.until('the New game data panel', () => document.querySelector('#shipView > #cNew'));
  const l = await text(p, 'newList'); t.ok(l.includes('vehicle.state.brand_new.thing4.25') && l.includes('vehicle.state.brand_new.list1, 2'), 'fields the page does not know are listed'); t.ok(l.includes('game.build7') && l.includes('actor.state.squad4'), 'also beside known ones'); t.ok(l.length && !/hydrogen_fuel|location|crime_stat|game\.state/.test(l), 'fields the page shows are not: ' + l);
});

// ---- VerseMFD panels
function zip(files) {   // stored and deflated entries, as real packs have
  const parts = [], dir = []; let at = 0;
  Object.entries(files).forEach(([name, text], i) => { const raw = Buffer.from(text), data = i % 2 ? raw : zlib.deflateRawSync(raw), n = Buffer.from(name), h = Buffer.alloc(30), c = Buffer.alloc(46), crc = zlib.crc32 ? zlib.crc32(raw) : 0;
    h.writeUInt32LE(0x04034b50, 0); h.writeUInt16LE(20, 4); h.writeUInt16LE(i % 2 ? 0 : 8, 8); h.writeUInt32LE(crc, 14); h.writeUInt32LE(data.length, 18); h.writeUInt32LE(raw.length, 22); h.writeUInt16LE(n.length, 26);
    c.writeUInt32LE(0x02014b50, 0); c.writeUInt16LE(20, 4); c.writeUInt16LE(20, 6); c.writeUInt16LE(i % 2 ? 0 : 8, 10); c.writeUInt32LE(crc, 16); c.writeUInt32LE(data.length, 20); c.writeUInt32LE(raw.length, 24); c.writeUInt16LE(n.length, 28); c.writeUInt32LE(at, 42);
    parts.push(h, n, data); dir.push(c, n); at += 30 + n.length + data.length; });
  const d = Buffer.concat(dir), e = Buffer.alloc(22); e.writeUInt32LE(0x06054b50, 0); e.writeUInt16LE(dir.length / 2, 8); e.writeUInt16LE(dir.length / 2, 10); e.writeUInt32LE(d.length, 12); e.writeUInt32LE(at, 16); return Buffer.concat([...parts, d, e]);
}
const EVIL = '<img src=x onerror="window.hacked=1"><script>window.hacked=2</script>', box = (type, i, more) => ({ type, rect: [(i % 4) / 4, Math.floor(i / 4) / 6, .25, 1 / 6], label: EVIL, ...more });
const V = 'vehicle.state.', PANEL = { format: 3, id: 'Evil"><b>', name: 'Evil ' + EVIL, title: 'Title ' + EVIL, note: '{vehicle.state.name} ' + EVIL, needs: 'vehicle', idle: EVIL, widgets: [
  box('value', 0, { bind: V + 'flight.instruments.speed', format: 'int', unit: EVIL, tap: { press: 'v_attack1' }, levels: [[100, 'ok'], [999, 'danger']] }), box('stat', 1, { bind: V + 'flight.state.vtol', map: { DEPLOYED: 'DOWN', RETRACTED: EVIL }, note: 'n {perf.fps:int}' }),
  box('bar', 2, { bind: V + 'flight.instruments.hydrogen_fuel', levels: [[.5, 'warning'], [1, 'url(x)']] }), box('gauge', 3, { bind: V + 'flight.instruments.g_meter.current', max: 8 }), box('toggle', 4, { bind: V + 'lights_enabled', label: 'Lights' }), box('lamps', 5, { items: [{ label: EVIL, bind: V + 'annunciators.misl' }], map: { 5: 'danger blink' } }),
  box('text', 6, { text: 'Going {vehicle.state.flight.instruments.speed:1} ' + EVIL, align: 'left;background:url(x)' }), box('compass', 7, { bind: V + 'flight.instruments.heading' }), box('faces', 8, { bind: V + 'shields.faces' }), box('shield', 9, { bind: V + 'shields.faces', total: V + 'shields.level' }),
  box('list', 10, { bind: 'weapons.weapons', field: 'name', rows: 2, items: [{ bind: 'ready_to_fire', label: EVIL }] }), box('counts', 11, { bind: 'weapons.countermeasures' }), box('dots', 12, { bind: 'weapons.weapons', field: 'ready_to_fire' }), box('steps', 13, { bind: 'actor.state.location.hierarchy', value_field: 'display_name', field: 'display_name' }),
  box('checks', 14, { items: [{ label: EVIL, if: { bind: V + 'flight.instruments.speed', op: 'above', value: 100 } }, { label: 'landed', if: { bind: V + 'flight.state.is_landed', op: 'is', value: 'true' } }] }), box('trend', 15, { bind: 'perf.fps' }),
  box('frame', 16, { title: EVIL, note: 'f', look: [{ if: { bind: 'perf.fps', op: 'above', value: 1 }, line: 'danger', fill: 'warning', text: 'ok' }], widgets: [{ type: 'text', rect: [0, 0, 1, 1], text: EVIL, role: 'accent' }] }), box('when', 17, { if: { bind: V + 'flight.state.is_landed', op: 'not', value: true }, then: { type: 'text', text: 'flying ' + EVIL }, else: { type: 'text', text: 'parked' } }),
  { type: EVIL, rect: [0, 0, 1, 1], label: EVIL }, null] };

test('importing a hostile VerseMFD panel injects nothing', async (p, m, t, dir) => {
  const file = (n, data) => { const f = path.join(dir, n); fs.writeFileSync(f, data); return f; }, clean = () => p.run(() => ({ hacked: window.hacked || 0, made: document.querySelectorAll('img, iframe, object, embed, link[rel=stylesheet], .card script, .card [onerror], #dzAdd script').length, scripts: document.scripts.length })), none = { hacked: 0, made: 0, scripts: 1 };
  m.frame = ship({ name: EVIL }); await design(p, m, 'center'); const put = async f => { await p.click('#dzBar button', 'Add panel'); await p.files('#dzAdd input[type=file]', [f]); };
  await put(file('nothing.json', '[1]')); await p.until('a reason', () => /Couldn't import: no panels/.test(document.getElementById('dzMsg').textContent)); await put(file('bad.zip', 'PK not a zip at all, just some text to be long enough')); await p.until('a reason', () => /not a \.vmfd/.test(document.getElementById('dzMsg').textContent));
  await p.cov(); await put(file('evil.vmfd', zip({ 'vmfd.json': JSON.stringify({ name: 'Pack', author: EVIL, license: EVIL }), 'panels/one/panel.json': JSON.stringify(PANEL), 'panels/old/panel.json': JSON.stringify({ format: 2, id: 'old', panels: [{ rect: [0, 0, 1, 1], title: 'Old ' + EVIL, widgets: [{ type: 'value', rect: [0, 0, 1, 1], bind: 'perf.fps' }] }] }), 'readme.html': EVIL })));
  await p.until('the import to be saved', () => /Imported 2 panels/.test((document.getElementById('dzMsg') || {}).textContent)); const kept = m.layouts._panels || {}; t.eq(Object.keys(kept).sort(), ['evil-b', 'old'], 'both panels, with safe ids'); t.ok(!/"tap"/.test(JSON.stringify(kept)), 'an imported panel can press nothing');
  await p.until('the designer to come back', () => document.querySelectorAll('.dz').length === 6 && document.querySelectorAll('.card.vp').length === 2); await p.click('.dz button.x'); await p.click('#dzBar button', 'Add panel'); t.eq(await clean(), none, 'in the list'); await p.click('#dzAdd .dzList button', PANEL.name.slice(0, 60)); const o = await save(p, m); t.ok(o && 'x_evil-b' in rects(o, 'center'), 'it can be placed');
  const card = () => p.until('the panel on the screen', () => { const c = document.querySelector('main:not(.hidden) > .card.vp'); return c && c.innerText.includes('Going') && c.textContent; }); let s = await card(); t.eq(await clean(), none, 'on the screen');
  for (const w of ['Title <img', 'Going 200.0 <img', '200 <img', 'DOWN|RETRACTED|<img', '1 OF 2', 'flying <img', '118', 'LightsON', '092']) t.ok(w.split('|').some(x => s.includes(x)), 'the panel shows "' + w + '"');
  const down = ship({ name: EVIL }); down.vehicle.state.flight.state = { is_landed: true, vtol: 3 }; await show(p, m, down); s = await card(); t.ok(s.includes('DOWN') && s.includes('parked'), 'it follows the game, enum words included'); await show(p, m, foot()); await show(p, m, { connected: false }); await show(p, m, ship()); t.eq(await clean(), none, 'after more frames');
  // hostile text from the game itself
  await open(p, m, '', ship({ class_name: EVIL }, { actor: actor({ ...contract({ title: EVIL, giver_name: EVIL, current_objective: { text: EVIL } }), location: { hierarchy: [{ display_name: EVIL }], jurisdiction: { display_name: EVIL } } }), contract_main: EVIL, status: EVIL, weapons: { preset_name: EVIL, weapons: [{ name: EVIL }] }, perf: { ...perf, cpuName: EVIL } })); t.eq(await clean(), none, 'names from the game'); t.ok((await text(p, 'locName')).startsWith('<img'), 'shown as plain text');
  await design(p, m, 'center'); await p.cov(); await p.click('#dzBar button', 'Add panel'); await p.click('#dzAdd .dzImp button.x', '✕ Old ' + EVIL.slice(0, 56)); await p.until('the panel to be deleted', () => document.querySelectorAll('.card.vp').length === 1); t.eq(Object.keys(m.layouts._panels), ['evil-b'], 'deleting one keeps the other');
}, { allow: /no panels in that file|not a \.vmfd/ });

test('a panel file that unpacks to something huge is refused', async (p, m, t, dir) => {
  const f = path.join(dir, 'big.vmfd'), said = () => p.until('a reason', () => /Couldn't import: that file is too big/.test(document.getElementById('dzMsg').textContent)); m.frame = ship(); await design(p, m, 'center');
  const put = async files => { fs.writeFileSync(f, zip(files)); await p.click('#dzBar button', 'Add panel'); await p.files('#dzAdd input[type=file]', [f]); await said(); await p.run(() => { document.getElementById('dzMsg').textContent = ''; }); };
  await p.run(() => { window.unpacked = 0; const read = ReadableStreamDefaultReader.prototype.read; ReadableStreamDefaultReader.prototype.read = async function () { const r = await read.call(this); if (r.value) window.unpacked += r.value.length; return r; }; });
  await put({ 'panels/a/panel.json': ' '.repeat(64 << 20) }); t.ok(await p.run(() => window.unpacked) < 4e6, 'it stops while unpacking');
  const many = {}; for (let i = 0; i < 24; i++) many['panels/p' + i + '/panel.json'] = '{"widgets":[]}' + (i % 2 ? '' : ' '.repeat(900000)); await put(many); t.ok(!m.layouts._panels, 'nothing was saved');
}, { allow: /that file is too big/ });

test('a panel with things in the wrong place leaves the rest alone', async (p, m, t, dir) => {
  const odd = { toString: 1 }, bad = { format: 3, id: 'bad', name: odd, title: odd, note: odd, idle: odd, author: odd, license: odd, needs: odd, widgets: [box('value', 0, { bind: odd, label: odd, unit: odd, format: odd }), box('text', 1, { text: odd, role: odd, align: odd }), { type: odd, rect: [0, 0, 1, 1] }, box('frame', 2, { title: odd, note: odd, widgets: [box('stat', 0, { bind: 'perf.fps', note: odd, label: odd })] }), box('text', 3, { text: 'STILL HERE' })] };
  const good = { name: 'Good', title: 'Good', widgets: [{ type: 'text', rect: [0, 0, 1, 1], text: 'GOOD ONE' }] }, f = path.join(dir, 'odd.json'); fs.writeFileSync(f, JSON.stringify(bad)); m.frame = ship(); await design(p, m, 'center');
  await p.click('#dzBar button', 'Add panel'); await p.files('#dzAdd input[type=file]', [f]); await p.until('the import to be saved', () => /Imported 1 panel/.test((document.getElementById('dzMsg') || {}).textContent)); t.ok(!/toString/.test(JSON.stringify(m.layouts._panels)), 'only text is kept where text belongs');
  // the same thing already saved: the layout, the theme and the other panel still load
  const grid = { cols: 2, rows: [1] }; m.layouts = { center: { pages: [{ id: 'ship', when: 'always', view: 'shipView', land: grid, port: grid, panels: [['x_bad', [1, 1, 1, 1]], ['x_good', [2, 1, 1, 1]]] }] }, _theme: 'dusk', _panels: { bad, good } };
  await open(p, m, 'center'); await p.until('the good panel', () => { const c = document.querySelector('#shipView > #x_good'); return c && c.textContent.includes('GOOD ONE'); }); t.ok(!(await p.run(() => document.getElementById('x_bad'))), 'the broken one is left out');
});

test('numbers and words in an imported panel', async (p, m, t) => {
  const F = [['int', 1234.6, '1235'], ['floor', 9.9, '9'], ['1', 2.345, '2.3'], ['2', 2.345, '2.35'], ['percent', .42, '42%'], ['heading', 7, '007'], ['distance', 1500, '1.5 km'], ['duration', 90, '2 min'], ['bearing', 370, '010°'], ['angle', 12.4, '12°'], ['', 'SOME_WORD', 'SOME WORD'], ['', undefined, '0']], data = {}; F.forEach(([, v], i) => data['v' + i] = v);
  m.layouts = { _panels: { nums: { name: 'Numbers', title: 'Numbers', format: 3, id: 'nums', widgets: F.map(([format, , ], i) => ({ type: 'value', rect: [(i % 4) / 4, Math.floor(i / 4) / 3, 1 / 4, 1 / 3], bind: 'mydata.v' + i, format })) } }, '': { pages: [{ id: 'ship', when: 'ship', view: 'shipView', land: { cols: 1, rows: [1] }, panels: [['x_nums', [1, 1, 1, 1]]] }] } };
  await open(p, m, '', ship({}, { mydata: data })); await p.until('the panel', () => document.querySelector('main:not(.hidden) > .card.vp')); await show(p, m, ship({}, { mydata: data })); t.eq(await p.run(() => [...document.querySelectorAll('.card.vp .vpv')].map(e => e.textContent)), F.map(x => x[2]), 'the values');
});

test('demo mode', async (p, m, t) => {
  for (const q of ['?demo', '?demo&foot', '?demo&v5&center', '?demo&mfd']) { await p.go(m.url + '/' + q); await p.until(q + ' to show data', () => document.getElementById('clock').textContent !== '--:--:--'); t.eq([await p.run(() => document.body.classList.contains('dark')), await p.run(fitProblems)], [false, []], q); }
  await p.click('#mfdView button[data-act=pwr_eng]'); await p.until('the button to answer', () => /sent: Engines/.test(document.querySelector('#mPips .ctlMsg').textContent)); t.eq(m.sent('/api/press').length, 0, 'a demo presses nothing in the game');
});
module.exports = T;
