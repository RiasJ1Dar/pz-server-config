'use strict';

// Spawn map: the world picture (tiles from the game's spawnSelectImagePyramid.zip), spawn regions and their points.
// Coordinates are world squares; the picture maps bounds [x0,y0,x1,y1] onto width × height pixels at level 0.
(() => {
  const { S, call, t, el, icon, toast, guard, updateSave, $ } = window.App;

  const PALETTE = ['#f59e0b', '#38bdf8', '#a78bfa', '#f472b6', '#34d399', '#fb923c', '#facc15', '#818cf8', '#2dd4bf', '#e879f9', '#a3e635', '#fda4af'];
  const OWN = '#22c55e';

  const M = {
    server: null, stale: true, state: null, regions: [], original: null,
    sel: -1, prof: '', editProf: 'unemployed', adding: false, selPt: null, hidden: new Set(),
    view: null, tiles: new Map(), drag: null, hover: null,
    detail: localStorage.getItem('mapDetail') !== '0', types: localStorage.getItem('mapTypes') === '1',
  };
  const DETAIL = 0.35; // screen pixels per square from which the detailed map (and region labels) is shown
  // The basements page shows this map with its own side panel, drawing and clicks (basements.js).
  const ext = () => (S.view === 'basements' ? window.BasementsView : null);

  // ---------- helpers ----------
  const clone = o => JSON.parse(JSON.stringify(o));
  const colorOf = i => (M.regions[i]?.editable ? OWN : PALETTE[i % PALETTE.length]);
  const kindLabel = r => r.file ? t('regionMap') : r.inline ? t('regionInline') : t('regionOwn');
  const profName = id => M.state?.professions.find(p => p.id === id)?.name ?? id;

  function dirty(on = true) {
    S.spawnDirty = on;
    updateSave();
  }

  // ---------- loading ----------
  async function load(force = false) {
    if (!S.server) { M.state = null; renderSide(); draw(); return; }
    if (!force && !M.stale && M.server === S.server) return;
    const st = await guard(() => call('spawns', { server: S.server }));
    if (!st) return;
    apply(st);
  }

  function apply(st) {
    const sameServer = M.server === st.server;
    M.server = st.server;
    M.state = st;
    M.regions = clone(st.regions);
    M.original = JSON.stringify(slim(M.regions));
    M.stale = false;
    if (!sameServer) { M.sel = -1; M.hidden.clear(); M.view = null; M.prof = ''; }
    if (M.sel >= M.regions.length) M.sel = -1;
    M.selPt = null;
    M.adding = false;
    dirty(false);
    clearTiles();
    renderSide();
    layerButtons();
    if (!M.view) fit(); else draw();
  }

  function slim(regions) {
    return regions.map(r => ({
      name: r.name, file: r.file ?? null, serverFile: r.serverFile ?? null, inline: !!r.inline,
      professions: r.editable ? r.professions.map(p => ({ name: p.name, points: p.points })) : null,
    }));
  }

  function touched() {
    dirty(JSON.stringify(slim(M.regions)) !== M.original);
  }

  // ---------- view (pan & zoom) ----------
  const mapEl = () => $('map');

  function worldBounds() {
    const pts = allPoints(true);
    if (pts.length) {
      let x0 = Infinity, y0 = Infinity, x1 = -Infinity, y1 = -Infinity;
      for (const p of pts) { x0 = Math.min(x0, p.x); y0 = Math.min(y0, p.y); x1 = Math.max(x1, p.x); y1 = Math.max(y1, p.y); }
      const pad = Math.max(150, (x1 - x0) * .08, (y1 - y0) * .08);
      return [x0 - pad, y0 - pad, x1 + pad, y1 + pad];
    }
    const b = M.state?.map?.bounds;
    return b ? [b[0], b[1], b[2], b[3]] : [0, 0, 20000, 16000];
  }

  function fit(bounds) {
    const r = mapEl().getBoundingClientRect();
    if (r.width < 10) { M.view = null; return; }
    const [x0, y0, x1, y1] = bounds ?? worldBounds();
    const scale = Math.min(r.width / Math.max(1, x1 - x0), r.height / Math.max(1, y1 - y0));
    M.view = { cx: (x0 + x1) / 2, cy: (y0 + y1) / 2, scale: Math.min(Math.max(scale, 0.01), 16) };
    draw();
  }

  function toScreen(x, y) {
    const r = mapEl().getBoundingClientRect();
    return [(x - M.view.cx) * M.view.scale + r.width / 2, (y - M.view.cy) * M.view.scale + r.height / 2];
  }
  function toWorld(sx, sy) {
    const r = mapEl().getBoundingClientRect();
    return [(sx - r.width / 2) / M.view.scale + M.view.cx, (sy - r.height / 2) / M.view.scale + M.view.cy];
  }
  function zoomAt(factor, sx, sy) {
    if (!M.view) return;
    const [wx, wy] = toWorld(sx, sy);
    M.view.scale = Math.min(Math.max(M.view.scale * factor, 0.01), 16);
    const [nx, ny] = toWorld(sx, sy);
    M.view.cx += wx - nx;
    M.view.cy += wy - ny;
    draw();
  }

  // ---------- tiles ----------
  function clearTiles() {
    M.tiles.clear();
    $('tiles').replaceChildren();
  }

  function drawTiles() {
    const info = M.state?.map;
    const box = $('tiles');
    if ((!info && !M.state?.lots) || !M.view) { box.replaceChildren(); M.tiles.clear(); return; }
    const r = mapEl().getBoundingClientRect();
    const want = new Set();
    if (info) placePicture(info, r, box, want);
    placeLots(r, box, want);
    for (const [key, img] of M.tiles) if (!want.has(key)) { img.remove(); M.tiles.delete(key); }
    renderLegend();
  }

  function detailOn() { return !!(M.state?.lots && M.detail && M.view && M.view.scale >= DETAIL); }

  // The detailed map: one 256x256 picture per map cell, drawn by the program from the map files.
  function placeLots(r, box, want) {
    if (!detailOn()) return;
    const style = M.types ? 'types' : 'plain';
    const [wx0, wy0] = toWorld(0, 0);
    const [wx1, wy1] = toWorld(r.width, r.height);
    const cx0 = Math.floor(wx0 / 256), cy0 = Math.floor(wy0 / 256), cx1 = Math.floor(wx1 / 256), cy1 = Math.floor(wy1 / 256);
    if ((cx1 - cx0 + 1) * (cy1 - cy0 + 1) > 220) return;
    const size = 256 * M.view.scale;
    for (let cy = cy0; cy <= cy1; cy++) for (let cx = cx0; cx <= cx1; cx++) {
      if (cx < 0 || cy < 0) continue;
      const key = `L/${style}/${cx}/${cy}`;
      want.add(key);
      let img = M.tiles.get(key);
      if (!img) {
        img = new Image();
        img.alt = '';
        img.className = 'lot';
        img.decoding = 'async';
        img.onerror = () => { img.style.visibility = 'hidden'; };
        img.src = `lots/${style}/${cx}/${cy}.png`;
        M.tiles.set(key, img);
        box.append(img);
      }
      const [sx, sy] = toScreen(cx * 256, cy * 256);
      img.style.transform = `translate(${sx}px, ${sy}px)`;
      img.style.width = img.style.height = `${size + 0.6}px`;
      img.style.imageRendering = M.view.scale >= 1.5 ? 'pixelated' : 'auto';
    }
  }

  function renderLegend() {
    const lg = $('mapLegend');
    const on = detailOn() && M.types && M.state?.mapTypes?.length;
    lg.hidden = !on;
    if (!on || lg.dataset.lang === S.lang + M.state.server) return;
    lg.dataset.lang = S.lang + M.state.server;
    lg.replaceChildren(...M.state.mapTypes.map(x => el('div', {}, el('i', { style: `background:${x.color}` }), x.label)));
  }

  function placePicture(info, r, box, want) {
    const k = info.width / (info.bounds[2] - info.bounds[0]); // picture pixels per world square
    const s = M.view.scale / k;                               // screen pixels per picture pixel
    const place = (level) => {
      const f = 2 ** level;                    // picture pixels per tile pixel at this level
      const span = info.tile * f;               // picture pixels covered by one tile
      const [wx0, wy0] = toWorld(0, 0);
      const [wx1, wy1] = toWorld(r.width, r.height);
      const px0 = (wx0 - info.bounds[0]) * k, py0 = (wy0 - info.bounds[1]) * k;
      const px1 = (wx1 - info.bounds[0]) * k, py1 = (wy1 - info.bounds[1]) * k;
      const maxX = Math.ceil(info.width / span) - 1, maxY = Math.ceil(info.height / span) - 1;
      const tx0 = Math.max(0, Math.floor(px0 / span)), ty0 = Math.max(0, Math.floor(py0 / span));
      const tx1 = Math.min(maxX, Math.floor(px1 / span)), ty1 = Math.min(maxY, Math.floor(py1 / span));
      if ((tx1 - tx0 + 1) * (ty1 - ty0 + 1) > 400) return;
      for (let ty = ty0; ty <= ty1; ty++) for (let tx = tx0; tx <= tx1; tx++) {
        const key = `${level}/${tx}/${ty}`;
        want.add(key);
        let img = M.tiles.get(key);
        if (!img) {
          img = new Image();
          img.alt = '';
          img.decoding = 'async';
          img.onerror = () => { img.style.visibility = 'hidden'; };
          img.src = `map/${key}.png`;
          img.style.zIndex = String(100 - level);
          M.tiles.set(key, img);
          box.append(img);
        }
        const wx = info.bounds[0] + tx * span / k, wy = info.bounds[1] + ty * span / k;
        const [sx, sy] = toScreen(wx, wy);
        const size = span * s;
        img.style.transform = `translate(${sx}px, ${sy}px)`;
        img.style.width = img.style.height = `${size + 0.6}px`;
      }
    };
    const top = info.levels - 1;
    const best = Math.max(0, Math.min(top, Math.floor(-Math.log2(Math.max(s, 1e-6)))));
    place(top);                       // a coarse layer under everything, so there are no holes while tiles load
    if (best !== top) place(best);
  }

  // ---------- points ----------
  function regionPoints(r, prof) {
    if (!r.professions) return [];
    if (prof) {
      const p = r.professions.find(x => x.name === prof) ?? r.professions.find(x => x.name === 'unemployed');
      return p ? p.points.map((a, i) => ({ x: a[0], y: a[1], z: a[2] ?? 0, prof: p.name, i })) : [];
    }
    const seen = new Set();
    const out = [];
    for (const p of r.professions) p.points.forEach((a, i) => {
      const key = a[0] + ',' + a[1] + ',' + (a[2] ?? 0);
      if (seen.has(key)) return;
      seen.add(key);
      out.push({ x: a[0], y: a[1], z: a[2] ?? 0, prof: p.name, i });
    });
    return out;
  }

  function allPoints(visibleOnly) {
    const out = [];
    M.regions.forEach((r, ri) => {
      if (visibleOnly && M.hidden.has(ri)) return;
      for (const p of regionPoints(r, M.prof)) out.push({ ...p, ri });
    });
    return out;
  }

  function editPoints() {
    const r = M.regions[M.sel];
    if (!r?.editable) return [];
    const p = r.professions.find(x => x.name === M.editProf);
    return p ? p.points.map((a, i) => ({ x: a[0], y: a[1], z: a[2] ?? 0, i, ri: M.sel, prof: p.name })) : [];
  }

  function css(name) { return getComputedStyle(document.documentElement).getPropertyValue(name).trim(); }

  function drawPoints() {
    const cv = $('pts');
    const r = mapEl().getBoundingClientRect();
    const dpr = window.devicePixelRatio || 1;
    cv.width = Math.round(r.width * dpr);
    cv.height = Math.round(r.height * dpr);
    const g = cv.getContext('2d');
    g.setTransform(dpr, 0, 0, dpr, 0, 0);
    g.clearRect(0, 0, r.width, r.height);
    if (!M.view || !M.state) return;
    const info = M.state.map;
    if (!info) drawGrid(g, r);
    if (ext()) { ext().draw(g, r, M.view.scale); return; }
    const ring = css('--surface') || '#111';
    const rad = Math.max(3.5, Math.min(7, 2.5 + M.view.scale * 4));
    M.regions.forEach((reg, ri) => {
      if (M.hidden.has(ri) || (ri === M.sel && reg.editable)) return;
      const color = colorOf(ri);
      const dim = M.sel >= 0 && M.sel !== ri;
      g.globalAlpha = dim ? .45 : 1;
      for (const p of regionPoints(reg, M.prof)) {
        const [x, y] = toScreen(p.x, p.y);
        if (x < -10 || y < -10 || x > r.width + 10 || y > r.height + 10) continue;
        g.beginPath();
        g.arc(x, y, rad, 0, Math.PI * 2);
        g.fillStyle = color;
        g.fill();
        g.lineWidth = 1.5;
        g.strokeStyle = ring;
        g.stroke();
      }
    });
    g.globalAlpha = 1;
    if (M.view.scale >= DETAIL) drawLabels(g, r, rad);
    // The selected own region: bigger squares, the selected point ringed.
    for (const p of editPoints()) {
      const [x, y] = toScreen(p.x, p.y);
      const sel = M.selPt && M.selPt.i === p.i;
      const hov = M.hover && M.hover.i === p.i && M.hover.ri === p.ri;
      const h = sel || hov ? 8 : 6.5;
      g.beginPath();
      g.rect(x - h, y - h, h * 2, h * 2);
      g.fillStyle = OWN;
      g.fill();
      g.lineWidth = sel ? 3 : 2;
      g.strokeStyle = sel ? '#ffffff' : ring;
      g.stroke();
    }
    // SpawnPoint option: every player spawns there.
    const sp = parseSpawnPoint();
    if (sp) {
      const [x, y] = toScreen(sp[0], sp[1]);
      g.save();
      g.translate(x, y);
      g.rotate(Math.PI / 4);
      g.fillStyle = '#ef4444';
      g.fillRect(-8, -8, 16, 16);
      g.lineWidth = 2.5;
      g.strokeStyle = '#ffffff';
      g.strokeRect(-8, -8, 16, 16);
      g.restore();
    }
  }

  // Each region's name next to its first point on screen; a label that would cover another is skipped.
  function drawLabels(g, r, rad) {
    const taken = [];
    g.font = '600 12px "Segoe UI", system-ui, sans-serif';
    g.textBaseline = 'middle';
    g.lineJoin = 'round';
    M.regions.forEach((reg, ri) => {
      if (M.hidden.has(ri) || (M.sel >= 0 && M.sel !== ri)) return;
      for (const p of regionPoints(reg, M.prof)) {
        const [x, y] = toScreen(p.x, p.y);
        if (x < 0 || y < 0 || x > r.width - 40 || y > r.height) continue;
        const w = g.measureText(reg.name).width;
        const box = [x + rad + 3, y - 8, w + 4, 16];
        if (taken.some(b => b[0] < box[0] + box[2] && box[0] < b[0] + b[2] && b[1] < box[1] + box[3] && box[1] < b[1] + b[3])) continue;
        taken.push(box);
        g.lineWidth = 3.5;
        g.strokeStyle = 'rgba(0,0,0,.85)';
        g.strokeText(reg.name, box[0] + 2, y);
        g.fillStyle = colorOf(ri);
        g.fillText(reg.name, box[0] + 2, y);
        break;
      }
    });
  }

  function drawGrid(g, r) {
    // No picture: 256-square cells (the B42 cell size) as a faint grid.
    const step = 256 * M.view.scale;
    if (step < 12) return;
    g.strokeStyle = css('--line');
    g.lineWidth = 1;
    const [wx0, wy0] = toWorld(0, 0);
    for (let x = Math.floor(wx0 / 256) * 256; ; x += 256) { const [sx] = toScreen(x, 0); if (sx > r.width) break; g.beginPath(); g.moveTo(sx, 0); g.lineTo(sx, r.height); g.stroke(); }
    for (let y = Math.floor(wy0 / 256) * 256; ; y += 256) { const [, sy] = toScreen(0, y); if (sy > r.height) break; g.beginPath(); g.moveTo(0, sy); g.lineTo(r.width, sy); g.stroke(); }
  }

  function parseSpawnPoint() {
    // Same rule as the server (SpawnPoints.parseServerSpawnPoint): exactly x,y,z; ignored when x and y are both 0.
    const v = (M.state?.spawnPoint ?? '').split(',').map(x => Number(x.trim()));
    if (v.length !== 3 || v.some(x => !Number.isInteger(x)) || (v[0] === 0 && v[1] === 0)) return null;
    return v;
  }

  let raf = 0;
  function draw() {
    if (raf) return;
    raf = requestAnimationFrame(() => { raf = 0; drawTiles(); drawPoints(); renderNote(); });
  }

  function renderNote() {
    const n = $('mapNote');
    const sp = ext() ? null : parseSpawnPoint();
    const msg = ext()?.note() || (sp ? t('spawnPointSet', M.state.spawnPoint) : (M.state && !M.state.map && !M.state.lots ? t('noMapImage') : ''));
    n.textContent = msg;
    n.hidden = !msg;
  }

  function hit(sx, sy) {
    if (ext()) return null;
    let best = null, bd = 12 * 12;
    for (const p of editPoints()) {
      const [x, y] = toScreen(p.x, p.y);
      const d = (x - sx) ** 2 + (y - sy) ** 2;
      if (d < bd) { bd = d; best = p; }
    }
    return best;
  }

  // ---------- editing ----------
  function currentList(create = false) {
    const r = M.regions[M.sel];
    if (!r?.editable) return null;
    let p = r.professions.find(x => x.name === M.editProf);
    if (!p && create) { p = { name: M.editProf, points: [] }; r.professions.push(p); }
    return p;
  }

  function addPoint(wx, wy) {
    const list = currentList(true);
    if (!list) return;
    list.points.push([Math.round(wx), Math.round(wy), 0]);
    M.selPt = { i: list.points.length - 1 };
    afterEdit();
  }

  function deleteSelected() {
    const list = currentList();
    if (!list || !M.selPt) return;
    list.points.splice(M.selPt.i, 1);
    M.selPt = null;
    afterEdit();
  }

  function afterEdit() {
    const r = M.regions[M.sel];
    if (r) r.count = (r.professions ?? []).reduce((a, p) => a + p.points.length, 0);
    touched();
    renderSide();
    draw();
  }

  function newOwnRegion() {
    const base = M.state.defaultServerFile;
    const used = new Set(M.regions.map(r => (r.serverFile ?? '').toLowerCase()));
    let file = base, n = 2;
    while (used.has(file.toLowerCase())) file = base.replace(/\.lua$/i, `${n++}.lua`);
    const center = M.view ? [Math.round(M.view.cx), Math.round(M.view.cy), 0] : [10000, 10000, 0];
    M.regions.push({
      name: M.server + (n > 2 ? ' ' + (n - 1) : ''), file: null, serverFile: file, inline: false, editable: true,
      source: null, error: null, count: 1, professions: [{ name: 'unemployed', points: [center] }],
    });
    M.sel = M.regions.length - 1;
    M.editProf = 'unemployed';
    M.selPt = { i: 0 };
    M.adding = true;
    afterEdit();
    document.querySelector('#mapSide .sel-panel')?.scrollIntoView({ block: 'nearest' });
  }

  function createFromMaps() {
    const maps = (M.state.mapList ?? '').split(';').map(s => s.trim()).filter(Boolean);
    const avail = M.state.available;
    const list = maps.map(m => avail.find(a => a.name === m)).filter(Boolean);
    for (const a of (list.length ? list : avail)) addMapRegion(a, false);
    afterEdit();
  }

  function addMapRegion(a, refresh = true) {
    M.regions.push({ name: a.name, file: a.file, serverFile: null, inline: false, editable: false, source: null, error: null, count: 0, professions: null, pendingLoad: true });
    if (refresh) afterEdit();
  }

  // ---------- side panel ----------
  function renderSide() {
    const side = $('mapSide');
    if (ext()) { ext().renderSide(side); return; }
    side.replaceChildren();
    if (!M.state) { side.append(el('div', { class: 'empty', text: t('mapNoServer') })); return; }
    const st = M.state;

    // Regions
    const head = el('div', { class: 'panel' },
      el('h3', {}, t('mapTitle'), el('span', { class: 'muted', text: t('regionsCount', M.regions.length) })),
      el('code', { class: 'path', title: st.path, text: st.path }));
    if (st.error) head.append(el('div', { class: 'banner err', text: t('regionsBroken', st.error) }));
    else if (!st.exists && !M.regions.length) {
      head.append(el('p', { class: 'hint', text: t('mapFileMissing') }));
      head.append(el('button', { class: 'btn sm', type: 'button', text: t('mapCreate'), onclick: createFromMaps }));
    }
    const ul = el('ul', { class: 'regions', role: 'listbox', 'aria-label': t('mapTitle') });
    M.regions.forEach((r, i) => {
      const meta = r.error ? el('div', { class: 'meta', text: r.error === 'notFound' ? t('regionNotFound') : t('regionError', r.error) }) : null;
      const hidden = M.hidden.has(i);
      const acts = el('div', { class: 'acts' },
        actBtn(hidden ? 'eye-off' : 'eye', hidden ? t('show') : t('hide'), () => { hidden ? M.hidden.delete(i) : M.hidden.add(i); renderSide(); draw(); }),
        actBtn('up', t('moveUp'), () => move(i, -1), i === 0),
        actBtn('down', t('moveDown'), () => move(i, 1), i === M.regions.length - 1),
        actBtn('x', t('remove'), () => removeRegion(i)));
      const li = el('li', {
        class: 'region' + (i === M.sel ? ' sel' : '') + (hidden ? ' off' : ''), role: 'option', tabindex: '0',
        'aria-selected': i === M.sel ? 'true' : 'false',
        onclick: e => { if (!e.target.closest('.acts')) select(i, true); },
        onkeydown: e => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); select(i, true); } },
      }, el('span', { class: 'sw', style: `background:${colorOf(i)}` }),
        el('span', { class: 'nm', title: `${r.name} — ${kindLabel(r)}` }, r.name, r.editable ? el('span', { class: 'kind own', text: kindLabel(r) }) : null),
        el('span', { class: 'cnt', title: t('pointsOf', r.count), text: r.pendingLoad ? '…' : String(r.count) }), acts, meta);
      ul.append(li);
    });
    head.append(ul);

    const inList = new Set(M.regions.filter(r => r.file).map(r => r.file.toLowerCase()));
    const avail = st.available.filter(a => !inList.has(a.file.toLowerCase()));
    const addRow = el('div', { class: 'row' });
    if (avail.length) {
      const sel = el('select', { 'aria-label': t('regionAdd') },
        el('option', { value: '', text: t('regionAdd') }),
        avail.map(a => el('option', { value: a.file, text: a.source === 'game' ? a.name : `${a.name} (${a.source})` })));
      sel.addEventListener('change', () => {
        const a = avail.find(x => x.file === sel.value);
        if (a) { addMapRegion(a); reloadPointsSoon(); }
      });
      addRow.append(sel);
    }
    addRow.append(el('button', { class: 'btn sm', type: 'button', onclick: newOwnRegion }, icon('plus'), t('regionNew')));
    head.append(addRow);
    side.append(head);

    // Selected region
    const r = M.regions[M.sel];
    if (r) side.append(r.editable ? editorPanel(r) : el('div', { class: 'panel sel-panel' }, el('h3', { text: r.name }), el('p', { class: 'hint', text: t('mapRegionHint') }),
      r.source ? el('code', { class: 'path', title: r.source, text: r.source }) : null));

    // Filter
    const filt = el('select', { 'aria-label': t('profession'), onchange: e => { M.prof = e.target.value; draw(); } },
      el('option', { value: '', text: t('allProfessions') }),
      st.professions.map(p => el('option', { value: p.id, text: p.name })));
    filt.value = M.prof;
    side.append(el('div', { class: 'panel' },
      el('label', { class: 'stack' }, t('profession'), filt),
      el('p', { class: 'hint', text: t('unemployedHint', `${profName('unemployed')} (unemployed)`) })));

    side.append(el('p', { class: 'hint', style: 'margin:0 4px', text: t('mapHint') }));
  }

  function actBtn(name, label, fn, disabled = false) {
    const b = el('button', { class: 'btn ghost icon', type: 'button', title: label, 'aria-label': label, disabled }, icon(name));
    b.addEventListener('click', e => { e.stopPropagation(); fn(); });
    return b;
  }

  function editorPanel(r) {
    const p = el('div', { class: 'panel sel-panel' });
    const name = el('input', { type: 'text', value: r.name, 'aria-label': t('regionName'), oninput: e => { r.name = e.target.value; touched(); } });
    name.addEventListener('change', renderSide);
    p.append(el('label', { class: 'stack' }, t('regionName'), name));
    if (r.serverFile) p.append(el('label', { class: 'stack' }, t('serverFileLabel'), el('code', { class: 'path', title: r.serverFile, text: r.serverFile })));

    const profs = el('select', { 'aria-label': t('profession') },
      r.professions.map(x => el('option', { value: x.name, text: `${profName(x.name)} — ${x.points.length}` })));
    if (!r.professions.some(x => x.name === M.editProf)) M.editProf = r.professions[0]?.name ?? 'unemployed';
    profs.value = M.editProf;
    profs.addEventListener('change', () => { M.editProf = profs.value; M.selPt = null; renderSide(); draw(); });
    const others = M.state.professions.filter(x => !r.professions.some(y => y.name === x.id));
    const add = el('select', { 'aria-label': t('addProfession') }, el('option', { value: '', text: t('addProfession') }),
      others.map(x => el('option', { value: x.id, text: x.name })));
    add.addEventListener('change', () => {
      if (!add.value) return;
      const cur = currentList();
      r.professions.push({ name: add.value, points: cur ? clone(cur.points) : [] });
      M.editProf = add.value;
      afterEdit();
    });
    p.append(el('label', { class: 'stack' }, t('profession'), el('div', { class: 'row' }, profs,
      actBtn('x', t('removeProfession'), () => {
        if (M.editProf === 'unemployed') return;
        r.professions = r.professions.filter(x => x.name !== M.editProf);
        M.editProf = 'unemployed';
        M.selPt = null;
        afterEdit();
      }, M.editProf === 'unemployed'))));
    if (others.length) p.append(add);

    const adding = el('input', { type: 'checkbox', checked: M.adding });
    adding.addEventListener('change', () => { M.adding = adding.checked; mapEl().classList.toggle('adding', M.adding); });
    p.append(el('label', { class: 'check' }, adding, el('span', { text: t('editPoints') })));
    mapEl().classList.toggle('adding', M.adding);

    const list = currentList();
    const box = el('div', { class: 'ptlist' });
    if (!list || !list.points.length) box.append(el('p', { class: 'hint', text: t('noPoints') }));
    else list.points.forEach((a, i) => {
      const num = (idx, label, min, max) => el('input', {
        type: 'number', value: String(a[idx] ?? 0), min, max, step: '1', 'aria-label': label, title: label,
        onchange: e => { const v = parseInt(e.target.value, 10); if (!Number.isNaN(v)) { a[idx] = v; afterEdit(); } },
        onfocus: () => { M.selPt = { i }; draw(); },
      });
      box.append(el('div', { class: 'pt' + (M.selPt?.i === i ? ' sel' : '') },
        num(0, 'X', 0, 1000000), num(1, 'Y', 0, 1000000), num(2, t('floor'), -32, 31),
        actBtn('x', t('deletePoint'), () => { M.selPt = { i }; deleteSelected(); })));
    });
    p.append(box);
    return p;
  }

  function select(i, zoom) {
    M.sel = M.sel === i ? -1 : i;
    M.selPt = null;
    M.adding = false;
    const r = M.regions[M.sel];
    if (r?.editable && !r.professions.some(x => x.name === M.editProf)) M.editProf = 'unemployed';
    renderSide();
    document.querySelector('#mapSide .sel-panel')?.scrollIntoView({ block: 'nearest' });
    if (zoom && r) {
      const pts = regionPoints(r, '');
      if (pts.length) {
        let x0 = Infinity, y0 = Infinity, x1 = -Infinity, y1 = -Infinity;
        for (const p of pts) { x0 = Math.min(x0, p.x); y0 = Math.min(y0, p.y); x1 = Math.max(x1, p.x); y1 = Math.max(y1, p.y); }
        const pad = Math.max(120, (x1 - x0) * .15, (y1 - y0) * .15);
        fit([x0 - pad, y0 - pad, x1 + pad, y1 + pad]);
        return;
      }
    }
    draw();
  }

  function move(i, d) {
    const j = i + d;
    if (j < 0 || j >= M.regions.length) return;
    [M.regions[i], M.regions[j]] = [M.regions[j], M.regions[i]];
    const hi = M.hidden.has(i), hj = M.hidden.has(j);
    M.hidden.delete(i); M.hidden.delete(j);
    if (hi) M.hidden.add(j);
    if (hj) M.hidden.add(i);
    if (M.sel === i) M.sel = j; else if (M.sel === j) M.sel = i;
    afterEdit();
  }

  function removeRegion(i) {
    M.regions.splice(i, 1);
    M.hidden = new Set([...M.hidden].filter(x => x !== i).map(x => (x > i ? x - 1 : x)));
    if (M.sel === i) M.sel = -1; else if (M.sel > i) M.sel--;
    afterEdit();
  }

  // Points of a map region added in this session are not known yet: ask the host (it reads them without saving).
  let reloadTimer = 0;
  function reloadPointsSoon() {
    clearTimeout(reloadTimer);
    reloadTimer = setTimeout(async () => {
      const need = M.regions.filter(r => r.pendingLoad);
      if (!need.length) return;
      const res = await guard(() => call('spawnPoints', { server: M.server, files: need.map(r => r.file) }));
      if (!res) return;
      for (const r of need) {
        const got = res[r.file];
        r.pendingLoad = false;
        if (!got) continue;
        r.professions = got.professions;
        r.count = got.count;
        r.error = got.error;
        r.source = got.source;
      }
      renderSide();
      draw();
    }, 50);
  }

  // ---------- saving ----------
  async function save() {
    const regions = slim(M.regions);
    const r = await guard(() => call('saveSpawns', { server: M.server, regions }));
    if (!r) return false;
    if (r.ok) {
      const keepSel = M.sel;
      apply(r.state);
      M.sel = keepSel < M.regions.length ? keepSel : -1;
      renderSide();
      draw();
      toast(r.backup ? t('savedSpawns', r.backup) : t('nothingToSave'));
      return true;
    }
    toast(t('spawnSaveFailed', r.errors.map(e => `${e.region}: ${e.message}`).join('; ')), true);
    return false;
  }

  // ---------- events ----------
  function onDown(e) {
    if (!M.view || e.button !== 0) return;
    const rect = mapEl().getBoundingClientRect();
    const sx = e.clientX - rect.left, sy = e.clientY - rect.top;
    const p = hit(sx, sy);
    try { mapEl().setPointerCapture(e.pointerId); } catch { /* synthetic events */ }
    if (p) {
      M.selPt = { i: p.i };
      M.drag = { kind: 'point', i: p.i, moved: false };
      renderSide();
    } else {
      M.drag = { kind: 'pan', sx, sy, cx: M.view.cx, cy: M.view.cy, moved: false };
    }
    draw();
  }

  function onMove(e) {
    if (!M.view) return;
    const rect = mapEl().getBoundingClientRect();
    const sx = e.clientX - rect.left, sy = e.clientY - rect.top;
    const [wx, wy] = toWorld(sx, sy);
    $('coords').textContent = `X ${Math.round(wx)} · Y ${Math.round(wy)}`;
    const d = M.drag;
    if (d?.kind === 'pan') {
      if (Math.abs(sx - d.sx) + Math.abs(sy - d.sy) > 3) { d.moved = true; mapEl().classList.add('panning'); }
      M.view.cx = d.cx - (sx - d.sx) / M.view.scale;
      M.view.cy = d.cy - (sy - d.sy) / M.view.scale;
      draw();
    } else if (d?.kind === 'point') {
      const list = currentList();
      if (!list) return;
      d.moved = true;
      list.points[d.i][0] = Math.round(wx);
      list.points[d.i][1] = Math.round(wy);
      draw();
    } else if (ext()) {
      if (ext().hover(wx, wy)) draw();
    } else {
      const h = hit(sx, sy);
      if ((h?.i ?? -1) !== (M.hover?.i ?? -1)) { M.hover = h; draw(); }
      mapEl().classList.toggle('overpt', !!h);
    }
  }

  function onUp(e) {
    const d = M.drag;
    M.drag = null;
    mapEl().classList.remove('panning');
    if (!d || !M.view) return;
    if (d.kind === 'pan' && !d.moved && ext()) {
      const rect = mapEl().getBoundingClientRect();
      const [wx, wy] = toWorld(e.clientX - rect.left, e.clientY - rect.top);
      ext().click(wx, wy);
    } else if (d.kind === 'point' && d.moved) afterEdit();
    else if (d.kind === 'pan' && !d.moved && M.adding) {
      const rect = mapEl().getBoundingClientRect();
      const [wx, wy] = toWorld(e.clientX - rect.left, e.clientY - rect.top);
      addPoint(wx, wy);
    } else if (d.kind === 'pan' && !d.moved && M.selPt) { M.selPt = null; renderSide(); draw(); }
  }

  function bind() {
    const m = mapEl();
    m.addEventListener('pointerdown', onDown);
    m.addEventListener('pointermove', onMove);
    m.addEventListener('pointerup', onUp);
    m.addEventListener('pointercancel', () => { M.drag = null; m.classList.remove('panning'); });
    m.addEventListener('pointerleave', () => { if (!M.drag) $('coords').textContent = '—'; });
    m.addEventListener('wheel', e => {
      e.preventDefault();
      const rect = m.getBoundingClientRect();
      zoomAt(Math.exp(-e.deltaY * 0.0015), e.clientX - rect.left, e.clientY - rect.top);
    }, { passive: false });
    m.addEventListener('dblclick', e => {
      const rect = m.getBoundingClientRect();
      if (ext() ? !ext().placing() : !M.adding) zoomAt(2, e.clientX - rect.left, e.clientY - rect.top);
    });
    m.addEventListener('keydown', e => {
      if (e.key === 'Escape' && ext()) { ext().escape(); return; }
      if ((e.key === 'Delete' || e.key === 'Backspace') && M.selPt && !ext()) { e.preventDefault(); deleteSelected(); }
      const step = 80 / (M.view?.scale ?? 1);
      if (!M.view) return;
      if (e.key === 'ArrowLeft') M.view.cx -= step; else if (e.key === 'ArrowRight') M.view.cx += step;
      else if (e.key === 'ArrowUp') M.view.cy -= step; else if (e.key === 'ArrowDown') M.view.cy += step;
      else if (e.key === '+' || e.key === '=') zoomAt(1.5, m.clientWidth / 2, m.clientHeight / 2);
      else if (e.key === '-') zoomAt(1 / 1.5, m.clientWidth / 2, m.clientHeight / 2);
      else return;
      e.preventDefault();
      draw();
    });
    $('zoomIn').addEventListener('click', () => zoomAt(1.6, m.clientWidth / 2, m.clientHeight / 2));
    $('zoomOut').addEventListener('click', () => zoomAt(1 / 1.6, m.clientWidth / 2, m.clientHeight / 2));
    $('zoomFit').addEventListener('click', () => fit());
    $('mapDetail').addEventListener('click', () => {
      M.detail = !M.detail;
      localStorage.setItem('mapDetail', M.detail ? '1' : '0');
      layerButtons();
      if (M.detail && M.view && M.view.scale < DETAIL) toast(t('mapZoomIn'));
      draw();
    });
    $('mapTypes').addEventListener('click', () => {
      M.types = !M.types;
      localStorage.setItem('mapTypes', M.types ? '1' : '0');
      if (M.types && !M.detail) { M.detail = true; localStorage.setItem('mapDetail', '1'); }
      layerButtons();
      if (M.view && M.view.scale < DETAIL) toast(t('mapZoomIn'));
      draw();
    });
    $('mapIso').addEventListener('click', showIso);
    layerButtons();
    new ResizeObserver(() => { if (!M.view && M.state) fit(); else draw(); }).observe(m);
  }

  function layerButtons() {
    const lots = !!M.state?.lots;
    $('mapLayers').hidden = !lots;
    $('mapDetail').setAttribute('aria-pressed', String(M.detail));
    $('mapTypes').setAttribute('aria-pressed', String(M.types));
    $('mapDetail').title = t('mapDetailHint');
    $('mapTypes').title = t('mapTypesHint');
    $('mapIso').title = t('mapIsoHint');
  }

  // ---------- isometric view ----------
  const ISO = { size: Number(localStorage.getItem('isoSize')) || 100, roofs: localStorage.getItem('isoRoofs') === '1' };

  function isoCenter() {
    const own = M.selPt ? editPoints().find(p => p.i === M.selPt.i) : null;
    if (own) return [own.x, own.y, true];
    return [Math.round(M.view.cx), Math.round(M.view.cy), false];
  }

  /** Where IsoScene puts a world point in the picture (same constants as IsoScene.cs), and the picture's size. */
  function isoGeom(x, y, n, z0, z1) {
    const s = Math.min(1, Math.max(0.05, Math.min(0.5, 2400 / (2 * n * 64))));
    const top = 448 + (z1 - z0) * 192;
    return {
      w: Math.floor(2 * n * 64 * s) + 4,
      h: Math.floor((top + 2 * n * 32 + 64) * s) + 4,
      at: (wx, wy, z) => {
        const rx = wx - x, ry = wy - y, zz = Math.min(z1, Math.max(z0, z || 0));
        return [((rx - ry) * 64 + n * 64) * s, ((rx + ry) * 32 + top - (zz - z0) * 192) * s];
      },
    };
  }

  function isoOverlay(img, g, marks) {
    const pic = el('div', { class: 'iso-pic' }, img);
    const pct = (v, total) => (v / total * 100).toFixed(3) + '%';
    // Areas (a basement's footprint): outlines on the ground, in picture coordinates.
    const areas = marks.filter(m => m.w > 1 || m.h > 1);
    if (areas.length) {
      const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
      svg.setAttribute('class', 'iso-areas');
      svg.setAttribute('viewBox', `0 0 ${g.w} ${g.h}`);
      svg.setAttribute('preserveAspectRatio', 'none');
      for (const a of areas) {
        const pts = [[a.x, a.y], [a.x + a.w, a.y], [a.x + a.w, a.y + a.h], [a.x, a.y + a.h]].map(([x, y]) => g.at(x, y, a.z).join(',')).join(' ');
        const poly = document.createElementNS('http://www.w3.org/2000/svg', 'polygon');
        poly.setAttribute('points', pts);
        poly.setAttribute('fill', a.color);
        poly.setAttribute('fill-opacity', '0.18');
        poly.setAttribute('stroke', a.color);
        poly.setAttribute('stroke-width', '2');
        poly.setAttribute('vector-effect', 'non-scaling-stroke');
        svg.append(poly);
      }
      pic.append(svg);
    }
    for (const m of [...marks].reverse()) {
      if (m.w > 1 || m.h > 1) continue;
      const [px, py] = g.at(m.x + 0.5, m.y + 0.5, m.z);
      const dot = el('span', { class: 'iso-dot' });
      dot.style.left = pct(px, g.w);
      dot.style.top = pct(py, g.h);
      dot.style.background = m.color;
      pic.append(dot);
      if (!m.label) continue;
      const lab = el('span', { class: 'iso-label', text: m.label });
      lab.style.left = dot.style.left;
      lab.style.top = dot.style.top;
      lab.style.color = m.color;
      pic.append(lab);
    }
    return pic;
  }

  function showIso(opts) {
    if (!M.view || !M.state?.lots) return;
    const ex = opts instanceof Event ? null : opts;
    if (!ex && ext()?.isoCenter) return ext().closeup();
    const [cx, cy, picked] = ex ? [ex.x, ex.y, false] : isoCenter();
    const dlg = $('dlg');
    const box = el('div', { class: 'iso-box' });
    const render = () => {
      const n = ISO.size, x = cx - Math.floor(n / 2), y = cy - Math.floor(n / 2);
      const marks = ex ? [...(ex.marks ?? [])] : [];
      const seen = new Set();
      if (!ex) M.regions.forEach((reg, ri) => {
        let labelled = false;
        for (const p of regionPoints(reg, '')) {
          if (p.x < x || p.y < y || p.x >= x + n || p.y >= y + n || seen.has(p.x + ',' + p.y)) continue;
          seen.add(p.x + ',' + p.y);
          marks.push({ x: p.x, y: p.y, z: p.z, color: colorOf(ri), label: labelled ? null : reg.name });
          labelled = true;
        }
      });
      if (picked) marks.unshift({ x: cx, y: cy, color: '#ffffff', label: t('isoHere') });
      const z1 = ISO.roofs ? 7 : 0;
      // The picture comes without marks: points and names are drawn over it here, so they stay readable at any zoom.
      const q = { x, y, w: n, h: n, z0: 0, z1, marks: [] };
      box.classList.remove('full');
      box.replaceChildren(el('p', { class: 'muted', text: t('isoLoading') }));
      const img = new Image();
      img.alt = ex?.title ?? t('isoTitle', cx, cy);
      img.onload = () => box.replaceChildren(isoOverlay(img, isoGeom(x, y, n, 0, z1), marks.slice(0, 400)));
      img.onerror = () => box.replaceChildren(el('p', { class: 'muted', text: t('isoFailed') }));
      img.onclick = () => box.classList.toggle('full');
      img.src = 'iso.png?q=' + encodeURIComponent(JSON.stringify(q));
    };
    const sizes = el('div', { class: 'seg' }, [60, 100, 160].map(n => el('button', {
      type: 'button', class: ISO.size === n ? 'on' : null, text: String(n),
      onclick: e => {
        ISO.size = n; localStorage.setItem('isoSize', String(n));
        e.currentTarget.parentElement.querySelectorAll('button').forEach(b => b.classList.toggle('on', b === e.currentTarget));
        render();
      },
    })));
    const roofs = el('label', { class: 'check' }, el('input', {
      type: 'checkbox', checked: ISO.roofs,
      onchange: e => { ISO.roofs = e.currentTarget.checked; localStorage.setItem('isoRoofs', ISO.roofs ? '1' : '0'); render(); },
    }), ' ' + t('isoRoofs'));
    $('dlgBody').replaceChildren(
      el('h3', { text: ex?.title ?? t('isoTitle', cx, cy) }),
      el('div', { class: 'iso-tools' }, el('span', { class: 'muted', text: t('isoSize') }), sizes, roofs),
      box,
      el('p', { class: 'muted', text: ex?.hint ?? t('isoHint') }),
    );
    dlg.classList.add('wide');
    dlg.addEventListener('close', () => dlg.classList.remove('wide'), { once: true });
    dlg.showModal();
    render();
  }

  bind();

  window.MapView = {
    show: () => guard(() => load()).then(() => { if (!M.view) fit(); else draw(); }),
    serverChanged: () => {
      if (S.server !== M.server) { M.stale = true; dirty(false); }
      else if (!S.spawnDirty) M.stale = true;
      if (S.view === 'map' || S.view === 'basements') guard(() => load());
    },
    reload: () => { M.stale = true; dirty(false); return guard(() => load(true)); },
    save,
    discard: () => { if (M.state) apply(M.state); },
    texts: () => { if (M.state) renderSide(); renderNote(); layerButtons(); $('mapLegend').dataset.lang = ''; draw(); },
    redraw: draw,
    iso: showIso,
    api: {
      toScreen: (x, y) => toScreen(x, y),
      fit: b => fit(b),
      draw,
      renderSide,
      mapEl,
      ready: () => !!M.view && !!M.state,
      lots: () => !!M.state?.lots,
      scale: () => M.view?.scale ?? 0,
      detail: DETAIL,
    },
    _state: M,
  };
})();
