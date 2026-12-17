'use strict';

// ---------- host bridge ----------
let seq = 0;
const waits = new Map();
window.chrome.webview.addEventListener('message', e => {
  const m = e.data;
  if (m.event) { window.dispatchEvent(new CustomEvent('host:' + m.event, { detail: m })); return; }
  const w = waits.get(m.id);
  if (!w) return;
  waits.delete(m.id);
  if (m.error !== undefined && m.error !== null) w.reject(new Error(m.error)); else w.resolve(m.result);
});
function call(method, params = {}) {
  return new Promise((resolve, reject) => {
    const id = ++seq;
    waits.set(id, { resolve, reject });
    window.chrome.webview.postMessage({ id, method, params });
  });
}

// ---------- state ----------
const S = {
  init: null, texts: { app: {}, err: {} }, lang: 'uk',
  server: null, data: null, byId: new Map(), section: null,
  pending: new Map(), errors: new Map(), query: '', changedOnly: false,
  view: 'settings', spawnDirty: false, modsDirty: false,
  // What is edited: a server (its .ini and SandboxVars.lua) or a single-player save (its map_sand.bin).
  target: localStorage.getItem('target') === 'save' ? 'save' : 'server', servers: [], saves: [],
};
// Pages that only a server has.
const SERVER_VIEWS = ['map', 'world', 'mods', 'players', 'launch', 'console'];
const $ = id => document.getElementById(id);

function t(key, ...args) {
  let s = S.texts.app[key] ?? key;
  args.forEach((a, i) => { s = s.split('{' + i + '}').join(String(a)); });
  return s;
}

function el(tag, attrs = {}, ...kids) {
  const n = document.createElement(tag);
  for (const [k, v] of Object.entries(attrs)) {
    if (v === null || v === undefined || v === false) continue;
    if (k === 'class') n.className = v;
    else if (k === 'text') n.textContent = v;
    else if (k.startsWith('on')) n.addEventListener(k.slice(2), v);
    else if (v === true) n.setAttribute(k, '');
    else n.setAttribute(k, v);
  }
  for (const c of kids.flat()) if (c !== null && c !== undefined && c !== false) n.append(c instanceof Node ? c : document.createTextNode(String(c)));
  return n;
}

const SVGNS = 'http://www.w3.org/2000/svg';
function icon(name) {
  const s = document.createElementNS(SVGNS, 'svg');
  const u = document.createElementNS(SVGNS, 'use');
  u.setAttribute('href', '#i-' + name);
  s.append(u);
  s.setAttribute('aria-hidden', 'true');
  return s;
}

let toastTimer = 0;
function toast(msg, err = false) {
  const n = $('toast');
  n.textContent = msg;
  n.className = err ? 'err' : '';
  n.hidden = false;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => { n.hidden = true; }, err ? 7000 : 4000);
}

async function guard(fn) {
  try { return await fn(); } catch (e) { toast(e.message, true); }
}

// ---------- texts ----------
function applyTexts() {
  document.documentElement.lang = S.lang;
  document.querySelectorAll('[data-t]').forEach(n => { n.textContent = t(n.dataset.t); });
  $('search').placeholder = t('search');
  paintMode();
  paintTarget();
  document.title = t('title');
  for (const [id, key] of [['openFolder', 'profileOpen'], ['zoomIn', 'zoomIn'], ['zoomOut', 'zoomOut'], ['zoomFit', 'fit']]) {
    $(id).title = t(key);
    $(id).setAttribute('aria-label', t(key));
  }
  applyTheme();
  updateSave();
  if (window.WorldView) window.WorldView.texts();
  if (window.MapView) window.MapView.texts();
  if (window.ModsView) window.ModsView.texts();
  if (window.LaunchView) window.LaunchView.texts();
  if (window.PlayersView) window.PlayersView.texts();
  if (window.ConsoleView) window.ConsoleView.texts();
}

// ---------- start ----------
async function start() {
  const r = await call('init');
  S.init = r;
  S.lang = r.lang;
  S.texts = r.texts;
  const lang = $('lang');
  lang.replaceChildren(...r.langs.map(l => el('option', { value: l, title: l === 'uk' ? 'Українська' : 'English', text: l === 'uk' ? 'UA' : 'EN' })));
  lang.value = r.lang;
  applyTexts();
  if (r.server && r.server.startsWith('save:')) S.target = 'save';
  setProfile(r.profile, r.servers, r.server, r.saves);
  checkUpdate(false);
}

