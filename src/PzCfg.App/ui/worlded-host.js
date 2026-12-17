'use strict';

// Reference code for the configurator's page (ui/world.js): the world editor in an <iframe> at /worlded/,
// served by WorldEditorProxy on the configurator's own origin. Contract: docs/INTEGRATION.md (postMessage, API 1).
// Uses the configurator's own call(method, params) (the WebView2 bridge) and t(key, ...args).
//
//   const ed = worldedFrame(document.getElementById('worldEditorBox'), {
//     server: A.S.server, lang: 'uk', theme: 'dark', mod: m.id,
//     onInstall: d => call('worldInstallFrom', { server: A.S.server, modId: d.mod_id, dir: d.dir }),
//     onProject: p => {}, onReady: info => {},
//   });
//   ed.goto({ mod: 'MyMod', x: 10600, y: 9700 });   // later, e.g. from the mods list
//   ed.reload();                                      // after the configurator changed the editor's files
//   ed.destroy();                                     // leaving the page (the editor process keeps running)

function worldedFrame(box, opt) {
  const q = new URLSearchParams({ lang: opt.lang || 'uk', theme: opt.theme || 'dark' });
  if (opt.mod) q.set('mod', opt.mod);
  if (opt.x != null && opt.y != null) { q.set('x', opt.x); q.set('y', opt.y); }
  const frame = document.createElement('iframe');
  frame.src = '/worlded/?' + q;
  frame.title = opt.title || 'World editor';
  frame.style.cssText = 'border:0;width:100%;height:100%;display:block';
  box.replaceChildren(frame);

  let ready = false;
  const queue = [];
  const post = m => {
    const msg = { target: 'pzwe', ...m };
    if (ready) frame.contentWindow.postMessage(msg, location.origin);
    else queue.push(msg);
  };

  async function onMessage(e) {
    // only the editor's own frame, on this origin, speaking API 1
    if (e.source !== frame.contentWindow || e.origin !== location.origin) return;
    const d = e.data;
    if (!d || d.source !== 'pzwe' || d.api !== 1) return;
    if (d.type === 'ready') {
      ready = true;
      queue.splice(0).forEach(m => frame.contentWindow.postMessage(m, location.origin));
      opt.onReady && opt.onReady(d);
    } else if (d.type === 'project') {
      opt.onProject && opt.onProject(d);
    } else if (d.type === 'install') {
      // the editor has built the mod (d.dir inside its mods folder); the configurator puts it on the server
      try {
        const r = await opt.onInstall(d);
        post({ type: 'installed', ok: true, message: (r && r.message) || t('worldInstalled', d.name || d.mod_id) });
      } catch (err) {
        post({ type: 'installed', ok: false, message: String((err && err.message) || err) });
      }
    }
  }
  addEventListener('message', onMessage);

  return {
    frame,
    goto: ({ mod, x, y } = {}) => post({ type: 'goto', mod: mod || null, x: x ?? null, y: y ?? null }),
    reload: () => post({ type: 'reload' }),
    destroy: () => { removeEventListener('message', onMessage); frame.remove(); },
  };
}
