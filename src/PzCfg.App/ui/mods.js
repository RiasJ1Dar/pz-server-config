'use strict';

// The "Mods" view: installed mods on the left, the server's ordered mod list on the right,
// with what the app fills in by itself (WorkshopItems, Map, spawn regions, copies of local mods).
window.ModsView = (() => {
  const A = window.App;
  const { t, el, icon, call, guard, toast } = A;
  const M = {
    server: null, state: null, list: [], orig: '', plan: null,
    query: '', filter: 'all', copy: true, planSeq: 0, loading: null,
  };
  const byId = () => new Map((M.state?.installed ?? []).map(m => [m.id, m]));

  function dirty() { return M.state !== null && M.list.join(';') !== M.orig; }
  function sync() {
    A.S.modsDirty = dirty();
    A.updateSave();
  }

  async function ensure(refresh = false) {
    const server = A.S.server;
    if (!server) { M.state = null; render(); return; }
    if (!refresh && M.state && M.server === server) return;
    const seq = ++M.planSeq;
    const st = await guard(() => call('mods', { server, refresh }));
    if (!st || seq !== M.planSeq) return;
    setState(st);
  }

  function setState(st) {
    M.server = st.server;
    M.state = st;
    M.list = [...st.serverMods];
    M.orig = M.list.join(';');
    M.plan = st.current;
    sync();
    render();
  }

  let planTimer = 0;
  function changed() {
    sync();
    clearTimeout(planTimer);
    const seq = ++M.planSeq;
    planTimer = setTimeout(async () => {
      const p = await guard(() => call('modsPlan', { server: M.server, mods: M.list }));
      if (!p || seq !== M.planSeq) return;
      M.plan = p;
      renderMain();
      renderSide();
    }, 80);
    renderSide();
    renderMain();
  }

  function toggle(id, on) {
    const i = M.list.indexOf(id);
    if (on && i < 0) M.list.push(id);
    if (!on && i >= 0) M.list.splice(i, 1);
    changed();
  }

  function move(id, d) {
    const i = M.list.indexOf(id);
    const j = i + d;
    if (i < 0 || j < 0 || j >= M.list.length) return;
    [M.list[i], M.list[j]] = [M.list[j], M.list[i]];
    changed();
  }

  function fromGame() {
    const act = M.state?.playerActive ?? [];
    if (!act.length) { toast(t('modsFromGameEmpty'), true); return; }
    if (M.list.length && !window.confirm(t('modsFromGameConfirm', M.list.length, act.length))) return;
    M.list = [...act];
    changed();
  }

  const srcLabel = s => t(s === 'workshop' ? 'modsSourceWorkshop' : s === 'upload' ? 'modsSourceUpload' : 'modsSourceLocal');

  // ---------- left: installed mods ----------
  function renderSide() {
    const side = $('modsSide');
    side.replaceChildren();
    const st = M.state;
    if (!st) return;
    const active = new Set(st.playerActive);
    const planned = new Set(M.plan?.mods ?? []);
    const words = M.query.toLowerCase().split(/\s+/).filter(Boolean);
    const shown = st.installed.filter(m =>
      (M.filter === 'all' || (M.filter === 'workshop' ? m.source === 'workshop' : m.source !== 'workshop')) &&
      words.every(w => (m.name + '\n' + m.id + '\n' + (m.workshopId ?? '')).toLowerCase().includes(w)));

    const fromBtn = el('button', {
      class: 'btn sm', type: 'button', title: t('modsFromGameHint', st.playerProfile),
      disabled: !st.playerActive.length, onclick: fromGame,
    }, icon('download'), el('span', { text: t('modsFromGame') + ' (' + st.playerActive.length + ')' }));

    const search = el('input', {
      type: 'search', value: M.query, placeholder: t('modsSearch'), 'aria-label': t('modsSearch'), autocomplete: 'off',
      oninput: e => { M.query = e.target.value; clearTimeout(searchTimer); searchTimer = setTimeout(() => { renderSide(); restoreFocus(); }, 120); },
    });
    search.id = 'modsSearch';
    const seg = el('div', { class: 'seg', role: 'group', 'aria-label': t('modsInstalled') },
      ...[['all', 'modsFilterAll'], ['workshop', 'modsFilterWorkshop'], ['local', 'modsFilterLocal']].map(([f, k]) =>
        el('button', { type: 'button', class: M.filter === f ? 'on' : '', 'aria-pressed': M.filter === f ? 'true' : 'false', text: t(k),
          onclick: () => { M.filter = f; renderSide(); } })));

    const list = el('ul', { class: 'modlist' });
    if (!shown.length) list.append(el('li', { class: 'empty', text: t('modsNone') }));
    for (const m of shown) {
      const on = M.list.includes(m.id);
      const auto = !on && planned.has(m.id);
      const cb = el('input', { type: 'checkbox', checked: on, 'aria-label': (on ? t('modsRemoveMod') : t('modsAdd')) + ': ' + m.name });
      cb.indeterminate = auto;
      cb.addEventListener('change', e => toggle(m.id, e.target.checked));
      const badges = [el('span', { class: 'badge', text: srcLabel(m.source) })];
      if (m.workshopId) badges.push(el('code', { text: m.workshopId }));
      if (m.maps.length) badges.push(el('span', { class: 'badge', title: m.maps.join(', '), text: t('modsMapBadge') }));
      if (active.has(m.id)) badges.push(el('span', { class: 'badge ok', text: t('modsActive') }));
      if (m.oldLayout) badges.push(el('span', { class: 'badge err', text: 'Build 41' }));
      else if (!m.fits) badges.push(el('span', { class: 'badge err', text: t('modsOtherVersion', `${m.versionMin ?? '…'}–${m.versionMax ?? '…'}`) }));
      if (auto) badges.push(el('span', { class: 'badge chg', text: t('modsWillAdd') }));
      list.append(el('li', {
        class: 'modrow' + (on ? ' on' : ''),
        title: m.require.length ? t('modsRequires', m.require.join(', ')) : m.root,
        onclick: e => { if (e.target !== cb) { cb.checked = !cb.checked; toggle(m.id, cb.checked); } },
      }, cb, el('span', { class: 'nm', text: m.name }), el('div', { class: 'sub' }, el('code', { text: m.id }), ...badges)));
    }

    side.append(
      el('div', { class: 'panel grow' },
        el('h3', {}, el('span', { text: t('modsInstalled') }),
          el('span', { class: 'row' },
            el('span', { class: 'muted', text: t('modsCount', shown.length, st.installed.length) }),
            el('button', { class: 'btn icon ghost sm', type: 'button', title: t('modsRefresh'), 'aria-label': t('modsRefresh'),
              onclick: () => guard(() => ensure(true)) }, icon('refresh')))),
        fromBtn,
        el('div', { class: 'searchbox' }, icon('search'), search),
        seg,
        list));
  }

  let searchTimer = 0;
  function restoreFocus() {
    const s = document.getElementById('modsSearch');
    if (s) { s.focus(); s.setSelectionRange(s.value.length, s.value.length); }
  }

  // ---------- right: the server's list ----------
  function renderMain() {
    const main = $('modsMain');
    main.replaceChildren();
    const st = M.state;
    if (!st) { main.append(el('div', { class: 'empty', text: t('mapNoServer') })); return; }
    const p = M.plan ?? st.current;
    const mods = byId();
    const notesFor = new Map();
    for (const n of p.notes) {
      if (!notesFor.has(n.modId)) notesFor.set(n.modId, []);
      notesFor.get(n.modId).push(n);
    }

    main.append(el('h2', {}, t('modsServer'), el('span', { class: 'sub', text: String(p.mods.length) })));
    main.append(el('p', { class: 'muted', text: t('modsOrderHint') }));
    if (!p.mods.length) main.append(el('div', { class: 'empty', text: t('modsEmpty') }));
    const ol = el('ol', { class: 'srvmods' });
    p.mods.forEach((id, i) => {
      const m = mods.get(id);
      const own = M.list.includes(id);
      const notes = notesFor.get(id) ?? [];
      const bad = notes.some(n => n.level === 'error');
      const k = M.list.indexOf(id);
      ol.append(el('li', { class: 'srvmod' + (own ? '' : ' auto') + (bad ? ' bad' : '') },
        el('span', { class: 'no', text: String(i + 1) }),
        el('div', { class: 'head' },
          el('span', { class: 'nm', text: m?.name ?? id }),
          el('code', { text: id }),
          m ? el('span', { class: 'badge', text: srcLabel(m.source) }) : null,
          m?.workshopId ? el('code', { text: m.workshopId }) : null,
          m?.maps.length ? el('span', { class: 'badge', title: m.maps.join(', '), text: t('modsMapBadge') + ': ' + m.maps.join(', ') }) : null),
        el('div', { class: 'acts' },
          el('button', { class: 'btn icon ghost', type: 'button', title: t('moveUp'), 'aria-label': t('moveUp'), disabled: !own || k <= 0, onclick: () => move(id, -1) }, icon('up')),
          el('button', { class: 'btn icon ghost', type: 'button', title: t('moveDown'), 'aria-label': t('moveDown'), disabled: !own || k >= M.list.length - 1, onclick: () => move(id, 1) }, icon('down')),
          el('button', { class: 'btn icon ghost danger', type: 'button', title: t('modsRemoveMod'), 'aria-label': t('modsRemoveMod'), disabled: !own, onclick: () => toggle(id, false) }, icon('x'))),
        notes.length ? el('div', { class: 'notes' }, notes.map(n => el('span', { class: 'note ' + n.level, text: n.text }))) : null));
    });
    main.append(ol);

    // What the app fills in by itself.
    const auto = el('div', { class: 'panel' },
      el('h3', { text: t('modsAuto') }),
      el('div', {}, el('code', { text: 'WorkshopItems' })), el('code', { class: 'val', text: p.workshopItems || '—' }),
      el('p', { class: 'hint', text: t('modsWorkshopItems') }),
      el('div', {}, el('code', { text: 'Map' })), el('code', { class: 'val', text: p.map }),
      el('p', { class: 'hint', text: t('modsMap') }));
    if (p.mapsAdded.length || p.mapsRemoved.length) auto.append(el('p', { class: 'hint', text: t('modsSpawnHint') }));
    main.append(auto);

    if (st.sameProfile) {
      if (p.copies.length) main.append(el('div', { class: 'panel' }, el('p', { class: 'hint', text: t('modsSameProfile') })));
    } else if (p.copies.length) {
      const cb = el('input', { type: 'checkbox', checked: M.copy, onchange: e => { M.copy = e.target.checked; } });
      main.append(el('div', { class: 'panel' },
        el('label', { class: 'check' }, cb, el('span', { text: t('modsCopy') })),
        el('p', { class: 'hint', text: t('modsCopyHint', st.profile + '\\mods') }),
        el('ul', { class: 'copies' }, p.copies.map(c => el('li', {},
          el('code', { text: c.modId }), ' → ', el('code', { text: c.to }), c.exists ? el('span', { class: 'muted', text: ' (' + t('modsCopyExists') + ')' }) : null)))));
    }

    const serious = p.notes.filter(n => n.level !== 'info');
    main.append(el('div', { class: 'panel' },
      el('h3', { text: t('modsNotes') }),
      !serious.length ? el('p', { class: 'hint', text: t('modsNoNotes') })
        : el('div', { class: 'notes' }, serious.map(n =>
          el('div', { class: 'note ' + n.level }, el('b', { text: (mods.get(n.modId)?.name ?? n.modId) + ': ' }), n.text)))));
  }

  const $ = id => document.getElementById(id);
  function render() { renderSide(); renderMain(); }

  return {
    show: () => guard(() => ensure()),
    serverChanged: keepPending => {
      if (keepPending && M.server === A.S.server && dirty()) return;
      M.state = null; M.server = null; A.S.modsDirty = false;
      if (A.S.view === 'mods') guard(() => ensure());
    },
    texts: () => { if (M.state) render(); },
    discard: () => { if (M.state) { M.list = M.orig ? M.orig.split(';') : []; M.plan = M.state.current; sync(); render(); } },
    reload: () => { M.state = null; M.server = null; A.S.modsDirty = false; if (A.S.view === 'mods') guard(() => ensure()); },
    save: async () => {
      if (!dirty()) return true;
      const r = await guard(() => call('saveMods', { server: M.server, mods: M.list, copy: M.copy }));
      if (!r) return false;
      if (!r.ok) {
        M.plan = r.plan;
        render();
        toast(t('modsSaveFailed', r.error ?? ''), true);
        return false;
      }
      setState(r.state);
      toast(t('modsSaved', r.backup ?? '—') + (r.copied.length ? ' · ' + t('modsCopied', r.copied.length) : ''));
      return true;
    },
    _state: M,
  };
})();