// ---------- the app's own update ----------
// force: the user asked (MCP dialog); otherwise the host asks GitHub at most once a day.
async function checkUpdate(force) {
  let u;
  try { u = await call('updateCheck', { force }); } catch (e) { if (force) toast(e.message, true); return null; }
  S.update = u;
  if (u.checked && u.error && force) toast(u.error, true);
  else if (u.checked && !u.newer && force) toast(t('updateLatest', u.current));
  renderUpdate();
  return u;
}
function renderUpdate() {
  const bar = $('updateBar');
  const u = S.update;
  if (!u || !u.newer || localStorage.getItem('updateLater') === u.latest) { bar.hidden = true; bar.replaceChildren(); return; }
  const page = () => window.open(u.url, '_blank');
  bar.className = 'banner info';
  bar.replaceChildren(
    el('span', { class: 'grow', text: t('updateBar', u.latest, u.current) + (u.canApply ? ' ' + t('updateHow') : '') }),
    u.canApply
      ? el('button', { class: 'btn primary sm', type: 'button', text: t('updateApply'), onclick: applyUpdate })
      : el('button', { class: 'btn primary sm', type: 'button', text: t('updatePage'), onclick: page }),
    u.canApply ? el('button', { class: 'btn ghost sm', type: 'button', text: t('updateNotes'), onclick: page }) : '',
    el('button', { class: 'btn ghost sm', type: 'button', text: t('updateLater'), onclick: () => { localStorage.setItem('updateLater', u.latest); renderUpdate(); } }),
  );
  bar.hidden = false;
}
async function applyUpdate() {
  const dirty = S.pending.size + (S.spawnDirty ? 1 : 0) + (S.modsDirty ? 1 : 0);
  if (dirty && !confirm(t('updateConfirmDirty'))) return;
  $('updateBar').querySelectorAll('button').forEach(b => { b.disabled = true; });
  toast(t('updateDownloading', 0));
  try {
    const r = await call('updateApply');
    toast(t('updateRestarting', r.version));
  } catch (e) {
    toast(e.message, true);
    renderUpdate();
  }
}
window.addEventListener('host:updateProgress', e => toast(t('updateDownloading', e.detail.percent)));

// ---------- theme & views ----------
const THEMES = ['system', 'dark', 'light'];
function applyTheme() {
  const th = THEMES.includes(localStorage.getItem('theme')) ? localStorage.getItem('theme') : 'system';
  if (th === 'system') delete document.documentElement.dataset.theme; else document.documentElement.dataset.theme = th;
  const b = $('themeBtn');
  b.querySelector('use').setAttribute('href', th === 'dark' ? '#i-moon' : th === 'light' ? '#i-sun' : '#i-monitor');
  const label = t(th === 'dark' ? 'themeDark' : th === 'light' ? 'themeLight' : 'themeSystem');
  b.title = label;
  b.setAttribute('aria-label', label);
  if (window.MapView) window.MapView.redraw();
}
function cycleTheme() {
  const cur = THEMES.includes(localStorage.getItem('theme')) ? localStorage.getItem('theme') : 'system';
  localStorage.setItem('theme', THEMES[(THEMES.indexOf(cur) + 1) % THEMES.length]);
  applyTheme();
}
const VIEWS = { settings: 'tabSettings', map: 'tabMap', world: 'tabWorld', mods: 'tabMods', players: 'tabPlayers', launch: 'tabLaunch', console: 'tabConsole' };
function showView(v) {
  S.view = v in VIEWS && !(S.target === 'save' && SERVER_VIEWS.includes(v)) ? v : 'settings';
  localStorage.setItem('view', S.view);
  for (const [name, tab] of Object.entries(VIEWS)) {
    $('view-' + name).hidden = S.view !== name;
    $(tab).classList.toggle('active', S.view === name);
    $(tab).setAttribute('aria-current', S.view === name ? 'page' : 'false');
  }
  if (S.view === 'map' && window.MapView) window.MapView.show();
  if (S.view === 'world' && window.WorldView) window.WorldView.show();
  if (S.view === 'mods' && window.ModsView) window.ModsView.show();
  if (S.view === 'launch' && window.LaunchView) window.LaunchView.show();
  if (S.view === 'players' && window.PlayersView) window.PlayersView.show();
  if (window.ConsoleView) { if (S.view === 'console') window.ConsoleView.show(); else window.ConsoleView.hide(); }
}

