// The feedback widget. It writes a note about what a check got right or wrong on this PC.
// The page sends nothing anywhere, and neither does the app: the app builds the note as text, this window shows all of
// it, and "Post on GitHub" opens the project's feedback form in the person's own browser, where they paste and submit it.
// "Send by e-mail" is for people without a GitHub account: it opens a new message to the project in their own mail program.

import { $, h } from './dom.js';

const WHOLE_APP = '';

const DONE = {
  copy: ['Copied. Paste it wherever you want to send it.', 'The note could not be copied. Select the text and press Ctrl+C.'],
  save: ['Saved on this PC: ', 'The note could not be saved.'],
};
const POSTED = {
  paste: 'Your browser is opening the feedback form. The note is on the clipboard: click into "Report", press Ctrl+V, read it once more, then press Submit.',
  filled: 'Your browser is opening the feedback form with the note filled in. Read it once more, then press Submit.',
  clipboard: 'Your browser is opening the feedback form, but the note could not be copied. Select the text here, press Ctrl+C, and paste it into "Report".',
  browser: 'The browser could not be opened. Copy the note and post it on the project\'s issue page.',
};

/** What to say after "Send by e-mail". The address is always shown, for people who read their mail in a browser. */
const mailed = (code, email) => ({
  paste: `Your mail program is opening a new message. The note is on the clipboard: click into the message, press Ctrl+V, read it once more, then send. If nothing opened, send the note to ${email} from the mail you normally use.`,
  filled: `Your mail program is opening a new message with the note filled in. Read it once more, then send. If nothing opened, copy the note and send it to ${email}.`,
  clipboard: `Your mail program is opening a new message, but the note could not be copied. Select the text here, press Ctrl+C, and paste it into the message.`,
  manual: `No mail program opened. The note is on the clipboard: paste it into a new message to ${email} from the mail you normally use.`,
}[code] ?? `No mail program opened, and the note could not be copied. Select the text here, press Ctrl+C, and send it to ${email}.`);

