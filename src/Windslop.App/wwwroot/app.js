// Windslop health check UI.
// It only displays a scan result (the ScanResult JSON built by Windslop.Core). It never touches the PC itself.
// Text from the scan is always written with textContent, never as HTML: names of services and programs are not trusted.

const host = window.chrome?.webview ?? null;
const params = new URLSearchParams(location.search);
const $ = (id) => document.getElementById(id);

const SEVERITY = { critical: 'Critical', warning: 'Warning', healthy: 'Healthy', notChecked: 'Not checked' };
// Checks are listed in these groups, in this order. A scan without groups lands in the first one.
const GROUPS = [
  ['performance', 'Stability and performance'],
  ['security', 'Security'],
  ['device', 'Device'],
  ['logs', 'Logs'],
  ['admin', 'Administrator scan'],
];
const SPLIT_MIN_WIDTH = 916; // list (380) + gap (16) + details (520)
const SLEEP_TRIGGERS = ['hibernate', 'lid', 'app', 'idle', 'battery', 'sleep'];
const KNOWN_TRIGGERS = [...SLEEP_TRIGGERS, 'bluescreen', 'awake'];

const state = {
  scan: null,
  selected: params.get('select'),
  geek: params.has('geek') ? params.get('geek') !== '0' : readSetting('geek') === '1',
  busy: false,
  split: true,
};

// ---------- small helpers ----------

function readSetting(key) {
  try { return localStorage.getItem(`windslop.${key}`); } catch { return null; }
}
function saveSetting(key, value) {
  try { localStorage.setItem(`windslop.${key}`, value); } catch { /* settings are a convenience only */ }
}

/** Builds an element. Strings become text nodes; null and false children are skipped. */
function h(tag, props, ...kids) {
  const el = document.createElement(tag);
  for (const [key, value] of Object.entries(props ?? {})) {
    if (value == null || value === false) continue;
    if (key === 'class') el.className = value;
    else if (key === 'text') el.textContent = value;
    else if (key === 'style') for (const [name, v] of Object.entries(value)) el.style.setProperty(name, v);
    else if (key === 'tip') attachTip(el, value);
    else if (key.startsWith('on')) el.addEventListener(key.slice(2), value);
    else el.setAttribute(key, value === true ? '' : value);
  }
  for (const kid of kids.flat(Infinity)) if (kid != null && kid !== false) el.append(kid);
  return el;
}

function svgIcon(className, pathData) {
  const ns = 'http://www.w3.org/2000/svg';
  const svg = document.createElementNS(ns, 'svg');
  for (const [k, v] of Object.entries({ class: className, viewBox: '0 0 16 16', fill: 'none', 'aria-hidden': 'true' })) svg.setAttribute(k, v);
  const path = document.createElementNS(ns, 'path');
  for (const [k, v] of Object.entries({ d: pathData, stroke: 'currentColor', 'stroke-width': '1.5', 'stroke-linecap': 'round', 'stroke-linejoin': 'round' })) path.setAttribute(k, v);
  svg.append(path);
  return svg;
}