function setProfile(profile, servers, preferred, saves) {
  $('profile').textContent = profile;
  $('profile').title = profile;
  S.servers = servers;
  S.saves = saves ?? [];
  return fillTargets(preferred);
}

// The list next to the switch: the profile's servers, or its single-player saves (most recently played first).
function fillTargets(preferred) {
  paintTarget();
  const sel = $('server');
  const save = S.target === 'save';
  const items = save
    ? S.saves.map(g => ({ value: g.id, text: `${g.name} — ${g.mode}`, title: t('saveLastPlayed', g.lastPlayed) }))
    : S.servers.map(s => ({ value: s, text: s }));
  sel.replaceChildren(...items.map(i => el('option', { value: i.value, text: i.text, title: i.title ?? null })));
  if (!items.length) {
    S.server = null; S.data = null; S.byId.clear();
    renderBanners();
    renderNav();
    $('main').replaceChildren(el('div', { class: 'empty', text: t(save ? 'noSaves' : 'noServers') }));
    return;
  }
  const values = items.map(i => i.value);
  const pick = values.includes(preferred) ? preferred : save ? values[0] : (values.includes('servertest') ? 'servertest' : values[0]);
  sel.value = pick;
  return load(pick);
}

function paintTarget() {
  if (!S.texts) return;
  for (const b of $('targetSeg').querySelectorAll('button')) {
    const on = b.dataset.target === S.target;
    b.classList.toggle('on', on);
    b.setAttribute('aria-checked', on ? 'true' : 'false');
    b.title = t(b.dataset.target === 'save' ? 'targetSaveHint' : 'targetServerHint');
  }
  const label = $('serverLabel');
  label.dataset.t = S.target === 'save' ? 'saveLabel' : 'server';
  label.textContent = t(label.dataset.t);
  for (const v of SERVER_VIEWS) $(VIEWS[v]).hidden = S.target === 'save';
  $('serversBtn').hidden = S.target === 'save';
  if (S.target === 'save' && SERVER_VIEWS.includes(S.view)) showView('settings');
}

async function setTarget(target) {
  if (target === S.target || !confirmLeave()) return;
  S.target = target;
  localStorage.setItem('target', target);
  // The saves change while the game is played: ask for them again.
  if (target === 'save') S.saves = (await guard(() => call('saves'))) ?? S.saves;
  await guard(() => fillTargets(null));
}

async function load(server, keepPending = false) {
  const data = await call('load', { server });
  applyState(data, keepPending);
}

function applyState(data, keepPending = false) {
  S.server = data.server;
  S.data = data;
  S.byId = new Map(data.options.map(o => [o.id, o]));
  if (!keepPending) { S.pending.clear(); S.errors.clear(); }
  if (window.WorldView) window.WorldView.serverChanged();
  if (window.MapView) window.MapView.serverChanged(keepPending);
  if (window.ModsView) window.ModsView.serverChanged(keepPending);
  if (window.LaunchView) window.LaunchView.serverChanged();
  if (window.PlayersView) window.PlayersView.serverChanged();
  if (window.ConsoleView) window.ConsoleView.serverChanged();
  if (!S.section || !data.sections.some(s => s.id === S.section)) S.section = data.sections[0]?.id ?? null;
  renderBanners();
  renderNav();
  renderMain();
  updateSave();
}

// ---------- banners ----------
// In a single-player save the world's options live in map_sand.bin, not SandboxVars.lua.
const sandKey = k => (S.data?.save ? k + 'Save' : k);

