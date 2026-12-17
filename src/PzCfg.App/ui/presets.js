'use strict';
// "Presets…" dialog: the game's sandbox presets and the player's own (<profile>\Sandbox Presets\*.cfg).
// Applying one puts its values among the unsaved changes (like the game: everything at its default, then the preset);
// the current world options can be saved as a preset the game lists in its menus.
(() => {
  const A = window.App;
  const { t, el, icon, toast, guard, call, $ } = A;

  async function apply(p) {
    const r = await guard(() => call('presetPlan', { server: A.S.server, id: p.id }));
    if (!r) return;
    $('dlg').close();
    const n = A.applyPending(r.changes);
    let msg = n ? t('presetApplied', p.title, n) : t('presetSame', p.title);
    if (r.unknown.length) msg += ' ' + t('presetUnknown', r.unknown.length, r.unknown.slice(0, 6).join(', ') + (r.unknown.length > 6 ? '…' : ''));
    if (r.invalid.length) msg += ' ' + t('presetInvalid', r.invalid.join(', '));
    toast(msg, r.unknown.length > 0 || r.invalid.length > 0);
  }

  // The values of the world options as the window shows them: unsaved changes included.
  function pendingSandbox() {
    const values = {};
    for (const [id, v] of A.S.pending) {
      const o = A.S.byId.get(id);
      if (o && o.kind === 'sandbox') values[o.key] = v;
    }
    return values;
  }

  async function save(name, list) {
    name = name.trim();
    const exists = list.some(p => !p.game && p.name.toLowerCase() === name.toLowerCase());
    if (exists && !window.confirm(t('presetOverwrite', name))) return;
    const r = await guard(() => call('presetSave', { server: A.S.server, name, overwrite: exists, values: pendingSandbox() }));
    if (!r) return;
    toast(t('presetSaved', name, r.saved));
    render(r);
  }

  async function spawn(p) {
    if (!window.confirm(t('presetSpawnConfirm', p.title, p.spawn.x, p.spawn.y, p.spawn.z))) return;
    const r = await guard(() => call('presetSpawn', { server: A.S.server, id: p.id }));
    if (!r) return;
    toast(t('presetSpawnDone', p.title, r.backup ?? '—'));
  }

  async function remove(p) {
    if (!window.confirm(t('presetDeleteConfirm', p.name))) return;
    const r = await guard(() => call('presetDelete', { server: A.S.server, id: p.id }));
    if (!r) return;
    toast(t('presetDeleted', p.name, r.movedTo));
    render(r);
  }

  function render(data) {
    const body = $('dlgBody');
    const row = p => el('div', { class: 'preset-row', title: p.path },
      el('div', { class: 'pr-main' }, el('strong', { text: p.title }), el('span', { class: 'hint',
        text: p.challenge && p.spawn ? t('presetChallenge', p.spawn.x, p.spawn.y, p.spawn.z) : p.game ? t('presetGame') : t('presetOwn') })),
      p.challenge && p.spawn && A.S.target !== 'save'
        ? el('button', { class: 'btn ghost sm', type: 'button', title: t('presetSpawnHint'), onclick: () => spawn(p) }, icon('pin'), el('span', { text: t('presetSpawn') }))
        : null,
      el('button', { class: 'btn sm', type: 'button', onclick: () => apply(p) }, icon('download'), el('span', { text: t('presetApply') })),
      p.game ? null : el('button', { class: 'btn ghost sm danger', type: 'button', title: t('presetDelete'), 'aria-label': t('presetDelete'), onclick: () => remove(p) }, icon('x')));
    const name = el('input', { type: 'text', placeholder: t('presetName'), 'aria-label': t('presetName'), maxlength: '64', spellcheck: 'false' });
    const saveBtn = el('button', { class: 'btn primary', type: 'button' }, icon('save'), el('span', { text: t('presetSave') }));
    saveBtn.addEventListener('click', () => save(name.value, data.presets));
    const game = data.presets.filter(p => p.game && !p.challenge), own = data.presets.filter(p => !p.game);
    const challenges = data.presets.filter(p => p.challenge);
    body.replaceChildren(
      el('h3', { text: t('presetTitle') }),
      el('p', { class: 'hint', text: t(A.S.data?.save ? 'presetIntroSave' : 'presetIntro') }),
      el('section', { class: 'srv-sec' }, el('h4', { text: t('presetGameList') }), ...game.map(row)),
      challenges.length ? el('section', { class: 'srv-sec' }, el('h4', { text: t('presetChallengeList') }),
        el('p', { class: 'hint', text: t('presetChallengeHint') }), ...challenges.map(row)) : null,
      el('section', { class: 'srv-sec' }, el('h4', { text: t('presetOwnList') }),
        own.length ? null : el('p', { class: 'hint', text: t('presetNoOwn', data.dir) }), ...own.map(row)),
      el('section', { class: 'srv-sec' }, el('h4', { text: t('presetSaveTitle') }), el('p', { class: 'hint', text: t('presetSaveHint', data.dir) }),
        el('div', { class: 'row' }, name, saveBtn)));
  }

  async function open() {
    if (!A.S.server) return;
    const data = await guard(() => call('presets', { server: A.S.server }));
    if (!data) return;
    render(data);
    $('dlg').showModal();
  }

  window.PresetsView = { open };
})();
