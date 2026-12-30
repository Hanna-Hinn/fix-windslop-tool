// Looking for a new version of Windslop. This is the one thing the app does online, and it happens only when the
// person clicks "Check for updates", or at start after they ticked that choice in the Guide. The page itself never
// goes online: it asks the app, and the app asks GitHub for the newest release. Installing is a second, separate click.

import { $, h } from './dom.js';

const SAID = {
  checking: 'Asking GitHub for the newest version…',
  current: 'You have the newest version.',
  none: 'No release has been published yet.',
};

export function createUpdates({ send }) {
  const line = $('updates');
  const note = $('update-note');
  const view = { app: null, status: 'idle', version: '', canInstall: false, message: '', percent: null, dismissed: false };

  /** The line at the bottom of the window: the version, and the button that looks for a newer one. */
  function footer() {
    const version = view.app?.version;
    line.replaceChildren(...[
      h('span', { text: version ? `Windslop ${version}` : 'Windslop' }),
      h('button', { type: 'button', class: 'text-link', disabled: view.status === 'checking' || view.status === 'downloading' || view.status === 'starting',
        onclick: () => send({ type: 'update', action: 'check' }), text: 'Check for updates' }),
      SAID[view.status] ? h('span', { text: SAID[view.status] }) : null,
    ].filter(Boolean));
  }

  function later() {
    view.dismissed = true;
    render();
  }

  /** The bar under the header: shown only when there is a new version, a download in progress, or a failure to report. */
  function bar() {
    const close = h('button', { type: 'button', class: 'icon-btn', 'aria-label': 'Not now', onclick: later, text: '×' });
    const whatsNew = h('button', { type: 'button', class: 'text-link', onclick: () => send({ type: 'open', link: 'releases' }), text: 'What is new' });
    switch (view.status) {
      case 'available':
        if (view.dismissed) return null;
        return view.canInstall
          ? [h('div', { class: 'update-text' },
              h('b', { text: `Windslop ${view.version} is available.` }),
              h('span', { class: 'muted', text: 'Installing downloads the setup program from the project\'s releases on GitHub, checks it against the checksum published there, and starts it. Windows may ask for permission. Windslop closes and starts again when it is done.' })),
            h('div', { class: 'update-actions' }, whatsNew,
              h('button', { type: 'button', class: 'btn primary', onclick: () => send({ type: 'update', action: 'install' }), text: 'Install it' }), close)]
          : [h('div', { class: 'update-text' },
              h('b', { text: `Windslop ${view.version} is available.` }),
              h('span', { class: 'muted', text: 'This copy was not put here by the setup program, so it does not replace itself. The download page has the new version.' })),
            h('div', { class: 'update-actions' },
              h('button', { type: 'button', class: 'btn', onclick: () => send({ type: 'open', link: 'releases' }), text: 'Open the download page' }), close)];
      case 'downloading':
        return [h('span', { class: 'spinner', 'aria-hidden': 'true' }),
          h('span', { text: `Downloading Windslop ${view.version}… ${view.percent ?? 0}%` })];
      case 'starting':
        return [h('span', { class: 'spinner', 'aria-hidden': 'true' }),
          h('span', { text: 'The setup program is starting. Windslop closes now and starts again when the update is installed.' })];
      case 'failed':
        if (view.dismissed) return null;
        return [h('div', { class: 'update-text' },
            h('b', { text: view.version ? `Windslop ${view.version} was not installed.` : 'Looking for a new version did not work.' }),
            h('span', { text: view.message })),
          h('div', { class: 'update-actions' }, close)];
      default:
        return null;
    }
  }

  function render() {
    footer();
    const content = bar();
    note.hidden = !content;
    note.className = `status update-note${view.status === 'failed' ? ' error' : ''}`;
    note.replaceChildren(...(content ?? []));
  }

  return {
    setApp(app) {
      view.app = app;
      render();
    },
    /** { type: "update", status, version, canInstall, message, percent } from the app. */
    onMessage(message) {
      view.status = message.status ?? 'idle';
      view.version = message.version ?? view.version;
      view.canInstall = !!message.canInstall;
      view.message = message.message ?? '';
      view.percent = message.percent ?? null;
      view.dismissed = false;
      render();
    },
  };
}