function renderBanners() {
  const b = $('banners');
  b.replaceChildren();
  const d = S.data;
  if (!d) return;
  if (!d.gameFound) b.append(el('div', { class: 'banner', text: t('gameNotFound') }));
  if (d.save) {
    if (d.save.gameRunning) b.append(el('div', { class: 'banner err', text: t('saveGameRunning') }));
    if (d.files.sandboxError) b.append(el('div', { class: 'banner err', text: d.files.sandboxError }));
    b.append(el('div', { class: 'banner info', text: t('saveHint', d.save.name, d.save.mode, d.save.lastPlayed) + ' ' + t('saveStartHint') }));
    return;
  }
  if (d.files.sandboxError) b.append(el('div', { class: 'banner err', text: t('sandboxBroken', d.files.sandboxError) }));
  else if (!d.files.sandboxExists) b.append(el('div', { class: 'banner', text: t('sandboxMissing') }));
  b.append(el('div', { class: 'banner info', text: t('hostHint') }));
}

// ---------- values ----------
function fileValue(o) {
  if (o.value === null || o.value === undefined) return null;
  if (o.type === 'boolean') {
    const v = o.value.trim().toLowerCase();
    return v === 'true' || v === '1' ? 'true' : v === 'false' || v === '0' ? 'false' : o.value;
  }
  return o.value;
}
function shownValue(o) {
  if (S.pending.has(o.id)) return S.pending.get(o.id);
  const f = fileValue(o);
  if (f !== null && o.status !== 'invalid') return f;
  return o.default ?? f ?? '';
}
function differsFromDefault(o) {
  return S.pending.has(o.id) || o.status !== 'ok' || (o.default !== null && o.default !== undefined && fileValue(o) !== o.default
    && !(o.type === 'double' && Number(fileValue(o)) === Number(o.default)));
}

// ---------- navigation ----------
function renderNav() {
  const nav = $('sections');
  nav.replaceChildren();
  if (!S.data) return;
  const changedIn = new Set([...S.pending.keys()].map(id => S.byId.get(id)?.section));
  let lastKind = null;
  for (const s of S.data.sections) {
    if (s.kind !== lastKind) {
      nav.append(el('h3', { text: t(s.kind === 'server' ? 'serverFile' : sandKey(s.kind === 'mods' ? 'modsFile' : 'sandboxFile')) }));
      lastKind = s.kind;
    }
    const count = S.changedOnly ? S.data.options.filter(o => o.section === s.id && differsFromDefault(o)).length : s.count;
    if (S.changedOnly && count === 0) continue;
    nav.append(el('a', {
      tabindex: '0',
      onkeydown: e => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); e.currentTarget.click(); } },
      class: s.id === S.section && !S.query ? 'active' : '',
      title: s.mod ? t('fromMod', s.mod) : null,
      onclick: () => { S.section = s.id; S.query = ''; $('search').value = ''; renderNav(); renderMain(); $('main').scrollTop = 0; },
    }, el('span', {}, s.name, changedIn.has(s.id) ? el('span', { class: 'dot', title: t('changed') }) : null), el('span', { class: 'n', text: count })));
  }
}

// ---------- main ----------
function matches(o, words) {
  const hay = (o.key + '\n' + o.name + '\n' + (o.description ?? '')).toLowerCase();
  return words.every(w => hay.includes(w));
}

function renderMain() {
  const main = $('main');
  main.replaceChildren();
  if (!S.data) return;
  const words = S.query.toLowerCase().split(/\s+/).filter(Boolean);
  let list;
  let title;
  if (words.length) {
    list = S.data.options.filter(o => matches(o, words));
    title = el('h2', {}, t('results', list.length));
  } else {
    list = S.data.options.filter(o => o.section === S.section);
    const sec = S.data.sections.find(s => s.id === S.section);
    title = el('h2', {}, sec?.name ?? '', el('span', { class: 'sub', text: (sec?.mod ? t('fromMod', sec.mod) + ' · ' : '') + t(sec?.kind === 'server' ? 'serverFile' : sandKey('sandboxFile')) }));
  }
  if (S.changedOnly) list = list.filter(differsFromDefault);
  main.append(title);
  if (!words.length && S.section === 'server._mods')
    main.append(el('div', { class: 'banner info' }, el('button', { class: 'btn sm', type: 'button', onclick: () => showView('mods') }, icon('puzzle'), el('span', { text: t('modsGoTo') }))));
  if (!list.length) { main.append(el('div', { class: 'empty', text: '—' })); return; }
  const secName = new Map(S.data.sections.map(s => [s.id, s.name]));
  for (const o of list) main.append(card(o, words.length ? secName.get(o.section) : null));
}

