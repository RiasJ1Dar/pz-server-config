'use strict';

// The "World" page. Basements, bunkers and map changes are made in the world editor, a separate program; here they go
// onto the server: the editor's built mods are copied into the profile and turned on, the Bunker Lift is added, and the
// world is made anew (the game places basements only when it creates a world).
window.WorldView = (() => {
  const A = window.App;
  const { t, el, icon, call, guard, toast } = A;
  const W = { state: null, server: null, busy: false };

  async function load(force = false) {
    if (!A.S.server) { W.state = null; render(); return; }
    if (!force && W.state && W.server === A.S.server) { render(); return; }
    W.server = A.S.server;
    const st = await guard(() => call('worldState', { server: W.server }));
    if (!st || W.server !== A.S.server) return;
    W.state = st;
    render();
  }

  const panel = (title, ...kids) => el('div', { class: 'panel' }, el('h3', {}, ...[].concat(title)), ...kids);

  async function busy(fn) {
    if (W.busy) return null;
    W.busy = true; render();
    try { return await guard(fn); } finally { W.busy = false; render(); }
  }

  // A change of Mods=: say what happened, then show the server's new state everywhere.
  async function afterMods(r, okText) {
    if (!r) return;
    if (!r.ok) { toast(r.error || (r.notes ?? []).join('; '), true); }
    else toast(okText + (r.backup ? ' ' + t('worldBackup', r.backup) : ''));
    await A.reloadServer();
    if (window.ModsView) window.ModsView.reload();
    await load(true);
  }

  // The editor's button: start it, or, when it is not here, say where to get it.
  async function openEditor(modId) {
    const ed = W.state?.editor;
    if (!ed?.dir || !ed.canStart) { notFound(); return; }
    const r = await busy(() => call('worldEditorOpen', { modId: modId ?? null }));
    if (!r) return;
    if (r.started && !r.running) toast(t('worldEditorSlow'), true);
    else if (!r.started) toast(modId && !r.moved ? t('worldEditorOpenAlready', modId) : t('worldEditorAlready'));
  }

  function notFound() {
    const ed = W.state?.editor;
    const dlg = document.getElementById('dlg');
    const body = document.getElementById('dlgBody');
    body.replaceChildren(
      el('h3', { text: t('worldEditor') }),
      el('p', { text: ed?.dir ? t('worldEditorBroken', ed.dir) : t('worldEditorMissing') }),
      el('p', {}, el('a', { href: ed?.repo ?? 'https://github.com/RiasJ1Dar/pz-world-editor', target: '_blank', rel: 'noopener', text: t('worldEditorGet') })),
      el('p', { class: 'hint', text: t('worldEditorWhere') }),
      el('div', { class: 'row' }, el('button', { class: 'btn', type: 'button', onclick: async () => { dlg.close(); await pick(); } }, icon('folder'), el('span', { text: t('worldEditorPickBtn') }))));
    dlg.showModal();
  }

  async function pick() {
    const st = await guard(() => call('worldEditorPick', { server: A.S.server }));
    if (st) { W.state = st; render(); toast(t('worldEditorFound', st.editor.dir)); }
  }

  function editorPanel(s) {
    const ed = s.editor;
    const ok = ed.dir && ed.canStart;
    return panel(t('worldEditor'),
      el('p', { class: 'hint', text: t('worldEditorIntro') }),
      ok ? el('p', { class: 'hint mono world-path', text: ed.dir }) : el('div', { class: 'banner', text: t('worldEditorMissing') }),
      el('div', { class: 'row wrap' },
        el('button', { class: 'btn primary', type: 'button', disabled: W.busy, onclick: () => openEditor(null) }, icon('map'), el('span', { text: t('worldEditorOpen') })),
        ok ? null : el('a', { class: 'btn', href: ed.repo, target: '_blank', rel: 'noopener' }, icon('download'), el('span', { text: t('worldEditorGet') })),
        el('button', { class: 'btn ghost sm', type: 'button', onclick: pick }, icon('folder'), el('span', { text: t('worldEditorPickBtn') }))));
  }

  function modCard(m, s) {
    const tags = [];
    if (m.basements) tags.push(el('span', { class: 'badge', text: t('worldBasements', m.basements) }));
    if (m.maps.length) tags.push(el('span', { class: 'badge', title: m.maps.join(', '), text: t('worldOwnMap') }));
    if (m.lift) tags.push(el('span', { class: 'badge', title: t('worldLiftHint'), text: t('worldLift') }));
    let status, cls = 'hint';
    if (!m.built) status = t('worldNotBuilt');
    else if (m.inMods && m.upToDate) { status = t('worldOn'); cls = 'hint ok-text'; }
    else if (m.installed && !m.upToDate) { status = t('worldNewer'); cls = 'hint warn-text'; }
    else if (m.installed) { status = t('worldInstalledOff'); cls = 'hint warn-text'; }
    else status = t('worldNotInstalled');
    const acts = el('div', { class: 'row' });
    if (m.inEditor && m.built && (!m.installed || !m.upToDate))
      acts.append(el('button', { class: 'btn primary sm', type: 'button', disabled: W.busy, onclick: () => install(m) }, icon('download'),
        el('span', { text: m.installed ? t('worldUpdate') : t('worldInstall') })));
    else if (m.installed && !m.inMods)
      acts.append(el('button', { class: 'btn primary sm', type: 'button', disabled: W.busy, onclick: () => enable(m) }, icon('puzzle'), el('span', { text: t('worldEnable') })));
    if (m.inEditor) acts.append(el('button', { class: 'btn ghost sm', type: 'button', disabled: W.busy, onclick: () => openEditor(m.id) }, icon('map'), el('span', { text: t('worldEdit') })));
    return el('div', { class: 'world-mod' },
      el('div', { class: 'head' }, el('b', { text: m.name }), m.name !== m.id ? el('span', { class: 'muted mono', text: m.id }) : null, el('span', { class: 'tags' }, ...tags)),
      el('p', { class: cls, text: status }),
      m.stale ? el('p', { class: 'hint warn-text', text: t('worldStale') }) : null,
      m.lift && m.inMods && !s.liftMod.inMods ? el('p', { class: 'hint warn-text', text: t('worldLiftMissing') }) : null,
      acts.childElementCount ? acts : null);
  }

  async function install(m) {
    if (m.installed && !window.confirm(t('worldUpdateConfirm', m.name))) return;
    const r = await busy(() => call('worldInstall', { server: A.S.server, modId: m.id }));
    if (r?.modBackup) toast(t('worldModBackup', r.modBackup));
    await afterMods(r, t('worldInstalled', m.name));
  }

  async function enable(m) {
    const r = await busy(() => call('worldEnable', { server: A.S.server, modId: m.id }));
    await afterMods(r, t('worldEnabled', m.name));
  }

  async function addLift() {
    const r = await busy(() => call('worldAddLift', { server: A.S.server }));
    await afterMods(r, t('worldLiftAdded'));
  }

  async function newWorld() {
    if (!window.confirm(t('worldNewConfirm', A.S.server))) return;
    const r = await busy(() => call('worldNewWorld', { server: A.S.server }));
    if (!r) return;
    toast(t('worldMoved', r.dir));
    await load(true);
  }

  async function copyWorld() {
    const r = await busy(() => call('worldCopy', { server: A.S.server }));
    if (!r) return;
    toast(t('worldCopied', r.dir));
    await load(true);
  }

  async function restore(b) {
    if (!window.confirm(t('worldRestoreConfirm', b.time, A.S.server))) return;
    const r = await busy(() => call('worldRestore', { server: A.S.server, id: b.id }));
    if (!r) return;
    toast(r.aside ? t('worldRestoredAside', b.time, r.aside) : t('worldRestored', b.time));
    await load(true);
  }

  const size = n => n >= 1 << 30 ? (n / (1 << 30)).toFixed(1) + ' GB' : n >= 1 << 20 ? (n / (1 << 20)).toFixed(1) + ' MB' : Math.max(1, Math.round(n / 1024)) + ' KB';

  function backupsPanel(s) {
    const rows = (s.backups ?? []).map(b => el('div', { class: 'world-backup', title: b.path },
      el('div', { class: 'wb-main' },
        el('strong', { text: b.time }),
        el('span', { class: 'hint', text: t('worldSrc_' + b.source) + ' · ' + t('worldFiles', b.files, size(b.size)) })),
      el('button', { class: 'btn sm', type: 'button', disabled: W.busy, onclick: () => restore(b) }, icon('undo'), el('span', { text: t('worldRestore') }))));
    return panel(t('worldBackups'),
      el('p', { class: 'hint', text: t('worldBackupsIntro') }),
      rows.length ? el('div', { class: 'world-backups' }, ...rows) : el('p', { class: 'hint', text: t('worldBackupsNone') }));
  }

  function render() {
    const main = document.getElementById('worldMain');
    if (!main) return;
    main.replaceChildren();
    main.append(el('h2', {}, t('viewWorld'), el('span', { class: 'sub', text: A.S.server ?? '' })));
    const s = W.state;
    if (!A.S.server) { main.append(el('div', { class: 'empty', text: t('noServers') })); return; }
    if (!s) return;
    main.append(editorPanel(s));

    main.append(panel(t('worldMods'),
      el('p', { class: 'hint', text: t('worldModsIntro', s.editor.modsDir ?? '—', s.profileMods) }),
      s.mods.length ? el('div', { class: 'world-mods' }, ...s.mods.map(m => modCard(m, s))) : el('p', { class: 'hint', text: t('worldNoMods') })));

    const needLift = s.mods.some(m => m.lift && m.inMods);
    main.append(panel(t('worldLiftTitle'),
      el('p', { class: 'hint', text: t('worldLiftIntro', s.liftMod.workshopId) }),
      s.liftMod.inMods ? el('p', { class: 'hint ok-text', text: t('worldLiftOn') })
        : el('div', { class: 'row' }, el('button', { class: needLift ? 'btn primary sm' : 'btn sm', type: 'button', disabled: W.busy, onclick: addLift }, icon('puzzle'), el('span', { text: t('worldLiftAdd') })))));

    main.append(panel(t('worldSave'),
      el('p', { class: 'hint', text: t('worldSaveIntro') }),
      s.world ? el('div', {},
        el('p', { class: 'hint mono world-path', text: s.worldDir }),
        el('div', { class: 'row' },
          el('button', { class: 'btn sm', type: 'button', disabled: W.busy, onclick: copyWorld }, icon('save'), el('span', { text: t('worldCopy') })),
          el('button', { class: 'btn danger sm', type: 'button', disabled: W.busy, onclick: newWorld }, icon('refresh'), el('span', { text: t('worldNew') }))))
        : el('p', { class: 'hint', text: t('worldNone') })));
    main.append(backupsPanel(s));
  }

  return {
    show: () => guard(() => load(true)),
    serverChanged: () => { W.state = null; if (A.S.view === 'world') guard(() => load(true)); },
    texts: () => render(),
    _state: W,
  };
})();
