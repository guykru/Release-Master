// Release Master, Oberfläche: Grundlagen: Listen, h(), api(), Formular- und Anzeigehilfen. Kein eingebetteter Code in index.html (Content-Security-Policy).
// Teil von index.html; alle Dateien teilen sich den globalen Bereich und laden in der Reihenfolge der Nummern.
'use strict';

// Die Kategorien müssen zu Limits.Categories in Program.cs passen, die Risikowerte zu Domain/Risk.cs.
const CATS = ['Neu', 'Fehlerbehebung', 'Sicherheit', 'Breaking Change'];
const IMPACT = ['Gering', 'Mittel', 'Hoch'];
const DOWNTIME = ['Keine', 'Unter 30 Minuten', 'Über 30 Minuten'];
const ROLLBACK = ['Getestet', 'Beschrieben, nicht getestet', 'Nicht möglich'];
const STATUSES = ['Entwurf', 'In Prüfung', 'Freigegeben'];
const ROLES = ['Leser', 'Autor', 'Prüfer', 'Freigeber', 'Administrator'];

// Darstellung: «system» folgt dem Betriebssystem (über CSS), «hell» und «dunkel» gelten fest (data-theme an <html>).
const THEMES = [['system', 'Wie das System'], ['hell', 'Hell'], ['dunkel', 'Dunkel']];
function applyTheme(t) {
  const v = THEMES.some(([k]) => k === t) ? t : 'system';
  if (v === 'system') document.documentElement.removeAttribute('data-theme');
  else document.documentElement.setAttribute('data-theme', v === 'dunkel' ? 'dark' : 'light');
  return v;
}
applyTheme(localStorage.getItem('rm-theme'));

// ---------- Hilfen ----------
class ApiError extends Error { constructor(status, message, body) { super(message); this.status = status; this.body = body; } }

// Jede Navigation zählt hoch. Eine Antwort, die erst nach einem Seitenwechsel eintrifft, gehört zur alten Seite: ihr Aufrufer
// wird mit StaleNav abgebrochen, damit er weder die neue Seite überschreibt noch dort Knöpfe der alten zeigt.
let navSeq = 0;
class StaleNav extends Error { constructor() { super('Seite gewechselt'); this.stale = true; } }
const NAV_FREE = /^\/api\/(tips|presence|auth|setup|assistant)(\/|\?|$)|\/unlock$/;

async function api(url, method, body, raw) {
  const seq = navSeq;
  const opt = { method: method || 'GET', headers: {} };
  if (raw) { opt.body = raw; opt.headers['Content-Type'] = 'application/octet-stream'; }
  else if (body !== undefined) { opt.body = JSON.stringify(body); opt.headers['Content-Type'] = 'application/json'; }
  const r = await fetch(url, opt);
  const text = await r.text();
  let data = null;
  try { data = text ? JSON.parse(text) : null; } catch { data = text; }
  if (r.status === 401 && !url.startsWith('/api/auth') && !url.startsWith('/api/setup')) { me = null; route(); throw new ApiError(401, 'Bitte anmelden.'); }
  if (!r.ok) throw new ApiError(r.status, typeof data === 'string' ? data : (data && (data.message || data.title)) || 'Fehler ' + r.status, data);
  if (seq !== navSeq && !NAV_FREE.test(url)) throw new StaleNav();
  return data;
}

// replaceChildren und append überspringen null, undefined und false, damit bedingte Teile (x ? h(...) : null) nicht als Text erscheinen.
for (const P of [Element.prototype, DocumentFragment.prototype]) for (const m of ['replaceChildren', 'append']) {
  const orig = P[m]; P[m] = function (...n) { return orig.apply(this, n.filter(x => x !== null && x !== undefined && x !== false)); };
}
// Wartet mit dem Aufruf, bis kurz nichts mehr getippt wurde: grosse Tabellen werden so nicht bei jedem Zeichen neu gezeichnet.
function debounce(fn, ms = 200) { let t; return (...a) => { clearTimeout(t); t = setTimeout(() => fn(...a), ms); }; }
// Dateiname aus der Antwort; filename*= trägt Umlaute, filename= nur ASCII.
function fileNameOf(r) {
  const cd = r.headers.get('Content-Disposition') || '';
  const star = cd.match(/filename\*=UTF-8''([^;]+)/i)?.[1];
  if (star) { try { return decodeURIComponent(star); } catch { /* unten weiter */ } }
  return cd.match(/filename="?([^";]+)/)?.[1] || '';
}
function h(tag, attrs, ...kids) {
  const e = document.createElement(tag);
  for (const [k, v] of Object.entries(attrs || {})) {
    if (v === undefined || v === null || v === false) continue;
    if (k === 'class') e.className = v;
    else if (k === 'text') e.textContent = v;
    else if (k.startsWith('on')) e.addEventListener(k.slice(2), v);
    else if (k === 'value') e.value = v;
    // Die CSP verbietet style-Attribute; über das Objekt ist es erlaubt.
    else if (k === 'style') e.style.cssText = v;
    else if (k === 'checked' || k === 'disabled' || k === 'selected') e[k] = !!v;
    else e.setAttribute(k, v === true ? '' : v);
  }
  for (const k of kids.flat()) if (k !== null && k !== undefined && k !== false) e.append(k instanceof Node ? k : String(k));
  return e;
}
const svg = (paths) => { const s = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  s.setAttribute('width', '22'); s.setAttribute('height', '22'); s.setAttribute('viewBox', '0 0 24 24'); s.setAttribute('fill', 'none');
  s.setAttribute('stroke', 'currentColor'); s.setAttribute('stroke-width', '2'); s.setAttribute('stroke-linecap', 'round'); s.setAttribute('stroke-linejoin', 'round');
  s.setAttribute('aria-hidden', 'true');
  for (const d of paths) { const p = document.createElementNS('http://www.w3.org/2000/svg', d.startsWith('c:') ? 'circle' : 'path');
    if (d.startsWith('c:')) { const [cx, cy, r] = d.slice(2).split(','); p.setAttribute('cx', cx); p.setAttribute('cy', cy); p.setAttribute('r', r); } else p.setAttribute('d', d);
    s.append(p); }
  return s; };