const secret = /password|token/i;

function card(o, sectionLabel) {
  const value = shownValue(o);
  const box = el('div', { class: 'opt', id: 'opt-' + o.id });
  const badges = [];
  if (sectionLabel) badges.push(el('span', { class: 'badge sec', text: sectionLabel }));
  if (o.mod && (sectionLabel || S.data.sections.find(x => x.id === o.section)?.kind !== 'mods'))
    badges.push(el('span', { class: 'badge mod', text: t('fromMod', o.mod) }));
  if (!o.inGameMenu) badges.push(el('span', { class: 'badge', text: t('notInMenu') }));
  if (o.generated) badges.push(el('span', { class: 'badge', text: t('generated') }));
  if (o.status === 'missing') badges.push(el('span', { class: 'badge warn', text: t('statusMissing') }));
  if (o.status === 'invalid') badges.push(el('span', { class: 'badge err', text: t('statusInvalid') + ': ' + o.value }));
  badges.push(el('span', { class: 'badge chg', 'data-chg': '1', text: t('changed'), hidden: !S.pending.has(o.id) }));
  const locked = S.mode === 'simple' && !!o.lock;
  if (locked) badges.unshift(el('span', { class: 'badge lock', text: t('locked'), title: t('lock_' + o.lock) }));
  box.append(el('div', { class: 'head' }, el('span', { class: 'name', text: o.name }), el('code', { class: 'key', text: o.key }), badges));

  const ctl = el('div', { class: 'ctl' });
  const onValue = v => change(o, v);
  if (o.type === 'boolean') {
    const cb = el('input', { type: 'checkbox', 'aria-label': o.name, checked: value === 'true', onchange: e => onValue(e.target.checked ? 'true' : 'false') });
    const lbl = el('span', { text: value === 'true' ? t('on') : t('off') });
    cb.addEventListener('change', () => { lbl.textContent = cb.checked ? t('on') : t('off'); });
    ctl.append(el('label', { class: 'switch' }, cb, lbl));
  } else if (o.type === 'enum') {
    const opts = (o.enumLabels ?? []).map((l, i) => el('option', { value: String(i + 1), text: `${i + 1} — ${l}` }));
    if (value && !opts.some(x => x.value === value)) opts.push(el('option', { value, text: value }));
    const sel = el('select', { 'aria-label': o.name, onchange: e => onValue(e.target.value) }, opts);
    sel.value = value;
    ctl.append(sel);
  } else if (o.type === 'text') {
    ctl.append(el('textarea', { spellcheck: 'false', 'aria-label': o.name, oninput: e => onValue(e.target.value) }, value));
    ctl.append(el('span', { class: 'muted hint', text: t('textHint') }));
  } else {
    const isSecret = secret.test(o.key);
    const inp = el('input', {
      type: isSecret ? 'password' : 'text', value, spellcheck: 'false', autocomplete: 'off', 'aria-label': o.name,
      inputmode: o.type === 'integer' ? 'numeric' : o.type === 'double' ? 'decimal' : null,
      maxlength: o.maxLength > 0 ? o.maxLength : null,
      oninput: e => onValue(e.target.value),
    });
    ctl.append(inp);
    if (isSecret) {
      const eye = el('button', { class: 'btn icon', type: 'button', title: t('show'), 'aria-label': t('show') }, icon('eye'));
      eye.addEventListener('click', () => {
        const hidden = inp.type === 'password';
        inp.type = hidden ? 'text' : 'password';
        eye.replaceChildren(icon(hidden ? 'eye-off' : 'eye'));
      });
      ctl.append(eye);
    }
  }
  if (locked) {
    ctl.querySelectorAll('input, select, textarea, button').forEach(x => { x.disabled = true; });
    ctl.title = t('lock_' + o.lock);
  }
  box.append(ctl);

  const descSrc = o.descriptionSource === 'app' ? el('span', { class: 'badge', text: t('descOwn') }) : null;
  box.append(el('div', { class: 'desc' }, o.description ?? t('noDesc'), descSrc ? ' ' : null, descSrc));
  box.append(el('div', { class: 'err', hidden: !S.errors.has(o.id), text: S.errors.get(o.id) ?? '' }));

  const foot = el('div', { class: 'foot' });
  if (o.default !== null && o.default !== undefined && !locked) {
    const shown = o.type === 'enum' ? `${o.default} — ${(o.enumLabels ?? [])[Number(o.default) - 1] ?? ''}`
      : o.type === 'boolean' ? (o.default === 'true' ? t('on') : t('off'))
      : (o.default === '' ? '""' : o.default);
    foot.append(el('span', {}, t('default') + ': ', el('code', { text: shown })));
    foot.append(el('button', { class: 'link', type: 'button', text: t('resetDefault'), onclick: () => resetDefault(o) }));
  }
  if ((o.type === 'integer' || o.type === 'double') && o.min !== undefined && o.max !== undefined)
    foot.append(el('span', { text: `${t('range')}: ${o.min} … ${o.max}` }));
  box.append(foot);
  if (S.pending.has(o.id)) box.classList.add('changed');
  if (S.errors.has(o.id)) box.classList.add('invalid');
  if (locked) box.classList.add('locked');
  return box;
}

