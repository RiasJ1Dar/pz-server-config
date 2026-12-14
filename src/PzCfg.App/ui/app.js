'use strict';

// ---------- host bridge ----------
let seq = 0;
const waits = new Map();
window.chrome.webview.addEventListener('message', e => {
  const m = e.data;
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
};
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
  document.title = t('title');
  updateSave();
}

// ---------- start ----------
async function start() {
  const r = await call('init');
  S.init = r;
  S.lang = r.lang;
  S.texts = r.texts;
  const lang = $('lang');
  lang.replaceChildren(...r.langs.map(l => el('option', { value: l, text: l === 'uk' ? 'Українська' : 'English' })));
  lang.value = r.lang;
  applyTexts();
  setProfile(r.profile, r.servers, r.server);
}

function setProfile(profile, servers, preferred) {
  $('profile').textContent = profile;
  $('profile').title = profile;
  const sel = $('server');
  sel.replaceChildren(...servers.map(s => el('option', { value: s, text: s })));
  if (!servers.length) {
    S.server = null; S.data = null; S.byId.clear();
    renderBanners();
    renderNav();
    $('main').replaceChildren(el('div', { class: 'empty', text: t('noServers') }));
    return;
  }
  const pick = servers.includes(preferred) ? preferred : (servers.includes('servertest') ? 'servertest' : servers[0]);
  sel.value = pick;
  return load(pick);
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
  if (!S.section || !data.sections.some(s => s.id === S.section)) S.section = data.sections[0]?.id ?? null;
  renderBanners();
  renderNav();
  renderMain();
  updateSave();
}

// ---------- banners ----------
function renderBanners() {
  const b = $('banners');
  b.replaceChildren();
  const d = S.data;
  if (!d) return;
  if (!d.gameFound) b.append(el('div', { class: 'banner', text: t('gameNotFound') }));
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
      nav.append(el('h3', { text: t(s.kind === 'server' ? 'serverFile' : 'sandboxFile') }));
      lastKind = s.kind;
    }
    const count = S.changedOnly ? S.data.options.filter(o => o.section === s.id && differsFromDefault(o)).length : s.count;
    if (S.changedOnly && count === 0) continue;
    nav.append(el('a', {
      class: s.id === S.section && !S.query ? 'active' : '',
      onclick: () => { S.section = s.id; S.query = ''; $('search').value = ''; renderNav(); renderMain(); $('main').scrollTop = 0; },
    }, el('span', {}, s.name, changedIn.has(s.id) ? el('span', { class: 'dot', text: ' •' }) : null), el('span', { class: 'n', text: count })));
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
    title = el('h2', {}, sec?.name ?? '', el('span', { class: 'sub', text: t(sec?.kind === 'sandbox' ? 'sandboxFile' : 'serverFile') }));
  }
  if (S.changedOnly) list = list.filter(differsFromDefault);
  main.append(title);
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
  if (!o.inGameMenu) badges.push(el('span', { class: 'badge', text: t('notInMenu') }));
  if (o.generated) badges.push(el('span', { class: 'badge', text: t('generated') }));
  if (o.status === 'missing') badges.push(el('span', { class: 'badge warn', text: t('statusMissing') }));
  if (o.status === 'invalid') badges.push(el('span', { class: 'badge err', text: t('statusInvalid') + ': ' + o.value }));
  badges.push(el('span', { class: 'badge chg', 'data-chg': '1', text: t('changed'), hidden: !S.pending.has(o.id) }));
  box.append(el('div', { class: 'head' }, el('span', { class: 'name', text: o.name }), el('code', { class: 'key', text: o.key }), badges));

  const ctl = el('div', { class: 'ctl' });
  const onValue = v => change(o, v);
  if (o.type === 'boolean') {
    const cb = el('input', { type: 'checkbox', checked: value === 'true', onchange: e => onValue(e.target.checked ? 'true' : 'false') });
    const lbl = el('span', { text: value === 'true' ? t('on') : t('off') });
    cb.addEventListener('change', () => { lbl.textContent = cb.checked ? t('on') : t('off'); });
    ctl.append(el('label', { class: 'switch' }, cb, lbl));
  } else if (o.type === 'enum') {
    const opts = (o.enumLabels ?? []).map((l, i) => el('option', { value: String(i + 1), text: `${i + 1} — ${l}` }));
    if (value && !opts.some(x => x.value === value)) opts.push(el('option', { value, text: value }));
    const sel = el('select', { onchange: e => onValue(e.target.value) }, opts);
    sel.value = value;
    ctl.append(sel);
  } else if (o.type === 'text') {
    ctl.append(el('textarea', { spellcheck: 'false', oninput: e => onValue(e.target.value) }, value));
    ctl.append(el('span', { class: 'muted', text: t('textHint') }));
  } else {
    const isSecret = secret.test(o.key);
    const inp = el('input', {
      type: isSecret ? 'password' : 'text', value, spellcheck: 'false', autocomplete: 'off',
      inputmode: o.type === 'integer' ? 'numeric' : o.type === 'double' ? 'decimal' : null,
      maxlength: o.maxLength > 0 ? o.maxLength : null,
      oninput: e => onValue(e.target.value),
    });
    ctl.append(inp);
    if (isSecret) {
      const eye = el('button', { class: 'link small', type: 'button', text: '👁', onclick: () => { inp.type = inp.type === 'password' ? 'text' : 'password'; } });
      ctl.append(eye);
    }
  }
  box.append(ctl);

  const descSrc = o.descriptionSource === 'app' ? el('span', { class: 'badge', text: t('descOwn') }) : null;
  box.append(el('div', { class: 'desc' }, o.description ?? t('noDesc'), descSrc ? ' ' : null, descSrc));
  box.append(el('div', { class: 'err', hidden: !S.errors.has(o.id), text: S.errors.get(o.id) ?? '' }));

  const foot = el('div', { class: 'foot' });
  if (o.default !== null && o.default !== undefined) {
    const shown = o.type === 'enum' ? `${o.default} — ${(o.enumLabels ?? [])[Number(o.default) - 1] ?? ''}`
      : o.type === 'boolean' ? (o.default === 'true' ? t('on') : t('off'))
      : (o.default === '' ? '""' : o.default);
    foot.append(el('span', {}, t('default') + ': ', el('code', { text: shown })));
    foot.append(el('button', { class: 'link small', type: 'button', text: t('resetDefault'), onclick: () => resetDefault(o) }));
  }
  if ((o.type === 'integer' || o.type === 'double') && o.min !== undefined && o.max !== undefined)
    foot.append(el('span', { text: `${t('range')}: ${o.min} … ${o.max}` }));
  box.append(foot);
  if (S.pending.has(o.id)) box.classList.add('changed');
  if (S.errors.has(o.id)) box.classList.add('invalid');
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
    const r = await guard(() => call('validate', { kind: o.kind, key: o.key, value: v }));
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
  const n = S.pending.size;
  const btn = $('save');
  btn.textContent = n ? t('saveN', n) : t('save');
  btn.disabled = n === 0 || S.errors.size > 0;
  $('discard').hidden = n === 0;
  call('dirty', { count: n }).catch(() => {});
}

