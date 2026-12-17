'use strict';

// The "Control" view: the running server's remote console (RCON) — who is online, messages, kick, save, stop, any command.
window.ConsoleView = (() => {
  const A = window.App;
  const { t, el, icon, call, guard, toast } = A;
  const C = { state: null, server: null, log: [], busy: false, message: '', reason: '', command: '', timer: 0,
    slog: null, slogFilter: localStorage.getItem('slogFilter') || 'mods' };

  async function ensure(force = false) {
    if (!A.S.server) { C.state = null; render(); return; }
    if (!force && C.state && C.server === A.S.server) { render(); return; }
    C.server = A.S.server;
    const [st, lg] = await Promise.all([guard(() => call('rcon', { server: C.server })), loadLog()]);
    if (!st || C.server !== A.S.server) return;
    C.state = st;
    C.slog = lg ?? C.slog;
    render();
  }

  function schedule() {
    clearTimeout(C.timer);
    if (A.S.view !== 'console') return;
    C.timer = setTimeout(async () => {
      // Not while the user types: a refresh redraws the page and would take the focus away.
      const typing = document.activeElement?.matches?.('#consoleMain input, #consoleMain textarea');
      if (A.S.view === 'console' && !C.busy && !typing && document.visibilityState === 'visible') await ensure(true).catch(() => {});
      schedule();
    }, 10000);
  }

  // The server's own log (server-console.txt): newest first, filtered to errors or to problems that point at a mod.
  const loadLog = () => call('serverLog', { server: A.S.server, filter: C.slogFilter, max: 300 }).catch(() => null);

  async function setLogFilter(f) {
    C.slogFilter = f;
    localStorage.setItem('slogFilter', f);
    C.slog = await loadLog();
    render();
  }

  function logPanel() {
    const g = C.slog;
    const seg = el('div', { class: 'seg' }, [['mods', 'slogMods', g?.modProblems], ['errors', 'slogErrors', g?.errors], ['all', 'slogAll', null]].map(([v, k, n]) =>
      el('button', { type: 'button', class: C.slogFilter === v ? 'on' : null, onclick: () => guard(() => setLogFilter(v)) },
        t(k) + (n != null ? ` (${n})` : ''))));
    const head = el('div', { class: 'row wrap' }, seg,
      el('button', { class: 'btn sm', type: 'button', onclick: () => guard(async () => { C.slog = await loadLog(); render(); }) }, icon('refresh'), el('span', { text: t('rcRefresh') })),
      g?.exists ? el('button', { class: 'btn ghost sm', type: 'button', onclick: () => guard(() => call('openLog')) }, icon('folder'), el('span', { text: t('slogOpen') })) : null);
    if (!g?.exists) return panel(t('slogTitle'), head, el('p', { class: 'hint', text: t('slogNone') }));
    const when = g.modified ? new Date(g.modified).toLocaleString() : '';
    const list = g.entries.slice().reverse();
    return panel(t('slogTitle'), el('p', { class: 'hint', text: t('slogHint', g.path, when) }), head,
      list.length ? el('div', { class: 'slog', role: 'log' }, ...list.map(e => el('div', { class: 'slog-line ' + e.level.toLowerCase() },
        el('span', { class: 'slog-lv', text: e.level }),
        e.mod ? el('span', { class: 'badge warn', title: t('slogModHint'), text: e.mod }) : null,
        e.where ? el('span', { class: 'muted mono', text: e.where }) : null,
        e.count > 1 ? el('span', { class: 'badge', text: '×' + e.count }) : null,
        el('pre', { text: e.text }))))
        : el('p', { class: 'hint', text: t(C.slogFilter === 'all' ? 'slogEmpty' : 'slogClean') }));
  }

  function logLine(cmd, text, err) {
    const time = new Date().toLocaleTimeString();
    C.log.push({ time, cmd, text, err });
    if (C.log.length > 200) C.log.splice(0, C.log.length - 200);
  }

  async function run(action, params, done) {
    if (C.busy) return null;
    C.busy = true; render();
    let r = null;
    try {
      r = await call('rconAction', { server: C.server, action, ...params });
      logLine(r.command, r.reply || '—', !!r.error);
      if (r.error) { toast(r.error, true); r = null; } else if (done) toast(done);
    } catch (e) {
      logLine(params?.command ?? action, String(e.message ?? e), true);
      toast(String(e.message ?? e), true);
    } finally {
      C.busy = false;
    }
    await ensure(true);
    return r;
  }

  async function enable() {
    const r = await guard(() => call('rconEnable', { server: C.server }));
    if (!r) return;
    toast(r.running ? t('rcEnabledRestart') : t('rcEnabled'));
    await ensure(true);
  }

  const panel = (title, ...kids) => el('div', { class: 'panel' }, el('h3', {}, ...[].concat(title)), ...kids);

  function render() {
    const main = document.getElementById('consoleMain');
    if (!main) return;
    main.replaceChildren();
    const s = C.state;
    main.append(el('h2', {}, t('viewConsole'), el('span', { class: 'sub', text: A.S.server ?? '' })));
    main.append(el('p', { class: 'hint', text: t('rcIntro') }));
    if (!s) return;

    const ready = s.running && s.connected;
    const status = !s.hasPassword || s.port <= 0 ? el('span', { class: 'badge warn', text: t('rcOff') })
      : !s.running ? el('span', { class: 'badge', text: t('rcStopped') })
      : s.connected ? el('span', { class: 'badge ok', text: t('rcConnected') })
      : el('span', { class: 'badge err', text: t('rcNoAnswer') });
    main.append(panel([t('rcState'), ' ', status],
      el('p', { class: 'hint', text: t('rcPort', s.port) }),
      !s.hasPassword || s.port <= 0 ? el('div', { class: 'row' },
        el('button', { class: 'btn primary', type: 'button', onclick: () => guard(enable) }, icon('plug'), el('span', { text: t('rcEnable') })),
        el('span', { class: 'hint', text: t('rcEnableHint') })) : null,
      s.hasPassword && !s.running ? el('p', { class: 'hint', text: t('rcStartFirst') }) : null,
      s.error ? el('div', { class: 'banner', text: s.error }) : null,
      el('div', { class: 'row' }, el('button', { class: 'btn sm', type: 'button', onclick: () => guard(() => ensure(true)) }, icon('refresh'), el('span', { text: t('rcRefresh') })))));

    // Players online
    const players = s.players ?? [];
    const reason = el('input', { type: 'text', value: C.reason, placeholder: t('rcReason'), 'aria-label': t('rcReason'), disabled: !ready });
    reason.addEventListener('input', e => { C.reason = e.target.value; });
    main.append(panel(t('rcOnline', ready ? players.length : '—'),
      ready ? el('div', { class: 'row' }, reason) : null,
      ready && players.length ? el('table', { class: 'list' }, el('tbody', {}, ...players.map(name => el('tr', {},
        el('td', {}, el('b', { text: name }), s.host === name ? el('span', { class: 'badge', text: ' ' + t('rcHost'), title: t('rcHostHint') }) : null),
        el('td', { class: 'actions' }, el('button', {
          class: 'btn sm danger', type: 'button', disabled: C.busy || s.host === name, title: s.host === name ? t('rcHostHint') : null,
          onclick: () => { if (confirm(t('rcKickConfirm', name))) run('kick', { user: name, text: C.reason }, t('rcKicked', name)); },
        }, icon('x'), el('span', { text: t('rcKick') }))))))) : el('p', { class: 'hint', text: ready ? t('rcNobody') : t('rcNeedServer') })));

    // Message to everyone
    const msg = el('input', { type: 'text', value: C.message, placeholder: t('rcMessageHint'), 'aria-label': t('rcMessage'), disabled: !ready });
    msg.addEventListener('input', e => { C.message = e.target.value; });
    const send = async () => {
      if (!C.message.trim()) return;
      const r = await run('message', { text: C.message }, t('rcSent'));
      if (r) { C.message = ''; render(); }
    };
    msg.addEventListener('keydown', e => { if (e.key === 'Enter') send(); });
    main.append(panel(t('rcMessage'), el('div', { class: 'row' }, msg,
      el('button', { class: 'btn', type: 'button', disabled: !ready || C.busy, onclick: send }, el('span', { text: t('rcSend') })))));

    // World
    main.append(panel(t('rcWorld'),
      el('p', { class: 'hint', text: t('rcWorldHint') }),
      el('div', { class: 'row' },
        el('button', { class: 'btn', type: 'button', disabled: !ready || C.busy, onclick: () => run('save', {}, t('rcSaved')) }, icon('save'), el('span', { text: t('rcSave') })),
        el('button', {
          class: 'btn danger', type: 'button', disabled: !ready || C.busy,
          onclick: () => { if (confirm(t('rcQuitConfirm'))) run('quit', {}, t('rcQuitting')); },
        }, icon('x'), el('span', { text: t('rcQuit') })))));

    // Any command (advanced mode)
    if (A.S.mode === 'advanced') {
      const cmd = el('input', { type: 'text', class: 'mono', value: C.command, placeholder: 'players, servermsg "…", setaccesslevel "name" moderator…', 'aria-label': t('rcCommand'), disabled: !ready, spellcheck: 'false' });
      cmd.addEventListener('input', e => { C.command = e.target.value; });
      const exec = async () => {
        if (!C.command.trim()) return;
        await run('raw', { command: C.command });
        C.command = ''; render();
        document.querySelector('#consoleMain input.mono')?.focus();
      };
      cmd.addEventListener('keydown', e => { if (e.key === 'Enter') exec(); });
      main.append(panel(t('rcCommand'), el('p', { class: 'hint', text: t('rcCommandHint') }),
        el('div', { class: 'row' }, cmd, el('button', { class: 'btn', type: 'button', disabled: !ready || C.busy, onclick: exec }, el('span', { text: t('rcRun') })))));
    } else {
      main.append(el('p', { class: 'hint', text: t('rcCommandAdvanced') }));
    }

    main.append(logPanel());

    if (C.log.length) {
      main.append(panel(t('rcLog'), el('div', { class: 'rc-log', role: 'log' }, ...C.log.slice().reverse().map(l =>
        el('div', { class: 'rc-line' + (l.err ? ' err' : '') },
          el('span', { class: 'muted', text: l.time + ' ' }), el('code', { text: l.cmd }), el('pre', { text: l.text }))))));
    }
  }

  return {
    show: () => { guard(() => ensure(true)); schedule(); },
    hide: () => clearTimeout(C.timer),
    serverChanged: () => { C.state = null; C.log = []; if (A.S.view === 'console') guard(() => ensure(true)); },
    texts: () => render(),
    _state: C,
  };
})();