function resetDefault(o) {
  change(o, o.default);
  const old = document.getElementById('opt-' + o.id);
  if (old) old.replaceWith(card(o, old.querySelector('.badge.sec')?.textContent ?? null));
}

const validateTimers = new Map();
function change(o, v) {
  const f = fileValue(o);
  if (v === f && o.status !== 'invalid') S.pending.delete(o.id); else S.pending.set(o.id, v);
  clearTimeout(validateTimers.get(o.id));
  validateTimers.set(o.id, setTimeout(async () => {
    const r = await guard(() => call('validate', { server: S.server, kind: o.kind, key: o.key, value: v }));
    if (!r) return;
    if (r.ok) S.errors.delete(o.id); else S.errors.set(o.id, r.message);
    refreshCard(o);
    updateSave();
  }, 120));
  refreshCard(o);
  updateSave();
  renderNavDots();
}

function refreshCard(o) {
  const box = document.getElementById('opt-' + o.id);
  if (!box) return;
  box.classList.toggle('changed', S.pending.has(o.id));
  box.classList.toggle('invalid', S.errors.has(o.id));
  const chg = box.querySelector('[data-chg]');
  if (chg) chg.hidden = !S.pending.has(o.id);
  const err = box.querySelector('.err');
  err.textContent = S.errors.get(o.id) ?? '';
  err.hidden = !S.errors.has(o.id);
}

let navTimer = 0;
function renderNavDots() {
  clearTimeout(navTimer);
  navTimer = setTimeout(renderNav, 150);
}

function updateSave() {
  const n = S.pending.size + (S.spawnDirty ? 1 : 0) + (S.modsDirty ? 1 : 0);
  $('saveText').textContent = n ? t('saveN', n) : t('save');
  $('save').disabled = n === 0 || S.errors.size > 0;
  $('discard').hidden = n === 0;
  call('dirty', { count: n }).catch(() => {});
}

// ---------- actions ----------
async function save() {
  if (!S.pending.size && !S.spawnDirty && !S.modsDirty) { toast(t('nothingToSave')); return; }
  if (S.pending.size) await saveOptions();
  // Spawns before mods: saving mods may add or remove regions of mod maps in the same file.
  if (S.spawnDirty && window.MapView) await window.MapView.save();
  if (S.modsDirty && window.ModsView && await window.ModsView.save()) {
    await guard(() => load(S.server, true));
    if (window.MapView) window.MapView.reload();
    if (window.LaunchView) window.LaunchView.serverChanged();
  }
}

async function saveOptions() {
  const changes = [...S.pending.entries()].map(([id, value]) => {
    const o = S.byId.get(id);
    return { kind: o.kind, key: o.key, value };
  });
  const r = await guard(() => call('save', { server: S.server, changes }));
  if (!r) return;
  if (r.ok) {
    applyState(r.state);
    toast(r.backup ? t('saved', r.backup) : t('nothingToSave'));
  } else {
    S.errors.clear();
    for (const e of r.errors) S.errors.set(e.id, e.message);
    renderMain();
    updateSave();
    toast(r.message || t('saveFailed', r.errors.length), true);
  }
}