export function createFeedback({ send, getScan }) {
  const dialog = $('feedback');
  const form = { check: WHOLE_APP, kind: '', note: '', device: true, outcomes: true, raw: false, read: false };
  let kinds = [];
  let email = '';
  let ready = false; // true while the note on screen matches the form
  let timer = 0;

  const request = () => ({
    kind: form.kind, checkId: form.check || null, note: form.note,
    includeDevice: form.device, includeOutcomes: form.outcomes, includeRaw: form.raw && form.check !== WHOLE_APP,
  });

  function setStatus(text, kind) {
    const el = $('fb-status');
    if (!el) return;
    el.textContent = text ?? '';
    el.className = `fb-status${kind ? ` ${kind}` : ''}`;
  }

  function updateButtons() {
    for (const id of ['fb-copy', 'fb-save']) if ($(id)) $(id).disabled = !ready;
    for (const id of ['fb-email', 'fb-post']) if ($(id)) $(id).disabled = !ready || !form.read;
  }

  /** Every change asks the app for the note again, so what is on screen is always exactly what would be shared. */
  function refresh() {
    ready = false;
    updateButtons();
    clearTimeout(timer);
    timer = setTimeout(() => send({ type: 'feedback', action: 'preview', request: request() }), 200);
  }

  function changed(patch) {
    Object.assign(form, patch);
    // A changed note has not been read yet.
    form.read = false;
    if ($('fb-read')) $('fb-read').checked = false;
    setStatus('');
    refresh();
  }

  function act(action) {
    if (!ready) return;
    setStatus(action === 'post' ? 'Opening your browser…' : action === 'email' ? 'Opening your mail program…' : '');
    send({ type: 'feedback', action, request: request() });
  }

  function tick(id, checked, text, hint, onchange, hidden = false) {
    return h('label', { class: 'tick', id: `${id}-row`, hidden },
      h('input', { type: 'checkbox', id, checked, onchange: (e) => onchange(e.target.checked) }),
      h('span', null, text, hint ? h('span', { class: 'muted', text: ` ${hint}` }) : null));
  }

  function render() {
    const scan = getScan();
    const checks = scan?.checks ?? [];
    if (!checks.some((c) => c.id === form.check)) form.check = WHOLE_APP;
    if (!kinds.some((k) => k.id === form.kind)) form.kind = kinds[0]?.id ?? '';
    const ask = () => kinds.find((k) => k.id === form.kind)?.ask ?? '';

    const about = h('select', { id: 'fb-check', onchange: (e) => {
      changed({ check: e.target.value });
      $('fb-raw-row').hidden = form.check === WHOLE_APP;
    } },
      h('option', { value: WHOLE_APP, selected: form.check === WHOLE_APP, text: 'Windslop as a whole' }),
      checks.map((c) => h('option', { value: c.id, selected: c.id === form.check, text: c.title })));

    const note = h('textarea', { id: 'fb-note', rows: '5', maxlength: '6000', placeholder: 'What you saw, what is actually true, and how you know.',
      oninput: (e) => changed({ note: e.target.value }) });
    note.value = form.note;

    dialog.replaceChildren(
      h('div', { class: 'sheet-head' },
        h('div', null,
          h('h2', { text: 'Feedback' }),
          h('p', { class: 'muted', text: 'Tell the people who build Windslop what it got right or wrong on this PC. Windslop sends nothing: it writes a note, you read it, and you post or e-mail it yourself.' })),
        h('button', { type: 'button', class: 'icon-btn', 'aria-label': 'Close', onclick: () => dialog.close(), text: '×' })),
      kinds.length === 0
        ? h('div', { class: 'sheet-body' }, h('p', { text: 'The note is written by the Windslop app. Start Windslop to give feedback.' }))
        : h('div', { class: 'sheet-body fb-body' },
          h('div', { class: 'fb-form' },
            h('label', { class: 'field' }, h('span', { class: 'label', text: 'What is it about?' }), about),
            h('label', { class: 'field' }, h('span', { class: 'label', text: 'What do you want to say?' }),
              h('select', { id: 'fb-kind', onchange: (e) => {
                changed({ kind: e.target.value });
                $('fb-ask').textContent = ask();
              } }, kinds.map((k) => h('option', { value: k.id, selected: k.id === form.kind, text: k.label })))),
            h('label', { class: 'field' }, h('span', { class: 'label', id: 'fb-ask', text: ask() }), note),
            h('fieldset', { class: 'field' },
              h('legend', { class: 'label', text: 'What goes into the note' }),
              tick('fb-device', form.device, 'This PC\'s maker and model, processor, memory, graphics, Windows and firmware versions.', '', (on) => changed({ device: on })),
              tick('fb-outcomes', form.outcomes, 'The result of every check, and how each part of the scan went.', 'No details.', (on) => changed({ outcomes: on })),
              tick('fb-raw', form.raw, 'The raw readings of this check.', 'They can name programs, drivers and devices.', (on) => changed({ raw: on }), form.check === WHOLE_APP)),
            h('p', { class: 'muted', text: 'Your user name, the PC\'s name, your user folder, network addresses, account ids and e-mail addresses are taken out. That works on patterns and can miss something, so read the note.' })),
          h('div', { class: 'fb-note' },
            h('div', { class: 'label', text: 'The whole note. This, and nothing else, is what you would send.' }),
            h('pre', { id: 'fb-preview', class: 'fb-preview empty', tabindex: '0', 'aria-label': 'The note', 'aria-live': 'off', text: 'Writing the note…' }))),
      kinds.length === 0 ? null : h('div', { class: 'sheet-foot fb-foot' },
        h('div', { class: 'fb-confirm' },
          tick('fb-read', form.read, 'I read the note. I am fine with it being public.', '', (on) => { form.read = on; updateButtons(); }),
          h('div', { id: 'fb-status', class: 'fb-status', role: 'status', 'aria-live': 'polite' })),
        h('div', { class: 'foot-buttons' },
          h('button', { type: 'button', class: 'btn', id: 'fb-copy', disabled: true, onclick: () => act('copy'), text: 'Copy the note' }),
          h('button', { type: 'button', class: 'btn', id: 'fb-save', disabled: true, onclick: () => act('save'), text: 'Save as a file' }),
          email ? h('button', { type: 'button', class: 'btn', id: 'fb-email', disabled: true, onclick: () => act('email'), text: 'Send by e-mail' }) : null,
          h('button', { type: 'button', class: 'btn primary', id: 'fb-post', disabled: true, onclick: () => act('post'), text: 'Post on GitHub' })),
        h('ul', { class: 'muted fb-account' },
          h('li', { text: 'Post on GitHub: public at once, under your GitHub account. A free account is needed.' }),
          email ? h('li', null, 'Send by e-mail: no account needed. It goes to ', h('span', { class: 'fb-address', text: email }),
            '. The maintainer sees your e-mail address, and may copy the note into a public issue without your name or address.') : null)));
    if (kinds.length > 0) refresh();
  }

  return {
    setKinds(list) { kinds = list ?? []; },
    /** The project's feedback address. Without one there is no "Send by e-mail" button. */
    setEmail(address) { email = address ?? ''; },
    /** Opens the widget, about one check when its id is given. */
    open(checkId) {
      if (checkId !== undefined) Object.assign(form, { check: checkId ?? WHOLE_APP, raw: false });
      form.read = false;
      render();
      if (!dialog.open) dialog.showModal();
      ($('fb-note') ?? dialog.querySelector('button'))?.focus();
    },
    /** The app's answer: the note for the form as it is now, or why it cannot be written yet. */
    onReply(message) {
      if (!dialog.open || !$('fb-preview')) return;
      if (message.action === 'preview') {
        ready = !!message.ok;
        $('fb-preview').textContent = message.ok ? message.markdown : message.message || 'The note could not be written.';
        $('fb-preview').classList.toggle('empty', !message.ok);
        updateButtons();
        return;
      }
      if (message.action === 'email') setStatus(mailed(message.message, email), message.ok ? 'ok' : 'bad');
      else if (message.action === 'post') setStatus(POSTED[message.message] ?? POSTED.browser, message.ok ? 'ok' : 'bad');
      else if (DONE[message.action]) {
        const [good, bad] = DONE[message.action];
        setStatus(message.ok ? good + (message.action === 'save' ? message.message : '') : bad, message.ok ? 'ok' : 'bad');
      }
    },
  };
}