const ICON_INFO = ['c:12,12,9.5', 'M12 11v6', 'M12 7.5v.01'];
const ICON_LOGOUT = ['M9 4H5a1 1 0 0 0-1 1v14a1 1 0 0 0 1 1h4', 'M16 8l4 4-4 4', 'M20 12H9'];
const ICON_GEAR = ['c:12,12,3', 'M19.4 15a1.7 1.7 0 0 0 .3 1.8l.1.1a2 2 0 1 1-2.8 2.8l-.1-.1a1.7 1.7 0 0 0-1.8-.3 1.7 1.7 0 0 0-1 1.5V21a2 2 0 1 1-4 0v-.1a1.7 1.7 0 0 0-1.1-1.5 1.7 1.7 0 0 0-1.8.3l-.1.1a2 2 0 1 1-2.8-2.8l.1-.1a1.7 1.7 0 0 0 .3-1.8 1.7 1.7 0 0 0-1.5-1H3a2 2 0 1 1 0-4h.1a1.7 1.7 0 0 0 1.5-1.1 1.7 1.7 0 0 0-.3-1.8l-.1-.1a2 2 0 1 1 2.8-2.8l.1.1a1.7 1.7 0 0 0 1.8.3H9a1.7 1.7 0 0 0 1-1.5V3a2 2 0 1 1 4 0v.1a1.7 1.7 0 0 0 1 1.5 1.7 1.7 0 0 0 1.8-.3l.1-.1a2 2 0 1 1 2.8 2.8l-.1.1a1.7 1.7 0 0 0-.3 1.8V9a1.7 1.7 0 0 0 1.5 1H21a2 2 0 1 1 0 4h-.1a1.7 1.7 0 0 0-1.5 1z'];

const pill = (text, cls) => h('span', { class: 'pill ' + (cls || ''), text });
const catPill = (c) => pill(c, 'c-' + (c || '').split(' ')[0]);
const riskPill = (r) => pill('Risiko ' + r, 'r-' + r);
const statusPill = (s) => pill(s, 's-' + (s || '').split(' ').pop());
const dt = (iso) => iso ? new Date(iso).toLocaleString('de-CH', { dateStyle: 'short', timeStyle: 'short' }) : '';
const dateCh = (d) => d ? d.split('-').reverse().join('.') : '';
const initials = (name) => name.split(/[\s.@-]+/).filter(Boolean).map(w => w[0]).join('').slice(0, 2).toUpperCase();
const can = (role) => !!me && me.roles.includes(role);
// Audit-Trail: Prüfer, Freigeber, Administrator. Empfänger und Verteilung: alle ausser reinen Lesern.
const canAudit = () => can('Prüfer') || can('Freigeber') || can('Administrator');
const canKpi = () => can('Freigeber') || can('Administrator');
const canWork = () => can('Autor') || canAudit();
// Einfacher Modus (Einstellungen › Arbeitsweise): nur erfassen und als PDF veröffentlichen, ohne Gates, Prüfung und Go-Live.
const simple = () => !!me && me.workflow === 'Einfach';
const relStatus = (s) => simple() && s === 'Freigegeben' ? 'Veröffentlicht' : s;
const field = (label, input) => h('label', { class: 'f' }, label, input);
const select = (opts, value, extra) => h('select', extra || {}, ...[''].concat(opts).map(o => h('option', { value: o, text: o || 'Bitte wählen', selected: o === (value || '') })));
/** Auswahl als Chips statt Klappliste. Das Select bleibt (versteckt) die Quelle des Werts; ein Klick löst «input» aus. */
function chipSelect(sel, opts, label) {
  sel.hidden = true;
  const box = h('div', { class: 'chips', role: 'group', 'aria-label': label });
  const draw = () => box.replaceChildren(...opts.map(o => h('button', { type: 'button', class: 'chip' + (sel.value === o ? ' on' : ''), 'aria-pressed': String(sel.value === o), text: o, disabled: sel.disabled,
    onclick: () => { sel.value = o; sel.dispatchEvent(new Event('input', { bubbles: true })); } })), sel);
  sel.addEventListener('input', draw);
  draw();
  return box;
}
const head = (kicker, title, sub, ...actions) => h('div', { class: 'head' },
  h('div', null, kicker ? h('div', { class: 'kicker', text: String(kicker).replace(/ · /g, ', ') }) : null, h('h1', { text: title }), sub ? h('p', { class: 'sub', text: sub }) : null),
  h('div', { class: 'row noprint' }, ...actions));
const link = (href, text, primary) => h('a', { class: 'btn' + (primary ? ' p' : ''), href, text });
function note(msg, kind) { return h('div', { class: 'msg ' + (kind || 'warn'), role: 'status', text: msg }); }
function fail(e) { if (e && e.stale) return; if (!e || e.status !== 401) toast((e && e.message) || String(e), 'bad'); }
function toast(msg, kind) {
  const m = note(msg, kind || 'ok'); m.classList.add('noprint'); m.dataset.toast = '1';
  document.getElementById('main').prepend(m); setTimeout(() => m.remove(), 6000);
}