// Dates are written the same way the scanner writes them in its sentences: "29 Dec".
const MONTHS = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];
function day(value, withYear = false) {
  const d = new Date(value);
  return `${d.getDate()} ${MONTHS[d.getMonth()]}${withYear ? ` ${d.getFullYear()}` : ''}`;
}
const pad = (n) => String(n).padStart(2, '0');
function stamp(iso) {
  const d = new Date(iso);
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())} ${pad(d.getHours())}:${pad(d.getMinutes())}`;
}
const num = (value, digits = 0) => Number(value).toLocaleString('en-GB', { maximumFractionDigits: digits });
const gb = (value) => Number(value).toFixed(1);
const plural = (n, one, many) => `${num(n)} ${n === 1 ? one : many}`;
const clamp = (v, lo, hi) => Math.min(hi, Math.max(lo, v));
function duration(minutes) {
  const hours = Math.floor(minutes / 60), rest = minutes % 60;
  return hours === 0 ? `${rest} min` : rest === 0 ? `${hours} h` : `${hours} h ${rest} min`;
}

// ---------- tooltip for chart marks (mouse and keyboard) ----------

const tipBox = $('tip');
function attachTip(el, { title, text, focusable = true }) {
  if (focusable) el.tabIndex = 0;
  el.setAttribute('role', 'img');
  el.setAttribute('aria-label', text ? `${title}. ${text}` : title);
  const show = () => {
    tipBox.replaceChildren(...[h('b', { text: title }), text ? h('span', { text }) : null].filter(Boolean));
    tipBox.hidden = false;
    const target = el.getBoundingClientRect(), box = tipBox.getBoundingClientRect();
    const left = clamp(target.left + target.width / 2 - box.width / 2, 8, window.innerWidth - box.width - 8);
    const above = target.top - box.height - 8;
    tipBox.style.left = `${left}px`;
    tipBox.style.top = `${above < 8 ? target.bottom + 8 : above}px`;
  };
  el.addEventListener('mouseenter', show);
  el.addEventListener('focus', show);
  el.addEventListener('mouseleave', hideTip);
  el.addEventListener('blur', hideTip);
}
function hideTip() { tipBox.hidden = true; }
window.addEventListener('scroll', hideTip, { passive: true });
window.addEventListener('keydown', (e) => { if (e.key === 'Escape') hideTip(); });

// ---------- page chrome ----------

function machineLine(m) {
  const cpu = (m.cpu ?? '').replace(/\((R|TM)\)/gi, '').replace(/\d+(st|nd|rd|th) Gen /i, '')
    .replace(/ CPU.*$| with .*$| @.*$/i, '').replace(/^Intel Core /i, '').replace(/\s+/g, ' ').trim();
  const gpus = m.gpus ?? [];
  const gpu = (gpus.find((g) => !/intel|microsoft basic/i.test(g)) ?? gpus[0] ?? '')
    .replace(/\((R|TM)\)/gi, '').replace(/^NVIDIA GeForce |^AMD Radeon | Laptop GPU$/gi, '').trim();
  return ['Windslop', m.model, cpu, m.ramGb ? `${Math.round(m.ramGb)} GB` : '', gpu, m.os].filter(Boolean).join(' · ');
}

function setStatus(text, kind) {
  const el = $('status');
  el.hidden = !text;
  el.className = `status${kind === 'error' ? ' error' : ''}`;
  el.replaceChildren(...[kind === 'busy' ? h('span', { class: 'spinner', 'aria-hidden': 'true' }) : null, h('span', { text: text ?? '' })].filter(Boolean));
}

function setBusy(busy, label) {
  state.busy = busy;
  $('scan').disabled = busy;
  $('main').classList.toggle('stale', busy && !!state.scan);
  for (const b of document.querySelectorAll('[data-needs-idle]')) b.disabled = busy;
  if (busy) setStatus(label, 'busy'); else setStatus(null);
}

function updateGeekButton() {
  $('geek').setAttribute('aria-pressed', String(state.geek));
  $('geek-label').textContent = `Geek details: ${state.geek ? 'on' : 'off'}`;
}

// ---------- sections ----------

function render() {
  const s = state.scan;
  const main = $('main');
  hideTip();
  if (!s) {
    main.replaceChildren(h('div', { class: 'empty' }, h('h2', { text: 'Scanning this PC' }),
      h('p', { text: 'Reading logs and settings takes about 20 seconds. Nothing is changed.' })));
    return;
  }
  $('machine').textContent = machineLine(s.machine ?? {});
  main.replaceChildren(...[
    state.geek ? metaStrip(s) : null,
    tiles(s),
    h('section', { id: 'checks', class: `checks${state.split ? ' split' : ''}`, 'aria-label': 'Checks' }, checkParts(s)),
    h('h2', { class: 'section-title', text: 'Graphs' }),
    graphs(s),
    s.graphs.logs ? h('h2', { class: 'section-title', text: 'Logs' }) : null,
    s.graphs.logs ? logsSection(s.graphs.logs) : null,
    s.device?.length ? h('h2', { class: 'section-title', text: 'Device' }) : null,
    s.device?.length ? deviceSection(s.device) : null,
    state.geek ? rawTable(s) : null,
  ].filter(Boolean));
}

function metaStrip(s) {
  const m = s.machine ?? {};
  return h('div', { class: 'meta', text: [
    `scan ${stamp(s.scannedAt)}`,
    s.elevated ? 'administrator (elevated)' : 'standard user (not elevated)',
    `took ${num(s.durationSeconds, 1)} s`,
    m.build ? `build ${m.build}` : '',
    m.bios ? `BIOS ${m.bios}` : '',
    s.toolVersion ? `Windslop ${s.toolVersion}` : '',
    'sources: System and Application event logs, CIM/WMI, powercfg, PnP device tree, registry (read)',
  ].filter(Boolean).join(' · ') });
}

function tiles(s) {
  return h('section', { class: 'tiles', 'aria-label': 'Summary' }, (s.tiles ?? []).map((t) =>
    h('div', { class: `card tile sev-${t.severity}` },
      h('div', { class: 'tile-sev', text: SEVERITY[t.severity] ?? '' }),
      h('div', { class: 'tile-label', text: t.label }),
      h('div', { class: 'tile-value', text: t.value }),
      h('div', { class: 'tile-sub', text: t.sub }))));
}

/** The open check: the picked one, or the most serious one when list and details sit side by side. */
function openCheck(s) {
  return s.checks.find((c) => c.id === state.selected) ?? (state.split ? s.checks[0] ?? null : null);
}

function checkParts(s) {
  const open = openCheck(s);
  const count = (severity) => s.checks.filter((c) => c.severity === severity).length;
  const summary = [
    [count('critical'), 'critical', 'critical'], [count('warning'), 'warning', 'warnings'],
    [count('healthy'), 'healthy', 'healthy'], [count('notChecked'), 'not checked', 'not checked'],
  ].filter(([n]) => n > 0).map(([n, one, many]) => `${n} ${n === 1 ? one : many}`).join(' · ');

  const known = GROUPS.map(([id]) => id);
  const groupOf = (c) => (known.includes(c.category) ? c.category : known[0]);
  const rows = [];
  for (const [groupId, groupName] of GROUPS) {
    const members = s.checks.filter((c) => groupOf(c) === groupId);
    if (members.length === 0) continue;
    const attention = members.filter((c) => c.severity === 'critical' || c.severity === 'warning').length;
    rows.push(h('h3', { class: 'group-label' }, groupName,
      groupId === 'admin' ? null : h('span', { text: attention === 0 ? 'all fine' : `${attention} need${attention === 1 ? 's' : ''} attention` })));
    for (const c of members) {
      const on = open?.id === c.id;
      rows.push(h('button', {
        type: 'button', class: `check-row sev-${c.severity}${on ? ' on' : ''}`, 'data-id': c.id,
        'aria-expanded': state.split ? null : String(on), 'aria-current': state.split && on ? 'true' : null,
        onclick: () => pick(c.id),
      },
        h('span', { class: 'check-dot' }),
        h('span', { class: 'check-text' }, h('span', { class: 'check-title', text: c.title }), h('span', { class: 'check-metric' }, c.metric, c.cautions?.length ? h('span', { class: 'check-flag', text: ' · read before acting' }) : null)),
        h('span', { class: 'check-sev', text: SEVERITY[c.severity] ?? '' }),
        svgIcon('chevron', 'M4 6l4 4 4-4')));
      if (on && !state.split) rows.push(details(c, s));
    }
  }
  return [
    h('div', { class: 'card check-list' },
      h('div', { class: 'check-head' }, h('h2', { text: 'Checks' }), h('div', { class: 'muted', text: summary })),
      h('div', { class: 'check-rows' }, rows)),
    state.split && open ? details(open, s) : null,
  ];
}

function details(c, s) {
  const box = (label, text) => h('div', { class: 'box' }, h('div', { class: 'label', text: label }), h('div', { text }));
  const canElevate = c.id === 'admin' && !s.elevated && host;
  return h('div', { class: `card details sev-${c.severity}`, role: 'region', 'aria-label': `Details: ${c.title}` },
    h('div', { class: 'details-top' }, h('span', { class: 'chip', text: SEVERITY[c.severity] ?? '' }), h('span', { class: 'muted', text: c.metric })),
    h('h2', { text: c.title }),
    h('p', { class: 'summary', text: c.summary }),
    c.evidence?.length ? h('div', null, h('h3', { class: 'label', text: c.severity === 'notChecked' ? 'What was skipped' : 'What the scan saw' }),
      h('ul', { class: 'evidence' }, c.evidence.map((e) => h('li', null, h('span', { text: e }))))) : null,
    c.cautions?.length ? cautions(c, s) : null,
    h('div', { class: 'boxes' }, box('How sure', c.confidence), box('Next', c.next)),
    canElevate ? h('div', { class: 'admin-action' },
      h('button', { type: 'button', class: 'btn', 'data-needs-idle': true, disabled: state.busy, onclick: () => startScan(true), text: 'Scan as administrator' }),
      h('span', { class: 'muted', text: 'Windows will ask for permission. The scan stays read-only.' })) : null,
    state.geek && c.raw?.length ? h('div', null, h('h3', { class: 'label raw-label', text: 'Raw evidence' }),
      h('div', { class: 'raw' }, c.raw.map((r) => h('div', { text: r })))) : null);
}

/** Reasons from other checks why this check's advice is not safe on its own, each with a way to open that check. */
function cautions(c, s) {
  return h('div', { class: 'cautions' },
    h('h3', { class: 'label', text: 'Before you act on this' }),
    h('ul', null, c.cautions.map((w) => {
      const other = s.checks.find((x) => x.id === w.see && x.id !== c.id);
      return h('li', null,
        h('span', { text: w.text }),
        other ? h('button', { type: 'button', class: 'caution-link', onclick: () => pick(other.id), text: `See: ${other.title}` }) : null);
    })));
}

function pick(id) {
  // Side by side, one check is always open. Stacked, tapping the open check closes it again.
  state.selected = !state.split && state.selected === id ? null : id;
  refreshChecks(id);
}

function refreshChecks(focusId) {
  const section = $('checks');
  if (!section || !state.scan) return;
  section.classList.toggle('split', state.split);
  section.replaceChildren(...checkParts(state.scan).filter(Boolean));
  if (focusId) {
    const row = section.querySelector(`[data-id="${CSS.escape(focusId)}"]`);
    row?.focus({ preventScroll: true });
    row?.scrollIntoView({ block: 'nearest' });
  }
}

// ---------- graphs ----------

function graphCard(title, sub, body, note) {
  return h('div', { class: 'card graph' },
    h('div', null, h('h3', { text: title }), sub ? h('div', { class: 'muted', text: sub }) : null),
    body,
    note ? h('div', { class: 'note', text: note }) : null);
}

function graphs(s) {
  const g = s.graphs;
  return h('section', { class: 'graphs', 'aria-label': 'Graphs' },
    perMonthCard(g), beforeCard(g), g.battery ? batteryCard(g.battery) : null, memoryCard(g.memory), timelineCard(g.graphics),
    g.switching ? switchingCard(g.switching) : null, backgroundCard(g.background));
}

// How a return went is a state, so it uses the status colours, always with its label and count next to it.
const RETURN_PARTS = [['quick', 'Back within a minute'], ['late', 'Back later than that'], ['never', 'Did not come back']];

function switchingCard(sw) {
  const rows = sw.rows ?? [];
  const cases = (r) => r.quick + r.late + r.never;
  const total = (key) => rows.reduce((n, r) => n + r[key], 0);
  const sub = `${sw.card} · each time the charger was plugged in while the card was off · last ${sw.days} days`;
  const title = 'Does the graphics card come back?';
  if (rows.every((r) => cases(r) === 0)) return graphCard(title, sub, h('div', { class: 'none', text: 'The charger was not plugged in while the card was off in this period.' }), sw.note);
  return graphCard(title, sub, [
    h('div', { class: 'returns' }, rows.map((r) => {
      const n = cases(r);
      const parts = RETURN_PARTS.filter(([key]) => r[key] > 0);
      return h('div', { class: 'return' },
        h('div', { class: 'return-head' }, h('span', { text: r.label }), h('b', { text: plural(n, 'time', 'times') })),
        n === 0 ? h('div', { class: 'muted', text: 'Did not happen in this period.' }) : [
          h('div', { class: 'split-bar slim' }, parts.map(([key, label]) =>
            h('div', { class: `seg r-${key}`, style: { flex: `${r[key]} 1 0` }, tip: { title: `${label}: ${num(r[key])} of ${num(n)}`, text: r.label } }))),
          h('div', { class: 'muted', text: parts.map(([key, label]) => `${num(r[key])} ${label.toLowerCase()}`).join(' · ') }),
        ]);
    })),
    h('ul', { class: 'legend' }, RETURN_PARTS.map(([key, label]) =>
      h('li', { class: `r-${key}` }, h('span', { class: 'swatch' }), h('span', { class: 'name', text: label }), h('span', { class: 'count', text: num(total(key)) })))),
  ], sw.note);
}

function perMonthCard(g) {
  const points = g.shutdownsPerMonth ?? [];
  const max = Math.max(0, ...points.map((p) => p.value));
  const body = max === 0 ? h('div', { class: 'none', text: 'No forced shutdowns in this period.' }) : [
    h('div', { class: 'cols' }, points.map((p) =>
      h('div', { class: 'col', tip: { title: `${p.label}: ${plural(p.value, 'forced shutdown', 'forced shutdowns')}`, text: p.partial ? 'Partial month: the log starts part-way through.' : '' } },
        h('span', { class: 'col-value', text: num(p.value) }),
        h('div', { class: `col-bar${p.partial ? ' partial' : ''}`, style: { height: `${Math.round(p.value / max * 140)}px` } })))),
    h('div', { class: 'col-labels', 'aria-hidden': 'true' }, points.map((p) => h('span', { text: p.label }))),
  ];
  return graphCard('Forced shutdowns per month', 'Times the PC went off without a clean shutdown', body, g.shutdownsNote);
}

function beforeCard(g) {
  const points = g.beforeShutdown ?? [];
  const total = points.reduce((sum, p) => sum + p.value, 0);
  const sub = `Last ${g.beforeShutdownDays} days · ${plural(total, 'forced shutdown', 'forced shutdowns')}`;
  if (total === 0) return graphCard('What happened just before each one', sub, h('div', { class: 'none', text: 'No forced shutdowns in this period.' }));
  // The colour belongs to the trigger, not to its rank, so it stays the same from scan to scan.
  const colour = (p) => `k-${KNOWN_TRIGGERS.includes(p.key) ? p.key : 'other'}`;
  const duringSleep = points.filter((p) => SLEEP_TRIGGERS.includes(p.key)).reduce((sum, p) => sum + p.value, 0);
  return graphCard('What happened just before each one', sub, [
    h('div', { class: 'split-bar' }, points.map((p) =>
      h('div', { class: `seg ${colour(p)}`, style: { flex: `${p.value} 1 0` }, tip: { title: p.label, text: `${num(p.value)} of ${num(total)} (${Math.round(p.value / total * 100)}%)` } }))),
    h('ul', { class: 'legend' }, points.map((p) =>
      h('li', { class: colour(p) }, h('span', { class: 'swatch' }), h('span', { class: 'name', text: p.label }), h('span', { class: 'count', text: num(p.value) })))),
  ], `${num(duringSleep)} of ${num(total)} happened while the PC was going to sleep or hibernating.`);
}

function batteryCard(b) {
  const severity = b.healthPct < 50 ? 'critical' : b.healthPct < 70 ? 'warning' : 'healthy';
  const shortRuntime = b.runtimeMinutes != null && b.runtimeMinutes < 120;
  const sub = b.healthPct >= 80 && shortRuntime ? 'The battery is fine. The power draw is the problem.'
    : b.healthPct < 70 ? 'The battery has lost a lot of its original capacity.'
    : 'Capacity and runtime from the Windows battery report';
  const note = b.avgWatts != null && b.runtimeMinutes != null
    ? `${num(b.fullWh, 1)} Wh divided by ${num(b.avgWatts)} W is about ${duration(b.runtimeMinutes)}.${b.healthPct >= 80 && shortRuntime ? ' Lowering the draw is the way to get more from a charge.' : ''}`
    : null;
  const stat = (label, value) => h('div', { class: 'stat' }, h('div', { class: 'stat-label', text: label }), h('div', { class: 'stat-value', text: value }));
  return graphCard('Battery', sub, [
    h('div', null,
      h('div', { class: 'meter-head' }, h('span', { text: `Capacity left${b.cycles ? ` after ${num(b.cycles)} cycles` : ''}` }), h('b', { text: `${num(b.fullWh, 1)} of ${num(b.designWh, 1)} Wh` })),
      h('div', { class: `meter sev-${severity}`, role: 'img', 'aria-label': `${num(b.healthPct, 1)} percent of the original capacity` },
        h('div', { style: { width: `${clamp(b.healthPct, 0, 100)}%` } }))),
    h('div', { class: 'stats' },
      b.avgWatts != null ? stat('Average draw', `${num(b.avgWatts)} W`) : null,
      b.runtimeMinutes != null ? stat('Full charge lasts', duration(b.runtimeMinutes)) : null),
  ], note);
}

function memoryCard(m) {
  const apps = m.apps ?? [];
  const max = Math.max(0.1, ...apps.map((a) => a.value));
  const body = apps.length === 0 ? h('div', { class: 'none', text: 'No per-app figures were read.' })
    : h('div', { class: 'hbars' }, apps.map((a) =>
      h('div', { class: 'hbar', tip: { title: `${a.label}: ${gb(a.value)} GB`, text: m.usedGb > 0 ? `${Math.round(a.value / m.usedGb * 100)}% of the memory in use` : '' } },
        h('span', { class: 'hbar-name', text: a.label }),
        h('div', { class: 'hbar-track' }, h('div', { class: 'hbar-fill', style: { width: `${a.value / max * 100}%` } })),
        h('span', { class: 'hbar-value', text: gb(a.value) }))));
  const note = `${gb(m.usedGb)} GB in use of ${gb(m.totalGb)} GB.${apps[0] ? ` ${apps[0].label} was the largest.` : ''}`;
  return graphCard('Memory by app', 'Private memory at scan time, in GB', body, note);
}

function timelineCard(t) {
  const from = +new Date(t.from), to = +new Date(t.to), span = Math.max(1, to - from);
  const position = (iso) => clamp((+new Date(iso) - from) / span * 100, 0, 100);
  const events = [...(t.events ?? [])].sort((a, b) => new Date(a.date) - new Date(b.date));
  const sub = `${day(from)} to ${day(to, true)}`;
  if (events.length === 0) return graphCard('Graphics trouble over time', sub, h('div', { class: 'none', text: 'No graphics trouble recorded in this period.' }));

  const months = [];
  const first = new Date(from);
  for (let d = new Date(first.getFullYear(), first.getMonth(), 1); +d <= to; d = new Date(d.getFullYear(), d.getMonth() + 1, 1)) {
    const at = (+d - from) / span * 100;
    if (at >= -4 && at <= 94) months.push(h('span', { style: { left: `${Math.max(0, at)}%` }, text: MONTHS[d.getMonth()] }));
  }
  const ranges = events.filter((e) => e.kind === 'range' && e.endDate);
  const marks = events.filter((e) => !(e.kind === 'range' && e.endDate));
  return graphCard('Graphics trouble over time', sub, [
    h('div', { class: 'track' },
      ranges.map((e) => h('div', { class: 'track-range', style: { left: `${position(e.date)}%`, width: `${position(e.endDate) - position(e.date)}%` }, tip: { title: `${day(e.date)} to ${day(e.endDate)}`, text: e.text } })),
      marks.map((e) => h('div', { class: `mark ${e.kind}`, style: { left: `${position(e.date)}%` }, tip: { title: day(e.date), text: e.text } }))),
    h('div', { class: 'months', 'aria-hidden': 'true' }, months),
    h('ul', { class: 'events' }, events.map((e) =>
      h('li', null, h('span', { class: 'when', text: day(e.date) }), h('span', { class: `dot ${e.kind}` }), h('span', { class: 'what', text: e.text })))),
  ]);
}

function backgroundCard(b) {
  const stat = (value, label) => h('div', { class: 'stat' }, h('div', { class: 'stat-value', text: num(value) }), h('div', { class: 'stat-label', text: label }));
  return graphCard('Background load', 'What runs without being asked', [
    h('div', { class: 'stats' },
      stat(b.processes, 'processes running'),
      stat(b.autoServices, 'auto-start services from other companies'),
      stat(b.bootDrivers, 'boot drivers from other companies')),
    h('ul', { class: 'pairs' }, (b.top ?? []).map((item) =>
      h('li', null, h('span', { class: 'name', text: item.name }), h('span', { class: 'note2', text: item.note })))),
  ]);
}

// ---------- logs ----------

const shortSource = (source) => source.replace(/^Microsoft-Windows-/i, '');

function logsSection(l) {
  return h('section', { class: 'graphs', 'aria-label': 'Logs' }, errorsPerDayCard(l), appFaultsCard(l), repeatedErrorsCard(l), state.geek ? logTable(l) : null);
}

function errorsPerDayCard(l) {
  const days = l.perDay ?? [];
  const total = (d) => d.system + d.application;
  const max = Math.max(0, ...days.map(total));
  const title = 'Errors per day';
  const sub = `System and Application logs, last ${l.days} days`;
  if (max === 0) return graphCard(title, sub, h('div', { class: 'none', text: 'No errors were logged in this period.' }));
  const height = (value) => `${Math.max(2, Math.round(value / max * 140))}px`;
  const sum = (key) => days.reduce((n, d) => n + d[key], 0);
  const peak = days.reduce((a, b) => (total(b) > total(a) ? b : a));
  return graphCard(title, sub, [
    h('div', { class: 'days', role: 'img', 'aria-label': `${num(sum('system') + sum('application'))} errors in ${l.days} days; the busiest day was ${day(peak.date)} with ${num(total(peak))}` },
      days.map((d) => h('div', { class: 'day', tip: { title: `${day(d.date)}: ${plural(total(d), 'error', 'errors')}`, text: `${num(d.system)} in System, ${num(d.application)} in Application`, focusable: false } },
        d.application ? h('div', { class: 'day-seg k-applog', style: { height: height(d.application) } }) : null,
        d.system ? h('div', { class: 'day-seg k-syslog', style: { height: height(d.system) } }) : null))),
    h('div', { class: 'day-labels', 'aria-hidden': 'true' },
      [days[0], days[Math.floor(days.length / 2)], days[days.length - 1]].map((d) => h('span', { text: day(d.date) }))),
    h('ul', { class: 'legend' },
      h('li', { class: 'k-syslog' }, h('span', { class: 'swatch' }), h('span', { class: 'name', text: 'System log: Windows and drivers' }), h('span', { class: 'count', text: num(sum('system')) })),
      h('li', { class: 'k-applog' }, h('span', { class: 'swatch' }), h('span', { class: 'name', text: 'Application log: programs' }), h('span', { class: 'count', text: num(sum('application')) }))),
  ], `The busiest day was ${day(peak.date)}, with ${plural(total(peak), 'error', 'errors')}.`);
}

function appFaultsCard(l) {
  const apps = l.apps ?? [];
  const title = 'Apps that crashed or froze';
  const sub = `Last ${l.days} days, crashes and freezes together`;
  if (apps.length === 0) return graphCard(title, sub, h('div', { class: 'none', text: 'No program crashed or froze in this period.' }));
  const max = Math.max(1, ...apps.map((a) => a.crashes + a.hangs));
  const crashes = apps.reduce((n, a) => n + a.crashes, 0), hangs = apps.reduce((n, a) => n + a.hangs, 0);
  return graphCard(title, sub,
    h('div', { class: 'hbars wide' }, apps.map((a) =>
      h('div', { class: 'hbar', tip: { title: a.app, text: `${plural(a.crashes, 'crash', 'crashes')}, ${plural(a.hangs, 'freeze', 'freezes')}, last on ${day(a.last)}` } },
        h('span', { class: 'hbar-name', text: a.app }),
        h('div', { class: 'hbar-track' }, h('div', { class: 'hbar-fill', style: { width: `${(a.crashes + a.hangs) / max * 100}%` } })),
        h('span', { class: 'hbar-value', text: num(a.crashes + a.hangs) })))),
    `${plural(crashes, 'crash', 'crashes')} and ${plural(hangs, 'freeze', 'freezes')} in total.`);
}

function repeatedErrorsCard(l) {
  const top = (l.top ?? []).slice(0, 6);
  const title = 'Most repeated errors';
  const sub = `Last ${l.days} days`;
  if (top.length === 0) return graphCard(title, sub, h('div', { class: 'none', text: 'No errors were logged in this period.' }));
  return graphCard(title, sub,
    h('ul', { class: 'repeats' }, top.map((g) => h('li', null,
      h('div', { class: 'rep-text' },
        h('span', { class: 'rep-name', text: shortSource(g.source) }),
        h('span', { class: 'rep-what', text: g.hint || g.message || 'No description is registered for this error.' })),
      h('span', { class: 'rep-count', text: `${num(g.count)}×` })))),
    'Many log errors are harmless. The ones that repeat are the ones worth a look.');
}

function logTable(l) {
  const rows = l.top ?? [];
  if (rows.length === 0) return null;
  const head = ['Log', 'Source', 'Event ID', 'Level', 'Count', 'Last seen', 'Message'];
  return h('div', { class: 'card table-card wide' },
    h('h3', { text: `Top ${rows.length} repeated errors, raw` }),
    h('div', { class: 'muted', text: `Critical and Error level events, grouped by source and event ID, last ${l.days} days` }),
    h('div', { class: 'scroll-x', tabindex: '0', role: 'region', 'aria-label': 'Raw table of repeated log errors' },
      h('table', { class: 'logs' },
        h('thead', null, h('tr', null, head.map((label) => h('th', { scope: 'col', text: label })))),
        h('tbody', null, rows.map((g) => h('tr', null,
          h('td', { text: g.log }),
          h('th', { scope: 'row', text: g.source }),
          h('td', { text: String(g.id) }),
          h('td', { class: g.critical ? 'bad' : null, text: g.critical ? 'Critical' : 'Error' }),
          h('td', { text: num(g.count) }),
          h('td', { text: stamp(g.last) }),
          h('td', { class: 'msg', text: g.message || '(no description registered)' })))))));
}

// ---------- device ----------

function deviceSection(groups) {
  return h('section', { class: 'graphs', 'aria-label': 'Device' }, groups.map((g) =>
    h('div', { class: 'card graph info' },
      h('h3', { text: g.title }),
      h('dl', { class: 'info-rows' }, (g.rows ?? []).map((r) => [h('dt', { text: r.label }), h('dd', { text: r.value })])))));
}

function rawTable(s) {
  const rows = s.graphs.shutdownTable ?? [];
  if (rows.length === 0) return null;
  const head = ['Rebooted at', 'Bugcheck', 'SleepInProgress', 'Power button held', 'Last event before'];
  return h('div', { class: 'card table-card' },
    h('h3', { text: `Last ${plural(rows.length, 'forced shutdown', 'forced shutdowns')}, raw` }),
    h('div', { class: 'muted', text: 'Kernel-Power 41 fields, with what the logs show was going on before each' }),
    h('div', { class: 'scroll-x', tabindex: '0', role: 'region', 'aria-label': 'Raw table of forced shutdowns' },
      h('table', null,
        h('thead', null, h('tr', null, head.map((label) => h('th', { scope: 'col', text: label })))),
        h('tbody', null, rows.map((r) => h('tr', null,
          h('th', { scope: 'row', text: stamp(r.rebootedAt) }),
          h('td', { class: r.bugcheck !== '0x0' ? 'bad' : null, text: r.bugcheck }),
          h('td', { text: String(r.sleepInProgress) }),
          h('td', { text: r.powerButtonHeld ? 'yes' : 'no' }),
          h('td', { text: r.lastEvent })))))));
}

// ---------- talking to the app ----------

function startScan(asAdministrator = false) {
  if (state.busy) return;
  setBusy(true, asAdministrator ? 'Asking Windows for permission…' : 'Starting the scan…');
  if (host) host.postMessage({ type: asAdministrator ? 'scanAdmin' : 'scan' });
  else loadSavedScan();
}

/** Outside the app (a plain browser, during development) the page shows a saved scan if one sits next to it. */
async function loadSavedScan() {
  try {
    const response = await fetch('dev-scan.json', { cache: 'no-store' });
    if (!response.ok) throw new Error(String(response.status));
    onMessage({ type: 'result', scan: await response.json() });
  } catch {
    onMessage({ type: 'error', message: 'This page is the Windslop app window. Start Windslop to run a scan.' });
  }
}

function onMessage(message) {
  switch (message?.type) {
    case 'progress':
      if (state.busy) setStatus(`${message.label}…`, 'busy');
      break;
    case 'result':
      if (!Array.isArray(message.scan?.checks) || !message.scan.graphs) {
        setBusy(false);
        setStatus('The scan result could not be read.', 'error');
        break;
      }
      state.scan = message.scan;
      setBusy(false);
      render();
      requestAnimationFrame(() => host?.postMessage({ type: 'rendered' }));
      break;
    case 'cancelled':
      setBusy(false);
      break;
    case 'error':
      setBusy(false);
      setStatus(`The scan could not finish: ${message.message}`, 'error');
      if (!state.scan) $('main').replaceChildren();
      break;
  }
}

// ---------- start ----------

host?.addEventListener('message', (e) => onMessage(e.data));
$('scan').addEventListener('click', () => startScan(false));
$('geek').addEventListener('click', () => {
  state.geek = !state.geek;
  saveSetting('geek', state.geek ? '1' : '0');
  updateGeekButton();
  render();
});

// Side by side when both columns fit, otherwise details open under the tapped check.
new ResizeObserver(() => {
  const split = $('main').clientWidth >= SPLIT_MIN_WIDTH;
  if (split === state.split) return;
  state.split = split;
  refreshChecks();
}).observe($('main'));

state.split = $('main').clientWidth >= SPLIT_MIN_WIDTH;
updateGeekButton();
render();
startScan(false);
