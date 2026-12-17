'use strict';

// Basements page: the game's ready-made basements and bunkers, placed on the map (shared with map.js) into a mod that
// adds them through the Basements API. The host checks each spot against the map files and writes the mod.
(() => {
  const { S, call, t, el, icon, toast, guard, $ } = window.App;
  const map = () => window.MapView.api;

  const COLORS = { ok: '#22c55e', warn: '#f59e0b', block: '#ef4444', none: '#38bdf8' };
  const B = {
    server: null, state: null, stale: true, byName: new Map(),
    project: null, saved: '', checks: new Map(),
    q: '', size: '', group: '', sort: localStorage.getItem('bsmSort') || 'small', sel: null,
    placing: null, hover: null, cand: null, seq: 0,
  };

  // ---------- state ----------
  async function load(force = false) {
    if (!S.server) { B.state = null; return; }
    if (!force && !B.stale && B.server === S.server) return;
    const st = await guard(() => call('bsmState', { server: S.server }));
    if (!st) return;
    const same = B.server === st.server;
    B.server = st.server;
    B.state = st;
    B.stale = false;
    B.byName = new Map((st.items ?? []).map(i => [i.name, i]));
    if (!same || !B.project) openProject(st.projects?.[0] ?? null, true);
    else {
      const p = st.projects?.find(x => x.modId === B.project.modId);
      if (p) B.project.inMods = p.inMods;
    }
  }

  const key = p => JSON.stringify({ modId: p.modId, name: p.name, placements: p.placements.map(q => [q.basement, q.x, q.y, q.z ?? 0]) });
  const dirty = () => !!B.project && key(B.project) !== B.saved;

  function newProject() {
    const base = (S.server || 'Server').replace(/[^A-Za-z0-9_-]/g, '') || 'Server';
    const used = new Set((B.state?.projects ?? []).map(p => p.modId.toLowerCase()));
    let id = base + 'Basements', n = 2;
    while (used.has(id.toLowerCase())) id = base + 'Basements' + n++;
    return { modId: id, name: id, placements: [], inMods: false, isNew: true };
  }

  function openProject(p, quiet = false) {
    if (!quiet && dirty() && !window.confirm(t('bsmDiscard', B.project.name))) return false;
    B.project = p ? JSON.parse(JSON.stringify(p)) : newProject();
    B.saved = p ? key(B.project) : '';
    B.checks.clear();
    B.cand = null;
    B.placing = null;
    if (B.project.placements.length) recheckAll();
    return true;
  }

  // ---------- map drawing ----------
  function rect(g, x, y, w, h, color, dashed, fill) {
    const [x0, y0] = map().toScreen(x, y);
    const [x1, y1] = map().toScreen(x + w, y + h);
    g.save();
    if (fill) { g.globalAlpha = .2; g.fillStyle = color; g.fillRect(x0, y0, x1 - x0, y1 - y0); g.globalAlpha = 1; }
    g.setLineDash(dashed ? [6, 4] : []);
    g.lineWidth = 2;
    g.strokeStyle = 'rgba(0,0,0,.7)';
    g.strokeRect(x0 - 1, y0 - 1, x1 - x0 + 2, y1 - y0 + 2);
    g.strokeStyle = color;
    g.strokeRect(x0, y0, x1 - x0, y1 - y0);
    g.restore();
    return [x0, y0, x1, y1];
  }

  function stairs(g, item, x, y, color) {
    const n = item.dir === 'W' ? [[x, y], [x + 1, y], [x + 2, y]] : [[x, y], [x, y + 1], [x, y + 2]];
    const sc = map().scale();
    if (sc < 2) {
      const [sx, sy] = map().toScreen(x + .5, y + .5);
      g.beginPath();
      g.arc(sx, sy, 4.5, 0, Math.PI * 2);
      g.fillStyle = '#ffffff';
      g.fill();
      g.lineWidth = 2;
      g.strokeStyle = color;
      g.stroke();
      return;
    }
    for (const [qx, qy] of n) {
      const [a, b] = map().toScreen(qx, qy);
      g.fillStyle = 'rgba(255,255,255,.85)';
      g.fillRect(a + 1, b + 1, sc - 2, sc - 2);
    }
  }

  function footprint(item, x, y) { return { x: x - item.sx, y: y - item.sy, w: item.w, h: item.h }; }

  function label(g, text, x, y, color) {
    g.font = '600 12px "Segoe UI", system-ui, sans-serif';
    g.textBaseline = 'bottom';
    g.lineJoin = 'round';
    g.lineWidth = 3.5;
    g.strokeStyle = 'rgba(0,0,0,.85)';
    g.strokeText(text, x, y - 4);
    g.fillStyle = color;
    g.fillText(text, x, y - 4);
  }

  function draw(g, r, scale) {
    if (!B.project) return;
    B.project.placements.forEach((q, i) => {
      const item = B.byName.get(q.basement);
      if (!item) return;
      const f = footprint(item, q.x, q.y);
      const color = COLORS[B.checks.get(i)?.status ?? 'none'];
      const [x0, y0] = rect(g, f.x, f.y, f.w, f.h, color, false, true);
      stairs(g, item, q.x, q.y, color);
      if (scale >= 0.6) label(g, item.title, x0, y0, color);
    });
    const c = B.cand;
    if (c) {
      const item = B.byName.get(c.name);
      const color = COLORS[c.result?.status ?? 'none'];
      const f = footprint(item, c.x, c.y);
      rect(g, f.x, f.y, f.w, f.h, color, !c.result, true);
      stairs(g, item, c.x, c.y, color);
    }
    if (B.placing && B.hover) {
      const item = B.byName.get(B.placing);
      const f = footprint(item, B.hover[0], B.hover[1]);
      rect(g, f.x, f.y, f.w, f.h, '#ffffff', true, false);
      stairs(g, item, B.hover[0], B.hover[1], '#ffffff');
    }
  }

  // ---------- placing ----------
  function startPlacing(name) {
    B.placing = name;
    B.hover = null;
    B.cand = null;
    map().mapEl().classList.add('adding');
    map().mapEl().focus();
    const item = B.byName.get(name);
    if (map().scale() < 0.6 && B.project.placements.length === 0 && map().ready()) {
      // Far out the footprint is a dot: zoom to where the map was centred.
      const v = window.MapView._state.view;
      if (v) map().fit([v.cx - 150, v.cy - 100, v.cx + 150, v.cy + 100]);
    }
    renderAll();
    $('mapSide').scrollTop = 0;
    return item;
  }

  function stopPlacing() {
    B.placing = null;
    B.hover = null;
    map().mapEl().classList.remove('adding');
  }

  async function checkAt(name, x, y) {
    const id = ++B.seq;
    B.cand = { name, x, y, result: null };
    renderAll();
    const r = await guard(() => call('bsmCheck', { server: S.server, name, x, y, placements: B.project.placements }));
    if (id !== B.seq || !B.cand) return;
    B.cand.result = r ?? { status: 'block', problems: [], warnings: [] };
    renderAll();
    document.querySelector('#mapSide .bsm-cand')?.scrollIntoView({ block: 'nearest' });
  }

  function addCandidate() {
    const c = B.cand;
    if (!c?.result || c.result.status === 'block') return;
    B.project.placements.push({ basement: c.name, x: c.x, y: c.y, z: 0 });
    B.checks.set(B.project.placements.length - 1, c.result);
    B.cand = null;
    stopPlacing();
    renderAll();
  }

  async function recheckAll() {
    const list = B.project.placements;
    const id = ++B.seq;
    const res = await Promise.all(list.map(q => call('bsmCheck', { server: S.server, name: q.basement, x: q.x, y: q.y, placements: list }).catch(() => null)));
    if (id !== B.seq) return;
    B.checks.clear();
    res.forEach((r, i) => { if (r) B.checks.set(i, r); });
    renderAll();
  }

  function goTo(name, x, y) {
    const item = B.byName.get(name);
    if (!item) return;
    const f = footprint(item, x, y);
    const pad = Math.max(30, Math.max(f.w, f.h) * 0.8);
    map().fit([f.x - pad, f.y - pad, f.x + f.w + pad, f.y + f.h + pad]);
  }

  function closeup(name, x, y, result) {
    const item = B.byName.get(name);
    if (!item || !map().lots()) return;
    const f = footprint(item, x, y);
    const color = COLORS[result?.status ?? 'none'];
    window.MapView.iso({
      x: Math.round(f.x + f.w / 2), y: Math.round(f.y + f.h / 2),
      title: `${item.title} — ${x}, ${y}`,
      hint: t('bsmFootprint', f.w, f.h, item.levels ?? '?'),
      marks: [
        { x: f.x, y: f.y, w: f.w, h: f.h, z: 0, color },
        { x, y, z: 0, color: '#ffffff', label: t('bsmStairsAt', x, y) },
      ],
    });
  }

  // ---------- side panel ----------
  function renderAll() {
    if (S.view !== 'basements') return;
    map().renderSide();
    map().draw();
  }

  function renderSide(side) {
    side.replaceChildren();
    side.classList.add('bsm-side');
    if (!S.server) { side.append(el('div', { class: 'empty', text: t('mapNoServer') })); return; }
    if (!B.state) { side.append(el('div', { class: 'empty', text: '…' })); return; }
    if (!B.state.ok) { side.append(el('div', { class: 'panel' }, el('h3', { text: t('bsmTitle') }), el('div', { class: 'banner err', text: t('bsmNoGame') }))); return; }
    if (B.placing) side.append(el('div', { class: 'banner info bsm-placing' }, el('div', { text: t('bsmPlacing') }),
      el('button', { class: 'btn ghost sm', type: 'button', onclick: () => window.BasementsView.escape() }, t('bsmCancel'))));
    side.append(projectPanel());
    if (B.cand) side.append(candidatePanel());
    side.append(catalogPanel());
  }

  function actBtn(name, label, fn, disabled = false) {
    const b = el('button', { class: 'btn ghost icon', type: 'button', title: label, 'aria-label': label, disabled }, icon(name));
    b.addEventListener('click', e => { e.stopPropagation(); fn(); });
    return b;
  }

  function projectPanel() {
    const st = B.state, p = B.project;
    const panel = el('div', { class: 'panel' }, el('h3', {}, t('bsmProject'), el('span', { class: 'muted', text: t('bsmPlacements', p.placements.length) })));
    const pick = el('select', { 'aria-label': t('bsmProjectOpen') },
      (st.projects ?? []).map(x => el('option', { value: x.modId, text: x.name === x.modId ? x.modId : `${x.name} (${x.modId})` })),
      el('option', { value: '', text: '+ ' + t('bsmProjectNew') }));
    pick.value = p.isNew ? '' : p.modId;
    pick.addEventListener('change', () => {
      const next = pick.value ? st.projects.find(x => x.modId === pick.value) : null;
      if (!openProject(next)) pick.value = p.isNew ? '' : p.modId;
      renderAll();
    });
    panel.append(el('label', { class: 'stack' }, t('bsmProjectOpen'), pick));
    // Typing changes the project; the panel is drawn again when the field is left.
    const name = el('input', { type: 'text', value: p.name, 'aria-label': t('bsmModName'), oninput: e => { p.name = e.target.value; }, onchange: renderAll });
    const id = el('input', { type: 'text', value: p.modId, spellcheck: 'false', 'aria-label': t('bsmModId'), readonly: !p.isNew,
      oninput: e => { p.modId = e.target.value.trim(); }, onchange: renderAll });
    panel.append(el('label', { class: 'stack' }, t('bsmModName'), name));
    panel.append(el('label', { class: 'stack' }, t('bsmModId'), id));

    const ul = el('ul', { class: 'regions bsm-list' });
    if (!p.placements.length) panel.append(el('p', { class: 'hint', text: t('bsmIntro') }), el('p', { class: 'hint', text: t('bsmNoPlacements') }));
    p.placements.forEach((q, i) => {
      const item = B.byName.get(q.basement);
      const chk = B.checks.get(i);
      const msgs = chk ? [...chk.problems, ...chk.warnings] : [];
      ul.append(el('li', {
        class: 'region', tabindex: '0', title: msgs.join('\n'),
        onclick: e => { if (!e.target.closest('.acts')) goTo(q.basement, q.x, q.y); },
        onkeydown: e => { if (e.key === 'Enter') goTo(q.basement, q.x, q.y); },
      }, el('span', { class: 'sw', style: `background:${COLORS[chk?.status ?? 'none']}` }),
        el('span', { class: 'nm', title: item?.title ?? q.basement, text: item?.title ?? q.basement }),
        el('span', { class: 'cnt mono', text: `${q.x}, ${q.y}` }),
        chk?.lift ? el('span', { class: 'bsm-lift-tag', title: t('bsmLift', liftLevels(chk.lift)), text: t('bsmLiftTag') }) : null,
        el('div', { class: 'acts' },
          actBtn('cube', t('bsmCloseup'), () => closeup(q.basement, q.x, q.y, chk)),
          actBtn('x', t('bsmRemove'), () => { p.placements.splice(i, 1); B.checks.clear(); renderAll(); recheckAll(); })),
        chk?.status === 'block' ? el('div', { class: 'meta', text: chk.problems[0] ?? '' }) : null));
    });
    if (p.placements.length) panel.append(ul);

    if (p.ownMap) panel.append(el('div', { class: 'banner' }, el('div', { text: t('bsmOwnMap') })));
    const saveBtn = el('button', { class: 'btn primary sm', type: 'button', disabled: !p.placements.length || p.ownMap, onclick: saveMod }, icon('save'), t('bsmSave'));
    const row = el('div', { class: 'row' }, saveBtn);
    if (p.placements.length) row.append(el('button', { class: 'btn sm', type: 'button', onclick: recheckAll }, icon('refresh'), t('bsmRecheck')));
    panel.append(row);
    if (dirty() && p.placements.length) panel.append(el('p', { class: 'hint warn-text', text: t('bsmUnsaved') }));

    if (!p.isNew || B.saved) {
      if (p.inMods) panel.append(el('p', { class: 'hint ok-text', text: t('bsmInMods') }));
      else panel.append(el('div', { class: 'banner' }, el('div', { text: t('bsmNotInMods') }),
        el('button', { class: 'btn sm', type: 'button', style: 'margin-top:6px', onclick: addToMods }, icon('puzzle'), t('bsmAddToMods'))));
    }
    if (p.placements.some((q, i) => B.checks.get(i)?.lift)) panel.append(liftModNote(st.liftMod));
    if (p.placements.length) {
      if (st.world) panel.append(el('div', { class: 'banner' }, el('div', { text: t('bsmWorldBanner') }),
        el('button', { class: 'btn sm', type: 'button', style: 'margin-top:6px', onclick: newWorld }, icon('refresh'), t('bsmWorldNew'))));
      else panel.append(el('p', { class: 'hint', text: t('bsmWorldNone') }));
    }
    return panel;
  }

  // The lift is a separate, optional mod: say whether the server has it, and add it to Mods= when it is installed.
  function liftModNote(m) {
    if (!m) return null;
    if (m.inMods) return el('p', { class: 'hint ok-text', text: t('bsmLiftModOn') });
    const box = el('div', { class: 'banner' }, el('div', { text: t('bsmLiftModOff', m.id) }));
    if (m.installed) box.append(el('button', { class: 'btn sm', type: 'button', style: 'margin-top:6px', onclick: addLiftMod }, icon('puzzle'), t('bsmLiftModAdd')));
    else box.append(el('div', { class: 'hint', style: 'margin-top:6px', text: t('bsmLiftModGet') }));
    return box;
  }

  async function addLiftMod() {
    const r = await guard(() => call('bsmAddToMods', { server: S.server, modId: B.state.liftMod.id }));
    if (!r) return;
    if (!r.ok) { toast(r.error || r.notes.join('; '), true); return; }
    if (r.backup) toast(t('bsmAddedToMods', r.backup));
    await window.App.reloadServer();
    if (window.ModsView) window.ModsView.reload();
    B.stale = true;
    await load(true);
    renderAll();
  }

  // "−4" or "−13, −14, −15": the levels the bunker lift stops at.
  const liftLevels = zs => zs.map(z => String(z).replace('-', '−')).join(', ');

  function candidatePanel() {
    const c = B.cand, item = B.byName.get(c.name), r = c.result;
    const panel = el('div', { class: 'panel sel-panel bsm-cand' }, el('h3', { text: item.title }));
    panel.append(el('p', { class: 'hint mono', text: t('bsmStairsAt', c.x, c.y) }));
    if (!r) panel.append(el('p', { class: 'hint', text: t('bsmChecking') }));
    else {
      panel.append(el('div', { class: 'bsm-status ' + r.status }, el('span', { class: 'sw', style: `background:${COLORS[r.status]}` }), t('bsmStatus_' + r.status)));
      if (r.problems.length) panel.append(el('ul', { class: 'bsm-msgs err' }, r.problems.map(m => el('li', { text: m }))));
      if (r.warnings.length) panel.append(el('ul', { class: 'bsm-msgs warn' }, r.warnings.map(m => el('li', { text: m }))));
      if (r.footprint) panel.append(el('p', { class: 'hint', text: t('bsmFootprint', r.footprint.w, r.footprint.h, r.footprint.levels ?? '?') }));
      if (r.lift) panel.append(el('p', { class: 'hint bsm-lift', text: t('bsmLift', liftLevels(r.lift)) }));
    }
    panel.append(el('div', { class: 'row wrap' },
      el('button', { class: 'btn primary sm', type: 'button', disabled: !r || r.status === 'block', onclick: addCandidate }, icon('plus'), t('bsmAdd')),
      el('button', { class: 'btn sm', type: 'button', disabled: !map().lots(), onclick: () => closeup(c.name, c.x, c.y, r) }, icon('cube'), t('bsmCloseup')),
      el('button', { class: 'btn ghost sm', type: 'button', onclick: () => { B.cand = null; stopPlacing(); renderAll(); } }, t('bsmCancel'))));
    return panel;
  }

  const area = i => i.w * i.h;
  function filtered() {
    const q = B.q.toLowerCase();
    let list = (B.state.items ?? []).filter(i =>
      (!q || i.title.toLowerCase().includes(q) || i.name.toLowerCase().includes(q)) &&
      (!B.group || i.group === B.group) &&
      (!B.size || (B.size === 's' ? area(i) <= 150 : B.size === 'm' ? area(i) > 150 && area(i) <= 600 : area(i) > 600)));
    const by = {
      small: (a, b) => area(a) - area(b) || a.title.localeCompare(b.title),
      big: (a, b) => area(b) - area(a) || a.title.localeCompare(b.title),
      deep: (a, b) => (b.levels ?? 0) - (a.levels ?? 0) || area(b) - area(a),
      name: (a, b) => a.title.localeCompare(b.title, S.lang),
    }[B.sort] ?? (() => 0);
    return list.sort(by);
  }

  let searchTimer = 0;
  function catalogPanel() {
    const all = B.state.items ?? [];
    const list = filtered();
    const panel = el('div', { class: 'panel bsm-catalog' }, el('h3', {}, t('bsmCatalog'), el('span', { class: 'muted', text: t('bsmCount', list.length, all.length) })));
    const search = el('input', { type: 'search', value: B.q, placeholder: t('bsmSearch'), 'aria-label': t('bsmSearch') });
    search.addEventListener('input', () => {
      clearTimeout(searchTimer);
      searchTimer = setTimeout(() => {
        B.q = search.value.trim();
        const at = search.selectionStart;
        renderAll();
        const s2 = document.querySelector('#mapSide .bsm-catalog input[type=search]');
        if (s2) { s2.focus(); s2.setSelectionRange(at, at); }
      }, 150);
    });
    panel.append(search);
    const seg = el('div', { class: 'seg', title: t('bsmSizeHint') }, [['', 'bsmSizeAll'], ['s', 'bsmSizeS'], ['m', 'bsmSizeM'], ['l', 'bsmSizeL']].map(([v, k]) =>
      el('button', { type: 'button', class: B.size === v ? 'on' : null, text: t(k), onclick: () => { B.size = v; renderAll(); } })));
    panel.append(seg);
    const groups = [...new Set(all.map(i => i.group))];
    const grp = el('select', { 'aria-label': t('bsmGroupAll') }, el('option', { value: '', text: t('bsmGroupAll') }), groups.map(g => el('option', { value: g, text: g })));
    grp.value = B.group;
    grp.addEventListener('change', () => { B.group = grp.value; renderAll(); });
    const sort = el('select', { 'aria-label': t('bsmSort'), title: t('bsmSort') }, ['small', 'big', 'deep', 'name'].map(v =>
      el('option', { value: v, text: t('bsmSort' + v[0].toUpperCase() + v.slice(1)) })));
    sort.value = B.sort;
    sort.addEventListener('change', () => { B.sort = sort.value; localStorage.setItem('bsmSort', B.sort); renderAll(); });
    panel.append(el('div', { class: 'row' }, grp, sort));

    const ul = el('ul', { class: 'bsm-items', role: 'listbox', 'aria-label': t('bsmCatalog') });
    for (const i of list.slice(0, 400)) {
      const sel = B.sel === i.name;
      const li = el('li', {
        class: 'bsm-item' + (sel ? ' sel' : ''), role: 'option', tabindex: '0', 'aria-selected': sel ? 'true' : 'false',
        onclick: e => { if (e.target.closest('.bsm-card')) return; B.sel = sel ? null : i.name; renderAll(); },
        onkeydown: e => { if ((e.key === 'Enter' || e.key === ' ') && !e.target.closest('.bsm-card')) { e.preventDefault(); B.sel = sel ? null : i.name; renderAll(); } },
      }, el('div', { class: 'bsm-title', text: i.title }),
        el('div', { class: 'bsm-meta', text: t('bsmMeta', i.w, i.h, i.levels ?? '?', t(i.dir === 'W' ? 'bsmDirW' : 'bsmDirN')) }));
      if (sel) li.append(card(i));
      ul.append(li);
    }
    panel.append(ul);
    return panel;
  }

  function card(i) {
    const box = el('div', { class: 'bsm-card' });
    const img = new Image();
    img.alt = t('bsmThumb');
    img.className = 'bsm-thumb';
    img.loading = 'lazy';
    img.onerror = () => img.remove();
    img.src = 'bsm.png?name=' + encodeURIComponent(i.name);
    box.append(img);
    if (i.info?.length) box.append(el('ul', { class: 'bsm-info' }, i.info.map(s => el('li', { text: s }))));
    if (!i.byGame) box.append(el('p', { class: 'hint', text: t('bsmNotByGame') }));
    box.append(el('button', { class: 'btn primary sm', type: 'button', onclick: () => startPlacing(i.name) }, icon('pin'), t('bsmPlace')));
    return box;
  }

  // ---------- saving ----------
  async function saveMod() {
    const p = B.project;
    const r = await guard(() => call('bsmSave', { server: S.server, modId: p.modId, name: p.name, placements: p.placements }));
    if (!r) return;
    B.project = { ...r.project, isNew: false };
    B.saved = key(B.project);
    toast(r.backup ? t('bsmSavedBackup', r.dir, r.backup) : t('bsmSaved', r.dir));
    for (const w of r.warnings) toast(w, true);
    B.stale = true;
    await load(true);
    renderAll();
  }

  async function addToMods() {
    if (dirty() || B.project.isNew) { toast(t('bsmSaveFirst'), true); return; }
    const r = await guard(() => call('bsmAddToMods', { server: S.server, modId: B.project.modId }));
    if (!r) return;
    if (!r.ok) { toast(r.error || r.notes.join('; '), true); return; }
    B.project.inMods = true;
    if (r.backup) toast(t('bsmAddedToMods', r.backup));
    await window.App.reloadServer();
    if (window.ModsView) window.ModsView.reload();
    B.stale = true;
    await load(true);
    renderAll();
  }

  async function newWorld() {
    if (!window.confirm(t('bsmWorldConfirm', S.server))) return;
    const r = await guard(() => call('bsmNewWorld', { server: S.server }));
    if (!r) return;
    toast(t('bsmWorldMoved', r.dir));
    B.stale = true;
    await load(true);
    renderAll();
  }

  window.BasementsView = {
    renderSide,
    draw,
    note: () => '',
    placing: () => !!B.placing,
    hover(wx, wy) {
      if (!B.placing) return false;
      const h = [Math.floor(wx), Math.floor(wy)];
      if (B.hover && B.hover[0] === h[0] && B.hover[1] === h[1]) return false;
      B.hover = h;
      return true;
    },
    click(wx, wy) {
      if (!B.placing) return;
      checkAt(B.placing, Math.floor(wx), Math.floor(wy));
    },
    escape() {
      if (!B.placing && !B.cand) return;
      B.cand = null;
      stopPlacing();
      renderAll();
    },
    isoCenter: true,
    closeup() {
      if (B.cand) return closeup(B.cand.name, B.cand.x, B.cand.y, B.cand.result);
      const v = window.MapView._state.view;
      const q = B.project?.placements.find(p => {
        const f = footprint(B.byName.get(p.basement) ?? { sx: 0, sy: 0, w: 1, h: 1 }, p.x, p.y);
        return v && v.cx >= f.x - 40 && v.cx <= f.x + f.w + 40 && v.cy >= f.y - 40 && v.cy <= f.y + f.h + 40;
      });
      if (q) return closeup(q.basement, q.x, q.y, B.checks.get(B.project.placements.indexOf(q)));
      if (v) window.MapView.iso({ x: Math.round(v.cx), y: Math.round(v.cy), marks: [] });
    },
    async show() {
      await load();
      renderAll();
    },
    serverChanged() {
      if (S.server !== B.server) { B.stale = true; B.project = null; stopPlacingSafe(); }
      if (S.view === 'basements') window.BasementsView.show();
    },
    texts() { B.stale = true; if (S.view === 'basements') window.BasementsView.show(); },
    _state: B,
  };

  function stopPlacingSafe() { B.placing = null; B.hover = null; B.cand = null; window.MapView?.api?.mapEl().classList.remove('adding'); }

  // Leaving the page ends placing.
  document.addEventListener('click', e => {
    if (e.target.closest('.rail-btn') && !e.target.closest('#tabBasements')) stopPlacingSafe();
  }, true);
})();
