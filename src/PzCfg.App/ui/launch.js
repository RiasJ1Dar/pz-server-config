'use strict';

// The "Start" view: a separate dedicated server — its folder, steamcmd, updating Workshop mods and starting it.
window.LaunchView = (() => {
  const A = window.App;
  const { t, el, icon, call, guard, toast } = A;
  const L = { state: null, server: null, log: [], busy: false, result: null };

  window.addEventListener('host:launchLog', e => {
    L.log.push(e.detail.text);
    if (L.log.length > 400) L.log.splice(0, L.log.length - 400);
    const pre = $('launchLog');
    if (pre) { pre.textContent = L.log.join('\n'); pre.scrollTop = pre.scrollHeight; }
  });

  async function ensure(force = false) {
    if (!A.S.server) { L.state = null; render(); return; }
    if (!force && L.state && L.server === A.S.server) { render(); return; }
    const st = await guard(() => call('launch', { server: A.S.server }));
    if (!st) return;
    L.server = A.S.server;
    L.state = st;
    render();
  }

  async function set(params) {
    const st = await guard(() => call('launchSet', { server: L.server, ...params }));
    if (st) { L.state = st; render(); }
  }

  async function update() {
    L.busy = true; L.log = []; L.result = null; render();
    try {
      const r = await guard(() => call('launchUpdate', { server: L.server }));
      if (r) {
        L.result = r;
        L.state = r.state;
        toast(r.ok ? t('launchUpdated') : t('launchUpdateFailed'), !r.ok);
      }
    } finally {
      L.busy = false;
      render();
    }
  }

  async function downloadSteamCmd() {
    L.busy = true; render();
    try {
      const r = await guard(() => call('downloadSteamCmd'));
      if (r) toast(t('launchSteamCmdReady', r.steamCmd));
    } finally {
      L.busy = false;
      await ensure(true);
    }
  }

  async function script(start) {
    const r = await guard(() => call(start ? 'launchStart' : 'launchScript', { server: L.server }));
    if (!r) return;
    L.state = r;
    render();
    toast(start ? t('launchStarted') : t('launchScriptWritten', r.written));
  }

  const panel = (title, ...kids) => el('div', { class: 'panel' }, el('h3', { text: title }), ...kids);
  const pathRow = (value, ok, ...buttons) => el('div', { class: 'launch-path' },
    el('code', { class: 'val', text: value || '—' }),
    el('span', { class: 'badge ' + (ok ? 'ok' : 'err'), text: ok ? t('launchFound') : t('launchMissing') }),
    ...buttons);

  function check(label, value, onchange, hint) {
    const cb = el('input', { type: 'checkbox', checked: value });
    cb.addEventListener('change', e => onchange(e.target.checked));
    return el('label', { class: 'launch-check' }, cb, el('span', {}, el('b', { text: label }), hint ? el('small', { class: 'hint', text: hint }) : null));
  }

  function render() {
    const main = $('launchMain');
    if (!main) return;
    main.replaceChildren();
    const s = L.state;
    main.append(el('h2', { text: t('launchTitle') }), el('p', { class: 'hint', text: t('launchIntro') }));
    // The game's own Host button starts the same server program with these files, so the settings apply there too.
    main.append(el('details', { class: 'panel host-help' },
      el('summary', { text: t('hostTitle') }),
      el('p', { class: 'hint', text: t('hostText', A.S.server ?? 'servertest') }),
      el('ol', {}, ...['hostStep1', 'hostStep2', 'hostStep3', 'hostStep4'].map(k => el('li', { text: t(k, A.S.server ?? 'servertest') })))));
    if (!s) return;

    main.append(panel(t('launchInstall'),
      pathRow(s.install, s.installOk,
        el('button', { class: 'btn sm', type: 'button', onclick: async () => {
          const st = await guard(() => call('pickInstall', { server: L.server }));
          if (st) { L.state = st; render(); }
        } }, icon('folder'), el('span', { text: t('launchPick') })),
        s.installCustom ? el('button', { class: 'btn ghost sm', type: 'button', text: t('launchAuto'), onclick: () => set({ install: null }) }) : null),
      el('p', { class: 'hint', text: t('launchInstallHint') })));

    const steamInput = el('input', { type: 'text', value: s.steamCmd ?? '', placeholder: 'steamcmd.exe', 'aria-label': 'steamcmd.exe', spellcheck: false });
    steamInput.addEventListener('change', e => set({ steamCmd: e.target.value.trim() }));
    main.append(panel('steamcmd',
      pathRow(s.steamCmd, !!s.steamCmd,
        s.steamCmd ? null : el('button', { class: 'btn sm', type: 'button', disabled: L.busy, onclick: downloadSteamCmd },
          icon('download'), el('span', { text: t('launchGetSteamCmd') }))),
      el('label', { class: 'launch-field' }, el('span', { class: 'muted', text: t('launchSteamCmdPath') }), steamInput),
      el('p', { class: 'hint', text: t('launchSteamCmdHint', s.steamCmdDir) })));

    const mem = el('input', { type: 'number', min: 1, max: 64, value: s.memoryGb, 'aria-label': t('launchMemory') });
    mem.addEventListener('change', e => set({ memoryGb: Math.max(1, Math.min(64, parseInt(e.target.value, 10) || s.memoryDefault)) }));
    main.append(panel(t('launchOptions'),
      check(t('launchUpdateMods'), s.updateMods, v => set({ updateMods: v }), t('launchUpdateModsHint')),
      check(t('launchSteam'), s.steam, v => set({ steam: v }), t(s.steam ? 'launchSteamHint' : 'launchNoSteamHint')),
      el('label', { class: 'launch-field' }, el('span', { class: 'muted', text: t('launchMemory') }), mem,
        el('small', { class: 'hint', text: t('launchMemoryHint', s.memoryDefault) }))));

    const present = new Set(s.present);
    const failed = new Map((L.result?.items ?? []).filter(i => !i.ok).map(i => [i.id, i.message]));
    main.append(panel(t('launchWorkshop', s.workshop.length),
      !s.workshop.length ? el('p', { class: 'hint', text: t('launchNoWorkshop') })
        : el('div', { class: 'launch-items' }, ...s.workshop.map(id => el('span', {
          class: 'badge ' + (failed.has(id) ? 'err' : present.has(id) ? 'ok' : 'warn'),
          title: failed.get(id) ?? (present.has(id) ? s.workshopDir + '\\' + id : t('launchNotDownloaded')),
          text: id }))),
      el('div', { class: 'row' },
        el('button', { class: 'btn', type: 'button', disabled: L.busy || !s.installOk || !s.steamCmd || !s.workshop.length, onclick: update },
          icon('refresh'), el('span', { text: L.busy ? t('launchUpdating') : t('launchUpdateNow') }))),
      L.log.length || L.busy ? el('pre', { class: 'launch-log', id: 'launchLog', text: L.log.join('\n') }) : null,
      L.result?.synced?.length ? el('p', { class: 'hint', text: t('launchSynced', L.result.synced.length) }) : null));

    const canStart = s.installOk && (!s.updateMods || !!s.steamCmd) && !L.busy;
    main.append(panel(t('launchStart'),
      el('p', { class: 'hint', text: t('launchStartHint') }),
      el('div', { class: 'launch-path' }, el('code', { class: 'val', text: s.script }),
        s.scriptExists ? el('span', { class: 'badge ok', text: t('launchFound') }) : null),
      el('div', { class: 'row' },
        el('button', { class: 'btn', type: 'button', disabled: !s.installOk, onclick: () => script(false) }, icon('save'), el('span', { text: t('launchWriteScript') })),
        el('button', { class: 'btn primary', type: 'button', disabled: !canStart, onclick: () => script(true) }, icon('play'), el('span', { text: t('launchRun') })))));
  }

  const $ = id => document.getElementById(id);
  return {
    show: () => guard(() => ensure()),
    serverChanged: () => { L.state = null; L.result = null; L.log = []; if (A.S.view === 'launch') guard(() => ensure(true)); },
    texts: () => render(),
    _state: L,
  };
})();
