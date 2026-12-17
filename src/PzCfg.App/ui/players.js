'use strict';

// The "Players" view: accounts, roles with their capabilities, default roles and bans from the server's db\<server>.db.
window.PlayersView = (() => {
  const A = window.App;
  const { t, el, icon, call, guard, toast } = A;
  const P = { state: null, server: null, query: '' };
  const BUILT_IN = ['banned', 'user', 'priority', 'observer', 'gm', 'moderator', 'admin'];

  async function ensure(force = false) {
    if (!A.S.server) { P.state = null; render(); return; }
    if (!force && P.state && P.server === A.S.server) { render(); return; }
    const st = await guard(() => call('players', { server: A.S.server }));
    if (!st) return;
    P.server = A.S.server;
    P.state = st;
    render();
  }

  async function act(action, params, done) {
    const r = await guard(() => call('playersAction', { server: P.server, action, ...params }));
    if (!r) return false;
    P.state = r.state;
    render();
    toast(done ?? t('plSaved', r.backup));
    return true;
  }

  // Built-in roles get the description from the texts; the game stores it in English.
  const roleDesc = r => r ? (BUILT_IN.includes(r.name) && r.readOnly ? t('rd_' + r.name) : (r.description || '')) : '';
  const roleLabel = r => r ? (BUILT_IN.includes(r.name) && r.readOnly ? t('rb_' + r.name) + ' (' + r.name + ')' : r.name) : '—';
  const colorCss = c => 'rgb(' + c.map(v => Math.round(v * 255)).join(',') + ')';
  const swatch = r => el('span', { class: 'swatch', style: 'background:' + colorCss(r.color), 'aria-hidden': 'true' });
  const hex = c => '#' + c.map(v => Math.round(v * 255).toString(16).padStart(2, '0')).join('');
  const fromHex = h => [1, 3, 5].map(i => parseInt(h.slice(i, i + 2), 16) / 255);

  function roleSelect(value, onchange, disabled) {
    const sel = el('select', { disabled, 'aria-label': t('plRole') },
      ...P.state.roles.map(r => el('option', { value: r.id, selected: r.id === value, text: roleLabel(r), title: roleDesc(r) })));
    sel.addEventListener('change', e => onchange(parseInt(e.target.value, 10)));
    return sel;
  }

  const panel = (title, ...kids) => el('div', { class: 'panel' }, el('h3', {}, ...[].concat(title)), ...kids);

  function playersPanel(ro) {
    const s = P.state;
    const q = P.query.trim().toLowerCase();
    const list = s.players.filter(p => !q || p.username.toLowerCase().includes(q) || (p.steamId ?? '').includes(q));
    const search = el('input', { type: 'search', value: P.query, placeholder: t('plFilter'), 'aria-label': t('plFilter') });
    search.addEventListener('input', e => { P.query = e.target.value; const pos = e.target.selectionStart; render(); const n = document.querySelector('#playersMain input[type=search]'); if (n) { n.focus(); n.setSelectionRange(pos, pos); } });
    const banned = s.defaults.find(d => d.key === 'defaultForBanned')?.role;
    const rows = list.map(p => {
      const isBanned = s.roles.find(r => r.id === p.role)?.name === 'banned' || p.role === banned;
      return el('tr', {},
        el('td', {}, el('b', { text: p.username }), p.displayName && p.displayName !== p.username ? el('small', { class: 'hint', text: ' ' + p.displayName }) : null),
        el('td', {}, roleSelect(p.role, id => act('setRole', { username: p.username, role: id }), ro)),
        el('td', { class: 'mono', text: p.steamId ?? '—' }),
        el('td', { class: 'muted', text: p.lastConnection ?? t('plNever') }),
        el('td', { class: 'actions' },
          el('button', { class: 'btn ghost sm', type: 'button', disabled: ro, text: t('plSetPassword'), onclick: () => {
            const pw = window.prompt(t('plNewPassword', p.username));
            if (pw) act('setPassword', { username: p.username, password: pw });
          } }),
          el('button', { class: 'btn ghost sm', type: 'button', disabled: ro, text: isBanned ? t('plUnban') : t('plBan'),
            onclick: () => act('banPlayer', { username: p.username, ban: !isBanned }) }),
          el('button', { class: 'btn ghost sm danger', type: 'button', disabled: ro, text: t('plRemove'), onclick: () => {
            if (window.confirm(t('plRemoveConfirm', p.username))) act('removePlayer', { username: p.username });
          } })));
    });

    const name = el('input', { type: 'text', placeholder: t('plUser'), 'aria-label': t('plUser'), spellcheck: false, disabled: ro });
    const pw = el('input', { type: 'password', placeholder: t('plPassword'), 'aria-label': t('plPassword'), autocomplete: 'new-password', disabled: ro });
    const newRole = s.defaults.find(d => d.key === 'defaultForNewUser')?.role;
    let role = newRole;
    const add = el('form', { class: 'row pl-add', onsubmit: async e => {
      e.preventDefault();
      const u = name.value.trim();
      if (!u || !pw.value) { toast(t('plNeedNamePassword'), true); return; }
      if (await act('addPlayer', { username: u, password: pw.value, role }, t('plAdded', u))) { name.value = ''; pw.value = ''; }
    } }, name, pw, roleSelect(newRole, id => { role = id; }, ro),
      el('button', { class: 'btn', type: 'submit', disabled: ro }, icon('plus'), el('span', { text: t('plAdd') })));

    return panel([t('plPlayers', s.players.length), search],
      list.length ? el('table', { class: 'list' },
        el('thead', {}, el('tr', {}, ...['plUser', 'plRole', 'plSteamId', 'plLast'].map(k => el('th', { text: t(k) })), el('th', {}))),
        el('tbody', {}, ...rows)) : el('p', { class: 'hint', text: t('plNoPlayers') }),
      add);
  }

  function rolesPanel(ro) {
    const s = P.state;
    const btn = (text, onclick, cls = '') => el('button', { class: 'btn ghost sm ' + cls, type: 'button', text, onclick });
    const items = s.roles.map(r => el('div', { class: 'pl-role', title: roleDesc(r) },
      swatch(r),
      el('div', { class: 'pl-role-text' },
        el('b', { text: roleLabel(r) }),
        roleDesc(r) ? el('small', { class: 'hint', text: roleDesc(r) }) : null),
      el('span', { class: 'badge', text: t('plPlayersCount', r.players) }),
      el('span', { class: 'badge', text: t('plCapsCount', r.capabilities.filter(c => s.capabilities.includes(c)).length) }),
      r.readOnly ? el('span', { class: 'badge sec', text: r.technical ? t('plTechnical') : t('plBuiltIn'), title: r.technical ? t('plTechnicalHint') : t('plBuiltInHint') }) : null,
      ...(ro ? [btn(t('plView'), () => editRole(r, 'view'))]
        : r.technical ? [btn(t('plView'), () => editRole(r, 'view')), btn(t('plCopy'), () => editRole(r, 'copy'))]
        : r.readOnly ? [btn(t('plEdit'), () => editRole(r, 'replace')), btn(t('plCopy'), () => editRole(r, 'copy'))]
        : [btn(t('plEdit'), () => editRole(r, 'edit')), btn(t('plCopy'), () => editRole(r, 'copy')),
           btn(t('plDeleteRole'), () => { if (window.confirm(t('plDeleteRoleConfirm', r.name, r.players))) act('deleteRole', { role: r.id }); }, 'danger')])));
    return panel([t('plRoles'), el('button', { class: 'btn sm', type: 'button', disabled: ro, onclick: () => editRole(null, 'new') }, icon('plus'), el('span', { text: t('plNewRole') }))],
      el('p', { class: 'hint', text: t('plBuiltInHint') }),
      el('div', { class: 'pl-roles' }, ...items));
  }

  // A capability's readable name and description from the texts; the game's own name is the fallback.
  const capName = c => (A.S.texts.caps?.[c]?.[0]) ?? c;
  const capTip = c => { const d = A.S.texts.caps?.[c]; return (d ? d[1] + '\n' : '') + c; };
  // A role name not used yet: base, then "base 2", "base 3"…
  const freeName = base => {
    const used = new Set(P.state.roles.map(r => r.name.toLowerCase()));
    if (!used.has(base.toLowerCase())) return base;
    for (let i = 2; ; i++) if (!used.has((base + ' ' + i).toLowerCase())) return base + ' ' + i;
  };

  // mode: view, edit (a custom role), copy, replace (your version of a built-in role), new.
  function editRole(r, mode) {
    const s = P.state;
    const readOnly = mode === 'view';
    // Only capabilities the editor knows: the game also stores a technical "None" for built-in roles.
    const chosen = new Set((r ? r.capabilities : ['LoginOnServer']).filter(c => s.capabilities.includes(c)));
    const builtInLabel = r && r.readOnly ? t('rb_' + r.name) : r?.name;
    const startName = mode === 'copy' ? freeName(builtInLabel) : mode === 'replace' ? freeName(builtInLabel) : r?.name ?? '';
    const name = el('input', { type: 'text', value: startName, maxlength: 64, disabled: readOnly, 'aria-label': t('plRoleName') });
    const desc = el('input', { type: 'text', value: mode === 'copy' || mode === 'replace' ? roleDesc(r) : r?.description ?? '', maxlength: 512, disabled: readOnly, 'aria-label': t('plRoleDesc') });
    const color = el('input', { type: 'color', value: hex(r?.color ?? [0.9, 0.9, 0.9]), disabled: readOnly, 'aria-label': t('plRoleColor') });
    const count = el('span', { class: 'muted' });
    const box = el('div', { class: 'pl-groups' });
    const filter = el('input', { type: 'search', placeholder: t('plCapsFilter'), 'aria-label': t('plCapsFilter') });
    let detailed = false;
    const open = new Set();
    const allBox = el('input', { type: 'checkbox' });
    allBox.addEventListener('change', e => { detailed = e.target.checked; paint(); });

    const setCount = () => { count.textContent = t('plCaps', chosen.size, s.capabilities.length); };
    const paint = () => {
      setCount();
      const q = filter.value.trim().toLowerCase();
      const match = c => !q || c.toLowerCase().includes(q) || capName(c).toLowerCase().includes(q) || capTip(c).toLowerCase().includes(q);
      box.replaceChildren(...s.groups.map(g => {
        const caps = g.capabilities.filter(c => match(c) && (!readOnly || chosen.has(c)));
        if (!caps.length) return null;
        const on = g.capabilities.filter(c => chosen.has(c)).length;
        const gcb = el('input', { type: 'checkbox', checked: on === g.capabilities.length, disabled: readOnly, 'aria-label': t('cg_' + g.id) });
        gcb.indeterminate = on > 0 && on < g.capabilities.length;
        gcb.addEventListener('click', e => e.stopPropagation());
        gcb.addEventListener('change', e => { for (const c of g.capabilities) { if (e.target.checked) chosen.add(c); else chosen.delete(c); } paint(); });
        const det = el('details', { open: detailed || !!q || open.has(g.id) },
          el('summary', { title: g.capabilities.map(capName).join(', ') },
            gcb, el('b', { text: t('cg_' + g.id) }), el('span', { class: 'badge', text: on + ' / ' + g.capabilities.length })),
          el('div', { class: 'pl-caps' }, ...caps.map(c => {
            const cb = el('input', { type: 'checkbox', checked: chosen.has(c), disabled: readOnly });
            cb.addEventListener('change', e => { if (e.target.checked) chosen.add(c); else chosen.delete(c); paint(); });
            return el('label', { class: 'check', title: capTip(c) }, cb, el('span', { text: capName(c) }));
          })));
        det.addEventListener('toggle', () => { if (det.open) open.add(g.id); else open.delete(g.id); });
        return det;
      }).filter(Boolean));
    };
    filter.addEventListener('input', paint);

    // Take the capabilities of another role.
    const from = el('select', { 'aria-label': t('plStartFrom') },
      el('option', { value: '', text: t('plStartFrom') }),
      ...s.roles.filter(x => x !== r).map(x => el('option', { value: x.id, text: roleLabel(x), title: roleDesc(x) })));
    from.addEventListener('change', e => {
      const src = s.roles.find(x => String(x.id) === e.target.value);
      if (!src) return;
      chosen.clear();
      src.capabilities.filter(c => s.capabilities.includes(c)).forEach(c => chosen.add(c));
      e.target.value = '';
      paint();
    });
    paint();

    // Level: which role this one comes after. A version of a built-in role keeps that role's level.
    const before = r && mode === 'edit' ? s.roles[s.roles.indexOf(r) - 1] : null;
    const level = el('select', { disabled: readOnly || mode === 'replace', 'aria-label': t('plLevel'), title: t('plLevelHint') },
      el('option', { value: '', text: t('plLevelLowest') }),
      ...s.roles.filter(x => mode !== 'edit' || x !== r).map(x => el('option', { value: x.id, text: t('plLevelAfter', roleLabel(x)),
        selected: mode === 'copy' || mode === 'replace' ? x === r : x === before })));

    const save = el('button', { class: 'btn primary', type: 'button', text: t('plSave'), onclick: async () => {
      const role = { id: mode === 'edit' ? r.id : null, name: name.value.trim(), description: desc.value.trim(), color: fromHex(color.value), capabilities: [...chosen] };
      if (mode === 'replace') role.replaces = r.id;
      else if (level.value) role.after = parseInt(level.value, 10);
      if (await act('saveRole', { role })) A.$('dlg').close();
    } });
    const title = mode === 'new' ? t('plNewRole') : mode === 'copy' ? t('plCopyTitle', roleLabel(r)) : mode === 'replace' ? t('plReplaceTitle', roleLabel(r)) : roleLabel(r);
    A.$('dlgBody').replaceChildren(...[
      el('h3', { text: title }),
      mode === 'view' && r?.readOnly ? el('p', { class: 'hint', text: roleDesc(r) + ' ' + (r.technical ? t('plTechnicalHint') : t('plBuiltInHint')) }) : null,
      mode === 'replace' ? el('p', { class: 'banner warn', text: t('plReplaceNote', roleLabel(r), r.players) }) : null,
      el('div', { class: 'pl-form' },
        el('label', { class: 'stack' }, el('span', { text: t('plRoleName') }), name),
        el('label', { class: 'stack' }, el('span', { text: t('plRoleDesc') }), desc),
        el('label', { class: 'stack' }, el('span', { text: t('plRoleColor') }), color)),
      readOnly ? null : el('label', { class: 'stack pl-level' }, el('span', { text: t('plLevel') }), level, el('small', { class: 'hint', text: t('plLevelHint') })),
      el('div', { class: 'row pl-caps-bar' }, count, readOnly ? null : from, filter,
        el('label', { class: 'check' }, allBox, el('span', { text: t('plShowAll') }))),
      readOnly ? null : el('p', { class: 'hint', text: t('plCapsHint') }),
      box,
      readOnly ? null : el('div', { class: 'row' }, save)].filter(Boolean));
    A.$('dlg').classList.add('wide');
    A.$('dlg').addEventListener('close', () => A.$('dlg').classList.remove('wide'), { once: true });
    A.$('dlg').showModal();
  }

  function defaultsPanel(ro) {
    const s = P.state;
    return panel(t('plDefaults'),
      el('p', { class: 'hint', text: t('plDefaultsHint') }),
      el('div', { class: 'pl-defaults' }, ...s.defaults.map(d => el('label', { class: 'stack' },
        el('span', { text: t('plDef_' + d.key) }),
        roleSelect(d.role, id => act('setDefault', { key: d.key, role: id }), ro)))));
  }

  function bansPanel(ro) {
    const s = P.state;
    const banForm = (fields, action, extra) => {
      const inputs = fields.map(([key, ph]) => el('input', { type: 'text', placeholder: t(ph), 'aria-label': t(ph), spellcheck: false, disabled: ro, 'data-k': key }));
      return el('form', { class: 'row', onsubmit: async e => {
        e.preventDefault();
        const params = Object.fromEntries(inputs.map(i => [i.dataset.k, i.value.trim() || null]));
        if (await act(action, { ...params, ...extra, ban: true })) inputs.forEach(i => { i.value = ''; });
      } }, ...inputs, el('button', { class: 'btn sm', type: 'submit', disabled: ro, text: t('plBanAdd') }));
    };
    const unban = (action, params) => el('button', { class: 'btn ghost sm', type: 'button', disabled: ro, text: t('plUnban'), onclick: () => act(action, { ...params, ban: false }) });
    return panel(t('plBans'),
      el('h4', { text: t('plBannedIds', s.bannedIds.length) }),
      s.bannedIds.length ? el('table', { class: 'list' }, el('tbody', {}, ...s.bannedIds.map(b => el('tr', {},
        el('td', { class: 'mono', text: b.steamId }), el('td', { class: 'muted', text: b.reason || '' }), el('td', { class: 'actions' }, unban('banSteamId', { steamId: b.steamId })))))) : el('p', { class: 'hint', text: t('plNoBans') }),
      banForm([['steamId', 'plSteamId'], ['reason', 'plReason']], 'banSteamId'),
      el('h4', { text: t('plBannedIps', s.bannedIps.length) }),
      s.bannedIps.length ? el('table', { class: 'list' }, el('tbody', {}, ...s.bannedIps.map(b => el('tr', {},
        el('td', { class: 'mono', text: b.ip }), el('td', { text: b.username || '' }), el('td', { class: 'muted', text: b.reason || '' }), el('td', { class: 'actions' }, unban('banIp', { ip: b.ip })))))) : el('p', { class: 'hint', text: t('plNoBans') }),
      banForm([['ip', 'plIp'], ['username', 'plUser'], ['reason', 'plReason']], 'banIp'));
  }

  // "How friends connect": this PC's firewall, the router's port forwarding and the internet address (all checked locally).
  async function showConnect() {
    const dlg = A.$('dlg'), body = A.$('dlgBody');
    const server = A.S.server;
    const badge = (cls, text) => el('span', { class: 'badge ' + cls, text });
    const paint = r => {
      const kids = [el('h3', { text: t('connectTitle', server) }), el('p', { class: 'hint', text: t('connectIntro') })];
      if (!r) { kids.push(el('p', { text: t('connectChecking') })); body.replaceChildren(...kids); return; }
      const port = r.ports[0]?.port;
      const copy = text => el('button', { class: 'btn sm', type: 'button', text: t('copy'), onclick: async () => { await call('copy', { text }); toast(t('copied')); } });
      // the address
      if (r.routerBlocked) kids.push(el('div', { class: 'banner err', text: t('connectProviderNat', r.externalIp ?? '', r.routerBlocked) }));
      else if (r.address) kids.push(el('div', { class: 'connect-addr' }, el('span', { text: t('connectAddress') }), el('b', { class: 'mono', text: r.address }), copy(r.address)));
      else if (r.externalKind === 'cgnat') kids.push(el('div', { class: 'banner err', text: t('connectCgnat', r.externalIp) }));
      else if (r.externalKind === 'private') kids.push(el('div', { class: 'banner warn', text: t('connectDoubleNat', r.externalIp) }));
      else kids.push(el('div', { class: 'banner info', text: t('connectNoExternal') }));
      if (r.lanIps.length) kids.push(el('p', {}, el('span', { text: t('connectLan') + ' ' }), el('b', { class: 'mono', text: r.lanIps.map(ip => ip + ':' + port).join(', ') })));
      // the ports
      const fw = { allowed: ['ok', 'connectFwAllowed'], missing: ['warn', 'connectFwMissing'], blocked: ['err', 'connectFwBlocked'], off: ['sec', 'connectFwOff'], unknown: ['sec', 'connectUnknown'] };
      const rt = { ok: ['ok', 'connectRtOk'], missing: ['warn', 'connectRtMissing'], other: ['err', 'connectRtOther'], unknown: ['sec', r.routerFound ? 'connectUnknown' : 'connectRtNone'] };
      kids.push(el('table', { class: 'list connect-ports' },
        el('thead', {}, el('tr', {}, ...['connectPort', 'connectListen', 'connectFirewall', 'connectRouter'].map(k => el('th', { text: t(k) })))),
        el('tbody', {}, ...r.ports.map(x => el('tr', {},
          el('td', {}, el('b', { class: 'mono', text: 'UDP ' + x.port }), el('small', { class: 'hint', text: ' ' + x.key + (x.key === 'UDPPort' ? ' · ' + t('connectSteamOnly') : '') })),
          el('td', {}, x.listening ? badge('ok', t('connectListening')) : badge('sec', t('connectNotListening'))),
          el('td', { title: x.firewallRule ?? '' }, badge(fw[x.firewall][0], t(fw[x.firewall][1]))),
          el('td', { title: x.routerTo ?? '' }, badge(rt[x.router][0], t(rt[x.router][1], x.routerTo ?? ''))))))));
      // what to do
      const tips = [];
      if (!r.running) tips.push(t('connectTipStart'));
      if (r.firewallKnown && !r.firewallOn) tips.push(t('connectTipOtherFw'));
      if (r.ports.some(x => x.firewall === 'blocked')) tips.push(t('connectTipBlocked'));
      if (r.routerFound && r.running && r.upnpOption && !r.routerBlocked && r.ports.some(x => x.router === 'missing')) tips.push(t('connectTipUpnpFailed'));
      if (!r.routerFound) tips.push(t('connectTipNoUpnp', r.ports.map(x => x.port).join(', ')));
      if (!r.dedicatedSteam) tips.push(t('connectTipNoSteam'));
      if (tips.length) kids.push(el('ul', { class: 'connect-tips' }, ...tips.map(x => el('li', { text: x }))));
      const busy = async (method, btn) => {
        btn.disabled = true;
        const res = await guard(() => call(method, { server }));
        btn.disabled = false;
        if (res) { paint(res); toast(t('connectDone')); }
      };
      const fwBtn = el('button', { class: 'btn sm', type: 'button', text: t('connectFwAdd'), title: r.command });
      fwBtn.onclick = () => { if (window.confirm(t('connectFwConfirm', r.command))) busy('connectFirewall', fwBtn); };
      const rtBtn = el('button', { class: 'btn sm', type: 'button', text: t('connectRtAdd') });
      rtBtn.onclick = () => { if (window.confirm(t('connectRtConfirm', r.routerName ?? '', r.lanIps[0] ?? ''))) busy('connectRouter', rtBtn); };
      const again = el('button', { class: 'btn sm ghost', type: 'button' }, icon('refresh'), el('span', { text: t('connectAgain') }));
      again.onclick = () => run();
      kids.push(el('div', { class: 'row' },
        r.ports.some(x => x.firewall === 'missing') ? fwBtn : null,
        r.routerFound && r.lanIps.length && !r.routerBlocked && r.ports.some(x => x.router === 'missing') ? rtBtn : null,
        again));
      if (r.ports.some(x => x.firewall === 'missing')) kids.push(el('p', { class: 'hint' }, el('span', { text: t('connectFwManual') + ' ' }), el('code', { class: 'mono connect-cmd', text: r.command })));
      body.replaceChildren(...kids.filter(Boolean));
    };
    const run = async () => { paint(null); const r = await guard(() => call('connectCheck', { server })); if (r) { paint(r); P.connect = r; } };
    dlg.classList.add('wide');
    dlg.addEventListener('close', () => dlg.classList.remove('wide'), { once: true });
    dlg.showModal();
    await run();
  }

  function render() {
    const main = A.$('playersMain');
    if (!main) return;
    main.replaceChildren();
    main.append(el('h2', { text: t('plTitle') }), el('p', { class: 'hint', text: t('plIntro') }));
    if (A.S.server) main.append(el('div', { class: 'row' }, el('button', { class: 'btn sm', type: 'button', id: 'connectBtn', onclick: () => showConnect() }, el('span', { text: t('connectOpen') }))));
    const s = P.state;
    if (!s) return;
    if (!s.exists) {
      main.append(el('div', { class: 'banner warn', text: t('plNoDb', s.path) }));
      return;
    }
    const ro = s.running.length > 0;
    if (ro) main.append(el('div', { class: 'banner warn' }, el('span', { text: t('plRunning', s.running.join(', ')) }),
      el('button', { class: 'btn sm', type: 'button', onclick: () => guard(() => ensure(true)) }, icon('refresh'), el('span', { text: t('plRecheck') }))));
    main.append(playersPanel(ro), rolesPanel(ro), defaultsPanel(ro), bansPanel(ro),
      el('p', { class: 'hint' }, el('code', { class: 'path', text: s.path })));
  }

  return {
    show: () => guard(() => ensure(true)),
    connect: () => showConnect(),
    serverChanged: () => { P.state = null; P.query = ''; if (A.S.view === 'players') guard(() => ensure(true)); },
    texts: () => render(),
    _state: P,
  };
})();