function confirmLeave() {
  return (S.pending.size === 0 && !S.spawnDirty && !S.modsDirty) || window.confirm(t('unsaved'));
}

async function showBackups() {
  if (!S.server) return;
  const list = await guard(() => call('backups', { server: S.server }));
  if (!list) return;
  const body = $('dlgBody');
  body.replaceChildren(el('h3', { text: t('backups') + ' — ' + S.server }));
  if (!list.length) body.append(el('p', { class: 'muted', text: t('noBackups') }));
  else {
    body.append(el('table', { class: 'list' },
      el('tr', {}, el('th', { text: '' }), el('th', { text: '' }), el('th', { text: '' }), el('th', { text: '' })),
      list.map(b => el('tr', {},
        el('td', { class: 'mono', text: b.time }),
        el('td', { text: b.reason }),
        el('td', { class: 'muted', text: b.files.join(', ') }),
        el('td', {}, el('button', {
          class: 'btn sm', type: 'button', text: t('restore'),
          onclick: async () => {
            if (!window.confirm(t('restoreConfirm', b.time))) return;
            const r = await guard(() => call('restore', { server: S.server, id: b.id }));
            if (!r) return;
            $('dlg').close();
            applyState(r.state);
            if (window.MapView) window.MapView.reload();
            if (window.ModsView) window.ModsView.reload();
            toast(t('restored', r.before));
          },
        }))))));
  }
  // the world copies of this server (World page), restored here with the other backups
  if (S.target === 'server' && window.WorldView) {
    const sec = await window.WorldView.backupsSection(S.server, () => { $('dlg').close(); showBackups(); });
    if (sec) body.append(sec);
  }
  $('dlg').showModal();
}

function showMcp() {
  const exe = S.init.exe;
  const args = ['--mcp', '--lang', S.lang];
  const json = JSON.stringify({ mcpServers: { 'pz-server-studio': { command: exe, args } } }, null, 2);
  const cli = `claude mcp add pz-server-studio -- "${exe}" ${args.join(' ')}`;
  const copyBtn = text => el('button', { class: 'btn sm', type: 'button', text: t('copy'), onclick: async () => { await call('copy', { text }); toast(t('copied')); } });
  $('dlgBody').replaceChildren(
    el('h3', { text: t('mcpTitle') }),
    el('p', { text: t('mcpHint', exe) }),
    el('p', {}, 'Claude Code:'), el('pre', { class: 'cmd', text: cli }), copyBtn(cli),
    el('p', {}, 'claude_desktop_config.json / .mcp.json:'), el('pre', { class: 'cmd', text: json }), copyBtn(json),
    el('p', { class: 'muted', text: 'PZ Server Studio ' + S.init.version + ' · schema ' + S.init.schemaVersion }),
    el('div', { class: 'update-row' },
      el('button', { class: 'btn sm', type: 'button', text: t('updateCheckNow'), onclick: () => checkUpdate(true) }),
      el('label', { class: 'check' },
        el('input', { type: 'checkbox', checked: S.update ? S.update.auto !== false : true,
          onchange: e => guard(async () => { const r = await call('updateAuto', { on: e.target.checked }); if (S.update) S.update.auto = r.auto; }) }),
        ' ', el('span', { text: t('updateAuto') }))),
  );
  $('dlg').showModal();
}

