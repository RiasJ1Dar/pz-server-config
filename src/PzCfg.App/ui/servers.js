'use strict';
// "Servers…" dialog: a new server with the game's defaults, a copy, a new name, taking a server off the list.
(() => {
  const A = window.App;
  const { t, el, icon, toast, guard, call, $ } = A;

  function section(title, hint, ...rows) {
    return el('section', { class: 'srv-sec' }, el('h4', { text: title }), hint ? el('p', { class: 'hint', text: hint }) : null, ...rows);
  }

  function nameInput(value, label) {
    return el('input', { type: 'text', value: value ?? '', 'aria-label': label, placeholder: t('srvName'), maxlength: '64', spellcheck: 'false' });
  }

  function check(label) {
    const cb = el('input', { type: 'checkbox' });
    return [cb, el('label', { class: 'check' }, cb, el('span', { text: label }))];
  }

  async function done(r, message) {
    $('dlg').close();
    await A.setServers(r.servers, r.server);
    toast(message);
  }

  function open() {
    const cur = A.S.server;
    const body = $('dlgBody');
    const newName = nameInput('', t('srvNew'));
    const newBtn = el('button', { class: 'btn primary', type: 'button' }, icon('plus'), el('span', { text: t('srvCreate') }));
    newBtn.addEventListener('click', async () => {
      if (!A.confirmLeave()) return;
      const r = await guard(() => call('serverCreate', { name: newName.value.trim() }));
      if (r) await done(r, t('srvCreated', r.server));
    });
    const parts = [
      el('h3', { text: t('srvTitle') }),
      section(t('srvNew'), t('srvNewHint'), el('div', { class: 'row' }, newName, newBtn)),
    ];
    if (cur) {
      const copyName = nameInput(cur + '_copy', t('srvCopy', cur));
      const [copyWorld, copyWorldLabel] = check(t('srvWithWorld'));
      const copyBtn = el('button', { class: 'btn', type: 'button' }, icon('layers'), el('span', { text: t('srvCopyBtn') }));
      copyBtn.addEventListener('click', async () => {
        if (!A.confirmLeave()) return;
        const r = await guard(() => call('serverCopy', { from: cur, to: copyName.value.trim(), world: copyWorld.checked }));
        if (r) await done(r, t('srvCopied', cur, r.server));
      });

      const renName = nameInput(cur, t('srvRename', cur));
      const renBtn = el('button', { class: 'btn', type: 'button' }, icon('undo'), el('span', { text: t('srvRenameBtn') }));
      renBtn.addEventListener('click', async () => {
        if (!A.confirmLeave()) return;
        const r = await guard(() => call('serverRename', { from: cur, to: renName.value.trim() }));
        if (r) await done(r, t('srvRenamed', cur, r.renamed, r.backup));
      });

      const [delWorld, delWorldLabel] = check(t('srvDeleteWorld'));
      const delBtn = el('button', { class: 'btn danger', type: 'button' }, icon('x'), el('span', { text: t('srvDeleteBtn', cur) }));
      delBtn.addEventListener('click', async () => {
        if (!window.confirm(t(delWorld.checked ? 'srvDeleteConfirmWorld' : 'srvDeleteConfirm', cur))) return;
        if (!A.confirmLeave()) return;
        const r = await guard(() => call('serverDelete', { name: cur, world: delWorld.checked }));
        if (r) await done(r, t('srvDeleted', cur, r.dir));
      });

      parts.push(
        section(t('srvCopy', cur), t('srvCopyHint'), el('div', { class: 'row' }, copyName, copyBtn), copyWorldLabel),
        section(t('srvRename', cur), t('srvRenameHint'), el('div', { class: 'row' }, renName, renBtn)),
        section(t('srvDelete', cur), t('srvDeleteHint'), delWorldLabel, el('div', { class: 'row' }, delBtn)));
    }
    body.replaceChildren(...parts);
    $('dlg').showModal();
    newName.focus();
  }

  window.ServersView = { open };
})();
