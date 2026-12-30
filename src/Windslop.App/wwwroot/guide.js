// The welcome steps: what Windslop is, the terms of use, how to read a result, and what this PC needs before the first scan.
// They open by themselves until the terms are accepted, and from the "Guide" button afterwards.
// No scan starts from here before the terms are accepted; the app enforces the same rule on its side.

import { $, h } from './dom.js';

const STEPS = ['Welcome', 'Terms', 'Reading results', 'Ready'];
const SETUP_STATE = { ok: ['OK', 'healthy'], needed: ['Needed', 'critical'], limited: ['Limited', 'warning'] };
const LINK_LABEL = { webview2: "Open Microsoft's download page" };

const PROMISES = [
  ['It only looks.', 'A scan changes nothing on this PC: no setting, service, driver or file.'],
  ['Nothing about this PC leaves it.', 'No telemetry. Feedback is text that you read and post yourself. The app goes online for one thing only: to look for a new version, when you ask it to or after you switched that on.'],
  ['It does not guess.', 'What cannot be read is shown as "Not checked". Every result shows its evidence and how sure it is.'],
  ['It asks before it gets more rights.', 'The window runs as a standard user. "Scan as administrator" goes through the normal Windows prompt.'],
];

const SEVERITIES = [
  ['critical', 'Critical', 'Needs attention soon. Left alone, it can cost you data or a working PC.'],
  ['warning', 'Warning', 'Worth a look when you have time.'],
  ['healthy', 'Healthy', 'Checked, and fine.'],
  ['notChecked', 'Not checked', 'Could not be read. That means unknown, not fine.'],
];

/** Bold, code and link marks inside one line of the terms. A link keeps its words; the address is not shown. */
function inline(text) {
  const parts = [];
  const pattern = /\*\*(.+?)\*\*|`(.+?)`|\[(.+?)\]\((.+?)\)/g;
  let at = 0;
  for (const m of text.matchAll(pattern)) {
    if (m.index > at) parts.push(text.slice(at, m.index));
    parts.push(m[1] != null ? h('strong', { text: m[1] }) : m[2] != null ? h('code', { text: m[2] }) : m[3]);
    at = m.index + m[0].length;
  }
  if (at < text.length) parts.push(text.slice(at));
  return parts;
}

/** The terms come as a small Markdown text. Only headings, paragraphs and lists are understood; everything is written as text. */
function termsBody(markdown) {
  const out = [];
  let list = null;
  for (const line of markdown.split('\n')) {
    const text = line.trim();
    if (text.startsWith('- ')) {
      if (!list) out.push(list = h('ul', null));
      list.append(h('li', null, inline(text.slice(2))));
      continue;
    }
    list = null;
    if (text === '' || text.startsWith('# ')) continue; // the dialog has its own title
    out.push(text.startsWith('## ') ? h('h4', { text: text.slice(3) }) : h('p', null, inline(text)));
  }
  return out;
}