// ---------- events ----------
$('save').addEventListener('click', save);
$('discard').addEventListener('click', () => {
  S.pending.clear(); S.errors.clear(); renderNav(); renderMain();
  if (S.spawnDirty && window.MapView) window.MapView.discard();
  if (S.modsDirty && window.ModsView) window.ModsView.discard();
  updateSave();
});
$('tabSettings').addEventListener('click', () => showView('settings'));
$('tabMap').addEventListener('click', () => showView('map'));
$('tabWorld').addEventListener('click', () => showView('world'));
$('tabMods').addEventListener('click', () => showView('mods'));
$('tabLaunch').addEventListener('click', () => showView('launch'));
$('tabPlayers').addEventListener('click', () => showView('players'));
$('tabConsole').addEventListener('click', () => showView('console'));
$('themeBtn').addEventListener('click', cycleTheme);
// Simple mode locks options whose wrong value can break the server; advanced unlocks them.
S.mode = localStorage.getItem('mode') === 'advanced' ? 'advanced' : 'simple';
function paintMode() {
  if (!S.texts) return;
  for (const b of $('modeSeg').querySelectorAll('button')) {
    const on = b.dataset.mode === S.mode;
    b.classList.toggle('on', on);
    b.setAttribute('aria-checked', on ? 'true' : 'false');
    b.title = t(b.dataset.mode === 'simple' ? 'modeSimpleHint' : 'modeAdvancedHint');
  }
}
$('modeSeg').addEventListener('click', e => {
  const b = e.target.closest('button[data-mode]');
  if (!b || b.dataset.mode === S.mode) return;
  if (b.dataset.mode === 'advanced' && !window.confirm(t('modeAdvancedConfirm'))) return;
  S.mode = b.dataset.mode;
  localStorage.setItem('mode', S.mode);
  paintMode();
  if (S.data) renderMain();
});
$('targetSeg').addEventListener('click', e => {
  const b = e.target.closest('button[data-target]');
  if (b) setTarget(b.dataset.target);
});
$('server').addEventListener('change', e => {
  if (!confirmLeave()) { e.target.value = S.server; return; }
  guard(() => load(e.target.value));
});
$('lang').addEventListener('change', async e => {
  const r = await guard(() => call('setLang', { lang: e.target.value }));
  if (!r) return;
  S.lang = r.lang;
  S.texts = r.texts;
  applyTexts();
  if (S.server) await guard(() => load(S.server, true));
});
$('pickProfile').addEventListener('click', async () => {
  if (!confirmLeave()) return;
  const r = await guard(() => call('pickProfile'));
  if (r && !r.cancelled) await guard(() => setProfile(r.profile, r.servers, null, r.saves));
});
$('openFolder').addEventListener('click', () => guard(() => call('openFolder', { server: S.server })));
$('backupsBtn').addEventListener('click', showBackups);
$('serversBtn').addEventListener('click', () => window.ServersView.open());
$('presetsBtn').addEventListener('click', () => window.PresetsView.open());
$('mcpBtn').addEventListener('click', showMcp);
let searchTimer = 0;
$('search').addEventListener('input', e => {
  clearTimeout(searchTimer);
  searchTimer = setTimeout(() => { S.query = e.target.value.trim(); renderNav(); renderMain(); $('main').scrollTop = 0; }, 120);
});
$('changedOnly').addEventListener('change', e => { S.changedOnly = e.target.checked; renderNav(); renderMain(); });
document.addEventListener('keydown', e => {
  if (e.ctrlKey && e.key.toLowerCase() === 's') { e.preventDefault(); if (!$('save').disabled) save(); }
  if (e.ctrlKey && e.key.toLowerCase() === 'f') { e.preventDefault(); $('search').focus(); $('search').select(); }
});

window.App = {
  S, call, t, el, icon, toast, guard, updateSave, $, showView, confirmLeave,
  // A preset's values as unsaved changes (checked by the program already); returns how many options change.
  applyPending: changes => {
    let n = 0;
    for (const c of changes) {
      const o = S.byId.get(c.id);
      if (!o) continue;
      if (c.value === fileValue(o) && o.status !== 'invalid') S.pending.delete(o.id); else S.pending.set(o.id, c.value);
      S.errors.delete(o.id);
      n++;
    }
    renderNav(); renderMain(); updateSave();
    return n;
  },
  reloadServer: () => guard(() => load(S.server, true)),
  // After a server was made, copied, renamed or deleted: the new list, with this one chosen.
  setServers: async (servers, pick) => {
    S.servers = servers;
    S.spawnDirty = false; S.modsDirty = false;
    await fillTargets(pick);
    updateSave();
  },
};
applyTheme();
start().then(() => showView(localStorage.getItem('view') || 'settings')).catch(e => toast(e.message, true));