// ---------- actions ----------
async function save() {
  if (!S.pending.size) { toast(t('nothingToSave')); return; }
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
    toast(t('saveFailed', r.errors.length), true);
  }
}

function confirmLeave() {
  return S.pending.size === 0 || window.confirm(t('unsaved'));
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
          class: 'small', type: 'button', text: t('restore'),
          onclick: async () => {
            if (!window.confirm(t('restoreConfirm', b.time))) return;
            const r = await guard(() => call('restore', { server: S.server, id: b.id }));
            if (!r) return;
            $('dlg').close();
            applyState(r.state);
            toast(t('restored', r.before));
          },
        }))))));
  }
  $('dlg').showModal();
}

function showMcp() {
  const exe = S.init.exe;
  const args = ['--mcp', '--lang', S.lang];
  const json = JSON.stringify({ mcpServers: { 'pz-server-config': { command: exe, args } } }, null, 2);
  const cli = `claude mcp add pz-server-config -- "${exe}" ${args.join(' ')}`;
  const copyBtn = text => el('button', { class: 'small', type: 'button', text: t('copy'), onclick: async () => { await call('copy', { text }); toast(t('copied')); } });
  $('dlgBody').replaceChildren(
    el('h3', { text: t('mcpTitle') }),
    el('p', { text: t('mcpHint', exe) }),
    el('p', {}, 'Claude Code:'), el('pre', { class: 'cmd', text: cli }), copyBtn(cli),
    el('p', {}, 'claude_desktop_config.json / .mcp.json:'), el('pre', { class: 'cmd', text: json }), copyBtn(json),
    el('p', { class: 'muted', text: 'PZ Server Config ' + S.init.version + ' · schema ' + S.init.schemaVersion }),
  );
  $('dlg').showModal();
}

// ---------- events ----------
$('save').addEventListener('click', save);
$('discard').addEventListener('click', () => { S.pending.clear(); S.errors.clear(); renderNav(); renderMain(); updateSave(); });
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
  if (r && !r.cancelled) await guard(() => setProfile(r.profile, r.servers, null));
});
$('openFolder').addEventListener('click', () => guard(() => call('openFolder', { server: S.server })));
$('backupsBtn').addEventListener('click', showBackups);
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

start().catch(e => toast(e.message, true));