export function createGuide({ send, onStart }) {
  const dialog = $('guide');
  const view = { step: 0, first: false, agreed: false, app: null, terms: '', waiting: false };
  const accepted = () => !!view.app?.termsAccepted;

  // Until the terms are accepted, Escape must not close the steps and leave an empty window behind.
  dialog.addEventListener('cancel', (e) => { if (!accepted() || view.first) e.preventDefault(); });

  function welcome() {
    return [
      h('h2', { text: 'Welcome to Windslop' }),
      h('p', { class: 'lead', text: 'Windslop looks at this PC and tells you in plain language what it found: forced shutdowns, a worn battery, drivers that fail, security settings that are off.' }),
      h('ul', { class: 'promises' }, PROMISES.map(([title, text]) => h('li', null, h('b', { text: title }), h('span', { text })))),
      h('p', { class: 'muted', text: 'This is early software and has met few PCs so far. A result can be wrong on yours. If it is, the Feedback button is how the people who build it find out.' }),
    ];
  }

  function terms() {
    const when = view.app?.termsAcceptedAt ? new Date(view.app.termsAcceptedAt).toLocaleDateString('en-GB', { day: 'numeric', month: 'short', year: 'numeric' }) : '';
    return [
      h('h2', { text: 'Terms of use and conduct' }),
      h('p', { class: 'lead', text: 'Please read these before the first scan. They are short.' }),
      h('div', { class: 'terms', tabindex: '0', role: 'region', 'aria-label': 'Terms of use' },
        view.terms ? termsBody(view.terms) : h('p', { text: 'The terms are in the file TERMS.md, next to the app.' })),
      h('div', { class: 'link-row' },
        h('button', { type: 'button', class: 'text-link', onclick: () => send({ type: 'open', link: 'conduct' }), text: 'Open the Code of Conduct' }),
        h('span', { class: 'muted', text: 'Both texts are also in the app folder: TERMS.md and CODE_OF_CONDUCT.md.' })),
      accepted()
        ? h('p', { class: 'accepted', text: `You accepted version ${view.app.termsVersion} of these terms${when ? ` on ${when}` : ''}.` })
        : h('label', { class: 'tick' },
          h('input', { type: 'checkbox', id: 'guide-agree', checked: view.agreed, onchange: (e) => { view.agreed = e.target.checked; $('guide-next').disabled = !view.agreed; } }),
          h('span', { text: 'I have read the terms of use and the Code of Conduct, and I accept them.' })),
      accepted() ? null : h('p', { class: 'muted', text: 'If you do not accept them, close the window. Nothing has been scanned.' }),
    ];
  }

  function reading() {
    return [
      h('h2', { text: 'How to read the results' }),
      h('p', { class: 'lead', text: 'Every check ends in one of four words.' }),
      h('ul', { class: 'legend-rows' }, SEVERITIES.map(([key, word, text]) =>
        h('li', { class: `sev-${key}` }, h('span', { class: 'chip', text: word }), h('span', { text })))),
      h('ul', { class: 'how' },
        h('li', { text: 'Open a check to see what the scan saw, how sure it is, and what to do next.' }),
        h('li', { text: 'When a check shows "Before you act on this", read that part first. It is there because another check found something that makes the advice risky on this PC.' }),
        h('li', { text: 'Nothing is fixed for you. You decide what to do with a result, and when.' }),
        h('li', { text: '"Geek details" adds the raw readings behind each result.' }),
        h('li', { text: 'Is a result wrong on this PC? "Feedback" writes a note for the people who build Windslop. You read it, and you post it yourself.' })),
    ];
  }

  function ready() {
    const items = view.app?.setup ?? [];
    return [
      h('h2', { text: view.first ? 'Ready for the first scan' : 'What this PC has' }),
      h('p', { class: 'lead', text: 'This is what Windslop needs and uses on this PC.' }),
      items.length === 0 ? h('p', { class: 'muted', text: 'Start the Windslop app to see this list.' }) : h('ul', { class: 'setup' }, items.map((item) => {
        const [word, severity] = SETUP_STATE[item.state] ?? SETUP_STATE.limited;
        return h('li', { class: `sev-${severity}` },
          h('span', { class: 'chip', text: word }),
          h('div', { class: 'setup-text' },
            h('b', { text: item.title }),
            h('span', { text: item.detail }),
            item.fix ? h('span', { class: 'setup-fix', text: `What to do: ${item.fix}` }) : null,
            item.link ? h('button', { type: 'button', class: 'text-link', onclick: () => send({ type: 'open', link: item.link }), text: LINK_LABEL[item.link] ?? 'Open the page' }) : null));
      })),
      h('div', { class: 'link-row' },
        h('button', { type: 'button', class: 'btn', onclick: () => send({ type: 'hello' }), text: 'Check again' }),
        h('span', { class: 'muted', text: view.app?.ready === false ? 'Something needed is missing. Install it, then check again.' : 'The scan usually takes a few seconds and changes nothing.' })),
      // The app reports "updates" only where it can look for one; a plain browser during development has none.
      view.app?.updates ? h('div', { class: 'choice' },
        h('h4', { text: 'New versions' }),
        h('label', { class: 'tick' },
          h('input', { type: 'checkbox', id: 'guide-updates', checked: view.app.updates.auto === true, onchange: (e) => send({ type: 'update', action: 'auto', on: e.target.checked }) }),
          h('span', { text: 'Look for a new version each time Windslop starts.' })),
        h('p', { class: 'muted', text: 'Off unless you tick it. Looking asks GitHub, where the releases are published, for the newest version, at most once a day. That shows GitHub your internet address, like any web page you open, and the Windslop version you have. Nothing from a scan and nothing else about this PC is sent. Nothing is installed without a second click. You can also leave this off and use "Check for updates" at the bottom of the window.' })) : null,
    ];
  }

  function render(moveFocus = true) {
    const last = view.step === STEPS.length - 1;
    const needsAccept = view.step === 1 && !accepted();
    const canClose = accepted() && !view.first;
    const body = [welcome, terms, reading, ready][view.step]();
    const next = last
      ? h('button', { type: 'button', class: 'btn primary', id: 'guide-next', disabled: view.first && view.app?.ready === false, onclick: finish, text: view.first ? 'Start the scan' : 'Close' })
      : h('button', { type: 'button', class: 'btn primary', id: 'guide-next', disabled: needsAccept && (!view.agreed || view.waiting), onclick: forward, text: needsAccept ? 'Accept and continue' : 'Next' });

    dialog.classList.toggle('first', view.first);
    dialog.replaceChildren(
      h('div', { class: 'sheet-head' },
        h('ol', { class: 'steps', 'aria-label': 'Steps' }, STEPS.map((name, i) =>
          h('li', { class: i === view.step ? 'on' : i < view.step ? 'done' : null, 'aria-current': i === view.step ? 'step' : null }, h('span', { text: String(i + 1) }), name))),
        canClose ? h('button', { type: 'button', class: 'icon-btn', 'aria-label': 'Close', onclick: () => dialog.close(), text: '×' }) : null),
      h('div', { class: 'sheet-body guide-body', id: 'guide-body' }, body),
      h('div', { class: 'sheet-foot' },
        h('span', { class: 'muted', text: `Step ${view.step + 1} of ${STEPS.length}` }),
        h('div', { class: 'foot-buttons' },
          view.step > 0 ? h('button', { type: 'button', class: 'btn', onclick: () => go(view.step - 1), text: 'Back' }) : null,
          next)));
    if (moveFocus) {
      $('guide-body').scrollTop = 0;
      (needsAccept ? $('guide-body').querySelector('.terms') : $('guide-next'))?.focus();
    }
  }

  function go(step) {
    view.step = step;
    render();
  }

  function forward() {
    if (view.step === 1 && !accepted()) {
      // The app records the acceptance and answers with the new state; the steps move on when that arrives.
      view.waiting = true;
      render(false);
      send({ type: 'acceptTerms' });
      return;
    }
    go(view.step + 1);
  }

  function finish() {
    const first = view.first;
    view.first = false;
    dialog.close();
    if (first) onStart();
  }

  return {
    get isOpen() { return dialog.open; },
    /** Called when the app reports its state: at start, after the terms were accepted, and after "Check again". */
    update(app, termsText) {
      const justAccepted = view.waiting && !!app?.termsAccepted;
      view.app = app;
      view.terms = termsText ?? view.terms;
      view.waiting = false;
      if (!dialog.open) return;
      if (justAccepted) go(2); else render(false);
    },
    /** first: the steps end in the first scan and cannot be closed before the terms are accepted. */
    open(first) {
      view.first = first;
      view.step = 0;
      view.agreed = false;
      render(false);
      if (!dialog.open) dialog.showModal();
      $('guide-next')?.focus();
    },
  };
}
