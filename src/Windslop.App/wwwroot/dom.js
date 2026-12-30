// Small building blocks shared by every part of the UI: element lookup, an element builder, settings and the chart tooltip.
// Text is always written with textContent, never as HTML: names of services and programs are not trusted.

export const $ = (id) => document.getElementById(id);
export const clamp = (v, lo, hi) => Math.min(hi, Math.max(lo, v));

export function readSetting(key) {
  try { return localStorage.getItem(`windslop.${key}`); } catch { return null; }
}
export function saveSetting(key, value) {
  try { localStorage.setItem(`windslop.${key}`, value); } catch { /* settings are a convenience only */ }
}

/** Builds an element. Strings become text nodes; null and false children are skipped. */
export function h(tag, props, ...kids) {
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

export function svgIcon(className, pathData) {
  const ns = 'http://www.w3.org/2000/svg';
  const svg = document.createElementNS(ns, 'svg');
  for (const [k, v] of Object.entries({ class: className, viewBox: '0 0 16 16', fill: 'none', 'aria-hidden': 'true' })) svg.setAttribute(k, v);
  const path = document.createElementNS(ns, 'path');
  for (const [k, v] of Object.entries({ d: pathData, stroke: 'currentColor', 'stroke-width': '1.5', 'stroke-linecap': 'round', 'stroke-linejoin': 'round' })) path.setAttribute(k, v);
  svg.append(path);
  return svg;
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
export function hideTip() { tipBox.hidden = true; }
window.addEventListener('scroll', hideTip, { passive: true });
window.addEventListener('keydown', (e) => { if (e.key === 'Escape') hideTip(); });
