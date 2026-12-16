// Release Master: Oberfläche als einzelne Seite. Kein eingebetteter Code in index.html (Content-Security-Policy).
'use strict';

// Die Kategorien müssen zu Limits.Categories in Program.cs passen, die Risikowerte zu Domain/Risk.cs.
const CATS = ['Neu', 'Fehlerbehebung', 'Sicherheit', 'Breaking Change'];
const IMPACT = ['Gering', 'Mittel', 'Hoch'];
const DOWNTIME = ['Keine', 'Unter 30 Minuten', 'Über 30 Minuten'];
const ROLLBACK = ['Getestet', 'Beschrieben, nicht getestet', 'Nicht möglich'];
const STATUSES = ['Entwurf', 'In Prüfung', 'Freigegeben'];
const ROLES = ['Leser', 'Autor', 'Prüfer', 'Freigeber', 'Administrator'];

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
  const m = note(msg, kind || 'ok'); m.classList.add('noprint');
  document.getElementById('main').prepend(m); setTimeout(() => m.remove(), 6000);
}

// ---------- Zustand und Navigation ----------
let me = null, authStatus = null, cleanup = [];
const main = () => document.getElementById('main');

function setPage(...nodes) { main().replaceChildren(...[areaTabs()].concat(nodes.flat()).filter(n => n !== null && n !== undefined && n !== false)); window.scrollTo(0, 0); }

// Icons als Pfade (24er-Raster), gezeichnet mit svg().
const ICONS = {
  trash: ['M3 6h18', 'M8 6V4h8v2', 'M6 6l1 14h10l1-14', 'M10 11v6', 'M14 11v6'], lock: ['M5 11h14v10H5z', 'M8 11V7a4 4 0 0 1 8 0v4'],
  cockpit: ['M12 13l4-4', 'M3.3 17a9 9 0 1 1 17.4 0'], board: ['M3 4h5v16H3z', 'M10 4h5v11h-5z', 'M17 4h4v7h-4z'],
  calendar: ['M3 5h18v16H3z', 'M3 10h18', 'M8 3v4', 'M16 3v4'], send: ['M22 3 11 14', 'M22 3l-7 18-4-7-7-4z'],
  shield: ['M12 3 4 6v6c0 5 3.5 8 8 9 4.5-1 8-4 8-9V6z', 'M9 12l2 2 4-4'], list: ['M8 6h13', 'M8 12h13', 'M8 18h13', 'M3 6h.01', 'M3 12h.01', 'M3 18h.01'],
  upload: ['M12 15V3', 'M7 8l5-5 5 5', 'M4 15v5h16v-5'], time: ['c:12,12,9', 'M12 7v5l3 2'], archive: ['M3 4h18v5H3z', 'M5 9v11h14V9', 'M10 13h4'],
  audit: ['M9 3h6l1 3h4v15H4V6h4z', 'M9 13l2 2 4-4'], apps: ['M3 3h7v7H3z', 'M14 3h7v7h-7z', 'M3 14h7v7H3z', 'M14 14h7v7h-7z'], search: ['c:11,11,7', 'M20 20l-3.5-3.5'],
  table: ['M3 4h18v16H3z', 'M3 10h18', 'M3 15h18', 'M10 10v10'],
};
let currentRelease = Number(localStorage.getItem('rm-release')) || null;
let currentReleaseInfo = null;
function setCurrentRelease(r) {
  if (!r) return;
  currentRelease = r.id; currentReleaseInfo = r; localStorage.setItem('rm-release', String(r.id));
}


// Bereiche der Seitenleiste. Jeder Bereich hat Tabs (Unterseiten) und weitere Seiten, die ihn hervorheben.
// Die Schlüssel sind die «active»-Werte aus routes. Eine Seite verschieben (z. B. die Zeitleiste) = ihre Zeile verschieben.
const AREAS = [
  { key: 'releases', label: 'Releases', icon: 'list', href: () => '#/', tabs: [], also: ['#/'] },
  { key: 'release', label: 'Release', icon: 'cockpit', href: () => currentRelease ? '#/release/' + currentRelease : '#/', release: true, tabs: [
    ['cockpit', 'Cockpit', () => '#/release/' + currentRelease],
    ['board', 'Board', () => '#/board/' + currentRelease, () => !simple()],
    ['verteilen', 'Verteilen', () => '#/verteilen/' + currentRelease, () => canWork() && !simple()],
    ['golive', 'Go-Live', () => '#/golive/' + currentRelease, () => canWork() && !simple()],
    ['sollist', 'Soll/Ist', () => '#/sollist/' + currentRelease, () => canWork() && !simple()],
    ['pruefer', 'Prüfer-Modus', () => '#/pruefer/' + currentRelease, () => !simple()]] },
  { key: 'kalender', label: 'Kalender', icon: 'calendar', href: () => '#/kalender', tabs: [
    ['kalender', 'Kalender', () => '#/kalender'],
    ['#/zeitleiste', 'Zeitleiste', () => '#/zeitleiste']] },
  { key: 'bibliothek', label: 'Bibliothek', icon: 'apps', href: () => '#/applikationen', also: ['#/import'], tabs: [
    ['kunden', 'Kunden', () => '#/kunden'],
    ['uebersicht', 'Alles pro Kunde', () => '#/uebersicht'],
    ['applikationen', 'Applikationen', () => '#/applikationen'],
    ['listen', 'Listen', () => '#/listen'],
    ['heat', 'Tickets', () => '#/heat'],
    ['#/archiv', 'Archiv', () => '#/archiv']],
    action: () => can('Autor') ? link('#/import', 'Importieren') : null },
  { key: 'audit', label: 'Audit-Trail', icon: 'audit', href: () => '#/audit', tabs: [], also: ['#/audit'], show: canAudit },
  { key: 'einstellungen', label: 'Einstellungen', icon: 'gear', href: () => '#/einstellungen', tabs: [], also: ['#/einstellungen', '#/konto'], show: () => !!me },
];
const areaOf = (active) => AREAS.find(a => a.tabs.some(t => t[0] === active) || (a.also || []).includes(active)) || null;
let navActive = null;

/** Tab-Leiste über dem Inhalt: die Unterseiten des aktuellen Bereichs. Bei nur einer erlaubten Unterseite keine Leiste. */
function areaTabs() {
  const a = areaOf(navActive);
  if (!a || (a.release && !currentRelease)) return null;
  const tabs = a.tabs.filter(t => !t[3] || t[3]());
  const action = a.action ? a.action() : null;
  if (tabs.length < 2 && !action) return null;
  return h('div', { class: 'areatabs noprint' },
    h('nav', { class: 'tabs', 'aria-label': a.label }, ...tabs.map(([k, t, href]) => h('a', { class: 'tab' + (k === navActive ? ' on' : ''), href: href(), 'aria-current': k === navActive ? 'page' : null, text: t }))),
    h('span', { class: 'grow' }),
    a.release ? h('a', { class: 'btn s', href: '#/', text: 'Release wechseln' }) : null, action);
}

// Demo-Modus: oranges Band über allem, solange Anfragen mit den Beispieldaten arbeiten.
function demoBar(on) {
  let bar = document.getElementById('demobar');
  if (!on) { if (bar) bar.remove(); return; }
  if (!bar) { bar = h('div', { id: 'demobar', class: 'demobar', role: 'status' }); document.body.insertBefore(bar, document.querySelector('.shell')); }
  const admin = me && me.roles.includes('Administrator');
  bar.replaceChildren(h('span', null, h('strong', { text: 'Demo-Modus: ' }), 'Alle Namen, Firmen und Nummern sind erfunden. Ihre echten Daten sind unberührt.'),
    admin ? h('a', { href: '#/einstellungen', text: 'Demo-Modus beenden', onclick: () => { settingsSection = 'Demo-Modus'; if (location.hash === '#/einstellungen') settingsPage(); } }) : null);
}

function renderTop(active) {
  navActive = active || null;
  demoBar(me ? me.demo : !!(authStatus && authStatus.demo));
  const top = document.getElementById('top');
  if (!me) { top.replaceChildren(h('div', { class: 'brand' }, logoImg(), h('span', { text: 'Release Master' }))); return; }
  const cur = areaOf(active);
  const r = currentReleaseInfo;
  const item = (a) => {
    const on = cur === a;
    const sub = a.release ? (r ? r.name : 'Noch keins gewählt') : null;
    return h('a', { class: 'nv' + (on ? ' on' : '') + (sub ? ' two' : ''), href: a.href(), 'aria-current': on ? 'page' : null },
      svg(a.icon === 'gear' ? ICON_GEAR : ICONS[a.icon]),
      sub ? h('span', { class: 'nvt' }, h('span', { text: a.label }), h('span', { class: 'k', text: sub })) : h('span', { text: a.label }));
  };
  const logout = async () => {
    const r = await api('/api/auth/logout', 'POST'); me = null;
    // Firmenkonto: auch beim Anbieter abmelden (er leitet danach zur App zurück).
    if (r && r.logoutUrl && /^https:\/\//.test(r.logoutUrl)) { location.href = r.logoutUrl; return; }
    if (r && r.windows) toast('Abgemeldet. Mit der Windows-Anmeldung meldet der Browser Sie beim nächsten Aufruf wieder an. Am geteilten Rechner den Browser schliessen.', 'warn');
    location.hash = '#/'; route(); };
  top.replaceChildren(
    h('a', { class: 'brand', href: '#/' }, logoImg(), h('span', { text: 'Release Master' })),
    h('button', { type: 'button', class: 'searchbtn', onclick: openPalette }, svg(ICONS.search), h('span', { text: 'Suchen' }), h('kbd', { text: 'Strg K' })),
    canWork() ? (drawBell(), bellEl) : null,
    h('nav', { class: 'nvgroup', 'aria-label': 'Bereiche' }, ...AREAS.filter(a => !a.show || a.show()).map(item)),
    h('div', { class: 'grow' }),
    h('details', { class: 'who' },
      h('summary', null, h('span', { class: 'av', 'aria-hidden': 'true', text: initials(me.display) }),
        h('span', { class: 'nvt' }, h('strong', { text: me.display }), h('span', { class: 'k', text: me.roles.join(', ') || 'keine Rolle' }))),
      h('div', { class: 'whomenu' },
        h('a', { class: 'nv' + (active === '#/hilfe' ? ' on' : ''), href: '#/hilfe', 'aria-current': active === '#/hilfe' ? 'page' : null }, svg(ICON_INFO), h('span', { text: 'Anleitung' })),
        h('a', { class: 'nv', href: '#/konto' }, h('span', { text: 'Mein Konto' })))),
    h('button', { type: 'button', class: 'nv logout', title: 'Von Release Master abmelden', onclick: logout }, svg(ICON_LOGOUT), h('span', { text: 'Abmelden' })),
    versionTag());
}
// Laufende Version dezent unten in der Seitenleiste (einmal von /api/health geholt).
let appVersionP = null;
const versionTag = () => {
  const el = h('div', { class: 'appver', title: 'Installierte Version von Release Master' });
  appVersionP = appVersionP || fetch('/api/health', { cache: 'no-store' }).then(r => r.ok ? r.json() : {}).then(j => shortVersion(j.version)).catch(() => '');
  appVersionP.then(v => { if (v) el.textContent = 'Version ' + v; });
  return el;
};
const logoImg = () => { const i = h('img', { src: 'logo-negativ.svg', alt: '', width: '34', height: '34' }); i.addEventListener('error', () => i.remove()); return i; };

const routes = [
  [/^#?\/?$/, '#/', overview],
  [/^#\/release\/(\d+)$/, 'cockpit', cockpitPage],
  [/^#\/board\/(\d+)(?:\/(\d+))?$/, 'board', board],
  [/^#\/eintrag\/(\d+)$/, 'board', entryPage],
  [/^#\/pruefung\/(\d+)$/, 'cockpit', checkPage],
  [/^#\/diff\/(\d+)$/, 'board', diffPage],
  [/^#\/zielgruppen\/(\d+)$/, 'verteilen', audiencePage],
  [/^#\/notes\/(\d+)$/, 'cockpit', notesPage],
  [/^#\/kalender(?:\/(\d{4})-(\d{2}))?$/, 'kalender', calendarPage],
  [/^#\/verteilen\/(\d+)$/, 'verteilen', distributePage],
  [/^#\/golive\/(\d+)$/, 'golive', goLivePage],
  [/^#\/pruefer\/(\d+)$/, 'pruefer', auditorPage],
  [/^#\/autopilot\/(\d+)$/, 'cockpit', autopilotPage],
  [/^#\/bestaetigen\/(\d+)$/, 'cockpit', confirmPage],
  [/^#\/sollist\/(\d+)$/, 'sollist', verifyPage],
  [/^#\/kunden(?:\/(\d+))?$/, 'kunden', customersPage],
  [/^#\/uebersicht(?:\/(.+))?$/, 'uebersicht', customerOverviewPage],
  [/^#\/applikationen$/, 'applikationen', () => appsPage()],
  [/^#\/applikationen\/import$/, 'applikationen', appImportPage],
  [/^#\/applikationen\/inventar$/, 'applikationen', inventoryPage],
  [/^#\/applikationen\/kunden$/, 'applikationen', appMatrixPage],
  [/^#\/applikationen\/(\d+)$/, 'applikationen', appsPage],
  [/^#\/listen(?:\/(\d+))?$/, 'listen', listsPage],
  [/^#\/(?:heat|tickets)$/, 'heat', () => heatChangesPage('changes')],
  [/^#\/(?:heat|tickets)\/incidents$/, 'heat', () => heatChangesPage('incidents')],
  [/^#\/(?:heat|tickets)\/problems$/, 'heat', () => heatChangesPage('problems')],
  [/^#\/zeitleiste$/, '#/zeitleiste', timelinePage],
  [/^#\/import$/, '#/import', importPage],
  [/^#\/archiv$/, '#/archiv', archivePage],
  [/^#\/audit$/, '#/audit', auditPage],
  [/^#\/einstellungen$/, '#/einstellungen', settingsPage],
  [/^#\/hilfe$/, '#/hilfe', helpPage],
  [/^#\/konto$/, '#/konto', accountPage],
];

async function route() {
  const seq = ++navSeq;
  cleanup.forEach(f => { try { f(); } catch { /* egal */ } }); cleanup = [];
  closePalette();
  if (!me) {
    try { me = await api('/api/auth/me'); } catch { me = null; }
    if (seq !== navSeq) return;
    if (!me) {
      try { authStatus = await api('/api/auth/status'); }
      catch { if (seq === navSeq) setPage(note('Der Server antwortet nicht. Bitte die Seite in einem Moment neu laden.', 'bad')); return; }
      if (seq !== navSeq) return;
      renderTop(); return loginPage();
    }
  }
  const hash = location.hash || '#/';
  for (const [re, active, page] of routes) {
    const m = hash.match(re);
    if (m) {
      const args = m.slice(1).map(x => x === undefined ? undefined : Number(x));
      const rid = ['cockpit', 'board', 'verteilen', 'golive', 'pruefer', 'sollist'].includes(active) && !/eintrag/.test(hash) ? args[0] : null;
      if (rid && rid !== (currentReleaseInfo && currentReleaseInfo.id)) { try { setCurrentRelease((await api('/api/releases/' + rid)).release); } catch { /* still */ } }
      else if (!currentReleaseInfo && currentRelease) { try { setCurrentRelease((await api('/api/releases/' + currentRelease)).release); } catch { currentRelease = null; localStorage.removeItem('rm-release'); } }
      if (seq !== navSeq) return;
      renderTop(active);
      try { await page(...args); } catch (e) { if (!(e instanceof ApiError) && !e.stale) console.error(e); fail(e); }
      if (seq !== navSeq) return;
      tipsAfterRoute();
      return;
    }
  }
  renderTop(); setPage(note('Diese Seite gibt es nicht.'));
}
window.addEventListener('hashchange', route);
// Ein Klick, dessen Fehler niemand abfängt, soll nicht wirkungslos bleiben.
window.addEventListener('unhandledrejection', ev => { if (ev.reason && ev.reason.stale) { ev.preventDefault(); return; } fail(ev.reason || new Error('Unbekannter Fehler')); });

// Anwesenheit: wer gerade wo arbeitet.
let presence = [];
async function pollPresence(where, target) {
  const draw = () => {
    if (!target.isConnected) return;
    const others = presence.filter(p => p.login.toLowerCase() !== me.login.toLowerCase());
    target.replaceChildren(h('span', { class: 'avatars' }, ...presence.map(p => h('span', { class: 'av', title: p.display, 'aria-hidden': 'true', text: initials(p.display) }))),
      h('span', { text: others.length ? 'Gerade aktiv: ' + presence.map(p => p.display + (p.login === me.login ? ' (Sie)' : '')).join(', ') : 'Sonst ist gerade niemand aktiv.' }));
  };
  const tick = async () => { try { presence = await api('/api/presence?where=' + encodeURIComponent(where)); draw(); } catch { /* still */ } };
  const seq = navSeq;
  await tick();
  if (seq !== navSeq) return;
  const t = setInterval(tick, 15000); cleanup.push(() => clearInterval(t));
}

// ---------- Anmeldung ----------
// Geführte Ersteinrichtung im Servermodus (Mockup 39): Code, Adresse, Anmeldeart, Datenbank, erster Administrator.
// Was in Umgebung oder config.json steht, zeigt der Server als festgelegt; das lässt sich hier nicht ändern.
function setupWizard() {
  const NAMES = ['Code', 'Adresse', 'Anmeldung', 'Datenbank', 'Administrator'];
  const MODES = [
    ['Local', 'Eigene Benutzer', 'Benutzername und Passwort, in Release Master verwaltet. Läuft überall, braucht kein AD.'],
    ['Oidc', 'Firmenkonto (OpenID Connect)', 'Anmeldung über Entra ID, Keycloak oder einen anderen Anbieter.'],
    ['Windows', 'Windows (Kerberos)', 'Nur mit Keytab und Dienstkonto im AD. Im Container ohne AD-Gruppen.'],
  ];
  let step = 1, ctx = null, mode = 'Local';
  const err = h('div');
  const code = h('input', { name: 'code', autocomplete: 'off', spellcheck: 'false' });
  const baseUrl = h('input', { type: 'url', autocomplete: 'off' });
  const authority = h('input', { autocomplete: 'off', placeholder: 'https://login.microsoftonline.com/<Mandant>/v2.0' });
  const clientId = h('input', { autocomplete: 'off' });
  const login = h('input', { autocomplete: 'username' });
  const display = h('input', { autocomplete: 'name' });
  const pw = h('input', { type: 'password', autocomplete: 'new-password', minlength: '12' });
  const fixedHint = (on) => on ? h('p', { class: 'muted', text: 'Vorgabe aus der Umgebung des Containers bzw. aus config.json.' }) : null;

  const body = () => {
    if (step === 1) return [
      h('h2', { text: '1 · Code eingeben' }),
      h('p', { class: 'sub', text: 'Die Einrichtung ist von aussen erreichbar. Darum braucht es einen Code, den nur kennt, wer Zugriff auf den Server hat. Er steht in der Datei ersteinrichtung.txt im Datenordner.' }),
      h('pre', { class: 'mono', text: 'docker compose exec releasemaster cat /data/ersteinrichtung.txt' }),
      field('Code für die Einrichtung', code),
      h('p', { class: 'muted', text: 'Nach 5 falschen Eingaben 5 Minuten Pause.' })];
    if (step === 2) {
      const b = ctx.baseUrl;
      return [h('h2', { text: '2 · Adresse' }),
        field('Öffentliche Adresse (für Links in E-Mails und die Rückkehr von der Firmenanmeldung)', baseUrl), fixedHint(b.locked),
        ctx.behindProxy ? h('div', { class: 'msg info', text: 'Hinter einem Reverse Proxy (Vorgabe des Containers). ' + (b.https ? 'Der Proxy meldet HTTPS, das passt.' : 'Achtung: Der Proxy meldet kein HTTPS.') }) : null,
        h('div', { class: 'chips' }, h('span', { class: 'pill', text: b.https ? 'Verschlüsselt erreichbar' : 'Nicht verschlüsselt' }), h('span', { class: 'pill', text: 'Aufgerufen als ' + b.detected }))];
    }
    if (step === 3) {
      const a = ctx.auth;
      const opts = MODES.map(([id, title, text]) => {
        const problem = id === 'Local' ? null : a.problems[id];
        const lockedOther = a.locked && id !== a.mode;
        return h('label', { class: 'wiz-opt' + (mode === id ? ' on' : '') },
          h('input', { type: 'radio', name: 'mode', checked: mode === id, disabled: lockedOther || !!problem, onchange: () => { mode = id; draw(); } }),
          h('span', { class: 'stack', style: 'gap:4px' }, h('strong', { text: title }), h('span', { class: 'muted', text: text }),
            problem && !lockedOther ? h('span', { class: 'muted', text: 'Noch nicht möglich: ' + problem }) : null));
      });
      return [h('h2', { text: '3 · Wie melden sich Benutzer an?' }), ...opts, fixedHint(a.locked),
        mode === 'Oidc' ? h('div', { class: 'grid2' },
          h('div', {}, field('Aussteller (Authority)', authority), fixedHint(a.oidcAuthorityLocked)),
          h('div', {}, field('Client-ID', clientId), fixedHint(a.oidcClientIdLocked))) : null,
        mode === 'Oidc' ? h('div', { class: 'msg info', text: 'Das Client-Secret kommt als Datei (Docker-Secret), nie über den Browser. Status: ' + (a.oidcSecret ? 'vorhanden.' : 'fehlt.') + ' Erster Administrator: ' + (a.initialAdmin || 'fehlt') + '.' }) : null,
        mode === 'Windows' ? h('div', { class: 'msg warn', text: 'Im Container liest Release Master keine AD-Gruppen. Erster Administrator ist ' + (a.initialAdmin || '(fehlt)') + ' aus Auth:InitialAdmin.' }) : null,
        h('p', { class: 'muted', text: 'Eine andere Anmeldeart als eigene Benutzer gilt ab dem nächsten Start. Später ändern: Einstellungen › Anmeldung.' })];
    }
    if (step === 4) return [h('h2', { text: '4 · Wo liegen die Daten?' }),
      h('div', { class: 'msg ok', text: 'Datenbank: ' + ctx.db.text }),
      ctx.db.kind === 'Sqlite' ? h('details', {}, h('summary', { text: 'Lieber Microsoft SQL Server?' }),
        h('p', { class: 'muted', text: 'Das Passwort gehört nicht in den Browser. Darum: diese Einrichtung hier verlassen, in der compose-Datei eintragen, Container neu starten. Die Ersteinrichtung beginnt dann auf dem SQL Server. Einrichtung auf dem SQL Server: docs/SQLSERVER.md.' }),
        h('pre', { class: 'mono', text: 'environment:\n  Database__Provider: SqlServer\n  Database__Server: sqlhost.firma.ch\n  Database__Name: ReleaseMaster\n  Database__Auth: Sql\n  Database__User: relmaster\n  Database__Password_FILE: /run/secrets/db_password\n\n# danach prüfen: docker compose run --rm releasemaster db-test' })) : null];
    const a = ctx.auth;
    if (mode !== 'Local') return [h('h2', { text: '5 · Erster Administrator' }),
      h('div', { class: 'msg info', text: 'Bei dieser Anmeldeart legt Release Master keinen Benutzer mit Passwort an. Erster Administrator ist, wer sich als ' + a.initialAdmin + ' anmeldet (Auth:InitialAdmin).' })];
    if (a.initialAdmin) { login.value = a.initialAdmin; login.disabled = true; }
    return [h('h2', { text: '5 · Erster Administrator' }),
      h('p', { class: 'sub', text: 'Diese Person erhält zusätzlich die Rollen Autor und Prüfer.' }),
      h('div', { class: 'grid2' }, field('Benutzername', login), field('Name', display)),
      field('Passwort (mindestens 12 Zeichen)', pw)];
  };

  const next = async () => {
    err.replaceChildren();
    try {
      if (step === 1) {
        ctx = await api('/api/setup/check', 'POST', { code: code.value });
        baseUrl.value = ctx.baseUrl.value || ctx.baseUrl.detected; baseUrl.disabled = ctx.baseUrl.locked;
        mode = ctx.auth.mode;
        authority.value = ctx.auth.oidcAuthority; authority.disabled = ctx.auth.oidcAuthorityLocked;
        clientId.value = ctx.auth.oidcClientId; clientId.disabled = ctx.auth.oidcClientIdLocked;
      }
      if (step === 5) return finish();
      step++; draw();
    } catch (e) { err.replaceChildren(note(e.message, 'bad')); }
  };

  const finish = async () => {
    const r = await api('/api/setup', 'POST', { code: code.value, baseUrl: ctx.baseUrl.locked ? '' : baseUrl.value, mode,
      oidcAuthority: authority.value, oidcClientId: clientId.value, login: login.value, display: display.value, password: pw.value });
    if (mode === 'Local') { me = null; location.hash = '#/hilfe'; route(); return; }
    step = 6; draw(r && r.restart === 'auto');
  };

  const draw = (auto) => {
    if (step === 6 && auto) setTimeout(() => location.reload(), 30000);
    if (step === 6) return setPage(h('div', { class: 'card stack login wide' }, h('h1', { text: 'Eingerichtet' }),
      h('p', { text: auto ? 'Release Master startet jetzt neu, damit die neue Anmeldeart gilt. Die Seite lädt in einer halben Minute neu. Kommt sie nicht wieder: docker compose up -d.'
        : 'Die neue Anmeldeart gilt nach dem Neustart des Dienstes. Bitte den Dienst bzw. Container neu starten, dann anmelden.' }),
      h('div', { class: 'chips' }, h('span', { class: 'pill', text: 'Code gelöscht' }), h('span', { class: 'pill', text: 'Einrichtung gesperrt' }), h('span', { class: 'pill', text: 'Audit-Eintrag geschrieben' }))));
    const nav = h('nav', { class: 'wiz-steps', 'aria-label': 'Schritte' }, ...NAMES.map((n, i) => h('button', { type: 'button',
      class: 'chip' + (i + 1 === step ? ' on' : ''), disabled: !ctx || i + 1 > step, 'aria-current': i + 1 === step ? 'step' : null,
      onclick: () => { step = i + 1; draw(); }, text: (i + 1 < step ? '✓ ' : (i + 1) + ' · ') + n })));
    setPage(h('form', { class: 'card stack login wide', onsubmit: ev => { ev.preventDefault(); next(); } },
      h('h1', { text: 'Release Master einrichten' }), nav, ...body(), err,
      h('div', { class: 'row', style: 'justify-content:flex-end;gap:8px' },
        step > 1 ? h('button', { type: 'button', class: 'btn', text: 'Zurück', onclick: () => { step--; draw(); } }) : null,
        h('button', { class: 'btn p', text: step === 5 ? 'Einrichten' : 'Weiter' })),
      step === 1 ? h('p', { class: 'muted' }, 'Umzug von einem anderen Server? ', h('a', { href: '#', onclick: ev => { ev.preventDefault(); setPage(h('div', { class: 'stack login wide' },
        h('h1', { text: 'Aus Sicherung übernehmen' }), h('p', { class: 'sub', text: 'Übernimmt alle Daten, Benutzer und Einstellungen aus einer Sicherung.' }),
        restoreCard(code.value, () => { me = null; authStatus = null; location.hash = '#/'; route(); }))); } }, 'Aus Sicherung übernehmen')) : null));
    (step === 1 ? code : step === 5 && mode === 'Local' ? (login.disabled ? display : login) : null)?.focus();
  };
  draw();
}

function loginPage() {
  const err = h('div');
  if (authStatus.restartPending) return setPage(h('div', { class: 'card stack login' }, h('h1', { text: 'Neustart nötig' }),
    h('p', { text: 'Die Ersteinrichtung ist abgeschlossen. Die gewählte Anmeldeart gilt nach dem Neustart des Dienstes bzw. Containers.' })));
  if (authStatus.guided) return setupWizard();
  if (authStatus.needsSetup) {
    const login = h('input', { name: 'login', value: authStatus.initialAdmin || '', autocomplete: 'username', required: true, disabled: !!authStatus.initialAdmin });
    const display = h('input', { name: 'display', autocomplete: 'name' });
    const pw = h('input', { type: 'password', autocomplete: 'new-password', required: true, minlength: '12' });
    const code = h('input', { name: 'code', autocomplete: 'off' });
    return setPage(h('form', { class: 'card stack login', onsubmit: async ev => { ev.preventDefault();
      try { await api('/api/setup', 'POST', { login: login.value, display: display.value, password: pw.value, code: code.value }); me = null; location.hash = '#/hilfe'; route(); }
      catch (e) { err.replaceChildren(note(e.message, 'bad')); } } },
      h('h1', { text: 'Ersteinrichtung' }),
      h('p', { class: 'sub', text: 'Legen Sie den ersten Administrator an. Diese Person erhält zusätzlich die Rollen Autor und Prüfer.' }),
      field('Benutzername', login), field('Name', display), field('Passwort (mindestens 12 Zeichen)', pw),
      field('Code für die Einrichtung (auf einem Server immer nötig, am Einzelplatz nur von einem anderen Rechner aus). Er steht in der Datei ersteinrichtung.txt im Datenverzeichnis.', code),
      h('p', { class: 'muted', text: 'Der Code steht in der Datei ersteinrichtung.txt im Datenverzeichnis des Dienstes.' }),
      err, h('button', { class: 'btn p', text: 'Einrichten und anmelden' }),
      h('p', { class: 'muted' }, 'Umzug von einem anderen Server? ', h('a', { href: '#', onclick: ev => { ev.preventDefault(); setPage(h('div', { class: 'stack login wide' },
        h('h1', { text: 'Aus Sicherung übernehmen' }), h('p', { class: 'sub', text: 'Übernimmt alle Daten, Benutzer und Einstellungen aus einer Sicherung. Danach melden Sie sich mit einem Konto aus der Sicherung an.' }),
        restoreCard(code.value, () => { me = null; authStatus = null; location.hash = '#/'; route(); }))); } }, 'Aus Sicherung übernehmen'))));
  }
  if (authStatus.mode === 'Oidc') return setPage(h('div', { class: 'card stack login' }, h('h1', { text: 'Anmelden' }),
    h('a', { class: 'btn p', href: '/api/auth/oidc', text: 'Mit Firmenkonto anmelden' })));
  if (authStatus.mode === 'Windows') return setPage(h('div', { class: 'card stack login' }, h('h1', { text: 'Anmeldung' }),
    note('Die Anmeldung mit Ihrem Windows-Konto hat nicht geklappt. Bitte öffnen Sie die App im Firmennetz mit einem angemeldeten Windows-Konto oder wenden Sie sich an die IT.')));
  // Link aus der Mail «neues Passwort setzen»: Benutzer und Schlüssel stehen hinter dem #, gehen also nie an den Server oder in Protokolle.
  if (location.hash.startsWith('#/passwort-neu')) {
    const q = new URLSearchParams(location.hash.split('?')[1] || '');
    history.replaceState(null, '', location.pathname + '#/passwort-neu');
    if (q.get('t')) return resetPage(q.get('u') || '', q.get('t'));
  }
  const login = h('input', { autocomplete: 'username', required: true });
  const pw = h('input', { type: 'password', autocomplete: 'current-password', required: true });
  setPage(h('form', { class: 'card stack login', onsubmit: async ev => { ev.preventDefault();
    try { await api('/api/auth/login', 'POST', { login: login.value, password: pw.value }); me = null; route(); }
    catch (e) { err.replaceChildren(note(e.message, 'bad')); } } },
    h('h1', { text: 'Anmelden' }), field('Benutzername', login), field('Passwort', pw), err, h('button', { class: 'btn p', text: 'Anmelden' }),
    h('div', { class: 'row', style: 'justify-content:space-between;gap:12px;flex-wrap:wrap' },
      h('button', { type: 'button', class: 'linkbtn', text: 'Passwort vergessen?', onclick: () => forgotPage(login.value) }),
      h('button', { type: 'button', class: 'linkbtn', text: 'Ich habe einen Code', onclick: () => resetPage(login.value) }))));
  login.focus();
}

/** Passwort vergessen: Antrag an die Administratoren (oder Link per Mail, wenn eingeschaltet und eine Adresse hinterlegt ist). */
function forgotPage(prefill) {
  const err = h('div');
  const login = h('input', { autocomplete: 'username', required: true, value: prefill || '' });
  const back = h('button', { type: 'button', class: 'linkbtn', text: 'Zurück zur Anmeldung', onclick: () => loginPage() });
  setPage(h('form', { class: 'card stack login', onsubmit: async ev => { ev.preventDefault();
    try {
      const r = await api('/api/auth/forgot', 'POST', { login: login.value });
      setPage(h('div', { class: 'card stack login' }, h('h1', { text: 'Antrag ist unterwegs' }),
        note(r.message, 'info'),
        h('p', { text: 'Melden Sie sich bei Ihren Administratoren. Sie prüfen, ob Sie es wirklich sind, und geben Ihnen einen Einmal-Code. Er gilt 30 Minuten und nur einmal. Bis dahin gilt Ihr bisheriges Passwort weiter.' }),
        h('div', null, h('button', { type: 'button', class: 'btn p', text: 'Ich habe einen Code', onclick: () => resetPage(login.value) })), back));
    } catch (e) { err.replaceChildren(note(e.message, 'bad')); } } },
    h('h1', { text: 'Neues Passwort anfordern' }),
    h('p', { class: 'sub', text: 'Ihr Antrag geht an die Administratoren. Sie prüfen, ob Sie es wirklich sind (z. B. mit einem Rückruf), und geben Ihnen einen Einmal-Code.' }),
    field('Benutzername', login), err, h('button', { class: 'btn p', text: 'Antrag senden' }), back));
  login.focus();
}

/** Einmal-Code (vom Administrator) oder Link aus der Mail einlösen und selbst ein neues Passwort setzen. */
function resetPage(prefill, token) {
  const err = h('div');
  const login = h('input', { autocomplete: 'username', required: true, value: prefill || '', readonly: !!token });
  const code = h('input', { autocomplete: 'one-time-code', required: !token, placeholder: 'XXXX-XXXX', spellcheck: 'false' });
  const pw = h('input', { type: 'password', autocomplete: 'new-password', required: true, minlength: '12' });
  const pw2 = h('input', { type: 'password', autocomplete: 'new-password', required: true, minlength: '12' });
  setPage(h('form', { class: 'card stack login', onsubmit: async ev => { ev.preventDefault();
    if (pw.value !== pw2.value) { err.replaceChildren(note('Die beiden Passwörter sind nicht gleich.', 'bad')); return; }
    try { await api('/api/auth/reset', 'POST', { login: login.value, code: token || code.value, new: pw.value }); me = null; location.hash = '#/'; await route(); toast('Passwort geändert. Alle anderen Sitzungen dieses Kontos sind beendet.'); }
    catch (e) { err.replaceChildren(note(e.message, 'bad')); } } },
    h('h1', { text: 'Neues Passwort setzen' }),
    h('p', { class: 'sub', text: token ? 'Der Link gilt 30 Minuten und nur einmal.' : 'Den Einmal-Code erhalten Sie von Ihren Administratoren. Er gilt 30 Minuten und nur einmal.' }),
    field('Benutzername', login), token ? null : field('Einmal-Code', code),
    field('Neues Passwort (mindestens 12 Zeichen)', pw), field('Neues Passwort wiederholen', pw2), err,
    h('button', { class: 'btn p', text: 'Passwort setzen und anmelden' }),
    h('button', { type: 'button', class: 'linkbtn', text: 'Zurück zur Anmeldung', onclick: () => { location.hash = '#/'; loginPage(); } })));
  (token || prefill ? (token ? pw : code) : login).focus();
}

const PROVIDER_NAMES = { Lokal: 'Sprachmodell im eigenen Netz', Claude: 'Claude (Anthropic)', AzureOpenAI: 'Azure OpenAI', OpenAI: 'OpenAI' };
const KEY_HELP = {
  Claude: 'Schlüssel aus der Claude Console Ihrer Firma (platform.claude.com › API Keys). Er beginnt mit sk-ant-.',
  AzureOpenAI: 'Schlüssel Ihrer Azure-OpenAI-Ressource (Azure-Portal › Ressource › Schlüssel und Endpunkt) oder den Ihnen zugeteilten Schlüssel.',
  OpenAI: 'Schlüssel aus dem Firmenkonto bei OpenAI (platform.openai.com › API keys), in der Organisation Ihrer Firma.',
};

/** «Mein Konto» ist ein Reiter der Einstellungen und für alle da. */
async function accountPage() { settingsSection = 'Mein Konto'; await settingsPage(); }
async function accountSection() {
  const cur = h('input', { type: 'password', autocomplete: 'current-password' });
  const nw = h('input', { type: 'password', autocomplete: 'new-password', minlength: '12' });
  const pw = me.canChangePassword && me.demo ? h('section', { class: 'card stack' }, h('h2', { text: 'Passwort ändern' }),
      note('Im Demo-Modus nicht möglich: Ein neues Passwort würde nur in der Demo gelten und beim Beenden verfallen.', 'warn'))
    : me.canChangePassword ? h('form', { class: 'card stack', onsubmit: async ev => { ev.preventDefault();
    try { await api('/api/auth/password', 'POST', { current: cur.value, new: nw.value }); toast('Passwort geändert.'); cur.value = nw.value = ''; } catch (e) { fail(e); } } },
    h('h2', { text: 'Passwort ändern' }), field('Bisheriges Passwort', cur), field('Neues Passwort (mindestens 12 Zeichen)', nw), h('div', null, h('button', { class: 'btn p', text: 'Speichern' }))) : null;
  return h('div', { class: 'stack' }, await tipsCard(), await myKeyCard(), pw);
}

/** Eigener Schlüssel für den Assistenten. Er wird nie angezeigt, auch nicht teilweise. */
async function myKeyCard() {
  let a; try { a = await api('/api/assistant'); } catch { return null; }
  const card = h('div', { class: 'card stack' }, h('h2', { text: 'KI-Assistent' }));
  if (!a.setup) { card.append(h('p', { class: 'muted', text: 'Der Assistent ist noch nicht eingerichtet. Das macht ein Administrator unter Einstellungen › Assistent.' })); return card; }
  if (a.local) { card.append(h('p', { class: 'muted', text: 'Der Assistent nutzt ein Sprachmodell im eigenen Netz. Sie brauchen keinen Schlüssel.' })); return card; }
  const state = { ok: pill('Schlüssel hinterlegt', 'ok'), fehlt: pill('Kein Schlüssel', 'warn'), unlesbar: pill('Schlüssel nicht mehr lesbar, bitte neu hinterlegen', 'bad') }[a.key];
  const key = h('input', { type: 'password', autocomplete: 'off', spellcheck: 'false', placeholder: a.key === 'ok' ? 'Neuen Schlüssel einfügen, um ihn zu ersetzen' : 'Schlüssel einfügen' });
  const msg = h('div');
  card.append(
    h('div', { class: 'row' }, h('span', { text: 'Anbieter: ' + PROVIDER_NAMES[a.provider] + (a.model ? ' · ' + a.model : '') }), state),
    h('p', { text: 'Der Assistent arbeitet mit dem Schlüssel Ihres eigenen Firmenkontos. Private Konten sind nicht erlaubt.' }),
    h('p', { class: 'muted', text: KEY_HELP[a.provider] || '' }),
    h('form', { class: 'stack', onsubmit: async ev => { ev.preventDefault();
      try { await api('/api/assistant/my-key', 'PUT', { key: key.value }); key.value = ''; assistantOn = null; toast('Schlüssel gespeichert.'); accountPage(); } catch (e) { fail(e); } } },
      field('API-Schlüssel', key),
      h('div', { class: 'row' }, h('button', { class: 'btn p', text: 'Speichern' }),
        a.key === 'ok' ? h('button', { type: 'button', class: 'btn s', text: 'Verbindung testen', onclick: async () => {
          msg.replaceChildren(note('Teste …', 'ok'));
          try { await api('/api/assistant/test', 'POST'); msg.replaceChildren(note('Verbindung klappt.', 'ok')); } catch (e) { msg.replaceChildren(note(e.message, 'bad')); } } }) : null,
        a.key !== 'fehlt' ? h('button', { type: 'button', class: 'btn s', text: 'Schlüssel löschen', onclick: async () => {
          try { await api('/api/assistant/my-key', 'DELETE'); assistantOn = null; toast('Schlüssel gelöscht.'); accountPage(); } catch (e) { fail(e); } } }) : null)),
    msg,
    h('p', { class: 'muted', text: 'Ihr Schlüssel wird verschlüsselt gespeichert und an Ihr Konto gebunden. Niemand sonst kann ihn sehen oder benutzen, auch Administratoren nicht. Jede Nutzung steht mit Ihrem Namen im Audit-Trail, ohne Inhalt. Die Texte des Eintrags gehen dabei an den Anbieter.' }));
  return card;
}

// ---------- Übersicht ----------
let overviewFilter = 'Alle';
async function overview() {
  const rels = await api('/api/releases');
  const filters = simple() ? ['Alle', 'Entwurf', 'Veröffentlicht'] : ['Alle', 'Entwurf', 'In Prüfung', 'Freigegeben'];
  if (!filters.includes(overviewFilter)) overviewFilter = 'Alle';
    // Löschen direkt in der Liste: nur nie versiegelte Entwürfe; der Server prüft Rolle und Status erneut.
  const delCell = (r) => {
    if (!r.deletable && r.status !== 'Freigegeben' && !r.archived && can('Administrator'))
      return [h('a', { class: 'btn s', href: '#/release/' + r.id, title: 'Hat eine versiegelte Fassung. Löschen geht nur im Vier-Augen-Prinzip im Cockpit («Versiegeltes Release löschen …»).', 'aria-label': 'Versiegeltes Release ' + r.name + ' im Cockpit löschen' }, svg(ICONS.trash)), null];
    if (!r.deletable) { const why = r.status === 'Freigegeben' ? 'Freigegeben: bleibt als Nachweis erhalten. Archivieren im Cockpit.' : 'Hat eine versiegelte Fassung: bleibt als Nachweis erhalten. Löschen nur durch Administrierende im Cockpit, im Vier-Augen-Prinzip.'; return [h('span', { class: 'muted', title: why, 'aria-label': why }, svg(ICONS.lock)), null]; }
    if (!can('Autor') && !can('Administrator')) return [null, null];
    const name = h('input', { 'aria-label': 'Name des Release zur Bestätigung', placeholder: r.name, autocomplete: 'off' });
    const form = h('form', { class: 'stack', onsubmit: async ev => { ev.preventDefault();
      try { await api('/api/releases/' + r.id, 'DELETE', { confirm: name.value });
        if (currentRelease === Number(r.id)) { currentRelease = null; currentReleaseInfo = null; localStorage.removeItem('rm-release'); }
        toast('Release «' + r.name + '» gelöscht. Der Audit-Trail behält den Eintrag.'); rels.splice(rels.indexOf(r), 1); draw(); } catch (e) { fail(e); } } },
      note('«' + r.name + '» endgültig löschen? Entfernt den Entwurf mit allen Einträgen, Kommentaren und Empfängern. Das lässt sich nicht rückgängig machen; im Audit-Trail bleibt vermerkt, wer wann gelöscht hat.', 'warn'),
      field('Zur Bestätigung den Namen eingeben: ' + r.name, name),
      h('div', { class: 'row' }, h('button', { class: 'btn danger', text: 'Endgültig löschen' }), h('button', { type: 'button', class: 'btn', text: 'Abbrechen', onclick: () => { draw(); } })));
    const btn = h('button', { type: 'button', class: 'btn s', title: 'Entwurf löschen', 'aria-label': 'Entwurf ' + r.name + ' löschen', onclick: () => { row.hidden = !row.hidden; if (!row.hidden) name.focus(); } }, svg(ICONS.trash));
    const row = h('tr', { hidden: true }, h('td', { colspan: '10' }, form));
    return [btn, row];
  };
  const body = h('tbody');
  const completeCell = (r) => {
    if (!r.entries) return h('span', { class: 'muted', text: 'noch leer' });
    const pct = Math.round((r.entries - r.gaps) / r.entries * 100);
    return h('div', { class: 'row tight nowrap', title: (r.entries - r.gaps) + ' von ' + r.entries + ' Einträgen vollständig' },
      h('span', { class: 'bar' }, h('span', { class: 'fill' + (r.gaps ? '' : ' full'), style: 'width:' + pct + '%' })),
      h('span', { class: 'muted tnum', text: r.gaps ? r.gaps + ' offen' : 'vollständig' }));
  };
  const shortPdf = (r) => { const a = pdfLink(r, 'btn s'); a.textContent = '⤓ PDF'; return a; };
  const draw = () => {
    body.replaceChildren(...rels.filter(r => overviewFilter === 'Alle' || relStatus(r.status) === overviewFilter).flatMap(r => { const [dBtn, dRow] = delCell(r); return [h('tr', null,
      h('td', null, h('a', { class: 'relname', href: '#/release/' + r.id, text: r.name }), h('div', { class: 'muted', text: 'Version ' + r.version })), h('td', { text: r.customer }),
      h('td', null, pill(relStatus(r.status), 's-' + (r.status || '').split(' ').pop())), h('td', null, r.entries ? riskPill(r.risk) : '–'),
      h('td', null, completeCell(r)), h('td', { class: 'tnum nowrap', text: dateCh(r.planned) }),
      h('td', { class: 'acts' }, h('div', { class: 'row tight nowrap' }, shortPdf(r), dBtn))), dRow].filter(Boolean); }));
    if (!body.children.length) body.append(h('tr', null, h('td', { colspan: '10', class: 'muted', text: rels.length ? 'Keine Releases mit diesem Status.' : 'Noch keine Releases. Legen Sie unten das erste an.' })));
    chips.replaceChildren(...filters.map(f => h('button', { type: 'button', class: 'chip' + (f === overviewFilter ? ' on' : ''), text: f, 'aria-pressed': String(f === overviewFilter), onclick: () => { overviewFilter = f; draw(); } })));
  };
  const chips = h('div', { class: 'chips' });
  // Applikationen des gewählten Kunden: «Immer dabei» sind vorangehakt, abwählen gilt nur für dieses Release.
  let custApps = [];
  const appBox = h('div', { class: 'stack tight', hidden: true });
  const drawApps = () => {
    appBox.hidden = !custApps.length;
    const row = a => h('label', { class: 'checkline' }, h('input', { type: 'checkbox', name: 'app', value: String(a.id), checked: a.recurring }),
      a.name, a.version ? h('span', { class: 'muted', text: ' ' + a.version }) : null, a.recurring ? pill('Immer dabei') : null);
    const fixed = custApps.filter(a => a.recurring), other = custApps.filter(a => !a.recurring);
    appBox.replaceChildren(h('div', { class: 'kicker', text: fixed.length ? 'Kommt automatisch dazu (immer dabei bei diesem Kunden)' : 'Applikationen dieses Kunden' }),
      ...fixed.map(row),
      fixed.length && other.length ? h('details', null, h('summary', { text: 'Weitere ' + other.length + ' Applikationen dieses Kunden dazunehmen' }), h('div', { class: 'stack tight' }, ...other.map(row))) : null,
      !fixed.length ? h('div', { class: 'stack tight' }, ...other.map(row)) : null);
  };
  const loadApps = () => {
    const c = (form.elements.customer.value || '').trim().toLowerCase();
    custApps = c ? allApps.filter(a => a.customer.toLowerCase() === c && a.status === 'Aktiv') : [];
    drawApps();
  };
  let allApps = [];
  const relWhy = h('span', { class: 'help', text: 'Zuerst den Kunden eintragen: dann zählen auch seine anderen Releases.' });
  const form = can('Autor') ? h('form', { class: 'stack', onsubmit: async ev => { ev.preventDefault(); const f = new FormData(ev.target);
    try { const body = { name: f.get('name'), customer: f.get('customer'), planned: f.get('planned') };
      if (custApps.length) body.appIds = f.getAll('app').map(Number);
      const r = await api('/api/releases', 'POST', body); location.hash = (simple() ? '#/board/' : '#/release/') + r.id; } catch (e) { fail(e); } } },
    h('div', { class: 'row end' },
      h('div', { class: 'grow' }, field('Neues Release', h('input', { name: 'name', placeholder: 'z. B. Kernbankenplattform 2027.01', required: true }))),
      h('div', { class: 'grow' }, field('Kunde', customerPicker({ name: 'customer', oninput: loadApps, onchange: loadApps }))),
      field('Einführung', h('input', { name: 'planned', type: 'date' })), h('button', { class: 'btn p', text: 'Release anlegen' })),
    h('div', { class: 'row wrap' }, h('button', { type: 'button', class: 'btn s', text: 'Name und Datum vorschlagen', onclick: async () => {
      try { const p = await api('/api/releases/prefill?customer=' + encodeURIComponent(form.elements.customer.value || ''));
        if (!form.elements.name.value.trim()) form.elements.name.value = p.name;
        if (p.planned) form.elements.planned.value = p.planned;
        relWhy.textContent = 'Vorschlag nach Regeln: ' + p.why + ' Sie können alles ändern.'; } catch (e) { fail(e); } } }),
      relWhy),
    appBox) : null;
  if (form) api('/api/apps').then(l => { allApps = l; loadApps(); }).catch(() => {});
  const newBox = form ? h('section', { class: 'card stack', 'aria-label': 'Neues Release anlegen', hidden: !!rels.length }, h('h2', { class: 'mt0', text: 'Neues Release anlegen' }), form) : null;
  const newBtn = form ? h('button', { type: 'button', class: 'btn s', text: 'Neues Release', 'aria-expanded': String(!rels.length), onclick: () => {
    newBox.hidden = !newBox.hidden; newBtn.setAttribute('aria-expanded', String(!newBox.hidden)); if (!newBox.hidden) form.elements.name.focus(); } }) : null;
  const [tasks, brief, steps] = await Promise.all([api('/api/me/tasks').catch(() => []), canWork() ? api('/api/me/briefing').catch(() => null) : null,
    can('Administrator') ? api('/api/first-steps').catch(() => null) : null]);
  setPage(head(new Date().toLocaleDateString('de-CH', { weekday: 'long', day: 'numeric', month: 'long' }),
      'Guten Tag, ' + (me.display || '').replace(/\.$/, '') + '. ' + (tasks.length ? (tasks.length === 1 ? '1 Sache wartet' : tasks.length + ' Dinge warten') + ' auf Sie.' : 'Nichts wartet auf Sie.'),
      tasks.length ? 'Ein Klick öffnet die Stelle, an der es weitergeht.' : 'Alles erledigt. Unten finden Sie alle Releases.', can('Autor') ? link('#/import', 'Dateien einspielen') : null),
    firstStepsCard(steps),
    briefingCard(brief),
    myDay(tasks, rels),
    newBox,
    h('div', { class: 'card stack' }, h('div', { class: 'row wrap' }, h('h2', { class: 'grow mt0', text: 'Releases' }), chips, newBtn),
      h('div', { class: 'scroll' }, h('table', { class: 'rellist' }, h('thead', null, h('tr', null, ...['Release', 'Kunde', 'Status', 'Risiko', 'Vollständig', 'Einführung'].map(t => h('th', { text: t })), h('th', { class: 'acts', text: 'PDF' }))), body))));
  draw();
}

/** «Erste Schritte» für Administratoren einer neuen Installation; verschwindet, wenn alles erledigt oder ausgeblendet ist. */
function firstStepsCard(d) {
  if (!d || d.hidden || d.steps.every(x => x.done)) return null;
  const done = d.steps.filter(x => x.done).length;
  const card = h('section', { class: 'card stack', 'aria-label': 'Erste Schritte' },
    h('div', { class: 'row wrap' }, h('h2', { class: 'grow mt0', text: 'Erste Schritte' }), h('span', { class: 'muted tnum', text: done + ' von ' + d.steps.length + ' erledigt' }),
      h('button', { type: 'button', class: 'btn s', text: 'Ausblenden', onclick: async () => {
        try { await api('/api/first-steps/hide', 'POST'); card.remove(); toast('Ausgeblendet. Die Einstellungen bleiben jederzeit erreichbar.'); } catch (e) { fail(e); } } })),
    h('ol', { class: 'daylist' }, ...d.steps.map(x => h('li', { class: 'dayrow' + (x.done ? ' muted' : '') },
      h('span', { class: 'when' }, pill(x.done ? 'erledigt' : 'offen', x.done ? 's-Freigegeben' : '')),
      h('div', { class: 'grow' }, h('strong', { text: x.title }), h('div', { class: 'muted', text: x.why })),
      x.done ? null : h('a', { class: 'btn s', href: x.href, text: 'Öffnen', onclick: () => { if (x.section) settingsSection = x.section; } })))));
  return card;
}

/** «Mein Tag»: Aufgaben nach Art gebündelt, je eine Kachel mit einem Knopf zur ersten Stelle. Darunter alle Aufgaben als Liste. */
const TASK_KINDS = {
  bestaetigen: ['Vorschläge bestätigen', 'Bestätigen'],
  pruefen: ['Einträge prüfen', 'Prüfung starten'], ergaenzen: ['Angaben ergänzen', 'Ergänzen'], einreichen: ['Zur Prüfung geben', 'Öffnen'],
  go: ['Go erteilen', 'Zum Cockpit'], verteilen: ['Verteilen', 'Jetzt verteilen'], nachbetrachtung: ['Nachbetrachtung', 'Ausfüllen'],
  veroeffentlichen: ['Veröffentlichen', 'Zum Release'], sollist: ['Soll/Ist prüfen', 'Vergleichen'],
};
function myDay(tasks, rels) {
  if (!tasks.length) return null;
  const planned = new Map((rels || []).map(r => [r.id, r.planned]));
  const today = new Date(new Date().toDateString());
  const daysTo = (rid) => { const p = planned.get(rid); return p ? Math.round((new Date(p + 'T00:00:00') - today) / 86400000) : null; };
  const WHEN = (d) => d === null ? ['Ohne Datum', ''] : d < 0 ? ['Fällig', 'bad'] : d === 0 ? ['Heute', 'bad'] : d === 1 ? ['Morgen', 'warn'] : d <= 7 ? ['Diese Woche', 's-Freigegeben'] : ['Später', ''];
  // Eine Zeile pro Release und Aufgabenart, sortiert nach Einführungsdatum; der Knopf öffnet die erste Stelle.
  const groups = [];
  for (const t of tasks) { let g = groups.find(x => x.rid === t.releaseId && x.kind === t.kind); if (!g) groups.push(g = { rid: t.releaseId, kind: t.kind, list: [], d: daysTo(t.releaseId) }); g.list.push(t); }
  groups.sort((a, b) => (a.d === null) - (b.d === null) || (a.d ?? 0) - (b.d ?? 0) || Object.keys(TASK_KINDS).indexOf(a.kind) - Object.keys(TASK_KINDS).indexOf(b.kind));
  const row = (g) => { const f = g.list[0], [w, cls] = WHEN(g.d), k = TASK_KINDS[g.kind] || [g.kind, 'Öffnen'];
    return h('li', { class: 'dayrow' }, h('span', { class: 'when' }, pill(w, cls)),
      h('div', { class: 'grow' }, h('strong', { text: k[0] + (g.list.length > 1 ? ' (' + g.list.length + ')' : '') }),
        h('div', { class: 'muted', text: f.release + (f.entryId ? ': ' + f.title + (g.list.length > 1 ? ' und weitere' : '') : '') })),
      h('a', { class: 'btn s', href: f.href, text: k[1] })); };
  const top = groups.slice(0, 6), rest = groups.slice(6);
  return h('section', { class: 'card stack', 'aria-label': 'Meine Aufgaben' },
    h('ul', { class: 'daylist' }, ...top.map(row)),
    rest.length ? h('details', null, h('summary', { text: 'Weitere ' + rest.length + ' Aufgaben' }), h('ul', { class: 'daylist' }, ...rest.map(row))) : null);
}

// ---------- Board mit Detail-Panel ----------
let boardAudience = 'alle', boardOnlyChanged = false;
let assistantOn = null, assistantInfo = null;
async function board(rid, openId) {
  if (simple()) return simpleRelease(rid, openId);
  const data = await api('/api/releases/' + rid);
  if (assistantOn === null) { try { assistantInfo = await api('/api/assistant'); assistantOn = assistantInfo.configured; } catch { assistantOn = false; } }
  const r = data.release, entries = data.entries;
  let changed = new Set();
  if (boardOnlyChanged) { try { const d = await api('/api/releases/' + rid + '/diff?base=sealed');
    changed = new Set(d.rows.filter(x => x.kind !== 'Unverändert').map(x => (x.reference || '') + '|' + x.title)); } catch { /* still */ } }
  const high = entries.filter(e => e.risk === 'Hoch').length, complete = entries.filter(e => !e.gaps.length).length;
  const pres = h('div', { class: 'row muted', role: 'status' });
  const move = async (e, status) => {
    try { await api('/api/entries/' + e.id + '/move', 'POST', { status }); board(rid, openId); }
    catch (x) {
      if (x.status === 403 && data.authorRule === 'Mit Begründung' && status === 'Freigegeben') {
        const reason = await uiAsk('Selbst freigeben', 'Begründung (steht im Audit-Trail)', { text: 'Sie haben an diesem Eintrag mitgeschrieben. Warum geben Sie trotzdem selbst frei?', min: 10, multiline: true, ok: 'Freigeben' });
        if (!reason) return;
        try { await api('/api/entries/' + e.id + '/move', 'POST', { status, reason }); board(rid, openId); } catch (y) { fail(y); }
      } else fail(x);
    }
  };
  const inAudience = (e) => boardAudience === 'alle' || (boardAudience === 'mgmt' ? (e.risk === 'Mittel' || e.risk === 'Hoch' || e.category === 'Breaking Change') : true);
  const card = (e) => {
    const i = STATUSES.indexOf(e.status);
    const dim = !inAudience(e) || (boardOnlyChanged && !changed.has((e.reference || '') + '|' + e.title));
    return h('article', { class: 'kcard' + (e.id === openId ? ' sel' : '') + (dim ? ' dim' : '') },
      h('div', { class: 'row' }, catPill(e.category), e.reference ? h('span', { class: 'muted', text: 'Ticket ' + e.reference }) : null),
      h('a', { class: 't', href: '#/board/' + rid + '/' + e.id, text: e.title || '(ohne Titel)' }),
      h('div', { class: 'meta' }, h('span', { class: 'row' }, h('span', { class: 'dot d-' + e.risk, 'aria-hidden': 'true' }), 'Risiko ' + e.risk),
        h('span', { class: 'bar', title: 'Vollständig ' + (4 - e.gaps.length) + ' von 4' }, h('span', { style: null, class: 'fill w' + (4 - e.gaps.length) })),
        h('span', { text: (4 - e.gaps.length) + '/4' }), e.comments ? h('span', { text: e.comments + ' Kommentare' }) : null),
      e.gaps.length ? h('div', { class: 'missrow', 'aria-label': 'Fehlt' }, ...e.gaps.map(g => h('span', { class: 'pill miss', text: g }))) : null,
      e.lockedBy ? h('div', { class: 'busy muted' }, h('span', { class: 'busydot', 'aria-hidden': 'true' }), e.lockedBy + ' bearbeitet gerade') : null,
      cardActions(e, i));
  };
  // Pro Karte ein Knopf für den nächsten Schritt; Bearbeiten, Zurück und Entfernen liegen im Menü ⋯.
  const cardActions = (e, i) => {
    const title = e.title || '(ohne Titel)';
    const reviewer = can('Prüfer') || can('Freigeber');
    let mainBtn = null, info = null;
    if (e.gaps.length && i < 2) mainBtn = can('Autor') ? h('a', { class: 'btn s p', href: '#/eintrag/' + e.id, text: 'Ergänzen', 'aria-label': 'Fehlende Angaben bei «' + title + '» ergänzen' })
      : (info = i === 1 ? 'Erst vollständig, dann freigeben' : 'Noch unvollständig');
    else if (i === 0) mainBtn = can('Autor') ? h('button', { type: 'button', class: 'btn s p', text: 'Zur Prüfung', onclick: () => move(e, STATUSES[1]) }) : (info = 'Entwurf');
    else if (i === 1) mainBtn = reviewer ? h('button', { type: 'button', class: 'btn s p', text: 'Freigeben', onclick: () => move(e, STATUSES[2]) }) : (info = 'Wartet auf Prüfung');
    else info = 'Freigegeben';
    if (typeof mainBtn === 'string') mainBtn = null;
    return h('div', { class: 'row cardacts' },
      mainBtn, info ? h('span', { class: 'muted', text: info }) : null, h('span', { class: 'grow' }),
      moreMenu('Weitere Aktionen für «' + title + '»',
        can('Autor') ? h('a', { class: 'btn', href: '#/eintrag/' + e.id, text: 'Bearbeiten' }) : null,
        i > 0 ? h('button', { type: 'button', class: 'btn', text: i === 2 ? 'Zurück in Prüfung' : 'Zurück in Entwurf', onclick: () => move(e, STATUSES[i - 1]) }) : null,
        can('Autor') ? h('button', { type: 'button', class: 'btn danger', text: 'Entfernen …', onclick: () => remove(e) }) : null));
  };
  // Entfernen direkt auf der Karte: gleiche Rechte, Rückfrage und Audit wie auf der Eintragsseite.
  const remove = async (e) => {
    if (!await uiConfirm('Eintrag entfernen', 'Eintrag «' + (e.title || '(ohne Titel)') + '» wirklich entfernen? Das steht danach im Audit-Trail.'
      + (e.reference ? ' Das Ticket ' + e.reference + ' selbst bleibt unverändert.' : '')
      + (e.status === 'Freigegeben' ? ' Das Release braucht danach eine neue Freigabe.' : ''), { ok: 'Entfernen', danger: true })) return;
    try { await api('/api/entries/' + e.id, 'DELETE'); toast('Eintrag entfernt.');
      if (e.id === openId) location.hash = '#/board/' + rid; else board(rid, openId); } catch (x) { fail(x); }
  };
  const add = () => addEntry(rid);
  const chips = h('div', { class: 'chips', role: 'group', 'aria-label': 'Ansicht für' }, h('span', { class: 'muted', text: 'Ansicht für' }),
    ...[['alle', 'Alle'], ['it', 'IT-Betrieb'], ['fach', 'Fachbereich'], ['mgmt', 'Management']].map(([k, t]) =>
      h('button', { type: 'button', class: 'chip' + (k === boardAudience ? ' on' : ''), 'aria-pressed': String(k === boardAudience), text: t, onclick: () => { boardAudience = k; board(rid, openId); } })),
    h('button', { type: 'button', class: 'chip' + (boardOnlyChanged ? ' on' : ''), 'aria-pressed': String(boardOnlyChanged), text: 'Nur Änderungen seit Freigabe',
      onclick: () => { boardOnlyChanged = !boardOnlyChanged; board(rid, openId); } }));
  const open = entries.find(e => e.id === openId);
  setPage(head(r.customer + ' · ' + r.version + ' · ' + r.status, r.name, 'Karte anklicken öffnet die Details rechts. Ampel, Vollständigkeit und Kommentare stehen auf jeder Karte.',
      link('#/diff/' + rid, 'Änderungen'), can('Autor') ? h('button', { type: 'button', class: 'btn', text: 'Eintrag hinzufügen', onclick: add }) : null),
    h('div', { class: 'card row' }, h('span', { class: 'kicker', text: 'Release-Risiko' }), riskPill(data.risk),
      h('span', { text: high + ' Einträge mit hohem Risiko, ' + entries.length + ' insgesamt' }), h('span', { class: 'grow' }),
      h('span', { text: complete + ' von ' + entries.length + ' Einträgen vollständig' })),
    h('div', { class: 'row' }, chips, h('span', { class: 'grow' }), pres),
    h('div', { class: 'boardwrap' + (open ? ' withpanel' : '') },
      h('div', { class: 'board' }, ...STATUSES.map(s => { const list = entries.filter(e => e.status === s);
        return h('section', { class: 'col', 'aria-label': s }, h('div', { class: 'row' }, h('h2', { class: 'grow', text: s }), pill(String(list.length))), ...list.map(card)); })),
      open ? entryPanel(open, rid) : null),
    h('p', { class: 'muted', text: 'Ein Eintrag mit Lücken kann nicht freigegeben werden. Wer an einem Eintrag mitgeschrieben hat, kann ihn nicht selbst freigeben. Jede Verschiebung steht im Audit-Trail.' }));
  pollPresence('Board ' + r.name, pres);
  addFlow(rid, data);
}


// ---------- Einfacher Modus: ein Release auf einer Seite ----------
/** Einträge erfassen und als PDF veröffentlichen. Ersetzt im einfachen Modus Cockpit und Board. */
let simpleTab = 'eintraege';
async function simpleRelease(rid, openId) {
  const data = await api('/api/releases/' + rid);
  const r = data.release, entries = data.entries;
  const published = r.status === 'Freigegeben';
  const last = data.seals.length ? data.seals[data.seals.length - 1] : null;
  const gapsOf = (e) => [!(e.title || '').trim() ? 'Titel' : null, !(e.description || '').trim() ? 'Beschreibung' : null].filter(Boolean);
  const open = entries.filter(e => gapsOf(e).length);
  const add = async () => { const title = await uiAsk('Neuer Eintrag', 'Titel', { ok: 'Anlegen', max: 300 }); if (!title) return; try { const x = await api('/api/releases/' + rid + '/entries', 'POST', { category: 'Neu', title }); location.hash = '#/eintrag/' + x.id; } catch (e) { fail(e); } };
  const publish = async () => {
    try { const s = await api('/api/releases/' + rid + '/publish', 'POST'); toast('Veröffentlicht als ' + s.version + '. Das PDF liegt im Archiv.'); simpleRelease(rid, openId); }
    catch (e) { fail(e); }
  };
  const del = async () => {
    const name = await uiAsk('Entwurf löschen', 'Name des Release', { text: 'Löscht den Entwurf mit allen Einträgen. Zur Bestätigung den Namen eingeben: ' + r.name, match: r.name, ok: 'Löschen', danger: true });
    if (name === null) return;
    try { await api('/api/releases/' + rid, 'DELETE', { confirm: name });
      if (currentRelease === Number(rid)) { currentRelease = null; currentReleaseInfo = null; localStorage.removeItem('rm-release'); }
      toast('Release «' + r.name + '» gelöscht. Der Audit-Trail behält den Eintrag.'); location.hash = '#/'; } catch (e) { fail(e); }
  };
  const next = 'v' + (data.seals.length + 1) + '.0';
  const why = !can('Autor') ? 'Veröffentlichen dürfen Personen mit der Rolle Autor.'
    : !entries.length ? 'Noch keine Einträge.'
    : open.length ? open.length + (open.length === 1 ? ' Eintrag braucht' : ' Einträge brauchen') + ' noch Titel und Beschreibung.' : '';
  const pubCard = published && last
    ? h('section', { class: 'card stack', 'aria-label': 'Veröffentlichung' },
        h('div', { class: 'msg ok', role: 'status' }, h('strong', { text: 'Veröffentlicht als ' + last.version + '. ' }), 'Von ' + last.approvedBy + ' am ' + dt(last.ts) + ' · Prüfwert ' + last.hash.slice(0, 8) + '…'),
        h('div', { class: 'row' }, h('a', { class: 'btn p', href: '/api/archive/' + last.id + '/pdf', text: 'PDF herunterladen' }), link('#/archiv', 'Im Archiv ansehen'),
          h('span', { class: 'muted grow', text: 'Kommt danach ein Eintrag dazu, geht das Release zurück auf Entwurf. Die nächste Veröffentlichung wird ' + next + '.' })))
    : h('section', { class: 'card stack', 'aria-label': 'Veröffentlichen' },
        h('h2', { text: 'Veröffentlichen' }),
        h('p', { text: last ? 'Geändert seit ' + last.version + '. Neu veröffentlichen erzeugt ' + next + '.'
          : entries.length + (entries.length === 1 ? ' Eintrag.' : ' Einträge.') + (why ? '' : ' Bereit zum Veröffentlichen.') }),
        h('div', { class: 'row' }, h('button', { type: 'button', class: 'btn p', text: 'Als PDF veröffentlichen', disabled: !!why, onclick: publish }),
          h('span', { class: 'muted grow', text: why || 'Erzeugt eine versiegelte Fassung im Archiv. Keine Prüfung, kein Go/No-Go.' }),
          !data.seals.length && can('Autor') ? h('button', { type: 'button', class: 'btn s', text: 'Entwurf löschen …', onclick: del }) : null));
  const card = (e) => h('article', { class: 'kcard' + (e.id === openId ? ' sel' : '') },
    h('div', { class: 'row' }, catPill(e.category), e.reference ? h('span', { class: 'muted', text: e.reference }) : null),
    h('a', { class: 't', href: '#/board/' + rid + '/' + e.id, text: e.title || '(ohne Titel)' }),
    e.description ? h('p', { class: 'muted', text: e.description.length > 220 ? e.description.slice(0, 220) + ' …' : e.description }) : null,
    gapsOf(e).length ? h('div', { class: 'gap', text: 'Fehlt: ' + gapsOf(e).join(', ') }) : null,
    e.lockedBy ? h('div', { class: 'lockinfo', text: e.lockedBy + ' bearbeitet diesen Eintrag gerade.' }) : null);
  const sel = entries.find(e => e.id === openId);
  if (sel) simpleTab = 'eintraege';
  const TABS = [['eintraege', 'Einträge (' + entries.length + ')'], ['changes', 'Changes'], ['incidents', 'Incidents und Problems'], ['apps', 'Applikationen']];
  const tabBar = h('div', { class: 'tabs', role: 'tablist', 'aria-label': 'Inhalt des Release' }, ...TABS.map(([k, t]) =>
      h('button', { type: 'button', role: 'tab', 'aria-selected': String(k === simpleTab), class: k === simpleTab ? 'on' : '', text: t, onclick: () => { simpleTab = k; simpleRelease(rid); } })),
    h('a', { class: 'tab', href: '#/notes/' + rid, text: 'Release Notes' }));
  const entriesView = h('div', { class: 'boardwrap' + (sel ? ' withpanel' : '') },
    h('section', { class: 'stack', 'aria-label': 'Einträge' },
      can('Autor') ? h('div', { class: 'row' }, h('span', { class: 'grow' }), link('#/import', 'Importieren'), h('button', { type: 'button', class: 'btn s', text: '+ Eintrag', onclick: add })) : null,
      ...(entries.length ? entries.map(card) : [h('p', { class: 'muted', text: 'Noch keine Einträge. Fügen Sie den ersten hinzu oder importieren Sie eine Word-, Excel- oder PDF-Datei.' })])),
    sel ? entryPanel(sel, rid) : null);
  const view = simpleTab === 'changes' ? heatCard(rid, 'changes', [])
    : simpleTab === 'incidents' ? h('div', { class: 'stack' }, heatCard(rid, 'incidents', []), heatCard(rid, 'problems', []))
    : simpleTab === 'apps' ? releaseAppsCard(rid) : entriesView;
  setPage(head((r.customer || 'Ohne Kunde') + (r.planned ? ' · Einführung ' + dateCh(r.planned) : ''), r.name, 'Einträge, Tickets und Applikationen sammeln und als PDF veröffentlichen.'),
    h('ol', { class: 'phases', 'aria-label': 'Ablauf des Release' }, ...['Entwurf', 'Veröffentlicht'].map((s, i) => {
      const now = published ? 1 : 0;
      return h('li', { class: i < now ? 'done' : i === now ? 'now' : '', 'aria-current': i === now ? 'step' : null }, h('span', { class: 'n', text: String(i + 1).padStart(2, '0') }), s);
    })),
    h('div', { class: 'simplewrap' }, h('section', { class: 'card stack simplemain' }, tabBar, view), h('div', { class: 'simpleside' }, pubCard)));
}

let panelTab = 'texte', panelAudience = 'fach';
function entryPanel(e, rid) {
  const body = h('div', { class: 'stack' });
  const tabs = simple() ? [['ueberblick', 'Überblick'], ['kommentare', 'Kommentare']] : [['texte', 'Texte je Zielgruppe'], ['ueberblick', 'Überblick'], ['kommentare', 'Kommentare']];
  if (!tabs.some(t => t[0] === panelTab)) panelTab = tabs[0][0];
  const tabBar = h('div', { class: 'tabs', role: 'tablist' });
  const drawTabs = () => tabBar.replaceChildren(...tabs.map(([k, t]) => h('button', { type: 'button', role: 'tab', 'aria-selected': String(k === panelTab), class: 'tab' + (k === panelTab ? ' on' : ''), text: t,
    onclick: () => { panelTab = k; drawTabs(); draw(); } })));
  const draw = async () => {
    if (panelTab === 'ueberblick') {
      body.replaceChildren(simple() ? null : h('dl', { class: 'facts' },
        ...[['Status', e.status], ['Risiko', e.risk], ['Vollständig', (4 - e.gaps.length) + ' von 4' + (e.gaps.length ? ' · fehlt: ' + e.gaps.join(', ') : '')],
          ['Verantwortlich', e.owner || '–'], ['Betroffene Systeme', e.impact || '–'], ['Testnachweis', e.testEvidence || '–'], ['Rollback', e.rollback || '–']]
          .flatMap(([k, v]) => [h('dt', { text: k }), h('dd', { text: v })])),
        h('p', { text: e.description || '(keine Beschreibung)' }), h('div', null, link('#/eintrag/' + e.id, simple() ? 'Bearbeiten' : 'Ganz bearbeiten')));
    } else if (panelTab === 'kommentare') {
      const list = await api('/api/entries/' + e.id + '/comments');
      const draft = h('textarea', { rows: '2', placeholder: '@Benutzername erwähnt eine Person', 'aria-label': 'Neuer Kommentar' });
      body.replaceChildren(...(list.length ? list.map(c => h('div', { class: 'comment' }, h('span', { class: 'av', 'aria-hidden': 'true', text: initials(c.display) }),
        h('div', { class: 'grow' }, h('div', { class: 'muted' }, h('strong', { text: c.display }), ' · ' + dt(c.ts)), h('p', null, ...mentions(c.text))))) : [h('p', { class: 'muted', text: 'Noch keine Kommentare.' })]),
        h('form', { class: 'stack', onsubmit: async ev => { ev.preventDefault(); if (!draft.value.trim()) return;
          try { await api('/api/entries/' + e.id + '/comments', 'POST', { text: draft.value }); draw(); } catch (x) { fail(x); } } }, draft, h('div', null, h('button', { class: 'btn s', text: 'Kommentar speichern' }))));
    } else {
      const key = panelAudience === 'fach' ? 'textBusiness' : panelAudience === 'mgmt' ? 'textMgmt' : 'textTech';
      const ta = h('textarea', { rows: '5', value: e[key] || '', disabled: !can('Autor'), 'aria-label': 'Text' });
      const sug = h('div');
      const save = async (value) => {
        const full = await api('/api/entries/' + e.id);
        const bodyIn = Object.fromEntries(['category', 'title', 'description', 'textBusiness', 'textTech', 'textMgmt', 'impact', 'reference', 'owner', 'testEvidence', 'impactLevel', 'downtime', 'rollback'].map(k => [k, full[k] || '']));
        bodyIn[key] = value; bodyIn.rev = full.rev;
        try { const r = await api('/api/entries/' + e.id, 'PUT', bodyIn); e[key] = value; toast(savedText(e, r)); } catch (x) { fail(x); }
      };
      const ask = async () => {
        sug.replaceChildren(note('Der Assistent formuliert …', 'ok'));
        try {
          const r = await api('/api/entries/' + e.id + '/suggest', 'POST', { audience: panelAudience });
          sug.replaceChildren(h('div', { class: 'suggest stack' }, h('div', { class: 'kicker', text: 'Vorschlag des Assistenten' }), h('p', { text: r.text }),
            h('div', { class: 'row' }, h('button', { type: 'button', class: 'btn s p', text: 'Übernehmen', onclick: async () => { ta.value = r.text; await save(r.text); sug.replaceChildren(); } }),
              h('button', { type: 'button', class: 'btn s', text: 'Verwerfen', onclick: () => sug.replaceChildren() }))));
        } catch (x) { sug.replaceChildren(note(x.message, x.status === 503 ? 'warn' : 'bad')); }
      };
      body.replaceChildren(
        h('div', { class: 'chips' }, ...[['it', 'IT-Betrieb'], ['fach', 'Fachbereich'], ['mgmt', 'Management']].map(([k, t]) =>
          h('button', { type: 'button', class: 'chip' + (k === panelAudience ? ' on' : ''), 'aria-pressed': String(k === panelAudience), text: t, onclick: () => { panelAudience = k; draw(); } }))),
        panelAudience === 'it' ? h('p', { class: 'muted', text: 'Technische Details für die IT. Die Beschreibung bearbeiten Sie unter «Ganz bearbeiten».' }) : null,
        ta, sug,
        can('Autor') ? h('div', { class: 'row' }, h('button', { type: 'button', class: 'btn s p', text: 'Speichern', onclick: () => save(ta.value) }),
          panelAudience !== 'it' && assistantOn ? h('button', { type: 'button', class: 'btn s', onclick: ask }, '✦ Aus IT-Text formulieren') : null,
          panelAudience !== 'it' && assistantOn ? h('span', { class: 'muted', text: assistantInfo.local ? 'Sprachmodell im eigenen Netz, nichts verlässt das Haus.' : 'Mit Ihrem Firmenkonto bei ' + PROVIDER_NAMES[assistantInfo.provider] + '. Die Texte dieses Eintrags gehen an den Anbieter.' }) : null,
          panelAudience !== 'it' && !assistantOn && assistantInfo && assistantInfo.setup && assistantInfo.key !== 'ok' && !assistantInfo.local
            ? h('a', { class: 'muted', href: '#/konto', text: 'Assistent nutzen: eigenen Schlüssel unter «Mein Konto» hinterlegen' }) : null) : null);
    }
  };
  drawTabs(); draw();
  return h('aside', { class: 'panel card stack', 'aria-label': 'Details' },
    h('div', { class: 'row' }, h('div', { class: 'grow' }, h('div', { class: 'muted', text: simple() ? e.category + (e.reference ? ' · ' + e.reference : '') : (e.reference ? 'Ticket ' + e.reference + ' · ' : '') + e.status }), h('h2', { text: e.title || '(ohne Titel)' })),
      h('a', { class: 'btn s', href: '#/board/' + rid, 'aria-label': 'Details schliessen', text: '×' })),
    tabBar, body);
}

// ---------- Eintrag ----------
async function entryPage(eid) {
  let e = await api('/api/entries/' + eid);
  const rel = (await api('/api/releases/' + e.releaseId)).release;
  if (rel.id !== currentRelease) { setCurrentRelease(rel); renderTop('board'); }
  const editable = can('Autor');
  await ensureAssistant();
  let lockMsg = h('div');
  if (editable) {
    const lock = async () => { try { await api('/api/entries/' + eid + '/lock', 'POST'); lockMsg.replaceChildren(); } catch (x) { if (x.stale) throw x; if (x.status === 423) lockMsg.replaceChildren(note(x.message + ' Sie können lesen und kommentieren.')); } };
    const seq = navSeq;
    try { await lock(); } catch (x) { if (x.stale) fetch('/api/entries/' + eid + '/unlock', { method: 'POST', keepalive: true }); throw x; }
    if (seq !== navSeq) { fetch('/api/entries/' + eid + '/unlock', { method: 'POST', keepalive: true }); throw new StaleNav(); }
    const t = setInterval(lock, 60000);
    cleanup.push(() => { clearInterval(t); fetch('/api/entries/' + eid + '/unlock', { method: 'POST', keepalive: true }); });
  }
  const owners = editable ? await api('/api/releases/' + e.releaseId + '/owner-suggestions').catch(() => []) : [];
  const ownerList = h('datalist', { id: 'ownerlist' }, ...owners.map(o => h('option', { value: o.name, label: o.detail })));
  const inp = {
    category: select(CATS, e.category), title: h('input', { value: e.title }), description: h('textarea', { rows: '3', value: e.description }),
    textBusiness: h('textarea', { rows: '3', value: e.textBusiness, placeholder: 'Leer lassen: dann gilt die Beschreibung' }),
    textTech: h('textarea', { rows: '2', value: e.textTech, placeholder: 'Komponenten, Konfiguration, Migrationen' }),
    textMgmt: h('textarea', { rows: '2', value: e.textMgmt, placeholder: 'Nutzen und Risiko in ein bis zwei Sätzen' }),
    impact: h('input', { value: e.impact, placeholder: 'z. B. E-Banking, Zahlungsverkehr' }), reference: h('input', { value: e.reference, placeholder: 'Nummer oder Betreff suchen, z. B. 10490', autocomplete: 'off' }),
    owner: h('input', { value: e.owner, list: 'ownerlist', autocomplete: 'off', placeholder: 'Name tippen oder aus der Liste wählen' }), testEvidence: h('input', { value: e.testEvidence, placeholder: 'z. B. Testprotokoll vom 05.12.2026', 'aria-label': 'Testnachweis' }),
    impactLevel: select(IMPACT, e.impactLevel), downtime: select(DOWNTIME, e.downtime), rollback: select(ROLLBACK, e.rollback),
  };
  Object.values(inp).forEach(i => { i.disabled = !editable; });
  // Ausnahme «ohne CAB-Freigabe»: nur im vollen Ablauf sichtbar; nur dann sendet Speichern den Wert mit.
  const cabOn = h('input', { type: 'checkbox', checked: !!e.cabException, disabled: !editable });
  const cabWhy = h('input', { value: e.cabException || '', maxlength: '1000', disabled: !editable, 'aria-label': 'Begründung für die Ausnahme ohne CAB-Freigabe',
    placeholder: 'Begründung, z. B. Notfall-Fix, CAB-Nachgenehmigung am 12.12.' });
  let cabShown = false;
  const cabBox = () => {
    cabShown = true;
    const who = h('p', { class: 'muted mt0' });
    const wrap = h('div', { class: 'stack' }, cabWhy, who);
    const draw = () => { wrap.hidden = !cabOn.checked;
      who.textContent = e.cabExceptionBy && cabOn.checked ? 'Gesetzt von ' + e.cabExceptionBy + ' am ' + dt(e.cabExceptionAt) + '.' : ''; };
    cabOn.addEventListener('change', () => { draw(); if (cabOn.checked) cabWhy.focus(); });
    draw();
    const box = h('div', { class: 'cabx' }, h('label', { class: 'row cabx-head' }, cabOn, h('strong', { text: 'Ohne CAB-Freigabe ins Release nehmen' })),
      h('p', { class: 'muted mt0', text: 'Ausnahme: Das Gate «Changes vom CAB genehmigt» zählt diesen Eintrag als erledigt. Die Begründung ist Pflicht und steht im Audit-Trail, im Cockpit und in der versiegelten Fassung.' }),
      wrap);
    // Die Ausnahme ist selten: zugeklappt, solange sie nicht gesetzt ist.
    return e.cabException ? box : h('details', { class: 'cabfold' }, h('summary', { text: 'Ohne CAB-Freigabe aufnehmen …' }), box);
  };
  // Speziell zu testen: Häkchen mit Hinweis, was genau. Steht hervorgehoben im Cockpit und im PDF.
  const testOn = h('input', { type: 'checkbox', checked: !!e.specialTest, disabled: !editable });
  const testHint = h('input', { value: e.testHint || '', maxlength: '1000', disabled: !editable, 'aria-label': 'Was genau testen?',
    placeholder: 'Was genau testen? z. B. Alarme der PAM-Server kommen in NetWrix an' });
  let testShown = false;
  const testBox = () => {
    testShown = true;
    const wrap = h('div', { class: 'stack' }, testHint);
    const draw = () => { wrap.hidden = !testOn.checked; box.classList.toggle('on', testOn.checked); };
    const box = h('div', { class: 'stest' }, h('label', { class: 'row stest-head' }, testOn, h('strong', { text: 'Speziell zu testen' })),
      h('p', { class: 'muted mt0', text: 'Wird im Cockpit und im PDF hervorgehoben, mit Ihrem Hinweis.' }), wrap);
    testOn.addEventListener('change', () => { draw(); if (testOn.checked) testHint.focus(); });
    draw();
    return box;
  };
  const riskBox = h('div', { class: 'riskbox' });
  const checks = h('div', { class: 'stack' });
  const LEVEL = (i, d, r) => { const a = IMPACT.indexOf(i), b = DOWNTIME.indexOf(d), c = ROLLBACK.indexOf(r); if (a < 0 || b < 0 || c < 0) return 'Offen';
    const p = a + b + (c === 2 ? 3 : c); return p >= 4 ? 'Hoch' : p >= 2 ? 'Mittel' : 'Niedrig'; };
  const refresh = () => {
    const lv = LEVEL(inp.impactLevel.value, inp.downtime.value, inp.rollback.value);
    riskBox.className = 'riskbox r-' + lv;
    riskBox.replaceChildren(h('span', { class: 'dot d-' + lv, 'aria-hidden': 'true' }), h('strong', { text: 'Risiko ' + lv }),
      h('span', { text: lv === 'Offen' ? 'Für die Risikostufe bitte alle drei Angaben machen. Pflicht fürs Go ist nur der Rollback.' : 'Aus Auswirkung, Unterbrechung und Rollback berechnet.' }));
    const items = [['Ticket', inp.reference.value], ['Testnachweis', inp.testEvidence.value], ['Verantwortliche Person', inp.owner.value], ['Rollback', inp.rollback.value]];
    const open = items.filter(x => !x[1].trim()).length;
    checks.replaceChildren(...items.map(([n, v]) => h('div', { class: 'row checkrow' + (v.trim() ? ' done' : '') }, h('span', { class: 'mark', 'aria-hidden': 'true', text: v.trim() ? '✓' : '○' }),
      h('span', { class: 'grow', text: n }), h('span', { class: 'sr', text: v.trim() ? 'vorhanden' : 'fehlt' }))));
    const ct = document.getElementById('checktitle'); if (ct) ct.textContent = open ? 'Noch offen: ' + open : 'Alles vorhanden';
  };
  Object.values(inp).forEach(i => i.addEventListener('input', refresh));
  // Speicherstand für die Aktionsleiste. Entwürfe speichern sich nach kurzer Tipp-Pause selbst (gleiche Prüfung auf parallele Änderungen).
  let savedAt = null, dirty = false, autoTimer = null, syncing = false;
  const saveState = h('span', { class: 'savestate', role: 'status' });
  const drawSaveState = () => { saveState.textContent = dirty ? 'Noch nicht gespeichert' : savedAt ? 'Gespeichert um ' + savedAt.toLocaleTimeString('de-CH', { hour: '2-digit', minute: '2-digit' }) : ''; };
  const markSaved = () => { savedAt = new Date(); dirty = false; drawSaveState(); };
  const autoSaves = () => editable && e.status === 'Entwurf' && !(e.origin && !e.confirmedAt);
  const touched = () => { if (syncing) return; dirty = true; drawSaveState(); clearTimeout(autoTimer);
    if (autoSaves()) { const here = location.hash; autoTimer = setTimeout(() => { if (location.hash === here && dirty) persist(true); }, 4000); } };
  const persist = async (quiet) => {
    clearTimeout(autoTimer);
    const body = Object.fromEntries(Object.entries(inp).map(([k, v]) => [k, v.value])); body.rev = e.rev; if (e.origin && !e.confirmedAt) body.confirm = true;
    if (cabShown) {
      if (!simple() && cabOn.checked && !cabWhy.value.trim()) { if (quiet) return false; toast('Bitte begründen, warum der Eintrag ohne CAB-Freigabe ins Release darf.', 'bad'); cabWhy.focus(); return false; }
      body.cabException = cabOn.checked ? cabWhy.value.trim() : '';
    }
    if (testShown) { body.specialTest = testOn.checked; body.testHint = testOn.checked ? testHint.value.trim() : ''; }
    try { const r = await api('/api/entries/' + eid, 'PUT', body); e.rev = r.rev;
      if (cabShown && (e.cabException || '') !== body.cabException) { e.cabException = body.cabException; e.cabExceptionBy = body.cabException ? me.login : ''; e.cabExceptionAt = new Date().toISOString(); }
      if (testShown) { e.specialTest = body.specialTest; e.testHint = body.testHint; }
      const txt = savedText(e, r); if (quiet) markSaved(); else toast(txt); return true; }
    catch (x) {
      if (x.status === 409) { syncing = true; e = x.body.current; toast('Jemand hat den Eintrag inzwischen geändert. Sie sehen jetzt den aktuellen Stand, Ihre Änderung ist nicht gespeichert.', 'warn');
        for (const k of Object.keys(inp)) { inp[k].value = e[k] || ''; inp[k].dispatchEvent(new Event('input')); }
        cabOn.checked = !!e.cabException; cabWhy.value = e.cabException || ''; cabOn.dispatchEvent(new Event('change'));
        testOn.checked = !!e.specialTest; testHint.value = e.testHint || ''; testOn.dispatchEvent(new Event('change')); refresh();
        syncing = false; dirty = false; drawSaveState(); }
      else fail(x);
      return false;
    }
  };
  const save = async (ev) => { ev.preventDefault(); if (await persist()) location.hash = '#/board/' + e.releaseId; };
  const del = async () => { if (!await uiConfirm('Eintrag entfernen', 'Eintrag wirklich entfernen? Das steht danach im Audit-Trail.', { ok: 'Entfernen', danger: true })) return;
    try { await api('/api/entries/' + eid, 'DELETE'); location.hash = '#/board/' + e.releaseId; } catch (x) { fail(x); } };

  const comments = h('div', { class: 'stack' });
  const loadComments = async () => { const list = await api('/api/entries/' + eid + '/comments');
    comments.replaceChildren(...(list.length ? list.map(c => h('div', { class: 'comment' }, h('span', { class: 'av', 'aria-hidden': 'true', text: initials(c.display) }),
      h('div', { class: 'grow' }, h('div', { class: 'muted' }, h('strong', { text: c.display }), ' · ' + dt(c.ts)), h('p', null, ...mentions(c.text))))) : [h('p', { class: 'muted', text: 'Noch keine Kommentare.' })])); };
  const draft = h('textarea', { rows: '2', placeholder: '@Benutzername erwähnt eine Person' });
  await loadComments();

  const lean = simple();
  if (lean) setPage(head(e.category || 'Eintrag', e.title || '(ohne Titel)', 'Eintrag im Release ' + rel.name + '. Pflicht sind nur Titel und Beschreibung.', link('#/release/' + e.releaseId, 'Zurück zum Release')),
    lockMsg,
    h('div', { class: 'two' },
      h('form', { class: 'stack', onsubmit: save },
        h('div', { class: 'card stack' }, h('div', { class: 'grid2' }, field('Kategorie', inp.category), field('Ticketnummer (freiwillig)', heatPick(inp.reference, e.releaseId))),
          field('Titel', inp.title), field('Beschreibung', inp.description), testBox()),
        editable ? h('div', { class: 'row' }, h('button', { class: 'btn p', text: 'Speichern' }), h('button', { type: 'button', class: 'btn', text: 'Eintrag entfernen', onclick: del })) : null),
      h('aside', { class: 'stack' },
        h('div', { class: 'card stack' }, h('h2', { text: 'Kommentare' }), comments,
          h('form', { class: 'stack', onsubmit: async ev => { ev.preventDefault(); if (!draft.value.trim()) return;
            try { await api('/api/entries/' + eid + '/comments', 'POST', { text: draft.value }); draft.value = ''; await loadComments(); } catch (x) { fail(x); } } },
            field('Neuer Kommentar', draft), h('div', null, h('button', { class: 'btn', text: 'Kommentar speichern' })))))));
  else {
    // Geführte Eintragsseite: Pflicht zuerst mit Häkchen am Feld, Zusatztexte zugeklappt, oben genau ein nächster Schritt.
    const helpP = (t) => h('p', { class: 'help', text: t });
    const lf = (label, input, help, badge) => h('label', { class: 'f' }, h('span', { class: 'lbl' }, label, badge || null), input, help ? helpP(help) : null);
    const step = (n, title, sub, ...kids) => h('section', { class: 'card stack estep' },
      h('div', { class: 'row' }, h('span', { class: 'stepnum', text: String(n) }), h('h2', { text: title })), sub ? helpP(sub) : null, ...kids);
    const form = h('form', { class: 'stack', onsubmit: save });
    const extraCount = h('span', { class: 'muted' });
    const extras = [inp.textBusiness, inp.textTech, inp.textMgmt, inp.impact];
    // Hinweis direkt am Feld: Fachtext fehlt, der Assistent kann ihn aus dem technischen Text vorschlagen.
    const fachHint = h('div');
    const drawFachHint = () => fachHint.replaceChildren(!inp.textBusiness.value.trim() && (inp.textTech.value.trim() || inp.description.value.trim())
      ? h('div', { class: helperOn('text') ? 'aihint' : 'aihint rule' }, h('span', { class: helperOn('text') ? 'tiptag ai' : 'tiptag rule', text: helperOn('text') ? 'Mit KI' : 'Regel' }),
        h('span', { class: 'grow', text: helperOn('text') ? 'Fachtext fehlt. Aus Beschreibung und technischem Text vorschlagen? Personen werden maskiert.' : 'Fachtext fehlt. Ohne ihn gilt im PDF die Beschreibung.' }),
        helperOn('text') ? h('button', { type: 'button', class: 'btn s', text: 'Mit KI formulieren', onclick: async (ev) => {
          ev.target.disabled = true;
          try { const r = await api('/api/entries/' + eid + '/suggest', 'POST', { audience: 'fach' }); inp.textBusiness.value = r.text; inp.textBusiness.dispatchEvent(new Event('input', { bubbles: true }));
            doneToast('Fachtext als Vorschlag eingefügt. Bitte prüfen und speichern.', async () => { inp.textBusiness.value = ''; inp.textBusiness.dispatchEvent(new Event('input', { bubbles: true })); }); }
          catch (x) { fail(x); ev.target.disabled = false; } } }) : null) : null);
    [inp.textBusiness, inp.textTech, inp.description].forEach(i => i.addEventListener('input', drawFachHint));
    drawFachHint();
    const moreBox = h('details', { open: e.risk === 'Hoch' || (editable && !e.textBusiness.trim() && helperOn('text') && !!(e.textTech.trim() || e.description.trim())) },
      h('summary', null, h('span', { class: 'stepnum soft', text: '3' }),
        h('span', { class: 'grow stack tight' }, h('span', null, 'Texte für Bank, IT und Management ', h('span', { class: 'muted', text: '· freiwillig' })),
          h('span', { class: 'help', text: 'Leer lassen genügt: dann gilt überall die Beschreibung von oben.' })), extraCount),
      h('div', { class: 'stack' },
        lf('Fachtext für die Bank', inp.textBusiness), editable ? fachHint : null, editable ? textCheck(inp.textBusiness) : null, lf('Technische Details für die IT', inp.textTech),
        h('div', { class: 'grid2' }, lf('Management-Kurzfassung', inp.textMgmt), lf('Betroffene Systeme', inp.impact))));
    const mainBox = h('div', { class: 'actbar noprint', role: 'region', 'aria-label': 'Speichern und nächster Schritt' });
    const progress = h('div', { class: 'row muted' });
    const drawMain = () => {
      const missing = needs.filter(([, i]) => !i.value.trim()).map(([n]) => n);
      const done = needs.length - missing.length;
      progress.replaceChildren(h('span', { class: 'bar big', title: done + ' von ' + needs.length }, h('span', { class: 'fill', style: 'width:' + Math.round(100 * done / needs.length) + '%' })),
        h('span', null, h('strong', { text: done + ' von ' + needs.length }), ' Angaben für die Freigabe vorhanden'));
      extraCount.textContent = extras.filter(x => x.value.trim()).length + ' von ' + extras.length + ' ausgefüllt';
      let btn = null, why = '';
      if (e.status === 'Entwurf') {
        if (!editable) why = 'Zur Prüfung geben dürfen Personen mit der Rolle Autor.';
        else if (missing.length) why = 'Es fehlt noch: ' + missing.join(', ') + '. Speichern geht jederzeit.';
        btn = h('button', { type: 'button', class: 'btn p', text: 'Zur Prüfung', disabled: !!why, onclick: () => advance('In Prüfung') });
      } else if (e.status === 'In Prüfung') {
        if (!(can('Prüfer') || can('Freigeber'))) why = 'Freigeben dürfen Personen mit der Rolle Prüfer oder Freigeber.';
        else if (missing.length) why = 'Es fehlt noch: ' + missing.join(', ') + '.';
        btn = h('button', { type: 'button', class: 'btn go', text: 'Eintrag freigeben', disabled: !!why, onclick: () => advance('Freigegeben') });
      }
      mainBox.replaceChildren(
        h('div', { class: 'stack tight grow' }, saveState,
          h('span', { class: 'barhint', text: why || (e.status === 'Entwurf' ? 'Alles da. Eine zweite Person prüft und gibt frei.' : e.status === 'In Prüfung' ? 'Alles da. Wer nicht mitgeschrieben hat, prüft und gibt frei.' : 'Freigegeben. Zurück auf Entwurf geht auf dem Board.') })),
        h('div', { class: 'row' },
          editable ? h('button', { type: 'button', class: 'btn', text: 'Speichern', onclick: () => form.requestSubmit() }) : null,
          btn || pill(e.status, e.status === 'Freigegeben' ? 'ok' : ''),
          moreMenu('Weitere Aktionen', h('a', { class: 'btn', href: '#/board/' + e.releaseId + '/' + e.id, text: 'Zurück zum Board' }),
            editable ? h('button', { type: 'button', class: 'btn danger', text: 'Eintrag entfernen …', onclick: del }) : null)));
      drawSaveState();
    };
    // Speichern, dann verschieben. Bei «Mit Begründung» fragt die App wie auf dem Board nach dem Grund.
    const advance = async (status) => {
      if (editable && !(await persist())) return;
      const go = async (reason) => { await api('/api/entries/' + eid + '/move', 'POST', reason ? { status, reason } : { status });
        toast(status === 'In Prüfung' ? 'Zur Prüfung gegeben. Eine zweite Person prüft.' : 'Eintrag freigegeben.'); location.hash = '#/board/' + e.releaseId; };
      try { await go(); }
      catch (x) {
        if (x.status === 403 && status === 'Freigegeben' && /Begründung/.test(x.message || '')) {
          const reason = await uiAsk('Selbst freigeben', 'Begründung (steht im Audit-Trail)', { text: 'Sie haben an diesem Eintrag mitgeschrieben. Warum geben Sie trotzdem selbst frei?', min: 10, multiline: true, ok: 'Freigeben' });
          if (reason) { try { await go(reason); } catch (y) { fail(y); } }
        } else fail(x);
      }
    };
    const needs = [['Ticket', inp.reference], ['Verantwortliche Person', inp.owner], ['Testnachweis', inp.testEvidence], ['Rollback', inp.rollback]];
    const badge = Object.fromEntries(needs.map(([n]) => [n, h('span', { class: 'need' })]));
    // Hochladen und Entfernen ändern den Eintrag auf dem Server (neue Revision, eine Freigabe wird aufgehoben).
    const evidence = await evidenceField(inp.testEvidence, e, eid, editable, inp.reference, (r) => { e.rev = r.rev; if (r.status && r.status !== e.status) { e.status = r.status; drawMain(); } });
    // Auswirkung und Unterbrechung sind keine Pflicht fürs Go, fliessen aber ins Risiko ein: neutrale Marke «offen».
    const riskBadge = { impactLevel: h('span', { class: 'need' }), downtime: h('span', { class: 'need' }) };
    form.append(
      editable && e.status === 'Entwurf' ? prefillCard(inp, eid) : null,
      step(1, 'Worum geht es?', null,
        lf('Titel', inp.title, 'Kurz und verständlich, so erscheint er in den Release Notes.'),
        h('div', { class: 'f' }, h('span', { class: 'lbl', text: 'Art der Änderung' }), chipSelect(inp.category, CATS, 'Art der Änderung')),
        lf('Beschreibung für den Kunden', inp.description, 'Was ändert sich für den Kunden? Gilt für alle Zielgruppen, solange Sie unten nichts anderes eintragen.'),
        h('div', { class: 'narrow' }, lf('Ticket', heatPick(inp.reference, e.releaseId), 'Change oder Incident aus dem Ticket-System: tippen zum Suchen oder aus der Liste wählen. Damit sind CAB-Status und Eintrag verbunden.', badge['Ticket'])),
        cabBox()),
      step(2, 'Ist die Änderung sicher?', 'Diese Angaben braucht die zweite Person, um den Eintrag freizugeben.',
        editable && helperOn('fields') ? fieldsAssist(inp, eid) : null,
        h('div', { class: 'grid2' }, ownerList, lf('Verantwortliche Person', inp.owner, 'Wer bei Fragen am Go-Live-Tag erreichbar ist. Vorschläge: Kontakte des Kunden, Benutzer; eigener Text bleibt möglich.', badge['Verantwortliche Person']),
          h('div', { class: 'f' }, h('span', { class: 'lbl' }, 'Testnachweis', badge['Testnachweis']), evidence,
            helpP('Dokument, Ticket oder Datum genügt: über «Einfügen» oder selbst tippen.'))),
        testBox(),
        h('div', { class: 'riskarea stack' },
          h('div', { class: 'riskrow' }, h('span', { class: 'lbl' }, 'Auswirkung auf den Betrieb', riskBadge.impactLevel), chipSelect(inp.impactLevel, IMPACT, 'Auswirkung auf den Betrieb')),
          h('div', { class: 'riskrow' }, h('span', { class: 'lbl' }, 'Erwartete Unterbrechung', riskBadge.downtime), chipSelect(inp.downtime, DOWNTIME, 'Erwartete Unterbrechung')),
          h('div', { class: 'riskrow' }, h('span', { class: 'lbl' }, 'Rollback', badge['Rollback']), chipSelect(inp.rollback, ROLLBACK, 'Rollback')),
          riskBox)),
      h('section', { class: 'card more' }, moreBox));
    const drawBadges = () => needs.forEach(([n, i]) => { const ok = !!i.value.trim(); badge[n].className = 'need ' + (ok ? 'ok' : 'bad'); badge[n].textContent = ok ? '✓' : 'fehlt'; });
    const drawRiskBadges = () => [['impactLevel', inp.impactLevel], ['downtime', inp.downtime]].forEach(([n, i]) => { const ok = !!i.value.trim(); riskBadge[n].className = 'need ' + (ok ? 'ok' : 'open'); riskBadge[n].textContent = ok ? '✓' : 'offen'; });
    const comCount = h('span', { class: 'muted' });
    setPage(head('Release ' + rel.name + ' · ' + (e.reference ? 'Ticket ' + e.reference + ' · ' : '') + e.status, e.title || 'Neuer Eintrag', null, link('#/board/' + e.releaseId + '/' + e.id, 'Zurück zum Board')),
      progress, lockMsg,
      e.origin ? h('div', { class: 'msg ' + (e.confirmedAt ? 'info' : 'warn'), role: 'status' }, h('strong', { text: 'Vom Autopiloten: ' }), e.origin + '. ',
        e.confirmedAt ? 'Bestätigt von ' + e.confirmedBy + ' am ' + dt(e.confirmedAt) + '.' : 'Noch nicht bestätigt. Speichern gilt als Bestätigung.') : null,
      h('div', { class: 'two' }, form,
        h('aside', { class: 'stack entryaside' },
          h('div', { class: 'card stack' }, h('h2', { id: 'checktitle' }), checks, helpP('Speichern geht jederzeit. Weiter geht es, sobald alles da ist.')),
          h('section', { class: 'card more' }, h('details', { open: comments.querySelector('.comment') ? true : null },
            h('summary', null, h('span', { class: 'grow', text: 'Kommentare' }), comCount),
            h('div', { class: 'stack' }, comments,
              h('form', { class: 'stack', onsubmit: async ev => { ev.preventDefault(); if (!draft.value.trim()) return;
                try { await api('/api/entries/' + eid + '/comments', 'POST', { text: draft.value }); draft.value = ''; await loadComments(); comCount.textContent = String(comments.querySelectorAll('.comment').length); } catch (x) { fail(x); } } },
                field('Neuer Kommentar', draft), h('div', null, h('button', { class: 'btn s', text: 'Kommentar speichern' })))))))));
    main().append(mainBox);
    comCount.textContent = String(comments.querySelectorAll('.comment').length);
    Object.values(inp).forEach(i => i.addEventListener('input', () => { drawBadges(); drawRiskBadges(); drawMain(); touched(); }));
    [cabOn, cabWhy, testOn, testHint].forEach(i => i.addEventListener(i.type === 'checkbox' ? 'change' : 'input', touched));
    drawBadges(); drawRiskBadges(); drawMain();
  }
  refresh();
}
const mentions = (text) => text.split(/(@[\w.\-äöüÄÖÜ]+)/).map(p => p.startsWith('@') ? h('span', { class: 'mention', text: p }) : p);

// ---------- Ablauf in fünf Schritten ----------
/** Die fünf Schritte eines Release, abgeleitet aus Cockpit- und Release-Daten. Jeder Schritt hat genau einen nächsten Schritt und, wenn gesperrt, den Grund. */
function flowSteps(rid, c, detail, act) {
  act = act || {};
  const r = c.release, es = detail.entries;
  const isAuthor = detail.authors.some(a => a.toLowerCase() === me.login.toLowerCase());
  const approved = r.status === 'Freigegeben';
  const drafts = es.filter(e => e.status === 'Entwurf'), review = es.filter(e => e.status === 'In Prüfung'), done = es.filter(e => e.status === 'Freigegeben');
  const withGaps = es.filter(e => e.gaps.length);
  const openGates = c.gates.filter(g => g.active && !g.ok);
  const liveDone = c.stage === 'Nachbetrachtung' || c.stage === 'Archiviert';
  const date = r.planned ? r.planned.split('-').reverse().join('.') : 'Datum offen';
  const n = (x, one, many) => x + ' ' + (x === 1 ? one : many);
  let cur = c.archived ? 5 : c.stage === 'Sammeln' ? 0 : c.stage === 'Prüfen' ? 1 : c.stage === 'Go/No-Go' ? 2 : approved && !c.sent && !liveDone ? 3 : 4;
  if (!approved && cur > 2) cur = 2;

  // 1 Erfassen
  let m0;
  const firstGap = drafts.find(e => e.gaps.length);
  if (firstGap) m0 = { text: 'Fehlende Angaben ergänzen', href: '#/eintrag/' + firstGap.id };
  else if (drafts.length) m0 = { text: 'Entwurf zur Prüfung geben', href: '#/eintrag/' + drafts[0].id };
  else m0 = { text: 'Eintrag hinzufügen', onclick: () => addEntry(rid) };
  const s0 = { name: 'Erfassen', who: 'Autorinnen und Autoren', headline: 'Einträge sammeln',
    what: 'Pro Änderung ein Eintrag: Titel, Beschreibung, Ticket und Risiko. Texte für Bank, IT und Management sind freiwillig.',
    need: [[es.length > 0, es.length ? n(es.length, 'Eintrag erfasst', 'Einträge erfasst') : 'Noch kein Eintrag'],
      [es.length > 0 && !drafts.length, drafts.length ? n(drafts.length, 'Eintrag noch im Entwurf', 'Einträge noch im Entwurf') : 'Alle zur Prüfung gegeben'],
      [!withGaps.length, withGaps.length ? n(withGaps.length, 'Eintrag mit fehlenden Angaben', 'Einträge mit fehlenden Angaben') : 'Alle Angaben vollständig']],
    state: drafts.length ? n(drafts.length, 'Entwurf', 'Entwürfe') : n(es.length, 'Eintrag', 'Einträge'),
    main: m0, why: approved ? 'Die Fassung ist versiegelt. Eine Änderung öffnet das Release wieder.' : !can('Autor') ? 'Einträge erfassen dürfen Personen mit der Rolle Autor.' : '',
    second: m0.onclick ? { text: 'Board öffnen', href: '#/board/' + rid } : can('Autor') && !approved ? { text: 'Eintrag hinzufügen', onclick: () => addEntry(rid) } : { text: 'Board öffnen', href: '#/board/' + rid } };
  // 2 Prüfen
  const s1 = { name: 'Prüfen', who: 'Zweite Person (Vier-Augen)', headline: 'Jeden Eintrag von einer zweiten Person prüfen lassen',
    what: 'Die zweite Person öffnet einen Eintrag nach dem anderen und gibt ihn frei oder schiebt ihn mit Kommentar zurück. Wer mitgeschrieben hat, gibt nicht selbst frei.',
    need: [[es.length > 0 && done.length === es.length, done.length + ' von ' + es.length + ' geprüft'], [!review.length, review.length ? n(review.length, 'Eintrag wartet auf Prüfung', 'Einträge warten auf Prüfung') : 'Nichts wartet']],
    state: done.length + ' von ' + es.length + ' geprüft',
    main: { text: 'Nächsten Eintrag prüfen', href: review.length ? '#/eintrag/' + review[0].id : null },
    why: !(can('Prüfer') || can('Freigeber')) ? 'Prüfen dürfen Personen mit der Rolle Prüfer oder Freigeber.' : !review.length ? (drafts.length ? 'Noch nichts zur Prüfung gegeben: ' + n(drafts.length, 'Eintrag ist', 'Einträge sind') + ' im Entwurf.' : 'Nichts wartet auf Prüfung.') : '',
    second: { text: 'Alle Einträge auf dem Board', href: '#/board/' + rid } };
  // 3 Go/No-Go
  let w2 = '';
  if (approved) w2 = '';
  else if (!can('Freigeber')) w2 = 'Go erteilen dürfen Personen mit der Rolle Freigeber.';
  else if (isAuthor && detail.authorRule === 'Streng') w2 = 'Sie haben an diesem Release mitgeschrieben. Das Go muss eine andere Person erteilen.';
  else if (openGates.length) w2 = 'Noch offen: ' + openGates.map(g => g.title + (g.detail ? ' (' + g.detail + ')' : '')).join('; ') + '.';
  const s2 = { name: 'Go / No-Go', who: 'Freigeber, nicht wer mitgeschrieben hat', headline: 'Go erteilen und die Fassung versiegeln',
    what: 'Sind alle Einträge geprüft und alle Gates erfüllt, erteilt eine Person mit Freigeber-Rolle das Go. Danach ist der Text versiegelt und kann verteilt werden.',
    need: c.gates.filter(g => g.active).map(g => [g.ok, g.title]),
    state: approved ? 'Go erteilt' : openGates.length ? n(openGates.length, 'Gate offen', 'Gates offen') : 'bereit',
    main: approved ? null : { text: 'Go erteilen und versiegeln', onclick: act.go, href: act.go ? null : '#/release/' + rid, go: true }, why: w2,
    second: { text: 'Gates im Detail', href: '#/pruefung/' + rid } };
  // 4 Verteilen
  const s3 = { name: 'Verteilen', who: 'Release Manager', headline: 'An Bank, IT und Management schicken',
    what: 'Jede Zielgruppe bekommt ihre Fassung als Link und PDF. Die App zeigt, wer gelesen und bestätigt hat.',
    need: [[approved, approved ? 'Go erteilt, Fassung versiegelt' : 'Go noch nicht erteilt'], [c.sent > 0, c.sent ? c.acked + ' von ' + c.sent + ' haben bestätigt' : 'Noch nicht verschickt']],
    state: c.sent ? c.acked + ' von ' + c.sent + ' bestätigt' : approved ? 'bereit' : 'wartet auf Go',
    main: { text: c.sent ? 'Verteilung ansehen' : 'Jetzt verteilen', href: '#/verteilen/' + rid },
    why: !approved ? 'Gesperrt bis zum Go. Verteilt wird immer die versiegelte Fassung.' : !canWork() ? 'Verteilen dürfen Autoren, Prüfer und Freigeber.' : '',
    second: { text: 'Texte je Zielgruppe ansehen', href: '#/zielgruppen/' + rid } };
  // 5 Go-Live und Abschluss
  let m4, w4 = '';
  if (!liveDone) { m4 = { text: c.live.live === 'Läuft' ? 'Zum laufenden Go-Live' : 'Go-Live öffnen', href: '#/golive/' + rid }; if (!approved) w4 = 'Öffnet sich nach dem Go.'; else if (!canWork()) w4 = 'Den Go-Live führen Autoren, Prüfer und Freigeber.'; }
  else if (!c.review.result) { m4 = { text: 'Nachbetrachtung ausfüllen', onclick: act.review, href: act.review ? null : '#/release/' + rid }; if (!(can('Autor') || can('Freigeber'))) w4 = 'Die Nachbetrachtung füllen Autoren oder Freigeber aus.'; }
  else if (!c.archived) { m4 = { text: 'Release archivieren', onclick: act.archive, href: act.archive ? null : '#/release/' + rid }; if (!can('Freigeber')) w4 = 'Archivieren dürfen Personen mit der Rolle Freigeber.'; }
  else m4 = null;
  const s4 = { name: 'Go-Live und Abschluss', who: 'Release Manager und Betrieb', headline: 'Einführen, festhalten, abschliessen',
    what: 'Am Einführungstag den Ablauf abhaken und bei Bedarf zurückrollen. Danach drei Fragen zur Nachbetrachtung, dann archivieren.',
    need: [[liveDone, 'Go-Live am ' + date + (c.live.live ? ' · ' + c.live.live : '')], [!!c.review.result, 'Nachbetrachtung'], [!!c.archived, 'Archiviert']],
    state: c.archived ? 'abgeschlossen' : liveDone ? (c.review.result ? 'archivieren' : 'Nachbetrachtung') : date,
    main: m4, why: w4, second: { text: 'Nachweis-Paket für die Revision', href: '#/pruefer/' + rid } };
  const steps = [s0, s1, s2, s3, s4];
  steps.forEach((s, i) => { s.done = i < cur; s.current = i === cur; if (s.done) s.state = i === 2 ? 'Go erteilt' : 'erledigt'; });
  return { steps, cur: Math.min(cur, 4) };
}

/** Neuer Eintrag: Titel abfragen, dann direkt die geführte Eintragsseite öffnen. */
async function addEntry(rid) {
  const title = await uiAsk('Neuer Eintrag', 'Titel', { ok: 'Anlegen', max: 300 }); if (!title) return;
  try { const x = await api('/api/releases/' + rid + '/entries', 'POST', { category: 'Neu', title }); location.hash = '#/eintrag/' + x.id; } catch (e) { fail(e); }
}

/** Ablauf-Karte. compact: nur Schritte und der nächste Schritt (für Board, Verteilen, Go-Live); sonst mit Details zum gewählten Schritt. */
function releaseFlow(rid, c, detail, act, compact) {
  const { steps, cur } = flowSteps(rid, c, detail, act);
  // Ist der aktuelle Schritt für mich gesperrt, zeigt die Karte den ersten Schritt, bei dem ich jetzt etwas tun kann (z. B. Prüfen, während noch erfasst wird).
  let sel = cur;
  if (steps[cur] && steps[cur].why) { const mine = steps.findIndex(s => !s.done && s.main && !s.why && (s.main.href || s.main.onclick)); if (mine >= 0) sel = mine; }
  const box = h('section', { class: 'card flow' + (compact ? ' compact' : ''), 'aria-label': 'Ablauf des Release' });
  const mainOf = (s) => {
    if (!s.main) return pill(s.done || s.current ? 'Erledigt' : 'Noch nicht dran', 'ok');
    const locked = !!s.why || !s.main.href && !s.main.onclick;
    const cls = 'btn ' + (s.main.go ? 'go' : 'p') + (compact ? '' : ' l');
    if (s.main.href && !locked) return h('a', { class: cls, href: s.main.href, text: s.main.text });
    return h('button', { type: 'button', class: cls, text: s.main.text, disabled: locked, onclick: s.main.onclick || null });
  };
  const second = (x) => !x ? null : x.href ? h('a', { href: x.href, text: x.text }) : h('button', { type: 'button', class: 'linkbtn', text: x.text, onclick: x.onclick });
  const draw = () => {
    const s = steps[sel];
    const ol = h('ol', { class: 'flowsteps' }, ...steps.map((x, i) => h('li', null,
      h(compact ? 'a' : 'button', Object.assign({ class: 'stp' + (x.done ? ' done' : '') + (x.current ? ' cur' : '') + (i === sel && !compact ? ' sel' : ''), 'aria-current': x.current ? 'step' : null },
        compact ? { href: '#/release/' + rid } : { type: 'button', 'aria-pressed': String(i === sel), onclick: () => { sel = i; draw(); } }),
        h('span', { class: 'sn', 'aria-hidden': 'true', text: x.done ? '✓' : String(i + 1) }),
        h('span', { class: 'st' }, h('strong', { text: x.name }), h('span', { text: x.state }))))));
    const action = h('div', { class: 'stack tight next' }, compact ? null : h('span', { class: 'kicker', text: s.done ? 'Erledigt' : s.main && !s.why ? 'Nächster Schritt' : 'Später' }),
      h('div', { class: 'row' }, mainOf(s), compact ? second(s.second) : null),
      s.why && s.main ? h('div', { class: 'gap', role: 'status', text: s.why }) : null,
      compact ? null : second(s.second));
    if (compact) { box.replaceChildren(h('div', { class: 'flowrow' }, ol, action)); return; }
    box.replaceChildren(ol,
      h('div', { class: 'flowpanel' },
        h('div', { class: 'stack tight grow' },
          h('div', { class: 'kicker', text: 'Schritt ' + (sel + 1) + ' von 5 · ' + s.who }),
          h('h3', { text: s.headline }), h('p', { class: 'muted', text: s.what }),
          h('ul', { class: 'needs' }, ...s.need.map(([ok, t]) => h('li', { class: ok ? 'done' : '' }, h('span', { class: 'mark', 'aria-hidden': 'true', text: ok ? '✓' : '○' }), t, h('span', { class: 'sr', text: ok ? ' erledigt' : ' offen' }))))),
        action));
  };
  draw();
  return box;
}

/** Kompakter Ablauf oben auf Board, Verteilen und Go-Live. Lädt die Daten nach, damit die Seite nicht wartet. */
async function addFlow(rid, detail) {
  if (simple()) return;
  const hash = location.hash;
  try {
    const [c, d] = await Promise.all([api('/api/releases/' + rid + '/cockpit'), detail ? Promise.resolve(detail) : api('/api/releases/' + rid)]);
    if (location.hash !== hash) return;
    const headEl = main().querySelector('.head');
    if (headEl && !main().querySelector('.flow')) headEl.after(releaseFlow(rid, c, d, null, true));
  } catch { /* Ablauf ist Zusatz, die Seite funktioniert ohne */ }
}

// ---------- Cockpit ----------
/** Menü ⋯ für seltene oder gefährliche Aktionen, damit oben nur der nächste Schritt laut ist. */
function moreMenu(label, ...items) {
  items = items.filter(Boolean);
  if (!items.length) return null;
  const pop = h('div', { class: 'menu-pop', role: 'group', 'aria-label': label }, ...items);
  const d = h('details', { class: 'more-menu' }, h('summary', { class: 'btn', title: label, 'aria-label': label }, h('span', { 'aria-hidden': 'true', text: '⋯' })), pop);
  pop.addEventListener('click', ev => { if (ev.target.closest('button, a')) d.open = false; });
  d.addEventListener('keydown', ev => { if (ev.key === 'Escape' && d.open) { d.open = false; d.querySelector('summary').focus(); } });
  return d;
}
document.addEventListener('click', ev => document.querySelectorAll('details.more-menu[open]').forEach(d => { if (!d.contains(ev.target)) d.open = false; }));

/** Go-Linie: ein Satz zum Stand, die fünf Schritte als Linie bis zum Einführungstag und der eine nächste Schritt als Knopf. */
function goLine(rid, c, detail, act) {
  const { steps, cur } = flowSteps(rid, c, detail, act);
  let sel = cur;
  if (steps[cur] && steps[cur].why) { const mine = steps.findIndex(x => !x.done && x.main && !x.why && (x.main.href || x.main.onclick)); if (mine >= 0) sel = mine; }
  const s = steps[sel], r = c.release;
  const days = r.planned ? Math.round((new Date(r.planned + 'T00:00:00') - new Date(new Date().toDateString())) / 86400000) : null;
  const date = r.planned ? r.planned.split('-').reverse().join('.') : '';
  const when = days === null ? 'Einführungsdatum noch offen' : days === 0 ? 'Einführung heute' : days === 1 ? 'Einführung morgen, ' + date
    : days < 0 ? 'Einführung war am ' + date : 'Einführung in ' + days + ' Tagen, ' + date;
  const blocking = (c.pilot.goList || []).filter(i => i.blocking).length;
  const active = c.gates.filter(g => g.active), open = active.filter(g => !g.ok);
  const lead = c.archived ? 'Abgeschlossen und archiviert.'
    : r.status === 'Freigegeben' ? (c.sent ? 'Go erteilt, ' + c.acked + ' von ' + c.sent + ' Empfängern haben bestätigt.' : 'Go erteilt, die Fassung ist versiegelt.')
    : blocking ? 'Noch ' + blocking + (blocking === 1 ? ' Punkt' : ' Punkte') + ' bis Go.'
    : open.length ? 'Noch ' + open.length + (open.length === 1 ? ' Gate offen.' : ' Gates offen.') : 'Bereit für das Go.';
  let mainBtn = null;
  if (s && s.main) {
    const locked = !!s.why || !s.main.href && !s.main.onclick;
    const cls = 'btn ' + (s.main.go ? 'go' : 'p');
    mainBtn = s.main.href && !locked ? h('a', { class: cls, href: s.main.href, text: s.main.text })
      : h('button', { type: 'button', class: cls, text: s.main.text, disabled: locked, title: s.why || null, onclick: s.main.onclick || null });
  }
  const box = h('section', { class: 'goline-wrap', 'aria-label': 'Stand des Release' },
    h('div', { class: 'row wrap' }, h('p', { class: 'golead grow', text: lead + ' ' + when + '.' }),
      h('span', { class: 'muted tnum', text: (active.length - open.length) + ' von ' + active.length + ' Gates erfüllt' })),
    h('ol', { class: 'goline' }, ...steps.map((x, i) => h('li', { class: (x.done ? 'done' : '') + (i === cur ? ' cur' : ''), 'aria-current': i === cur ? 'step' : null },
      h('span', { class: 'gd', 'aria-hidden': 'true' }),
      h('span', { class: 'gl' }, h('strong', { text: x.name }), h('span', { text: x.state })),
      h('span', { class: 'sr', text: x.done ? ' erledigt' : i === cur ? ' aktueller Schritt' : ' später' })))),
    s && s.why && s.main ? h('p', { class: 'muted gowhy', role: 'status', text: s.why }) : null);
  return { box, main: mainBtn };
}

const OK_ICON = () => svg(['c:12,12,10', 'M7.5 12.2l3 3 6-6.2']);
const OPEN_ICON = () => svg(['c:12,12,9', 'M12 7v6', 'M12 16.5v.01']);

async function cockpitPage(rid) {
  if (simple()) return simpleRelease(rid);
  const c = await api('/api/releases/' + rid + '/cockpit');
  const detail = await api('/api/releases/' + rid);
  await ensureAssistant();
  const r = c.release;
  const isAuthor = detail.authors.some(a => a.toLowerCase() === me.login.toLowerCase());
  const openGates = c.gates.filter(g => g.active && !g.ok);
  const msg = h('div');
  // Wer mitgeschrieben hat und trotzdem darf (Regel «Mit Begründung» oder «Aus»), wird beim Klick nach dem Grund gefragt.
  const go = async () => {
    let reason = '';
    if (isAuthor && detail.authorRule !== 'Streng') {
      reason = await uiAsk('Go selbst erteilen', detail.authorRule === 'Aus' ? 'Begründung (freiwillig)' : 'Begründung (steht im Audit-Trail)', { text: 'Sie haben an diesem Release mitgeschrieben.' + (detail.authorRule === 'Aus' ? '' : ' Warum erteilen Sie das Go selbst?'), min: detail.authorRule === 'Aus' ? 0 : 10, optional: detail.authorRule === 'Aus', multiline: true, ok: 'Go erteilen' });
      if (reason === null) return;
    }
    try { const s = await api('/api/releases/' + rid + '/approve', 'POST', { reason }); toast('Go erteilt. Fassung ' + s.version + ' versiegelt, Prüfwert ' + s.hash.slice(0, 12) + '…'); cockpitPage(rid); } catch (e) { fail(e); } };
  const reason = h('textarea', { rows: '2', 'aria-label': 'Begründung für das No-Go', placeholder: 'Warum nicht? Die Begründung steht im Audit-Trail.' });
  const nogoForm = h('form', { class: 'stack', hidden: true, onsubmit: async ev => { ev.preventDefault();
    try { await api('/api/releases/' + rid + '/nogo', 'POST', { reason: reason.value }); toast('No-Go festgehalten.', 'warn'); cockpitPage(rid); } catch (e) { fail(e); } } },
    reason, h('div', null, h('button', { class: 'btn', text: 'No-Go festhalten' })));
  const deletable = !detail.seals.length && r.status !== 'Freigegeben' && (can('Autor') || can('Administrator'));
  const delName = h('input', { 'aria-label': 'Name des Release zur Bestätigung', placeholder: r.name, autocomplete: 'off' });
  const delForm = h('form', { class: 'stack', hidden: true, onsubmit: async ev => { ev.preventDefault();
    try { await api('/api/releases/' + rid, 'DELETE', { confirm: delName.value });
      if (currentRelease === Number(rid)) { currentRelease = null; currentReleaseInfo = null; localStorage.removeItem('rm-release'); }
      toast('Release «' + r.name + '» gelöscht. Der Audit-Trail behält den Eintrag.'); location.hash = '#/'; } catch (e) { fail(e); } } },
    note('Löscht den Entwurf mit allen Einträgen, Kommentaren und Empfängern. Das lässt sich nicht rückgängig machen; im Audit-Trail bleibt vermerkt, wer wann gelöscht hat.', 'warn'),
    field('Zur Bestätigung den Namen eingeben: ' + r.name, delName),
    h('div', null, h('button', { class: 'btn danger', text: 'Endgültig löschen' })));
  const archive = async () => { try { await api('/api/releases/' + rid + '/archive', 'POST'); toast('Archiviert.'); cockpitPage(rid); } catch (e) { fail(e); } };
  const maxRisk = (x) => ({ Hoch: 'w4', Mittel: 'w2', Niedrig: 'w1' })[x] || 'w0';
  const activeGates = c.gates.filter(g => g.active);
  const GATE_SHORT = { 'Alle Einträge vollständig': 'Vollständig', 'Rollback getestet bei hohem Risiko': 'Rollback', 'Vier-Augen-Freigabe aller Einträge': 'Vier-Augen',
    'Kein Konflikt mit Freeze-Fenster': 'Freeze', 'Changes vom CAB genehmigt': 'CAB', 'Texte für alle Zielgruppen': 'Zielgruppen',
    'Vorschläge des Autopiloten bestätigt': 'Autopilot' };
  let onlyOpen = false;
  const gateBtn = h('button', { type: 'button', class: 'btn s', text: 'Gates im Detail', onclick: () => { gateBox.hidden = !gateBox.hidden; gateBtn.textContent = gateBox.hidden ? 'Gates im Detail' : 'Gates zuklappen'; } });
  const onlyOpenBtn = h('button', { type: 'button', class: 'btn s', text: 'Nur mit offenen Punkten', 'aria-pressed': 'false', onclick: () => {
    onlyOpen = !onlyOpen; onlyOpenBtn.setAttribute('aria-pressed', String(onlyOpen)); onlyOpenBtn.classList.toggle('p', onlyOpen); document.querySelectorAll('.focus [data-done]').forEach(x => x.hidden = onlyOpen); } });
  const gateBox = h('div', { class: 'stack', hidden: true },
    h('ul', { class: 'gates grid' }, ...c.gates.map(g => h('li', { class: g.active ? (g.ok ? 'ok' : 'open') : 'inactive' },
      h('span', { class: 'gi' }, g.ok ? OK_ICON() : OPEN_ICON()),
      h('div', { class: 'grow' }, h('strong', { text: g.title }), h('div', { class: 'muted', text: g.detail })),
      g.active ? null : pill('nicht aktiv')))),
    h('div', { class: 'row' },
      r.status === 'Freigegeben' && !c.archived && can('Freigeber') ? h('button', { type: 'button', class: 'btn', text: 'Archivieren', onclick: archive, disabled: !c.review.result, title: c.review.result ? '' : 'Erst die Nachbetrachtung ausfüllen' }) : null,
      link('#/pruefung/' + rid, 'Vollständigkeit im Detail')));
  const flowAct = { go, archive, review: () => { const f = main().querySelector('form[aria-label="Nachbetrachtung"]'); if (f) { f.scrollIntoView({ behavior: 'smooth' }); const b = f.querySelector('button'); if (b) b.focus(); } } };
  const line = goLine(rid, c, detail, flowAct);
  const askRelease = async () => {
    const q = await uiAsk('Release fragen', 'Ihre Frage', { text: 'Zum Beispiel «Was ändert sich für die Filialen?». Mit Ihrem Firmenkonto, Personen maskiert. Nichts wird ohne Ihren Klick gespeichert.', min: 3, max: 500, multiline: true, ok: 'Fragen' });
    if (q && q.trim()) askDialog(rid, q.trim().slice(0, 500)); };
  const openDelete = () => { delForm.hidden = false; delForm.scrollIntoView({ behavior: 'smooth', block: 'center' }); delName.focus(); };
  setPage(
    head((r.customer || 'Ohne Kunde') + ', Version ' + r.version, r.name, null,
      link('#/notes/' + rid, 'Release Notes ansehen'),
      helperOn('ask') && canWork() ? h('button', { type: 'button', class: 'btn ai', text: 'Release fragen', onclick: askRelease }) : null,
      line.main,
      moreMenu('Weitere Aktionen',
        pdfLink(r, 'btn'),
        helperOn('notes') && (can('Autor') || can('Freigeber')) ? h('button', { type: 'button', class: 'btn', text: 'Release Notes mit KI entwerfen …', onclick: () => notesDialog(rid, 'kunde') }) : null,
        r.status !== 'Freigegeben' && can('Freigeber') ? h('button', { type: 'button', class: 'btn', text: 'No-Go festhalten …', onclick: () => { nogoForm.hidden = false; reason.focus(); } }) : null,
        deletable ? h('button', { type: 'button', class: 'btn danger', text: 'Entwurf löschen …', onclick: openDelete }) : null)),
    line.box,
    c.nogo ? h('div', { class: 'msg bad', role: 'status' }, h('strong', { text: 'No-Go: ' }), c.nogo) : null,
    r.status === 'Freigegeben' ? h('div', { class: 'msg ok', role: 'status' }, h('strong', { text: 'Go erteilt. ' }), 'Fassung ' + r.version + ' ist versiegelt. ',
      c.sent ? c.acked + ' von ' + c.sent + ' Empfängern haben bestätigt.' : 'Nächster Schritt: verteilen.') : null,
    msg, nogoForm, delForm,
    can('Administrator') && (c.archived || (r.status !== 'Freigegeben' && c.hasSeal)) ? archiveDeleteCard(rid, r, c) : null,
    c.pilot.hypercare ? hypercareCard(rid, c.pilot.hypercare) : null,
    todoCard(rid, c, r),
    c.live.live === 'Läuft' ? h('div', { class: 'msg warn', role: 'status' }, h('strong', { text: 'Go-Live läuft. ' }), 'Seit ' + dt(c.live.startedAt) + '. ', h('a', { href: '#/golive/' + rid, text: 'Zum Ablauf' })) : null,
    c.live.live === 'Zurückgerollt' ? h('div', { class: 'msg bad', role: 'status' }, h('strong', { text: 'Zurückgerollt. ' }), c.live.rollbackReason) : null,
    r.status === 'Freigegeben' && (c.stage === 'Nachbetrachtung' || c.review.result || c.archived) ? reviewCard(rid, c) : null,
    r.status === 'Freigegeben' && (c.review.result === 'Erfolgreich' || c.review.result === 'Mit Problemen') ? versionsCard(rid, r) : null,
    h('section', { class: 'card stack readiness', 'aria-label': 'Gates' },
      h('div', { class: 'row wrap gatesline' },
        h('span', { class: 'grow muted', text: (activeGates.length - openGates.length) + ' von ' + activeGates.length + ' Gates erfüllt' + (openGates.length ? ', offen: ' + openGates.map(g => GATE_SHORT[g.title] || g.title).join(', ') : '') }),
        gateBtn),
      gateBox),
    h('div', { class: 'row wrap' }, h('h2', { class: 'grow', text: 'Was zu diesem Release gehört' }), onlyOpenBtn),
    h('div', { class: 'cockpit three focus' }, releaseAppsCard(rid), heatCard(rid, 'changes', c.todos), heatCard(rid, 'incidents', c.todos), heatCard(rid, 'problems', c.todos)),
    h('section', { class: 'card more' },
      h('details', null, h('summary', null, h('span', { class: 'grow', text: 'Ablauf im Detail' }), h('span', { class: 'muted', text: 'wer was in welchem Schritt tut' })),
        releaseFlow(rid, c, detail, flowAct)),
      h('details', null, h('summary', null, h('span', { class: 'grow', text: 'Risiko nach System' }), h('span', { class: 'muted', text: c.systems.length ? 'höchstes: ' + c.risk : 'keine Systeme' })),
        c.systems.length ? h('div', { class: 'stack' }, ...c.systems.map(s => h('div', { class: 'sysrow' },
          h('div', { class: 'row' }, h('strong', { class: 'grow', text: s.name }), h('span', { class: 'muted', text: s.risk + ' · ' + s.entries + (s.entries === 1 ? ' Eintrag' : ' Einträge') })),
          h('span', { class: 'bar big' }, h('span', { class: 'fill ' + maxRisk(s.risk) + ' r' + s.risk })))))
          : h('p', { class: 'muted', text: 'Noch keine betroffenen Systeme erfasst.' }),
        h('p', { class: 'muted', text: 'Quelle: Feld «Betroffene Systeme» und Risiko-Ampel der Einträge.' })),
      h('details', null, h('summary', null, h('span', { class: 'grow', text: 'Gerade aktiv' })), h('div', { id: 'pres', class: 'muted' }),
        h('div', { class: 'stack' }, link('#/kalender', 'Kalender und Freeze-Fenster')))));
  pollPresence('Cockpit ' + r.name, document.getElementById('pres'));
}

/** Archiviertes Release löschen: Vier-Augen. Eine administrierende Person beantragt mit Name und Grund, eine zweite bestätigt. */
function archiveDeleteCard(rid, r, c) {
  const done = (text) => { if (currentRelease === Number(rid)) { currentRelease = null; currentReleaseInfo = null; localStorage.removeItem('rm-release'); }
    toast(text); location.hash = '#/'; };
  const name = h('input', { 'aria-label': 'Name des Release zur Bestätigung', placeholder: r.name, autocomplete: 'off' });
  const p = c.deleteRequest;
  if (p) {
    const mine = p.by.toLowerCase() === me.login.toLowerCase();
    const cancel = h('button', { type: 'button', class: 'btn', text: mine ? 'Antrag zurückziehen' : 'Ablehnen', onclick: async () => {
      try { await api('/api/releases/' + rid + '/delete-request', 'DELETE'); toast(mine ? 'Antrag zurückgezogen.' : 'Löschung abgelehnt.'); cockpitPage(rid); } catch (e) { fail(e); } } });
    return h('section', { class: 'card stack', 'aria-label': 'Löschung beantragt' },
      h('div', { class: 'msg warn', role: 'status' }, h('strong', { text: 'Löschung beantragt. ' }), p.by + ' am ' + dt(p.at) + ': ' + p.reason + ' Bis zur Entscheidung lässt sich das Release nicht ändern.'),
      mine ? h('p', { class: 'muted', text: 'Eine andere administrierende Person muss die Löschung bestätigen.' })
        : h('form', { class: 'stack', onsubmit: async ev => { ev.preventDefault();
            try { await api('/api/releases/' + rid + '/delete-confirm', 'POST', { confirm: name.value }); done('Release «' + r.name + '» gelöscht. Prüfwerte und Audit-Trail bleiben.'); } catch (e) { fail(e); } } },
            note('Löscht das Release mit allen versiegelten Fassungen, PDFs und Nachweisen. Das lässt sich nicht rückgängig machen. Im Archiv bleibt pro Fassung ein Platzhalter mit Prüfwert, damit die Kette prüfbar bleibt.', 'warn'),
            field('Zur Bestätigung den Namen eingeben: ' + r.name, name),
            h('div', { class: 'row' }, h('button', { class: 'btn danger', text: 'Löschung bestätigen' }), cancel)),
      mine ? h('div', null, cancel) : null);
  }
  const reason = h('textarea', { rows: '2', 'aria-label': 'Grund für die Löschung', placeholder: 'Warum wird das Release gelöscht? Mindestens 10 Zeichen, steht im Audit-Trail.' });
  const form = h('form', { class: 'stack', hidden: true, onsubmit: async ev => { ev.preventDefault();
    try { const x = await api('/api/releases/' + rid + '/delete-request', 'POST', { confirm: name.value, reason: reason.value });
      if (x.deleted) done('Release «' + r.name + '» gelöscht (keine zweite administrierende Person vorhanden). Prüfwerte und Audit-Trail bleiben.');
      else { toast('Löschung beantragt. Eine zweite administrierende Person muss bestätigen.'); cockpitPage(rid); } } catch (e) { fail(e); } } },
    note((c.archived ? 'Archivierte Releases sind Nachweise.' : 'Versiegelte Fassungen sind Nachweise.') + ' Löschen braucht eine zweite administrierende Person. Bis sie entscheidet, lässt sich das Release nicht ändern. Im Archiv bleibt pro Fassung ein Platzhalter mit Prüfwert; der Audit-Trail behält Antrag und Bestätigung.', 'warn'),
    field('Grund', reason), field('Zur Bestätigung den Namen eingeben: ' + r.name, name),
    h('div', null, h('button', { class: 'btn danger', text: 'Löschung beantragen' })));
  return h('section', { class: 'card stack', 'aria-label': c.archived ? 'Archiviertes Release löschen' : 'Versiegeltes Release löschen' },
    h('div', { class: 'row' }, h('span', { class: 'muted grow', text: 'Nur für Administrierende, im Vier-Augen-Prinzip.' }),
      h('button', { type: 'button', class: 'btn s', text: (c.archived ? 'Archiviertes Release löschen …' : 'Versiegeltes Release löschen …'), onclick: () => { form.hidden = !form.hidden; if (!form.hidden) reason.focus(); } })),
    form);
}

/** Nachbetrachtung in drei Fragen. Vor dem Archivieren Pflicht; die Lehre erscheint bei späteren Releases derselben Applikation. */
function reviewCard(rid, c) {
  const rv = c.review, edit = !c.archived && (can('Autor') || can('Freigeber'));
  const RESULTS = ['Erfolgreich', 'Mit Problemen', 'Zurückgerollt'];
  const rolled = c.live.live === 'Zurückgerollt';
  let result = rv.result || (rolled ? 'Zurückgerollt' : '');
  const issues = h('textarea', { rows: '3', value: rv.issues || (rolled ? 'Rollback: ' + c.live.rollbackReason : ''), disabled: !edit, placeholder: 'Was lief nicht wie geplant? Störungen, Verzögerungen, Überraschungen.' });
  const lesson = h('textarea', { rows: '2', value: rv.lesson, disabled: !edit, placeholder: 'Eine Lehre für das nächste Mal, z. B. «Migration mit Produktionsmenge testen».' });
  const btns = h('div', { class: 'results', role: 'group', 'aria-label': 'Ergebnis' });
  const draw = () => btns.replaceChildren(...RESULTS.map(x => h('button', { type: 'button', class: 'chip' + (x === result ? ' on' : ''), 'aria-pressed': String(x === result), text: x, disabled: !edit,
    onclick: () => { result = x; draw(); } })));
  draw();
  const save = async (ev) => { ev.preventDefault();
    try { await api('/api/releases/' + rid + '/review', 'PUT', { result, issues: issues.value, lesson: lesson.value }); toast('Nachbetrachtung gespeichert.'); cockpitPage(rid); } catch (e) { fail(e); } };
  return h('form', { class: 'card stack', 'aria-label': 'Nachbetrachtung', onsubmit: save },
    h('div', { class: 'row' }, h('h2', { class: 'grow', text: 'Nachbetrachtung' }),
      rv.at ? h('span', { class: 'muted', text: 'Zuletzt ' + dt(rv.at) + ' von ' + rv.by }) : h('span', { class: 'muted', text: 'Drei Fragen, zwei Minuten. Danach lässt sich das Release archivieren.' })),
    h('div', { class: 'stack tight' }, h('strong', { text: '1 · Ergebnis' }), btns),
    field('2 · Was lief nicht wie geplant?', issues),
    field('3 · Eine Lehre für das nächste Mal', lesson),
    h('p', { class: 'muted', text: 'Die Lehre erscheint im Cockpit jedes späteren Release, das dieselbe Applikation betrifft.' }),
    edit ? h('div', null, h('button', { class: 'btn p', text: 'Nachbetrachtung speichern' })) : null);
}

/** Nach der Nachbetrachtung: neue Versionen der Applikationen des Release in die Applikationsliste übernehmen.
 *  Bekannte Versionen (eingeplante Zielversion) sind vorbelegt und angehakt; für andere verknüpfte Applikationen lässt sich die Version eintragen. */
function versionsCard(rid, r) {
  const box = h('section', { class: 'card stack', 'aria-label': 'Versionen nachführen' }, h('p', { class: 'muted', text: 'Versionen werden geladen …' }));
  api('/api/releases/' + rid + '/versions').then(v => {
    if (!v.ready || !v.rows.length) { box.remove(); return; }
    const title = h('div', { class: 'row' }, h('h2', { class: 'grow', text: 'Versionen in der Applikationsliste nachführen' }));
    if (v.doneAt) {
      box.replaceChildren(title, h('p', { class: 'muted mt0', text: 'Erledigt ' + dt(v.doneAt) + ' von ' + v.doneBy + '. Bei jeder übernommenen Applikation steht «Zuletzt aktualisiert in ' + r.name + '».' }),
        link('#/applikationen', 'Zur Applikationsliste'));
      return;
    }
    const edit = can('Autor') || can('Freigeber');
    const lines = v.rows.map(x => {
      const cb = h('input', { type: 'checkbox', checked: x.known && !x.current, disabled: !edit || x.current, 'aria-label': x.name + ' übernehmen' });
      const inp = h('input', { value: x.current ? x.from : x.to, placeholder: 'neue Version', maxlength: '200', disabled: !edit || x.current, 'aria-label': 'Neue Version von ' + x.name,
        oninput: () => { cb.checked = inp.value.trim().length > 0 && inp.value.trim() !== (x.from || '').trim(); } });
      const row = h('tr', null, h('td', null, cb), h('td', null, h('strong', { text: x.name }), x.customer ? h('div', { class: 'muted', text: x.customer }) : null),
        h('td', { text: x.from || '–' }), h('td', null, inp),
        h('td', { class: 'muted', text: x.current ? 'gilt schon' : x.explicit ? 'beim Verknüpfen festgehalten' : x.known ? 'eingeplant' : 'Version eintragen' }));
      return { x, cb, inp, row };
    });
    const send = async (items) => {
      try { const res = await api('/api/releases/' + rid + '/versions', 'POST', { items });
        toast(res.changed ? res.changed + (res.changed === 1 ? ' Version' : ' Versionen') + ' übernommen.' : 'Erledigt, keine Version geändert.'); cockpitPage(rid); } catch (e) { fail(e); } };
    const take = () => send(lines.filter(l => l.cb.checked && !l.x.current).map(l => ({ appId: l.x.appId, version: l.inp.value.trim() })));
    const auto = can('Administrator') ? h('label', { class: 'checkline', title: 'Gilt für alle Releases: Nach der Nachbetrachtung (erfolgreich oder mit Problemen) werden eingeplante Versionen ohne Rückfrage übernommen.' },
      h('input', { type: 'checkbox', checked: v.auto, onchange: async e => {
        try { await api('/api/settings', 'PUT', { 'Apps:VersionsAuto': e.target.checked ? 'an' : 'aus' }); toast(e.target.checked ? 'Künftig automatisch.' : 'Künftig mit Rückfrage.'); }
        catch (err) { e.target.checked = !e.target.checked; fail(err); } } }), 'Künftig automatisch übernehmen, ohne Rückfrage') : null;
    box.replaceChildren(title,
      h('p', { class: 'muted mt0', text: 'Das Release ist eingeführt. Angehakte Versionen gelten danach in der Applikationsliste, mit «Zuletzt aktualisiert in ' + r.name + '». Steht im Audit-Trail.' }),
      h('div', { class: 'scroll' }, h('table', null, h('thead', null, h('tr', null, ...['', 'Applikation', 'Bisher', 'Neu', ''].map(t => h('th', { text: t })))), h('tbody', null, ...lines.map(l => l.row)))),
      edit ? h('div', { class: 'row wrap' }, h('button', { type: 'button', class: 'btn p', text: 'Übernehmen', onclick: take }),
        h('button', { type: 'button', class: 'btn', text: 'Nichts übernehmen', title: 'Schliesst die Frage ab, ohne eine Version zu ändern.', onclick: async () => { if (await uiConfirm('Nichts übernehmen', 'Keine Version übernehmen und die Frage abschliessen?', { ok: 'Abschliessen' })) send([]); } }),
        h('span', { class: 'grow' }), auto) : h('p', { class: 'muted', text: 'Übernehmen dürfen Autoren oder Freigeber.' }));
  }).catch(() => box.remove());
  return box;
}

// ---------- Kalender ----------
const todayKey = () => { const d = new Date(); return d.getFullYear() + '-' + String(d.getMonth() + 1).padStart(2, '0') + '-' + String(d.getDate()).padStart(2, '0'); };
async function calendarPage(year, month) {
  const now = new Date();
  const y = year || now.getFullYear(), m = month || now.getMonth() + 1;
  const key = y + '-' + String(m).padStart(2, '0');
  const [cal, freezes, rels] = await Promise.all([api('/api/calendar?month=' + key), api('/api/freezes'), api('/api/releases')]);
  const prev = m === 1 ? (y - 1) + '-12' : y + '-' + String(m - 1).padStart(2, '0');
  const next = m === 12 ? (y + 1) + '-01' : y + '-' + String(m + 1).padStart(2, '0');
  const lead = ['Mo', 'Di', 'Mi', 'Do', 'Fr', 'Sa', 'So'].indexOf(cal.days[0].weekday);
  const grid = h('div', { class: 'cal' }, ...['Mo', 'Di', 'Mi', 'Do', 'Fr', 'Sa', 'So'].map(d => h('div', { class: 'wd', text: d })),
    ...Array.from({ length: lead }, () => h('div', { class: 'day out', 'aria-hidden': 'true' })),
    ...cal.days.map(d => h('div', { class: 'day' + (d.freeze ? ' fz' : '') + (d.date === todayKey() ? ' today' : ''), title: d.freeze ? 'Freeze: ' + d.freeze : null },
      h('div', { class: 'row tight' }, h('strong', { text: String(+d.date.slice(8)) }), d.maintenance ? h('span', { class: 'mt', text: 'Wartung' }) : null),
      ...d.events.map(e => e.kind === 'Release'
        ? h('a', { class: 'ev rel' + (e.id === currentRelease ? ' mine' : ''), href: '#/release/' + e.id, text: e.title + (e.customer ? ' · ' + e.customer : '') })
        : h('span', { class: 'ev term', text: e.title })))));
  const relSel = h('select', { 'aria-label': 'Release' }, ...rels.map(r => h('option', { value: r.id, text: r.name + (r.customer ? ' · ' + r.customer : ''), selected: r.id === currentRelease })));
  const date = h('input', { type: 'date', 'aria-label': 'Neues Einführungsdatum' });
  const checks = h('div', { class: 'stack' });
  const check = async () => {
    if (!date.value || !relSel.value) { checks.replaceChildren(h('p', { class: 'muted', text: 'Release und Datum wählen.' })); return; }
    const list = await api('/api/releases/' + relSel.value + '/conflicts?date=' + date.value);
    checks.replaceChildren(...list.map(x => h('div', { class: 'row chk ' + (x.ok ? 'ok' : 'open') }, h('span', { class: 'gi' }, x.ok ? OK_ICON() : OPEN_ICON()), h('span', { text: x.text }))),
      (rels.find(x => String(x.id) === relSel.value) || {}).status === 'Freigegeben' ? note('Dieses Release hat schon ein Go. Ein neues Datum öffnet es wieder; danach braucht es ein neues Go und eine neue Verteilung.', 'warn') : null,
      can('Autor') ? h('div', null, h('button', { type: 'button', class: 'btn p s', text: 'Einführung auf ' + dateCh(date.value) + ' setzen', onclick: async () => {
        try { await api('/api/releases/' + relSel.value + '/planned', 'PUT', { planned: date.value }); toast('Einführung verschoben.'); calendarPage(+date.value.slice(0, 4), +date.value.slice(5, 7)); } catch (e) { fail(e); } } })) : null);
  };
  const syncDate = () => { const r = rels.find(x => String(x.id) === relSel.value); date.value = r && r.planned || ''; check(); };
  relSel.addEventListener('change', syncDate); date.addEventListener('change', check);
  const admin = can('Administrator');
  const fzName = h('input', { 'aria-label': 'Name', placeholder: 'z. B. Jahresende' }), fzStart = h('input', { type: 'date', 'aria-label': 'Beginn' }), fzEnd = h('input', { type: 'date', 'aria-label': 'Ende' });
  const evTitle = h('input', { 'aria-label': 'Termin', placeholder: 'z. B. CAB-Sitzung' }), evDate = h('input', { type: 'date', 'aria-label': 'Datum' });
  setPage(head('Change-Kalender', 'Wann darf das Release live?', 'Freeze-Fenster, Releases aller Kunden und eigene Termine auf einer Fläche. Konflikte meldet die App, bevor jemand sie bemerkt.',
      link('#/kalender/' + prev, '‹ Vormonat'), h('strong', { class: 'month', text: new Date(y, m - 1, 1).toLocaleDateString('de-CH', { month: 'long', year: 'numeric' }) }), link('#/kalender/' + next, 'Nächster Monat ›')),
    h('div', { class: 'two' },
      h('div', { class: 'scroll' }, grid),
      h('aside', { class: 'stack' },
        h('section', { class: 'card stack' }, h('h2', { text: 'Einführung prüfen oder verschieben' }), field('Release', relSel), field('Datum', date), checks),
        h('section', { class: 'card stack' }, h('h2', { text: 'Freeze-Fenster' }),
          freezes.length ? h('ul', { class: 'plain' }, ...freezes.map(f => h('li', { class: 'row' }, h('span', { class: 'grow', text: f.name + ': ' + dateCh(f.start) + ' bis ' + dateCh(f.end) + (f.customer ? ' (nur ' + f.customer + ')' : '') }),
            admin ? h('button', { type: 'button', class: 'btn s', text: 'Entfernen', onclick: async () => { try { await api('/api/freezes/' + f.id, 'DELETE'); calendarPage(y, m); } catch (e) { fail(e); } } }) : null)))
            : h('p', { class: 'muted', text: 'Keine Freeze-Fenster erfasst.' }),
          admin ? h('form', { class: 'stack', onsubmit: async ev => { ev.preventDefault();
            try { await api('/api/freezes', 'POST', { name: fzName.value, start: fzStart.value, end: fzEnd.value }); calendarPage(y, m); } catch (e) { fail(e); } } },
            field('Name', fzName), h('div', { class: 'grid2' }, field('Beginn', fzStart), field('Ende', fzEnd)), h('div', null, h('button', { class: 'btn s', text: 'Freeze-Fenster anlegen' }))) : null),
        admin ? h('section', { class: 'card stack' }, h('h2', { text: 'Termin eintragen' }),
          h('form', { class: 'stack', onsubmit: async ev => { ev.preventDefault();
            try { await api('/api/events', 'POST', { date: evDate.value, title: evTitle.value }); calendarPage(y, m); } catch (e) { fail(e); } } },
            field('Termin', evTitle), field('Datum', evDate), h('div', null, h('button', { class: 'btn s', text: 'Termin anlegen' }))),
          h('p', { class: 'muted', text: 'Wartungstage stellen Sie unter Einstellungen › Kalender ein (jetzt: ' + (cal.maintenanceDays.join(', ') || 'keine') + ').' })) : null)));
  syncDate();
}

// Ein freigegebener Eintrag geht nach einer Änderung zurück in die Prüfung; das soll niemand übersehen.
function savedText(e, r) {
  const back = r && r.status && e.status === 'Freigegeben' && r.status !== e.status;
  if (r && r.status) e.status = r.status;
  return back ? 'Gespeichert. Der Eintrag war freigegeben und geht zurück in die Prüfung.' : 'Gespeichert.';
}

// ---------- Verteilen ----------
let previewAudience = 'fach';
async function distributePage(rid) {
  const [detail, list, cockpit] = await Promise.all([api('/api/releases/' + rid), api('/api/releases/' + rid + '/recipients'), api('/api/releases/' + rid + '/cockpit')]);
  const r = detail.release, sealed = r.status === 'Freigegeben';
  const out = h('div', { class: 'stack' });
  const showLinks = (res, what) => {
    out.replaceChildren(note(what + ': ' + res.sent + '. ' + (res.mailed ? res.mailed + ' per E-Mail verschickt.' : ''), 'ok'),
      res.links.length ? h('div', { class: 'card stack' }, h('h2', { text: 'Persönliche Links zum Weitergeben' }),
        h('p', { class: 'muted', text: 'Es ist kein Mailserver eingerichtet. Diese Links sehen Sie nur jetzt. Jeder Link gilt nur für die genannte Person.' }),
        ...res.links.map(l => h('div', { class: 'row' }, h('strong', { text: l.name }), h('span', { class: 'muted', text: l.email }),
          h('input', { value: l.url, readonly: true, class: 'grow mono', 'aria-label': 'Link für ' + l.name, onfocus: ev => ev.target.select() }),
          h('button', { type: 'button', class: 'btn s', text: 'Kopieren', onclick: () => navigator.clipboard && navigator.clipboard.writeText(l.url).then(() => toast('Kopiert.')) })))) : null);
  };
  const send = async () => { try { const res = await api('/api/releases/' + rid + '/send', 'POST'); await distributePage(rid); showLinks(res, 'Verteilt'); } catch (e) { fail(e); } };
  const remind = async () => { try { const res = await api('/api/releases/' + rid + '/remind', 'POST'); await distributePage(rid); showLinks(res, 'Erinnert'); } catch (e) { fail(e); } };
  const A = { it: 'IT-Betrieb', fach: 'Fachbereich', mgmt: 'Management' };
  const name = h('input', { required: true, 'aria-label': 'Name' }), email = h('input', { type: 'email', required: true, 'aria-label': 'E-Mail' });
  const aud = h('select', { 'aria-label': 'Zielgruppe' }, ...Object.entries(A).map(([k, t]) => h('option', { value: k, text: t })));
  const preview = h('div', { class: 'stack' });
  const drawPreview = async () => {
    const tabs = h('div', { class: 'chips' }, ...Object.entries(A).map(([k, t]) => h('button', { type: 'button', class: 'chip' + (k === previewAudience ? ' on' : ''), text: t, onclick: () => { previewAudience = k; drawPreview(); } })));
    if (!sealed && !detail.seals.length) { preview.replaceChildren(tabs, note('Die Vorschau zeigt die versiegelte Fassung. Erst nach dem Go verfügbar.')); return; }
    try {
      const p = await api('/api/releases/' + rid + '/preview?audience=' + previewAudience);
      preview.replaceChildren(tabs, h('article', { class: 'card stack pubcard' }, h('div', { class: 'muted', text: (p.release.customer || '') + ' · Release-Info für ' + A[previewAudience] }),
        h('h2', { text: p.release.name }), h('p', { class: 'muted', text: 'Einführung ' + (dateCh(p.release.planned) || 'offen') + ' · Fassung ' + p.release.version }),
        ...p.items.map(i => h('section', { class: 'item' }, h('strong', { text: i.title }), h('p', { text: i.text }), i.tech ? h('p', { class: 'mono muted', text: i.tech }) : null)),
        p.items.length ? null : h('p', { class: 'muted', text: 'Keine Einträge für diese Zielgruppe.' }),
        h('div', { class: 'row' }, h('span', { class: 'btn p fake', text: 'Gelesen und verstanden' }), h('span', { class: 'btn fake', text: 'Frage stellen' }))));
    } catch (e) { preview.replaceChildren(tabs, note(e.message)); }
  };
  const groups = Object.entries(A).map(([k, t]) => { const g = list.filter(x => x.audience === k); return [t, g.filter(x => x.ackAt).length, g.length, g.filter(x => x.question).length]; });
  setPage(head('Verteilen · ' + r.name, 'Wer hat es gelesen?', 'Statt PDF im Anhang: Jede Person sieht nur ihre Fassung und bestätigt mit einem Klick. Die Bestätigung ist der Nachweis.',
      can('Autor') ? h('button', { type: 'button', class: 'btn p', text: 'Jetzt verteilen', disabled: !sealed || !list.some(x => !x.sentAt), title: sealed ? '' : 'Erst nach dem Go', onclick: send }) : null,
      can('Autor') ? h('button', { type: 'button', class: 'btn', text: 'Offene erinnern', disabled: !list.some(x => x.sentAt && !x.ackAt), onclick: remind }) : null),
    sealed ? null : note('Verteilen geht erst nach dem Go im Cockpit. Empfänger können Sie schon jetzt erfassen.'),
    out,
    h('div', { class: 'tiles' }, ...groups.map(([t, a, n, q]) => h('div', { class: 'card tile' }, h('div', { class: 'kicker', text: t }), h('div', { class: 'n' }, String(a), h('small', { text: ' / ' + n })),
      h('span', { class: 'bar big' }, h('span', { class: 'fill ' + (n ? 'w' + Math.round(a / n * 4) : 'w0') })), h('div', { class: 'muted', text: q ? q + ' Fragen offen' : 'Keine Fragen' })))),
    announceCard(rid),
    h('div', { class: 'two' },
      h('section', { class: 'card stack' }, h('h2', { text: 'Empfänger' }),
        h('div', { class: 'scroll' }, h('table', null, h('thead', null, h('tr', null, ...['Name', 'Zielgruppe', 'Verteilt', 'Geöffnet', 'Bestätigt', 'Frage', ''].map(t => h('th', { text: t })))),
          h('tbody', null, ...list.map(x => h('tr', null, h('td', null, h('strong', { text: x.name }), h('div', { class: 'muted', text: x.email })), h('td', { text: x.audienceLabel }),
            h('td', { text: dt(x.sentAt) || '–' }), h('td', { text: dt(x.openedAt) || '–' }), h('td', null, x.ackAt ? pill(dt(x.ackAt), 'ok') : pill('offen')),
            h('td', { text: x.question || '–' }),
            h('td', null, can('Autor') ? h('button', { type: 'button', class: 'btn s', text: 'Entfernen', onclick: async () => { try { await api('/api/recipients/' + x.id, 'DELETE'); distributePage(rid); } catch (e) { fail(e); } } }) : null)))),
          ...(list.length ? [] : [h('tbody', null, h('tr', null, h('td', { colspan: '7', class: 'muted', text: 'Noch keine Empfänger.' })))]))),
        can('Autor') ? h('form', { class: 'row', onsubmit: async ev => { ev.preventDefault();
          try { await api('/api/releases/' + rid + '/recipients', 'POST', { name: name.value, email: email.value, audience: aud.value }); distributePage(rid); } catch (e) { fail(e); } } },
          h('div', { class: 'grow' }, field('Name', name)), h('div', { class: 'grow' }, field('E-Mail', email)), field('Zielgruppe', aud), h('button', { class: 'btn', text: 'Hinzufügen' })) : null),
      h('aside', { class: 'stack' }, h('h2', { text: 'Vorschau für Empfänger' }), preview)));
  drawPreview();
  const headEl = main().querySelector('.head');
  if (headEl && !simple()) headEl.after(releaseFlow(rid, cockpit, detail, null, true));
}

// ---------- Go-Live-Tag ----------
/** Ablaufplan mit Uhrzeit und Person, Point of no Return, Rollback-Entscheid und Hypercare. */
async function goLivePage(rid) {
  const [detail, g] = await Promise.all([api('/api/releases/' + rid), api('/api/releases/' + rid + '/live')]);
  const r = detail.release, L = g.live, state = L.live, sealed = r.status === 'Freigegeben';
  const lead = can('Autor') || can('Freigeber'), editable = can('Autor') && state !== 'Läuft';
  const reload = () => goLivePage(rid);
  const call = async (url, method, body, msg) => { try { await api(url, method || 'POST', body); if (msg) toast(msg); reload(); } catch (e) { fail(e); } };
  const STATE = { '': ['Geplant', ''], 'Läuft': ['Läuft', 'warn'], 'Abgeschlossen': ['Abgeschlossen', 'ok'], 'Zurückgerollt': ['Zurückgerollt', 'bad'] };

  // Ablauf: bearbeiten, solange er nicht läuft; sonst abhaken.
  let rows = g.steps.map(s => ({ ...s }));
  const list = h('div', { class: 'stack' });
  const ponrLine = () => h('div', { class: 'ponr', role: 'separator', text: 'Point of no Return · ab hier ist ein Rollback nur mit Datenverlust oder gar nicht möglich' });
  const drawEdit = () => {
    list.replaceChildren(
      ...rows.map((s, i) => h('div', { class: 'steprow' },
        h('input', { type: 'time', value: s.time, 'aria-label': 'Uhrzeit Schritt ' + (i + 1), oninput: ev => { s.time = ev.target.value; } }),
        h('input', { class: 'grow', value: s.title, placeholder: 'Was passiert?', 'aria-label': 'Schritt ' + (i + 1), oninput: ev => { s.title = ev.target.value; } }),
        h('input', { value: s.who, placeholder: 'Wer?', 'aria-label': 'Verantwortlich Schritt ' + (i + 1), oninput: ev => { s.who = ev.target.value; } }),
        h('label', { class: 'switch', title: 'Point of no Return liegt vor diesem Schritt' }, h('input', { type: 'radio', name: 'ponr', checked: s.ponr, onchange: () => { rows.forEach(x => { x.ponr = x === s; }); } }), h('span', { text: 'PoNR' })),
        h('button', { type: 'button', class: 'btn s', text: 'Entfernen', 'aria-label': 'Schritt ' + (i + 1) + ' entfernen', onclick: () => { rows.splice(i, 1); drawEdit(); } }))),
      rows.length ? null : h('p', { class: 'muted', text: 'Noch kein Ablauf. Erfassen Sie die Schritte des Einführungstags mit Uhrzeit und verantwortlicher Person.' }),
      h('div', { class: 'row' },
        h('button', { type: 'button', class: 'btn', text: 'Schritt hinzufügen', onclick: () => { rows.push({ time: rows.length ? rows[rows.length - 1].time : '06:00', title: '', who: '', ponr: false }); drawEdit(); } }),
        rows.some(x => x.ponr) ? h('button', { type: 'button', class: 'btn', text: 'PoNR entfernen', onclick: () => { rows.forEach(x => { x.ponr = false; }); drawEdit(); } }) : null,
        h('span', { class: 'grow' }),
        g.template && !g.steps.length ? h('button', { type: 'button', class: 'btn', text: 'Ablauf aus «' + g.template.name + '» übernehmen', onclick: () => call('/api/releases/' + rid + '/live/copy', 'POST', { from: g.template.id }, 'Ablauf übernommen.') }) : null,
        h('button', { type: 'button', class: 'btn p', text: 'Ablauf speichern', onclick: () => call('/api/releases/' + rid + '/live/steps', 'PUT', { steps: rows.map(x => ({ time: x.time, title: x.title, who: x.who, ponr: !!x.ponr })) }, 'Ablauf gespeichert.') })));
  };
  const drawRun = () => {
    const next = g.steps.find(s => !s.doneAt);
    list.replaceChildren(h('ol', { class: 'plain steps' }, ...g.steps.flatMap(s => [s.ponr ? ponrLine() : null,
      h('li', { class: 'steprun' + (s.doneAt ? ' done' : '') + (state === 'Zurückgerollt' && !s.doneAt ? ' dim' : '') },
        h('span', { class: 'time', text: s.time }),
        h('div', { class: 'grow' }, h('strong', { text: s.title }), s.who ? h('div', { class: 'muted', text: s.who }) : null),
        s.doneAt ? h('span', { class: 'okt', text: 'erledigt ' + dt(s.doneAt) + ' · ' + s.doneBy }) : null,
        state === 'Läuft' && lead && next && next.id === s.id ? h('button', { type: 'button', class: 'btn s p', text: 'Erledigt', onclick: () => call('/api/releases/' + rid + '/live/steps/' + s.id + '/done') }) : null)])));
  };
  if (editable && state === '') drawEdit(); else drawRun();

  // Entscheid
  const reason = h('textarea', { rows: '2', 'aria-label': 'Grund für den Rollback', placeholder: 'Was ist passiert? Pflicht, steht im Audit-Trail und in der Nachbetrachtung.' });
  const decide = state === 'Läuft' && lead ? h('section', { class: 'card stack' }, h('h2', { text: 'Entscheid' }),
      g.pastPonr ? note('Der Point of no Return ist überschritten. Ein Rollback ist jetzt riskant; prüfen Sie den Fix-Forward-Plan.', 'warn')
        : h('p', { class: 'muted', text: 'Geht etwas schief, löst die Leitung den Rollback aus. Empfänger sehen den Status sofort.' }),
      field('Grund', reason),
      h('div', null, h('button', { type: 'button', class: 'btn danger', text: 'Rollback auslösen', onclick: async () => { try { const r = await api('/api/releases/' + rid + '/live/rollback', 'POST', { reason: reason.value }); toast(r && r.unknown && r.unknown.length ? 'Rollback festgehalten. Version nicht zurückgesetzt, bitte in der Applikationsliste prüfen: ' + r.unknown.join(', ') : 'Rollback festgehalten.'); reload(); } catch (e) { fail(e); } } })))
    : state === 'Zurückgerollt' ? h('section', { class: 'card stack' }, h('h2', { text: 'Entscheid' }), note('Rollback ' + dt(L.endedAt) + ': ' + L.rollbackReason, 'bad'),
      h('p', { class: 'muted', text: 'Für einen neuen Versuch im Kalender einen neuen Termin wählen. Danach braucht es ein neues Go.' }))
    : null;

  // Hypercare
  const until = h('input', { type: 'date', value: L.hypercareUntil, disabled: !can('Autor'), 'aria-label': 'Hypercare bis' });
  const contact = h('input', { value: L.hypercareContact, disabled: !can('Autor'), placeholder: 'z. B. S. Brunner, Pikett 044 000 00 00', 'aria-label': 'Ansprechperson' });
  const hyper = h('section', { class: 'card stack' }, h('h2', { text: 'Hypercare' }),
    h('p', { class: 'muted', text: 'Erhöhte Bereitschaft nach der Einführung. Empfänger sehen die Ansprechperson auf ihrer Seite.' }),
    field('Bis', until), field('Ansprechperson', contact),
    can('Autor') ? h('div', null, h('button', { type: 'button', class: 'btn', text: 'Speichern', onclick: () => call('/api/releases/' + rid + '/live/hypercare', 'PUT', { until: until.value, contact: contact.value }, 'Gespeichert.') })) : null);

  const pub = { 'Läuft': ['Wartung läuft', 'Die Einführung läuft. Einzelne Systeme sind in dieser Zeit nicht verfügbar.'], 'Abgeschlossen': ['Einführung abgeschlossen', 'Alle Systeme sind wieder verfügbar.'],
    'Zurückgerollt': ['Einführung verschoben', 'Der bisherige Stand läuft wieder. Ein neuer Termin folgt.'] }[state];
  const [label, kind] = STATE[state] || STATE[''];
  const done = g.steps.filter(s => s.doneAt).length;
  setPage(head('Go-Live · ' + r.name, 'Der Einführungstag', 'Ablauf abhaken, bei Problemen den Rollback entscheiden, danach Hypercare. Jeder Schritt steht mit Zeit und Person im Audit-Trail.',
      kind ? pill(label, kind) : pill(label),
      state === '' && lead ? h('button', { type: 'button', class: 'btn p', text: 'Go-Live starten', disabled: !sealed || !g.steps.length,
        title: !sealed ? 'Erst nach dem Go' : !g.steps.length ? 'Zuerst den Ablauf erfassen' : '', onclick: () => call('/api/releases/' + rid + '/live/start', 'POST', null, 'Go-Live gestartet.') }) : null),
    sealed || state ? null : note('Den Ablauf können Sie schon planen. Starten lässt sich der Go-Live erst nach dem Go im Cockpit.'),
    h('div', { class: 'two' },
      h('section', { class: 'card stack' }, h('div', { class: 'row' }, h('h2', { class: 'grow', text: 'Ablauf' }),
        g.steps.length ? h('span', { class: 'muted', text: done + ' von ' + g.steps.length + ' erledigt' }) : null), list),
      h('div', { class: 'stack' }, decide, hyper,
        h('section', { class: 'card stack' }, h('h2', { text: 'Das sehen Betroffene' }),
          pub ? h('div', { class: 'lesson' }, h('strong', { text: pub[0] }), h('div', { text: pub[1] })) : h('p', { class: 'muted', text: 'Sobald der Go-Live startet, zeigt der persönliche Link der Empfänger den aktuellen Stand.' })))));
  addFlow(rid, detail);
}

// ---------- Vorankündigung ----------
let announceAudience = 'fach';
/** Wartungsfenster und automatische Vorankündigung 7 und 1 Tag vorher. Der Text entsteht aus den Daten des Release. */
function announceCard(rid) {
  const box = h('section', { class: 'card stack', 'aria-label': 'Vorankündigung' }, h('h2', { text: 'Vorankündigung' }), h('p', { class: 'muted', text: 'Wird geladen …' }));
  const draw = async () => {
    let g; try { g = await api('/api/releases/' + rid + '/golive'); } catch (e) { box.replaceChildren(h('h2', { text: 'Vorankündigung' }), note(e.message)); return; }
    const edit = can('Autor');
    const from = h('input', { type: 'time', value: g.windowFrom, disabled: !edit, 'aria-label': 'Fenster von' });
    const to = h('input', { type: 'time', value: g.windowTo, disabled: !edit, 'aria-label': 'Fenster bis' });
    const days = new Set(g.announce);
    const save = async () => { try { await api('/api/releases/' + rid + '/golive', 'PUT', { windowFrom: from.value, windowTo: to.value, announce: [...days] }); toast('Gespeichert.'); draw(); } catch (e) { fail(e); } };
    const sw = (d, label) => h('label', { class: 'switch' }, h('input', { type: 'checkbox', checked: days.has(d), disabled: !edit,
      onchange: ev => { ev.target.checked ? days.add(d) : days.delete(d); save(); } }), h('span', { text: label }));
    const total = Object.values(g.recipients).reduce((a, b) => a + b, 0);
    const A = { it: 'IT-Betrieb', fach: 'Fachbereich', mgmt: 'Management' };
    const mail = g.preview[announceAudience];
    const KIND = (k) => k === 'Korrektur' ? 'Terminänderung' : k.replace('T-', '') + (k === 'T-1' ? ' Tag vorher' : ' Tage vorher');
    box.replaceChildren(
      h('div', { class: 'row' }, h('h2', { class: 'grow', text: 'Vorankündigung' }), h('span', { class: 'muted', text: g.when })),
      g.waiting && g.announce.length ? note('Die Vorankündigung wartet: ' + g.waiting + (g.waiting === 1 ? ' Vorschlag des Autopiloten ist' : ' Vorschläge des Autopiloten sind') + ' noch nicht bestätigt. Unbestätigtes geht nicht an Kunden.') : null,
      h('p', { class: 'muted', text: 'Betroffene erfahren vorher, wann was nicht verfügbar ist. Den Text baut die App aus Datum, Fenster, erwarteter Unterbrechung und den Einträgen. Verschiebt sich der Termin, geht automatisch eine Korrektur an alle, die schon informiert sind.' }),
      h('div', { class: 'two even' },
        h('div', { class: 'stack' },
          h('div', { class: 'row' }, field('Wartungsfenster von', from), field('bis', to), edit ? h('button', { type: 'button', class: 'btn', text: 'Fenster speichern', onclick: save }) : null),
          h('div', { class: 'stack tight' }, sw(7, '7 Tage vorher ankündigen'), sw(1, '1 Tag vorher ankündigen')),
          !g.mail ? note('Es ist kein Mailserver eingerichtet. Die App verschickt nichts; kopieren Sie den Text rechts bei Bedarf selbst.', 'warn')
            : !total ? note('Noch keine Empfänger erfasst. Die Ankündigung geht an alle Empfänger unten.', 'warn')
            : h('p', { class: 'muted', text: days.size ? 'Geht an ' + total + ' Empfänger.' : 'Ausgeschaltet.' }),
          g.sent.length ? h('ul', { class: 'plain' }, ...g.sent.map(x => h('li', { text: dt(x.ts) + ' · ' + KIND(x.kind) + ' für ' + dateCh(x.planned) + ' · ' + x.sent + ' Empfänger' }))) : null),
        h('div', { class: 'stack' },
          h('div', { class: 'chips', role: 'group', 'aria-label': 'Vorschau für' }, ...Object.entries(A).map(([k, t]) => h('button', { type: 'button', class: 'chip' + (k === announceAudience ? ' on' : ''),
            'aria-pressed': String(k === announceAudience), text: t, onclick: () => { announceAudience = k; draw(); } }))),
          h('article', { class: 'card stack pubcard' }, h('strong', { text: mail.subject }), h('div', { class: 'pre', text: mail.body })))));
  };
  draw();
  return box;
}

// ---------- Prüfer-Modus ----------
async function auditorPage(rid) {
  const detail = await api('/api/releases/' + rid);
  const r = detail.release;
  const res = h('div');
  const verify = async () => {
    const v = await api('/api/verify');
    const bad = v.seals.filter(s => !s.ok);
    res.replaceChildren(note((v.audit.ok ? 'Audit-Trail intakt: ' + v.audit.count + ' Einträge. ' : 'Audit-Trail gebrochen bei Eintrag ' + v.audit.brokenAt + '. ') +
      (bad.length ? 'Verändert: Fassung ' + bad.map(s => '#' + s.id).join(', ') : 'Alle ' + v.seals.length + ' versiegelten Fassungen stimmen.'), v.audit.ok && !bad.length ? 'ok' : 'bad'));
  };
  const links = h('div', { class: 'stack' });
  const drawLinks = async () => {
    if (!can('Administrator')) { links.replaceChildren(h('p', { class: 'muted', text: 'Prüfer-Links erstellen Administratoren.' })); return; }
    const list = await api('/api/auditor-links');
    const name = h('input', { required: true, 'aria-label': 'Name des Prüfers', placeholder: 'z. B. K. Schmid, Revision' });
    const days = h('input', { type: 'number', min: '1', max: '90', value: '30', 'aria-label': 'Laufzeit in Tagen' });
    const customers = [...new Set((await api('/api/releases')).map(x => x.customer).filter(Boolean))].sort();
    const cust = h('select', { 'aria-label': 'Kunde' }, ...customers.map(c => h('option', { value: c, text: c, selected: c === r.customer })));
    const fresh = h('div');
    links.replaceChildren(
      list.length ? h('ul', { class: 'plain' }, ...list.map(l => h('li', { class: 'row' }, h('strong', { text: l.name }), h('span', { text: l.customer }),
        h('span', { class: 'muted grow', text: l.active ? 'gültig bis ' + dt(l.expires) : l.revokedAt ? 'widerrufen ' + dt(l.revokedAt) : 'abgelaufen' }),
        l.active ? h('button', { type: 'button', class: 'btn s', text: 'Widerrufen', onclick: async () => { try { await api('/api/auditor-links/' + l.id, 'DELETE'); drawLinks(); } catch (e) { fail(e); } } }) : null)))
        : h('p', { class: 'muted', text: 'Noch keine Prüfer-Links.' }),
      h('form', { class: 'stack', onsubmit: async ev => { ev.preventDefault();
        try { const x = await api('/api/auditor-links', 'POST', { name: name.value, days: Number(days.value), customer: cust.value }); await drawLinks();
          links.append(h('div', { class: 'card stack' }, h('strong', { text: 'Link für ' + name.value + ' (nur jetzt sichtbar)' }),
            h('input', { value: x.url, readonly: true, class: 'mono', 'aria-label': 'Prüfer-Link', onfocus: e => e.target.select() }))); } catch (e) { fail(e); } } },
        field('Prüfer', name), field('Kunde (der Prüfer sieht nur dessen Releases)', cust), field('Tage gültig (höchstens 90)', days), h('div', null, h('button', { class: 'btn', text: 'Link erstellen' }))), fresh);
  };
  setPage(head('Prüfer-Modus · ' + r.name, 'Alles, was die Revision sehen will', 'Siegel prüfen, Nachweis-Paket herunterladen, frühere Stände ansehen. Externe Prüfer erhalten einen zeitlich begrenzten Lese-Link.',
      h('button', { type: 'button', class: 'btn p', text: 'Siegel und Kette prüfen', onclick: verify }),
      !canAudit() ? null : detail.seals.length ? h('a', { class: 'btn', href: '/api/releases/' + rid + '/evidence', text: 'Nachweis-Paket (ZIP)' }) : h('span', { class: 'btn fake', title: 'Erst nach dem Go', text: 'Nachweis-Paket (nach dem Go)' })),
    res,
    h('div', { class: 'two' },
      timeTravel(h, (ts) => api('/api/releases/' + rid + '/at?ts=' + encodeURIComponent(ts)), dt),
      h('aside', { class: 'stack' },
        h('section', { class: 'card stack' }, h('h2', { text: 'Inhalt des Nachweis-Pakets' }), h('ul', { class: 'plain dots' },
          ...['Versiegelter Stand als JSON, eingefroren beim Go', 'Release Notes je Zielgruppe (HTML)', 'Audit-Trail als CSV mit Prüfwert pro Zeile', 'Freigaben mit Namen, Zeit und Prüfwert',
            'Kenntnisnahmen der Empfänger', 'Verlauf jeder Änderung an den Einträgen', 'SHA256SUMS.txt zum unabhängigen Nachrechnen'].map(t => h('li', { text: t })))),
        h('section', { class: 'card stack' }, h('h2', { text: 'Zugang für Prüfer' }), links))),
    h('section', { class: 'card stack' }, h('h2', null, 'Zuordnung zu Anforderungen ', h('span', { class: 'muted', text: '· Vorschlag, von Compliance zu bestätigen' })),
      h('div', { class: 'scroll' }, h('table', null, h('thead', null, h('tr', null, h('th', { text: 'Anforderung' }), h('th', { text: 'Was im Tool den Nachweis liefert' }))),
        h('tbody', null, ...[['ISO/IEC 27001:2022, Anhang A 8.32 Änderungssteuerung', 'Gates, Vier-Augen-Freigabe, Audit-Trail, Ticket-Verknüpfung'],
          ['ISO/IEC 27001:2022, Anhang A 5.37 Dokumentierte Betriebsabläufe', 'Versionierte Release Notes je Zielgruppe, versiegeltes Archiv'],
          ['FINMA-Rundschreiben 2023/1, IKT-Risiken (Änderungen an IKT-Systemen)', 'Risiko-Ampel, getesteter Rollback als Gate, Kenntnisnahme der Bank']]
          .map(([a, b]) => h('tr', null, h('td', { text: a }), h('td', { text: b }))))))));
  drawLinks();
}

// ---------- Befehlspalette (Strg K) ----------
let paletteItems = [], paletteSel = 0;
async function openPalette() {
  if (!me) return;
  const box = document.getElementById('palette');
  const input = h('input', { 'aria-label': 'Suchen oder Befehl', placeholder: 'Release, Eintrag oder Befehl suchen …', autocomplete: 'off' });
  const list = h('ul', { class: 'pallist', role: 'listbox' });
  const base = [
    ['Seite', 'Alle Releases', '#/'], ['Seite', 'Kalender und Freeze-Fenster', '#/kalender'], ['Seite', 'Applikationen', '#/applikationen'], ['Seite', 'Listen', '#/listen'], ['Seite', 'Changes', '#/heat'], ['Seite', 'Incidents', '#/heat/incidents'], ['Seite', 'Excel oder Word importieren', '#/applikationen/import'], ['Seite', 'Import', '#/import'], ['Seite', 'Archiv', '#/archiv'],
    ['Seite', 'Anleitung', '#/hilfe']].concat(canAudit() ? [['Seite', 'Audit-Trail', '#/audit']] : []).concat([['Seite', 'Einstellungen', '#/einstellungen']]);
  if (currentRelease && simple()) base.unshift(['Aktion', 'Release öffnen', '#/release/' + currentRelease]);
  else if (currentRelease) base.unshift(['Aktion', 'Cockpit öffnen', '#/release/' + currentRelease], ['Aktion', 'Board öffnen', '#/board/' + currentRelease],
    ['Aktion', 'Verteilen und Kenntnisnahme', '#/verteilen/' + currentRelease], ['Aktion', 'Prüfer-Modus und Nachweis-Paket', '#/pruefer/' + currentRelease],
    ['Aktion', 'Änderungen seit der letzten Freigabe', '#/diff/' + currentRelease]);
  paletteItems = base.map(([k, t, href]) => ({ kind: k, text: t, href }));
  const draw = () => {
    const q = input.value.toLowerCase().trim();
    const found = paletteItems.filter(i => !q || i.text.toLowerCase().includes(q) || i.kind.toLowerCase().includes(q)).slice(0, 12);
    paletteSel = Math.min(paletteSel, Math.max(0, found.length - 1));
    list.replaceChildren(...found.map((i, n) => h('li', { role: 'option', 'aria-selected': String(n === paletteSel) },
      h('a', { href: i.href, class: 'palitem' + (n === paletteSel ? ' on' : '') }, h('span', { class: 'k', text: i.kind }), h('span', { text: i.text })))));
    if (!found.length) list.append(h('li', { class: 'muted pad', text: 'Nichts gefunden.' }));
    return found;
  };
  input.addEventListener('input', () => { paletteSel = 0; draw(); });
  input.addEventListener('keydown', ev => {
    const found = draw();
    if (ev.key === 'ArrowDown') { paletteSel = Math.min(found.length - 1, paletteSel + 1); draw(); ev.preventDefault(); }
    else if (ev.key === 'ArrowUp') { paletteSel = Math.max(0, paletteSel - 1); draw(); ev.preventDefault(); }
    else if (ev.key === 'Enter' && found[paletteSel]) { location.hash = found[paletteSel].href; closePalette(); ev.preventDefault(); }
  });
  box.replaceChildren(h('div', { class: 'palbg', onclick: closePalette }),
    h('div', { class: 'pal', role: 'dialog', 'aria-modal': 'true', 'aria-label': 'Befehlspalette' }, h('div', { class: 'row' }, input, h('button', { type: 'button', class: 'btn s', text: 'Esc', onclick: closePalette })), list));
  box.hidden = false; draw(); input.focus();
  try {
    const rels = await api('/api/releases');
    paletteItems = paletteItems.concat(rels.map(r => ({ kind: 'Release', text: r.name + (r.customer ? ' · ' + r.customer : ''), href: '#/release/' + r.id })));
    if (currentRelease) { const d = await api('/api/releases/' + currentRelease);
      paletteItems = paletteItems.concat(d.entries.map(e => ({ kind: 'Eintrag', text: e.title || '(ohne Titel)', href: '#/board/' + currentRelease + '/' + e.id }))); }
    const apps = await api('/api/apps');
    paletteItems = paletteItems.concat(apps.map(a => ({ kind: 'Applikation', text: a.name + (a.customer ? ' · ' + a.customer : ''), href: '#/applikationen/' + a.id })));
    const lists = await api('/api/lists');
    paletteItems = paletteItems.concat(lists.map(l => ({ kind: l.kind === 'Formular' ? 'Formular' : 'Liste', text: l.name, href: '#/listen/' + l.id })));
    if (!box.hidden) draw();
  } catch { /* Palette funktioniert auch ohne */ }
}
function closePalette() { const b = document.getElementById('palette'); if (b) { b.hidden = true; b.replaceChildren(); } }
document.addEventListener('keydown', ev => {
  if ((ev.ctrlKey || ev.metaKey) && ev.key.toLowerCase() === 'k') { ev.preventDefault(); document.getElementById('palette').hidden ? openPalette() : closePalette(); }
  else if (ev.key === 'Escape' && !document.getElementById('palette').hidden) closePalette();
});

// ---------- Vollständigkeit und Freigabe ----------
async function checkPage(rid) {
  const data = await api('/api/releases/' + rid);
  const r = data.release, es = data.entries;
  const open = es.reduce((a, e) => a + e.gaps.length, 0), notApproved = es.filter(e => e.status !== 'Freigegeben').length;
  const isAuthor = data.authors.some(a => a.toLowerCase() === me.login.toLowerCase());
  let why = '';
  if (!can('Freigeber')) why = 'Freigeben dürfen nur Personen mit der Rolle Freigeber.';
  else if (isAuthor && data.authorRule === 'Streng') why = 'Sie haben an diesem Release mitgeschrieben. Freigeben muss eine andere Person.';
  else if (!es.length) why = 'Das Release hat noch keine Einträge.';
  else if (open) why = 'Es fehlt noch: ' + es.filter(e => e.gaps.length).map(e => (e.title || '(ohne Titel)') + ' (' + e.gaps.join(', ') + ')').join('; ') + '.';
  else if (notApproved) why = 'Auf dem Board noch nicht freigegeben: ' + es.filter(e => e.status !== 'Freigegeben').map(e => (e.title || '(ohne Titel)') + ' (' + e.status + ')').join('; ') + '.';
  const cell = (ok, t) => h('td', null, pill(ok ? t : 'Fehlt', ok ? 'ok' : 'bad'));
  const exception = isAuthor && data.authorRule !== 'Streng';
  const reasonBox = exception ? h('textarea', { rows: 2, placeholder: 'Warum geben Sie als Mitautor selbst frei? Mindestens 10 Zeichen.' }) : null;
  const approve = async () => { try { const s = await api('/api/releases/' + rid + '/approve', 'POST', { reason: reasonBox ? reasonBox.value : '' }); toast('Freigegeben und versiegelt als ' + s.version + '. Prüfwert ' + s.hash.slice(0, 16) + '…'); checkPage(rid); } catch (e) { fail(e); } };
  setPage(head('Freigabe · ' + r.name, 'Vollständigkeit und Freigabe', 'Erst wenn nichts mehr fehlt, kann eine zweite Person im Vier-Augen-Prinzip freigeben.', link('#/release/' + rid, 'Zurück zum Cockpit')),
    h('div', { class: 'tiles' }, ...[['Einträge', es.length], ['Vollständig', es.filter(e => !e.gaps.length).length], ['Offene Punkte', open], ['Hohes Risiko', es.filter(e => e.risk === 'Hoch').length]]
      .map(([l, n]) => h('div', { class: 'card tile' }, h('div', { class: 'kicker', text: l }), h('div', { class: 'n', text: n })))),
    h('div', { class: 'card stack' }, h('div', { class: 'scroll' }, h('table', null,
      h('thead', null, h('tr', null, ...['Eintrag', 'Status', 'Ticket', 'Testnachweis', 'Verantwortlich', 'Rollback', 'Risiko'].map(t => h('th', { text: t })))),
      h('tbody', null, ...es.map(e => h('tr', null, h('td', null, h('a', { href: '#/eintrag/' + e.id, text: e.title || '(ohne Titel)' })), h('td', null, statusPill(e.status)),
        cell(e.reference, e.reference), cell(e.testEvidence, 'Vorhanden'), cell(e.owner, e.owner), cell(e.rollback, e.rollback), h('td', null, riskPill(e.risk)))))))),
    exception && !why ? h('div', { class: 'card stack' }, h('p', null, pill('Ausnahme vom Vier-Augen-Prinzip', 'warn'), ' ',
      h('span', { text: data.authorRule === 'Aus' ? 'Sie haben mitgeschrieben. Die Regel ist ausgeschaltet; die Ausnahme wird im Siegel und im Audit-Trail vermerkt.'
        : 'Sie haben mitgeschrieben. Eine Freigabe ist nur mit Begründung möglich; sie steht im Siegel und im Audit-Trail.' })),
      data.authorRule === 'Aus' ? field('Begründung (freiwillig)', reasonBox) : field('Begründung', reasonBox)) : null,
    h('div', { class: 'card row' }, h('button', { type: 'button', class: 'btn p', text: 'Freigeben und versiegeln', disabled: !!why, onclick: approve }),
      h('span', { text: why || 'Alles bereit. Die Freigabe friert diese Fassung ein und versiegelt sie mit einem SHA-256-Prüfwert.' })),
    data.seals.length ? h('div', { class: 'card stack' }, h('h2', { text: 'Bisherige Freigaben' }), ...data.seals.map(s => h('div', { class: 'row' }, pill(s.version, 's-Freigegeben'),
      h('span', { text: dt(s.ts) + ' durch ' + s.approvedBy }), h('span', { class: 'mono', text: s.hash.slice(0, 24) + '…' })))) : null);
}

// ---------- Release-Diff ----------
async function diffPage(rid, base) {
  const r = (await api('/api/releases/' + rid)).release;
  base = base || 'sealed';
  const d = await api('/api/releases/' + rid + '/diff?base=' + base);
  const only = h('input', { type: 'checkbox', checked: true });
  const list = h('div', { class: 'stack' });
  const K = { 'Neu': 'ok', 'Geändert': 'warn', 'Entfernt': 'bad', 'Unverändert': '' };
  const draw = () => list.replaceChildren(...d.rows.filter(x => !only.checked || x.kind !== 'Unverändert').map(x => h('article', { class: 'card stack' },
    h('div', { class: 'row' }, pill(x.kind, K[x.kind]), h('strong', { text: x.title }), x.reference ? h('span', { class: 'muted', text: 'Ticket ' + x.reference }) : null),
    x.kind === 'Geändert' || x.kind === 'Entfernt' ? h('div', { class: 'diff-old' }, h('span', { class: 'sr', text: 'Vorher: ' }), h('del', { text: x.old || '(leer)' })) : null,
    x.kind === 'Geändert' || x.kind === 'Neu' ? h('div', { class: 'diff-new' }, h('span', { class: 'sr', text: 'Jetzt: ' }), x.new || '(leer)') : null,
    x.fields.length ? h('div', { class: 'muted', text: 'Geändert: ' + x.fields.join(', ') }) : null)));
  only.addEventListener('change', draw);
  const sel = h('select', { onchange: ev => diffPage(rid, ev.target.value) },
    h('option', { value: 'sealed', text: 'Letzte freigegebene Fassung dieses Release', selected: base === 'sealed' }),
    h('option', { value: 'previous', text: 'Letztes freigegebenes Release von ' + (r.customer || 'diesem Kunden'), selected: base === 'previous' }));
  const count = k => d.rows.filter(x => x.kind === k).length;
  setPage(head(r.customer + ' · ' + r.name, 'Was hat sich geändert?', d.baseLabel ? 'Verglichen mit ' + d.baseLabel + '.' : 'Es gibt noch keine freigegebene Fassung zum Vergleich. Alle Einträge gelten als neu.', link('#/board/' + rid, 'Zurück zum Board')),
    h('div', { class: 'card row' }, h('div', { class: 'grow' }, field('Vergleichen mit', sel)),
      ...['Neu', 'Geändert', 'Entfernt'].map(k => pill(count(k) + ' ' + k.toLowerCase(), K[k])),
      h('label', { class: 'row' }, only, 'Nur Änderungen zeigen')), list);
  draw();
}

// ---------- Zielgruppen ----------
async function audiencePage(rid, tab) {
  const data = await api('/api/releases/' + rid);
  const r = data.release, es = data.entries;
  tab = tab || 'it';
  const A = { it: ['IT-Fassung', 'Technische Details, betroffene Systeme und Risiko. Für Betrieb und Umsysteme der Bank.'],
    fach: ['Fachfassung für die Bank', 'Verständlicher Text ohne Technik: was sich für Mitarbeitende und Kunden der Bank ändert.'],
    mgmt: ['Management-Kurzfassung', 'Kennzahlen und nur Einträge mit Risiko Mittel oder Hoch sowie Breaking Changes.'] };
  const list = tab === 'mgmt' ? es.filter(e => e.risk === 'Mittel' || e.risk === 'Hoch' || e.category === 'Breaking Change') : es;
  const tabs = [['it', 'IT'], ['fach', 'Fachbereich'], ['mgmt', 'Management']];
  setPage(head(r.customer + ' · ' + r.name, 'Zielgruppen-Ansichten', 'Ein Board, drei Fassungen. Mit «Drucken» als PDF speichern.',
      link('#/board/' + rid, 'Zurück zum Board'), h('button', { type: 'button', class: 'btn', text: 'Drucken', onclick: () => print() })),
    h('div', { class: 'chips noprint', role: 'tablist', 'aria-label': 'Zielgruppe' }, ...tabs.map(([k, t]) =>
      h('button', { type: 'button', role: 'tab', 'aria-selected': String(k === tab), class: 'chip' + (k === tab ? ' on' : ''), text: t, onclick: () => audiencePage(rid, k) }))),
    h('div', { class: 'two' },
      h('section', { class: 'card doc stack' },
        h('div', null, h('div', { class: 'kicker', text: A[tab][0] }), h('h2', { text: 'Release Notes ' + r.name }), h('p', { class: 'muted', text: (r.customer ? r.customer + ' · ' : '') + 'Einführung ' + (dateCh(r.planned) || 'offen') + ' · ' + r.version })),
        tab === 'mgmt' ? h('div', { class: 'tiles' }, ...[['Einträge', es.length], ['Hohes Risiko', es.filter(e => e.risk === 'Hoch').length], ['Breaking Changes', es.filter(e => e.category === 'Breaking Change').length]]
          .map(([l, n]) => h('div', { class: 'tile' }, h('div', { class: 'kicker', text: l }), h('div', { class: 'n', text: n })))) : null,
        ...list.map(e => h('div', { class: 'item' },
          h('div', { class: 'row' }, catPill(e.category), h('strong', { text: e.title }), tab !== 'fach' ? riskPill(e.risk) : null),
          tab === 'it' ? h('p', { text: e.description }) : null,
          tab === 'fach' ? h('p', { text: e.textBusiness || e.description }) : null,
          tab === 'it' && (e.textTech || e.impact) ? h('div', { class: 'tech mono', text: [e.textTech, e.impact ? 'Betroffen: ' + e.impact : ''].filter(Boolean).join(' · ') }) : null)),
        list.length ? null : h('p', { class: 'muted', text: 'Keine Einträge für diese Fassung.' })),
      h('aside', { class: 'card noprint' }, h('h2', { text: 'Was diese Fassung zeigt' }), h('p', { text: A[tab][1] }))));
}

// ---------- Fertige Release Notes ----------
/** PDF eines Release, jederzeit: zuletzt veröffentlichte Fassung, vorher ein Entwurf mit Wasserzeichen. */
const pdfLink = (r, cls, aud) => {
  const pub = !!r.version && r.version !== 'v0.1'; // v0.1 bis zur ersten Versiegelung
  return h('a', { class: cls === undefined ? 'btn s' : cls, href: '/api/releases/' + r.id + '/pdf' + (aud && aud !== 'voll' ? '?fassung=' + aud : ''),
    text: pub ? '⤓ PDF' : '⤓ Entwurf-PDF', 'aria-label': (pub ? 'PDF' : 'Entwurf-PDF') + ' von ' + r.name + ' herunterladen',
    style: 'white-space:nowrap', title: pub ? 'Zuletzt veröffentlichte Fassung als PDF/A' : 'Noch nicht veröffentlicht: PDF mit Wasserzeichen «Entwurf»' });
};
const NOTE_TAG = { 'Neu': ['Neu', 'neu'], 'Sicherheit': ['Sicherheit', 'sich'], 'Fehlerbehebung': ['Behoben', 'fix'], 'Breaking Change': ['Aktion nötig', 'akt'] };
const NOTE_SECT = [['Breaking Change', 'Aktion nötig'], ['Sicherheit', 'Sicherheit'], ['Neu', 'Neue Funktionen'], ['Fehlerbehebung', 'Behobene Fehler']];
let notesAud = 'fach';
async function notesPage(rid) {
  const [n, rels] = await Promise.all([api('/api/releases/' + rid + '/notes'), api('/api/releases')]);
  const r = n.release, aud = notesAud;
  const AUD = [['fach', 'Fachbereich'], ['it', 'IT'], ['mgmt', 'Management']];
  const textOf = e => aud === 'fach' ? e.fach : aud === 'mgmt' ? e.mgmt : e.it;
  const es = aud === 'mgmt' ? n.entries.filter(e => e.risk === 'Mittel' || e.risk === 'Hoch' || e.category === 'Breaking Change') : n.entries;
  const count = c => n.entries.filter(e => e.category === c).length;
  const todo = n.entries.filter(e => e.category === 'Breaking Change');
  const same = rels.filter(x => (x.customer || '') === (r.customer || '')).sort((a, b) => (b.planned || '').localeCompare(a.planned || ''));
  const cats = NOTE_SECT.filter(([c]) => es.some(e => e.category === c)).concat([...new Set(es.map(e => e.category))].filter(c => !NOTE_SECT.some(([k]) => k === c)).map(c => [c, c]));
  const tag = c => { const t = NOTE_TAG[c] || [c, 'fix']; return h('span', { class: 'ntag t-' + t[1], text: t[0] }); };
  const kpi = (num, label, warn) => h('div', { class: 'nkpi' + (warn ? ' warn' : '') }, h('b', { text: String(num) }), h('span', { text: label }));
  setPage(
    h('div', { class: 'row noprint', style: 'justify-content:space-between' },
      link('#/release/' + rid, 'Zurück zum Cockpit'),
      h('div', { class: 'seg', role: 'tablist', 'aria-label': 'Zielgruppe' }, ...AUD.map(([k, t]) =>
        h('button', { type: 'button', role: 'tab', 'aria-selected': String(k === aud), class: k === aud ? 'on' : '', text: t, onclick: () => { notesAud = k; notesPage(rid); } })))),
    h('div', { class: 'notes' },
      h('aside', { class: 'card stack noprint' },
        h('div', { class: 'row', style: 'justify-content:space-between' }, h('h2', { text: 'Alle Releases' }), h('span', { class: 'muted', text: r.customer || 'Ohne Kunde' })),
        ...same.map(x => h('div', { class: 'nrel' + (x.id === Number(rid) ? ' on' : '') },
          h('div', { class: 'row', style: 'justify-content:space-between' }, h('a', { href: '#/notes/' + x.id, text: x.name }), h('span', { class: 'muted', text: dateCh(x.planned) })),
          h('div', { class: 'row', style: 'justify-content:space-between' }, pill(relStatus(x.status), 's-' + (x.status || '').split(' ').pop()), pdfLink(x)))),
        h('p', { class: 'muted', text: 'Jedes Release hat immer seinen PDF-Knopf. Noch nicht veröffentlichte liefern ein PDF mit Wasserzeichen «Entwurf».' })),
      h('div', { class: 'stack' },
        h('section', { class: 'nhero' + (n.draft ? ' draft' : '') },
          h('div', { class: 'row', style: 'justify-content:space-between;align-items:flex-start;gap:20px' },
            h('div', { class: 'stack tight' },
              h('div', { class: 'row' }, h('span', { class: 'nbadge', text: n.draft ? 'Entwurf, nicht veröffentlicht' : '✓ Versiegelt · ' + r.version }), r.planned ? h('span', { class: 'nbadge', text: 'Einführung ' + dateCh(r.planned) }) : null),
              h('div', { class: 'nsub', text: r.customer || 'Ohne Kunde' }),
              h('h1', { text: r.name }),
              n.apps.length ? h('div', { class: 'nsub', text: n.apps.map(a => a.name + ((a.newVersion ? versionArrow(a.version, a.newVersion) : a.version) ? ' ' + (a.newVersion ? versionArrow(a.version, a.newVersion) : a.version) : '')).join(' · ') }) : null),
            h('div', { class: 'stack tight noprint', style: 'min-width:210px' },
              h('a', { class: 'btn w', href: '/api/releases/' + rid + '/pdf' + (aud === 'it' ? '' : '?fassung=' + aud), text: n.draft ? '⤓ Entwurf-PDF' : '⤓ PDF herunterladen' }),
              h('a', { class: 'btn g', href: '/api/releases/' + rid + '/pdf', text: 'Vollständige Fassung (PDF/A)' }))),
          h('div', { class: 'row', style: 'flex-wrap:wrap;gap:12px' },
            kpi(n.entries.length, 'Einträge'), kpi(count('Neu'), 'Neue Funktionen'), kpi(count('Fehlerbehebung'), 'Fehler behoben'),
            kpi(count('Sicherheit'), 'Sicherheit'), kpi(todo.length, 'Aktion nötig', todo.length > 0), kpi(n.entries.length ? n.risk : '–', 'Risiko'))),
        n.apps.length && aud !== 'mgmt' ? h('section', { class: 'card stack tight' }, h('h2', { text: 'Applikationen (' + n.apps.length + ')' }),
          h('table', { class: 'napps' },
            h('thead', null, h('tr', null, ...['Applikation', 'Version', 'Verantwortlich', 'Kritikalität'].map(t => h('th', { text: t })))),
            h('tbody', null, ...n.apps.map(a => h('tr', null, h('td', null, h('strong', { text: a.name })), h('td', { text: (a.newVersion ? versionArrow(a.version, a.newVersion) : a.version) || '–' }), h('td', { text: a.owner || '–' }), h('td', { text: a.criticality || '–' })))))) : null,
        todo.length ? h('section', { class: 'card ntodo stack tight' }, h('h2', { text: 'Was Sie tun müssen' }),
          ...todo.map((e, i) => h('div', { text: (i + 1) + '. ' + e.title + (textOf(e) ? ': ' + textOf(e) : '') }))) : null,
        es.some(e => e.specialTest != null) ? h('section', { class: 'card ntodo stack tight' }, h('h2', { text: 'Speziell zu testen' }),
          ...es.filter(e => e.specialTest != null).map(e => h('div', null, e.number ? h('span', { class: 'mono muted', text: e.number + '  ' }) : null,
            h('strong', { text: e.title }), e.specialTest ? ' · ' + e.specialTest : ''))) : null,
        h('section', { class: 'card nlist' },
          ...cats.map(([c, t]) => h('div', { class: 'nsect' }, h('h3', { text: t }),
            ...es.filter(e => e.category === c).map(e => h('div', { class: 'nentry' }, h('div', null, tag(e.category)),
              h('div', { class: 'stack tight' }, h('div', null, e.number ? h('span', { class: 'mono muted', text: e.number + ' · ' }) : null, h('strong', { text: e.title, title: e.original || '' }),
                e.specialTest != null ? h('span', null, ' ', pill('Speziell testen', 'tst')) : null), textOf(e) ? h('p', { text: textOf(e) }) : null,
                aud === 'it' && e.techText ? h('p', { class: 'mono muted', text: e.techText }) : null,
                aud === 'it' ? h('span', { class: 'muted', text: ['Ticket ' + (e.reference || '–'), 'Risiko ' + e.risk, e.impact ? 'Betroffen: ' + e.impact : ''].filter(Boolean).join(' · ') }) : null))))),
          es.length ? null : h('p', { class: 'muted', text: 'Keine Einträge für diese Fassung.' })),
        h('div', { class: 'row muted', style: 'justify-content:space-between;font-size:12.5px' },
          h('span', { text: n.draft ? 'Entwurf, Stand jetzt. Massgebend ist nur die veröffentlichte Fassung.' : (r.mode ? 'Veröffentlicht von ' : 'Freigegeben von ') + r.approvedBy + ' am ' + dt(r.ts) + ' · Prüfwert ' + n.hash.slice(0, 8).toLowerCase() + '…' + n.hash.slice(-8).toLowerCase() }),
          n.draft ? null : h('a', { class: 'noprint', href: '#/archiv', text: 'Echtheit prüfen' })))));
}

// ---------- Zeitleiste ----------
async function timelinePage(customer) {
  const rels = await api('/api/releases');
  const customers = [...new Set(rels.map(r => r.customer || 'Ohne Kunde'))].sort();
  customer = customer || customers[0];
  const list = rels.filter(r => (r.customer || 'Ohne Kunde') === customer).sort((a, b) => (b.planned || '').localeCompare(a.planned || ''));
  const sel = select(customers, customer, { onchange: ev => timelinePage(ev.target.value) });
  sel.firstChild.remove();
  setPage(head('', 'Zeitleiste', 'Alle Releases eines Kunden in zeitlicher Folge.'),
    customers.length ? h('div', { class: 'card row' }, h('div', { class: 'grow' }, field('Kunde', sel)), h('span', { text: list.length + ' Releases' })) : note('Noch keine Releases.'),
    h('ol', { class: 'timeline' }, ...list.map(r => h('li', null, h('div', { class: 'date', text: dateCh(r.planned) || 'offen' }),
      h('div', { class: 'line' }, h('span', { class: 'dot d-' + r.risk, 'aria-hidden': 'true' })),
      h('div', { class: 'card row' }, h('strong', { text: r.name }), statusPill(r.status), r.entries ? riskPill(r.risk) : null,
        h('span', { class: 'muted', text: r.entries + ' Einträge · ' + r.version }), h('span', { class: 'grow' }),
        h('a', { href: (r.status === 'Freigegeben' ? '#/diff/' : '#/board/') + r.id, text: r.status === 'Freigegeben' ? 'Änderungen ansehen' : 'Board öffnen' }), pdfLink(r))))));
}

// ---------- Import ----------
let importState = null;
async function importPage() {
  const rels = (await api('/api/releases')).filter(r => true);
  const relSel = h('select', null, ...rels.map(r => h('option', { value: r.id, text: r.name + (r.customer ? ' · ' + r.customer : '') })));
  if (importState && importState.release) relSel.value = importState.release;
  const file = h('input', { type: 'file', accept: '.docx,.xlsx,.csv', multiple: true, 'aria-label': 'Dateien auswählen' });
  const box = h('div', { class: 'stack' });
  const status = h('div');
  const AMP = { 'Sicher': ['ok', 'd-Niedrig'], 'Prüfen': ['warn', 'd-Mittel'], 'Unsicher': ['bad', 'd-Hoch'] };
  const draw = () => {
    if (!importState) { box.replaceChildren(); return; }
    const taken = importState.items.filter(i => i.state === 'ok').length;
    box.replaceChildren(
      h('div', { class: 'card row' }, h('span', { class: 'row' }, h('span', { class: 'dot d-Niedrig' }), 'Sicher (über 90 %)'), h('span', { class: 'row' }, h('span', { class: 'dot d-Mittel' }), 'Prüfen (60 bis 90 %)'),
        h('span', { class: 'row' }, h('span', { class: 'dot d-Hoch' }), 'Unsicher (unter 60 %)'), h('span', { class: 'grow' }),
        h('button', { type: 'button', class: 'btn', text: 'Alle sicheren übernehmen', onclick: () => { importState.items.forEach(i => { if (i.level === 'Sicher' && !i.state) i.state = 'ok'; }); draw(); } }),
        h('button', { type: 'button', class: 'btn p', text: 'Ins Board übernehmen (' + taken + ')', disabled: !taken || !relSel.value, onclick: commit })),
      ...importState.items.map(i => h('article', { class: 'card preview' + (i.state === 'no' ? ' dropped' : '') },
        h('div', { class: 'stack' }, h('div', { class: 'row' }, pill(i.level + ' · ' + i.confidence + ' %', AMP[i.level][0]), catPill(i.category)),
          h('strong', { text: i.title }), i.reference ? h('span', { class: 'muted', text: 'Ticket ' + i.reference }) : null),
        h('div', { class: 'orig' }, h('div', { class: 'kicker', text: 'Original · ' + i.source }), i.description || '(kein Text)'),
        h('div', { class: 'stack' }, i.state
          ? [h('strong', { text: i.state === 'ok' ? 'Übernommen' : 'Verworfen' }), h('button', { type: 'button', class: 'btn s', text: 'Rückgängig', onclick: () => { i.state = null; draw(); } })]
          : [h('button', { type: 'button', class: 'btn p s', text: 'Übernehmen', onclick: () => { i.state = 'ok'; draw(); } }),
             h('button', { type: 'button', class: 'btn s', text: 'Verwerfen', onclick: () => { i.state = 'no'; draw(); } })]))));
  };
  const commit = async () => {
    const rid = relSel.value, take = importState.items.filter(i => i.state === 'ok');
    try {
      for (const i of take) await api('/api/releases/' + rid + '/entries', 'POST', { category: i.category, title: i.title, description: i.description, reference: i.reference });
      importState = null; location.hash = '#/board/' + rid;
    } catch (e) { fail(e); }
  };
  file.addEventListener('change', async () => {
    const items = [];
    status.replaceChildren(note('Dateien werden gelesen …'));
    for (const f of file.files) {
      // Kontaktlisten gehören in die Kundenkartei, nicht als Einträge ins Release.
      if (/\.(xlsx|csv)$/i.test(f.name)) {
        try { const r = await api('/api/customers/import/read?name=' + encodeURIComponent(f.name), 'POST', undefined, f);
          if (r.tables.some(t => t.contacts)) { status.append(h('div', { class: 'msg warn', role: 'status' }, h('strong', { text: f.name + ' sieht nach Kunden und Kontakten aus, nicht nach Release-Einträgen. ' }),
            h('button', { type: 'button', class: 'btn s', text: 'In der Kundenkartei importieren', onclick: () => { location.hash = '#/kunden'; setTimeout(importCustomersDialog, 300); } }))); continue; } } catch { /* normal weiter */ }
      }
      try { (await api('/api/import?name=' + encodeURIComponent(f.name), 'POST', undefined, f)).forEach(x => items.push(Object.assign(x, { state: null }))); }
      catch (e) { status.append(note(f.name + ': ' + e.message, 'bad')); }
    }
    status.firstChild && status.firstChild.remove();
    importState = { release: relSel.value, items };
    draw();
  });
  relSel.addEventListener('change', () => { if (importState) importState.release = relSel.value; draw(); });
  setPage(head('', 'Bestehende Dokumente einspielen', 'Word (.docx), Excel (.xlsx) und CSV werden auf diesem Server ausgelesen. Kein Dokument verlässt Ihr Netz.'),
    rels.length ? h('div', { class: 'card grid2' }, field('In dieses Release übernehmen', relSel), field('Dateien', file)) : note('Bitte zuerst in der Übersicht ein Release anlegen.'),
    h('p', { class: 'muted', text: 'Einträge werden in Word an Überschriften erkannt, in Excel und CSV an der Kopfzeile (Titel, Beschreibung, Kategorie, Ticket). PDF folgt in einer späteren Version.' }),
    status, box);
  draw();
}

// ---------- Applikationen ----------
/** Excel und PDF der angezeigten Liste (Suche, Kunde, ausser Betrieb), so wie der Filter gerade steht. */
function exportMenu() {
  const get = async (format) => {
    try {
      const p = new URLSearchParams({ format, q: appsFilter.q, customer: appsFilter.customer, retired: String(appsFilter.retired) });
      const r = await fetch('/api/apps/export?' + p);
      if (!r.ok) throw new ApiError(r.status, await r.json().catch(() => 'Fehler ' + r.status));
      const name = fileNameOf(r) || 'Applikationsliste.' + format;
      const a = h('a', { href: URL.createObjectURL(await r.blob()), download: name });
      document.body.append(a); a.click(); a.remove(); setTimeout(() => URL.revokeObjectURL(a.href), 10000);
      toast(name + ' heruntergeladen.');
    } catch (e) { fail(e); }
  };
  return h('span', { class: 'row', role: 'group', 'aria-label': 'Angezeigte Liste exportieren' },
    h('button', { type: 'button', class: 'btn s', text: 'Excel', title: 'Angezeigte Liste als Excel (.xlsx) herunterladen. Lässt sich wieder importieren.', onclick: () => get('xlsx') }),
    h('button', { type: 'button', class: 'btn s', text: 'PDF', title: 'Angezeigte Liste als PDF im Querformat herunterladen', onclick: () => get('pdf') }));
}

const CRIT = ['sehr hoch', 'hoch', 'mittel', 'tief'];
const APP_STATUS = ['Aktiv', 'Ausser Betrieb'];
const critPill = (c) => c ? pill(c, 'crit crit-' + (CRIT.indexOf(c) + 1)) : h('span', { class: 'muted', text: '–' });
let appsFilter = { q: '', customer: '', retired: false };
let appEditing = null;

// Gewählte Applikationen einem offenen Release des Kunden hinzufügen.
async function addToReleaseDialog(apps) {
  if (!apps.length) return;
  const customers = [...new Set(apps.map(a => a.customer).filter(Boolean))];
  let rels = [];
  try { rels = await api('/api/releases'); } catch (e) { return fail(e); }
  const open = rels.filter(r => !r.archived && customers.length === 1 && r.customer.trim().toLowerCase() === customers[0].trim().toLowerCase());
  const body = [];
  const d = assistDialog('Applikationen zu Release hinzufügen');
  if (customers.length !== 1) {
    body.push(h('p', { class: 'msg warn', text: customers.length ? 'Die Auswahl enthält Applikationen von ' + customers.length + ' Kunden (' + customers.join(', ') + '). Ein Release gehört zu einem Kunden: bitte nur Applikationen eines Kunden wählen, zum Beispiel über den Kundenfilter.' : 'Die gewählten Applikationen haben keinen Kunden und lassen sich keinem Release zuordnen.' }));
  } else if (!open.length) {
    body.push(h('p', { text: 'Für ' + customers[0] + ' gibt es kein offenes Release. Legen Sie zuerst eines an.' }));
  } else {
    const sel = h('select', { 'aria-label': 'Release wählen' }, ...open.map(r => h('option', { value: String(r.id), text: r.name + (r.planned ? ' · ' + dateCh(r.planned) : '') + (r.status === 'Freigegeben' ? ' (freigegeben)' : '') })));
    const note = h('p', { class: 'muted' });
    const upd = () => { const r = open.find(x => String(x.id) === sel.value); note.textContent = r && r.status === 'Freigegeben' ? 'Dieses Release ist freigegeben. Mit der Änderung wird es wieder geöffnet und braucht ein neues Go.' : ''; };
    sel.onchange = upd; upd();
    const go = h('button', { type: 'button', class: 'btn', text: 'Hinzufügen', onclick: async () => {
      go.disabled = true;
      try {
        const r = await api('/api/releases/' + sel.value + '/apps/add', 'POST', { appIds: apps.map(a => a.id), versions: nv.read() });
        d.close();
        toast(r.added + (r.added === 1 ? ' Applikation' : ' Applikationen') + ' hinzugefügt.' + (r.skipped.length ? ' Nicht übernommen: ' + r.skipped.map(x => x.name + ' (' + x.reason + ')').join(', ') + '.' : ''));
        location.hash = '#/applikationen'; appsPage();
      } catch (e) { go.disabled = false; fail(e); }
    } });
    const nv = newVersionInputs(apps);
    body.push(h('p', { text: apps.length + (apps.length === 1 ? ' Applikation' : ' Applikationen') + ' von ' + customers[0] + '. Neue Version nach diesem Release (leer, wenn gleich):' }),
      nv.table,
      h('label', null, 'Release', sel), note, h('div', { class: 'row' }, go, h('button', { type: 'button', class: 'btn', text: 'Abbrechen', onclick: () => d.close() })));
  }
  d.append(...body);
}

/** «24.4 → 24.10», wenn eine neue Version festgehalten ist und sich von der heutigen unterscheidet. */
const versionArrow = (from, to) => to && (to || '').trim().toLowerCase() !== (from || '').trim().toLowerCase() ? (from || '–') + ' → ' + to : (from || '');

/** Vorbelegung der neuen Version: die Zielversion, wenn die App sie noch nicht hat. */
const suggestedVersion = (a) => a.target && a.target.trim().toLowerCase() !== (a.version || '').trim().toLowerCase() ? a.target : '';

/** Eingabefelder «neue Version» je Applikation (Popup beim Hinzufügen zum Release). Gibt Zeilen und eine Lesefunktion zurück. */
function newVersionInputs(apps) {
  const rows = apps.map(a => ({ a, inp: h('input', { value: suggestedVersion(a), placeholder: 'leer lassen, wenn gleich', maxlength: '200', 'aria-label': 'Neue Version von ' + a.name }) }));
  const table = h('div', { class: 'scroll' }, h('table', null,
    h('thead', null, h('tr', null, ...['Applikation', 'Heute', 'Neue Version'].map(t => h('th', { text: t })))),
    h('tbody', null, ...rows.map(r => h('tr', null, h('td', null, h('strong', { text: r.a.name })), h('td', { text: r.a.version || '–' }),
      h('td', null, r.inp, suggestedVersion(r.a) ? h('div', { class: 'muted', text: 'Zielversion' }) : null))))));
  return { table, read: () => rows.map(r => ({ appId: r.a.id, version: r.inp.value.trim() })).filter(x => x.version) };
}

/** Popup: neue Version beim Hinzufügen zum Release. */
function newVersionDialog(apps, onSave) {
  const nv = newVersionInputs(apps);
  const go = h('button', { type: 'button', class: 'btn p', text: 'Hinzufügen', onclick: async () => { go.disabled = true; try { await onSave(nv.read()); d.close(); } catch (e) { go.disabled = false; fail(e); } } });
  const d = assistDialog(apps.length === 1 ? apps[0].name + ' zum Release hinzufügen' : apps.length + ' Applikationen zum Release hinzufügen',
    h('p', { class: 'muted', text: 'Welche Version hat die Applikation nach diesem Release? Sie steht in Release Notes und PDF und wird nach der Nachbetrachtung in die Applikationsliste übernommen. Leer lassen, wenn sich die Version nicht ändert.' }),
    nv.table, h('div', { class: 'row' }, go, h('button', { type: 'button', class: 'btn', text: 'Abbrechen', onclick: () => d.close() })));
  return d;
}

/** «Zuletzt aktualisiert in»: woher die aktuelle Version stammt. Ein Release verlinkt, sonst Inventar, Import oder von Hand. */
function versionSource(a, short) {
  if (!a.versionFrom) return null;
  const when = a.versionAt ? new Date(a.versionAt).toLocaleDateString('de-CH') : '';
  const text = (short && a.versionReleaseId ? a.versionFrom.replace(/^Release /, '') : a.versionFrom) + (when ? ' · ' + when : '');
  return a.versionReleaseId ? h('a', { href: '#/release/' + a.versionReleaseId, text, onclick: e => e.stopPropagation() }) : h('span', { class: 'muted', text });
}

/** Versionsverlauf einer Applikation (neueste zuerst), aufklappbar. */
function versionHistory(appId) {
  const box = h('details', { hidden: true }, h('summary', null, h('strong', { text: 'Versionsverlauf' })));
  api('/api/apps/' + appId + '/versions').then(list => {
    if (!list.length) return;
    box.querySelector('summary').append(h('span', { class: 'muted', text: ' · ' + list.length + (list.length === 1 ? ' Änderung' : ' Änderungen') }));
    box.append(h('ul', { class: 'stack tight' }, ...list.map(v => h('li', null,
      h('strong', { text: (v.from || 'leer') + ' → ' + (v.to || 'leer') }), ' ',
      v.releaseId && v.source.startsWith('Release') ? h('a', { href: '#/release/' + v.releaseId, text: v.source }) : h('span', { text: v.source }),
      h('div', { class: 'muted', text: new Date(v.at).toLocaleString('de-CH', { dateStyle: 'short', timeStyle: 'short' }) + ' · ' + v.by })))));
    box.hidden = false;
  }).catch(() => {});
  return box;
}

async function appsPage(selId) {
  const all = await api('/api/apps');
  const customers = [...new Set(all.map(a => a.customer).filter(Boolean))].sort((a, b) => a.localeCompare(b, 'de'));
  const sel = selId ? all.find(a => a.id === selId) : null;
  const soon = new Date(Date.now() + 30 * 86400000).toISOString().slice(0, 10);
  const active = all.filter(a => a.status === 'Aktiv');
  const body = h('tbody');
  const count = h('span', { class: 'muted' });
  // Mehrfachauswahl zum Löschen, nur für Administratoren.
  const multi = can('Autor'), picked = new Set();
  let shown = [];
  const allBox = h('input', { type: 'checkbox', 'aria-label': 'Alle angezeigten auswählen', onchange: e => { shown.forEach(a => e.target.checked ? picked.add(a.id) : picked.delete(a.id)); draw(); } });
  const delBtn = h('button', { type: 'button', class: 'btn danger', onclick: async () => {
    // Gelöscht wird nur, was gerade angezeigt wird: was Suche oder Filter ausblenden, bleibt.
    const del = shown.filter(a => picked.has(a.id)), ids = del.map(a => a.id), linked = del.filter(a => a.releases.length).length;
    if (!ids.length) return;
    if (!await uiConfirm('Applikationen löschen', ids.length + (ids.length === 1 ? ' Applikation' : ' Applikationen') + ' endgültig löschen?\n\n' + del.slice(0, 8).map(a => '· ' + a.name).join('\n') + (del.length > 8 ? '\n… und ' + (del.length - 8) + ' weitere' : '') + (linked ? '\n\n' + linked + ' davon sind mit Releases verknüpft; diese Verknüpfungen werden entfernt.' : ''), { ok: 'Löschen', danger: true })) return;
    try { const r = await api('/api/apps/delete', 'POST', { appIds: ids }); toast(r.deleted + ' gelöscht.' + (r.blocked && r.blocked.length ? ' ' + r.blocked.length + ' nicht gelöscht, weil sie zu freigegebenen oder archivierten Releases gehören: ' + r.blocked.slice(0, 5).join(', ') + (r.blocked.length > 5 ? ' und weitere' : '') + '.' : '')); if (location.hash === '#/applikationen') appsPage(); else location.hash = '#/applikationen'; } catch (e) { fail(e); } } });
  const hiddenNote = h('span', { class: 'muted' });
  const addBtn = h('button', { type: 'button', class: 'btn', onclick: () => addToReleaseDialog(shown.filter(a => picked.has(a.id))) });
  const bulk = h('div', { class: 'row', hidden: true }, addBtn, can('Administrator') ? delBtn : null, h('button', { type: 'button', class: 'btn s', text: 'Auswahl aufheben', onclick: () => { picked.clear(); draw(); } }), hiddenNote);
  const draw = () => {
    const q = appsFilter.q.trim().toLowerCase();
    const list = all.filter(a => (appsFilter.retired || a.status === 'Aktiv') && (!appsFilter.customer || a.customer === appsFilter.customer)
      && (!q || [a.name, a.owner, a.customer, a.vendor, a.version].concat(a.extra.map(e => e.value)).some(v => (v || '').toLowerCase().includes(q))));
    shown = list;
    // Sehr lange Listen: nur die ersten Zeilen zeichnen, die Suche grenzt ein. Auswahl und Löschen gelten für alle Treffer.
    const MAX = 500, view = list.length > MAX ? list.slice(0, MAX) : list;
    const n = shown.filter(a => picked.has(a.id)).length;
    allBox.checked = n > 0 && n === shown.length; allBox.indeterminate = n > 0 && n < shown.length;
    bulk.hidden = !picked.size; addBtn.textContent = 'Zu Release hinzufügen …'; addBtn.disabled = !n; delBtn.textContent = n + ' ausgewählte löschen'; delBtn.disabled = !n;
    hiddenNote.textContent = picked.size > n ? (picked.size - n) + ' weitere ausgewählte sind durch Suche oder Filter ausgeblendet und bleiben erhalten.' : '';
    body.replaceChildren(...view.map(a => h('tr', { class: 'clickrow' + (sel && sel.id === a.id ? ' on' : '') + (a.status === 'Aktiv' ? '' : ' retired'), onclick: () => { location.hash = '#/applikationen/' + a.id; } },
      multi ? h('td', { class: 'pick', onclick: e => e.stopPropagation() }, h('input', { type: 'checkbox', checked: picked.has(a.id), 'aria-label': a.name + ' auswählen',
        onchange: e => { e.target.checked ? picked.add(a.id) : picked.delete(a.id); draw(); } })) : null,
      h('td', null, h('a', { href: '#/applikationen/' + a.id, text: a.name }), a.recurring ? h('div', null, pill('Immer dabei')) : null, a.status === 'Aktiv' ? null : h('div', null, pill('Ausser Betrieb'))),
      h('td', { text: a.version || '–' }), h('td', { class: 'opt', text: a.owner || '–' }), h('td', { text: a.customer || '–' }), h('td', null, critPill(a.criticality)),
      h('td', { class: 'opt' }, versionSource(a, true) || '–'),
      h('td', { class: 'opt', text: a.nextRelease ? dateCh(a.nextRelease) : '–' }))));
    count.textContent = (view.length < list.length ? 'die ersten ' + view.length + ' von ' + list.length + ' Treffern, bitte Suche eingrenzen · ' : list.length + ' von ') + all.length + (view.length < list.length ? ' insgesamt' : ' angezeigt');
    if (!list.length) body.append(h('tr', null, h('td', { colspan: multi ? '8' : '7', class: 'muted', text: all.length ? 'Keine Applikation passt zur Suche.' : 'Noch keine Applikationen. Importieren Sie eine Liste aus Excel oder Word oder erfassen Sie eine von Hand.' })));
  };
  const search = h('input', { type: 'search', value: appsFilter.q, placeholder: 'Suchen nach Name, Verantwortliche, Kunde', 'aria-label': 'Applikation suchen', oninput: debounce(e => { appsFilter.q = e.target.value; draw(); }, 150) });
  const chips = h('div', { class: 'chips' });
  const drawChips = () => chips.replaceChildren(...[['', 'Alle Kunden']].concat(customers.map(c => [c, c])).map(([k, t]) =>
    h('button', { type: 'button', class: 'chip' + (appsFilter.customer === k ? ' on' : ''), text: t, 'aria-pressed': String(appsFilter.customer === k), onclick: () => { appsFilter.customer = k; drawChips(); draw(); } })),
    h('label', { class: 'checkline' }, h('input', { type: 'checkbox', checked: appsFilter.retired, onchange: e => { appsFilter.retired = e.target.checked; draw(); } }), 'Ausser Betrieb zeigen'));
  drawChips();
  const tile = (n, t) => h('div', { class: 'card tile' }, h('div', { class: 'muted', text: t }), h('div', { class: 'n', text: n }));
  const panel = appEditing ? appForm(appEditing === 'neu' ? null : sel, customers) : sel ? appDetail(sel) : null;
  setPage(
    head('Stammdaten', 'Applikationen', 'Eine Liste für alle: gepflegt in der App oder per Import aus Excel und Word. Releases verweisen auf diese Einträge.',
      can('Autor') ? h('button', { type: 'button', class: 'btn', text: 'Neue Applikation', onclick: () => { appEditing = 'neu'; appsPage(selId); } }) : null,
      can('Autor') ? link('#/applikationen/import', 'Aus Excel oder Word importieren', true) : null,
      can('Autor') ? link('#/applikationen/inventar', 'Server-Inventar einlesen') : null,
      link('#/applikationen/kunden', 'Übersicht App × Kunde'),
      exportMenu()),
    h('div', { class: 'tiles' }, tile(active.length, 'Applikationen in Betrieb'), tile(active.filter(a => a.criticality === 'sehr hoch' || a.criticality === 'hoch').length, 'Kritikalität hoch oder sehr hoch'),
      tile(active.filter(a => !a.owner).length, 'Ohne Verantwortliche'), tile(active.filter(a => a.nextRelease && a.nextRelease <= soon).length, 'Mit Release in den nächsten 30 Tagen')),
    h('div', { class: 'boardwrap' + (panel ? ' withpanel' : '') },
      h('section', { class: 'card stack' }, h('div', { class: 'row' }, search), chips, multi ? bulk : null,
        h('div', { class: 'scroll' }, h('table', null, h('thead', null, h('tr', null, multi ? h('th', { class: 'pick' }, allBox) : null, ...[['Applikation'], ['Version'], ['Verantwortlich', 'opt'], ['Kunde'], ['Kritikalität'], ['Zuletzt aktualisiert in', 'opt'], ['Nächstes Release', 'opt']].map(([t, c]) => h('th', { class: c, text: t })))), body)),
        count),
      panel));
  draw();
}

function appDetail(a) {
  const facts = [['Kunde', a.customer], ['Version', a.version], ['Verantwortlich', a.owner], ['Status', a.status], ['Lieferant', a.vendor],
    ['Datenklasse', a.dataClass], ['Betriebszeit', a.operatingHours]].filter(([, v]) => v);
  const del = async () => { if (!await uiConfirm('Applikation löschen', 'Applikation «' + a.name + '» löschen? Verknüpfungen mit Releases werden entfernt.', { ok: 'Löschen', danger: true })) return;
    try { await api('/api/apps/' + a.id, 'DELETE'); toast('Gelöscht.'); location.hash = '#/applikationen'; } catch (e) { fail(e); } };
  return h('aside', { class: 'panel', 'aria-label': 'Details zur Applikation' },
    h('div', { class: 'row' }, h('div', { class: 'grow' }, h('div', { class: 'kicker', text: a.customer || 'Ohne Kunde' }), h('h2', { class: 'mt0', text: a.name })),
      h('a', { class: 'btn s', href: '#/applikationen', 'aria-label': 'Details schliessen', text: '×' })),
    h('div', { class: 'row' }, critPill(a.criticality), a.status === 'Aktiv' ? null : pill('Ausser Betrieb'),
      a.holdUntil ? pill('Gesperrt bis ' + dateCh(a.holdUntil), 'ro ro-gesperrt') : null),
    a.holdUntil && a.holdReason ? h('p', { class: 'muted mt0', text: 'Sperre: ' + a.holdReason }) : null,
    h('a', { href: '#/applikationen/kunden', text: 'Bei allen Kunden ansehen (App × Kunde)', onclick: () => { matrixState.sel = a.name; } }),
    a.description ? h('p', { class: 'mt0', text: a.description }) : null,
    can('Autor') ? h('label', { class: 'checkline', title: 'Gilt für alle künftigen Releases dieses Kunden. Bestehende Releases bleiben unverändert.' },
      h('input', { type: 'checkbox', checked: a.recurring, disabled: !a.customer, onchange: async e => {
        try { await api('/api/apps/' + a.id + '/recurring', 'PUT', { recurring: e.target.checked }); toast(e.target.checked ? 'Kommt künftig in jedes neue Release von ' + a.customer + '.' : 'Nicht mehr automatisch dabei.'); appsPage(a.id); }
        catch (err) { e.target.checked = !e.target.checked; fail(err); } } }),
      a.customer ? 'Immer dabei in neuen Releases von ' + a.customer : 'Immer dabei (zuerst Kunden eintragen)') : (a.recurring ? pill('Immer dabei') : null),
    h('dl', { class: 'facts' }, ...facts.flatMap(([k, v]) => [h('dt', { text: k }), h('dd', { text: v })]),
      ...(a.versionFrom ? [h('dt', { text: 'Zuletzt aktualisiert in' }), h('dd', null, versionSource(a, false))] : [])),
    h('h3', { class: 'mt0', text: 'Releases dieser Applikation' }),
    a.releases.length ? h('div', { class: 'stack tight' }, ...a.releases.map(r => h('a', { class: 'relline', href: '#/release/' + r.id },
      h('strong', { class: 'grow', text: r.name }), h('span', { class: 'muted', text: (r.planned ? dateCh(r.planned) + ' · ' : '') + r.status }))))
      : h('p', { class: 'muted mt0', text: 'Noch in keinem Release verknüpft. Verknüpfen im Cockpit des Release.' }),
    a.extra.length ? [h('h3', { class: 'mt0', text: 'Weitere Angaben' }), h('dl', { class: 'facts' }, ...a.extra.flatMap(e => [h('dt', { text: e.key }), h('dd', { text: e.value })]))] : null,
    versionHistory(a.id),
    h('h3', { class: 'mt0', text: 'Herkunft' }), h('p', { class: 'muted mt0', text: a.origin || '–' }),
    h('div', { class: 'row' }, can('Autor') ? h('button', { type: 'button', class: 'btn', text: 'Bearbeiten', onclick: () => { appEditing = a.id; appsPage(a.id); } }) : null,
      can('Administrator') ? h('button', { type: 'button', class: 'btn', text: 'Löschen', onclick: del }) : null));
}

/** Kundenauswahl: Suchliste der Kundenkartei statt Freitext. Das Feld bleibt ein normales Eingabefeld (Name aus attrs, «input» und «change» feuern bei der Wahl).
 *  Ein Name, den es nicht gibt, ist ungültig; neue Kunden entstehen nur über «Neuer Kunde …» mit Bestätigung (Autoren). */
function customerPicker(attrs, value, opts) {
  opts = opts || {};
  let list = [], loaded = false, open = false, idx = -1, asking = false;
  const input = h('input', Object.assign({ role: 'combobox', 'aria-autocomplete': 'list', 'aria-expanded': 'false', autocomplete: 'off', maxlength: '200', placeholder: 'Kunde suchen …', value: value || '' }, attrs || {}));
  const pop = h('div', { class: 'cpop', hidden: true });
  const box = h('div', { class: 'cpick' }, input, pop);
  const find = (v) => list.find(c => c.name.toLowerCase() === v.trim().toLowerCase());
  const validate = () => {
    const v = input.value.trim();
    input.setCustomValidity(loaded && v && !find(v) ? 'Bitte einen Kunden aus der Liste wählen oder «Neuer Kunde …» nutzen.' : '');
  };
  const fire = () => { input.dispatchEvent(new Event('input', { bubbles: true })); input.dispatchEvent(new Event('change', { bubbles: true })); };
  const pick = (c) => { input.value = c.name; asking = false; open = false; validate(); draw(); fire(); };
  const shown = () => { const q = input.value.trim().toLowerCase(); return list.filter(c => !q || c.name.toLowerCase().includes(q) || (c.shortName || '').toLowerCase().includes(q)); };
  function draw() {
    pop.hidden = !open && !asking;
    input.setAttribute('aria-expanded', String(open));
    if (!open && !asking) return;
    const rows = shown();
    const kids = [];
    if (open) {
      if (!rows.length) kids.push(h('div', { class: 'help cnone', text: loaded ? 'Kein Kunde gefunden.' : 'Kunden werden geladen …' }));
      rows.forEach((c, i) => kids.push(h('button', { type: 'button', role: 'option', class: 'copt' + (i === idx ? ' on' : ''), 'aria-selected': String(i === idx), onmousedown: e => e.preventDefault(), onclick: () => pick(c) },
        h('span', { class: 'grow' }, h('strong', { text: c.name }), h('span', { class: 'muted', text: ' · ' + c.apps + (c.apps === 1 ? ' Applikation' : ' Applikationen') })),
        h('span', { class: 'pill', text: c.recurring ? c.recurring + ' immer dabei' : 'keine fest' }))));
      if (can('Autor')) kids.push(h('button', { type: 'button', class: 'copt cnew', onmousedown: e => e.preventDefault(), onclick: () => { asking = true; open = false; draw(); } }, '+ Neuer Kunde …'));
    }
    if (asking) {
      const n = input.value.trim();
      kids.push(h('div', { class: 'cask' },
        h('strong', { text: n ? 'Neuen Kunden «' + n + '» in der Kundenkartei anlegen?' : 'Zuerst den Namen des neuen Kunden ins Feld tippen.' }),
        h('span', { class: 'help', text: 'Er erscheint danach in allen Auswahllisten. Gibt es ihn schon, bitte aus der Liste wählen. Steht im Audit-Trail.' }),
        h('div', { class: 'row tight' }, h('button', { type: 'button', class: 'btn p s', text: 'Ja, anlegen', disabled: !n, onclick: async () => {
          try { await api('/api/customers', 'POST', { name: n }); await load(); const c = find(n); if (c) pick(c); } catch (e) { fail(e); } } }),
          h('button', { type: 'button', class: 'btn s', text: 'Abbrechen', onclick: () => { asking = false; draw(); } }))));
    }
    pop.replaceChildren(...kids);
  }
  async function load() {
    try { list = await api('/api/customers'); loaded = true; } catch { loaded = false; }
    validate(); draw();
  }
  input.addEventListener('focus', () => { open = true; idx = -1; draw(); });
  input.addEventListener('input', e => { if (e.isTrusted) { open = true; idx = -1; asking = false; } validate(); draw(); });
  input.addEventListener('change', () => { const c = find(input.value); if (c && c.name !== input.value) input.value = c.name; validate(); });
  input.addEventListener('keydown', e => {
    const rows = shown();
    if (e.key === 'ArrowDown') { e.preventDefault(); open = true; idx = Math.min(rows.length - 1, idx + 1); draw(); }
    else if (e.key === 'ArrowUp') { e.preventDefault(); idx = Math.max(0, idx - 1); draw(); }
    else if (e.key === 'Enter' && open) { e.preventDefault(); if (rows[idx] || rows.length === 1) pick(rows[idx] || rows[0]); }
    else if (e.key === 'Escape' && (open || asking)) { open = false; asking = false; draw(); }
  });
  box.addEventListener('focusout', e => { if (!box.contains(e.relatedTarget)) { open = false; draw(); } });
  load();
  return box;
}

function appForm(a, customers) {
  const v = a || { name: '', customer: appsFilter.customer, version: '', owner: '', criticality: '', status: 'Aktiv', vendor: '', dataClass: '', operatingHours: '', description: '', extra: [] };
  const inp = (name, value, extra) => h('input', Object.assign({ name, value: value || '' }, extra || {}));
  const extraBox = h('div', { class: 'stack tight' });
  const extraRow = (k, val) => h('div', { class: 'row tight extra' }, h('input', { value: k, placeholder: 'Bezeichnung', 'aria-label': 'Bezeichnung' }),
    h('input', { value: val, placeholder: 'Wert', 'aria-label': 'Wert' }), h('button', { type: 'button', class: 'btn s', 'aria-label': 'Angabe entfernen', text: '×', onclick: e => e.target.closest('.extra').remove() }));
  v.extra.forEach(e => extraBox.append(extraRow(e.key, e.value)));
  const cancel = () => { appEditing = null; appsPage(a ? a.id : undefined); };
  const save = async (ev) => {
    ev.preventDefault();
    const f = new FormData(ev.target);
    const body = Object.fromEntries(['name', 'customer', 'version', 'owner', 'criticality', 'status', 'vendor', 'dataClass', 'operatingHours', 'description'].map(k => [k, f.get(k) || '']));
    body.extra = Object.fromEntries([...extraBox.querySelectorAll('.extra')].map(r => [...r.querySelectorAll('input')].map(i => i.value.trim())).filter(([k, x]) => k && x));
    try {
      if (a) { await api('/api/apps/' + a.id, 'PUT', body); appEditing = null; toast('Gespeichert.'); appsPage(a.id); }
      else { const r = await api('/api/apps', 'POST', body); appEditing = null; toast('Erfasst.'); location.hash = '#/applikationen/' + r.id; }
    } catch (e) { fail(e); }
  };
  return h('aside', { class: 'panel', 'aria-label': a ? 'Applikation bearbeiten' : 'Neue Applikation' },
    h('h2', { class: 'mt0', text: a ? a.name + ' bearbeiten' : 'Neue Applikation' }),
    h('form', { class: 'stack', onsubmit: save },
      field('Name', inp('name', v.name, { required: true, maxlength: '200' })), field('Kunde', customerPicker({ name: 'customer' }, v.customer)),
      h('div', { class: 'grid2' }, field('Version', inp('version', v.version)), field('Verantwortlich', inp('owner', v.owner)),
        field('Kritikalität', select(CRIT, v.criticality, { name: 'criticality' })), field('Status', h('select', { name: 'status' }, ...APP_STATUS.map(s => h('option', { value: s, text: s, selected: s === v.status })))),
        field('Lieferant', inp('vendor', v.vendor)), field('Datenklasse', inp('dataClass', v.dataClass)), field('Betriebszeit', inp('operatingHours', v.operatingHours))),
      field('Beschreibung', h('textarea', { name: 'description', rows: '3', text: v.description })),
      h('h3', { class: 'mt0', text: 'Weitere Angaben' }), extraBox,
      h('div', null, h('button', { type: 'button', class: 'btn s', text: 'Angabe hinzufügen', onclick: () => extraBox.append(extraRow('', '')) })),
      h('div', { class: 'row' }, h('button', { class: 'btn p', text: 'Speichern' }), h('button', { type: 'button', class: 'btn', text: 'Abbrechen', onclick: cancel }))));
}

// Gleiche Applikation bei mehreren Kunden: wer hat welche Version, Zielversion, Entscheid je Kunde, Sperre.
const RO_LABEL = { aktuell: 'aktuell', offen: 'fehlt noch', eingeplant: 'eingeplant', verschoben: 'verschoben', ausgelassen: 'ausgelassen', gesperrt: 'gesperrt', 'ausser Betrieb': 'ausser Betrieb', 'ohne Ziel': '' };
let matrixState = { gaps: false, q: '', sel: '' };
async function appMatrixPage() {
  const m = await api('/api/apps/matrix');
  const again = () => appMatrixPage();
  const sel = m.apps.find(a => a.name === matrixState.sel) || null;
  const body = h('tbody');
  const cellOf = (a, c) => a.cells.filter(x => x.customer.toLowerCase() === c.toLowerCase());
  const draw = () => {
    const q = matrixState.q.trim().toLowerCase();
    const list = m.apps.filter(a => (!matrixState.gaps || a.open > 0) && (!q || a.name.toLowerCase().includes(q)));
    body.replaceChildren(...list.map(a => h('tr', { class: 'clickrow' + (sel && sel.name === a.name ? ' on' : ''), onclick: () => { matrixState.sel = a.name; again(); } },
      h('th', { scope: 'row' }, h('a', { href: '#/applikationen/kunden', text: a.name, onclick: e => { e.preventDefault(); e.stopPropagation(); matrixState.sel = a.name; again(); } }),
        h('div', { class: 'muted small', text: a.target ? 'Ziel ' + a.target : 'kein Ziel' })),
      ...m.customers.map(c => {
        const cs = cellOf(a, c.name);
        if (!cs.length) return h('td', { class: 'muted', text: '–', title: 'Bei ' + c.name + ' nicht im Einsatz' });
        return h('td', null, ...cs.map(x => h('div', { class: 'rocell' }, pill(x.label, 'ro ro-' + x.state.replace(' ', '-')),
          x.note ? h('div', { class: 'muted small', text: x.note }) : null)));
      }))));
    if (!list.length) body.append(h('tr', null, h('td', { colspan: String(m.customers.length + 1), class: 'muted',
      text: m.apps.length ? 'Keine Applikation passt zum Filter.' : 'Noch keine Applikationen.' })));
  };
  const multi = m.apps.filter(a => a.cells.length > 1).length;
  const due = m.apps.reduce((n, a) => n + a.open, 0);
  const panel = sel ? matrixPanel(sel, again) : null;
  setPage(
    head('Stammdaten', 'Applikationen × Kunden', 'Eine Applikation, viele Kunden: jeder Kunde hat seine eigene Version, «Immer dabei» und Sperre. Eine Zielversion gilt für alle; wer sie noch nicht hat, bekommt sie als Vorschlag für sein nächstes Release.',
      link('#/applikationen', 'Zur Applikationsliste')),
    h('div', { class: 'tiles' },
      h('div', { class: 'card tile' }, h('div', { class: 'muted', text: 'Applikationen bei mehreren Kunden' }), h('div', { class: 'n', text: String(multi) })),
      h('div', { class: 'card tile' }, h('div', { class: 'muted', text: 'Kunden, die nachziehen müssen' }), h('div', { class: 'n', text: String(due) }))),
    h('div', { class: 'boardwrap' + (panel ? ' withpanel' : '') },
      h('section', { class: 'card stack' },
        h('div', { class: 'row wrap' },
          h('input', { type: 'search', value: matrixState.q, placeholder: 'Applikation suchen', 'aria-label': 'Applikation suchen', oninput: e => { matrixState.q = e.target.value; draw(); } }),
          h('label', { class: 'checkline' }, h('input', { type: 'checkbox', checked: matrixState.gaps, onchange: e => { matrixState.gaps = e.target.checked; draw(); } }),
            'Nur Applikationen, bei denen ein Kunde nachziehen muss')),
        h('div', { class: 'row wrap rolegend' }, ...['aktuell', 'eingeplant', 'offen', 'verschoben', 'gesperrt', 'ausgelassen'].map(k => pill(RO_LABEL[k], 'ro ro-' + k))),
        h('div', { class: 'scroll' }, h('table', { class: 'matrix' },
          h('thead', null, h('tr', null, h('th', { scope: 'col', text: 'Applikation' }),
            ...m.customers.map(c => h('th', { scope: 'col' }, c.name, c.rhythm ? h('div', { class: 'muted small', text: c.rhythm }) : null)))), body))),
      panel));
  draw();
}

function matrixPanel(a, again) {
  const author = can('Autor');
  const verInput = h('input', { value: a.target, placeholder: 'z. B. 8.5.0', 'aria-label': 'Zielversion', maxlength: '200' });
  const saveTarget = async () => {
    try { await api('/api/apps/target', 'PUT', { name: a.name, version: verInput.value.trim() }); toast(verInput.value.trim() ? 'Zielversion gesetzt.' : 'Zielversion entfernt.'); again(); }
    catch (e) { fail(e); }
  };
  const act = async (c, action) => {
    let reason = '';
    if (action === 'skip') { reason = await uiAsk('Auslassen', 'Grund (steht im Audit-Trail)', { text: c.customer + ' lässt ' + a.name + ' ' + a.target + ' aus.', ok: 'Auslassen' }) || ''; if (!reason.trim()) return; }
    try {
      const r = await api('/api/apps/' + c.id + '/rollout', 'POST', { action, reason });
      toast(action === 'take' ? 'Eingeplant in ' + r.release + '. Der Eintrag wartet auf Bestätigung.' : action === 'later' ? 'Nicht in ' + r.release + ', erst im Release danach.' : action === 'skip' ? 'Ausgelassen.' : 'Wieder offen.');
      again();
    } catch (e) { fail(e); }
  };
  const hold = async (c, on) => {
    let until = '', reason = '';
    if (on) {
      until = await uiAsk('Applikation sperren', 'Gesperrt bis', { type: 'date', text: 'Zum Beispiel bis zum Ende eines Freeze.', value: new Date(Date.now() + 30 * 86400000).toISOString().slice(0, 10), minDate: new Date().toISOString().slice(0, 10), ok: 'Weiter' }) || '';
      if (!until.trim()) return;
      reason = await uiAsk('Applikation sperren', 'Grund der Sperre', { placeholder: 'z. B. Jahresabschluss, eigene Abnahme', ok: 'Sperren' }) || '';
      if (!reason.trim()) return;
    }
    try { await api('/api/apps/' + c.id + '/hold', 'PUT', { until: until.trim(), reason: reason.trim() }); toast(on ? 'Gesperrt.' : 'Sperre aufgehoben.'); again(); } catch (e) { fail(e); }
  };
  const recurring = async (c, on, box) => {
    try { await api('/api/apps/' + c.id + '/recurring', 'PUT', { recurring: on }); toast(on ? 'Immer dabei bei ' + c.customer + '.' : 'Nicht mehr automatisch dabei.'); again(); }
    catch (e) { box.checked = !on; fail(e); }
  };
  const btn = (text, onclick, primary) => h('button', { type: 'button', class: 'btn s' + (primary ? ' p' : ''), text, onclick });
  const rows = a.cells.map(c => {
    const open = c.state === 'offen';
    const decided = ['eingeplant', 'verschoben', 'ausgelassen'].includes(c.state);
    const recBox = h('input', { type: 'checkbox', checked: c.recurring, disabled: !author || !c.customer, onchange: e => recurring(c, e.target.checked, e.target) });
    return h('div', { class: 'roline stack tight' },
      h('div', { class: 'row' }, h('strong', { class: 'grow' }, c.customer ? h('a', { href: '#/applikationen/' + c.id, text: c.customer }) : 'Ohne Kunde'),
        pill(c.label, 'ro ro-' + c.state.replace(' ', '-'))),
      c.note ? h('div', { class: 'muted small', text: c.note }) : null,
      c.release ? h('a', { class: 'small', href: '#/release/' + c.release.id, text: 'Zum Release ' + c.release.name }) : null,
      author && (open || decided) ? h('div', { class: 'row wrap' },
        open ? [btn('Übernehmen', () => act(c, 'take'), true), btn('Nächstes Release', () => act(c, 'later')), btn('Auslassen', () => act(c, 'skip'))] : null,
        decided ? btn('Zurücksetzen', () => act(c, 'reset')) : null) : null,
      h('div', { class: 'row wrap' },
        h('label', { class: 'checkline' }, recBox, 'Immer dabei'),
        author ? (c.holdUntil ? btn('Sperre aufheben', () => hold(c, false)) : btn('Sperren', () => hold(c, true))) : null));
  });
  return h('aside', { class: 'panel', 'aria-label': 'Verteilung ' + a.name },
    h('div', { class: 'row' }, h('div', { class: 'grow' }, h('div', { class: 'kicker', text: a.cells.length + (a.cells.length === 1 ? ' Kunde' : ' Kunden') }), h('h2', { class: 'mt0', text: a.name })),
      h('button', { type: 'button', class: 'btn s', 'aria-label': 'Schliessen', text: '×', onclick: () => { matrixState.sel = ''; again(); } })),
    h('h3', { class: 'mt0', text: 'Zielversion' }),
    author ? h('div', { class: 'row' }, verInput, h('button', { type: 'button', class: 'btn', text: 'Setzen', onclick: saveTarget })) : h('p', { class: 'mt0', text: a.target || 'keine' }),
    h('p', { class: 'help mt0', text: a.target ? 'Gesetzt ' + (a.targetSource ? '(' + a.targetSource + ')' : '') + '. Liest das Inventar eine neuere Version ein, wird sie das neue Ziel.'
      : 'Ohne Ziel schlägt der Autopilot nichts vor. Liest das Inventar bei einem Kunden eine neuere Version als bei allen anderen, wird sie von selbst das Ziel.' }),
    h('h3', { class: 'mt0', text: 'Pro Kunde' }),
    h('div', { class: 'stack' }, ...rows),
    h('p', { class: 'help mt0', text: '«Übernehmen» legt im nächsten offenen Release des Kunden einen Eintrag an und verknüpft die Applikation. «Nächstes Release» überspringt dieses eine Release. «Auslassen» braucht einen Grund. Gesperrte Kunden bekommen keinen Vorschlag, bis die Sperre abläuft.' }));
}

// Server-Inventar (JSON aus dem PowerShell-Skript): Versionen der Applikationsliste aktualisieren, Windows-Updates ins Release.
let inv = null;
async function inventoryPage() {
  if (!can('Autor')) return setPage(note('Das Inventar einlesen dürfen Personen mit der Rolle Autor.'));
  // Neu zeichnen ohne Sprung an den Seitenanfang.
  const again = () => { const y = window.scrollY; inventoryPage().then(() => window.scrollTo(0, y)); };
  const head0 = head('Stammdaten', 'Server-Inventar einlesen', 'JSON-Datei aus dem Inventar-Skript: Programme werden mit der Applikationsliste abgeglichen, Teilkomponenten bleiben ausgeblendet.',
    link('#/applikationen', 'Zur Applikationsliste'));
  if (!inv) {
    const status = h('div');
    const file = h('input', { type: 'file', accept: '.json,.txt', 'aria-label': 'Inventar-Datei auswählen' });
    file.addEventListener('change', async () => {
      const f = file.files[0]; if (!f) return;
      status.replaceChildren(note('Datei wird gelesen …'));
      try {
        const [read, apps] = await Promise.all([api('/api/apps/inventory/read?name=' + encodeURIComponent(f.name), 'POST', undefined, f), api('/api/apps')]);
        inv = { read, apps, customer: read.customer, rel: !!read.release, kb: true, tab: 'changed', noiseOpen: false, ai: null,
          rows: read.rows.map(r => ({ ...r, sel: r.status === 'changed', target: r.appId })) };
        again();
      } catch (e) { status.replaceChildren(note(f.name + ': ' + e.message, 'bad')); }
    });
    return setPage(head0, h('section', { class: 'card stack' }, h('h2', { class: 'mt0', text: '1 · Datei' }),
      h('p', { class: 'muted', text: 'Eine Datei mit den Bereichen Applications und WindowsUpdates. Die Datei bleibt nicht gespeichert; im Audit-Trail stehen Dateiname, Server und die geänderten Versionen.' }), file, status));
  }
  const s = inv, r0 = s.read;
  const appById = new Map(s.apps.map(a => [a.id, a]));
  const mine = s.apps.filter(a => !s.customer || (a.customer || '').toLowerCase() === s.customer.toLowerCase()).sort((a, b) => a.name.localeCompare(b.name));
  const myApps = () => mine;
  const statusOf = (r) => r.target ? ((appById.get(r.target) || {}).version === r.version ? 'same' : 'changed') : 'new';
  const rows = s.rows.map(r => ({ r, st: statusOf(r) }));
  const count = (k) => rows.filter(x => x.st === k).length;
  const tile = (n, t) => h('div', { class: 'card tile' }, h('div', { class: 'muted', text: t }), h('div', { class: 'n', text: n }));
  const tabs = [['changed', 'Version neu (' + count('changed') + ')'], ['same', 'Gleich (' + count('same') + ')'], ['new', 'Nicht in der Liste (' + count('new') + ')'], ['noise', 'Ausgeblendet (' + r0.hidden + ')']];
  const picker = (r) => h('select', { 'aria-label': 'Applikation für ' + r.found, onchange: e => { r.target = e.target.value ? Number(e.target.value) : null; r.how = r.target ? 'von Hand zugeordnet' : 'nicht in der Liste'; r.sel = !!r.target; again(); } },
    h('option', { value: '', text: r.target ? '(nicht zuordnen)' : '(neu aufnehmen oder ignorieren)' }), ...myApps().map(a => h('option', { value: String(a.id), text: a.name, selected: a.id === r.target })));
  const tableFor = (tab) => {
    const list = rows.filter(x => x.st === tab);
    if (!list.length) return h('p', { class: 'muted', text: 'Hier ist nichts.' });
    return h('div', { class: 'scroll' }, h('table', null,
      h('thead', null, h('tr', null, ...[tab === 'new' ? 'Aufnehmen' : 'Ok', 'Gefunden als', 'Applikation in der Liste', 'Version'].map(c => h('th', { text: c })))),
      h('tbody', null, ...list.map(({ r }) => {
        const cur = r.target ? (appById.get(r.target) || {}).version : '';
        return h('tr', null,
          h('td', null, h('input', { type: 'checkbox', checked: r.sel, 'aria-label': r.found + ' übernehmen', onchange: e => { r.sel = e.target.checked; again(); } })),
          h('td', null, h('strong', { text: r.found }), h('div', { class: 'muted', text: r.how })),
          h('td', null, picker(r)),
          h('td', null, cur ? h('span', { class: 'muted', style: 'text-decoration:line-through', text: cur + ' ' }) : null, h('strong', { text: (cur ? '→ ' : '') + r.version })));
      }))));
  };
  const noiseBox = () => h('div', { class: 'stack' }, h('p', { class: 'muted', text: 'Das sind Teile anderer Programme. Sie werden nicht übernommen.' }),
    ...r0.noise.map(n => h('div', { class: 'row' }, h('strong', { text: String(n.count) }), h('span', { text: n.kind + ' (z. B. ' + n.example + ')' }))),
    r0.duplicates ? h('div', { class: 'row' }, h('strong', { text: String(r0.duplicates) }), h('span', { text: 'doppelt oder weitere Teile derselben Applikation' })) : null);
  const aiBtn = h('button', { type: 'button', class: 'btn s', text: 'Mit Assistent zuordnen', onclick: async (ev) => {
    const names = rows.filter(x => x.st === 'new').map(x => x.r.found);
    if (!names.length) return toast('Es gibt nichts zuzuordnen.');
    ev.target.disabled = true;
    try {
      const res = await api('/api/apps/inventory/assist', 'POST', { customer: s.customer, found: names });
      const byName = new Map(s.apps.map(a => [a.name.toLowerCase(), a]));
      let n = 0;
      for (const hnt of res.hints) { const r = s.rows.find(x => x.found === hnt.found), a = byName.get(hnt.app.toLowerCase()); if (r && a) { r.target = a.id; r.sel = true; r.how = 'Assistent: ' + (hnt.reason || hnt.app); n++; } }
      toast(n ? n + ' Vorschläge eingetragen. Bitte prüfen.' : 'Der Assistent fand keine sichere Zuordnung.'); again();
    } catch (e) { ev.target.disabled = false; fail(e); }
  } });
  const upd = s.rows.filter(r => r.sel && r.target && statusOf(r) === 'changed');
  const news = s.rows.filter(r => r.sel && !r.target);
  const useKb = s.kb && s.rel && r0.release && r0.kbs.length > 0;
  const parts = [];
  if (upd.length) parts.push(upd.length + (upd.length === 1 ? ' Version aktualisieren' : ' Versionen aktualisieren'));
  if (news.length) parts.push(news.length + ' Applikationen aufnehmen');
  if (useKb) parts.push(r0.kbs.length + ' KBs ins Release');
  const commit = async (ev) => {
    ev.target.disabled = true;
    try {
      const month = (r0.kbs.map(k => k.installedOn).find(Boolean) || '').split('-').slice(1).join('.');
      const res = await api('/api/apps/inventory/commit', 'POST', { file: r0.file, computer: r0.computer, customer: s.customer, releaseId: useKb ? r0.release.id : null,
        updates: upd.map(r => ({ appId: r.target, version: r.version, found: r.found })), news: news.map(r => ({ name: r.found, version: r.version })), kbs: useKb ? r0.kbs : [], month });
      inv = null; toast(res.updated + ' Versionen aktualisiert, ' + res.added + ' aufgenommen' + (res.kbs ? ', KBs ins Release eingetragen.' : '.')); location.hash = '#/applikationen';
    } catch (e) { ev.target.disabled = false; fail(e); }
  };
  const custSel = h('select', { 'aria-label': 'Kunde', onchange: e => { s.customer = e.target.value; s.rows.forEach(r => { if (r.target && !myApps().some(a => a.id === r.target)) { r.target = null; r.sel = false; } }); again(); } },
    h('option', { value: '', text: '(alle Kunden)', selected: !s.customer }), ...r0.customers.map(c => h('option', { value: c, text: c, selected: c === s.customer })));
  setPage(head0,
    h('section', { class: 'card stack' }, h('h2', { class: 'mt0', text: '1 · Datei' }),
      h('div', { class: 'grid2' }, field('Datei', h('div', { text: r0.file })), field('Server', h('div', { text: r0.computer || '–' })), field('Stand', h('div', { text: r0.timestamp || '–' })), field('Kunde', custSel)),
      r0.release ? h('label', { class: 'row' }, h('input', { type: 'checkbox', checked: s.rel, onchange: e => { s.rel = e.target.checked; again(); } }),
        h('span', null, 'In der Datei steht Release «', h('strong', { text: r0.release.name }), '» (', r0.release.status, '). KBs dort eintragen.'))
        : note(r0.releaseName ? 'Das Release «' + r0.releaseName + '» gibt es in der App nicht. Es wird nur die Applikationsliste aktualisiert.' : 'Die Datei nennt kein Release. Es wird nur die Applikationsliste aktualisiert.', 'warn'),
      h('div', { class: 'row' }, h('button', { type: 'button', class: 'btn s', text: 'Andere Datei', onclick: () => { inv = null; again(); } }))),
    h('section', { class: 'card stack' }, h('h2', { class: 'mt0', text: '2 · Applikationen abgleichen' }),
      h('div', { class: 'tiles' }, tile(r0.total, 'Einträge in der Datei'), tile(r0.hidden + r0.duplicates, 'ausgeblendet'), tile(count('changed'), 'Version neu'), tile(count('new'), 'nicht in der Liste')),
      h('div', { class: 'tabs', role: 'tablist', 'aria-label': 'Ergebnis' }, ...tabs.map(([id, label]) => h('button', { type: 'button', role: 'tab', class: s.tab === id ? 'on' : '', 'aria-selected': String(s.tab === id), onclick: () => { s.tab = id; again(); } }, label))),
      s.tab === 'new' && assistantOn !== false ? h('div', { class: 'row' }, aiBtn, h('span', { class: 'muted', text: 'Sendet nur Programm- und Applikationsnamen, nie den Servernamen. Vorschläge prüfen Sie hier.' })) : null,
      s.tab === 'noise' ? noiseBox() : tableFor(s.tab),
      h('p', { class: 'muted mt0', text: 'Übernommen wird nur die Version. Name, Verantwortliche und Kritikalität bleiben. Eine von Hand geänderte Zuordnung merkt sich die App für den nächsten Import.' })),
    r0.kbs.length ? h('section', { class: 'card stack' }, h('h2', { class: 'mt0', text: '3 · Windows-Updates (KB)' }),
      h('label', { class: 'row' }, h('input', { type: 'checkbox', checked: useKb, disabled: !r0.release || !s.rel, onchange: e => { s.kb = e.target.checked; again(); } }), 'Als Eintrag ins Release übernehmen'),
      h('div', { class: 'scroll' }, h('table', null, h('thead', null, h('tr', null, ...['KB', 'Art', 'Installiert'].map(c => h('th', { text: c })))),
        h('tbody', null, ...r0.kbs.map(k => h('tr', null, h('td', null, h('strong', { text: k.id })), h('td', { text: k.kind }), h('td', { text: k.installedOn })))))) ) : null,
    h('div', { class: 'row' }, h('button', { type: 'button', class: 'btn p', text: parts.length ? parts.join(', ') : 'Nichts ausgewählt', disabled: !parts.length, onclick: commit }),
      link('#/applikationen', 'Abbrechen')));
}

// Import einer ganzen Datei in vier Schritten: je Blatt ein Ziel wählen, zuordnen, prüfen, alles in einem Schritt speichern.
// Der Zustand bleibt beim Wechsel der Seite erhalten, bis die Datei entfernt oder gespeichert ist.
let appImport = null;
const IMPORT_STEPS = ['Datei und Blätter', 'Zuordnen', 'Vorschau', 'Gespeichert'];
const TARGETS = [['app', 'Applikationsliste'], ['list', 'Eigene Liste'], ['form', 'Formular'], ['skip', 'Überspringen']];
const TARGET_TEXT = Object.fromEntries(TARGETS);

/** Name einer eigenen Liste aus dem Blatt- oder Tabellennamen. */
function listNameOf(file, name) {
  const m = name.match(/^Blatt «(.*)»$/); if (m) return m[1];
  const w = name.match(/^Tabelle \d+ · (.+)$/); if (w) return w[1];
  return file.replace(/\.[^.]+$/, '') + ' · ' + name;
}

/** Erste Spalte als Schlüssel, wenn sie in jeder Zeile gefüllt und eindeutig ist; sonst ohne Schlüssel (Inhalt ersetzen). */
function keyOf(t) {
  const v = t.rows.map(r => (r[0] || '').trim().toLowerCase());
  return v.length && v.every(Boolean) && new Set(v).size === v.length ? t.header[0] : '';
}

function sheetState(read, t) {
  return { target: t.guess, mapping: t.mapping.map(m => m.field), sure: t.mapping.map(m => m.sure), template: t.template, values: {}, customer: '',
    retire: false, saveTemplate: true, name: listNameOf(read.file, t.name), key: keyOf(t) };
}

const rowsText = (t) => t.rows.length === 0 ? 'nur eine Zeile' : t.rows.length + (t.rows.length === 1 ? ' Zeile' : ' Zeilen');

// ---------- Hilfe beim Import: Spalten zuordnen, Daten bereinigen ----------
// Alles sind Vorschläge. «Übernehmen» ändert nur die gelesene Tabelle im Browser; gespeichert wird wie immer im letzten Schritt.
const oneLine = (v) => String(v == null ? '' : v).split(/[\n\r \t]+/).filter(Boolean).join(' ');

function aiState(x) { return x.ai || (x.ai = { samples: true, cols: null, rules: null, extra: [], decided: {}, cleaned: 0, original: null }); }

/** Wendet einen Bereinigungs-Vorschlag auf die gelesene Tabelle an: Werte ersetzen, leere Zellen füllen, Zeilen weglassen. */
function applyClean(t, x, hint) {
  const ai = aiState(x);
  if (!ai.original) ai.original = { rows: t.rows.map(r => r.slice()), lines: t.lines.slice() };
  hint.replace.forEach(r => { const from = new Set(r.from);
    t.rows.forEach(row => { if (from.has(oneLine(row[r.column]))) { while (row.length <= r.column) row.push(''); row[r.column] = r.to; } }); });
  hint.fill.forEach(f => { const k = t.lines.indexOf(f.line); if (k < 0) return; const row = t.rows[k];
    while (row.length <= f.column) row.push(''); if (!oneLine(row[f.column])) row[f.column] = f.value; });
  if (hint.drop.length) { const d = new Set(hint.drop), keep = t.lines.map(l => !d.has(l));
    t.rows = t.rows.filter((_, k) => keep[k]); t.lines = t.lines.filter((_, k) => keep[k]); }
  ai.decided[hint.id] = 'ok'; ai.cleaned++;
}

/** Vorschlag des Assistenten passt noch zur Tabelle (Werte nach anderen Übernahmen noch vorhanden). */
function hintStillFits(t, hint) {
  return hint.replace.every(r => t.rows.some(row => r.from.includes(oneLine(row[r.column]))));
}

/** Zeigt, was genau an den Anbieter ginge, ohne etwas zu senden. */
async function showRequest(url, body, box) {
  try { const r = await api(url, 'POST', Object.assign({}, body, { dryRun: true }));
    box.replaceChildren(h('details', { class: 'guide', open: true }, h('summary', { text: r.local ? 'Anfrage an das Sprachmodell im eigenen Netz' : 'Genau das geht an ' + (PROVIDER_NAMES[r.provider] || r.provider) }),
      h('pre', { class: 'request', text: r.request || 'Nichts: dafür braucht es den Assistenten nicht.' }))); }
  catch (e) { box.replaceChildren(note(e.message, 'bad')); }
}

async function appImportPage() {
  if (!can('Autor')) return setPage(note('Importieren dürfen Personen mit der Rolle Autor.'));
  const s = appImport || (appImport = { step: 1 });
  if (s.step === 2 && (assistantOn === null || !assistantInfo)) { try { assistantInfo = await api('/api/assistant'); assistantOn = assistantInfo.configured; } catch { assistantInfo = null; assistantOn = false; } }
  const box = h('div', { class: 'stack' });
  const go = (n) => { s.step = n; appImportPage(); };
  const remove = () => { appImport = null; appImportPage(); };
  const T = (i) => s.read.tables[i];
  const chosen = s.read ? s.sheets.map((_, i) => i).filter(i => s.sheets[i].target !== 'skip') : [];
  if (s.read && !chosen.includes(s.cur)) s.cur = chosen[0];
  const appReq = (i) => { const t = T(i), x = s.sheets[i];
    return { file: s.read.file, table: t.name, header: t.header, rows: t.rows, lines: t.lines, mapping: x.mapping, defaultCustomer: x.customer || '',
      values: x.values, retireMissing: !!x.retire, fileHash: s.read.hash, saveTemplate: x.saveTemplate !== false, cleaned: x.ai ? x.ai.cleaned : 0 }; };
  const listReq = (i) => { const t = T(i), x = s.sheets[i], form = x.target === 'form';
    return { file: s.read.file, table: t.name, name: x.name, kind: form ? 'Formular' : 'Tabelle', header: t.header,
      rows: form ? [t.headerCells].concat(t.rows) : t.rows, lines: form ? [Math.max(1, (t.lines[0] || 2) - 1)].concat(t.lines) : t.lines,
      key: form ? '' : x.key, fileHash: s.read.hash }; };
  const preview = (i) => s.sheets[i].target === 'app' ? api('/api/apps/import/preview', 'POST', appReq(i)) : api('/api/lists/import/preview', 'POST', listReq(i));
  const sheetTabs = () => h('div', { class: 'tabs', role: 'tablist', 'aria-label': 'Blätter' }, ...chosen.map(i => h('button', { type: 'button', role: 'tab', class: s.cur === i ? 'on' : '',
    'aria-selected': String(s.cur === i), onclick: () => { s.cur = i; appImportPage(); } }, T(i).name, ' ', pill(TARGET_TEXT[s.sheets[i].target], 'tgt'))));

  if (s.step === 1) {
    const file = h('input', { type: 'file', accept: '.xlsx,.docx,.csv', 'aria-label': 'Datei auswählen' });
    const status = h('div');
    file.addEventListener('change', async () => {
      const f = file.files[0]; if (!f) return;
      status.replaceChildren(note('Datei wird gelesen …'));
      try { const read = await api('/api/apps/import/read?name=' + encodeURIComponent(f.name), 'POST', undefined, f);
        appImport = { step: 1, read, size: f.size, sheets: read.tables.map(t => sheetState(read, t)) }; appImportPage(); }
      catch (e) { status.replaceChildren(note(f.name + ': ' + e.message, 'bad')); }
    });
    const setAll = (fn) => { s.sheets.forEach((x, i) => { x.target = fn(i); }); appImportPage(); };
    const count = (k) => s.sheets.filter(x => x.target === k).length;
    const word = s.read && s.read.file.toLowerCase().endsWith('.docx');
    box.append(h('div', { class: 'two' },
      h('section', { class: 'card stack' },
        h('div', { class: 'dropzone' }, field(s.read ? 'Andere Datei wählen' : 'Datei wählen (Excel, Word oder CSV)', file),
          s.read ? h('div', { class: 'row' }, h('div', { class: 'grow' }, h('strong', { text: s.read.file }),
            h('div', { class: 'muted', text: fmtSize(s.size) + ' · ' + s.read.tables.length + (word ? (s.read.tables.length === 1 ? ' Tabelle' : ' Tabellen') : (s.read.tables.length === 1 ? ' Blatt' : ' Blätter')) })),
            h('button', { type: 'button', class: 'btn', text: 'Datei entfernen', onclick: remove })) : null),
        status,
        s.read ? [h('div', { class: 'row' }, h('h2', { class: 'mt0 grow', text: word ? 'Was soll mit jeder Tabelle geschehen?' : 'Was soll mit jedem Blatt geschehen?' }),
            h('button', { type: 'button', class: 'btn s', text: 'Alle als eigene Liste', onclick: () => setAll(i => T(i).rows.length ? 'list' : 'form') }),
            h('button', { type: 'button', class: 'btn s', text: 'Alle überspringen', onclick: () => setAll(() => 'skip') }),
            h('button', { type: 'button', class: 'btn s', text: 'Vorschlag', onclick: () => setAll(i => T(i).guess) })),
          h('div', { class: 'scroll' }, h('table', { class: 'sheets' }, h('thead', null, h('tr', null, ...['Blatt', 'Inhalt', 'Spalten', 'Ziel'].map(x => h('th', { text: x })))),
            h('tbody', null, ...s.read.tables.map((t, i) => h('tr', { class: s.sheets[i].target === 'skip' ? 'retired' : '' },
              h('td', null, h('strong', { text: t.name }), t.template ? h('div', { class: 'muted small', text: 'Vorlage bekannt' }) : null),
              h('td', { class: 'nowrap', text: rowsText(t) + ', ' + t.header.length + ' Spalten' }),
              h('td', { class: 'muted small', text: t.header.slice(0, 4).map(c => c.length > 24 ? c.slice(0, 23) + '…' : c).join(' · ') + (t.header.length > 4 ? ' …' : '') }),
              h('td', null, h('select', { 'aria-label': 'Ziel für ' + t.name, onchange: e => { s.sheets[i].target = e.target.value; appImportPage(); } },
                  ...TARGETS.map(([k, l]) => h('option', { value: k, text: l, selected: s.sheets[i].target === k }))),
                s.sheets[i].target === t.guess ? null : h('div', { class: 'muted small', text: 'Vorschlag: ' + TARGET_TEXT[t.guess] }))))))),
          h('div', { class: 'msg ' + (chosen.length ? 'ok' : 'warn'), role: 'status', text: chosen.length
            ? `${chosen.length} von ${s.read.tables.length} werden übernommen: ${count('app')} in die Applikationsliste, ${count('list')} als eigene Liste, ${count('form')} als Formular.`
            : 'Es ist nichts zum Übernehmen gewählt.' })] : null),
      h('aside', { class: 'card stack' }, h('h2', { class: 'mt0', text: 'Die Ziele' }),
        h('dl', { class: 'facts' },
          h('dt', { text: 'Applikationsliste' }), h('dd', { text: 'Zeilen werden Applikationen. Abgleich über Name und Kunde, Releases können darauf verweisen.' }),
          h('dt', { text: 'Eigene Liste' }), h('dd', { text: 'Alle Spalten wie in der Datei, z. B. Server oder Kontakte. Abgleich über eine Schlüsselspalte.' }),
          h('dt', { text: 'Formular' }), h('dd', { text: 'Für Tabellen mit nur einer Zeile, etwa ein Unterzeichnungsblatt: jede Zelle wird Feld und Wert.' }),
          h('dt', { text: 'Überspringen' }), h('dd', { text: 'Wird nicht gespeichert.' })),
        h('h2', { class: 'mt0', text: 'Was gelesen wird' }),
        h('ul', { class: 'plainlist' }, h('li', { text: 'Excel (.xlsx): jedes Tabellenblatt, die erste Zeile mit Inhalt als Spaltenköpfe.' }),
          h('li', { text: 'Word (.docx): jede Tabelle im Dokument. Absätze in einer Zelle bleiben erhalten.' }), h('li', { text: 'CSV mit Komma oder Strichpunkt.' }),
          h('li', { text: 'Verbundene Zellen werden aufgefüllt. Die Datei selbst wird nicht abgelegt; «Datei entfernen» verwirft sie.' })))));
  }

  if (s.step === 2) {
    const i = s.cur, t = T(i), x = s.sheets[i];
    let content;
    if (x.target === 'app') {
      const vals = h('div', { class: 'stack tight' });
      const loadValues = async () => {
        try { const p = await api('/api/apps/import/preview', 'POST', appReq(i));
          vals.replaceChildren(...(p.criticalityValues.length ? p.criticalityValues.map(c => h('div', { class: 'valrow' }, h('span', { class: 'mono', text: c.raw }), '→',
            select(CRIT, x.values[c.raw] || c.suggested, { 'aria-label': 'Kritikalität für ' + c.raw, onchange: e => { x.values[c.raw] = e.target.value; } }),
            h('span', { class: 'muted', text: c.count + '×' }))) : [h('p', { class: 'muted mt0', text: 'Keine Spalte für Kritikalität zugeordnet oder keine Werte.' })]));
        } catch (e) { vals.replaceChildren(note(e.message, 'warn')); }
      };
      const examples = (c) => t.rows.map(r => r[c]).filter(Boolean).slice(0, 2).join(', ');
      const cust = h('input', { list: 'custlist2', value: x.customer, placeholder: 'z. B. Musterbank AG', 'aria-label': 'Kunde für Zeilen ohne Kunden-Spalte', oninput: e => { x.customer = e.target.value; }, onchange: () => loadRules() });
      const ai = aiState(x), A = assistantInfo;
      const canAi = !!(A && A.configured && A.import), aiHint = A && A.setup && A.import && !A.local && A.key !== 'ok';
      const colHint = (c) => ai.cols && ai.cols.find(k => k.column === c);
      const takeCol = (k) => { x.mapping[k.column] = k.field; x.sure[k.column] = true; ai.decided['col' + k.column] = 'ok'; ai.rules = null; appImportPage(); };
      const cleanBody = () => ({ table: t.name, header: t.header, rows: t.rows, lines: t.lines, mapping: x.mapping, defaultCustomer: x.customer || '' });
      const cleanBox = h('div', { class: 'stack tight' }), cleanMsg = h('div'), colMsg = h('div');
      const drawClean = () => {
        const list = (Array.isArray(ai.rules) ? ai.rules : []).concat(ai.extra.filter(k => !ai.decided[k.id] && hintStillFits(t, k))).filter(k => ai.decided[k.id] !== 'no' && ai.decided[k.id] !== 'ok');
        cleanBox.replaceChildren(...(ai.rules === 'loading' ? [h('p', { class: 'muted mt0', text: 'Daten werden geprüft …' })]
          : list.length ? list.map(k => h('div', { class: 'cleanrow' + (k.info ? ' info' : '') },
              h('div', { class: 'stack tight' }, h('div', { class: 'row' }, h('strong', { text: k.title }), pill(k.source === 'Assistent' ? 'Assistent' : k.info ? 'Hinweis' : 'Regel', k.source === 'Assistent' ? 'ai' : k.info ? 'warn' : 'tgt')),
                h('span', { class: 'mono small', text: k.before }), h('span', { class: 'mono small after', text: '→ ' + k.after }), h('span', { class: 'muted small', text: k.why })),
              k.info ? h('button', { type: 'button', class: 'btn s', text: 'Verstanden', onclick: () => { ai.decided[k.id] = 'no'; drawClean(); } })
                : h('div', { class: 'row' }, h('button', { type: 'button', class: 'btn s p', text: 'Übernehmen', onclick: () => { applyClean(t, x, k); ai.rules = null; appImportPage(); } }),
                    h('button', { type: 'button', class: 'btn s', text: 'Ablehnen', onclick: () => { ai.decided[k.id] = 'no'; drawClean(); } }))))
          : [h('p', { class: 'muted mt0', text: 'Nichts gefunden: keine abweichenden Schreibweisen, keine doppelten Zeilen, keine leeren Pflichtfelder.' })]),
          ai.cleaned ? h('div', { class: 'row' }, h('span', { class: 'muted grow', text: ai.cleaned + (ai.cleaned === 1 ? ' Bereinigung übernommen.' : ' Bereinigungen übernommen.') + ' Die Vorschau zeigt das Ergebnis; gespeichert wird erst im letzten Schritt.' }),
            h('button', { type: 'button', class: 'btn s', text: 'Alle Bereinigungen zurücksetzen', onclick: () => { t.rows = ai.original.rows; t.lines = ai.original.lines;
              Object.assign(ai, { original: null, cleaned: 0, decided: {}, rules: null }); appImportPage(); } })) : null);
      };
      const loadRules = async () => { ai.rules = 'loading'; drawClean();
        try { ai.rules = (await api('/api/apps/import/assist/clean', 'POST', cleanBody())).hints; } catch (e) { ai.rules = []; cleanMsg.replaceChildren(note(e.message, 'warn')); }
        drawClean(); };
      const askCols = async (ev) => { ev.target.disabled = true; colMsg.replaceChildren(note('Der Assistent prüft die Spalten …', 'ok'));
        try { ai.cols = (await api('/api/apps/import/assist/columns', 'POST', { table: t.name, header: t.header, rows: t.rows.slice(0, 20), samples: ai.samples })).hints;
          appImportPage(); } catch (e) { colMsg.replaceChildren(note(e.message, 'bad')); ev.target.disabled = false; } };
      const askClean = async (ev) => { ev.target.disabled = true; cleanMsg.replaceChildren(note('Der Assistent gleicht Namen und Werte ab …', 'ok'));
        try { const r = await api('/api/apps/import/assist/clean-ai', 'POST', cleanBody());
          ai.extra = r.hints; cleanMsg.replaceChildren(note(r.nothing ? 'Es gibt nichts abzugleichen: keine bereits erfassten Namen und keine unbekannten Werte.'
            : r.hints.length ? r.hints.length + ' Vorschläge des Assistenten, unten eingereiht.' : 'Der Assistent hat nichts gefunden.', 'ok')); drawClean(); }
        catch (e) { cleanMsg.replaceChildren(note(e.message, 'bad')); } ev.target.disabled = false; };
      const sends = A && A.local ? 'Sprachmodell im eigenen Netz, nichts verlässt das Haus.'
        : A ? 'Mit Ihrem Firmenkonto bei ' + (PROVIDER_NAMES[A.provider] || A.provider) + '. Gesendet werden nur Spaltenköpfe und höchstens fünf Beispielzeilen, Personen, E-Mail-Adressen und Telefonnummern maskiert. Nie die ganze Datei. Banken und Spitäler: vorher mit Compliance und Datenschutz klären.' : '';
      const reqBox = h('div'), reqBox2 = h('div');
      const strong90 = ai.cols ? ai.cols.filter(k => k.confidence >= 90 && x.mapping[k.column] !== k.field) : [];
      const aiCard = canAi ? h('section', { class: 'card stack aicard' }, h('div', { class: 'row' }, h('h2', { class: 'mt0 grow', text: '✦ Assistent: Spalten zuordnen' }),
          strong90.length ? h('button', { type: 'button', class: 'btn s', text: 'Alle ab 90 % übernehmen (' + strong90.length + ')', onclick: () => { strong90.forEach(k => { x.mapping[k.column] = k.field; x.sure[k.column] = true; }); ai.rules = null; appImportPage(); } }) : null,
          h('button', { type: 'button', class: 'btn s' + (ai.cols ? '' : ' p'), text: ai.cols ? 'Nochmals vorschlagen' : 'Spalten vorschlagen lassen', onclick: askCols })),
        h('p', { class: 'muted mt0', text: 'Der Assistent schlägt pro Spalte ein Feld vor, mit Sicherheit und Begründung. Übernommen wird nur, was Sie anklicken. Ihre Vorlagen haben Vorrang.' }),
        h('div', { class: 'row' }, h('label', { class: 'checkline grow' }, h('input', { type: 'checkbox', checked: ai.samples, onchange: e => { ai.samples = e.target.checked; } }), 'Bis zu fünf Beispielzeilen mitsenden (Trefferquote besser)'),
          h('button', { type: 'button', class: 'btn s', text: 'Anfrage ansehen', onclick: () => showRequest('/api/apps/import/assist/columns', { table: t.name, header: t.header, rows: t.rows.slice(0, 20), samples: ai.samples }, reqBox) })),
        h('p', { class: 'muted small mt0', text: sends }), colMsg, reqBox)
        : aiHint ? h('p', { class: 'muted' }, 'Der Assistent kann beim Zuordnen helfen: ', h('a', { href: '#/konto', text: 'eigenen Schlüssel unter «Mein Konto» hinterlegen' }), '.') : null;
      const cleanCard = h('section', { class: 'card stack' }, h('div', { class: 'row' }, h('h2', { class: 'mt0 grow', text: 'Daten bereinigen' }),
          canAi ? h('button', { type: 'button', class: 'btn s', text: '✦ Namen und Werte mit dem Assistenten abgleichen', onclick: askClean }) : null,
          canAi ? h('button', { type: 'button', class: 'btn s', text: 'Anfrage ansehen', onclick: () => showRequest('/api/apps/import/assist/clean-ai', cleanBody(), reqBox2) }) : null),
        h('p', { class: 'muted mt0', text: 'Die Regeln (Schreibweisen, doppelte Zeilen, leere Felder) laufen nur auf diesem Server.' + (canAi ? ' Der Assistent bekommt für den Abgleich nur Applikationsnamen und unbekannte Werte von Kritikalität und Status.' : '') + ' Fehlendes wird nie geraten.' }),
        cleanMsg, reqBox2, cleanBox);
      content = h('div', { class: 'two' },
        h('section', { class: 'card stack' }, h('h2', { class: 'mt0', text: 'Spalten zuordnen' }),
          h('p', { class: 'muted mt0', text: x.template ? 'Diese Spalten kennt Release Master schon: die gemerkte Zuordnung ist eingesetzt.' : 'Vorschlag aus den Spaltenköpfen. Name und Kunde zusammen erkennen eine Applikation wieder, damit beim nächsten Import nichts doppelt entsteht.' }),
          h('div', { class: 'scroll' }, h('table', null, h('thead', null, h('tr', null, ...['Spalte in der Datei', 'Beispielwerte', 'Feld in Release Master', 'Erkennung'].concat(ai.cols ? ['Vorschlag des Assistenten'] : []).map(c => h('th', { text: c })))),
            h('tbody', null, ...t.header.map((col, c) => { const k = colHint(c);
              return h('tr', null, h('td', null, h('strong', { text: col })), h('td', { class: 'muted', text: examples(c) || '–' }),
              h('td', null, h('select', { 'aria-label': 'Feld für ' + col, onchange: e => { x.mapping[c] = e.target.value; x.sure[c] = true; e.target.closest('tr').children[3].replaceChildren(pill('Gewählt', 'ok')); loadValues(); loadRules(); } },
                ...s.read.choices.map(o => h('option', { value: o, text: o, selected: o === x.mapping[c] })))),
              h('td', null, x.sure[c] ? pill('Sicher', 'ok') : pill('Bitte prüfen', 'warn')),
              ai.cols ? h('td', null, k ? h('div', { class: 'stack tight' }, h('div', { class: 'row' }, h('strong', { text: k.field }), pill(k.confidence + ' %', k.confidence >= 90 ? 'ok' : k.confidence >= 70 ? 'warn' : '')),
                  k.reason ? h('span', { class: 'muted small', text: k.reason }) : null,
                  x.mapping[c] === k.field ? h('span', { class: 'muted small', text: '✓ eingesetzt' })
                    : h('div', null, h('button', { type: 'button', class: 'btn s', text: 'Übernehmen', onclick: () => takeCol(k) })))
                : h('span', { class: 'muted', text: '–' })) : null);
            })))),
          h('label', { class: 'checkline' }, h('input', { type: 'checkbox', checked: x.saveTemplate !== false, onchange: e => { x.saveTemplate = e.target.checked; } }),
            'Zuordnung als Vorlage merken, damit der nächste Import mit denselben Spalten ohne diesen Schritt geht')),
        h('aside', { class: 'card stack' }, h('h2', { class: 'mt0', text: 'Kunde' }),
          field('Kunde für Zeilen ohne Kunden-Spalte', cust), h('datalist', { id: 'custlist2' }, ...s.read.customers.map(c => h('option', { value: c }))),
          h('div', null, h('button', { type: 'button', class: 'btn s', text: 'Blattname übernehmen: ' + listNameOf(s.read.file, t.name), onclick: () => { x.customer = listNameOf(s.read.file, t.name); cust.value = x.customer; } })),
          h('h2', { class: 'mt0', text: 'Werte übersetzen' }), h('p', { class: 'muted mt0', text: 'Die Datei nutzt eigene Stufen, Release Master feste Begriffe.' }), vals,
          h('p', { class: 'muted mt0', text: '«Weitere Angaben» werden mit ihrem Spaltennamen gespeichert und sind durchsuchbar. «Nicht übernehmen» bleibt draussen.' })));
      content = [aiCard, content, cleanCard];
      loadValues();
      if (ai.rules === null || ai.rules === 'loading') loadRules(); else drawClean();
    } else {
      const form = x.target === 'form';
      const sample = form ? [t.headerCells].concat(t.rows).slice(0, 6) : t.rows.slice(0, 6);
      const pairs = h('div');
      if (form) preview(i).then(p => pairs.replaceChildren(h('dl', { class: 'facts pre' }, ...p.pairs.flatMap(f => [h('dt', { text: f.field }), h('dd', { text: f.value || '–' })]))))
        .catch(e => pairs.replaceChildren(note(e.message, 'warn')));
      content = h('div', { class: 'two' },
        h('section', { class: 'card stack' }, h('h2', { class: 'mt0', text: form ? 'Inhalt der Tabelle' : 'Erste Zeilen' }),
          h('div', { class: 'scroll' }, h('table', { class: 'cells' }, form ? null : h('thead', null, h('tr', null, ...t.header.map(c => h('th', { text: c })))),
            h('tbody', null, ...sample.map(r => h('tr', null, ...(form ? r : t.header.map((_, c) => r[c])).map(v => h('td', { text: v || '' }))))))),
          form ? null : h('p', { class: 'muted mt0', text: t.rows.length > 6 ? `… und ${t.rows.length - 6} weitere Zeilen. Gespeichert werden alle ${t.header.length} Spalten.` : `Gespeichert werden alle ${t.header.length} Spalten.` }),
          form ? [h('h2', { class: 'mt0', text: 'So wird es gespeichert' }), pairs] : null),
        h('aside', { class: 'card stack' }, h('h2', { class: 'mt0', text: form ? 'Formular' : 'Eigene Liste' }),
          field(form ? 'Name des Formulars' : 'Name der Liste', h('input', { value: x.name, maxlength: '200', oninput: e => { x.name = e.target.value; } })),
          h('p', { class: 'muted mt0', text: 'Gibt es schon eine Liste mit diesem Namen, wird sie ergänzt. So lässt sich dieselbe Datei später wieder einlesen.' }),
          form ? h('p', { class: 'muted mt0', text: 'Ein Formular wird bei jedem Import durch den neuen Stand ersetzt.' })
            : [field('Schlüsselspalte', h('select', { 'aria-label': 'Schlüsselspalte', onchange: e => { x.key = e.target.value; } },
                h('option', { value: '', text: 'Keine: Inhalt bei jedem Import ersetzen', selected: !x.key }), ...t.header.map(c => h('option', { value: c, text: c, selected: x.key === c })))),
              h('p', { class: 'muted mt0', text: 'Mit Schlüssel werden Zeilen wiedererkannt: neue kommen dazu, vorhandene werden aktualisiert, leere Zellen ändern nichts.' })]));
    }
    box.append(sheetTabs(), ...[].concat(content).filter(Boolean));
  }

  if (s.step === 3) {
    if (!s.previews) {
      s.previews = {};
      await Promise.all(chosen.map(async i => { try { s.previews[i] = { p: await preview(i) }; } catch (e) { s.previews[i] = { error: e.message }; } }));
    }
    const sum = (i) => { const r = s.previews[i]; if (r.error) return null; const p = r.p;
      return s.sheets[i].target === 'app' ? [p.new, p.changed, p.unchanged, p.errors] : [p.new, p.updated, p.unchanged, p.skipped]; };
    const overview = h('section', { class: 'card stack' }, h('h2', { class: 'mt0', text: 'Was gespeichert wird' }),
      h('div', { class: 'scroll' }, h('table', null, h('thead', null, h('tr', null, ...['Blatt', 'Ziel', 'Neu', 'Geändert', 'Unverändert', 'Übersprungen', 'Hinweis'].map(c => h('th', { text: c })))),
        h('tbody', null, ...chosen.map(i => { const n = sum(i), r = s.previews[i];
          return h('tr', { class: 'clickrow' + (s.cur === i ? ' on' : ''), onclick: () => { s.cur = i; appImportPage(); } },
            h('td', null, h('strong', { text: T(i).name })), h('td', { text: TARGET_TEXT[s.sheets[i].target] + (s.sheets[i].target === 'app' ? '' : ' «' + r.p?.name + '»') }),
            ...(n ? n.map(v => h('td', { text: v })) : [h('td', { colspan: '4' }, pill('Fehler', 'bad'))]),
            h('td', { class: 'muted', text: r.error || r.p.message || (r.p.missing && r.p.missing.length ? r.p.missing.length + ' fehlen in der Datei' : '') }));
        })))));
    const i = s.cur, x = s.sheets[i], r = s.previews[i];
    let detail = null;
    if (r && r.error) detail = note(T(i).name + ': ' + r.error + ' Bitte im Schritt «Zuordnen» anpassen.', 'bad');
    else if (r && x.target === 'app') {
      const p = r.p;
      const B = { 'Neu': 'imp-neu', 'Geändert': 'imp-geaendert', 'Unverändert': 'imp-gleich', 'Fehler': 'bad' };
      const tbody = h('tbody');
      const drawRows = () => tbody.replaceChildren(...p.rows.filter(row => !s.filter || row.status === s.filter).slice(0, 500).map(row => h('tr', null,
        h('td', null, pill(row.status, B[row.status])), h('td', { class: 'muted', text: row.line }), h('td', null, h('strong', { text: row.name })), h('td', { text: row.customer || '–' }),
        h('td', null, row.message ? row.message : row.changes.length ? h('div', { class: 'stack tight' }, ...row.changes.map(c => h('span', { text: c }))) : h('span', { class: 'muted', text: row.status === 'Neu' ? 'wird angelegt' : 'keine Änderung' })))));
      const chips = h('div', { class: 'chips' });
      const drawChips = () => chips.replaceChildren(...[['', 'Alle ' + p.rows.length], ['Neu', p.new + ' neu'], ['Geändert', p.changed + ' geändert'], ['Fehler', p.errors + ' Fehler'], ['Unverändert', p.unchanged + ' unverändert']]
        .map(([k, l]) => h('button', { type: 'button', class: 'chip' + ((s.filter || '') === k ? ' on' : ''), 'aria-pressed': String((s.filter || '') === k), text: l, onclick: () => { s.filter = k; drawChips(); drawRows(); } })));
      drawChips(); drawRows();
      detail = h('section', { class: 'card stack' }, h('h2', { class: 'mt0', text: T(i).name + ': Applikationen' }), chips,
        h('div', { class: 'scroll' }, h('table', null, h('thead', null, h('tr', null, ...['Status', 'Zeile', 'Applikation', 'Kunde', 'Was passiert'].map(c => h('th', { text: c })))), tbody)),
        p.rows.length > 500 ? h('p', { class: 'muted', text: 'Angezeigt sind die ersten 500 Zeilen. Gespeichert werden alle.' }) : null,
        p.missing.length ? h('div', { class: 'msg warn row' }, h('span', { class: 'grow' }, h('strong', { text: p.missing.length + (p.missing.length === 1 ? ' Applikation fehlt' : ' Applikationen fehlen') + ' in der Datei ' }),
          '(' + p.missing.slice(0, 5).join(', ') + (p.missing.length > 5 ? ' …' : '') + '). Was soll mit ihnen geschehen?'),
          h('select', { 'aria-label': 'Umgang mit fehlenden Applikationen', onchange: e => { x.retire = e.target.value === 'retire'; s.previews = null; appImportPage(); } },
            h('option', { value: 'keep', text: 'Unverändert lassen', selected: !x.retire }), h('option', { value: 'retire', text: 'Als ausser Betrieb markieren', selected: !!x.retire }))) : null);
    } else if (r) {
      const p = r.p;
      detail = h('section', { class: 'card stack' }, h('h2', { class: 'mt0', text: T(i).name + ': ' + (p.kind === 'Formular' ? 'Formular' : 'Liste') + ' «' + p.name + '»' }),
        p.exists ? note('Die Liste gibt es schon. ' + (p.message || 'Sie wird ergänzt.'), 'warn') : h('p', { class: 'muted mt0', text: 'Wird neu angelegt.' }),
        p.kind === 'Formular' ? h('dl', { class: 'facts pre' }, ...p.pairs.flatMap(f => [h('dt', { text: f.field }), h('dd', { text: f.value || '–' })]))
          : [h('p', { class: 'mt0', text: 'Spalten: ' + p.columns.join(', ') }), !p.exists && p.message ? note(p.message, 'warn') : null]);
    }
    box.append(overview, detail);
  }

  if (s.step === 4) {
    const res = s.result;
    const rows = res.apps.map(a => [a.table, 'Applikationsliste', a.result.new, a.result.changed, a.result.unchanged, a.result.errors, a.result.retired ? a.result.retired + ' ausser Betrieb' : ''])
      .concat(res.lists.map(l => [l.table, (l.result.kind === 'Formular' ? 'Formular' : 'Liste') + ' «' + l.result.name + '»', l.result.new, l.result.updated, l.result.unchanged, l.result.skipped, '']));
    box.append(h('section', { class: 'card stack', role: 'status' }, h('h2', { class: 'mt0', text: 'Import gespeichert' }),
      h('div', { class: 'scroll' }, h('table', null, h('thead', null, h('tr', null, ...['Blatt', 'Gespeichert in', 'Neu', 'Geändert', 'Unverändert', 'Übersprungen', ''].map(c => h('th', { text: c })))),
        h('tbody', null, ...rows.map(r => h('tr', null, ...r.map((v, k) => h('td', k === 0 ? null : { text: v }, k === 0 ? h('strong', { text: v }) : null))))))),
      h('p', { class: 'muted mt0', text: 'Im Audit-Trail steht je Blatt ein Eintrag mit Dateiname, Zahlen und Prüfsumme der Datei. Jede Zeile zeigt in ihrer Herkunft, aus welcher Datei und Zeile sie stammt.' }),
      h('div', { class: 'row' }, res.apps.length ? h('button', { type: 'button', class: 'btn p', text: 'Zur Applikationsliste', onclick: () => { appImport = null; location.hash = '#/applikationen'; } }) : null,
        res.lists.length ? h('button', { type: 'button', class: 'btn' + (res.apps.length ? '' : ' p'), text: 'Zu den Listen', onclick: () => { appImport = null; location.hash = '#/listen'; } }) : null,
        h('button', { type: 'button', class: 'btn', text: 'Weitere Datei importieren', onclick: remove }))));
  }

  const save = async () => {
    const apps = chosen.filter(i => s.sheets[i].target === 'app').map(appReq);
    const lists = chosen.filter(i => s.sheets[i].target !== 'app').map(listReq);
    try { s.result = await api('/api/import/commit-all', 'POST', { apps, lists }); go(4); } catch (e) { fail(e); }
  };
  const errs = s.step === 3 && s.previews ? chosen.filter(i => s.previews[i].error).length : 0;
  const nextLabel = s.step === 1 ? 'Weiter zur Zuordnung' : s.step === 2 ? 'Vorschau anzeigen'
    : errs ? errs + (errs === 1 ? ' Blatt hat einen Fehler' : ' Blätter haben Fehler') : 'Alles speichern: ' + chosen.length + (chosen.length === 1 ? ' Blatt' : ' Blätter');
  const next = () => {
    if (s.step === 3) return save();
    if (s.step === 2) {
      const names = chosen.filter(i => s.sheets[i].target !== 'app').map(i => s.sheets[i].name.trim().toLowerCase());
      if (names.some(n => !n)) return toast('Bitte jeder Liste einen Namen geben.', 'bad');
      if (new Set(names).size !== names.length) return toast('Zwei Blätter sollen in dieselbe Liste. Bitte verschiedene Namen geben.', 'bad');
    }
    s.previews = null; go(s.step + 1);
  };
  setPage(head('Stammdaten', 'Datei importieren', 'Excel oder Word mit allen Blättern und Spalten: in die Applikationsliste, als eigene Liste oder als Formular. Die Datei wird nur auf diesem Server gelesen, gespeichert wird erst im letzten Schritt.',
      link('#/applikationen', 'Applikationen'), link('#/listen', 'Listen')),
    h('ol', { class: 'phases', 'aria-label': 'Schritte des Imports' }, ...IMPORT_STEPS.map((x, i) => h('li', { class: i + 1 < s.step ? 'done' : i + 1 === s.step ? 'now' : '', 'aria-current': i + 1 === s.step ? 'step' : null },
      h('span', { class: 'n', text: String(i + 1).padStart(2, '0') }), x))),
    box,
    s.step < 4 ? h('div', { class: 'row' }, h('button', { type: 'button', class: 'btn', text: 'Zurück', disabled: s.step === 1, onclick: () => go(s.step - 1) }),
      s.step > 1 ? h('button', { type: 'button', class: 'btn', text: 'Abbrechen und Datei entfernen', onclick: remove }) : null, h('span', { class: 'grow' }),
      h('button', { type: 'button', class: 'btn p', text: nextLabel, disabled: !chosen.length || errs > 0, onclick: next })) : null);
}

/** Eigene Listen aus importierten Dateien: Übersicht und eine Liste mit allen Spalten. */
async function listsPage(id) {
  if (id) return listDetail(id);
  const all = await api('/api/lists');
  setPage(head('Stammdaten', 'Listen', 'Tabellen und Formulare aus importierten Dateien, mit allen Spalten wie in der Datei.',
      can('Autor') ? link('#/applikationen/import', 'Aus Excel oder Word importieren', true) : null),
    h('section', { class: 'card stack' }, all.length
      ? h('div', { class: 'scroll' }, h('table', null, h('thead', null, h('tr', null, ...['Liste', 'Art', 'Inhalt', 'Spalten', 'Zuletzt importiert'].map(c => h('th', { text: c })))),
        h('tbody', null, ...all.map(l => h('tr', { class: 'clickrow', onclick: () => { location.hash = '#/listen/' + l.id; } },
          h('td', null, h('a', { href: '#/listen/' + l.id, text: l.name })), h('td', null, pill(l.kind, 'tgt')),
          h('td', { class: 'nowrap', text: l.kind === 'Formular' ? l.rows + ' Felder' : l.rows + (l.rows === 1 ? ' Zeile' : ' Zeilen') }),
          h('td', { class: 'muted', text: l.kind === 'Formular' ? '–' : l.columns.slice(0, 5).join(', ') + (l.columns.length > 5 ? ' …' : '') }),
          h('td', { class: 'muted', text: dt(l.updatedAt) + ' · ' + l.updatedBy }))))))
      : h('p', { class: 'muted mt0', text: 'Noch keine Listen. Beim Import einer Datei kann jedes Blatt als eigene Liste oder als Formular gespeichert werden.' })));
}

async function listDetail(id) {
  const l = await api('/api/lists/' + id);
  const del = async () => { if (!await uiConfirm('Liste löschen', 'Liste «' + l.name + '» mit allen Zeilen löschen?', { ok: 'Löschen', danger: true })) return;
    try { await api('/api/lists/' + l.id, 'DELETE'); toast('Gelöscht.'); location.hash = '#/listen'; } catch (e) { fail(e); } };
  const actions = [link('#/listen', 'Alle Listen'), can('Administrator') ? h('button', { type: 'button', class: 'btn', text: 'Löschen', onclick: del }) : null];
  if (l.kind === 'Formular') {
    return setPage(head('Formular', l.name, l.origin, ...actions),
      h('section', { class: 'card stack' }, h('dl', { class: 'facts pre' }, ...l.rows.flatMap(r => [h('dt', { text: r.cells.Feld || '' }), h('dd', { text: r.cells.Wert || '–' })]))));
  }
  const body = h('tbody');
  const count = h('span', { class: 'muted' });
  const draw = (q) => {
    q = (q || '').trim().toLowerCase();
    const rows = l.rows.filter(r => !q || Object.values(r.cells).some(v => v.toLowerCase().includes(q)));
    body.replaceChildren(...rows.slice(0, 1000).map(r => h('tr', { title: r.origin }, ...l.columns.map(c => h('td', { class: 'pre', text: r.cells[c] || '' })))));
    count.textContent = rows.length + ' von ' + l.rows.length + ' Zeilen' + (rows.length > 1000 ? ', die ersten 1000 angezeigt' : '');
  };
  setPage(head('Liste', l.name, l.origin + (l.key ? ' · Schlüssel: ' + l.key : ' · ohne Schlüssel'), ...actions),
    h('section', { class: 'card stack' }, h('div', { class: 'row' }, h('input', { type: 'search', placeholder: 'In der Liste suchen', 'aria-label': 'In der Liste suchen', oninput: e => draw(e.target.value) })),
      h('div', { class: 'scroll' }, h('table', { class: 'cells' }, h('thead', null, h('tr', null, ...l.columns.map(c => h('th', { text: c })))), body)), count));
  draw('');
}

// ---------- Changes und -Incidents ----------
/** Gespeicherte Changes und Incidents aus Heat mit allen Spalten des Exports und dem Release, in dem sie verwendet werden.
 *  Einzeln oder mehrere auf einmal als Einträge an ein Release hängen. */
// Feld für das Ticket: freie Eingabe bleibt möglich; beim Tippen erscheinen passende importierte Changes und
// Incidents und Problems (Nummer, Status, Betreff). Wählen setzt «4711» (Change), «INC 9001» (Incident) oder «PRB 2031» (Problem).
let heatPickCache = null;
const HEAT_PREFIX = { changes: '', incidents: 'INC ', problems: 'PRB ' }, HEAT_LABEL = { changes: 'CHG', incidents: 'INC', problems: 'PRB' };
function heatPick(input, releaseId) {
  input.setAttribute('autocomplete', 'off');
  input.setAttribute('role', 'combobox'); input.setAttribute('aria-autocomplete', 'list'); input.setAttribute('aria-expanded', 'false');
  let kind = 'all', items = [], active = -1;
  const list = h('ul', { class: 'heatpick-list', role: 'listbox', hidden: true });
  const tabs = h('div', { class: 'heatpick-tabs', hidden: true });
  const panel = h('div', { class: 'heatpick-panel card', hidden: true }, tabs, list);
  const load = async () => {
    // Kurz zwischengespeichert: ein neuer Import ist nach spätestens 30 Sekunden in der Liste.
    if (!heatPickCache || heatPickCache.rid !== (releaseId || 0) || Date.now() - heatPickCache.at > 30000) heatPickCache = { at: Date.now(), rid: releaseId || 0, p: Promise.all(['changes', 'incidents', 'problems'].map(k => api('/api/heat/' + k + (releaseId ? '?forRelease=' + Number(releaseId) : '')).then(x => (x.changes || []).map(c => ({
      kind: k, ref: (k === 'changes' && c.number.length < 3 ? 'CHG ' : HEAT_PREFIX[k]) + c.number, number: c.number, status: c.status || '', subject: c.subject || '' }))).catch(() => [])))
      .then(([c, i, pr]) => c.concat(i, pr)) };
    return heatPickCache.p;
  };
  const close = () => { panel.hidden = true; input.setAttribute('aria-expanded', 'false'); active = -1; };
  const choose = (it) => { input.value = it.ref; input.dispatchEvent(new Event('input', { bubbles: true })); input.dispatchEvent(new Event('change', { bubbles: true })); close(); };
  const draw = async () => {
    const all = await load();
    if (input.disabled || document.activeElement !== input && !panel.contains(document.activeElement)) return;
    if (!all.length) { close(); return; }
    const q = input.value.trim().toLowerCase().replace(/^(inc|chg|change|incident|prb|problem)[\s#:-]*/, '');
    const n = { changes: all.filter(x => x.kind === 'changes').length, incidents: all.filter(x => x.kind === 'incidents').length, problems: all.filter(x => x.kind === 'problems').length };
    tabs.replaceChildren(...[['all', 'Alle'], ['changes', 'Changes (' + n.changes + ')'], ['incidents', 'Incidents (' + n.incidents + ')'], ['problems', 'Problems (' + n.problems + ')']].map(([k, t]) =>
      h('button', { type: 'button', class: 'chip' + (kind === k ? ' on' : ''), text: t, 'aria-pressed': String(kind === k),
        onmousedown: ev => ev.preventDefault(), onclick: () => { kind = k; active = -1; draw(); } })));
    items = all.filter(x => (kind === 'all' || x.kind === kind) && (!q || (x.number + ' ' + x.subject + ' ' + x.status).toLowerCase().includes(q))).slice(0, 40);
    list.replaceChildren(...(items.length ? items.map((it, i) => h('li', { role: 'option', class: i === active ? 'on' : '', 'aria-selected': String(i === active),
      onmousedown: ev => ev.preventDefault(), onclick: () => choose(it) },
      h('span', { class: 'heatpick-no', text: HEAT_LABEL[it.kind] + ' ' + it.number }),
      h('span', { class: 'heatpick-st', text: it.status }),
      h('span', { class: 'heatpick-sub', text: it.subject || '–' }))) : [h('li', { class: 'muted', text: 'Kein passendes Ticket. Die Eingabe wird so übernommen.' })]));
    tabs.hidden = false; list.hidden = false; panel.hidden = false; input.setAttribute('aria-expanded', 'true');
    if (active >= 0) list.children[active]?.scrollIntoView({ block: 'nearest' });
  };
  input.addEventListener('focus', draw);
  input.addEventListener('input', ev => { if (ev.isTrusted) { active = -1; draw(); } });
  input.addEventListener('blur', () => setTimeout(() => { if (!panel.contains(document.activeElement)) close(); }, 150));
  input.addEventListener('keydown', ev => {
    if (panel.hidden) { if (ev.key === 'ArrowDown') draw(); return; }
    if (ev.key === 'Escape') { close(); ev.preventDefault(); }
    else if (ev.key === 'ArrowDown' || ev.key === 'ArrowUp') { ev.preventDefault(); if (!items.length) return;
      active = (active + (ev.key === 'ArrowDown' ? 1 : -1) + items.length) % items.length; draw(); }
    else if (ev.key === 'Enter' && active >= 0 && items[active]) { ev.preventDefault(); choose(items[active]); }
  });
  return h('div', { class: 'heatpick' }, input, panel);
}

// ---------- Testnachweis ----------
/** Feld «Testnachweis» mit Menü «Einfügen»: Heat-Ticket des Eintrags (Standard), heutiges Datum (Standard ohne Ticket),
 *  anderes Heat-Ticket, Dokument hochladen. Alle Wege schreiben Text ins Feld; gespeichert wird wie immer mit dem Eintrag.
 *  Dokumente gehen sofort an den Server (Rohdaten, Name im Kopf X-File-Name) und zählen dort als Änderung am Eintrag. */
const EVIDENCE_ACCEPT = '.pdf,.png,.jpg,.jpeg,.docx,.xlsx,.txt,.csv,.log,.eml', EVIDENCE_MAX = 20 * 1024 * 1024, EVIDENCE_COUNT = 5;
const fileSize = (b) => b >= 1048576 ? (b / 1048576).toFixed(1) + ' MB' : Math.max(1, Math.ceil(b / 1024)) + ' KB';
async function evidenceField(input, e, eid, editable, reference, onEntryChanged) {
  let files = await api('/api/entries/' + eid + '/files').catch(() => []);
  const today = () => 'Test vom ' + new Date().toLocaleDateString('de-CH', { day: '2-digit', month: '2-digit', year: 'numeric' });
  const ticket = () => reference.value.trim() ? 'Ticket ' + reference.value.trim() : '';
  const standard = () => ticket() || today();
  // Einsetzen ergänzt, statt zu überschreiben: «Testprotokoll.pdf, Heat-Ticket 4711, Test vom 12.12.2026».
  const add = (text) => {
    const v = input.value.trim();
    if (!text || v.split(/,\s*/).includes(text)) return;
    input.value = v ? v + ', ' + text : text;
    input.dispatchEvent(new Event('input', { bubbles: true }));
  };
  const pick = h('input', { type: 'file', accept: EVIDENCE_ACCEPT, hidden: true, 'aria-label': 'Dokument als Testnachweis wählen' });
  const list = h('ul', { class: 'evfiles' });
  const hint = h('div', { class: 'evhint' });
  const btn = h('button', { type: 'button', class: 'btn', 'aria-haspopup': 'true', 'aria-expanded': 'false', disabled: !editable }, 'Einfügen ', h('span', { 'aria-hidden': 'true', text: '▾' }));
  const search = h('input', { placeholder: 'Nummer oder Betreff suchen', 'aria-label': 'Anderes Ticket suchen' });
  const searchBox = h('div', { class: 'evsearch', hidden: true }, heatPick(search, e.releaseId),
    h('button', { type: 'button', class: 'btn s', text: 'Einsetzen', onclick: () => { if (search.value.trim()) { add('Ticket ' + search.value.trim()); close(); } } }));
  search.addEventListener('change', () => { if (search.value.trim()) { add('Ticket ' + search.value.trim()); close(); } });
  const menu = h('div', { class: 'menu-pop evmenu', role: 'group', 'aria-label': 'Testnachweis einfügen', hidden: true });
  const item = (title, sub, onclick, disabled, std) => h('button', { type: 'button', class: 'btn evitem', disabled, onclick },
    h('span', { class: 'stack tight' }, h('strong', null, title, std ? h('span', { class: 'need ok evstd', text: 'Standard' }) : null), h('span', { class: 'help', text: sub })));
  const drawMenu = () => {
    const t = ticket();
    menu.replaceChildren(
      item('Ticket des Eintrags', t || 'Noch kein Ticket eingetragen', () => { add(t); close(); }, !t, !!t),
      item('Heutiges Datum', '«' + today() + '» einsetzen', () => { add(today()); close(); }, false, !t),
      item('Anderes Ticket suchen …', 'Changes, Incidents und Problems aus dem Ticket-System', () => { searchBox.hidden = false; search.focus(); }),
      item('Dokument hochladen …', files.length >= EVIDENCE_COUNT ? 'Höchstens ' + EVIDENCE_COUNT + ' Dokumente je Eintrag' : 'PDF, Bild, Word, Excel, Text oder Mail, bis 20 MB',
        () => { close(); pick.click(); }, files.length >= EVIDENCE_COUNT),
      searchBox);
  };
  const open = () => { drawMenu(); searchBox.hidden = true; search.value = ''; menu.hidden = false; btn.setAttribute('aria-expanded', 'true'); menu.querySelector('button:not([disabled])')?.focus(); };
  function close() { menu.hidden = true; btn.setAttribute('aria-expanded', 'false'); }
  btn.addEventListener('click', () => menu.hidden ? open() : close());
  const wrap = h('div', { class: 'evfield' });
  wrap.addEventListener('keydown', ev => { if (ev.key === 'Escape' && !menu.hidden) { close(); btn.focus(); } });
  const outside = ev => { if (!menu.hidden && !wrap.contains(ev.target)) close(); };
  document.addEventListener('click', outside);
  cleanup.push(() => document.removeEventListener('click', outside));
  // Vorschlag bei leerem Feld: ein Klick setzt den Standard ein. Bewusst nicht von selbst, sonst wäre der Nachweis «erfüllt», nur weil jemand den Eintrag geöffnet hat.
  const drawHint = () => hint.replaceChildren(editable && !input.value.trim()
    ? h('div', { class: 'row evsuggest' }, h('span', { class: 'help', text: 'Vorschlag:' }),
      h('button', { type: 'button', class: 'btn s', onclick: () => add(standard()) }, '«' + standard() + '» einsetzen')) : null);
  input.addEventListener('input', drawHint);
  reference.addEventListener('input', drawHint);
  const drawFiles = () => list.replaceChildren(...files.map(f => h('li', null,
    h('span', { class: 'grow stack tight' }, h('a', { href: '/api/entries/' + eid + '/files/' + f.id, download: f.name, text: f.name }),
      h('span', { class: 'help', text: fileSize(f.size) + ' · hochgeladen von ' + f.uploadedBy + ' am ' + dt(f.uploadedAt) + ' · Prüfsumme ' + f.sha256.slice(0, 8) + '…' })),
    editable ? h('button', { type: 'button', class: 'btn s', text: 'Entfernen', 'aria-label': 'Dokument ' + f.name + ' entfernen', onclick: async () => {
      if (!await uiConfirm('Dokument entfernen', 'Dokument «' + f.name + '» entfernen? Das steht danach im Audit-Trail.', { ok: 'Entfernen', danger: true })) return;
      try { const r = await api('/api/entries/' + eid + '/files/' + f.id, 'DELETE'); files = files.filter(x => x.id !== f.id); drawFiles(); onEntryChanged(r);
        const parts = input.value.split(/,\s*/).filter(x => x.trim() && x.trim() !== f.name);
        if (parts.join(', ') !== input.value.trim()) { input.value = parts.join(', '); input.dispatchEvent(new Event('input', { bubbles: true })); }
        toast('Dokument entfernt.'); } catch (x) { fail(x); } } }) : null)));
  pick.addEventListener('change', async () => {
    const file = pick.files[0]; pick.value = '';
    if (!file) return;
    if (file.size > EVIDENCE_MAX) { toast('Die Datei ist grösser als 20 MB.', 'bad'); return; }
    btn.disabled = true;
    try {
      const r = await fetch('/api/entries/' + eid + '/files', { method: 'POST', body: file, headers: { 'Content-Type': 'application/octet-stream', 'X-File-Name': encodeURIComponent(file.name) } });
      const text = await r.text(); let data = null; try { data = text ? JSON.parse(text) : null; } catch { data = text; }
      if (!r.ok) throw new ApiError(r.status, typeof data === 'string' ? data : (data && data.message) || 'Fehler ' + r.status, data);
      files.push(data.file); drawFiles(); onEntryChanged(data); add(data.file.name);
      toast('Dokument hochgeladen. Es steht jetzt im Feld; bitte den Eintrag speichern.');
    } catch (x) { fail(x); }
    finally { btn.disabled = !editable; }
  });
  drawFiles(); drawHint();
  wrap.append(h('div', { class: 'evrow' }, input, editable ? h('div', { class: 'evbtn' }, btn, menu) : null), hint, list, pick);
  return wrap;
}

const HEAT_KINDS = {
  changes: { label: 'Changes', one: 'Change', cat: 'Neu', ref: 'Ticket', hash: '#/heat' },
  incidents: { label: 'Incidents', one: 'Incident', cat: 'Fehlerbehebung', ref: 'Ticket (als «INC …»)', hash: '#/heat/incidents' },
  problems: { label: 'Problems', one: 'Problem', cat: 'Fehlerbehebung', ref: 'Ticket (als «PRB …»)', hash: '#/heat/problems' },
};
/** Kommt man aus dem Cockpit eines Releases, zeigt die Heat-Liste nur Tickets des Kunden dieses Releases. */
let heatFor = null, heatUnassigned = false;
async function heatChangesPage(kindArg) {
  const kind = kindArg === 'incidents' || kindArg === 'problems' ? kindArg : 'changes';
  const K = HEAT_KINDS[kind];
  const d = await api('/api/heat/' + kind + (heatFor ? '?forRelease=' + heatFor + (heatUnassigned ? '&unassigned=true' : '') : ''));
  await ensureAssistant();
  const openImport = () => { settingsSection = 'Ticket-System'; heatTab = 'export'; location.hash = '#/einstellungen'; };
  const actions = can('Administrator') ? [h('button', { type: 'button', class: 'btn' + (d.changes.length ? '' : ' p'), text: 'Export importieren', onclick: openImport })] : [];
  const tabs = h('nav', { class: 'tabs', 'aria-label': 'Art' }, ...Object.entries(HEAT_KINDS).map(([k, v]) =>
    h('a', { class: 'tab' + (k === kind ? ' on' : ''), href: v.hash, 'aria-current': k === kind ? 'page' : null, text: v.label })));
  const sub = 'Changes, Incidents und Problems aus dem Ticket-System, nur lesend gespeichert, mit allen Spalten des letzten Exports. Einzeln oder mehrere auf einmal einem Release anhängen.';
  if (!d.changes.length) {
    return setPage(head('Bibliothek', 'Tickets', sub, ...actions), tabs,
      h('section', { class: 'card stack' }, h('p', { class: 'muted mt0', text: (can('Administrator')
        ? 'Noch keine ' + K.label + ' gespeichert. Einen Export aus dem Ticket-System importieren (Einstellungen › Ticket-System › «Export importieren»). Ob die Datei Changes, Incidents oder Problems enthält, erkennt das Tool selbst.'
        : 'Noch keine ' + K.label + ' gespeichert. Eine Person mit der Rolle Administrator kann einen Export aus dem Ticket-System importieren.') })));
  }
  const colsKey = 'rm-heat-cols-' + kind;
  let cols;
  try { cols = JSON.parse(localStorage.getItem(colsKey) || 'null'); } catch { cols = null; }
  if (!Array.isArray(cols)) cols = d.columns.filter(c => /^owner$|technolog|scheduled ?start|geplant|^service$|priority|priorität/i.test(c)).slice(0, 3);
  cols = cols.filter(c => d.columns.includes(c));
  const st = { q: '', filter: 'Alle', open: null, sel: new Set() };
  const body = h('tbody');
  const count = h('span', { class: 'muted' });
  const thead = h('thead');
  const used = (c) => c.uses.some(u => !u.archived);
  const FILTERS = { 'Alle': () => true, ...(kind === 'changes' ? { 'Nicht genehmigt': c => !c.approved } : {}), 'In keinem offenen Release': c => !used(c), 'In einem offenen Release': used };
  let visible = [];
  const author = can('Autor') && d.releases.length > 0;

  // Leiste für die Auswahl: Release und Kategorie wählen, dann alle gewählten anhängen.
  const scopeRel = heatFor ? d.releases.find(r => r.id === heatFor) : null;
  if (heatFor && !scopeRel) heatFor = null;
  const relSel = h('select', { 'aria-label': 'Release' }, ...d.releases.filter(r => !scopeRel || r.id === scopeRel.id).map(r => h('option', { value: r.id, text: r.name + (r.customer ? ' · ' + r.customer : '') })));
  const catSel = h('select', { 'aria-label': 'Kategorie' }, ...['Neu', 'Fehlerbehebung', 'Sicherheit', 'Breaking Change'].map(k => h('option', { value: k, text: k })));
  catSel.value = K.cat;
  const selInfo = h('strong');
  // Ausnahme ohne CAB-Freigabe für alle gewählten: Begründung Pflicht, gilt pro angelegtem Eintrag.
  const cabWhy = h('input', { 'aria-label': 'Begründung ohne CAB-Freigabe', maxlength: '1000', placeholder: 'Begründung, z. B. Hotfix, CAB nachträglich', hidden: true });
  const cabOn = h('input', { type: 'checkbox', onchange: () => { cabWhy.hidden = !cabOn.checked; if (cabOn.checked) cabWhy.focus(); } });
  // Speziell zu testen für alle gewählten, mit einem gemeinsamen Hinweis (freiwillig).
  const testHint = h('input', { 'aria-label': 'Was genau testen?', maxlength: '1000', placeholder: 'Was genau testen? (freiwillig)', hidden: true });
  const testOn = h('input', { type: 'checkbox', onchange: () => { testHint.hidden = !testOn.checked; if (testOn.checked) testHint.focus(); } });
  const attachBtn = h('button', { type: 'button', class: 'btn p', text: 'An Release anhängen', onclick: async () => {
    const numbers = [...st.sel]; if (!numbers.length) return;
    if (cabOn.checked && !cabWhy.value.trim()) { toast('Bitte begründen, warum die Einträge ohne CAB-Freigabe ins Release dürfen.', 'bad'); cabWhy.focus(); return; }
    attachBtn.disabled = true;
    try {
      const x = await api('/api/heat/' + kind + '/entries', 'POST', { releaseId: Number(relSel.value), category: catSel.value, numbers,
        cabException: !simple() && cabOn.checked ? cabWhy.value.trim() : null, specialTest: testOn.checked, testHint: testOn.checked ? testHint.value.trim() : null });
      const rel = d.releases.find(r => r.id === Number(relSel.value));
      toast(x.created.length + ' ' + (x.created.length === 1 ? 'Eintrag' : 'Einträge') + ' in «' + (rel ? rel.name : '') + '» angelegt' + (x.skipped.length ? '. Übersprungen: ' + x.skipped.map(s => s.reason).join(' ') : '.'), x.skipped.length ? 'warn' : 'ok');
      route();
    } catch (e) { attachBtn.disabled = false; fail(e); }
  } });
  const bar = author ? h('div', { class: 'row heat-bar' }, selInfo, h('span', { class: 'grow' }), field('Release', relSel), field('Kategorie', catSel),
    simple() ? null : h('label', { class: 'row cabx-bar', title: 'Das Gate «Changes vom CAB genehmigt» zählt diese Einträge als erledigt. Steht im Audit-Trail.' }, cabOn, h('span', { text: 'ohne CAB-Freigabe' })), simple() ? null : cabWhy,
    h('label', { class: 'row cabx-bar', title: 'Wird im Cockpit und im PDF hervorgehoben.' }, testOn, h('span', { text: 'speziell zu testen' })), testHint, attachBtn,
    helperOn('names') ? h('button', { type: 'button', class: 'btn', text: 'Kurznamen mit KI', onclick: () => namesDialog(kind, d.changes.filter(c => st.sel.has(c.number))) }) : null,
    h('button', { type: 'button', class: 'btn', text: 'Auswahl aufheben', onclick: () => { st.sel.clear(); draw(); } })) : null;
  const allBox = h('input', { type: 'checkbox', 'aria-label': 'Alle angezeigten wählen', onchange: (ev) => { visible.slice(0, 1000).forEach(c => ev.target.checked ? st.sel.add(c.number) : st.sel.delete(c.number)); draw(); } });
  const syncBar = () => {
    if (!bar) return;
    bar.hidden = st.sel.size === 0;
    selInfo.textContent = st.sel.size + ' ' + (st.sel.size === 1 ? K.one : K.label) + ' gewählt';
    const shown = visible.slice(0, 1000);
    allBox.checked = shown.length > 0 && shown.every(c => st.sel.has(c.number));
    allBox.indeterminate = !allBox.checked && shown.some(c => st.sel.has(c.number));
  };

  // Kurzname: was die App und das PDF zeigen. Der Original-Titel bleibt daneben gespeichert.
  const nameEditor = (c) => {
    const inp = h('input', { value: c.subject, maxlength: '120', 'aria-label': 'Kurzname für ' + K.one + ' ' + c.number });
    const save = async (title) => {
      try { const r = await api('/api/heat/' + kind + '/' + encodeURIComponent(c.number) + '/short', 'PUT', { title });
        toast((title ? 'Kurzname gespeichert' : 'Zurück zum Vorschlag der Regel') + (r.updated ? ', ' + r.updated + (r.updated === 1 ? ' Eintrag' : ' Einträge') + ' umbenannt' : '')
          + (r.skipped ? '. Nicht umbenannt (freigegeben oder in Bearbeitung): ' + r.skipped : '') + '.', 'ok'); route(); }
      catch (e) { fail(e); } };
    return h('div', { class: 'namebox stack tight' },
      h('div', { class: 'row' }, h('strong', { text: 'Kurzname' }), c.shortTitle ? pill('bestätigt von ' + c.shortBy, 'ok') : pill('Vorschlag der Regel', '')),
      can('Autor') ? h('div', { class: 'row' }, inp,
        h('button', { type: 'button', class: 'btn p s', text: c.shortTitle ? 'Speichern' : 'Bestätigen', onclick: () => save(inp.value.trim()) }),
        helperOn('names') ? h('button', { type: 'button', class: 'btn s', text: 'Mit KI vorschlagen', onclick: () => namesDialog(kind, [c]) }) : null,
        c.shortTitle ? h('button', { type: 'button', class: 'btn s', text: 'Zurücksetzen', onclick: () => save('') }) : null) : h('span', { text: c.subject }),
      h('p', { class: 'help', text: 'Was gemacht wird und warum, z. B. «PAM-Server: NetWrix-Überwachung einrichten». Einträge in offenen Releases mit dem alten Namen werden mit umbenannt.' }),
      h('div', { class: 'muted' }, h('strong', { text: 'Original aus ' + (c.toolName || 'dem Ticket-System') + ': ' }), h('span', { class: 'mono', text: c.original || '–' })));
  };

  const detail = (c) => h('tr', { class: 'detail' }, h('td', { colspan: String(6 + cols.length) }, h('div', { class: 'stack' }, nameEditor(c),
    h('dl', { class: 'facts pre' }, h('dt', { text: 'Gespeichert' }), h('dd', { text: dt(c.fetchedAt) + ' · ' + (c.source === 'Heat' ? 'Abgleich über API' : 'aus Export') }),
      ...d.columns.filter(k => c.extra[k]).flatMap(k => [h('dt', { text: k }), h('dd', { text: c.extra[k] })])),
    author ? h('p', { class: 'muted', text: 'Zum Anhängen das Kästchen links wählen. Übernommen werden der Kurzname als Titel, Beschreibung und Verantwortlich, soweit im Export vorhanden; die Nummer kommt ins Feld ' + K.ref + '.' + (kind === 'incidents' ? ' Für das Gate «Changes vom CAB genehmigt» braucht der Eintrag zusätzlich eine Change-Nummer.' : '') }) : null)));

  const drawHead = () => thead.replaceChildren(h('tr', null, author ? h('th', { class: 'chk' }, allBox) : null,
    ...[K.one, 'Status', 'Kurzname', ...cols, 'Verwendet in', ''].map(t => h('th', { text: t }))));
  const draw = () => {
    const q = st.q.trim().toLowerCase();
    visible = d.changes.filter(FILTERS[st.filter]).filter(c => !q || [c.number, c.status, c.subject, c.original, ...Object.values(c.extra), ...c.uses.map(u => u.release + ' ' + u.title)].some(v => String(v).toLowerCase().includes(q)));
    body.replaceChildren(...visible.slice(0, 1000).flatMap(c => {
      const on = st.open === c.number;
      const tr = h('tr', { class: 'clickrow' + (on ? ' on' : '') + (st.sel.has(c.number) ? ' sel' : ''), onclick: (ev) => { if (ev.target.closest('a, input')) return; st.open = on ? null : c.number; draw(); } },
        author ? h('td', { class: 'chk' }, h('input', { type: 'checkbox', 'aria-label': K.one + ' ' + c.number + ' wählen', checked: st.sel.has(c.number),
          onchange: (ev) => { ev.target.checked ? st.sel.add(c.number) : st.sel.delete(c.number); draw(); } })) : null,
        h('td', { class: 'nowrap', text: c.number }), h('td', null, pill(c.status, kind === 'changes' ? (c.approved ? 'ok' : 'warn') : '')),
        h('td', { title: c.original || '' }, h('span', { text: c.subject || '–' }), c.uses.some(u => u.specialTest && !u.archived) ? h('span', null, ' ', pill('Speziell testen', 'tst')) : null),
        ...cols.map(k => h('td', { class: 'pre', text: c.extra[k] || '' })),
        h('td', null, c.uses.length ? h('div', { class: 'stack' }, ...c.uses.map(u => h('a', { href: '#/eintrag/' + u.entryId, text: u.release + (u.archived ? ' (archiviert)' : '') + ' · ' + (u.title || '(ohne Titel)') })))
          : h('span', { class: 'muted', text: '–' })),
        h('td', null, h('button', { type: 'button', class: 'btn s', 'aria-expanded': String(on), text: on ? 'Weniger' : 'Details' })));
      return on ? [tr, detail(c)] : [tr];
    }));
    count.textContent = visible.length + ' von ' + d.changes.length + ' ' + K.label + (visible.length > 1000 ? ', die ersten 1000 angezeigt' : '');
    syncBar();
  };

  const chooser = d.columns.length ? h('details', { class: 'colpick' }, h('summary', { class: 'btn s', text: 'Spalten wählen' }),
    h('div', { class: 'card stack' }, ...d.columns.map(k => h('label', { class: 'row' },
      h('input', { type: 'checkbox', checked: cols.includes(k), onchange: (ev) => {
        cols = ev.target.checked ? d.columns.filter(x => x === k || cols.includes(x)) : cols.filter(x => x !== k);
        localStorage.setItem(colsKey, JSON.stringify(cols)); drawHead(); draw(); } }), h('span', { text: k }))))) : null;
  const filter = h('select', { 'aria-label': 'Filter', onchange: (ev) => { st.filter = ev.target.value; draw(); } }, ...Object.keys(FILTERS).map(k => h('option', { value: k, text: k })));
  const stand = d.dataAt ? 'Stand ' + dt(d.dataAt) + ' · ' + (d.source === 'Heat' ? 'Abgleich über API' : 'aus Export') : 'Noch kein erfolgreicher Abgleich';
  const scopeNote = scopeRel ? h('div', { class: 'msg info', role: 'status' },
    h('span', { text: 'Nur Tickets von ' + (scopeRel.customer || 'allen Kunden') + ' für das Release «' + scopeRel.name + '».' + (d.hiddenOther ? ' ' + d.hiddenOther + ' von anderen Kunden ausgeblendet.' : '') + (d.hiddenUnknown && !heatUnassigned ? ' ' + d.hiddenUnknown + ' ohne erkennbaren Kunden ausgeblendet. ' : ' ') }),
    d.hiddenUnknown && !heatUnassigned ? h('button', { type: 'button', class: 'btn s', text: 'Auch ohne Kunde zeigen', onclick: () => { heatUnassigned = true; route(); } }) : null, ' ',
    h('button', { type: 'button', class: 'btn s', text: 'Alle Kunden zeigen', onclick: () => { heatFor = null; heatUnassigned = false; route(); } })) : null;
  setPage(head('Bibliothek', 'Tickets', sub, ...actions), tabs, scopeNote,
    h('section', { class: 'card stack' },
      h('div', { class: 'row' }, h('input', { type: 'search', placeholder: 'Nummer, Kurzname, Original-Titel, Release oder Spalte', 'aria-label': K.label + ' durchsuchen', oninput: debounce((ev) => { st.q = ev.target.value; draw(); }) }),
        filter, chooser, h('span', { class: 'grow' }), h('span', { class: 'muted', text: stand })),
      bar,
      h('div', { class: 'scroll' }, h('table', { class: 'cells' }, thead, body)), count,
      h('p', { class: 'muted', text: (kind === 'changes' ? 'Als genehmigt gelten: ' + (d.approvedStatuses.join(', ') || '–') + '. ' : '') + 'Ein Klick auf eine Zeile zeigt alle Spalten des Exports.' + (can('Autor') && !d.releases.length ? ' Zum Anhängen zuerst ein Release anlegen.' : '') })));
  drawHead(); draw();
}

/** Karte im Cockpit: welche Applikationen das Release betrifft. */
function releaseAppsCard(rid) {
  const card = h('section', { class: 'card stack focuscard' }, h('h2', { class: 'mt0', text: 'Applikationen' }), h('p', { class: 'muted', text: 'Wird geladen …' }));
  (async () => {
    const [linked, all] = await Promise.all([api('/api/releases/' + rid + '/apps'), api('/api/apps')]);
    const ids = new Set(linked.map(a => a.id));
    const reload = () => card.replaceWith(releaseAppsCard(rid));
    const save = async (next, versions) => { await api('/api/releases/' + rid + '/apps', 'PUT', { appIds: [...next], versions: versions || [] }); reload(); };
    const editVersion = (a) => { const inp = h('input', { value: a.newVersion || suggestedVersion(a), maxlength: '200', placeholder: 'leer: Version ändert sich nicht', 'aria-label': 'Neue Version von ' + a.name });
      const ok = h('button', { type: 'button', class: 'btn p', text: 'Speichern', onclick: async () => { try { await api('/api/releases/' + rid + '/apps/' + a.id + '/version', 'PUT', { version: inp.value.trim() }); d.close(); reload(); } catch (e) { fail(e); } } });
      const d = assistDialog('Neue Version von ' + a.name, h('p', { class: 'muted', text: 'Heute ' + (a.version || 'ohne Version') + '. ' + (currentReleaseInfo && currentReleaseInfo.status === 'Freigegeben' ? 'Das Release ist freigegeben: die Änderung öffnet es wieder und braucht ein neues Go.' : '') }),
        field('Version nach diesem Release', inp), h('div', { class: 'row' }, ok, h('button', { type: 'button', class: 'btn', text: 'Abbrechen', onclick: () => d.close() }))); inp.focus(); };
    const rel = currentReleaseInfo;
    const options = all.filter(a => !ids.has(a.id) && a.status === 'Aktiv' && (!rel || !rel.customer || (a.customer || '').trim().toLowerCase() === rel.customer.trim().toLowerCase())).sort((a, b) => (b.customer === (rel && rel.customer)) - (a.customer === (rel && rel.customer)) || a.name.localeCompare(b.name, 'de'));
    const list = h('datalist', { id: 'relapps-' + rid }, ...options.map(a => h('option', { value: a.name + (a.customer ? ' · ' + a.customer : '') })));
    const add = h('input', { type: 'search', list: 'relapps-' + rid, placeholder: 'Applikation suchen …', 'aria-label': 'Applikation hinzufügen', hidden: true });
    const pick = () => { const o = options.find(a => a.name + (a.customer ? ' · ' + a.customer : '') === add.value); if (o) { add.value = ''; newVersionDialog([o], (versions) => save(new Set([...ids, o.id]), versions)); } };
    add.addEventListener('change', pick);
    const plus = h('button', { type: 'button', class: 'btn s', text: '+ Hinzufügen', onclick: () => { add.hidden = !add.hidden; if (!add.hidden) add.focus(); } });
    card.replaceChildren(h('div', { class: 'fchead' }, h('h2', { class: 'grow mt0', text: 'Applikationen' }), h('span', { class: 'cnt', text: String(linked.length) }), can('Autor') && options.length ? plus : null),
      can('Autor') && options.length ? h('div', { class: 'fcadd' }, add, list) : null,
      linked.length ? h('ul', { class: 'frows' }, ...linked.map(a => h('li', { class: 'frow app' },
        h('div', { class: 'fmain' }, h('a', { class: 'ftitle', href: '#/applikationen/' + a.id, text: a.name }),
          h('div', { class: 'muted fmeta', text: [a.newVersion ? versionArrow(a.version, a.newVersion) : (a.version ? a.version + ', keine neue Version' : ''), a.owner].filter(Boolean).join(' · ') })),
        critPill(a.criticality),
        can('Autor') ? h('button', { type: 'button', class: 'btn s', title: 'Neue Version nach diesem Release', text: 'Version', onclick: () => editVersion(a) }) : null,
        can('Autor') ? h('button', { type: 'button', class: 'fx', title: 'Aus dem Release entfernen', 'aria-label': a.name + ' entfernen', text: '×', onclick: () => { const n = new Set(ids); n.delete(a.id); save(n).catch(fail); } }) : null)))
        : h('p', { class: 'muted fempty', text: all.length ? 'Noch keine Applikation verknüpft.' : 'Die Applikationsliste ist noch leer. Zuerst Applikationen erfassen oder importieren.' }),
      can('Autor') ? appSuggestBlock(rid, () => card.replaceWith(releaseAppsCard(rid))) : null,
      h('div', { class: 'ffoot' }, h('a', { href: '#/applikationen', text: 'Zur Applikationsliste' })));
  })().catch(fail);
  return card;
}

/** Vorschläge aus den angehängten Tickets: Applikationen, die in Service/CI/Technology genannt sind. Verknüpft wird erst auf Klick. */
function appSuggestBlock(rid, reload) {
  const box = h('div', { class: 'fsug' });
  (async () => {
    const d = await api('/api/releases/' + rid + '/app-suggestions');
    if (!d.tickets) { box.hidden = true; return; }
    const picked = new Set(d.hits.map(x => x.appId));
    const colsText = d.auto ? 'automatisch erkannt' + (d.columns.length ? ': ' + d.columns.join(', ') : '') : d.columns.join(', ');
    const setCols = h('button', { type: 'button', class: 'btn s', text: 'Spalten festlegen', hidden: !can('Administrator'), onclick: async () => {
      const v = await uiAsk('Spalten festlegen', 'Spalte(n) aus dem Ticket-System', { text: 'Spalten, die die Applikation nennen, mit Komma getrennt. Leer: automatisch erkennen.', value: d.configured.join(', '), optional: true, ok: 'Speichern' });
      if (v === null) return;
      try { await api('/api/app-suggestions/columns', 'PUT', { columns: v }); reload(); } catch (e) { fail(e); } } });
    const apply = h('button', { type: 'button', class: 'btn s primary', text: 'Markierte verknüpfen', onclick: async () => {
      try { await api('/api/releases/' + rid + '/app-suggestions/apply', 'POST', { appIds: [...picked] }); reload(); } catch (e) { fail(e); } } });
    const sync = () => { apply.disabled = !picked.size; apply.textContent = picked.size ? picked.size + ' verknüpfen' : 'Markierte verknüpfen'; };
    box.replaceChildren(
      h('div', { class: 'fhead2' }, h('strong', { text: 'Vorschläge aus dem Ticket-System' }), h('span', { class: 'muted', text: ' · ' + d.tickets + ' Ticket' + (d.tickets === 1 ? '' : 's') + ', Spalten ' + colsText }), setCols),
      d.hits.length ? h('ul', { class: 'frows' }, ...d.hits.map(x => {
        const cb = h('input', { type: 'checkbox', checked: true, 'aria-label': x.name + ' verknüpfen', onchange: () => { cb.checked ? picked.add(x.appId) : picked.delete(x.appId); sync(); } });
        return h('li', { class: 'frow app' }, cb, h('div', { class: 'fmain' }, h('a', { class: 'ftitle', href: '#/applikationen/' + x.appId, text: x.name }),
          h('div', { class: 'muted fmeta', text: '«' + x.matched + '» in ' + x.column + ' (' + x.match + ') · ' + x.tickets.join(', ') })));
      })) : h('p', { class: 'muted fempty', text: 'Keine neuen Applikationen erkannt.' }),
      d.hits.length ? h('div', { class: 'fcadd' }, apply) : null,
      ...d.notes.map(n => h('p', { class: 'muted fmeta', text: n })),
      d.unclear.length ? h('details', null, h('summary', { class: 'muted', text: d.unclear.length + ' Werte ohne eindeutigen Treffer' }),
        h('ul', { class: 'frows' }, ...d.unclear.map(u => h('li', { class: 'frow' }, h('div', { class: 'fmain' }, h('div', { class: 'ftitle', text: u.value }),
          h('div', { class: 'muted fmeta', text: u.reason + (u.candidates.length ? ': ' + u.candidates.join(', ') : '') + ' · ' + u.tickets.join(', ') })))))) : null);
    sync();
  })().catch(() => { box.hidden = true; });
  return box;
}

/** Spalte im Cockpit: die Changes oder -Incidents, die in diesem Release stehen, mit Status und was noch fehlt. */
function heatCard(rid, kind, todos) {
  const isCh = kind === 'changes', label = HEAT_KINDS[kind].label, one = HEAT_KINDS[kind].one;
  const card = h('section', { class: 'card stack focuscard' }, h('h2', { class: 'mt0', text: label }), h('p', { class: 'muted', text: 'Wird geladen …' }));
  (async () => {
    const d = await api('/api/heat/' + kind + '?release=' + Number(rid));
    const rows = d.changes.filter(x => x.uses.some(u => u.releaseId === Number(rid)));
    const missing = (x) => todos.filter(t => x.uses.some(u => u.entryId === t.entryId && u.releaseId === Number(rid))).map(t => t.what.replace(/^«[^»]*»: /, ''));
    const noCab = (x) => x.uses.some(u => u.releaseId === Number(rid) && u.noCab);
    const done = (x) => isCh ? (x.approved || noCab(x)) && !missing(x).length : /gelöst|geschlossen|resolved|closed/i.test(x.status) && !missing(x).length;
    const nOk = rows.filter(x => isCh ? x.approved || noCab(x) : /gelöst|geschlossen|resolved|closed/i.test(x.status)).length;
    const pct = rows.length ? Math.round(100 * rows.filter(x => isCh ? x.approved : /gelöst|geschlossen|resolved|closed/i.test(x.status)).length / rows.length) : 0;
    card.replaceChildren(h('div', { class: 'fchead' }, h('h2', { class: 'grow mt0', text: label }), h('span', { class: 'cnt', text: String(rows.length) }),
        can('Autor') ? h('a', { class: 'btn s', href: HEAT_KINDS[kind].hash, text: '+ Aus Ticket-System', onclick: () => { heatFor = Number(rid); heatUnassigned = false; } }) : null),
      rows.length && !simple() ? h('div', { class: 'fsum' }, h('span', { class: 'fbar' }, h('span', { style: 'width:' + pct + '%' })),
        isCh ? rows.filter(x => x.approved).length + ' von ' + rows.length + ' vom CAB genehmigt'
          + (rows.some(x => !x.approved && noCab(x)) ? ', ' + rows.filter(x => !x.approved && noCab(x)).length + ' als Ausnahme ohne CAB' : '')
          : nOk + ' von ' + rows.length + ' gelöst') : null,
      rows.length ? h('ul', { class: 'frows' }, ...rows.map(x => { const m = missing(x);
        const title = (x.subject || one + ' ' + x.number).replace(/^[\s_\-–·.]+/, '');
        const t = h('div', { class: 'ftitle', text: title });
        const li = h('li', { class: 'frow', title: x.original && x.original !== title ? title + '\nOriginal: ' + x.original : title, onclick: () => t.classList.toggle('open') },
          h('span', { class: 'mono muted fnr', text: x.number }),
          h('div', { class: 'fmain' }, t,
            x.uses.some(u => u.releaseId === Number(rid) && u.specialTest) ? h('div', { class: 'fmiss' }, pill('Speziell testen', 'tst')) : null,
            m.length ? h('div', { class: 'fmiss' }, ...m.map(w => h('span', { class: 'fmc', text: w }))) : null),
          simple() ? pill(x.status || '–', '') : isCh ? pill(x.approved ? '✓ genehmigt' : noCab(x) ? 'Ausnahme ohne CAB' : 'CAB offen', x.approved ? 'ok' : noCab(x) ? 'ex' : '')
            : noCab(x) ? pill('Ausnahme ohne CAB', 'ex') : pill(x.status || '–', done(x) ? 'ok' : ''));
        if (done(x)) li.dataset.done = '1';
        return li; }))
        : h('p', { class: 'muted fempty', text: (d.total ? 'Noch kein ' : 'Noch keine Tickets gespeichert. Noch kein ') + one + ' in diesem Release.' }),
      h('div', { class: 'ffoot' }, h('a', { href: HEAT_KINDS[kind].hash, text: isCh ? 'Alle Changes' : 'Alle ' + label })));
    // Problems sind selten: die Spalte erscheint erst, wenn Problems gespeichert sind oder im Release stehen.
    if (kind === 'problems' && !d.total && !rows.length) card.style.display = 'none';
  })().catch(fail);
  if (kind === 'problems') card.classList.add('fullrow');
  return card;
}

// ---------- Archiv ----------
async function archivePage() {
  const list = await api('/api/archive');
  const body = h('tbody', null, ...list.map(s => {
    if (s.deletedAt) return h('tr', { class: 'muted' }, h('td', null, h('s', { text: s.name }), h('div', { class: 'muted', text: s.customer })), h('td', { text: s.version }),
      h('td', null, dt(s.ts), h('div', { class: 'muted', text: s.approvedBy })), h('td', { class: 'mono', text: s.hash.slice(0, 8) + ' … ' + s.hash.slice(-8), title: s.hash }),
      h('td', null, pill('Gelöscht', 'bad')), h('td', { text: dt(s.deletedAt) + ' · ' + s.deletedBy + ' · ' + s.deleteReason }));
    const st = h('td', null, pill('Versiegelt', 's-Freigegeben'));
    return h('tr', null, h('td', null, h('strong', { text: s.name }), h('div', { class: 'muted', text: s.customer })), h('td', { text: s.version }),
      h('td', null, dt(s.ts), h('div', { class: 'muted', text: s.approvedBy })), h('td', { class: 'mono', text: s.hash.slice(0, 8) + ' … ' + s.hash.slice(-8), title: s.hash }), st,
      h('td', null, h('div', { class: 'row' }, h('button', { type: 'button', class: 'btn s', text: 'Prüfen', onclick: async () => { const v = await api('/api/archive/' + s.id + '/verify');
        st.replaceChildren(pill(v.ok ? 'Unverändert, geprüft' : 'Verändert!', v.ok ? 'ok' : 'bad')); } }),
        h('a', { href: '/api/archive/' + s.id + '/pdf', text: 'PDF/A' }), h('a', { href: '/api/archive/' + s.id + '/html', text: 'HTML' }))));
  }));
  setPage(head('', 'Archiv', 'Freigegebene Fassungen sind eingefroren und mit einem SHA-256-Prüfwert versiegelt. Jede Fassung enthält den Prüfwert der vorherigen.'),
    h('div', { class: 'card stack' }, list.length ? h('div', { class: 'scroll' }, h('table', null, h('thead', null, h('tr', null, ...['Release', 'Fassung', 'Freigegeben', 'Prüfwert (SHA-256)', 'Prüfung', ''].map(t => h('th', { text: t })))), body))
      : h('p', { class: 'muted', text: 'Noch keine freigegebene Fassung.' }),
      h('p', { class: 'muted', text: '«Prüfen» rechnet den Prüfwert neu und vergleicht ihn mit dem gespeicherten Wert und der Kette. Download als PDF/A zum Ablegen oder als HTML.' })));
}

// ---------- Audit-Trail ----------
async function auditPage() {
  let q = '', rows = [];
  const res = h('span'), body = h('tbody'), info = h('span', { class: 'muted' });
  const more = h('button', { type: 'button', class: 'btn', text: 'Ältere laden', onclick: () => load(false) });
  const load = async (fresh) => {
    try {
      const page = await api('/api/audit?q=' + encodeURIComponent(q) + (fresh || !rows.length ? '' : '&before=' + rows[rows.length - 1].id));
      rows = fresh ? page : rows.concat(page);
      body.replaceChildren(...rows.map(a => h('tr', null, h('td', { text: dt(a.ts) }), h('td', { text: a.user }), h('td', { text: a.action }), h('td', { text: a.detail }), h('td', { class: 'mono', text: a.hash.slice(0, 12) + '…' }))));
      more.hidden = page.length < 200;
      info.textContent = rows.length + (rows.length === 1 ? ' Eintrag' : ' Einträge') + (more.hidden ? '' : ', neueste zuerst') + (q ? ' zu «' + q + '»' : '');
    } catch (e) { fail(e); }
  };
  const search = h('input', { type: 'search', placeholder: 'Benutzer, Ereignis oder Detail', 'aria-label': 'Audit-Trail durchsuchen', oninput: debounce((ev) => { q = ev.target.value.trim(); load(true); }, 300) });
  setPage(head('', 'Audit-Trail', 'Jede Änderung mit Person und Zeit. Einträge lassen sich nicht ändern oder löschen.',
      h('button', { type: 'button', class: 'btn', text: 'Kette prüfen', onclick: async () => { const v = await api('/api/audit/verify');
        res.replaceChildren(pill(v.ok ? v.count + ' Einträge, Kette unverändert' : 'Kette gebrochen bei Eintrag ' + v.brokenAt, v.ok ? 'ok' : 'bad')); } }), res),
    h('div', { class: 'card stack' }, h('div', { class: 'row' }, search, h('span', { class: 'grow' }), info),
      h('div', { class: 'scroll' }, h('table', null, h('thead', null, h('tr', null, ...['Zeit', 'Benutzer', 'Ereignis', 'Detail', 'Prüfwert'].map(t => h('th', { text: t })))), body)),
      h('div', { class: 'row' }, more)));
  await load(true);
}

// ---------- Sicherung ----------
const fmtSize = (n) => n >= 1e9 ? (n / 1e9).toFixed(1) + ' GB' : n >= 1e6 ? Math.round(n / 1e6) + ' MB' : Math.max(1, Math.round(n / 1e3)) + ' kB';
let backupTab = 'Jetzt sichern';

// Passwortfelder mit Schalter «Mit Passwort verschlüsseln». Ohne Passwort ein deutlicher Hinweis.
function passwordChoice(on, hasStored) {
  const enc = h('input', { type: 'checkbox', checked: on });
  const pw1 = h('input', { type: 'password', autocomplete: 'new-password', minlength: '12', placeholder: hasStored ? 'gespeichert, nur zum Ändern ausfüllen' : '' });
  const pw2 = h('input', { type: 'password', autocomplete: 'new-password', minlength: '12' });
  const fields = h('div', { class: 'grid2' }, field('Passwort für die Sicherung (mindestens 12 Zeichen)', pw1), field('Passwort wiederholen', pw2));
  const warn = note('Ohne Passwort kann jede Person, die eine Kopie der Datei erhält, alle Daten lesen, auch Benutzer und Audit-Trail.', 'warn');
  const box = h('div', { class: 'stack' });
  const draw = () => box.replaceChildren(enc.checked ? fields : warn);
  enc.addEventListener('change', draw); draw();
  return {
    node: h('div', { class: 'stack' }, h('label', { class: 'checkline' }, enc, 'Mit Passwort verschlüsseln (AES-256)'), box),
    get encrypt() { return enc.checked; },
    password() {
      if (!enc.checked) return '';
      if (pw1.value !== pw2.value) throw new Error('Die beiden Passwörter sind nicht gleich.');
      if (pw1.value && pw1.value.length < 12) throw new Error('Das Passwort braucht mindestens 12 Zeichen.');
      return pw1.value;
    },
  };
}

async function backupSection() {
  const s = await api('/api/backup/settings');
  const tabs = ['Jetzt sichern', 'Automatisch', 'Wiederherstellen', 'Umzug', 'Datenbank'];
  const body = h('div', { class: 'stack' });
  const bar = h('div', { class: 'tabs', role: 'tablist', 'aria-label': 'Sicherung' });
  const show = (t) => {
    backupTab = t;
    bar.replaceChildren(...tabs.map(n => h('button', { type: 'button', role: 'tab', class: n === t ? 'on' : '', 'aria-selected': n === t ? 'true' : 'false', text: n, onclick: () => show(n) })));
    body.replaceChildren(t === 'Jetzt sichern' ? backupNow() : t === 'Automatisch' ? backupAuto(s) : t === 'Wiederherstellen' ? restoreCard(null, () => { me = null; route(); }) : t === 'Datenbank' ? backupDatabase(s.database) : backupMove());
  };
  show(tabs.includes(backupTab) ? backupTab : tabs[0]);
  return h('div', { class: 'stack' },
    h('div', { class: 'msg ok' }, h('strong', { text: 'Ihre Daten bleiben erhalten. ' }),
      s.database.kind === 'SqlServer'
        ? 'Die Datenbank liegt auf dem SQL Server (' + s.database.describe + '). Update, Reparatur, Deinstallation und Neuinstallation lassen sie unangetastet.'
        : 'Die Datenbank liegt ausserhalb des Programmordners in ' + s.dataDir + '. Update, Reparatur, Deinstallation und Neuinstallation lassen sie unangetastet.'),
    bar, body);
}

function backupNow() {
  const pw = passwordChoice(true, false);
  const done = h('div');
  return h('form', { class: 'card stack', onsubmit: async ev => { ev.preventDefault();
    try {
      const password = pw.password();
      if (pw.encrypt && !password) throw new Error('Bitte ein Passwort eingeben oder die Verschlüsselung ausschalten.');
      const r = await fetch('/api/backup/download', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ password: password || null }) });
      if (!r.ok) throw new ApiError(r.status, await r.json().catch(() => 'Fehler ' + r.status));
      const name = fileNameOf(r) || 'ReleaseMaster.rmbackup';
      const blob = await r.blob();
      const a = h('a', { href: URL.createObjectURL(blob), download: name });
      document.body.append(a); a.click(); a.remove(); setTimeout(() => URL.revokeObjectURL(a.href), 10000);
      done.replaceChildren(note('✓ ' + name + ' (' + fmtSize(blob.size) + ') heruntergeladen.', 'ok'));
    } catch (e) { fail(e); } } },
    h('h2', { text: 'Sicherung jetzt herunterladen' }),
    h('p', { class: 'muted', text: 'Eine Datei .rmbackup mit allen Releases, Einträgen, Kommentaren, versiegelten Fassungen, Benutzern, Rollen, Einstellungen und dem Audit-Trail. Netzwerk- und Zertifikatseinstellungen bleiben auf dem Server.' }),
    pw.node, h('div', { class: 'row' }, h('button', { class: 'btn p', text: 'Sicherung erstellen und herunterladen' })), done,
    h('p', { class: 'muted', text: 'Bewahren Sie das Passwort getrennt von der Datei auf, z. B. im Passwort-Tresor. Ohne Passwort lässt sich eine verschlüsselte Sicherung nicht öffnen, auch nicht vom Hersteller.' }));
}

function backupAuto(s) {
  const enabled = h('input', { type: 'checkbox', checked: s.enabled });
  const folder = h('input', { value: s.folder, placeholder: 'z. B. D:\\Sicherung oder \\\\fileserver\\Sicherung\\ReleaseMaster' });
  const time = h('input', { type: 'time', value: s.time });
  const keep = h('input', { type: 'number', min: '1', max: '365', value: String(s.keep) });
  const pw = passwordChoice(s.encrypt, s.hasPassword);
  const runs = s.runs.length ? h('div', { class: 'scroll' }, h('table', null,
    h('thead', null, h('tr', null, ...['Zeitpunkt', 'Datei', 'Grösse', 'Status'].map(t => h('th', { text: t })))),
    h('tbody', null, ...s.runs.map(r => h('tr', null, h('td', { text: dt(r.ts) }), h('td', { class: 'mono', text: r.ok ? r.file : '–' }),
      h('td', { text: r.ok ? fmtSize(r.size) : '–' }), h('td', null, pill(r.ok ? r.message : 'Fehler: ' + r.message, r.ok ? 'ok' : 'bad'))))))) : h('p', { class: 'muted', text: 'Noch keine Sicherung gelaufen.' });
  const save = async () => {
    const password = pw.password();
    await api('/api/backup/settings', 'PUT', { enabled: enabled.checked, folder: folder.value, time: time.value, keep: Number(keep.value), encrypt: pw.encrypt, password: password || null });
  };
  return h('div', { class: 'stack' },
    h('form', { class: 'card stack', onsubmit: async ev => { ev.preventDefault(); try { await save(); toast('Gespeichert.'); settingsPage(); } catch (e) { fail(e); } } },
      h('div', { class: 'row' }, h('h2', { class: 'grow', text: 'Automatische Sicherung' }), h('label', { class: 'checkline' }, enabled, 'Eingeschaltet')),
      s.passwordUnreadable ? note('Das gespeicherte Passwort lässt sich auf diesem Server nicht lesen (z. B. nach einem Umzug). Bitte neu eingeben.', 'bad') : null,
      h('div', { class: 'grid2' }, field('Zielordner (lokal oder Netzwerkfreigabe)', folder), field('Uhrzeit, täglich', time), field('Anzahl Stände behalten', keep)),
      pw.node,
      h('p', { class: 'muted', text: 'Der Dienst schreibt mit seinem eigenen Konto (' + s.account + ') in den Ordner. Bei einer Netzwerkfreigabe braucht dieses Konto dort Schreibrechte, beim lokalen Systemkonto ist das das Computerkonto (DOMÄNE\\SERVERNAME$). Ältere Stände über der Anzahl werden gelöscht, andere Dateien im Ordner nicht.' }),
      h('div', { class: 'row' },
        h('button', { type: 'button', class: 'btn', text: 'Ordner prüfen', onclick: async () => { try { await api('/api/backup/test-folder', 'POST', { folder: folder.value }); toast('Der Dienst kann in den Ordner schreiben.'); } catch (e) { fail(e); } } }),
        h('button', { type: 'button', class: 'btn', text: 'Speichern und jetzt sichern', onclick: async (ev) => { ev.target.disabled = true; try { await save(); const r = await api('/api/backup/run', 'POST'); toast('Gesichert: ' + r.file); settingsPage(); } catch (e) { fail(e); ev.target.disabled = false; } } }),
        h('button', { class: 'btn p', text: 'Speichern' }))),
    h('div', { class: 'card stack' }, h('h2', { text: 'Letzte Sicherungen' }), runs,
      s.safety.length ? h('p', { class: 'muted', text: 'Sicherheitskopien vor Wiederherstellungen im Datenverzeichnis (Ordner backups): ' + s.safety.join(', ') }) : null));
}

// Wiederherstellen in drei Schritten. setupCode nur bei der Ersteinrichtung von einem anderen Rechner aus.
function restoreCard(setupCode, onDone) {
  const card = h('div', { class: 'card stack' });
  const steps = ['1 Datei wählen', '2 Vorschau', '3 Bestätigen'];
  const head2 = (n) => [h('h2', { text: 'Wiederherstellen' }), h('ol', { class: 'flowsteps' }, ...steps.map((t, i) => h('li', { class: i + 1 === n ? 'on' : i + 1 < n ? 'done' : '', text: t })))];
  const headers = (pw) => { const x = { 'Content-Type': 'application/octet-stream' }; if (pw) x['X-Backup-Password-B64'] = btoa(unescape(encodeURIComponent(pw))); if (setupCode) x['X-Setup-Code'] = setupCode; return x; };
  let preview = null;
  const step1 = () => {
    const file = h('input', { type: 'file', accept: '.rmbackup', required: true });
    const pw = h('input', { type: 'password', autocomplete: 'off' });
    const err = h('div');
    card.replaceChildren(...head2(1), h('form', { class: 'stack', onsubmit: async ev => { ev.preventDefault();
      const btn = ev.submitter; btn.disabled = true; btn.textContent = 'Wird geprüft …';
      try {
        const r = await fetch('/api/backup/restore/check', { method: 'POST', headers: headers(pw.value), body: file.files[0] });
        const data = await r.json().catch(() => 'Fehler ' + r.status);
        if (!r.ok) throw new ApiError(r.status, typeof data === 'string' ? data : 'Fehler ' + r.status);
        preview = data; step2();
      } catch (e) { err.replaceChildren(note(e.message, 'bad')); btn.disabled = false; btn.textContent = 'Datei prüfen'; } } },
      field('Sicherungsdatei (.rmbackup)', file), field('Passwort der Sicherung (leer lassen, wenn ohne Passwort gesichert)', pw), err,
      h('div', null, h('button', { class: 'btn p', text: 'Datei prüfen' }))));
  };
  const step2 = () => {
    const facts = [['Erstellt', dt(preview.createdUtc)], ['Von Server', preview.machine], ['App-Version', preview.appVersion + ' (jetzt ' + preview.currentVersion + ')'],
      ['Releases', String(preview.releases)], ['Benutzer', String(preview.users)], ['Audit-Trail', '✓ in sich lückenlos (' + preview.auditEntries + ' Einträge)'],
      ['Herkunft', preview.ownServer ? '✓ von diesem Server, unverändert' : preview.encrypted ? 'Anderer Server, mit Passwort geschützt' : 'Nicht prüfbar']];
    card.replaceChildren(...head2(2), h('div', { class: 'tiles facts' }, ...facts.map(([k, v]) => h('div', { class: 'fact' }, h('div', { class: 'muted', text: k }), h('strong', { text: v })))),
      preview.ownServer || preview.encrypted ? null : note('Diese Sicherung ist ohne Passwort und stammt nicht nachweisbar von diesem Server. Ob sie unterwegs verändert wurde, lässt sich nicht feststellen. Nur wiederherstellen, wenn Sie der Quelle vertrauen. Die Herkunft wird im Audit-Trail vermerkt.', 'warn'),
      note('Der jetzige Stand (' + preview.currentReleases + ' Releases) wird vollständig ersetzt. Vorher wird er automatisch als Sicherheitskopie im Datenverzeichnis gesichert.', 'warn'),
      h('div', { class: 'row' }, h('button', { type: 'button', class: 'btn', text: 'Andere Datei', onclick: step1 }), h('button', { type: 'button', class: 'btn p', text: 'Weiter', onclick: step3 })));
  };
  const step3 = () => {
    const word = h('input', { autocomplete: 'off', placeholder: 'WIEDERHERSTELLEN' });
    const go = h('button', { class: 'btn danger', text: 'Jetzt wiederherstellen', disabled: true });
    word.addEventListener('input', () => { go.disabled = word.value.trim() !== 'WIEDERHERSTELLEN'; });
    const err = h('div');
    card.replaceChildren(...head2(3), h('form', { class: 'stack', onsubmit: async ev => { ev.preventDefault(); go.disabled = true;
      try {
        const x = { 'Content-Type': 'application/json' }; if (setupCode) x['X-Setup-Code'] = setupCode;
        const r = await fetch('/api/backup/restore', { method: 'POST', headers: x, body: JSON.stringify({ token: preview.token, confirm: word.value.trim() }) });
        const data = await r.json().catch(() => null);
        if (!r.ok) throw new ApiError(r.status, typeof data === 'string' ? data : 'Fehler ' + r.status);
        card.replaceChildren(h('h2', { text: 'Wiederhergestellt' }),
          note('Der Stand vom ' + dt(preview.createdUtc) + ' ist aktiv. Sicherheitskopie des vorherigen Stands: ' + data.safety + '. Eintrag im Audit-Trail erstellt.'
            + (data.restartNeeded ? ' Die Anmeldeart hat sich geändert: Bitte den Dienst neu starten.' : ''), data.restartNeeded ? 'warn' : 'ok'),
          h('div', null, h('button', { type: 'button', class: 'btn p', text: 'Fertig', onclick: onDone })));
      } catch (e) { err.replaceChildren(note(e.message, 'bad')); go.disabled = false; } } },
      field('Zur Bestätigung WIEDERHERSTELLEN eintippen', word), err,
      h('div', { class: 'row' }, h('button', { type: 'button', class: 'btn', text: 'Zurück', onclick: step2 }), go)));
    word.focus();
  };
  step1();
  return card;
}

function backupDatabase(d) {
  const sql = d.kind === 'SqlServer';
  const steps = (items) => h('ol', { class: 'steps' }, ...items.map((x, i) => h('li', null, h('span', { class: 'num', text: String(i + 1) }), h('div', { class: 'stack' }, ...x))));
  return h('div', { class: 'stack' },
    h('div', { class: 'card stack' }, h('h2', { text: 'Wo die Daten liegen' }),
      h('div', { class: 'scroll' }, h('table', null, h('tbody', null,
        h('tr', null, h('td', { text: 'Datenbank' }), h('td', null, pill(sql ? 'Microsoft SQL Server' : 'Lokal (SQLite)', 'ok'))),
        h('tr', null, h('td', { text: 'Verbindung' }), h('td', { text: d.describe })),
        d.warning ? h('tr', null, h('td', { text: 'Hinweis' }), h('td', null, pill(d.warning, 'warn'))) : null))),
      sql && d.localFileLeft ? h('p', { class: 'muted', text: 'Die frühere lokale Datei liegt noch im Datenordner und wird nicht mehr verwendet. Sie kann nach einer Sicherung gelöscht werden.' }) : null),
    sql
      ? h('div', { class: 'card stack' }, h('h2', { text: 'Zurück auf lokal' }),
          steps([['Unter «Jetzt sichern» eine Sicherung herunterladen.'],
            ['Dienst anhalten und auf dem Server als Administrator:', h('code', { class: 'cmd', text: 'ReleaseMaster.exe configure --db Sqlite' })],
            ['Dienst starten, dann unter «Wiederherstellen» die Sicherung einspielen.']]))
      : h('div', { class: 'card stack' }, h('h2', { text: 'Auf einen SQL Server umziehen' }),
          h('p', { text: 'Der SQL Server kann auch auf einer anderen Maschine stehen. Der DBA legt vorher eine leere Datenbank und die Anmeldung an (Computerkonto, gMSA oder SQL-Login).' }),
          steps([['Dienst «Release Master» anhalten.'],
            ['Auf dem Server als Administrator den SQL Server eintragen; die Verbindung wird dabei geprüft:', h('code', { class: 'cmd', text: 'ReleaseMaster.exe configure --db SqlServer --db-server sqlhost.firma.local --db-name ReleaseMaster --db-auth Windows' })],
            ['Daten übernehmen. Geprüft wird vorher und nachher: Audit-Trail, Siegel und Anzahl.', h('code', { class: 'cmd', text: 'ReleaseMaster.exe db-umzug' })],
            ['Dienst starten. Die lokale Datei bleibt als Rückweg liegen.']]),
          h('p', { class: 'muted', text: 'Anleitung für DBA und AD (Rechte, Firewall, TLS, gMSA): docs/SQLSERVER.md im Paket bzw. im Repository.' })));
}

function backupMove() {
  return h('div', { class: 'card stack' }, h('h2', { text: 'Auf einen neuen Server umziehen' }),
    h('ol', { class: 'steps' },
      ...[['Auf dem alten Server unter «Jetzt sichern» eine Sicherung mit Passwort herunterladen.'],
        ['Auf dem neuen Server Release Master installieren, gleiche oder neuere Version.'],
        ['Im Browser auf der Seite der Ersteinrichtung «Aus Sicherung übernehmen» wählen, oder auf der Kommandozeile als Administrator:', h('code', { class: 'cmd', text: 'ReleaseMaster.exe restore D:\\Umzug\\ReleaseMaster.rmbackup' })],
        ['Prüfen, dann den alten Server deinstallieren.']].map((x, i) => h('li', null, h('span', { class: 'num', text: String(i + 1) }), h('div', { class: 'stack' }, ...x)))),
    h('div', { class: 'scroll' }, h('table', null, h('thead', null, h('tr', null, h('th', { text: 'Was' }), h('th', { text: 'Kommt mit?' }))),
      h('tbody', null, ...[['Releases, Einträge, Kommentare, versiegelte Fassungen, Audit-Trail', 'Ja', 'ok'], ['Benutzer, Rollen, Einstellungen, Anmeldeart', 'Ja', 'ok'],
        ['HTTPS-Zertifikat, Servername, Port', 'Nein, gehören zum neuen Server', 'warn'], ['Angemeldete Sitzungen', 'Nein, alle melden sich neu an', 'warn'],
        ['Passwort der automatischen Sicherung', 'Nein, auf dem neuen Server neu eingeben', 'warn']].map(([a, b, c]) => h('tr', null, h('td', { text: a }), h('td', null, pill(b, c))))))),
    h('p', { class: 'muted', text: 'Eine Sicherung aus einer älteren Version wird beim Wiederherstellen angepasst. Eine Sicherung aus einer neueren Version wird abgelehnt: zuerst Release Master aktualisieren.' }));
}

// ---------- Updates ----------
const UPDATE_STEPS = [['Sicherung erstellen', 'Die Datenbank wird vorher gesichert (Ordner backups im Datenverzeichnis).'],
  ['Herunterladen', 'Setup-Datei und Signatur von GitHub laden.'], ['Echtheit prüfen', 'Signatur und SHA-256 müssen stimmen.'],
  ['Installieren', 'Der Dienst wird neu gestartet.'], ['Prüfen', 'Läuft die neue Version?']];
const shortVersion = (v) => (v || '').split('.').slice(0, 3).join('.');

async function updateSection() {
  const s = await api('/api/update/status');
  const wrap = h('div', { class: 'stack' });
  const progress = h('div');
  const notes = (text) => {
    const lines = (text || '').split(/\r?\n/).map(l => l.trim()).filter(Boolean).slice(0, 15);
    return lines.length ? h('ul', { class: 'notes' }, ...lines.map(l => h('li', { text: l.replace(/^[-*#]+\s*/, '') }))) : null;
  };
  const latest = s.latest;
  const blocked = !s.supported ? (s.message && /Container/.test(s.message) ? s.message : 'Updates aus der App gibt es nur unter Windows und macOS. Im Container: Sicherung machen, dann «docker compose pull» und «docker compose up -d».')
    : !s.keysConfigured ? 'Updates sind noch nicht eingerichtet: Der Herausgeber hat noch keinen Update-Schlüssel im Programm hinterlegt. Ohne Schlüssel installiert Release Master nichts.' : null;

  const runSteps = (n, done) => h('ol', { class: 'stepper vertical' }, ...UPDATE_STEPS.map(([t, d], i) =>
    h('li', { class: i < n ? 'done' : i === n ? 'on' : '' }, h('strong', { text: (i < n ? '✓ ' : '') + t }), h('span', { class: 'muted', text: i < n && done[i] ? ' ' + done[i] : ' ' + d }))));

  const waitForRestart = async (target) => {
    const until = Date.now() + 15 * 60 * 1000;
    while (Date.now() < until) {
      await new Promise(r => setTimeout(r, 3000));
      try {
        const r = await fetch('/api/health', { cache: 'no-store' });
        if (r.ok && shortVersion((await r.json()).version) === shortVersion(target)) return true;
      } catch { /* Dienst startet gerade neu */ }
    }
    return false;
  };

  const follow = async (pending) => {
    const done = ['erledigt', 'erledigt', 'Signatur und SHA-256 stimmen'];
    progress.replaceChildren(h('div', { class: 'card stack' }, h('h2', { text: 'Update auf ' + pending.to }), runSteps(3, done),
      note('Release Master ist rund eine Minute nicht erreichbar. Diese Seite wartet und lädt danach neu.', 'warn')));
    const ok = await waitForRestart(pending.to);
    progress.replaceChildren(h('div', { class: 'card stack' }, h('h2', { text: 'Update auf ' + pending.to }),
      ok ? runSteps(5, [...done, 'Dienst neu gestartet', 'Version ' + pending.to + ' läuft']) : runSteps(3, done),
      ok ? note('Fertig. Version ' + pending.to + ' läuft. Die Seite wird neu geladen.', 'ok')
        : note('Die neue Version meldet sich nicht. Schlägt die Installation fehl, bleibt die bisherige Version installiert. Protokoll: ' + pending.log, 'bad')));
    if (ok) setTimeout(() => location.reload(), 2500);
  };

  const install = async (btn) => {
    btn.disabled = true;
    progress.replaceChildren(h('div', { class: 'card stack' }, h('h2', { text: 'Update auf ' + latest.version }), runSteps(0, []),
      h('p', { class: 'muted', text: 'Sichern, herunterladen und prüfen läuft …' })));
    try { await follow(await api('/api/update/install', 'POST')); }
    catch (e) { progress.replaceChildren(note(e.message, 'bad')); btn.disabled = false; settingsPage(); }
  };

  const top = h('div', { class: 'card stack' },
    h('div', { class: 'tiles facts' },
      h('div', { class: 'fact' }, h('div', { class: 'muted', text: 'Installiert' }), h('strong', { text: s.installed })),
      h('div', { class: 'fact' }, h('div', { class: 'muted', text: 'Neueste Version auf GitHub' }),
        h('strong', { text: latest ? latest.version : '–' }), s.available ? pill('neu', 'ok') : null,
        h('div', { class: 'muted', text: (latest && latest.publishedUtc ? 'veröffentlicht ' + dt(latest.publishedUtc) + ' · ' : '') + (s.checkedUtc ? 'zuletzt gesucht ' + dt(s.checkedUtc) : 'noch nicht gesucht') })),
      h('div', { class: 'fact' }, h('div', { class: 'muted', text: 'Echtheit' }),
        h('strong', { text: latest && latest.assetName ? 'Signatur vorhanden' : '–' }),
        h('div', { class: 'muted', text: 'Signatur und SHA-256 werden vor der Installation geprüft, mit dem Schlüssel, der fest im Programm steckt.' }))),
    blocked ? note(blocked, 'warn') : note(s.message, s.available ? 'ok' : 'warn'),
    latest && s.available ? h('div', { class: 'stack' }, h('strong', { text: 'Neu in ' + latest.version }), notes(latest.notes),
      latest.url ? h('a', { href: latest.url, target: '_blank', rel: 'noopener noreferrer', text: 'Alle Änderungen auf GitHub' }) : null) : null,
    h('div', { class: 'row' },
      h('button', { type: 'button', class: 'btn p', text: 'Jetzt aktualisieren', disabled: !s.available || !!blocked || !!s.pending, onclick: ev => install(ev.target) }),
      h('button', { type: 'button', class: 'btn', text: 'Jetzt suchen', onclick: async ev => { ev.target.disabled = true; try { const r = await api('/api/update/check', 'POST'); toast(r.message); settingsPage(); } catch (e) { fail(e); ev.target.disabled = false; } } })),
    h('p', { class: 'muted', text: 'Release Master ist beim Update rund eine Minute nicht erreichbar. Schlägt ein Schritt fehl, bleibt die bisherige Version installiert.' }));

  const st = s.settings;
  const check = h('input', { type: 'checkbox', checked: st.check });
  const auto = h('input', { type: 'checkbox', checked: st.autoInstall });
  const time = h('input', { type: 'time', value: st.time });
  const repo = h('input', { value: st.repository });
  const proxy = h('input', { value: st.proxy, placeholder: 'z. B. http://proxy.bank.local:8080' });
  const token = h('input', { type: 'password', autocomplete: 'new-password', spellcheck: false,
    placeholder: st.hasToken ? 'Gespeichert. Leer lassen, um ihn zu behalten.' : 'github_pat_… (nur bei privatem Repository)' });
  const settingsCard = h('form', { class: 'card stack', onsubmit: async ev => { ev.preventDefault();
      try { await api('/api/update/settings', 'PUT', { check: check.checked, autoInstall: auto.checked, time: time.value, repository: repo.value, proxy: proxy.value, token: token.value.trim() }); toast('Gespeichert.'); settingsPage(); } catch (e) { fail(e); } } },
    h('h2', { text: 'Einstellungen' }),
    h('label', { class: 'checkline' }, check, 'Täglich nach Updates suchen'),
    h('div', { class: 'row' }, h('label', { class: 'checkline' }, auto, 'Automatisch installieren, nachts um'), time),
    h('div', { class: 'grid2' }, field('Quelle (GitHub-Repository)', repo), field('Proxy (falls nötig)', proxy)),
    field('Lese-Token für privates Repository', token),
    st.tokenUnreadable ? note('Der gespeicherte Token lässt sich auf diesem Server nicht entschlüsseln (z. B. nach einem Umzug). Bitte neu eintragen.', 'bad') : null,
    h('p', { class: 'muted', text: 'Nur nötig, wenn das Repository privat ist. Auf GitHub einen «Fine-grained token» nur für dieses Repository mit dem einzigen Recht «Contents: Read-only» anlegen. Der Token wird verschlüsselt gespeichert, nie angezeigt und nur an api.github.com gesendet.' }),
    st.hasToken ? h('div', null, h('button', { type: 'button', class: 'btn s danger', text: 'Gespeicherten Token entfernen', onclick: async () => {
      try { await api('/api/update/settings', 'PUT', { removeToken: true }); toast('Token entfernt.'); settingsPage(); } catch (e) { fail(e); } } })) : null,
    h('p', { class: 'muted', text: 'Ausgeschaltet nimmt der Dienst keine Verbindung ins Internet auf. Für Server ohne Internetzugang gibt es das Update per Datei.' }),
    h('div', null, h('button', { class: 'btn p', text: 'Speichern' })));

  const setup = h('input', { type: 'file', accept: '.msi,.pkg', required: true });
  const sig = h('input', { type: 'file', accept: '.sig', required: true });
  const fileCard = h('form', { class: 'card stack', onsubmit: async ev => { ev.preventDefault();
      const btn = ev.submitter; btn.disabled = true;
      try {
        const sigText = await sig.files[0].text();
        const r = await fetch('/api/update/upload', { method: 'POST', headers: { 'Content-Type': 'application/octet-stream', 'X-Update-Signature': btoa(unescape(encodeURIComponent(sigText))) }, body: setup.files[0] });
        const data = await r.json().catch(() => 'Fehler ' + r.status);
        if (!r.ok) throw new ApiError(r.status, typeof data === 'string' ? data : 'Fehler ' + r.status);
        await follow(data);
      } catch (e) { fail(e); btn.disabled = false; } } },
    h('h2', { text: 'Update per Datei (ohne Internet)' }),
    field('Setup-Datei (ReleaseMaster-….msi bzw. .pkg)', setup), field('Signaturdatei (gleicher Name mit .sig)', sig),
    h('p', { class: 'muted', text: 'Gleiche Prüfung wie beim Download: Signatur und Prüfsumme müssen stimmen, sonst wird nichts installiert. Ältere Versionen als die installierte werden abgelehnt.' }),
    h('div', null, h('button', { class: 'btn', text: 'Prüfen und installieren', disabled: !!blocked || !!s.pending })));

  const history = h('div', { class: 'card stack' }, h('h2', { text: 'Verlauf' }),
    s.runs.length ? h('div', { class: 'scroll' }, h('table', null,
      h('thead', null, h('tr', null, ...['Zeitpunkt', 'Von → Nach', 'Durch', 'Status'].map(t => h('th', { text: t })))),
      h('tbody', null, ...s.runs.map(r => h('tr', null, h('td', { text: dt(r.ts) }), h('td', { text: r.from + ' → ' + r.to }), h('td', { text: r.user }),
        h('td', null, pill(r.ok ? 'Erfolgreich' : r.message, r.ok ? 'ok' : 'bad')))))))
      : h('p', { class: 'muted', text: 'Noch kein Update.' }));

  wrap.append(progress, top, h('div', { class: 'grid2' }, settingsCard, fileCard), history);
  if (s.pending) follow(s.pending);
  return wrap;
}

// ---------- Einstellungen ----------
const ADMIN_SECTIONS = ['Allgemein', 'Arbeitsweise', 'Nutzung', 'Demo-Modus', 'Benutzer und Rollen', 'Freigabe', 'Anmeldung', 'Zertifikate', 'E-Mail', 'Kalender', 'Assistent', 'Ticket-System', 'Import', 'Archiv', 'Datenbank und Sicherung', 'Updates'];
/** Nicht-Administrierende sehen nur, was sie selbst brauchen und ändern dürfen (die API prüft die Rolle ohnehin). */
const sectionsFor = () => can('Administrator') ? ['Mein Konto', ...ADMIN_SECTIONS] : ['Mein Konto'];
const SECTION_KEYS = {
  'Allgemein': [['General:Company', 'Firmenname'], ['General:TimeZone', 'Zeitzone (für «heute», Fristen und Vorankündigungen, z. B. Europe/Zurich)'], ['General:BaseUrl', 'Adresse des Tools für Links in E-Mails']],
  'E-Mail': [['Mail:Host', 'SMTP-Server'], ['Mail:Port', 'Port'], ['Mail:Ssl', 'Verschlüsselt (ja/nein)'], ['Mail:From', 'Absender'], ['Mail:PickupDirectory', 'Oder: Ablageordner statt SMTP']],
  'Kalender': [['Calendar:MaintenanceDays', 'Wartungstage (z. B. Sa, So)']],
  'Import': [['Import:Sure', 'Ampel grün ab (%)'], ['Import:Check', 'Ampel gelb ab (%)']],
  'Archiv': [['Archive:Years', 'Aufbewahrung in Jahren'], ['Archive:Format', 'Format']],
};
const SECTION_HINTS = {
  'Allgemein': 'Die Adresse brauchen E-Mails an Empfänger und Prüfer-Links, z. B. https://release.firma.ch. Leer: die Adresse, unter der Sie gerade arbeiten.',
  'E-Mail': 'Ohne SMTP-Server zeigt das Tool die persönlichen Links zum Kopieren an. Ein Ablageordner legt jede Mail als Datei ab, die Ihr Mailserver abholt.',
  'Kalender': 'An diesen Wochentagen schlägt der Kalender Einführungen vor. Freeze-Fenster und Termine pflegen Sie direkt im Kalender.',
};
let settingsSection = 'Allgemein';
async function settingsPage() {
  const content = h('section', { class: 'stack' });
  const side = h('nav', { class: 'card side', 'aria-label': 'Bereiche der Einstellungen' });
  const show = async (s) => {
    if (!sectionsFor().includes(s)) s = 'Mein Konto';
    settingsSection = s;
    side.replaceChildren(...sectionsFor().filter(n => !(simple() && n === 'Freigabe')).map(n => h('button', { type: 'button', class: n === s ? 'on' : '', 'aria-current': n === s ? 'page' : 'false', text: n, onclick: () => show(n) })));
    if (me.demo && (s === 'Datenbank und Sicherung' || s === 'Updates')) { content.replaceChildren(note('Im Demo-Modus gesperrt: ' + s + ' betrifft die echten Daten. Bitte zuerst den Demo-Modus beenden.', 'info')); return; }
    try { content.replaceChildren(await (s === 'Mein Konto' ? accountSection() : s === 'Nutzung' ? usageSection() : s === 'Benutzer und Rollen' ? usersSection() : s === 'Anmeldung' ? authSection() : s === 'Freigabe' ? ruleSection() : s === 'Arbeitsweise' ? workflowSection() : s === 'Demo-Modus' ? demoSection() : s === 'Zertifikate' ? certSection() : s === 'Datenbank und Sicherung' ? backupSection() : s === 'Updates' ? updateSection() : s === 'Assistent' ? assistantSection() : s === 'Ticket-System' || s === 'Heat-Anbindung' ? heatSection() : keySection(s))); }
    catch (e) { fail(e); }
  };
  const admin = can('Administrator');
  setPage(head('', admin ? 'Einstellungen' : 'Mein Konto', admin ? 'Alles, was ein Administrator einrichtet, an einem Ort. Jede Änderung steht im Audit-Trail.' : me.display + ' · ' + me.login),
    admin ? h('div', { class: 'settings' }, side, content) : h('div', { class: 'settings-one' }, content));
  await show(settingsSection);
}

async function loadSettings() { return Object.fromEntries((await api('/api/settings')).map(s => [s.key, s])); }

async function keySection(name) {
  const all = await loadSettings();
  const inputs = SECTION_KEYS[name].map(([k, l]) => [k, l, h('input', { value: all[k].value, readonly: k === 'Archive:Format' })]);
  return h('form', { class: 'card stack', onsubmit: async ev => { ev.preventDefault();
    try { await api('/api/settings', 'PUT', Object.fromEntries(inputs.filter(([k]) => k !== 'Archive:Format').map(([k, , i]) => [k, i.value]))); toast('Gespeichert.'); } catch (e) { fail(e); } } },
    h('h2', { text: name }), ...inputs.map(([k, l, i]) => field(l + ' (' + all[k].source + ')', i)),
    SECTION_HINTS[name] ? h('p', { class: 'muted', text: SECTION_HINTS[name] }) : null,
    h('div', null, h('button', { class: 'btn p', text: 'Speichern' })));
}

// Modelle zur Auswahl. Muss zu AssistantModels in Domain/Assistant.cs passen.
const MODEL_CHOICES = {
  Claude: [['claude-opus-5-5', 'Claude Opus 5.5, empfohlen'], ['claude-sonnet-5-5', 'Claude Sonnet 5.5, günstiger und schneller'],
    ['claude-haiku-5-5', 'Claude Haiku 5.5, am günstigsten'], ['claude-fable-5-2', 'Claude Fable 5.2, am stärksten und teuersten']],
  OpenAI: [['gpt-6.2-astra', 'GPT-6.2 Astra'], ['gpt-6.2-sol', 'GPT-6.2 Sol'], ['gpt-6-luna', 'GPT-6 Luna']],
};
const OTHER_MODEL = '__andere';

/** Wie AssistantModels.Normalize: «Claude Opus 5.5» wird «claude-opus-5-5». Azure und eigenes Netz bleiben unverändert. */
function normalizeModel(provider, m) {
  m = (m || '').trim();
  if (!m) return m;
  if (provider === 'Claude') { m = m.toLowerCase().replace(/[\s._]+/g, '-').replace(/^-+|-+$/g, ''); return !m || m.startsWith('claude-') ? m : 'claude-' + m; }
  if (provider === 'OpenAI') return m.toLowerCase().replace(/\s+/g, '-');
  return m;
}

/** Schritt-für-Schritt-Anleitung je Anbieter, direkt unter der Auswahl. */
const SETUP_GUIDE = {
  Claude: [
    'Melden Sie sich in der Claude Console mit dem Firmenkonto an: platform.claude.com. Private Konten sind nicht erlaubt.',
    'Als Administrator hier: «Claude (Anthropic)» wählen, ein Modell aus der Liste nehmen (empfohlen: Claude Opus 5.5) und speichern.',
    'Jede Person erstellt in der Claude Console unter «API Keys» › «Create Key» einen eigenen Schlüssel. Er beginnt mit sk-ant- und wird nur einmal angezeigt.',
    'Den Schlüssel in Release Master im Menü unter dem eigenen Namen bei «Mein Konto» einfügen und speichern.',
    'Auf «Mein Konto» «Verbindung testen» klicken. Erscheint «Verbindung klappt», ist alles bereit.'],
  AzureOpenAI: [
    'Im Azure-Portal der Firma die Azure-OpenAI-Ressource öffnen (oder in Azure AI Foundry anlegen lassen).',
    'Unter «Bereitstellungen» (Deployments) ein Modell bereitstellen. Den Namen der Bereitstellung genau so übernehmen, wie er dort steht.',
    'Als Administrator hier: «Azure OpenAI» wählen, unter «Schlüssel und Endpunkt» die Adresse der Ressource kopieren (z. B. https://firma.openai.azure.com), den Namen der Bereitstellung eintragen und speichern.',
    'Jede Person holt sich den Schlüssel unter «Schlüssel und Endpunkt» der Ressource oder bekommt ihn zugeteilt und fügt ihn unter «Mein Konto» ein.',
    'Auf «Mein Konto» «Verbindung testen» klicken.'],
  OpenAI: [
    'Auf platform.openai.com mit dem Firmenkonto anmelden und die Organisation der Firma wählen.',
    'Unter «Settings» › «Organization» › «General» die Organisations-ID kopieren. Sie beginnt mit org-.',
    'Als Administrator hier: «OpenAI» wählen, ein Modell aus der Liste nehmen, die Organisations-ID eintragen und speichern.',
    'Jede Person erstellt unter «API keys» › «Create new secret key» in der Organisation der Firma einen eigenen Schlüssel und fügt ihn unter «Mein Konto» ein.',
    'Auf «Mein Konto» «Verbindung testen» klicken.'],
  Lokal: [
    'Auf einem Server im Firmennetz ein Sprachmodell mit OpenAI-kompatibler Schnittstelle betreiben, z. B. Ollama oder vLLM.',
    'Als Administrator hier: «Sprachmodell im eigenen Netz» wählen und die Adresse des Servers eintragen, z. B. http://llm.intern:11434/v1.',
    'Den Modellnamen genau so eintragen, wie ihn der Server kennt (bei Ollama zeigt «ollama list» die Namen, z. B. llama3.1). Speichern.',
    'Es braucht keine Schlüssel. Zum Prüfen im Detail eines Eintrags einen Vorschlag des Assistenten holen.'],
};

async function assistantSection() {
  const all = await loadSettings();
  let pick = all['Assistant:Provider'].value;
  const P = [['Claude', 'Claude (Anthropic), empfohlen', 'Über das Firmenkonto in der Claude Console. Jede Person hinterlegt ihren eigenen Schlüssel.'],
    ['AzureOpenAI', 'Azure OpenAI', 'Über die Azure-OpenAI-Ressource im Azure-Mandanten der Firma. Jede Person hinterlegt ihren eigenen Schlüssel.'],
    ['OpenAI', 'OpenAI', 'Nur mit der Organisation der Firma (Organisations-ID). Jede Person hinterlegt ihren eigenen Schlüssel.'],
    ['Lokal', 'Sprachmodell im eigenen Netz', 'Eigener Server mit OpenAI-kompatibler Schnittstelle (z. B. Ollama oder vLLM). Es gehen keine Daten ins Internet, es braucht keine Schlüssel.']];
  const url = h('input', { value: all['Assistant:Url'].value }), org = h('input', { value: all['Assistant:OpenAIOrg'].value, placeholder: 'org-…' });
  const imp = h('input', { type: 'checkbox', checked: (all['Assistant:Import'] ? all['Assistant:Import'].value : 'aus') === 'an' });
  const helpersNow = (all['Assistant:Helpers'] ? all['Assistant:Helpers'].value : AI_HELPERS.map(([k]) => k).join(',')).split(',').map(x => x.trim());
  const helperBoxes = AI_HELPERS.map(([k, t]) => ({ k, cb: h('input', { type: 'checkbox', checked: helpersNow.includes(k) }), t }));
  // Freies Feld für Azure (Bereitstellung), eigenes Netz und «Andere Kennung». Alte Anzeigenamen werden gleich umgewandelt.
  const model = h('input', { value: normalizeModel(pick, all['Assistant:Model'].value), spellcheck: 'false', autocomplete: 'off' });
  const modelSel = h('select', { onchange: () => draw() });
  const box = h('div', { class: 'stack' }), extra = h('div', { class: 'stack' });
  const modelValue = () => MODEL_CHOICES[pick] && modelSel.value !== OTHER_MODEL ? modelSel.value : normalizeModel(pick, model.value);
  const fillModels = () => {
    const list = MODEL_CHOICES[pick] || [];
    const cur = normalizeModel(pick, model.value);
    const known = list.some(([id]) => id === cur);
    const chosen = known ? cur : cur ? OTHER_MODEL : list[0][0];
    modelSel.replaceChildren(...list.map(([id, t]) => h('option', { value: id, text: t + ' (' + id + ')', selected: id === chosen })),
      h('option', { value: OTHER_MODEL, text: 'Andere Kennung eingeben …', selected: chosen === OTHER_MODEL }));
    if (!known && !cur) model.value = '';
  };
  const guide = () => h('details', { class: 'guide' }, h('summary', { text: 'Anleitung: So richten Sie ' + P.find(([k]) => k === pick)[1].replace(', empfohlen', '') + ' ein' }),
    h('ol', { class: 'plain-ol stack' }, ...SETUP_GUIDE[pick].map(t => h('li', { text: t }))),
    h('p', { class: 'muted', text: pick === 'AzureOpenAI'
      ? 'Meldet der Test «Antwort 404», stimmt der Name der Bereitstellung oder die Adresse nicht. Meldet er 401, stimmt der Schlüssel nicht.'
      : 'Meldet der Test «Antwort 404», kennt der Anbieter den Modellnamen nicht: Tragen Sie die genaue Kennung ein (z. B. claude-opus-5-5), nicht den Anzeigenamen wie «Claude Opus 5.5». Meldet er 401, stimmt der Schlüssel nicht.' }));
  const draw = () => {
    box.replaceChildren(...P.map(([k, t, d]) => h('label', { class: 'choice' + (k === pick ? ' on' : '') },
      h('input', { type: 'radio', name: 'prov', value: k, checked: k === pick, onchange: () => { pick = k; if (Object.values(MODEL_CHOICES).flat().some(([id]) => id === model.value)) model.value = ''; if (MODEL_CHOICES[pick]) fillModels(); draw(); } }), h('span', null, h('strong', { text: t }), h('br'), h('span', { class: 'muted', text: d })))));
    url.placeholder = pick === 'Lokal' ? 'http://llm.intern:11434/v1' : 'https://firma.openai.azure.com';
    model.placeholder = pick === 'Claude' ? 'claude-opus-5-5' : pick === 'Lokal' ? 'llama3.1' : pick === 'AzureOpenAI' ? 'Name wie im Azure-Portal' : '';
    const list = MODEL_CHOICES[pick];
    extra.replaceChildren(...[
      pick === 'Lokal' || pick === 'AzureOpenAI' ? field(pick === 'Lokal' ? 'Adresse des Sprachmodell-Servers (leer: Assistent aus)' : 'Adresse der Azure-OpenAI-Ressource', url) : null,
      list ? field('Modell', modelSel) : null,
      !list || modelSel.value === OTHER_MODEL ? field(pick === 'AzureOpenAI' ? 'Name der Bereitstellung (Deployment)' : list ? 'Genaue Kennung des Modells' : 'Modellname', model) : null,
      pick === 'OpenAI' ? field('Organisations-ID der Firma', org) : null,
      guide(),
      pick !== 'Lokal' ? h('div', { class: 'msg warn' }, h('strong', { text: 'Nur Firmenkonten. ' }),
        'Private Konten bei KI-Anbietern sind nicht erlaubt. Es gibt keinen gemeinsamen Schlüssel: Jede Person hinterlegt unter «Mein Konto» den Schlüssel ihres eigenen Firmenkontos. Niemand, auch kein Administrator, kann den Schlüssel einer anderen Person sehen oder benutzen. ',
        'Die Texte eines Eintrags gehen beim Formulieren an den Anbieter. Klären Sie vorher mit Datenschutz und Compliance, ob das für Ihre Daten zulässig ist.') : null].filter(Boolean));
  };
  if (MODEL_CHOICES[pick]) fillModels();
  draw();
  return h('form', { class: 'card stack', onsubmit: async ev => { ev.preventDefault();
    const m = modelValue(); model.value = m;
    try { await api('/api/settings', 'PUT', { 'Assistant:Provider': pick, 'Assistant:Url': url.value, 'Assistant:Model': m, 'Assistant:OpenAIOrg': org.value, 'Assistant:Import': imp.checked ? 'an' : 'aus', 'Assistant:Helpers': helperBoxes.filter(b => b.cb.checked).map(b => b.k).join(',') }); assistantOn = null; assistantInfo = null; tipLoadedAt = 0; toast(pick === 'Lokal' ? 'Gespeichert.' : 'Gespeichert. Jetzt unter «Mein Konto» den eigenen Schlüssel hinterlegen und die Verbindung testen.'); } catch (e) { fail(e); } } },
    h('h2', { text: 'Assistent' }), h('p', { class: 'muted', text: 'Der Assistent schlägt Texte für Fachbereich und Management vor. Nichts wird ohne «Übernehmen» gespeichert.' }),
    h('fieldset', { class: 'stack' }, h('legend', { class: 'kicker', text: 'Welches Sprachmodell formuliert?' }), box), extra,
    h('fieldset', { class: 'stack tight' }, h('legend', { class: 'kicker', text: 'KI-Hilfen in der App (jede einzeln)' }),
      ...helperBoxes.map(b => h('label', { class: 'checkline' }, b.cb, b.t)),
      h('p', { class: 'muted mt0', text: 'Die Hilfen laufen nur auf Klick, mit dem Schlüssel der Person, und liefern Vorschläge. Es geht nur das nötige Feld an den Anbieter; Personen, E-Mail-Adressen und Telefonnummern sind maskiert. Die Tipps nach festen Regeln (Freeze, offene Incidents, fehlende Angaben …) laufen immer, auch ohne KI.' })),
    h('label', { class: 'checkline' }, imp, 'Auch beim Import helfen: Spalten zuordnen und Namen und Werte abgleichen'),
    h('p', { class: 'muted mt0', text: 'Dabei gehen nur Spaltenköpfe, höchstens fünf Beispielzeilen mit maskierten Personen, E-Mail-Adressen und Telefonnummern sowie Applikationsnamen an den Anbieter, nie die ganze Datei. Die Regeln zum Bereinigen (Schreibweisen, doppelte Zeilen, leere Felder) laufen immer nur auf diesem Server.' }),
    h('div', null, h('button', { class: 'btn p', text: 'Speichern' })));
}

// ---------- Ticket-System (Ivanti/Heat, ServiceNow, Jira und weitere) ----------
// Muss zur Prüfung in Domain/Heat.cs (HeatSettings.HostProblem) passen; der Server prüft trotzdem.
function heatHostProblem(variant, host, tool) {
  tool = tool || 'ivanti';
  if (!host) return null;
  if (host.includes('://')) return 'Bitte nur den Servernamen eingeben, ohne https://.';
  if (/[\/?# @\\]/.test(host)) return 'Bitte nur den Servernamen eingeben, ohne Pfad.';
  if (!/^[a-z0-9.-]+(:\d{1,5})?$/i.test(host)) return 'Das ist kein gültiger Servername.';
  if (tool === 'ivanti' && variant === 'Cloud' && !/\.ivanticloud\.com$/i.test(host.split(':')[0])) return 'Eine Ivanti-Cloud-Adresse endet auf .ivanticloud.com, z. B. firma.ivanticloud.com.';
  if (tool === 'jira' && variant === 'Cloud' && !/\.atlassian\.net$/i.test(host.split(':')[0])) return 'Eine Jira-Cloud-Adresse endet auf .atlassian.net, z. B. firma.atlassian.net.';
  return null;
}
// Was der Admin des Ticket-Systems einrichten muss, je Tool mit direkter Anbindung.
const ITSM_CHECKLIST = {
  ivanti: [
    'Ein eigenes Konto anlegen, z. B. «svc-releasemaster». Kein persönliches Konto.',
    'Diesem Konto eine Rolle geben, die nur lesen darf: Change-Requests mit Status. Kein Schreiben, keine Admin-Rechte.',
    'Im Configuration Console unter «Security Controls › API Keys» eine REST-API-Schlüsselgruppe anlegen (falls keine besteht) und darin einen API-Schlüssel für dieses Konto und diese Rolle erzeugen.',
    'Den Schlüssel auf die IP-Adresse des Release-Master-Servers beschränken.',
    'Den Schlüssel (Reference ID) sicher übergeben, nicht im Klartext per E-Mail.',
    'Ein Ablaufdatum festlegen und den Schlüssel regelmässig erneuern, z. B. alle 12 Monate.'],
  servicenow: [
    'Einen technischen Benutzer anlegen, z. B. «svc-releasemaster», mit «Web service access only». Kein persönliches Konto.',
    'Dem Benutzer nur Leserechte auf change_request geben (z. B. eine eigene Rolle mit Lese-ACL). Kein Schreiben, keine Admin-Rechte.',
    'Empfohlen: unter «System Web Services › API Access Policies» einen REST-API-Schlüssel für diesen Benutzer erzeugen und eine Authentifizierungsrichtlinie für die Table-API anlegen. Sonst das Passwort des technischen Benutzers verwenden.',
    'Den Zugriff auf die IP-Adresse des Release-Master-Servers beschränken (IP Address Access Control oder Richtlinie).',
    'Schlüssel oder Passwort sicher übergeben, nicht im Klartext per E-Mail.',
    'Ein Ablaufdatum festlegen und regelmässig erneuern, z. B. alle 12 Monate.'],
  jira: [
    'Ein eigenes Konto anlegen, z. B. «svc-releasemaster@firma.ch». Kein persönliches Konto.',
    'Dem Konto im Service-Projekt nur das Recht «Projekte durchsuchen» geben (Leserechte). Kein Bearbeiten, keine Admin-Rechte.',
    'Jira Cloud: mit diesem Konto unter id.atlassian.com › Sicherheit › API-Token ein Token erstellen. Jira Data Center: im Profil ein persönliches Zugriffstoken erstellen.',
    'Den Projektschlüssel nennen, z. B. «ITSM» (steht vor jeder Vorgangsnummer).',
    'Das Token sicher übergeben, nicht im Klartext per E-Mail.',
    'Ein Ablaufdatum festlegen und das Token regelmässig erneuern, z. B. alle 12 Monate.'],
};
let heatTab = '';
async function heatSection() {
  const st = await api('/api/heat');
  const tool = st.tools.find(t => t.id === st.tool) || st.tools[0];
  const TN = st.displayName || tool.name;
  const w = { variant: st.variant, host: st.apiTool === st.tool ? st.host : '', key: '', interval: String(st.intervalMinutes), approved: st.approvedStatuses,
    user: st.apiTool === st.tool ? st.user : '', auth: st.auth || 'apikey', project: st.project || '', step: 1, test: null };
  const keyHere = st.hasKey && st.apiTool === st.tool;
  if (!['api', 'export', 'cols'].includes(heatTab) || (heatTab === 'api' && !tool.api) || (heatTab === 'cols' && tool.id !== 'other'))
    heatTab = tool.id === 'other' && !st.columns.number ? 'cols' : tool.api && keyHere ? 'api' : 'export';
  const wrap = h('div', { class: 'stack' });
  const last = st.runs[0];
  const status = !st.active ? h('div', { class: 'msg warn', role: 'status', text: 'Noch keine Daten. Das Gate «Changes vom CAB genehmigt» ist inaktiv, bis ' + (tool.api ? 'die Anbindung eingerichtet oder ' : '') + 'ein Export importiert ist.' })
    : h('div', { class: 'card row' }, last ? pill(last.ok ? 'Letzter Abgleich erfolgreich' : 'Letzter Abgleich fehlgeschlagen', last.ok ? 'ok' : 'bad') : pill('Noch kein Abgleich', 'warn'),
      h('span', { class: 'grow', text: [last && dt(last.ts), last && (last.source === 'Heat' ? 'API' : last.source), last && last.message, st.changes + ' Changes gespeichert'].filter(Boolean).join(' · ') }),
      st.configured ? h('button', { type: 'button', class: 'btn s', text: 'Jetzt abgleichen', onclick: async () => { try { const x = await api('/api/heat/sync', 'POST'); toast(x.message); show(); } catch (e) { fail(e); } } }) : null);
  const keyWarn = st.keyUnreadable ? note('Der gespeicherte Schlüssel lässt sich auf diesem Server nicht entschlüsseln (z. B. nach einem Umzug). Bitte neu eingeben.', 'bad')
    : st.hasKey && st.apiTool !== st.tool ? note('Eine direkte Anbindung ist noch für ' + ((st.tools.find(t => t.id === st.apiTool) || {}).name || st.apiTool) + ' gespeichert und ruht. Sie gilt wieder, wenn dieses Tool gewählt ist.', 'info') : null;
  const tabs = h('div', { class: 'tabs', role: 'tablist' });
  const body = h('div', { class: 'stack' });
  const show = async () => { try { settingsSection = 'Ticket-System'; wrap.replaceWith(await heatSection()); } catch (e) { fail(e); } };

  // Auswahl des Tools: Karten wie im Mockup. Ein Klick speichert, gespeicherte Tickets bleiben, wie sie sind.
  const picker = h('div', { class: 'itsm-grid', role: 'radiogroup', 'aria-label': 'Ticket-System' }, ...st.tools.map(t => h('label', { class: 'choice' + (t.id === st.tool ? ' on' : '') },
    h('input', { type: 'radio', name: 'itsm-tool', value: t.id, checked: t.id === st.tool, onchange: async () => {
      try { await api('/api/heat/tool', 'PUT', { tool: t.id }); heatTab = ''; toast('Ticket-System: ' + t.name + '.'); show(); } catch (e) { fail(e); } } }),
    h('span', null, h('strong', { text: t.name }), h('br'), h('span', { class: 'muted', text: (t.api ? 'Export und direkte Anbindung' : t.id === 'other' ? 'Export mit eigener Spaltenzuordnung' : 'Export') + (t.examples ? ' · z. B. ' + t.examples : '') })))));
  const dispName = h('input', { value: st.customName || '', placeholder: tool.name, maxlength: '60' });
  const nameRow = h('form', { class: 'row', onsubmit: async ev => { ev.preventDefault();
    try { await api('/api/heat/tool', 'PUT', { tool: st.tool, displayName: dispName.value }); toast('Gespeichert.'); show(); } catch (e) { fail(e); } } },
    h('div', { class: 'grow' }, field('Anzeigename (freiwillig)', dispName)), h('button', { class: 'btn s', text: 'Speichern' }));

  const drawTabs = () => {
    const T = [['export', 'Export importieren']];
    if (tool.api) T.unshift(['api', 'Direkte Anbindung (empfohlen)']);
    if (tool.id === 'other') T.unshift(['cols', 'Spalten zuordnen']);
    tabs.replaceChildren(...T.map(([k, t]) =>
      h('button', { type: 'button', role: 'tab', class: k === heatTab ? 'on' : '', 'aria-selected': String(k === heatTab), text: t, onclick: () => { heatTab = k; drawTabs(); draw(); } })));
  };

  const stepList = () => h('ol', { class: 'steps', 'aria-label': 'Schritte' }, ...['Adresse', 'Zugang einrichten', 'Zugangsdaten', 'Verbindung testen'].map((t, i) =>
    h('li', { 'aria-current': i + 1 === w.step ? 'step' : null }, h('span', { class: 'num' + (i + 1 === w.step ? '' : i + 1 < w.step ? ' done' : ' todo'), text: i + 1 < w.step ? '✓' : String(i + 1) }),
      h('span', { class: 'heat-step' + (i + 1 === w.step ? ' on' : ''), text: t }))));

  const PLACE = { ivanti: { Cloud: 'firma.ivanticloud.com', Server: 'heat.firma.ch' }, servicenow: { Cloud: 'firma.service-now.com', Server: 'firma.service-now.com' }, jira: { Cloud: 'firma.atlassian.net', Server: 'jira.firma.ch' } };
  const VARIANTS = {
    ivanti: [['Cloud', 'Cloud', 'Ivanti Neurons for ITSM, Adresse wie firma.ivanticloud.com. Der API-Schlüssel ist immer verfügbar.'],
      ['Server', 'Eigener Server (On-Premises)', 'Ivanti Service Manager ab Version 2017.3. Ältere Heat-Versionen haben keine REST-Schnittstelle: dann den Export importieren.']],
    jira: [['Cloud', 'Jira Cloud', 'Adresse wie firma.atlassian.net. Anmeldung mit E-Mail und API-Token.'],
      ['Server', 'Jira Data Center (eigener Server)', 'Anmeldung mit persönlichem Zugriffstoken (ab Jira 8.14).']],
  };
  const stepOne = () => {
    const msg = h('div', { role: 'status' });
    const host = h('input', { id: 'heat-host', value: w.host, placeholder: PLACE[tool.id][w.variant] || '', autocomplete: 'off', spellcheck: 'false' });
    const check = () => { w.host = host.value.trim().toLowerCase().replace(/\.$/, ''); const p = heatHostProblem(w.variant, w.host, tool.id);
      msg.replaceChildren(p ? h('span', { class: 'bad-text', text: p }) : w.host ? h('span', { class: 'ok-text', text: '✓ Format passt.' })
        : h('span', { class: 'muted', text: 'Nur der Servername, z. B. ' + (PLACE[tool.id][w.variant] || '') + ', ohne https:// und ohne Pfad. https:// wird ergänzt.' })); };
    host.addEventListener('input', check); check();
    const V = VARIANTS[tool.id];
    return [h('h2', { text: '1 · ' + (V ? 'Welche Variante und welche Adresse?' : 'Welche Adresse?') }),
      V ? h('fieldset', { class: 'stack' }, h('legend', { class: 'kicker', text: 'Wo läuft ' + tool.name + '?' }), ...V.map(([k, t, d]) => h('label', { class: 'choice' + (k === w.variant ? ' on' : '') },
        h('input', { type: 'radio', name: 'heat-variant', value: k, checked: k === w.variant, onchange: () => { w.variant = k; draw(); } }),
        h('span', null, h('strong', { text: t }), h('br'), h('span', { class: 'muted', text: d }))))) : null,
      field('Adresse von ' + tool.name, host), msg,
      w.variant === 'Server' || tool.id === 'servicenow' ? h('p', { class: 'muted', text: 'Der Release-Master-Server muss ' + tool.name + ' über HTTPS erreichen und dessen Zertifikat vertrauen. Bei einem firmeneigenen Zertifikat das Stammzertifikat auf dem Release-Master-Server installieren.' }) : null];
  };

  const stepTwo = () => {
    const list = ITSM_CHECKLIST[tool.id] || [];
    return [h('h2', { text: '2 · Das muss der Admin von ' + tool.name + ' tun' }),
      h('p', { class: 'muted', text: 'Diese Liste können Sie weitergeben. Danach braucht Release Master nur noch die Zugangsdaten.' }),
      h('ol', { class: 'stack plain-ol' }, ...list.map(t => h('li', { text: t }))),
      h('p', { class: 'muted', text: 'Release Master liest nur Changes und ihren Status. Es schreibt nie etwas nach ' + tool.name + '.' }),
      h('div', null, h('button', { type: 'button', class: 'btn s', text: 'Liste kopieren', onclick: async () => {
        try { await navigator.clipboard.writeText('Zugang für Release Master zu ' + tool.name + ' (nur lesen)\n' + list.map((t, i) => (i + 1) + '. ' + t).join('\n')); toast('Kopiert.'); } catch { toast('Kopieren ist hier nicht möglich. Bitte markieren und kopieren.', 'warn'); } } }))];
  };

  const stepThree = () => {
    const keyLabel = tool.id === 'ivanti' ? 'API-Schlüssel (Reference ID)' : tool.id === 'jira' ? (w.variant === 'Server' ? 'Persönliches Zugriffstoken' : 'API-Token')
      : w.auth === 'basic' ? 'Passwort des technischen Benutzers' : 'REST-API-Schlüssel';
    const key = h('input', { id: 'heat-key', type: 'password', value: w.key, autocomplete: 'new-password', placeholder: keyHere ? 'Gespeichert. Leer lassen, um ihn zu behalten.' : 'Einfügen', oninput: () => { w.key = key.value.trim(); } });
    const interval = h('input', { type: 'number', min: '5', max: '1440', value: w.interval, class: 'narrow', oninput: () => { w.interval = interval.value; } });
    const approved = h('input', { value: w.approved, oninput: () => { w.approved = approved.value; } });
    const user = h('input', { value: w.user, autocomplete: 'off', spellcheck: 'false', placeholder: tool.id === 'jira' ? 'svc-releasemaster@firma.ch' : 'svc-releasemaster', oninput: () => { w.user = user.value.trim(); } });
    const project = h('input', { value: w.project, class: 'narrow', autocomplete: 'off', spellcheck: 'false', placeholder: 'ITSM', oninput: () => { w.project = project.value.trim().toUpperCase(); } });
    const authBox = tool.id === 'servicenow' ? h('fieldset', { class: 'stack' }, h('legend', { class: 'kicker', text: 'Anmeldung' }),
      ...[['apikey', 'REST-API-Schlüssel (empfohlen)', 'Ab ServiceNow Washington DC. Der Schlüssel gehört zum technischen Benutzer.'], ['basic', 'Technischer Benutzer mit Passwort', 'Für ältere Versionen. Der Benutzer braucht «Web service access only».']]
        .map(([k, t, d]) => h('label', { class: 'choice' + (k === w.auth ? ' on' : '') }, h('input', { type: 'radio', name: 'sn-auth', value: k, checked: k === w.auth, onchange: () => { w.auth = k; draw(); } }),
          h('span', null, h('strong', { text: t }), h('br'), h('span', { class: 'muted', text: d }))))) : null;
    const needUser = (tool.id === 'jira' && w.variant === 'Cloud') || (tool.id === 'servicenow' && w.auth === 'basic');
    return [h('h2', { text: '3 · Zugangsdaten hinterlegen' }), authBox,
      tool.id === 'jira' ? field('Projektschlüssel', project) : null,
      needUser ? field(tool.id === 'jira' ? 'E-Mail des Lese-Kontos' : 'Technischer Benutzer', user) : null,
      field(keyLabel, key),
      h('div', { class: 'msg info', text: 'Schlüssel, Token oder Passwort werden verschlüsselt gespeichert und nie mehr angezeigt, auch nicht Administratoren. Sie können nur ersetzt oder entfernt werden. Beides steht im Audit-Trail.' }),
      h('div', { class: 'grid2' }, field('Abgleich alle … Minuten', interval), field('Als genehmigt gelten diese Status', approved)),
      h('p', { class: 'muted', text: 'Die Status heissen in jedem Tool etwas anders. Tragen Sie die Status ein, die bei Ihnen nach dem CAB-Entscheid kommen, getrennt mit Komma. Vorgabe für ' + tool.name + ': ' + tool.defaultApproved + '.' }),
      keyHere ? h('div', null, h('button', { type: 'button', class: 'btn s danger', text: 'Gespeicherten Schlüssel entfernen', onclick: async () => {
        try { await api('/api/heat', 'PUT', { removeKey: true }); toast('Schlüssel entfernt. Der Abgleich ist aus.'); show(); } catch (e) { fail(e); } } })) : null];
  };

  const payload = () => ({ variant: tool.id === 'servicenow' ? 'Cloud' : w.variant, host: w.host, apiKey: w.key || null, user: w.user, auth: w.auth, project: w.project });
  const stepFour = () => {
    const out = h('div', { class: 'stack', 'aria-live': 'polite' });
    const drawTest = () => out.replaceChildren(...(w.test ? [
      ...w.test.checks.map(c => h('div', { class: 'msg ' + (c.state === 'ok' ? 'ok' : c.state === 'bad' ? 'bad' : 'info') },
        h('strong', { text: (c.state === 'ok' ? '✓ ' : c.state === 'bad' ? '✕ ' : '– ') + c.title }), h('div', { text: c.detail }))),
      w.test.ok ? h('div', { class: 'msg ok', role: 'status', text: 'Verbindung steht. Mit «Speichern und aktivieren» wird der Abgleich eingeschaltet, und das Gate «Changes vom CAB genehmigt» zählt ab dann.' }) : null] : []));
    drawTest();
    return [h('h2', { text: '4 · Verbindung testen' }),
      h('p', { class: 'muted', text: 'Der Test ruft die Adresse auf, prüft die Anmeldung und liest einen Change zur Probe. Es wird nichts gespeichert und nichts nach ' + tool.name + ' geschrieben.' }),
      h('div', null, h('button', { type: 'button', class: 'btn', text: 'Verbindung testen', onclick: async (ev) => {
        ev.target.disabled = true; ev.target.textContent = 'Teste …';
        try { w.test = await api('/api/heat/test', 'POST', payload()); drawTest(); } catch (e) { fail(e); }
        finally { ev.target.disabled = false; ev.target.textContent = 'Verbindung testen'; } } })), out];
  };

  const draw = () => {
    if (heatTab === 'export') { body.replaceChildren(exportPart()); return; }
    if (heatTab === 'cols') { body.replaceChildren(colsPart()); return; }
    const parts = [stepOne, stepTwo, stepThree, stepFour][w.step - 1]();
    const back = h('button', { type: 'button', class: 'btn', text: 'Zurück', disabled: w.step === 1, onclick: () => { w.step--; draw(); } });
    const next = h('button', { type: 'button', class: 'btn p', text: w.step === 4 ? 'Speichern und aktivieren' : 'Weiter', onclick: async () => {
      if (w.step === 1) { const p = !w.host ? 'Bitte die Adresse eingeben.' : heatHostProblem(w.variant, w.host, tool.id); if (p) { toast(p, 'bad'); return; } }
      if (w.step === 3) {
        if (!w.key && !keyHere) { toast('Bitte Schlüssel, Token oder Passwort eingeben.', 'bad'); return; }
        if (tool.id === 'jira' && !/^[A-Z][A-Z0-9_]{0,19}$/.test(w.project)) { toast('Bitte den Projektschlüssel eingeben, z. B. «ITSM».', 'bad'); return; }
        if (((tool.id === 'jira' && w.variant === 'Cloud') || (tool.id === 'servicenow' && w.auth === 'basic')) && !w.user) { toast(tool.id === 'jira' ? 'Bitte die E-Mail des Lese-Kontos eingeben.' : 'Bitte den technischen Benutzer eingeben.', 'bad'); return; }
      }
      if (w.step < 4) { w.step++; draw(); return; }
      try { await api('/api/heat', 'PUT', Object.assign(payload(), { intervalMinutes: Number(w.interval), approvedStatuses: w.approved }));
        toast(w.test && w.test.ok ? 'Gespeichert. Der Abgleich läuft ab jetzt.' : 'Gespeichert. Der Verbindungstest war noch nicht erfolgreich.', w.test && w.test.ok ? 'ok' : 'warn'); show(); } catch (e) { fail(e); } } });
    body.replaceChildren(h('div', { class: 'heat-wiz' }, stepList(), h('div', { class: 'card stack' }, ...parts, h('div', { class: 'row heat-nav' }, back, next))));
  };

  // «Anderes Tool»: welche Spalte des Exports Nummer, Status, Betreff und (freiwillig) Art enthält. Gross/klein egal.
  const colsPart = () => {
    const c = st.columns;
    const num = h('input', { value: c.number, placeholder: 'z. B. Ticket-Nr.' }), sta = h('input', { value: c.status, placeholder: 'z. B. Status' });
    const sub = h('input', { value: c.subject, placeholder: 'z. B. Titel' }), kin = h('input', { value: c.kind, placeholder: 'z. B. Typ' });
    return h('form', { class: 'card stack', onsubmit: async ev => { ev.preventDefault();
      if (!num.value.trim() || !sta.value.trim()) { toast('Nummer und Status sind nötig.', 'bad'); return; }
      try { await api('/api/heat/tool', 'PUT', { tool: 'other', columns: { number: num.value, status: sta.value, subject: sub.value, kind: kin.value } }); heatTab = 'export'; toast('Zuordnung gespeichert.'); show(); } catch (e) { fail(e); } } },
      h('h2', { text: 'Spalten zuordnen' }),
      h('p', { class: 'muted mt0', text: 'Einmal festlegen, wie die Spalten im Export Ihres Tools heissen. Genau so, wie sie in der Kopfzeile stehen; Gross- und Kleinschreibung spielt keine Rolle.' }),
      h('div', { class: 'grid2' }, field('Spalte mit der Nummer', num), field('Spalte mit dem Status', sta), field('Spalte mit dem Betreff (freiwillig)', sub), field('Spalte mit der Art (freiwillig)', kin)),
      h('p', { class: 'muted', text: 'Art: steht dort z. B. «Change», «Incident» oder «Problem», erkennt der Import die Art pro Zeile. Ohne diese Spalte wählen Sie die Art in der Vorschau.' }),
      h('div', null, h('button', { class: 'btn p', text: 'Speichern' })));
  };

  const exportPart = () => {
    const file = h('input', { type: 'file', accept: '.csv,.xlsx', 'aria-label': 'Export-Datei auswählen' });
    const out = h('div', { class: 'stack' });
    const KL = { Changes: 'Changes', Incidents: 'Incidents', Problems: 'Problems' };
    const ONE = { Changes: 'Change', Incidents: 'Incident', Problems: 'Problem' };
    // Aus welchem Tool die Datei stammt: Vorgabe ist das gewählte, für Kunden mit einem anderen Tool umstellbar.
    const from = h('select', { 'aria-label': 'Aus welchem Tool?' }, ...st.tools.filter(t => t.id !== 'other' || st.columns.number).map(t => h('option', { value: t.id, text: t.name, selected: t.id === st.tool })));
    // Erst Vorschau: das Tool erkennt, ob die Datei Changes, Incidents oder Problems enthält. Die Erkennung lässt sich korrigieren.
    const preview = async (kind) => {
      const f = file.files[0]; if (!f) { toast('Bitte eine Datei wählen.', 'bad'); return; }
      out.replaceChildren(h('p', { class: 'muted', role: 'status', text: 'Datei wird gelesen … Bei grossen Exporten kann das einige Sekunden dauern.' }));
      const q = '&tool=' + encodeURIComponent(from.value);
      try {
        const p = await api('/api/heat/import?name=' + encodeURIComponent(f.name) + (kind ? '&kind=' + kind : '') + q, 'POST', undefined, f);
        const sel = h('select', { 'aria-label': 'Art der Datei', onchange: () => preview(sel.value) }, ...Object.keys(KL).map(k => h('option', { value: k, text: KL[k] })));
        sel.value = p.kind;
        out.replaceChildren(h('div', { class: 'card stack' },
          h('div', { class: 'row' }, h('strong', { text: (kind ? 'Gewählt: ' : 'Erkannt: ') + KL[p.kind] + ' · ' + p.count + (p.count === 1 ? ' Zeile' : ' Zeilen') + ' · gelesen als ' + p.toolName }), h('span', { class: 'grow' }), field('Art', sel)),
          h('div', { class: 'scroll' }, h('table', null, h('thead', null, h('tr', null, ...['Nummer', 'Status', 'Betreff'].map(t => h('th', { text: t })))),
            h('tbody', null, ...p.sample.map(x => h('tr', null, h('td', { text: x.number }), h('td', { text: x.status }), h('td', { text: x.subject || '–' })))))),
          p.info ? h('p', { class: 'muted', text: (p.info.kindReason ? 'Art ' + p.info.kindReason + '. ' : '') + (/^Blatt /.test(p.info.sheet) ? p.info.sheet : 'Blatt «' + p.info.sheet + '»') + ', Kopfzeile in Zeile ' + p.info.headerRow + '. Nummer aus «' + p.info.numberColumn + '», Status aus «' + p.info.statusColumn + '», '
            + (p.info.subjectColumn ? 'Betreff aus «' + p.info.subjectColumn + '».' : 'keine Spalte für den Betreff gefunden.')
            + ' ' + p.info.rows + ' Datenzeilen gelesen, ' + p.count + ' übernommen'
            + (p.info.noNumber ? ', ' + p.info.noNumber + ' ohne gültige Nummer' : '') + (p.info.noStatus ? ', ' + p.info.noStatus + ' ohne Status' : '')
            + (p.info.otherKind ? ', ' + p.info.otherKind + ' einer anderen Art übersprungen (dafür die Art oben umstellen und nochmals importieren)' : '')
            + (p.info.duplicates ? ', ' + p.info.duplicates + ' weitere Zeilen zum gleichen ' + ONE[p.kind] + ' zusammengeführt' : '') + '.' }) : null,
          p.columns.length ? h('p', { class: 'muted', text: 'Weitere Spalten: ' + p.columns.join(', ') + (p.columns.length >= 30 ? ' …' : '') }) : null,
          p.removes ? note(p.removes + ' bisher gespeicherte ' + KL[p.kind] + ' stehen nicht mehr in dieser Datei und hängen an keinem Eintrag. Sie werden beim Importieren entfernt.', 'warn') : null,
          p.kind !== 'Changes' ? note(KL[p.kind] + ' zählen nicht für das Gate «Changes vom CAB genehmigt». Sie stehen unter Bibliothek › Tickets › ' + KL[p.kind] + ' und lassen sich an Releases hängen.', 'ok') : null,
          h('div', { class: 'row' }, h('button', { type: 'button', class: 'btn', text: 'Abbrechen', onclick: () => { file.value = ''; out.replaceChildren(); } }),
            h('button', { type: 'button', class: 'btn p', text: p.count + ' ' + KL[p.kind] + ' importieren', onclick: async (ev) => {
              ev.target.disabled = true;
              try { const x = await api('/api/heat/import?commit=true&kind=' + p.kind + '&name=' + encodeURIComponent(f.name) + q, 'POST', undefined, f);
                const rm = x.removed ? ' ' + x.removed + ' nicht mehr in der Datei, entfernt.' : '';
                toast(x.kind === 'Incidents' || x.kind === 'Problems' ? x.count + ' ' + KL[x.kind] + ' übernommen, ' + x.changed + ' neu.' + rm + ' Zu sehen unter Bibliothek › Tickets › ' + KL[x.kind] + '.'
                  : x.count + ' Changes übernommen, ' + x.changed + ' mit neuem Status.' + rm + ' Zu sehen unter Bibliothek › Tickets.'); show(); }
              catch (e) { ev.target.disabled = false; fail(e); } } }))));
      } catch (e) { out.replaceChildren(note('Die Datei liess sich nicht lesen: ' + (e && e.message ? e.message : e), 'bad')); }
    };
    file.addEventListener('change', () => { out.replaceChildren(); if (file.files[0]) preview(); });
    from.addEventListener('change', () => { out.replaceChildren(); if (file.files[0]) preview(); });
    const check = h('button', { type: 'button', class: 'btn p', text: 'Datei prüfen und importieren', onclick: () => preview() });
    return h('div', { class: 'card stack' }, h('h2', { text: 'Export aus ' + TN + ' importieren' }),
      h('p', { text: tool.api ? 'Ohne Schlüssel und ohne Zugang. Eine berechtigte Person exportiert Changes, Incidents oder Problems mit dem eigenen Konto und lädt die Datei hier hoch.'
        : 'Eine berechtigte Person exportiert Changes, Incidents oder Problems mit dem eigenen Konto und lädt die Datei hier hoch. Eine direkte Anbindung für ' + tool.name + ' folgt später.' }),
      h('ol', { class: 'stack plain-ol' },
        h('li', { text: tool.exportHelp + ' Alle weiteren Spalten werden mitgespeichert.' }),
        h('li', { text: 'Die Datei hier auswählen. Das Tool erkennt, ob es Changes, Incidents oder Problems sind, und zeigt eine Vorschau. Die Erkennung lässt sich dort ändern.' }),
        h('li', { text: 'Bestehende werden aktualisiert, neue ergänzt. Was aus einer früheren Datei stammt, in der neuen fehlt und an keinem Eintrag hängt, wird entfernt; die Vorschau nennt die Anzahl. Changes aus der direkten Anbindung ändert eine Datei nicht. Das Gate rechnet mit dem Stand der Changes. Datei, Person und jeder geänderte Status stehen im Audit-Trail.' })),
      note('Der Stand der Changes ist nur so aktuell wie der letzte Export. Ist er älter als 24 Stunden, ist das Gate nicht erfüllt, bis ein neuer Export importiert ist.'),
      h('div', { class: 'row' }, file, field('Aus welchem Tool?', from), check), out,
      (st.exportChanges || st.incidents || st.problems) ? h('div', { class: 'stack' }, h('h3', { text: 'Importierte Daten löschen' }),
        h('p', { class: 'muted mt0', text: 'Gespeichert aus Exporten: ' + st.exportChanges + ' Changes, ' + st.incidents + ' Incidents und ' + (st.problems || 0) + ' Problems. Löschen entfernt sie aus Release Master. Einträge in Releases bleiben unverändert, auch die Nummer im Feld Ticket. Ohne importierte Changes ist das Gate «Changes vom CAB genehmigt» inaktiv, bis wieder importiert wird (ausser die direkte Anbindung ist eingerichtet).' }),
        h('div', { class: 'row' }, h('button', { type: 'button', class: 'btn', text: 'Alle importierten Tickets löschen', onclick: async (ev) => {
          if (!await uiConfirm('Importierte Tickets löschen', 'Wirklich ' + st.exportChanges + ' Changes, ' + st.incidents + ' Incidents und ' + (st.problems || 0) + ' Problems aus Exporten löschen? Einträge in Releases bleiben unverändert.', { ok: 'Löschen', danger: true })) return;
          ev.target.disabled = true;
          try { const x = await api('/api/heat/imported', 'DELETE'); toast(x.changes + ' Changes, ' + x.incidents + ' Incidents und ' + x.problems + ' Problems gelöscht.', 'ok'); show(); }
          catch (e) { ev.target.disabled = false; fail(e); } } }))) : null);
  };

  drawTabs(); draw();
  wrap.append(h('div', { class: 'card stack' }, h('h2', { text: 'Ticket-System' }),
    h('p', { text: 'Aus welchem Tool kommen Changes, Incidents und Problems? Release Master liest sie nur lesend und speichert ihren Status. Damit wird das Gate «Changes vom CAB genehmigt» aktiv. Jede Einrichtung und jeder geänderte Status steht im Audit-Trail. Ein Wechsel des Tools ändert gespeicherte Tickets und Einträge nicht.' }),
    picker, nameRow),
    status, keyWarn, tabs, body);
  return wrap;
}

async function authSection() {
  const all = await loadSettings();
  let mode = all['Auth:Mode'].value;
  const M = [['Windows', 'Windows-Anmeldung (Active Directory)', 'Automatisch angemeldet im Firmennetz. Administratoren über eine AD-Gruppe.'],
    ['Oidc', 'Firmenkonto per SSO (Entra ID oder anderer OpenID-Connect-Anbieter)', 'Anmeldung über den Browser, auch ausserhalb der Domäne. Den zweiten Faktor regelt Ihr Anbieter.'],
    ['Local', 'Eigene Benutzer im Tool', 'Benutzername und Passwort. Für Installationen ohne Verzeichnis.']];
  const box = h('div', { class: 'stack' });
  const extra = h('div', { class: 'stack' });
  const group = h('input', { value: all['Auth:AdminGroup'].value, placeholder: 'z. B. FIRMA\\RM-Administratoren' });
  const authority = h('input', { value: all['Auth:Oidc:Authority'].value, placeholder: 'https://login.microsoftonline.com/<Mandant>/v2.0' });
  const client = h('input', { value: all['Auth:Oidc:ClientId'].value });
  const draw = () => {
    box.replaceChildren(...M.map(([k, t, d]) => h('label', { class: 'choice' + (k === mode ? ' on' : '') },
      h('input', { type: 'radio', name: 'auth', value: k, checked: k === mode, onchange: () => { mode = k; draw(); } }), h('span', null, h('strong', { text: t }), h('br'), h('span', { class: 'muted', text: d })))));
    extra.replaceChildren(...(mode === 'Windows' ? [field('AD-Gruppe für Administratoren', group)] : mode === 'Oidc'
      ? [field('Aussteller (Authority)', authority), field('Client-ID', client), h('p', { class: 'muted', text: 'Das Client-Secret legt das Setup in der Konfigurationsdatei ab, nicht in der Datenbank.' })] : []));
  };
  draw();
  const ap = await api('/api/settings/auth-pending');
  const NAMES = { 'Auth:Mode': 'Anmeldeart', 'Auth:AdminGroup': 'AD-Gruppe', 'Auth:Oidc:Authority': 'Aussteller', 'Auth:Oidc:ClientId': 'Client-ID' };
  const authPendingBox = ap.values ? h('div', { class: 'card stack' },
    h('div', { class: 'row' }, pill('Wartet auf Bestätigung', 'warn'), h('span', { text: 'Beantragt von ' + ap.by + ':' })),
    h('ul', { class: 'mt0' }, ...Object.entries(ap.values).map(([k, v]) => h('li', { text: (NAMES[k] || k) + ': ' + (v || '(leer)') }))),
    h('div', { class: 'row' },
      ap.by.toLowerCase() === me.login.toLowerCase() ? h('span', { class: 'muted', text: 'Bestätigen muss eine andere administrierende Person.' })
        : h('button', { type: 'button', class: 'btn s', text: 'Bestätigen', onclick: async () => { try { const r = await api('/api/settings/auth-pending/confirm', 'POST', { values: ap.values });
          toast(r.restartNeeded ? 'Bestätigt. Die neue Anmeldeart gilt nach einem Neustart des Dienstes.' : 'Bestätigt. Gilt nach einem Neustart des Dienstes.', 'warn'); settingsPage(); } catch (e) { fail(e); } } }),
      h('button', { type: 'button', class: 'btn s', text: 'Verwerfen', onclick: async () => { try { await api('/api/settings/auth-pending', 'DELETE'); toast('Verworfen.'); settingsPage(); } catch (e) { fail(e); } } }))) : null;
  const byMail = h('input', { type: 'checkbox', checked: (all['Auth:ResetByMail'] ? all['Auth:ResetByMail'].value : 'aus') === 'an' });
  const resetBox = me.mode === 'Local' ? h('fieldset', { class: 'stack' }, h('legend', { class: 'kicker', text: 'Passwort vergessen (eigene Benutzer)' }),
    h('p', { class: 'muted', text: 'Immer möglich: Antrag auf der Anmeldeseite, eine administrierende Person prüft die Identität und gibt einen Einmal-Code mündlich weiter.' }),
    h('label', { class: 'row' }, byMail, 'Zusätzlich: Link per Mail an die hinterlegte Adresse (30 Minuten gültig)'),
    h('p', { class: 'muted', text: 'Gilt nur für Konten mit Mailadresse und nie für Administratoren und Freigeber. Braucht den Mailversand (Bereich E-Mail) und die Adresse des Tools (Bereich Allgemein). Fehlt etwas davon, geht der Antrag an die Administratoren.' })) : null;
  return h('form', { class: 'card stack', onsubmit: async ev => { ev.preventDefault();
    try { const x = await api('/api/settings', 'PUT', Object.assign({ 'Auth:Mode': mode, 'Auth:AdminGroup': group.value, 'Auth:Oidc:Authority': authority.value, 'Auth:Oidc:ClientId': client.value },
      me.mode === 'Local' ? { 'Auth:ResetByMail': byMail.checked ? 'an' : 'aus' } : {}));
      if (x && x.pending) { toast('Beantragt. Die Änderung an der Anmeldung gilt, sobald eine zweite administrierende Person bestätigt.', 'warn'); settingsPage(); return; }
      toast(mode === me.mode ? 'Gespeichert.' : 'Gespeichert. Die neue Anmeldeart gilt nach einem Neustart des Dienstes. Prüfen Sie vorher, dass Sie sich damit anmelden können.', mode === me.mode ? 'ok' : 'warn'); } catch (e) { fail(e); } } },
    h('h2', { text: 'Anmeldung' }), h('p', { class: 'muted', text: 'Aktiv ist jetzt: ' + M.find(m => m[0] === me.mode)[1] + '.' }),
    authPendingBox,
    h('p', { class: 'muted', text: 'Anmeldeart, AD-Gruppe der Administratoren und SSO-Anbieter entscheiden, wer Administrator wird. Eine Änderung gilt erst, wenn eine zweite administrierende Person sie bestätigt (gibt es nur einen Administrator, gilt sie sofort).' }),
    h('fieldset', { class: 'stack' }, h('legend', { class: 'kicker', text: 'Wie melden sich Benutzer an?' }), box), extra, resetBox,
    h('div', null, h('button', { class: 'btn p', text: 'Speichern' })));
}

async function ruleSection() {
  const r = await api('/api/settings/author-rule');
  let pick = r.value;
  const R = [['Streng', 'Streng (empfohlen)', 'Wer an einem Release oder Eintrag mitgeschrieben hat, darf ihn nicht freigeben, auch nicht als Administrator. Freigeben muss eine zweite Person.'],
    ['Mit Begründung', 'Mit Begründung', 'Ein Mitautor darf ausnahmsweise selbst freigeben, muss aber einen Grund angeben (mindestens 10 Zeichen). Der Grund steht im Audit-Trail und im versiegelten Dokument.'],
    ['Aus', 'Aus', 'Mitautoren dürfen ohne Begründung freigeben. Jede solche Freigabe wird trotzdem im Audit-Trail und im versiegelten Dokument als Ausnahme vermerkt.']];
  const box = h('div', { class: 'stack' });
  const draw = () => box.replaceChildren(...R.map(([k, t, d]) => h('label', { class: 'choice' + (k === pick ? ' on' : '') },
    h('input', { type: 'radio', name: 'rule', value: k, checked: k === pick, onchange: () => { pick = k; draw(); } }), h('span', null, h('strong', { text: t }), h('br'), h('span', { class: 'muted', text: d })))));
  draw();
  const pending = r.pending ? h('div', { class: 'card row' }, pill('Wartet auf Bestätigung', 'warn'),
    h('span', { text: 'Änderung auf «' + r.pending + '», beantragt von ' + r.pendingBy + '.' }),
    r.pendingBy.toLowerCase() === me.login.toLowerCase() ? h('span', { class: 'muted', text: 'Bestätigen muss eine andere administrierende Person.' })
      : h('button', { type: 'button', class: 'btn s', text: 'Bestätigen', onclick: async () => { try { await api('/api/settings/author-rule/confirm', 'POST', { value: r.pending }); toast('Bestätigt. Die Regel gilt ab sofort.'); settingsPage(); } catch (e) { fail(e); } } })) : null;
  return h('form', { class: 'card stack', onsubmit: async ev => { ev.preventDefault();
    try { const x = await api('/api/settings/author-rule', 'PUT', { value: pick });
      toast(x.pending ? 'Beantragt. Die Lockerung gilt, sobald eine zweite administrierende Person bestätigt.' : 'Gespeichert. Die Regel gilt ab sofort.', x.pending ? 'warn' : 'ok'); settingsPage(); } catch (e) { fail(e); } } },
    h('h2', { text: 'Freigabe im Vier-Augen-Prinzip' }),
    h('p', { text: 'Diese Regel legt fest, ob jemand, der an einem Release oder Eintrag mitgeschrieben hat, ihn selbst freigeben darf. Nur Administratoren können sie ändern.' }),
    h('div', { class: 'msg warn' }, h('strong', { text: 'Hinweis für regulierte Kunden: ' }),
      'Für Banken unter FINMA-Aufsicht und für ISO-27001-Betriebe ist das Vier-Augen-Prinzip bei Freigaben meist Pflicht. Lassen Sie die Regel auf «Streng», ausser Ihre Weisungen erlauben Ausnahmen. ',
      'Jede Änderung dieser Regel steht im Audit-Trail. Eine Lockerung wird erst wirksam, wenn eine zweite administrierende Person sie bestätigt (gibt es nur einen Administrator, gilt sie sofort). Eine Verschärfung gilt sofort.'),
    pending,
    h('fieldset', { class: 'stack' }, h('legend', { class: 'kicker', text: 'Darf ein Mitautor freigeben?' }), box),
    h('p', { class: 'muted', text: 'Aktiv ist jetzt: ' + r.value + '.' }),
    h('div', null, h('button', { class: 'btn p', text: 'Speichern' })));
}


/** Arbeitsweise: voller Ablauf oder einfacher Modus. Einschalten des einfachen Modus braucht wie jede Lockerung eine zweite administrierende Person. */
/** Welche Funktionen genutzt werden (aus dem Audit-Trail): Grundlage, um Unbenutztes auszublenden. */
async function usageSection(days) {
  const d = await api('/api/admin/usage?days=' + (days || 90));
  const box = h('div', { class: 'card stack' });
  const pick = h('select', { 'aria-label': 'Zeitraum', onchange: async () => box.replaceWith(await usageSection(Number(pick.value))) },
    ...[[30, 'letzte 30 Tage'], [90, 'letzte 90 Tage'], [365, 'letztes Jahr']].map(([v, t]) => h('option', { value: String(v), text: t, selected: v === d.days })));
  const unused = d.features.filter(f => !f.count);
  box.append(
    h('div', { class: 'row' }, h('h2', { class: 'grow mt0', text: 'Nutzung' }), pick),
    h('p', { class: 'muted mt0', text: 'Gezählt aus dem Audit-Trail: wie oft jede Funktion benutzt wurde und von wie vielen Personen. Was lange niemand braucht, lässt sich ausblenden oder mit dem einfachen Modus (Arbeitsweise) weglassen.' }),
    unused.length ? note(unused.length + (unused.length === 1 ? ' Funktion wurde' : ' Funktionen wurden') + ' im Zeitraum nie genutzt: ' + unused.map(f => f.name).join(', ') + '.', 'info') : null,
    h('div', { class: 'scroll' }, h('table', null,
      h('thead', null, h('tr', null, ...['Funktion', 'Wo', 'Aktionen', 'Personen', 'Zuletzt'].map(t => h('th', { text: t })))),
      h('tbody', null, ...d.features.map(f => h('tr', { class: f.count ? '' : 'muted' },
        h('td', { text: f.name }), h('td', { text: f.where }), h('td', { class: 'tnum', text: String(f.count) }),
        h('td', { class: 'tnum', text: String(f.people) }), h('td', { text: f.lastUsed ? dt(f.lastUsed) : 'nie' })))))));
  return box;
}

async function workflowSection() {
  const w = await api('/api/settings/workflow');
  let pick = w.value;
  const O = [['Voll', 'Voller Ablauf', 'Sammeln, Prüfen, Go/No-Go, Go-Live, Nachbetrachtung. Mit Gates, Vier-Augen-Freigabe, Verteilen und Prüfer-Modus. Für Banken und FINMA-Kunden.'],
    ['Einfach', 'Einfacher Modus', 'Release anlegen, Einträge erfassen, als PDF veröffentlichen. Zwei Phasen: Entwurf und Veröffentlicht. Pflicht sind nur Titel und Beschreibung.']];
  const box = h('div', { class: 'stack' });
  const effect = h('div');
  const draw = () => {
    box.replaceChildren(...O.map(([k, t, d]) => h('label', { class: 'choice' + (k === pick ? ' on' : '') },
      h('input', { type: 'radio', name: 'workflow', value: k, checked: k === pick, onchange: () => { pick = k; draw(); } }), h('span', null, h('strong', { text: t }), h('br'), h('span', { class: 'muted', text: d })))));
    const lines = pick === w.value ? [] : pick === 'Einfach'
      ? [w.running.length ? w.running.length + (w.running.length === 1 ? ' Release ist' : ' Releases sind') + ' mitten in der Prüfung (' + w.running.join(', ') + '). Sie lassen sich danach direkt veröffentlichen.' : 'Kein Release ist gerade in der Prüfung.',
         'Bereits erteilte Freigaben bleiben gespeichert und sind nach dem Zurückschalten wieder da.', 'Versiegelte Fassungen im Archiv ändern sich nicht.']
      : ['Releases, die im einfachen Modus veröffentlicht wurden, bleiben versiegelt und tragen im PDF den Vermerk «einfacher Modus».',
         'Entwürfe starten in der Phase «Sammeln». Ihre Einträge brauchen wieder eine Vier-Augen-Freigabe.', 'Fehlende Angaben wie Risiko oder Rollback zeigt das Cockpit als offene Gates.'];
    effect.replaceChildren(lines.length ? h('div', { class: 'msg warn' }, h('strong', { text: pick === 'Einfach' ? 'Was beim Umschalten passiert' : 'Was beim Zurückschalten passiert' }), h('ul', null, ...lines.map(l => h('li', { text: l })))) : '');
  };
  draw();
  const pending = w.pending ? h('div', { class: 'card row' }, pill('Wartet auf Bestätigung', 'warn'),
    h('span', { text: 'Umschalten auf «' + (w.pending === 'Einfach' ? 'Einfacher Modus' : 'Voller Ablauf') + '», beantragt von ' + w.pendingBy + '.' }),
    w.pendingBy.toLowerCase() === me.login.toLowerCase() ? h('span', { class: 'muted', text: 'Bestätigen muss eine andere administrierende Person.' })
      : h('button', { type: 'button', class: 'btn s', text: 'Bestätigen', onclick: async () => { try { await api('/api/settings/workflow/confirm', 'POST', { value: w.pending }); await reloadMe(); toast('Bestätigt. Die Arbeitsweise gilt ab sofort.'); } catch (e) { fail(e); } } })) : null;
  return h('form', { class: 'card stack', onsubmit: async ev => { ev.preventDefault();
    try { const x = await api('/api/settings/workflow', 'PUT', { value: pick });
      await reloadMe();
      toast(x.pending ? 'Beantragt. Der einfache Modus gilt, sobald eine zweite administrierende Person bestätigt.' : 'Gespeichert. Die Arbeitsweise gilt ab sofort.', x.pending ? 'warn' : 'ok'); } catch (e) { fail(e); } } },
    h('h2', { text: 'Wie arbeitet ihr mit Release Master?' }),
    h('p', { text: 'Gilt für die ganze Installation. Umschalten blendet nur aus, gelöscht wird nichts. Zurückschalten ist jederzeit möglich, jede Änderung steht im Audit-Trail.' }),
    h('div', { class: 'msg warn' }, h('strong', { text: 'Hinweis für regulierte Kunden: ' }),
      'Im einfachen Modus veröffentlicht eine einzelne Person ohne zweite Prüfung. Für Banken unter FINMA-Aufsicht ist das meist nicht zulässig. ',
      'Einschalten wird darum erst wirksam, wenn eine zweite administrierende Person bestätigt (gibt es nur einen Administrator, gilt es sofort). Zurück zum vollen Ablauf gilt sofort.'),
    pending,
    h('fieldset', { class: 'stack' }, h('legend', { class: 'kicker', text: 'Arbeitsweise' }), box), effect,
    h('p', { class: 'muted', text: 'Aktiv ist jetzt: ' + (w.value === 'Einfach' ? 'Einfacher Modus' : 'Voller Ablauf') + '.' }),
    h('div', null, h('button', { class: 'btn p', text: 'Speichern' })));
}
/** Nach dem Umschalten: Rollen und Arbeitsweise neu laden, damit Seitenleiste und Seiten passen. */
async function reloadMe() { me = await api('/api/auth/me'); renderTop('#/einstellungen'); await settingsPage(); }

async function demoSection() {
  const d = await api('/api/demo');
  const word = h('input', { id: 'demo-word', autocomplete: 'off', spellcheck: 'false', style: 'max-width:200px' });
  const confirmBox = h('div');
  const TEXT = {
    start: ['Demo-Modus einschalten?', 'Demo einschalten', [
      'Eine eigene Demo-Datenbank wird angelegt und mit den sieben Beispieldateien gefüllt. Das dauert einige Sekunden.',
      'Alle Benutzer arbeiten danach mit den Beispieldaten und melden sich an wie gewohnt. Sie selbst haben in der Demo alle Rollen.',
      'Ihre echten Daten bleiben unverändert. Aus der Demo gehen keine E-Mails, keine Abfragen im Ticket-System und keine KI-Anfragen hinaus.']],
    stop: ['Demo-Modus beenden und Demo-Daten löschen?', 'Demo beenden', [
      'Die Demo-Datenbank wird gelöscht, mit allem, was in der Demo erfasst wurde.',
      'Alle arbeiten danach wieder mit den echten Daten, genau so, wie sie verlassen wurden.']],
    reset: ['Demo-Daten zurücksetzen?', 'Zurücksetzen', [
      'Die Demo-Datenbank wird neu aus den Beispieldaten aufgebaut. Was in der Demo erfasst wurde, geht verloren.', 'Die echten Daten sind nicht betroffen.']],
  };
  const run = async (kind) => {
    try { await api('/api/demo/' + kind, 'POST', { confirm: word.value }); localStorage.removeItem('rm-release'); location.hash = '#/'; location.reload(); }
    catch (e) { fail(e); }
  };
  const ask = (kind) => {
    const [title, label, lines] = TEXT[kind];
    word.value = '';
    confirmBox.replaceChildren(h('div', { class: 'msg warn stack' }, h('strong', { text: title }), h('ul', null, ...lines.map(l => h('li', { text: l }))),
      h('div', { class: 'row' }, h('label', { for: 'demo-word', text: 'Zur Bestätigung «' + d.word + '» tippen:' }), word,
        h('button', { type: 'button', class: 'btn p', text: label, onclick: () => run(kind) }),
        h('button', { type: 'button', class: 'btn', text: 'Abbrechen', onclick: () => confirmBox.replaceChildren() }))));
    word.focus();
  };
  const second = async () => {
    try { const x = await api('/api/demo/second-stand', 'POST');
      toast('Stand 2 eingespielt: ' + x.count + ' Changes in der Datei, ' + x.changed + ' mit neuem Status, ' + x.removed + ' entfernt. Die Ticket-Bibliothek zeigt den neuen Stand.');
      content().replaceChildren(await demoSection()); } catch (e) { fail(e); }
  };
  const content = () => document.querySelector('.settings > section');
  const since = d.since ? new Date(d.since).toLocaleString('de-CH', { dateStyle: 'short', timeStyle: 'short' }) : '';
  const status = h('div', { class: 'card stack' },
    h('div', { class: 'row' }, h('div', { class: 'grow stack', style: 'gap:4px' },
      h('strong', null, 'Demo-Modus: ', pill(d.active ? 'eingeschaltet' : 'ausgeschaltet', d.active ? 'warn' : '')),
      h('span', { class: 'muted', text: d.active ? 'Eingeschaltet am ' + since + ' von ' + d.by + '. Alle arbeiten gerade mit erfundenen Beispieldaten.' : 'Sie arbeiten mit Ihren echten Daten.' }),
      d.summary ? h('span', { class: 'muted', text: 'In der Demo: ' + d.summary.apps + ' Applikationen, ' + d.summary.customers + ' Kunden mit ' + d.summary.contacts + ' Kontakten, '
        + d.summary.changes + ' Changes, ' + d.summary.incidents + ' Incidents, ' + d.summary.problems + ' Problems, ' + d.summary.releases + ' Releases.' }) : null),
      d.active ? h('button', { type: 'button', class: 'btn', text: 'Demo-Daten zurücksetzen', onclick: () => ask('reset') }) : null,
      h('button', { type: 'button', class: 'btn p', text: d.active ? 'Demo-Modus beenden' : 'Demo-Modus einschalten', onclick: () => ask(d.active ? 'stop' : 'start') })),
    confirmBox);
  const files = h('div', { class: 'card stack' },
    h('h2', { text: 'Was die Demo mitbringt: ' + d.files.length + ' Beispieldateien' }),
    h('p', { class: 'muted', text: 'Alle Dateien laufen durch dieselben Importe wie im Alltag (Applikationen, Kunden, Export aus dem Ticket-System). Es sind dieselben Dateien wie in tools/beispiele/ReleaseMaster-Testdaten.zip.' }),
    h('table', null, h('thead', null, h('tr', null, ...['Datei', 'Inhalt', 'Landet in'].map(t => h('th', { text: t })))),
      h('tbody', null, ...d.files.map((f, i) => h('tr', null, h('td', { text: (i + 1) + ' · ' + f.name }), h('td', { text: f.content }), h('td', { text: f.target }))))),
    d.active && !d.secondStand ? h('div', { class: 'row' }, h('span', { class: 'grow muted', text: 'Stand 2 des Change-Exports zeigt den Nachimport: neue Changes, Statuswechsel, fehlende Changes.' }),
      h('button', { type: 'button', class: 'btn', text: 'Nachimport vorführen', onclick: second })) : null,
    h('div', null, h('a', { href: '/api/demo/testdaten.zip', download: 'ReleaseMaster-Testdaten.zip', text: 'Beispieldateien herunterladen (ZIP)' }),
      h('span', { class: 'muted', text: ' · zum Ausprobieren der Importe von Hand' })));
  const prepared = h('div', { class: 'card stack' }, h('h2', { text: 'Dazu fertig vorbereitet' }),
    h('ul', null, ...['Drei Releases: eines versiegelt mit PDF, eines in Prüfung (mit Lücken und «speziell testen»), ein Entwurf',
      'Je Release Applikationen, Changes, Incidents und Problems aus den Beispieldaten, Empfänger aus der Kundenkartei',
      '«Immer dabei»-Applikationen für zwei Kunden, bestätigte Kurznamen, ein Freeze-Fenster im Kalender',
      'Erfundene Personen als Autorin, Prüfer und Freigeber (' + d.people.map(p => p.display).join(', ') + '). Sie können sich nicht anmelden.',
      'Funktioniert im vollen und im einfachen Modus; die Arbeitsweise lässt sich in der Demo getrennt umschalten'].map(t => h('li', { text: t }))));
  const safe = h('div', { class: 'card stack' }, h('h2', { text: 'So bleiben Ihre echten Daten geschützt' }),
    h('ul', null, ...['Getrennt: Die Demo arbeitet mit einer eigenen Datenbank im Datenverzeichnis (Ordner demo). Aus der Demo wird die echte Datenbank weder gelesen noch geändert.',
      'Eigener Audit-Trail und eigene Siegel: Nichts aus der Demo verändert die echte Prüfwert-Kette, Siegel oder Kundenkartei.',
      'Der Betrieb im Hintergrund läuft auf den echten Daten weiter: Sicherungen, Abgleich mit dem Ticket-System, Vorankündigungen und Updates.',
      'Nach aussen still: keine E-Mails, keine Abfrage im Ticket-System, keine KI-Anfrage. Sicherung, Wiederherstellen und Updates sind in der Demo gesperrt.',
      'Deutlich markiert: oranges Band auf jeder Seite, Wasserzeichen «DEMO» in jedem PDF.',
      'Ein- und Ausschalten steht im Audit-Trail der echten Daten (wer, wann). Nur Administratoren dürfen schalten.'].map(t => h('li', { text: t }))));
  return h('div', { class: 'stack' }, h('div', { class: 'card stack' }, h('h2', { text: 'Release Master mit Beispieldaten ausprobieren' }),
    h('p', { text: 'Für Vorführungen, Schulung und Tests. Gilt für die ganze Installation: Solange der Demo-Modus eingeschaltet ist, sehen alle Benutzer die Beispieldaten.' })),
    status, files, h('div', { class: 'grid2' }, prepared, safe));
}

async function certSection() {
  const c = await api('/api/settings/certificates');
  return h('div', { class: 'card stack' }, h('h2', { text: 'Zertifikate' }),
    c.certificates.length ? h('table', null, h('thead', null, h('tr', null, ...['Verwendung', 'Ausgestellt für', 'Gültig bis', 'Status'].map(t => h('th', { text: t })))),
      h('tbody', null, ...c.certificates.map(x => h('tr', null, h('td', { text: x.use }), h('td', { text: x.subject }), h('td', { text: dateCh(x.notAfter) }),
        h('td', null, x.daysLeft < 0 ? pill('Nicht verfügbar', 'bad') : x.daysLeft <= 30 ? pill('Läuft in ' + x.daysLeft + ' Tagen ab', 'bad') : x.daysLeft <= 120 ? pill('Läuft in ' + x.daysLeft + ' Tagen ab', 'warn') : pill('Gültig', 'ok'))))))
      : h('p', { text: c.note }),
    h('p', { class: 'muted', text: 'Das HTTPS-Zertifikat wählt das Setup aus dem Windows-Zertifikatsspeicher oder als .pfx-Datei. Zum Ersetzen das Setup erneut ausführen. Das Signaturzertifikat des Installers gehört zum Bauprozess, nicht hierher.' }));
}

/** Offene Anträge «Passwort vergessen». Der Einmal-Code erscheint nur einmal, direkt hier, und wird mündlich weitergegeben. */
async function resetRequestsCard() {
  const list = await api('/api/password-resets');
  const card = h('div', { class: 'card stack' });
  const time = iso => iso ? new Date(iso).toLocaleTimeString('de-CH', { hour: '2-digit', minute: '2-digit' }) : '';
  const day = iso => iso ? new Date(iso).toLocaleString('de-CH', { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' }) : '';
  const act = (url, msg) => async () => { try { await api(url, 'POST'); toast(msg); settingsPage(); } catch (e) { fail(e); } };
  const showCode = (r, res) => card.replaceChildren(h('h2', { text: 'Einmal-Code für ' + r.display + ' (' + r.login + ')' }),
    h('div', { class: 'code-big', text: res.code, 'aria-label': 'Einmal-Code ' + res.code.split('').join(' ') }),
    note(res.pending ? 'Der Code gilt erst, wenn eine zweite administrierende Person ihn hier bestätigt hat. Ab dann ' + res.minutes + ' Minuten, einmal.'
      : 'Gilt ' + res.minutes + ' Minuten und nur einmal. Er wird nur jetzt angezeigt.', res.pending ? 'warn' : 'info'),
    h('p', { text: 'Bitte nur mündlich weitergeben (Telefon, persönlich), nie per Mail oder Chat. Die Person gibt ihn auf der Anmeldeseite unter «Ich habe einen Code» ein und setzt selbst ein neues Passwort.' }),
    h('div', null, h('button', { type: 'button', class: 'btn', text: 'Fertig', onclick: () => settingsPage() })));
  const rows = list.map(r => {
    const mine = (r.codeBy || '').toLowerCase() === me.login.toLowerCase();
    const status = r.state === 'offen' ? pill('Wartet auf Identitätsprüfung', 'warn')
      : r.state === 'bestaetigen' ? pill('Code erstellt von ' + r.codeBy + ', wartet auf zweite Person', 'warn')
      : pill(r.kind === 'mail' ? 'Link per Mail, gültig bis ' + time(r.expiresAt) : 'Code aktiv bis ' + time(r.expiresAt), 'ok');
    const buttons = [
      r.state === 'offen' && r.login.toLowerCase() !== me.login.toLowerCase() ? h('button', { type: 'button', class: 'btn s p', text: 'Identität geprüft, Code erstellen', onclick: async () => {
        try { showCode(r, await api('/api/password-resets/' + r.id + '/code', 'POST')); } catch (e) { fail(e); } } }) : null,
      r.state === 'bestaetigen' && !mine && r.login.toLowerCase() !== me.login.toLowerCase() ? h('button', { type: 'button', class: 'btn s p', text: 'Bestätigen', onclick: act('/api/password-resets/' + r.id + '/confirm', 'Bestätigt. Der Code gilt jetzt 30 Minuten.') }) : null,
      h('button', { type: 'button', class: 'btn s', text: r.state === 'offen' ? 'Ablehnen' : 'Zurückziehen', onclick: act('/api/password-resets/' + r.id + '/reject', 'Antrag geschlossen.') })];
    return h('tr', null, h('td', null, h('strong', { text: r.display }), h('div', { class: 'muted', text: r.login + (r.privileged ? ' · Administrator oder Freigeber' : '') })),
      h('td', null, day(r.createdAt), h('div', { class: 'muted', text: r.origin ? 'von ' + r.origin : '' })), h('td', null, status), h('td', null, h('div', { class: 'row' }, ...buttons)));
  });
  card.replaceChildren(h('h2', { text: 'Passwort vergessen' + (list.length ? ' (' + list.length + ' offen)' : '') }),
    list.length ? h('div', { class: 'scroll' }, h('table', null, h('thead', null, h('tr', null, ...['Person', 'Antrag', 'Stand', ''].map(t => h('th', { text: t })))), h('tbody', null, ...rows)))
      : h('p', { class: 'muted', text: 'Keine offenen Anträge. Wer das Passwort vergessen hat, stellt auf der Anmeldeseite einen Antrag; er erscheint dann hier.' }),
    h('p', { class: 'muted', text: 'Vor dem Code immer prüfen, ob es wirklich die Person ist: Rückruf auf die bekannte Nummer oder persönlich. Bei Administratoren und Freigebern gilt der Code erst nach dem OK einer zweiten administrierenden Person.' }));
  return card;
}

async function usersSection() {
  const users = await api('/api/users');
  const roleBoxes = (selected, prefix) => h('div', { class: 'row checks' }, ...ROLES.map(r => h('label', null, h('input', { type: 'checkbox', value: r, checked: selected.includes(r), 'data-g': prefix }), r)));
  const pickRoles = (root) => [...root.querySelectorAll('input[type=checkbox]:checked')].map(i => i.value);
  const rows = users.map(u => {
    const boxes = roleBoxes(u.roles.concat(u.pendingRoles), 'u' + u.id);
    // Mitgeschickt wird der angezeigte Antrag: Hat er sich inzwischen geändert, lehnt der Server ab.
    const confirmUser = async () => { try { await api('/api/users/' + u.id + '/confirm', 'POST', { roles: u.pendingRoles, change: u.pendingChange }); toast('Bestätigt.'); settingsPage(); } catch (e) { fail(e); } };
    const active = h('input', { type: 'checkbox', checked: u.active });
    const mail = h('input', { type: 'email', value: u.email || '', placeholder: 'Mailadresse (freiwillig)', 'aria-label': 'Mailadresse von ' + u.login, style: 'margin-top:6px;min-width:180px' });
    return h('tr', null, h('td', null, h('strong', { text: u.display }), h('div', { class: 'muted', text: u.login }), mail),
      h('td', null, boxes, u.pendingRoles.length ? h('div', { class: 'row' }, pill('Wartet auf Bestätigung: ' + u.pendingRoles.join(', '), 'warn'),
        u.pendingBy.toLowerCase() === me.login.toLowerCase() ? h('span', { class: 'muted', text: 'von Ihnen beantragt' }) : h('button', { type: 'button', class: 'btn s', text: 'Bestätigen', onclick: confirmUser })) : null,
        u.pendingChange ? h('div', { class: 'row' }, pill('Wartet auf Bestätigung: ' + u.pendingChange, 'warn'),
          u.pendingChangeBy.toLowerCase() === me.login.toLowerCase() ? h('span', { class: 'muted', text: 'von Ihnen beantragt' })
            : u.pendingChange === 'Passwort zurücksetzen' && u.login.toLowerCase() === me.login.toLowerCase() ? h('span', { class: 'muted', text: 'bestätigt eine andere administrierende Person' })
            : h('button', { type: 'button', class: 'btn s', text: 'Bestätigen', onclick: confirmUser }),
          h('button', { type: 'button', class: 'btn s', text: 'Verwerfen', onclick: async () => { try { await api('/api/users/' + u.id + '/reject', 'POST'); toast('Verworfen.'); settingsPage(); } catch (e) { fail(e); } } })) : null),
      h('td', null, h('label', { class: 'row' }, active, 'Aktiv')),
      h('td', null, h('div', { class: 'stack' }, h('button', { type: 'button', class: 'btn s', text: 'Speichern', onclick: async () => {
        try { const r = await api('/api/users/' + u.id, 'PUT', { roles: pickRoles(boxes), active: active.checked, email: mail.value }); const waits = r.pending.concat(r.pendingChange ? [r.pendingChange] : []);
          toast(waits.length ? 'Gespeichert. ' + waits.join(', ') + ' wird wirksam, wenn eine zweite administrierende Person bestätigt.' : 'Gespeichert.'); settingsPage(); } catch (e) { fail(e); } } }),
        me.mode === 'Local' ? h('button', { type: 'button', class: 'btn s', text: 'Passwort setzen', onclick: async () => { const pw = await uiAsk('Passwort setzen', 'Neues Passwort für ' + u.login, { type: 'password', min: 12, help: 'Mindestens 12 Zeichen.', ok: 'Passwort setzen' });
          if (pw) try { const r = await api('/api/users/' + u.id + '/password', 'POST', { new: pw });
            toast(r && r.pending ? 'Beantragt. Das neue Passwort gilt, wenn eine zweite administrierende Person bestätigt.' : 'Passwort gesetzt. Alle Sitzungen dieser Person sind beendet.'); settingsPage(); } catch (e) { fail(e); } } }) : null)));
  });
  const login = h('input', { required: true }), display = h('input'), pw = h('input', { type: 'password', autocomplete: 'new-password' });
  const email = h('input', { type: 'email', autocomplete: 'off' });
  const newRoles = roleBoxes(['Leser'], 'neu');
  return h('div', { class: 'stack' },
    me.mode === 'Local' ? await resetRequestsCard() : null,
    h('div', { class: 'card stack' }, h('h2', { text: 'Benutzer' }),
      h('div', { class: 'scroll' }, h('table', null, h('thead', null, h('tr', null, ...['Name', 'Rollen', 'Status', ''].map(t => h('th', { text: t })))), h('tbody', null, ...rows))),
      h('p', { class: 'muted', text: 'Freigeber und Administrator werden erst wirksam, wenn eine zweite administrierende Person bestätigt. Dasselbe gilt, wenn eine andere administrierende Person gesperrt wird, die Rolle verliert oder ein neues Passwort bekommt. Wer an einem Release mitgeschrieben hat, kann es nicht freigeben, auch nicht als Administrator.' })),
    h('form', { class: 'card stack', onsubmit: async ev => { ev.preventDefault();
      try { await api('/api/users', 'POST', { login: login.value, display: display.value, password: pw.value, roles: pickRoles(newRoles), email: email.value }); toast('Benutzer angelegt.'); settingsPage(); } catch (e) { fail(e); } } },
      h('h2', { text: 'Benutzer hinzufügen' }), h('div', { class: 'grid2' }, field('Benutzername', login), field('Name', display),
        me.mode === 'Local' ? field('Startpasswort (mindestens 12 Zeichen)', pw) : null, field('Mailadresse (freiwillig)', email)), newRoles,
      me.mode !== 'Local' ? h('p', { class: 'muted', text: 'Bei Windows- oder SSO-Anmeldung entspricht der Benutzername dem Konto. Wer sich zum ersten Mal anmeldet, wird automatisch als Leser angelegt.' }) : null,
      h('div', null, h('button', { class: 'btn p', text: 'Anlegen' }))),
    h('div', { class: 'card' }, h('h2', { text: 'Was jede Rolle darf' }), h('div', { class: 'scroll' }, h('table', null,
      h('thead', null, h('tr', null, h('th', { text: 'Recht' }), ...ROLES.map(r => h('th', { text: r })))),
      h('tbody', null, ...[['Releases und Einträge ansehen, kommentieren', 1, 1, 1, 1, 1], ['Releases und Einträge erfassen und ändern', 0, 1, 0, 0, 0],
        ['Einträge auf dem Board freigeben', 0, 0, 1, 1, 0], ['Release freigeben und versiegeln', 0, 0, 0, 1, 0], ['Einstellungen und Benutzer verwalten', 0, 0, 0, 0, 1]]
        .map(([t, ...v]) => h('tr', null, h('td', { text: t }), ...v.map(x => h('td', { text: x ? 'Ja' : 'Nein' })))))))));
}

// ---------- Anleitung ----------
// ---------- Assistent: Tipps als Popup und KI-Hilfen ----------
// Tipps erkennt der Server nach festen Regeln, ohne Sprachmodell. Eine KI-Hilfe läuft erst auf Klick und liefert nur
// Vorschläge. Ruhe-Regeln: immer nur ein Popup, höchstens drei pro Stunde (Wichtiges ausgenommen), nie während man tippt.
// Muss zu AiHelp.All in Domain/AiHelp.cs passen.
const AI_HELPERS = [['text', 'Fach- und Management-Text formulieren'], ['check', 'Kundentext prüfen (Fachjargon, interne Namen)'],
  ['fields', 'Kategorie und Auswirkung vorschlagen'], ['heat', 'Passende Changes zu einem Release finden'], ['summary', 'Zusammenfassung für die Geschäftsleitung'],
  ['names', 'Kurznamen für Tickets vorschlagen'], ['notes', 'Release Notes für drei Leser und fehlende Fachtexte entwerfen'],
  ['ask', '«Fragen Sie das Release» (Fragen mit Quellen, Aktionen als Vorschlag)']];
const TIP_LIMIT = 3, TIP_QUIET_MS = 4000, TIP_SNOOZE_MS = 4 * 3600000, TIP_HIDE_MS = 20000, TIP_REFRESH_MS = 60000;
let tipData = null, tipLoadedAt = 0, tipShowing = null, tipTimer = null, lastTyping = 0;
document.addEventListener('input', () => { lastTyping = Date.now(); }, true);
document.addEventListener('keydown', () => { lastTyping = Date.now(); }, true);

const tipStore = (k, d) => { try { return JSON.parse(localStorage.getItem(k)) || d; } catch { return d; } };
const tipSave = (k, v) => { try { localStorage.setItem(k, JSON.stringify(v)); } catch { /* voll oder gesperrt */ } };
const helperOn = (name) => !!assistantInfo && assistantOn && (assistantInfo.helpers || []).includes(name);
async function ensureAssistant() {
  if (assistantOn === null || !assistantInfo) { try { assistantInfo = await api('/api/assistant'); assistantOn = assistantInfo.configured; } catch { assistantInfo = null; assistantOn = false; } }
  return assistantOn;
}

function tipStack() {
  let s = document.getElementById('tipstack');
  if (!s) { s = h('div', { id: 'tipstack', class: 'tipstack noprint', 'aria-live': 'polite' }); document.body.append(s); }
  return s;
}

async function loadTips(force) {
  if (!me || !canWork()) { tipData = null; return null; }
  if (!force && tipData && Date.now() - tipLoadedAt < TIP_REFRESH_MS) return tipData;
  try { tipData = await api('/api/tips'); tipLoadedAt = Date.now(); } catch { tipData = null; }
  drawBell();
  return tipData;
}

// Im Cockpit eines Release steht schon in «Zu tun», was diese Tipps sagen: dort weder Popup noch Zahl an der Glocke.
const COCKPIT_TIP_KINDS = ['fehlt', 'pruefung', 'lehre', 'fachtext', 'hypercare', 'immer', 'freeze', 'incident'];
function tipsShown() {
  if (!tipData) return [];
  const m = location.hash.match(/^#\/release\/(\d+)$/);
  return m ? tipData.tips.filter(t => !(t.releaseId === Number(m[1]) && COCKPIT_TIP_KINDS.includes(t.kind))) : tipData.tips;
}

/** Nach jedem Seitenwechsel: Tipps holen und, wenn es passt, einen zeigen. */
function tipsAfterRoute() {
  clearTimeout(tipTimer);
  drawBell();
  tipTimer = setTimeout(async () => { await loadTips(); maybeShowTip(); }, 2500);
}

function maybeShowTip() {
  clearTimeout(tipTimer);
  if (!tipData || tipShowing || document.hidden || tipData.mode === 'aus') return;
  if (Date.now() - lastTyping < TIP_QUIET_MS || document.querySelector('aside.panel, dialog[open]')) { tipTimer = setTimeout(maybeShowTip, TIP_QUIET_MS); return; }
  const snooze = tipStore('rm-tip-snooze', {}), now = Date.now();
  const seen = new Set(JSON.parse(sessionStorage.getItem('rm-tip-seen') || '[]'));
  const times = tipStore('rm-tip-times', []).filter(t => now - t < 3600000);
  const open = tipsShown().filter(t => !(snooze[t.id] > now) && !seen.has(t.id) && (tipData.mode !== 'wichtig' || t.important));
  const tip = open.find(t => t.important) || (times.length < TIP_LIMIT ? open[0] : null);
  if (!tip) return;
  if (!tip.important) tipSave('rm-tip-times', times.concat([now]));
  seen.add(tip.id); sessionStorage.setItem('rm-tip-seen', JSON.stringify([...seen]));
  showTip(tip);
}

const tipTag = (t) => t.ai ? h('span', { class: 'tiptag ai', text: 'Mit KI' }) : h('span', { class: 'tiptag rule', text: 'Regel' });
function closeTip() { if (tipShowing) { tipShowing.remove(); tipShowing = null; } }

/** Ein Tipp als Popup unten rechts. Wichtiges bleibt stehen, der Rest geht nach einer Weile ins Tipp-Center. */
function showTip(t) {
  closeTip();
  const later = () => { const s = tipStore('rm-tip-snooze', {}); s[t.id] = Date.now() + TIP_SNOOZE_MS; tipSave('rm-tip-snooze', s); closeTip(); };
  const never = async () => { closeTip();
    try { await api('/api/tips/prefs', 'PUT', { mute: t.kind }); await loadTips(true);
      doneToast('Diese Art Tipp wird nicht mehr gezeigt. Unter «Mein Konto» lässt sie sich wieder einschalten.', async () => { await api('/api/tips/prefs', 'PUT', { unmute: t.kind }); await loadTips(true); }); }
    catch (e) { fail(e); } };
  const reqBox = h('div');
  const box = h('div', { class: 'tippop' + (t.ai ? ' ai' : '') + (t.important ? ' important' : ''), role: t.important ? 'alertdialog' : 'dialog', 'aria-label': 'Tipp vom Assistenten', 'aria-describedby': 'tipbody' },
    h('div', { class: 'row' }, tipTag(t), h('span', { class: 'tipwhere grow', text: t.where }),
      h('button', { type: 'button', class: 'tipx', 'aria-label': 'Schliessen', onclick: later }, svg(['M18 6 6 18', 'M6 6l12 12']))),
    h('strong', { class: 'tiptitle', text: t.title }),
    h('p', { id: 'tipbody', class: 'tipbody', text: t.body }),
    t.ai ? h('p', { class: 'tipsend' }, 'Erst nach Ihrem Klick geht etwas an ' + (assistantInfo && assistantInfo.local ? 'das Sprachmodell im eigenen Netz' : PROVIDER_NAMES[assistantInfo && assistantInfo.provider] || 'den Anbieter') + ', Personen maskiert. ',
      h('a', { href: '#', onclick: ev => { ev.preventDefault(); showRequest(t.ai === 'heat' ? '/api/assist/heat' : '/api/assist/summary', { releaseId: t.releaseId }, reqBox); } }, 'Anzeigen, was gesendet wird')) : null,
    reqBox,
    h('div', { class: 'row wrap' },
      h('button', { type: 'button', class: 'btn s p', text: t.action, onclick: () => { closeTip(); runTip(t); } }),
      h('button', { type: 'button', class: 'btn s', text: 'Später', onclick: later }),
      h('button', { type: 'button', class: 'btn s ghost', text: 'Nicht mehr zeigen', onclick: never })));
  tipShowing = box;
  tipStack().append(box);
  if (!t.important) setTimeout(() => { if (tipShowing === box && !box.matches(':hover, :focus-within')) closeTip(); }, TIP_HIDE_MS);
}

/** Was «Übernehmen» tut: eine Korrektur über die gewohnte Schnittstelle (mit Rückgängig), eine KI-Hilfe oder hinführen. */
async function runTip(t) {
  if (t.fix) {
    try {
      await api(t.fix.do.url, t.fix.do.method, t.fix.do.body);
      await loadTips(true);
      doneToast(t.fix.done, t.fix.undo ? async () => { await api(t.fix.undo.url, t.fix.undo.method, t.fix.undo.body); await loadTips(true); route(); } : null);
      route();
    } catch (e) { fail(e); }
    return;
  }
  if (t.ai === 'summary') return summaryDialog(t.releaseId);
  if (t.ai === 'heat') return heatAssistDialog(t.releaseId);
  if (location.hash === t.href) route(); else location.hash = t.href;
}

/** Kurze Bestätigung mit «Rückgängig», 8 Sekunden sichtbar. */
function doneToast(text, undo) {
  const box = h('div', { class: 'tipdone', role: 'status' }, svg(['M20 6 9 17l-5-5']), h('span', { class: 'grow', text }),
    undo ? h('button', { type: 'button', class: 'btn s', text: 'Rückgängig', onclick: async () => { box.remove(); try { await undo(); toast('Rückgängig gemacht.'); } catch (e) { fail(e); } } }) : null);
  tipStack().prepend(box);
  setTimeout(() => box.remove(), 8000);
}

// Glocke mit Zahl offener Tipps in der Seitenleiste, öffnet das Tipp-Center.
const bellEl = h('button', { type: 'button', class: 'bell', 'aria-label': 'Tipp-Center öffnen', onclick: () => toggleCenter() });
function drawBell() {
  const n = tipsShown().length;
  bellEl.replaceChildren(svg(['M6 8a6 6 0 0 1 12 0c0 7 3 9 3 9H3s3-2 3-9', 'M10.3 21a1.94 1.94 0 0 0 3.4 0']), h('span', { text: 'Tipps' }),
    n ? h('span', { class: 'bellnum', text: String(n) }) : null);
  bellEl.setAttribute('aria-label', 'Tipp-Center öffnen, ' + n + (n === 1 ? ' Tipp' : ' Tipps'));
}
function toggleCenter(force) {
  let c = document.getElementById('tipcenter');
  if (c && !force) { c.remove(); bellEl.setAttribute('aria-expanded', 'false'); return; }
  if (c) c.remove();
  const list = tipsShown();
  c = h('div', { id: 'tipcenter', class: 'tipcenter noprint', role: 'dialog', 'aria-label': 'Tipp-Center' },
    h('div', { class: 'row' }, h('strong', { class: 'grow', text: 'Tipp-Center' }), h('a', { href: '#/konto', onclick: () => toggleCenter(), text: 'Einstellungen' }),
      h('button', { type: 'button', class: 'tipx', 'aria-label': 'Schliessen', onclick: () => toggleCenter() }, svg(['M18 6 6 18', 'M6 6l12 12']))),
    list.length ? h('div', { class: 'stack tight' }, ...list.map(t => h('button', { type: 'button', class: 'tipitem', onclick: () => { toggleCenter(); showTip(t); } },
      tipTag(t), h('span', { class: 'grow' }, h('strong', { text: t.title }), h('span', { class: 'muted', text: t.where })), t.important ? pill('wichtig', 'warn') : null)))
      : h('p', { class: 'muted', text: 'Gerade keine Tipps. Der Assistent meldet sich, wenn ihm etwas auffällt.' }));
  document.body.append(c);
  bellEl.setAttribute('aria-expanded', 'true');
  const first = c.querySelector('.tipitem, a'); if (first) first.focus();
  c.addEventListener('keydown', ev => { if (ev.key === 'Escape') { toggleCenter(); bellEl.focus(); } });
}

// ---------- Eigene Rückfragen statt prompt() und confirm() des Browsers ----------
// Browser-Popups zeigen Passwörter im Klartext, kennen kein Datumsfeld, prüfen keine Mindestlänge und werden in
// manchen eingebetteten Browsern unterdrückt. Beide Helfer geben ein Promise zurück: Text bzw. true, oder null/false.
function uiDialog(title, body, okText, danger, ready, setup) {
  return new Promise(resolve => {
    let result = null;
    const ok = h('button', { type: 'submit', class: 'btn ' + (danger ? 'danger' : 'p'), text: okText || 'OK' });
    const form = h('form', { method: 'dialog', class: 'stack' }, ...body,
      h('div', { class: 'row wrap' }, h('span', { class: 'grow' }),
        h('button', { type: 'button', class: 'btn', text: 'Abbrechen', onclick: () => d.close() }), ok));
    const d = h('dialog', { class: 'assistdlg uidlg', 'aria-label': title }, h('h2', { text: title }), form);
    form.addEventListener('submit', ev => { if (ok.disabled) { ev.preventDefault(); return; } result = ready ? ready() : true; });
    d.addEventListener('close', () => { d.remove(); resolve(result); });
    document.body.append(d); d.showModal();
    if (setup) setup(ok);
    const first = d.querySelector('input, textarea'); (first || ok).focus();
    if (first && first.select && first.type !== 'date') first.select();
  });
}
/** Fragt einen Text ab. type: text, password, date. min: Mindestlänge (ohne Leerzeichen am Rand), match: genau dieser Wert. */
function uiAsk(title, label, opts) {
  const o = opts || {};
  const input = h(o.multiline ? 'textarea' : 'input', { type: o.multiline ? undefined : (o.type || 'text'), value: o.value || '', rows: o.multiline ? 3 : undefined,
    autocomplete: o.type === 'password' ? 'new-password' : 'off', placeholder: o.placeholder, maxlength: o.max || undefined, min: o.type === 'date' ? o.minDate : undefined });
  const hint = h('span', { class: 'help', 'aria-live': 'polite' });
  const check = () => {
    const v = o.type === 'password' ? input.value : input.value.trim();
    const short = o.min ? Math.max(0, o.min - v.length) : 0;
    const okay = (o.optional || v.length > 0) && short === 0 && (o.match === undefined || v === o.match);
    hint.textContent = short && v.length ? 'Noch ' + short + ' Zeichen' : o.match !== undefined && v && v !== o.match ? 'Stimmt noch nicht überein.' : (o.help || '');
    return okay;
  };
  return uiDialog(title, [o.text ? h('p', { class: 'mt0', text: o.text }) : null, h('label', { class: 'f' }, label, input), hint],
    o.ok, o.danger, () => o.type === 'password' ? input.value : input.value.trim(),
    ok => { const sync = () => { ok.disabled = !check(); }; input.addEventListener('input', sync); sync(); });
}
/** Ja/Nein-Rückfrage. Gibt true nur bei «OK» zurück. */
async function uiConfirm(title, text, opts) {
  const o = opts || {};
  return (await uiDialog(title, String(text).split('\n\n').map(t => h('p', { class: 'mt0 prewrap', text: t })), o.ok || 'OK', o.danger)) === true;
}

// ---------- Dialoge der KI-Hilfen ----------
function assistDialog(title, ...kids) {
  const d = h('dialog', { class: 'assistdlg', 'aria-label': title },
    h('div', { class: 'row' }, h('h2', { class: 'grow', text: title }), h('button', { type: 'button', class: 'tipx', 'aria-label': 'Schliessen', onclick: () => d.close() }, svg(['M18 6 6 18', 'M6 6l12 12']))), ...kids);
  d.addEventListener('close', () => d.remove());
  document.body.append(d); d.showModal();
  return d;
}
const sentLine = (what) => h('p', { class: 'muted', text: (assistantInfo && assistantInfo.local ? 'Geht an das Sprachmodell im eigenen Netz: ' : 'Geht mit Ihrem Firmenkonto an ' + (PROVIDER_NAMES[assistantInfo && assistantInfo.provider] || 'den Anbieter') + ': ') + what + ' Personen, E-Mail-Adressen und Telefonnummern sind maskiert. Im Audit steht nur, dass Sie die Hilfe genutzt haben.' });

async function summaryDialog(rid) {
  await ensureAssistant();
  const out = h('div', { class: 'stack' }), req = h('div');
  const get = async (btn) => {
    btn.disabled = true; out.replaceChildren(note('Der Assistent schreibt …', 'info'));
    try {
      const r = await api('/api/assist/summary', 'POST', { releaseId: rid });
      const ta = h('textarea', { rows: '5', value: r.text, 'aria-label': 'Vorschlag für die Zusammenfassung' });
      out.replaceChildren(h('span', { class: 'pill ai', text: 'Vorschlag, bitte prüfen' }), ta,
        h('div', { class: 'row' }, h('button', { type: 'button', class: 'btn p', text: 'Kopieren', onclick: () => navigator.clipboard && navigator.clipboard.writeText(ta.value).then(() => toast('Kopiert. Zum Beispiel ins Deckblatt oder die Mail an die Geschäftsleitung einfügen.')) }),
          h('button', { type: 'button', class: 'btn', text: 'Neu vorschlagen', onclick: ev => get(ev.target) })),
        h('p', { class: 'muted', text: 'Nichts wird gespeichert. Sie entscheiden, wo Sie den Text verwenden.' }));
    } catch (e) { out.replaceChildren(note(e.message, 'bad')); }
    btn.disabled = false;
  };
  const btn = h('button', { type: 'button', class: 'btn p', text: 'Vorschlag holen', onclick: ev => get(ev.target) });
  assistDialog('Zusammenfassung für die Geschäftsleitung', sentLine('Titel, Kategorie und Fachtext (sonst Beschreibung) der Einträge.'),
    h('div', { class: 'row' }, btn, h('a', { href: '#', onclick: ev => { ev.preventDefault(); showRequest('/api/assist/summary', { releaseId: rid }, req); } }, 'Anzeigen, was gesendet wird')), req, out);
}

async function heatAssistDialog(rid) {
  await ensureAssistant();
  const out = h('div', { class: 'stack' }), req = h('div');
  const get = async (btn) => {
    btn.disabled = true; out.replaceChildren(note('Der Assistent sucht passende Changes …', 'info'));
    try {
      const r = await api('/api/assist/heat', 'POST', { releaseId: rid });
      if (r.nothing) { out.replaceChildren(note('Alle Changes sind schon einem Release zugeordnet.', 'ok')); btn.disabled = false; return; }
      if (!r.hints.length) { out.replaceChildren(note('Der Assistent hat keinen Change gefunden, der klar zu diesem Release passt.', 'info')); btn.disabled = false; return; }
      const boxes = r.hints.map(x => ({ x, cb: h('input', { type: 'checkbox', checked: true, 'aria-label': 'Change ' + x.number + ' anhängen' }) }));
      out.replaceChildren(h('span', { class: 'pill ai', text: 'Vorschlag, bitte prüfen' }),
        ...boxes.map(({ x, cb }) => h('label', { class: 'checkline' }, cb, h('span', null, h('strong', { text: x.number + ' · ' + x.subject }), h('br'), h('span', { class: 'muted', text: x.reason })))),
        h('div', null, h('button', { type: 'button', class: 'btn p', text: 'Ausgewählte als Einträge anhängen', onclick: async () => {
          const numbers = boxes.filter(b => b.cb.checked).map(b => b.x.number);
          if (!numbers.length) return;
          try {
            const res = await api('/api/heat/changes/entries', 'POST', { releaseId: rid, numbers });
            d.close(); await loadTips(true);
            doneToast(res.created.length + (res.created.length === 1 ? ' Eintrag' : ' Einträge') + ' als Entwurf angelegt.',
              res.created.length ? async () => { for (const id of res.created) await api('/api/entries/' + id, 'DELETE'); await loadTips(true); route(); } : null);
            route();
          } catch (e) { fail(e); } } })));
    } catch (e) { out.replaceChildren(note(e.message, 'bad')); }
    btn.disabled = false;
  };
  const btn = h('button', { type: 'button', class: 'btn p', text: 'Vorschlag holen', onclick: ev => get(ev.target) });
  const d = assistDialog('Passende Changes finden', sentLine('Nummer, Titel und Kurzbeschreibung von höchstens 40 Changes ohne Release, dazu die Applikationen des Releases.'),
    h('div', { class: 'row' }, btn, h('a', { href: '#', onclick: ev => { ev.preventDefault(); showRequest('/api/assist/heat', { releaseId: rid }, req); } }, 'Anzeigen, was gesendet wird')), req, out);
}

/** Kurznamen für Tickets mit KI: Vorschläge holen, prüfen, angehakte übernehmen. Gespeichert wird erst mit «Übernehmen». */
async function namesDialog(kind, rows) {
  await ensureAssistant();
  const numbers = rows.slice(0, 40).map(c => c.number);
  const out = h('div', { class: 'stack' }), req = h('div');
  const get = async (btn) => {
    btn.disabled = true; out.replaceChildren(note('Der Assistent schlägt Kurznamen vor …', 'info'));
    try {
      const r = await api('/api/assist/heat-names', 'POST', { kind, numbers });
      if (!r.hints.length) { out.replaceChildren(note('Der Assistent hat keinen brauchbaren Vorschlag geliefert.', 'info')); btn.disabled = false; return; }
      const byNo = Object.fromEntries(rows.map(c => [c.number, c]));
      const boxes = r.hints.map(x => ({ x, cb: h('input', { type: 'checkbox', checked: true, 'aria-label': 'Kurzname für ' + x.number + ' übernehmen' }),
        inp: h('input', { value: x.title, maxlength: '120', 'aria-label': 'Kurzname für ' + x.number }) }));
      out.replaceChildren(h('span', { class: 'pill ai', text: 'Vorschlag, bitte prüfen' }),
        ...boxes.map(({ x, cb, inp }) => h('div', { class: 'checkline namehint' }, cb, h('div', { class: 'grow stack tight' },
          h('span', { class: 'muted mono', text: HEAT_LABEL[kind] + ' ' + x.number + ' · ' + ((byNo[x.number] || {}).original || '') }), inp))),
        h('div', null, h('button', { type: 'button', class: 'btn p', text: 'Angehakte übernehmen', onclick: async (ev) => {
          ev.target.disabled = true;
          let n = 0, moved = 0;
          try {
            for (const b of boxes.filter(b => b.cb.checked && b.inp.value.trim())) {
              const res = await api('/api/heat/' + kind + '/' + encodeURIComponent(b.x.number) + '/short', 'PUT', { title: b.inp.value.trim() }); n++; moved += res.updated;
            }
            d.close(); toast(n + (n === 1 ? ' Kurzname' : ' Kurznamen') + ' übernommen' + (moved ? ', ' + moved + (moved === 1 ? ' Eintrag' : ' Einträge') + ' umbenannt.' : '.'), 'ok'); route();
          } catch (e) { ev.target.disabled = false; fail(e); } } })));
    } catch (e) { out.replaceChildren(note(e.message, 'bad')); }
    btn.disabled = false;
  };
  const btn = h('button', { type: 'button', class: 'btn p', text: 'Vorschläge holen', onclick: ev => get(ev.target) });
  const d = assistDialog('Kurznamen vorschlagen', sentLine('Nummer und Original-Titel von ' + numbers.length + (numbers.length === 1 ? ' Ticket.' : ' Tickets.')),
    h('div', { class: 'row' }, btn, h('a', { href: '#', onclick: ev => { ev.preventDefault(); showRequest('/api/assist/heat-names', { kind, numbers }, req); } }, 'Anzeigen, was gesendet wird')), req, out);
}

/** Text prüfen im Eintrag: Regeln sofort (ohne KI), auf Wunsch auch der Assistent. */
function textCheck(input) {
  const out = h('div', { class: 'stack tight' });
  const draw = (issues, withAi) => out.replaceChildren(issues.length
    ? h('ul', { class: 'issues' }, ...issues.map(i => h('li', null, h('span', { class: 'tiptag ' + (i.source === 'KI' ? 'ai' : 'rule'), text: i.source }), ' ',
      h('strong', { text: '«' + i.text + '»' }), ' ' + i.reason + (i.suggestion ? '. Vorschlag: ' + i.suggestion : ''))))
    : note(withAi ? 'Nichts gefunden, auch der Assistent nicht.' : 'Die Regeln haben nichts gefunden.', 'ok'),
    !withAi && helperOn('check') ? h('div', { class: 'row' }, h('button', { type: 'button', class: 'btn s', text: 'Auch mit KI prüfen (Fachjargon)', onclick: () => run(true) }),
      h('span', { class: 'help', text: 'Nur dieser Text geht an den Assistenten, Personen maskiert.' })) : null);
  const run = async (ai) => {
    if (!input.value.trim()) { out.replaceChildren(note('Das Feld ist noch leer. Geprüft wird der Text, der hier steht.', 'info')); return; }
    out.replaceChildren(note(ai ? 'Der Assistent prüft …' : 'Prüfe …', 'info'));
    try { draw((await api('/api/assist/check', 'POST', { text: input.value, ai })).issues, ai); } catch (e) { out.replaceChildren(note(e.message, 'bad')); }
  };
  return h('div', { class: 'stack tight' }, h('div', null, h('button', { type: 'button', class: 'btn s', text: 'Text prüfen', onclick: () => run(false) })), out);
}

/** Kategorie, Auswirkung und Unterbruch vorschlagen. «Übernehmen» füllt nur das Formular, gespeichert wird wie immer. */
function fieldsAssist(inp, eid) {
  const out = h('div');
  const run = async (btn) => {
    btn.disabled = true; out.replaceChildren(note('Der Assistent schlägt vor …', 'info'));
    try {
      const r = await api('/api/assist/fields', 'POST', { entryId: eid, title: inp.title.value, description: inp.description.value, tech: inp.textTech.value });
      const hnt = r.hint;
      if (!hnt) { out.replaceChildren(note('Kein sicherer Vorschlag. Bitte selbst wählen.', 'info')); btn.disabled = false; return; }
      const parts = [['Art', hnt.category], ['Auswirkung', hnt.impactLevel], ['Unterbrechung', hnt.downtime]].filter(([, v]) => v);
      out.replaceChildren(h('div', { class: 'aihint' }, h('span', { class: 'tiptag ai', text: 'Mit KI' }),
        h('span', { class: 'grow' }, parts.map(([k, v]) => k + ': ' + v).join(' · ') + (hnt.reason ? '. ' + hnt.reason : '')),
        h('button', { type: 'button', class: 'btn s p', text: 'Übernehmen', onclick: () => {
          const set = (sel, v) => { if (v) { sel.value = v; sel.dispatchEvent(new Event('input', { bubbles: true })); } };
          set(inp.category, hnt.category); set(inp.impactLevel, hnt.impactLevel); set(inp.downtime, hnt.downtime);
          out.replaceChildren(note('Übernommen. Bitte prüfen und speichern.', 'ok')); } })));
    } catch (e) { out.replaceChildren(note(e.message, 'bad')); }
    btn.disabled = false;
  };
  return h('div', { class: 'stack tight' }, h('div', { class: 'row' }, h('button', { type: 'button', class: 'btn s', text: '✦ Art und Auswirkung vorschlagen', onclick: ev => run(ev.target) }),
    h('span', { class: 'help', text: 'Nur Titel, Beschreibung und technische Details gehen an den Assistenten, Personen maskiert.' })), out);
}

/** Release Notes für drei Leser: Kunde und Fachbereich, IT und Betrieb, Geschäftsleitung. Mit Selbstprüfung nach Regeln. */
function notesDialog(rid, start) {
  const AUD = [['kunde', 'Kunde und Fachbereich'], ['it', 'IT und Betrieb'], ['gl', 'Geschäftsleitung']];
  const out = h('div', { class: 'stack' }), req = h('div'), tabs = h('div', { class: 'row wrap', role: 'tablist' });
  let cur = start || 'kunde';
  const cache = {};
  const show = (aud) => {
    cur = aud;
    tabs.replaceChildren(...AUD.map(([k, t]) => h('button', { type: 'button', role: 'tab', 'aria-selected': String(k === cur), class: 'btn s' + (k === cur ? ' p' : ''), text: t, onclick: () => show(k) })));
    req.replaceChildren();
    const d = cache[aud];
    if (!d) { out.replaceChildren(h('div', { class: 'row' }, h('button', { type: 'button', class: 'btn ai', text: 'Entwurf schreiben', onclick: ev => get(ev.currentTarget) }),
      h('a', { href: '#', onclick: ev => { ev.preventDefault(); showRequest('/api/assist/notes', { releaseId: rid, audience: cur }, req); } }, 'Anzeigen, was gesendet wird'))); return; }
    const text = d.head + '\n\n' + d.points.map(p => '• ' + p).join('\n');
    out.replaceChildren(h('span', { class: 'pill ai', text: 'Entwurf, bitte prüfen' }),
      h('div', { class: 'notesdraft' }, h('h3', { text: d.head }), h('ul', null, ...d.points.map(p => h('li', { text: p })))),
      h('ul', { class: 'checks' }, ...d.checks.map(x => h('li', { class: x.ok ? 'ok' : 'open', text: (x.ok ? '✓ ' : '! ') + x.text }))),
      h('div', { class: 'row' }, h('button', { type: 'button', class: 'btn p', text: 'Kopieren', onclick: () => navigator.clipboard && navigator.clipboard.writeText(text).then(() => toast('Kopiert, z. B. für die Mail an die Bank oder das Deckblatt.')) }),
        h('button', { type: 'button', class: 'btn', text: 'Neu formulieren', onclick: ev => { delete cache[cur]; get(ev.currentTarget); } })));
  };
  const get = async (btn) => {
    if (btn) btn.disabled = true;
    const aud = cur;
    out.replaceChildren(note('Der Assistent schreibt …', 'info'));
    try { cache[aud] = await api('/api/assist/notes', 'POST', { releaseId: rid, audience: aud }); if (cur === aud) show(aud); }
    catch (e) { out.replaceChildren(note(e.message, 'bad')); }
  };
  assistDialog('Release Notes entwerfen', sentLine('Titel, Art, Auswirkung und Unterbruch aller Einträge, dazu je nach Leser Fachtext, technische Details oder Management-Text.'), tabs, req, out);
  show(cur);
}

/** Fehlende Fach- und Management-Texte aller Einträge auf einmal entwerfen, prüfen, angehakte übernehmen. */
async function textsDialog(rid) {
  await ensureAssistant();
  const out = h('div', { class: 'stack' }), req = h('div');
  const get = async (btn) => {
    btn.disabled = true; out.replaceChildren(note('Der Assistent schreibt die Texte …', 'info'));
    try {
      const r = await api('/api/assist/texts', 'POST', { releaseId: rid });
      if (r.nothing) { out.replaceChildren(note('Alle Einträge haben ihre Texte.', 'ok')); return; }
      if (!r.drafts.length) { out.replaceChildren(note('Der Assistent hat keinen brauchbaren Vorschlag geliefert.', 'info')); btn.disabled = false; return; }
      const rows = r.drafts.map(d => ({ d, cb: h('input', { type: 'checkbox', checked: !d.issues.length, 'aria-label': 'Texte für ' + d.title + ' übernehmen' }),
        b: d.business ? h('textarea', { rows: '3', value: d.business, 'aria-label': 'Fachtext für ' + d.title }) : null,
        m: d.mgmt ? h('textarea', { rows: '2', value: d.mgmt, 'aria-label': 'Management-Text für ' + d.title }) : null }));
      out.replaceChildren(h('span', { class: 'pill ai', text: 'Vorschlag, bitte prüfen' }),
        ...rows.map(({ d, cb, b, m }) => h('div', { class: 'checkline textdraft' }, cb, h('div', { class: 'grow stack tight' }, h('strong', { text: d.title }),
          b ? h('label', { class: 'stack tight' }, h('span', { class: 'muted', text: 'Fachbereich' }), b) : null,
          m ? h('label', { class: 'stack tight' }, h('span', { class: 'muted', text: 'Management' }), m) : null,
          d.issues.length ? note('Regel: ' + d.issues.map(i => '«' + i.text + '» ' + i.reason).join(' · '), 'warn') : null))),
        h('div', null, h('button', { type: 'button', class: 'btn p', text: 'Angehakte übernehmen', onclick: async ev => {
          const picked = rows.filter(x => x.cb.checked);
          if (!picked.length) { toast('Nichts angehakt.'); return; }
          const b = ev.currentTarget; b.disabled = true; let n = 0;
          try { for (const x of picked) { const res = await api('/api/entries/' + x.d.entryId + '/texts', 'POST', { business: x.b ? x.b.value : '', mgmt: x.m ? x.m.value : '' }); if (res.filled) n++; }
            dlg.close(); toast(n === 1 ? '1 Eintrag ergänzt.' : n + ' Einträge ergänzt.', 'ok'); }
          catch (e) { b.disabled = false; fail(n ? new Error(e.message + ' (' + n + ' davor schon ergänzt)') : e); }
          finally { route(); } } })));
    } catch (e) { out.replaceChildren(note(e.message, 'bad')); btn.disabled = false; }
  };
  const dlg = assistDialog('Fehlende Fachtexte entwerfen', sentLine('Titel, Beschreibung, technische Details, Systeme und Unterbruch der Einträge ohne Fachtext (höchstens 20).'),
    h('div', { class: 'row' }, h('button', { type: 'button', class: 'btn ai', text: 'Vorschläge holen', onclick: ev => get(ev.currentTarget) }),
      h('a', { href: '#', onclick: ev => { ev.preventDefault(); showRequest('/api/assist/texts', { releaseId: rid }, req); } }, 'Anzeigen, was gesendet wird')), req, out);
}

/** «Fragen Sie das Release»: Chat mit dem Kontext des Release. Antworten mit Quellen, höchstens eine Aktion als Vorschlag. */
function askDialog(rid, first) {
  const turns = [], log = h('div', { class: 'stack asklog' }), req = h('div');
  const q = h('input', { type: 'text', 'aria-label': 'Frage an das Release', maxlength: '500', placeholder: 'Weitere Frage …' });
  const act = (a) => a.client
    ? h('button', { type: 'button', class: 'btn s p', text: a.label, onclick: () => { dlg.close(); a.client === 'texts' ? textsDialog(rid) : notesDialog(rid, a.client.split(':')[1]); } })
    : a.href ? h('button', { type: 'button', class: 'btn s p', text: a.label, onclick: () => { dlg.close(); location.hash = a.href; } })
    : fixBtn(a, true);
  const ask = async (text) => {
    log.append(h('div', { class: 'askq', text }));
    const wait = note('Der Assistent denkt nach …', 'info'); log.append(wait);
    try {
      const r = await api('/api/assist/ask', 'POST', { releaseId: rid, question: text, history: turns.slice(-4) });
      wait.remove();
      turns.push({ q: text, a: r.answer });
      log.append(h('div', { class: 'aska stack tight' }, h('div', { text: r.answer }),
        r.sources.length ? h('div', { class: 'muted', text: 'Quellen: ' + r.sources.join(' · ') }) : null,
        r.action ? h('div', { class: 'row' }, act(r.action), h('span', { class: 'muted', text: 'Erst Ihr Klick führt das aus.' })) : null));
    } catch (e) { wait.replaceWith(note(e.message, 'bad')); }
    log.scrollTop = log.scrollHeight;
  };
  const dlg = assistDialog('Fragen Sie das Release', sentLine('Einträge (gekürzt, ohne Testnachweise), was bis Go fehlt, Warnungen, Incidents nach dem Go-Live und die letzten drei Releases des Kunden.'),
    h('div', null, h('a', { href: '#', onclick: ev => { ev.preventDefault(); showRequest('/api/assist/ask', { releaseId: rid, question: q.value || first }, req); } }, 'Anzeigen, was gesendet wird')), req,
    log, h('form', { class: 'row askrow', onsubmit: ev => { ev.preventDefault(); const t = q.value.trim(); if (t) { q.value = ''; ask(t); } } },
      h('div', { class: 'grow' }, q), h('button', { class: 'btn ai', text: 'Fragen' })));
  ask(first);
}

/** «Mein Konto»: wie viele Tipps, und ausgeblendete wieder einschalten. */
async function tipsCard() {
  if (!canWork()) return null;
  let d; try { d = await api('/api/tips'); } catch { return null; }
  const modes = [['an', 'Alle Tipps', 'Höchstens drei pro Stunde, Wichtiges immer.'], ['wichtig', 'Nur wichtige', 'Zum Beispiel Freeze oder offener Incident.'], ['aus', 'Keine Popups', 'Tipps stehen nur im Tipp-Center bei der Glocke.']];
  const card = h('div', { class: 'card stack' }, h('h2', { text: 'Tipps vom Assistenten' }),
    h('p', { class: 'muted', text: 'Der Assistent erkennt nach festen Regeln, was fehlt oder schiefgehen kann, und meldet sich mit einem Popup. Dafür geht nichts an eine KI.' }),
    h('fieldset', { class: 'stack' }, h('legend', { class: 'kicker', text: 'Popups' }), ...modes.map(([k, t, s]) => h('label', { class: 'choice' + (d.mode === k ? ' on' : '') },
      h('input', { type: 'radio', name: 'tipmode', value: k, checked: d.mode === k, onchange: async () => { try { await api('/api/tips/prefs', 'PUT', { mode: k }); await loadTips(true); toast('Gespeichert.'); accountPage(); } catch (e) { fail(e); } } }),
      h('span', null, h('strong', { text: t }), h('br'), h('span', { class: 'muted', text: s }))))));
  const labels = Object.fromEntries(d.kinds.map(k => [k.kind, k.label]));
  if (d.muted.length) card.append(h('h3', { text: 'Ausgeblendet' }), ...d.muted.map(k => h('div', { class: 'row' }, h('span', { class: 'grow', text: labels[k] || k }),
    h('button', { type: 'button', class: 'btn s', text: 'Wieder zeigen', onclick: async () => { try { await api('/api/tips/prefs', 'PUT', { unmute: k }); await loadTips(true); accountPage(); } catch (e) { fail(e); } } }))));
  return card;
}

/** Pflichtfelder vorfüllen: aus Heat, Applikationsliste und früheren Einträgen nach Regeln, auf Wunsch die Texte mit KI.
 * «Übernehmen» füllt nur das Formular; gespeichert wird wie immer. Testnachweis, Rollback und Person kommen nie aus der KI. */
function prefillCard(inp, eid) {
  const out = h('div', { class: 'stack tight' });
  const KEYS = ['title', 'description', 'category', 'reference', 'owner', 'testEvidence', 'rollback', 'impactLevel', 'downtime', 'impact', 'textBusiness', 'textMgmt', 'textTech'];
  const current = () => Object.fromEntries(KEYS.map(k => [k, inp[k].value]));
  let rows = [];
  const tagOf = (s) => s === 'KI' ? h('span', { class: 'tiptag ai', text: 'Mit KI' }) : s === 'Heat' ? h('span', { class: 'tiptag heat', text: 'Ticket' }) : h('span', { class: 'tiptag rule', text: 'Regel' });
  const draw = (msg) => {
    const empty = ['textBusiness', 'textMgmt'].filter(k => !inp[k].value.trim() && !rows.some(r => r.field === k));
    out.replaceChildren(
      msg ? note(msg, 'info') : null,
      rows.length ? h('div', { class: 'scroll' }, h('table', { class: 'prefill' },
        h('thead', null, h('tr', null, ...['Nehmen', 'Feld', 'Vorschlag', 'Quelle'].map(t => h('th', { text: t })))),
        h('tbody', null, ...rows.map(r => h('tr', null,
          h('td', null, h('input', { type: 'checkbox', checked: r.on, 'aria-label': r.label + ' übernehmen', onchange: ev => { r.on = ev.target.checked; } })),
          h('td', null, h('strong', { text: r.label })), h('td', { text: r.value }),
          h('td', null, tagOf(r.source), h('br'), h('span', { class: 'help', text: r.from }))))))) : null,
      h('div', { class: 'row wrap' },
        rows.length ? h('button', { type: 'button', class: 'btn p s', text: 'Ausgewählte übernehmen', onclick: () => {
          const taken = rows.filter(r => r.on);
          for (const r of taken) { inp[r.field].value = r.value; inp[r.field].dispatchEvent(new Event('input', { bubbles: true })); }
          rows = rows.filter(r => !r.on);
          draw(taken.length + (taken.length === 1 ? ' Feld' : ' Felder') + ' ins Formular übernommen. Bitte prüfen und speichern.');
          if (taken.some(r => r.field.startsWith('text'))) { const d = inp.textBusiness.closest('details'); if (d) d.open = true; } } }) : null,
        empty.length && helperOn('text') ? h('button', { type: 'button', class: 'btn s', text: 'Texte mit KI vorschlagen', onclick: ev => askAi(ev.target, empty) }) : null,
        empty.length && helperOn('text') ? h('span', { class: 'help', text: 'Für Fachtext und Management-Kurzfassung. Es gehen nur Titel, Beschreibung und technische Details an den Assistenten, Personen maskiert.' }) : null));
  };
  const askAi = async (btn, fields) => {
    btn.disabled = true;
    const pick = (k) => (rows.find(r => r.field === k && r.on) || {}).value || inp[k].value;
    try {
      for (const k of fields) {
        const r = await api('/api/entries/' + eid + '/suggest', 'POST', { audience: k === 'textBusiness' ? 'fach' : 'mgmt', title: pick('title'), description: pick('description'), textTech: pick('textTech') });
        rows.push({ field: k, label: k === 'textBusiness' ? 'Fachtext für die Bank' : 'Management-Kurzfassung', value: r.text, source: 'KI', from: 'Aus Titel, Beschreibung und technischen Details, Personen maskiert', on: true });
      }
      draw();
    } catch (e) { draw(e.message); }
  };
  const run = async (btn) => {
    btn.disabled = true;
    try {
      const r = await api('/api/entries/' + eid + '/prefill', 'POST', { fields: current() });
      rows = r.proposals.map(p => Object.assign({ on: true }, p));
      draw(rows.length ? null : 'Keine Vorschläge aus dem Ticket-System oder früheren Einträgen. Tipp: zuerst das Ticket wählen, dann nochmals.');
    } catch (e) { draw(e.message); }
    btn.disabled = false;
  };
  return h('section', { class: 'card stack prefillcard' },
    h('div', { class: 'row wrap' }, h('span', { class: 'tiptag rule', text: 'Assistent' }), h('strong', { class: 'grow', text: 'Leere Felder vorausfüllen' }),
      h('button', { type: 'button', class: 'btn s', text: 'Vorschläge holen', onclick: ev => run(ev.target) })),
    h('p', { class: 'help', text: 'Aus dem Change, der Applikationsliste und früheren Einträgen, ohne KI. Testnachweis und Rollback kommen nie aus der KI und nie aus alten Releases. Jeder Vorschlag zeigt seine Quelle.' }),
    out);
}

function helpPage() {
  const steps = [['Release anlegen', 'Unter «Releases» ein Release für einen Kunden erfassen. Es startet als Entwurf und wird zum aktuellen Release in der Seitenleiste.'],
    ['Einträge sammeln', 'Einträge auf dem Board von Hand erfassen oder unter «Bibliothek» mit «Importieren» bestehende Word-, Excel- und CSV-Dateien einspielen. Die Import-Vorschau zeigt mit einer Ampel, wie sicher jeder Eintrag erkannt wurde.'],
    ['Auf dem Board bearbeiten', 'Ein Klick auf eine Karte öffnet rechts das Detail-Panel mit den Texten für IT, Fachbereich und Management, dem Überblick und den Kommentaren. Mit @Benutzername holen Sie Kolleginnen und Kollegen dazu. Ist ein Assistent eingerichtet, schlägt er die Texte für Fachbereich und Management vor.'],
    ['Einführung planen', 'Im Kalender sehen Sie Freeze-Fenster, Wartungstage und andere Releases. Wählen Sie ein Datum, prüft das Tool Konflikte, bevor Sie das Release verschieben.'],
    ['Gates erfüllen', 'Das Cockpit zeigt, was vor dem Go erfüllt sein muss: vollständige Einträge, getesteter Rollback bei hohem Risiko, geprüfte Einträge, kein Freeze am Einführungstag und Texte für alle Zielgruppen. Die Liste «Zu tun» unter der Go-Linie nennt alles an einem Ort: was das Go blockiert, Neues vom Autopiloten, Warnungen und wer was erledigen muss.'],
    ['Go oder No-Go', 'Sind alle Gates grün, erteilt eine Person mit der Rolle Freigeber das Go. Das versiegelt die Fassung mit einem Prüfwert. Wer mitgeschrieben hat, darf je nach Einstellung unter «Freigabe» nicht oder nur mit Begründung freigeben. Ein No-Go braucht eine Begründung.'],
    ['Verteilen und Kenntnisnahme', 'Unter «Verteilen» erfassen Sie Empfänger je Zielgruppe. Jede Person erhält einen eigenen Link, liest ihre Fassung ohne Anmeldung, bestätigt «gelesen und verstanden» oder stellt eine Frage. Das Cockpit zählt die Bestätigungen.'],
    ['Vorankündigen', 'Unter «Verteilen» tragen Sie das Wartungsfenster ein und schalten die Vorankündigung 7 und 1 Tag vorher ein. Die App schreibt den Text selbst und schickt bei einem neuen Termin eine Korrektur.'],
    ['Go-Live-Tag', 'Im Tab «Go-Live» planen Sie den Ablauf mit Uhrzeit, Person und Point of no Return, übernehmen ihn auf Wunsch aus einem früheren Release und haken ihn am Einführungstag ab. Ein Rollback braucht einen Grund. Empfänger sehen den Stand über ihren Link.'],
    ['Nachbetrachtung', 'Am Tag nach der Einführung erscheint im Cockpit die Nachbetrachtung: Ergebnis, was nicht wie geplant lief, und eine Lehre. Erst danach lässt sich das Release archivieren. Die Lehre zeigt das Cockpit bei späteren Releases derselben Applikation. Danach fragt das Cockpit, welche neuen Versionen in die Applikationsliste übernommen werden; jede Applikation zeigt dann «Zuletzt aktualisiert in» mit dem Release.'],
    ['Nachweisen', 'Im Prüfer-Modus prüfen Sie Siegel und Audit-Kette, laden das Nachweis-Paket als ZIP und sehen mit der Zeitreise jeden früheren Stand. Externe Prüfer erhalten einen befristeten Lese-Link.']];
  const faq = [['Gibt es eine einfachere Arbeitsweise ohne Prüfung?', 'Ja. Unter Einstellungen › Arbeitsweise schaltet ein Administrator den «Einfachen Modus» ein. Dann gibt es nur Entwurf und Veröffentlicht: Einträge mit Titel und Beschreibung erfassen und mit «Als PDF veröffentlichen» eine versiegelte Fassung ins Archiv legen. Gates, Vier-Augen-Freigabe, Go-Live, Verteilen und Prüfer-Modus sind ausgeblendet, aber nicht gelöscht. Zurückschalten geht jederzeit.'],
    ['Kann ein Change oder Incident ohne CAB-Freigabe ins Release?', 'Ja, als Ausnahme. Im Eintrag «Ohne CAB-Freigabe ins Release nehmen» ankreuzen und begründen, oder beim Anhängen aus Bibliothek › Tickets «ohne CAB-Freigabe» wählen. Das Gate «Changes vom CAB genehmigt» zählt den Eintrag dann als erledigt und nennt ihn im Cockpit. Begründung, Person und Zeit stehen im Audit-Trail und in der versiegelten Fassung.'],
    ['Warum ist «Go erteilen» gesperrt?', 'Neben dem Knopf steht der Grund: offene Gates, fehlende Rolle Freigeber oder Sie haben selbst an diesem Release geschrieben.'],
    ['Wie übernehme ich unsere Applikationsliste?', 'Unter «Bibliothek», Tab «Applikationen», auf «Aus Excel oder Word importieren» klicken. Sie wählen das Tabellenblatt oder die Tabelle im Word-Dokument, ordnen die Spalten zu und sehen vor dem Speichern, was neu ist und was sich ändert. Name und Kunde erkennen eine Applikation wieder, ein zweiter Import aktualisiert also statt doppelt anzulegen. Im Cockpit verknüpfen Sie ein Release mit den betroffenen Applikationen.'],
    ['Kann ich eine ganze Datei mit allen Blättern übernehmen?', 'Ja. Beim Import wählen Sie je Blatt oder Word-Tabelle das Ziel: Applikationsliste, eigene Liste (z. B. Server, alle Spalten), Formular (Tabellen mit nur einer Zeile, etwa Unterzeichnungen) oder überspringen. Alles wird in einem Schritt gespeichert und steht danach unter «Listen».'],
    ['Wie entferne ich eine geladene Datei wieder?', 'Im ersten Schritt neben dem Dateinamen auf «Datei entfernen» klicken, in den weiteren Schritten auf «Abbrechen und Datei entfernen». Gespeichert wird erst mit «Alles speichern».'],
    ['Wie finde ich schnell etwas?', 'Strg K (auf dem Mac Cmd K) öffnet die Suche. Sie findet Releases, Einträge des aktuellen Release und alle Seiten. Pfeiltasten und Enter genügen.'],
    ['Jemand anderes bearbeitet denselben Eintrag.', 'Der Eintrag ist während der Bearbeitung für zwei Minuten gesperrt. Sie sehen, wer daran arbeitet, und können kommentieren. Speichert jemand eine veraltete Fassung, zeigt die App den aktuellen Stand statt ihn zu überschreiben.'],
    ['Wie entferne ich einen Eintrag?', 'Im Board auf der Karte «Entfernen» drücken und bestätigen, als Autor oder Administrator. Das steht im Audit-Trail. Ein Ticket bleibt dabei im Ticket-System unverändert. War das Release schon freigegeben, braucht es danach eine neue Freigabe.'],
    ['Wie lösche ich ein Release?', 'In der Release-Liste mit dem Papierkorb oder im Cockpit mit «Entwurf löschen …», als Autor oder Administrator, mit Eingabe des Namens zur Bestätigung. Das geht nur, solange das Release nie versiegelt wurde. Versiegelte Releases bleiben als Nachweis erhalten und lassen sich archivieren. Archivierte Releases kann eine administrierende Person im Cockpit mit «Archiviertes Release löschen …» zum Löschen beantragen; eine zweite bestätigt. Im Archiv bleibt pro Fassung ein Platzhalter mit Prüfwert.'],
    ['Kann ich eine freigegebene Fassung korrigieren?', 'Die versiegelte Fassung bleibt unverändert im Archiv. Eine Korrektur öffnet das Release wieder und braucht ein neues Go. «Änderungen seit Freigabe» zeigt den Unterschied.'],
    ['Was geht per E-Mail hinaus?', 'Nur der persönliche Link für die Empfänger, wenn ein SMTP-Server eingerichtet ist. Ohne Mailserver zeigt das Tool die Links zum Kopieren.'],
    ['Verlassen Daten unser Netz?', 'Nur wenn Sie es so einrichten. Die App läuft auf Ihrem Server mit eigener Datenbank. Der Import arbeitet nur in Ihrem Netz. Den Assistenten richtet Ihr Administrator ein: entweder im eigenen Netz oder über das Firmenkonto eines KI-Anbieters wie Claude. Dann gehen die Texte des Eintrags, den Sie formulieren lassen, an diesen Anbieter. Beim Import hilft er nur auf Klick: Dann gehen Spaltenköpfe, höchstens fünf Beispielzeilen mit maskierten Personen sowie Applikationsnamen an den Anbieter, nie die ganze Datei.'],
    ['Wo stelle ich Anmeldung, E-Mail oder den Assistenten ein?', 'Unter «Einstellungen» in der Seitenleiste. Sie sind nur für Administratoren sichtbar. Anleitung und Konto finden Sie im Menü unter Ihrem Namen. «Abmelden» steht immer sichtbar unten in der Seitenleiste.']];
  setPage(head('', 'So funktioniert Release Master', 'Vom ersten Eintrag bis zum Nachweis für die Revision in acht Schritten.'),
    h('div', { class: 'two' },
      h('ol', { class: 'steps' }, ...steps.map(([t, d], i) => h('li', { class: 'card' }, h('span', { class: 'num', 'aria-hidden': 'true', text: i + 1 }), h('div', null, h('h2', { text: t }), h('p', { text: d }))))),
      h('aside', { class: 'stack' },
        h('div', { class: 'card' }, h('h2', { text: 'Häufige Fragen' }), ...faq.map(([q, a], i) => h('details', { open: i === 0 }, h('summary', { text: q }), h('p', { text: a })))),
        h('div', { class: 'card' }, h('h2', { text: 'Rollen' }), h('p', { text: 'Leser sehen alles und kommentieren. Autoren erfassen Einträge. Prüfer geben Einträge auf dem Board frei. Freigeber erteilen das Go für das ganze Release als zweite Person. Administratoren verwalten Einstellungen und Benutzer. Eine Person kann mehrere Rollen haben.' })),
        h('p', { class: 'muted', text: 'Sie sind angemeldet als ' + me.display + ' mit den Rollen ' + (me.roles.join(', ') || 'keine') + '.' }))));
}

// ---------- Autopilot, Nur bestätigen, Soll/Ist, Kundenkartei ----------

// ---------- Autopilot im Cockpit: Neu, Bis Go fehlt noch, Aufpassen, Hypercare, Ihre Woche ----------

/** Lösung eines Punkts: hinführen oder die gewohnten Schnittstellen der Reihe nach aufrufen, danach neu zeichnen. */
async function runFix(fix) {
  if (fix.href) { location.hash = fix.href; return; }
  try {
    for (const c of fix.calls || []) await api(c.url, c.method, c.body === null ? undefined : c.body);
    toast(fix.done || 'Erledigt.', 'ok');
  } catch (e) { fail(e); }
  route();
}
function fixBtn(fix, primary) {
  if (!fix) return null;
  if (fix.href) return h('a', { class: 'btn s' + (primary ? ' p' : ''), href: fix.href, text: fix.label });
  return h('button', { type: 'button', class: 'btn s p', text: fix.label, onclick: async ev => { ev.currentTarget.disabled = true; await runFix(fix); } });
}
const PILOT_ICON = { heat: '⇄', rollout: '↑', recurring: '↻', inventory: '▣', incident: '!' };

/** Autopilot-Teil der Liste «Zu tun»: Zeilen mit Übernehmen/Nicht dabei, «Alle übernehmen», Ausgelassenes und die Fusszeile. */
function pilotParts(rid, p) {
  if (!p) return null;
  const items = p.items;
  const reload = () => route();
  const take = async (keys, btn) => {
    if (btn) btn.disabled = true;
    try { const res = await api('/api/releases/' + rid + '/pilot/take', 'POST', { keys });
      const n = res.created.length;
      doneToast(n ? (keys.length === 1 ? 'Übernommen und bestätigt.' : n + ' Einträge übernommen. Bitte einzeln bestätigen.') : 'Schon im Release.',
        n ? async () => { for (const id of res.created) await api('/api/entries/' + id, 'DELETE'); route(); } : null);
      await loadTips(true); reload();
    } catch (e) { if (btn) btn.disabled = false; fail(e); }
  };
  const skip = async (key, never, btn) => {
    if (btn) btn.disabled = true;
    try { const res = await api('/api/releases/' + rid + '/pilot/skip', 'POST', { key, never });
      never = never && res && res.never;
      doneToast(never ? 'Gemerkt: kommt für diesen Kunden nicht mehr.' : 'Ausgelassen.', never ? null : async () => { await api('/api/releases/' + rid + '/pilot/restore', 'POST', { key }); reload(); });
      reload(); } catch (e) { if (btn) btn.disabled = false; fail(e); }
  };
  const row = (i) => {
    const btns = h('div', { class: 'row pilotbtns' });
    const plain = () => btns.replaceChildren(
      h('button', { type: 'button', class: 'btn s', text: 'Nicht dabei', onclick: ev => i.never ? choose() : skip(i.key, false, ev.currentTarget) }),
      h('button', { type: 'button', class: 'btn s p', text: 'Übernehmen', onclick: ev => take([i.key], ev.currentTarget) }));
    const choose = () => btns.replaceChildren(
      h('button', { type: 'button', class: 'btn s', text: 'Nur diesmal', onclick: ev => skip(i.key, false, ev.currentTarget) }),
      h('button', { type: 'button', class: 'btn s', text: 'Nie mehr: ' + i.never, title: 'Gilt für alle Releases dieses Kunden', onclick: ev => skip(i.key, true, ev.currentTarget) }),
      h('button', { type: 'button', class: 'btn s', text: 'Abbrechen', onclick: plain }));
    plain();
    return h('li', { class: 'pilotrow', 'data-mine': can('Autor') ? '1' : null }, h('span', { class: 'pilotico', 'aria-hidden': 'true', text: PILOT_ICON[i.kind] || '•' }),
      h('div', { class: 'grow stack tight' },
        h('div', { class: 'row wrap' }, h('strong', { text: i.title }), i.new ? pill('neu', 'ok') : null, h('span', { class: 'muted', text: i.source })),
        h('div', { class: 'why', text: 'Warum: ' + i.why }),
        i.open.length ? h('div', { class: 'why', text: 'Danach noch ergänzen: ' + i.open.join(', ') }) : null),
      can('Autor') ? btns : null);
  };
  const learned = async () => {
    const d = assistDialog('Was der Autopilot gelernt hat');
    try {
      const l = await api('/api/releases/' + rid + '/pilot/learned');
      const draw = (rules) => d.append(rules.length ? h('ul', { class: 'aplist' }, ...rules.map(x => h('li', { class: 'row' },
        h('div', { class: 'grow' }, h('strong', { text: x.text }), h('div', { class: 'muted', text: x.by + ' · ' + dt(x.at) })),
        can('Autor') ? h('button', { type: 'button', class: 'btn s', text: 'Vergessen', onclick: async ev => {
          const li = ev.currentTarget.closest('li'); ev.currentTarget.disabled = true;
          try { await api('/api/releases/' + rid + '/pilot/forget', 'POST', { key: x.key }); li.remove(); toast('Vergessen.'); route(); } catch (e) { ev.target.disabled = false; fail(e); } } }) : null)))
        : h('p', { class: 'muted', text: 'Noch nichts.' }));
      d.append(h('p', { class: 'muted', text: 'Für den Kunden ' + (l.customer || '(ohne)') + '. Der Autopilot lernt, wenn jemand «Nie mehr für diesen Kunden» wählt oder bei einem seiner Einträge Art, Auswirkung, Unterbrechung oder Verantwortlich ändert. Testnachweis und Rollback lernt er nie.' }));
      draw(l.rules);
    } catch (e) { d.append(note(e.message, 'bad')); }
  };
  const fresh = items.filter(i => i.new).length;
  return {
    rows: items.map(row),
    title: fresh ? 'Neu vom Autopiloten: ' + fresh + (items.length > fresh ? ' (insgesamt ' + items.length + ')' : '') : 'Vom Autopiloten: ' + items.length,
    all: can('Autor') && items.length > 1 ? h('button', { type: 'button', class: 'btn s', text: 'Alle übernehmen', onclick: ev => take(items.map(i => i.key), ev.currentTarget) }) : null,
    skipped: p.skipped.map(m => h('div', { class: 'row' }, h('span', { class: 'grow', text: m.title + ' · ausgelassen von ' + m.by }),
      can('Autor') ? h('button', { type: 'button', class: 'btn s', text: 'Wieder zeigen', onclick: async () => { try { await api('/api/releases/' + rid + '/pilot/restore', 'POST', { key: m.k }); reload(); } catch (e) { fail(e); } } }) : null)),
    notes: p.notes.map(n => h('p', { class: 'help', text: n })),
    foot: h('div', { class: 'row wrap muted pilotfoot' },
      h('span', { class: 'grow', text: (items.length ? '' : 'Autopilot: nichts Neues seit gestern. ') + 'Er prüft Ticket-System, Inventar, «Immer dabei» und gelöste Incidents jede Stunde (Zeitfenster ' + dateCh(p.from) + ' bis ' + dateCh(p.to) + '). Nichts kommt ohne Ihren Klick ins Release.' }),
      p.learned ? h('button', { type: 'button', class: 'linkbtn', text: p.learned + ' gelernt', onclick: learned }) : null,
      link('#/autopilot/' + rid, 'Alle Quellen')),
  };
}

/** Gehört eine Aufgabe aus dem Cockpit der angemeldeten Person? «Prüfer» meint alle, die prüfen dürfen. */
function todoMine(who) {
  if (who === 'Prüfer') return can('Prüfer') || can('Freigeber');
  const w = (who || '').trim().toLowerCase();
  return !!w && (w === (me.display || '').trim().toLowerCase() || w === (me.login || '').toLowerCase());
}

/** «Zu tun»: eine Liste unter der Go-Linie statt sieben Stellen. Blockiert das Go, neu vom Autopiloten, aufpassen,
 *  Aufgaben (eigene zuerst), Hinweise zugeklappt. Filter «Alle», «Nur meine», «Blockiert Go» merkt sich der Browser. */
function todoCard(rid, c, r) {
  const goList = r.status === 'Freigegeben' ? [] : (c.pilot.goList || []);
  const blocking = goList.filter(i => i.blocking), hints = goList.filter(i => !i.blocking);
  const pp = pilotParts(rid, c.pilot.inbox);
  const warnings = c.pilot.warnings || [], lessons = c.lessons || [];
  const todos = (c.todos || []).map(t => Object.assign({ mine: todoMine(t.who) }, t)).sort((a, b) => (b.mine ? 1 : 0) - (a.mine ? 1 : 0));
  const textAi = (i) => i.id === 'texte' && helperOn('notes') && can('Autor') ? h('button', { type: 'button', class: 'btn s ai', text: 'Mit KI entwerfen', onclick: () => textsDialog(rid) }) : null;
  const goRow = (i) => h('li', { class: 'pilotrow', 'data-mine': i.fix ? '1' : null, 'data-block': i.blocking ? '1' : null },
    h('span', { class: 'pilotico ' + (i.blocking ? 'block' : 'hint'), 'aria-hidden': 'true', text: i.blocking ? '!' : 'i' }),
    h('div', { class: 'grow stack tight' }, h('strong', { text: i.title }), h('div', { class: 'why', text: i.how })),
    textAi(i), fixBtn(i.fix, true));
  const warnRow = (w) => h('li', { class: 'pilotrow', 'data-mine': w.fix ? '1' : null },
    h('span', { class: 'lvl ' + w.level, 'aria-label': 'Stufe ' + w.level }),
    h('div', { class: 'grow stack tight' }, h('strong', { text: w.title }), h('div', { class: 'why', text: w.why })), fixBtn(w.fix));
  const lessonRow = (l) => h('li', { class: 'pilotrow' }, h('span', { class: 'lvl blau', 'aria-hidden': 'true' }),
    h('div', { class: 'grow stack tight' }, h('strong', { text: l.text }), h('div', { class: 'why', text: 'Lehre aus ' + l.release + ' · ' + l.apps + ' · ' + l.by })));
  const todoRow = (t) => h('li', { class: 'pilotrow', 'data-mine': t.mine ? '1' : null },
    h('span', { class: 'av', 'aria-hidden': 'true', text: initials(t.who) }),
    h('div', { class: 'grow stack tight' }, h('div', { class: 'row wrap' }, h('strong', { text: t.who }), t.mine ? pill('Sie', 'ai') : null), h('div', { class: 'why', text: t.what })),
    t.entryId ? h('a', { class: 'btn s', href: '#/board/' + rid + '/' + t.entryId, text: 'Öffnen' }) : null);
  const group = (title, rows, extra) => rows.length ? h('div', { class: 'todogrp' }, h('div', { class: 'row wrap' }, h('h3', { class: 'grow', text: title }), extra || null), h('ul', { class: 'pilotlist' }, ...rows)) : null;
  const moreCount = hints.length + (pp ? pp.skipped.length + pp.notes.length : 0);
  const more = moreCount ? h('details', { class: 'pilotmore todomore' },
    h('summary', { text: [hints.length ? hints.length + (hints.length === 1 ? ' Hinweis' : ' Hinweise') : '', pp && pp.skipped.length ? pp.skipped.length + ' ausgelassen' : '', pp && pp.notes.length ? pp.notes.length + ' vom Autopiloten' : ''].filter(Boolean).join(' · ') }),
    hints.length ? h('ul', { class: 'pilotlist' }, ...hints.map(goRow)) : null, ...(pp ? pp.skipped.concat(pp.notes) : [])) : null;
  const rows = [
    group('Blockiert das Go', blocking.map(goRow)),
    pp ? group(pp.title, pp.rows, pp.all) : null,
    group('Aufpassen, aus der eigenen Geschichte', warnings.map(warnRow).concat(lessons.map(lessonRow))),
    group('Aufgaben', todos.map(todoRow)),
  ].filter(Boolean);
  if (!rows.length && !more && r.status === 'Freigegeben') return pp ? h('section', { class: 'card stack todo', 'aria-label': 'Zu tun' }, pp.foot) : null;
  const body = h('div', { class: 'stack' }, ...rows);
  const empty = h('div', { class: 'msg ok', role: 'status', hidden: true }, h('strong', { text: 'Nichts offen. ' }), r.status === 'Freigegeben' ? '' : 'Bereit für das Go.');
  const counts = { alle: body.querySelectorAll('.pilotrow').length, meine: body.querySelectorAll('.pilotrow[data-mine]').length, block: blocking.length };
  const FILTERS = [['alle', 'Alle'], ['meine', 'Nur meine'], ['block', 'Blockiert Go']];
  let cur = tipStore('rm-todo-filter', 'alle');
  if (!FILTERS.some(f => f[0] === cur)) cur = 'alle';
  const seg = h('div', { class: 'seg', role: 'group', 'aria-label': 'Filter' });
  const apply = () => {
    seg.replaceChildren(...FILTERS.map(([k, t]) => h('button', { type: 'button', class: k === cur ? 'on' : '', 'aria-pressed': String(k === cur), text: t + ' ' + counts[k],
      onclick: () => { cur = k; tipSave('rm-todo-filter', k); apply(); } })));
    body.querySelectorAll('.pilotrow').forEach(li => { li.hidden = cur === 'meine' ? !li.hasAttribute('data-mine') : cur === 'block' ? !li.hasAttribute('data-block') : false; });
    body.querySelectorAll('.todogrp').forEach(g => { g.hidden = !g.querySelector('.pilotrow:not([hidden])'); });
    if (more) more.hidden = cur !== 'alle';
    empty.hidden = !!body.querySelector('.pilotrow:not([hidden])') || (cur === 'alle' && !!more);
    if (cur !== 'alle' && empty.hidden === false) empty.replaceChildren(h('strong', { text: 'Nichts in dieser Ansicht. ' }), 'Unter «Alle» steht, was andere tun.');
    else if (cur === 'alle') empty.replaceChildren(h('strong', { text: 'Nichts offen. ' }), r.status === 'Freigegeben' ? '' : 'Bereit für das Go.');
  };
  apply();
  return h('section', { class: 'card stack todo', 'aria-label': 'Zu tun' },
    h('div', { class: 'row wrap' }, h('h2', { class: 'grow', text: 'Zu tun' }), counts.alle ? seg : null),
    empty, body, more, pp ? pp.foot : null);
}

/** Hypercare: Incidents zur gleichen Applikation kurz nach dem Go-Live. */
function hypercareCard(rid, hc) {
  if (!hc.active && !hc.incidents.length) return null;
  return h('section', { class: 'card stack', 'aria-label': 'Hypercare' },
    h('div', { class: 'row wrap' }, h('span', { class: 'tiptag rule', text: 'Hypercare' }),
      h('h2', { class: 'grow', text: hc.incidents.length ? hc.incidents.length + (hc.incidents.length === 1 ? ' Incident' : ' Incidents') + ' nach dem Go-Live' : 'Hypercare läuft, bisher ruhig' }),
      h('span', { class: 'muted', text: (hc.active ? 'bis ' : 'war bis ') + dt(hc.until) })),
    hc.suggestRollback ? h('div', { class: 'msg bad row', role: 'status' }, h('span', { class: 'grow' }, h('strong', { text: 'Rollback prüfen? ' }), 'Mehrere offene Incidents zu Applikationen dieses Release.'), link('#/golive/' + rid, 'Zum Ablauf', true)) : null,
    hc.incidents.length ? h('ul', { class: 'pilotlist' }, ...hc.incidents.map(i => h('li', { class: 'pilotrow' },
      h('span', { class: 'pilotico ' + (i.open ? 'block' : 'hint'), 'aria-hidden': 'true', text: '!' }),
      h('div', { class: 'grow stack tight' }, h('strong', { text: 'Incident ' + i.number + ' · ' + i.subject }),
        h('div', { class: 'why', text: i.app + ' · eröffnet ' + dt(i.opened) + ' · ' + (i.status || 'ohne Status') })),
      can('Autor') ? h('button', { type: 'button', class: 'btn s', text: 'Gehört nicht dazu', onclick: async () => {
        try { await api('/api/releases/' + rid + '/hypercare/dismiss', 'POST', { number: i.number }); route(); } catch (e) { fail(e); } } }) : null)))
      : h('p', { class: 'muted', text: 'Neue Incidents aus dem Ticket-System zu Applikationen dieses Release erscheinen hier von selbst.' }));
}

/** «Ihre Woche» auf «Mein Tag»: was blockiert, was bereit ist, was nach dem Go-Live auffällt, welcher Freeze kommt. */
function briefingCard(b) {
  if (!b || !b.items.length) return null;
  return h('section', { class: 'card stack brief', 'aria-label': 'Ihre Woche' },
    h('div', { class: 'row' }, h('h2', { class: 'grow', text: 'Ihre Woche' }), h('span', { class: 'tiptag rule', text: 'Regel, ohne KI' })),
    h('ul', { class: 'pilotlist' }, ...b.items.map(i => h('li', { class: 'pilotrow' },
      h('span', { class: 'lvl ' + i.level, 'aria-hidden': 'true' }),
      h('div', { class: 'grow stack tight' }, h('strong', { text: i.title }), i.detail ? h('div', { class: 'why', text: i.detail }) : null),
      h('a', { class: 'btn s', href: i.href, text: i.label })))));
}

const AP_SOURCES = [['Change', 'CAB genehmigt, geplant im Zeitfenster, Kunde passt.'], ['Neue Version', 'Zielversion einer Applikation, die dieser Kunde noch nicht hat (nicht gesperrt, nicht ausgelassen).'], ['Immer dabei', 'Applikationen «Immer dabei» ohne Eintrag, Text vom letzten Mal.'],
  ['Inventar', 'Neue Windows-Updates und Versionen seit dem letzten Stand der Server.'], ['Gelöster Incident', 'Im Zeitfenster gelöst, die Lösung nennt ein Release oder Update.']];

async function autopilotPage(rid) {
  const [p, d] = await Promise.all([api('/api/releases/' + rid + '/autopilot'), api('/api/releases/' + rid)]);
  const r = d.release;
  const chosen = new Set(p.proposals.map(x => x.key));
  const btn = h('button', { type: 'button', class: 'btn p' });
  const upd = () => { btn.textContent = chosen.size === 1 ? '1 Vorschlag übernehmen' : chosen.size + ' Vorschläge übernehmen'; btn.disabled = !chosen.size || !can('Autor') || r.status === 'Freigegeben'; };
  btn.onclick = async () => {
    btn.disabled = true;
    try { const res = await api('/api/releases/' + rid + '/autopilot', 'POST', { keys: [...chosen] });
      toast(res.created.length === 1 ? '1 Eintrag angelegt. Jetzt bestätigen.' : res.created.length + ' Einträge angelegt. Jetzt bestätigen.');
      location.hash = '#/bestaetigen/' + rid; } catch (e) { fail(e); upd(); } };
  upd();
  const count = (s) => p.proposals.filter(x => x.source === s).length;
  const complete = p.proposals.filter(x => x.complete).length;
  setPage(
    head('Autopilot · ' + (r.customer || 'Ohne Kunde'), r.name, 'Zeitfenster ' + dateCh(p.from) + ' bis ' + dateCh(p.to) + (p.lastRun ? ' · zuletzt übernommen ' + dt(p.lastRun) : ''),
      link('#/release/' + rid, 'Zum Cockpit')),
    h('div', { class: 'srcgrid' }, ...AP_SOURCES.map(([s, how]) => h('div', { class: 'card srctile' },
      h('div', { class: 'row' }, h('span', { class: 'grow muted', text: s }), h('span', { class: 'n', text: String(count(s)) })), h('p', { class: 'help', text: how })))),
    p.proposals.length ? h('section', { class: 'card stack' },
      h('div', { class: 'apsum row' },
        h('div', { class: 'grow stack tight' },
          h('strong', { text: 'Entwurf mit ' + p.proposals.length + (p.proposals.length === 1 ? ' Eintrag' : ' Einträgen') + ' ist bereit. ' + complete + ' vollständig, ' + (p.proposals.length - complete) + ' brauchen Sie.' }),
          h('span', { text: 'Jede Zeile nennt ihre Quelle. Nichts davon ist freigegeben; jeder Eintrag wartet auf Ihre Bestätigung.' })),
        btn),
      h('ul', { class: 'aplist' }, ...p.proposals.map(x => h('li', null, h('label', { class: 'checkline' },
        h('input', { type: 'checkbox', checked: true, onchange: ev => { if (ev.target.checked) chosen.add(x.key); else chosen.delete(x.key); upd(); } }),
        h('div', { class: 'grow' }, h('strong', { text: x.title }), h('div', { class: 'muted', text: x.detail })),
        pill(x.source, 'tgt'), x.complete ? pill('vollständig', 'ok') : pill('fehlt: ' + x.open.join(', '), 'warn')))))) :
      note(p.lastRun ? 'Nichts Neues gefunden. Alles aus dem Zeitfenster steht schon in einem Release.' : 'Im Zeitfenster gibt es nichts vorzuschlagen.', 'info'),
    p.notes.length ? h('section', { class: 'card stack' }, h('h2', { class: 'mt0', text: 'Bewusst nicht vorgeschlagen' }),
      h('ul', { class: 'plain' }, ...p.notes.map(n => h('li', { class: 'muted', text: n })))) : null,
    h('p', { class: 'muted', text: 'Der Autopilot arbeitet nur mit Regeln, ohne KI und ohne Daten nach aussen. Testnachweis und Rollback übernimmt er nie aus früheren Releases. Das Zeitfenster reicht vom Tag nach dem vorherigen Release desselben Kunden bis zur Einführung.' }));
}

/** «Nur bestätigen»: eine Karte, eine Frage, Enter. */
async function confirmPage(rid) {
  const d = await api('/api/releases/' + rid);
  const r = d.release;
  let data = await api('/api/releases/' + rid + '/confirm');
  let idx = 0;
  const box = h('div', { class: 'stack' });
  const bar = h('span', { class: 'fill' });
  const label = h('span', { class: 'kicker' });
  const busy = { on: false };
  const draw = () => {
    const cards = data.cards;
    const done = data.total - cards.length;
    bar.style.width = (data.total ? Math.round(100 * done / data.total) : 100) + '%';
    if (!cards.length) {
      label.textContent = 'Nur bestätigen · fertig';
      box.replaceChildren(h('div', { class: 'msg ok row', role: 'status' },
        h('strong', { class: 'grow', text: data.total ? 'Alle ' + data.total + ' Vorschläge sind bestätigt. Weiter mit der Prüfung durch eine zweite Person.' : 'Keine Vorschläge des Autopiloten in diesem Release.' }),
        link('#/board/' + rid, 'Zum Board'), link('#/release/' + rid, 'Zum Cockpit')));
      return;
    }
    if (idx >= cards.length) {
      label.textContent = 'Nur bestätigen · ' + cards.length + ' übersprungen';
      box.replaceChildren(h('div', { class: 'msg info row', role: 'status' }, h('span', { class: 'grow', text: cards.length + (cards.length === 1 ? ' Vorschlag ist' : ' Vorschläge sind') + ' für später zurückgestellt.' }),
        h('button', { type: 'button', class: 'btn', text: 'Nochmals zeigen', onclick: () => { idx = 0; draw(); } })));
      return;
    }
    const c = cards[idx];
    label.textContent = 'Nur bestätigen · ' + (idx + 1) + ' von ' + cards.length;
    box.replaceChildren(h('section', { class: 'card confirmcard', 'aria-live': 'polite' },
      h('div', { class: 'grow stack' },
        h('div', { class: 'row' }, c.reference ? pill(c.reference, 'tgt') : null, h('span', { class: 'muted', text: c.impact })),
        h('h2', { class: 'mt0', text: c.title }),
        h('p', { class: 'muted', text: 'Quelle: ' + c.origin }),
        c.description ? h('p', { class: 'help', text: c.description.length > 280 ? c.description.slice(0, 280) + ' …' : c.description }) : null,
        h('dl', { class: 'kv' }, ...c.fields.flatMap(f => [h('dt', { text: f.k }), h('dd', { class: f.missing ? 'miss' : '', text: f.v || 'fehlt' })])),
        ...c.questions.map(q => h('div', { class: 'msg warn', text: q }))),
      h('div', { class: 'stack confirmbtns' },
        h('button', { type: 'button', class: 'btn p', onclick: ok }, 'Stimmt', h('kbd', { text: 'Enter' })),
        h('a', { class: 'btn', href: '#/eintrag/' + c.id }, 'Ändern', h('kbd', { text: 'E' })),
        h('button', { type: 'button', class: 'btn', onclick: later }, 'Später', h('kbd', { text: 'S' })))));
  };
  async function ok() {
    const c = data.cards[idx]; if (!c || busy.on) return;
    busy.on = true;
    try { await api('/api/entries/' + c.id + '/confirm', 'POST', { rev: c.rev, accept: c.proposals.map(p => p.field) });
      data = await api('/api/releases/' + rid + '/confirm');
      // Übersprungene bleiben hinten: die Position zeigt auf den nächsten offenen.
      if (idx > data.cards.length) idx = data.cards.length;
      draw(); } catch (e) { fail(e); } finally { busy.on = false; }
  }
  function later() { idx++; draw(); }
  const onKey = (ev) => {
    if (ev.target.closest && ev.target.closest('input, textarea, select, button, a, summary, [role=button], [contenteditable]')) return;
    if (ev.ctrlKey || ev.metaKey || ev.altKey || ev.repeat || document.querySelector('.pal, dialog[open]')) return;
    const c = data.cards[idx]; if (!c) return;
    if (ev.key === 'Enter') { ev.preventDefault(); ok(); }
    else if (ev.key === 'e' || ev.key === 'E') { ev.preventDefault(); location.hash = '#/eintrag/' + c.id; }
    else if (ev.key === 's' || ev.key === 'S') { ev.preventDefault(); later(); }
  };
  // Wer während des Ladens weitergeklickt hat, bekommt keine Tastenkürzel auf der neuen Seite.
  if (location.hash !== '#/bestaetigen/' + rid) return;
  document.addEventListener('keydown', onKey);
  cleanup.push(() => document.removeEventListener('keydown', onKey));
  setPage(head('Release ' + r.name + ' · ' + (r.customer || 'Ohne Kunde'), 'Vorschläge bestätigen', 'Was der Autopilot nicht sicher weiss, kommt hier als Frage. «Stimmt» übernimmt auch die angezeigten Vorschläge für leere Felder.',
      link('#/release/' + rid, 'Zum Cockpit')),
    h('div', { class: 'row' }, label, h('span', { class: 'grow' }), h('span', { class: 'help', text: 'Tasten: Enter stimmt · E ändern · S später' })),
    h('span', { class: 'bar big' }, bar), box);
  draw();
}

const VERIFY_RESULT = { ok: ['✓ wie geplant', 'ok'], deviation: ['Abweichung', 'warn'], missing: ['fehlt', 'bad'], unplanned: ['Ungeplant', 'bad'], info: ['Hinweis', ''] };

/** Soll/Ist nach dem Go-Live: Inventar gegen das versiegelte Release. */
async function verifyPage(rid) {
  const [v, d] = await Promise.all([api('/api/releases/' + rid + '/verify'), api('/api/releases/' + rid)]);
  const r = d.release, res = v.result;
  const status = h('div');
  const file = h('input', { type: 'file', accept: '.json,.txt', 'aria-label': 'Inventar-Datei auswählen' });
  file.addEventListener('change', async () => {
    const f = file.files[0]; if (!f) return;
    status.replaceChildren(note('Datei wird gelesen …', 'info'));
    try { await api('/api/releases/' + rid + '/verify/read?name=' + encodeURIComponent(f.name), 'POST', undefined, f); toast(f.name + ' eingelesen.'); verifyPage(rid); }
    catch (e) { status.replaceChildren(note(f.name + ': ' + e.message, 'bad')); }
  });
  const sealed = d.seals.length > 0;
  const seal = h('button', { type: 'button', class: 'btn p', text: 'Als Nachweis versiegeln', disabled: !sealed || !res.servers.length || !can('Autor'),
    title: !sealed ? 'Erst nach dem Go (versiegelte Fassung)' : !res.servers.length ? 'Zuerst Inventar nach dem Go-Live einlesen' : '',
    onclick: async () => { try { const s = await api('/api/releases/' + rid + '/verify/seal', 'POST'); toast('Soll/Ist versiegelt, Prüfwert ' + s.hash.slice(0, 12) + '…'); verifyPage(rid); } catch (e) { fail(e); } } });
  setPage(
    head('Soll/Ist nach dem Go-Live · ' + (r.customer || 'Ohne Kunde'), r.name, 'Vergleicht das Release mit dem Inventar der Server ab dem ' + dateCh(res.since) + '.', link('#/release/' + rid, 'Zum Cockpit')),
    h('section', { class: 'card stack' },
      h('div', { class: 'row wrap' }, h('strong', { class: 'grow', text: res.summary }), seal),
      res.rows.length ? h('div', { class: 'scroll' }, h('table', null,
        h('thead', null, h('tr', null, ...['Applikation / Update', 'Soll laut Release', 'Ist laut Inventar', 'Ergebnis'].map(t => h('th', { scope: 'col', text: t })))),
        h('tbody', null, ...res.rows.map(x => h('tr', null, h('td', null, h('strong', { text: x.name })), h('td', { text: x.soll }), h('td', { text: x.ist }),
          h('td', null, pill(x.result === 'info' ? (x.detail || 'Hinweis') : (VERIFY_RESULT[x.result] || [x.result])[0], (VERIFY_RESULT[x.result] || ['', ''])[1]),
            x.result !== 'info' && x.result !== 'ok' && x.detail ? h('div', { class: 'muted', text: x.detail }) : null))))))
        : h('p', { class: 'muted', text: 'Das Release nennt noch keine Applikation und kein Windows-Update.' }),
      h('p', { class: 'help', text: 'Soll: verknüpfte Applikationen und was die Einträge nennen, mit Zielversion, wenn ein Eintrag sie angibt («8.4.2 → 8.5.0»). Ist: neuestes Inventar jedes Servers ab dem Einführungstag. Mit einem Stand von vorher erkennt der Abgleich auch Änderungen, die in keinem Release stehen.' })),
    h('section', { class: 'card stack' }, h('h2', { class: 'mt0', text: 'Inventar nach dem Go-Live' }),
      res.servers.length ? h('ul', { class: 'plain' }, ...res.servers.map(s => h('li', null, h('strong', { text: s.computer || s.file }), h('span', { class: 'muted', text: ' · ' + s.role + ' · ' + s.day + ' · ' + s.file })))) :
        h('p', { class: 'muted', text: 'Noch kein Inventar dieses Kunden ab dem Einführungstag.' }),
      can('Autor') ? h('div', { class: 'dropzone' }, field('Inventar-Datei (JSON aus dem Inventar-Skript) hinzufügen', file)) : null, status),
    v.sealedChecks.length ? h('section', { class: 'card stack' }, h('h2', { class: 'mt0', text: 'Versiegelte Abgleiche' }),
      h('ul', { class: 'plain' }, ...v.sealedChecks.map(c => h('li', null, h('strong', { text: dt(c.ts) + ' · ' + c.user }), h('div', { class: 'muted', text: c.summary + ' · Prüfwert ' + c.hash.slice(0, 16) + '…' }))))) : null);
}

// Alles pro Kunde: Applikationen, Changes, Incidents und Problems (A Kundenseite, B Gruppieren, C Kunden-Cockpit)
const OV_TYPES = ['Alle', 'App', 'Change', 'Incident', 'Problem'];
const OV_PLURAL = { App: 'Apps', Change: 'Changes', Incident: 'Incidents', Problem: 'Problems' };
const OV_NONE = 'Ohne Kunde';
const OV_MAX = 300;
let ovState = { view: 'A', cust: '', type: 'Alle', onlyOpen: false, group: 'Kunde', closed: {} };

const ovDate = (iso) => /^\d{4}-\d{2}-\d{2}$/.test(iso || '') ? iso.split('-').reverse().join('.') : '';
const ovTag = (type) => h('span', { class: 'ovty ' + type.toLowerCase(), text: type });
const ovRow = (i, showCust) => h('li', { class: 'ovrow' },
  h('span', { class: 'ovnr', text: i.nr || '' }), ovTag(i.type),
  i.type === 'App' && i.id ? h('a', { class: 'ovtitle', href: '#/applikationen/' + i.id, text: i.title }) : h('span', { class: 'ovtitle', title: i.original || '', text: i.title || '–' }),
  h('span', { class: 'muted ovsub', text: showCust ? i.customer : ovDate(i.date) }),
  pill(i.status || '–', i.open ? 'tgt' : ''));
const ovList = (list, showCust) => h('ul', { class: 'ovlist' }, ...list.slice(0, OV_MAX).map(i => ovRow(i, showCust)),
  list.length > OV_MAX ? h('li', { class: 'muted ovmore', text: 'Die ersten ' + OV_MAX + ' von ' + list.length + ' angezeigt. Mit den Filtern eingrenzen.' }) : null);

function ovDownload(list) {
  // Texte aus Heat (Betreff, Organisation) stammen von Dritten: Ein Wert mit = + - @ oder Tab/CR am Anfang wäre in Excel eine Formel.
  const q = (v) => { let t = String(v ?? ''); if (/^[=+\-@\t\r]/.test(t)) t = "'" + t; return '"' + t.replace(/"/g, '""') + '"'; };
  const rows = [['Kunde', 'Art', 'Nummer', 'Titel', 'Original-Titel', 'Status', 'Datum', 'Offen']].concat(list.map(i =>
    [i.customer, i.type, i.nr, i.title, i.original, i.status, i.date, i.open ? 'ja' : 'nein']));
  const blob = new Blob(['﻿' + rows.map(r => r.map(q).join(';')).join('\r\n')], { type: 'text/csv;charset=utf-8' });
  const a = h('a', { href: URL.createObjectURL(blob), download: 'kunden-uebersicht.csv' });
  document.body.append(a); a.click(); a.remove();
}

async function customerOverviewPage(custArg) {
  const d = await api('/api/customer-view');
  if (custArg) { ovState.cust = decodeURIComponent(custArg); ovState.view = 'A'; }
  const items = d.items.map(i => ({ ...i, customer: i.customer || OV_NONE }));
  const nOpen = (n, type) => items.filter(i => i.customer === n && i.open && (!type || i.type === type)).length;
  const names = [...new Set([...d.customers, ...items.map(i => i.customer)])];
  names.sort((a, b) => nOpen(b, '') - nOpen(a, '') || a.localeCompare(b, 'de'));
  if (!names.includes(ovState.cust)) ovState.cust = names[0] || '';
  const body = h('div', { class: 'stack' });
  const again = () => draw();
  const chips = (list, cur, onPick, label) => h('div', { class: 'chips', role: 'group', 'aria-label': label }, ...list.map(([k, t]) =>
    h('button', { type: 'button', class: 'chip' + (cur === k ? ' on' : ''), 'aria-pressed': String(cur === k), text: t, onclick: () => { onPick(k); again(); } })));
  const typeChips = () => chips(OV_TYPES.map(t => [t, t === 'Alle' ? 'Alle' : OV_PLURAL[t]]), ovState.type, k => { ovState.type = k; }, 'Art');
  const openChip = () => h('button', { type: 'button', class: 'chip' + (ovState.onlyOpen ? ' on' : ''), 'aria-pressed': String(ovState.onlyOpen), text: 'Nur offene',
    onclick: () => { ovState.onlyOpen = !ovState.onlyOpen; again(); } });
  const filtered = (list) => list.filter(i => (ovState.type === 'Alle' || i.type === ovState.type) && (!ovState.onlyOpen || i.open));

  const viewA = () => {
    const mine = items.filter(i => i.customer === ovState.cust);
    const list = filtered(mine).sort((a, b) => (b.date || '').localeCompare(a.date || ''));
    const byMonth = new Map();
    for (const i of list) { const k = i.date ? i.date.slice(0, 7) : ''; if (!byMonth.has(k)) byMonth.set(k, []); byMonth.get(k).push(i); }
    const monthName = (k) => k ? new Date(k + '-01T00:00:00').toLocaleDateString('de-CH', { month: 'long', year: 'numeric' }) : 'Ohne Datum';
    const nav = h('ul', { class: 'custlist' }, ...names.map(n => h('li', null, h('button', { type: 'button', class: 'custrow' + (n === ovState.cust ? ' on' : ''), 'aria-current': n === ovState.cust ? 'true' : null,
      onclick: () => { ovState.cust = n; again(); } }, h('strong', { text: n }), h('span', { class: 'muted', text: nOpen(n, '') + ' offen' })))));
    const kpis = h('div', { class: 'ovkpis' }, ...['App', 'Change', 'Incident', 'Problem'].map(t => h('div', { class: 'ovkpi' },
      h('b', { text: String(nOpen(ovState.cust, t)) }), h('span', { text: ({ App: 'Apps mit offenem Update', Change: 'Changes offen', Incident: 'Incidents aktiv', Problem: 'Problems offen' })[t] }))));
    return h('div', { class: 'ovgrid' }, h('section', { class: 'card' }, h('h2', { class: 'mt0', text: 'Kunden' }), nav),
      h('div', { class: 'stack' },
        h('div', { class: 'row' }, h('h2', { class: 'mt0 grow', text: ovState.cust || 'Kein Kunde' }),
          h('button', { type: 'button', class: 'btn s', text: 'Als CSV (Excel)', onclick: () => ovDownload(list) }),
          ovState.cust !== OV_NONE ? h('a', { class: 'btn s', href: '#/kunden', text: 'Kundenkarte' }) : null),
        kpis, h('div', { class: 'row' }, typeChips(), h('span', { class: 'grow' }), openChip()),
        list.length ? [...byMonth].map(([k, l]) => h('section', { class: 'card ovmonth' }, h('h3', { class: 'mt0' }, monthName(k) + ' ', h('span', { class: 'cnt', text: String(l.length) })), ovList(l, false)))
          : h('p', { class: 'muted', text: 'Nichts gefunden. Filter lockern oder Export importieren.' })));
  };

  const viewB = () => {
    const list = filtered(items);
    const key = (i) => ovState.group === 'Kunde' ? i.customer : ovState.group === 'Art' ? OV_PLURAL[i.type] : (i.status || '–');
    const groups = new Map();
    for (const i of list) { const k = key(i); if (!groups.has(k)) groups.set(k, []); groups.get(k).push(i); }
    const ordered = [...groups].sort((a, b) => a[0].localeCompare(b[0], 'de'));
    return h('div', { class: 'stack' },
      h('div', { class: 'row' }, h('span', { class: 'ovlbl', text: 'Zeigen' }), typeChips(), h('span', { class: 'grow' }),
        h('span', { class: 'ovlbl', text: 'Gruppieren nach' }), chips([['Kunde', 'Kunde'], ['Art', 'Art'], ['Status', 'Status']], ovState.group, k => { ovState.group = k; }, 'Gruppieren'), openChip(),
        h('button', { type: 'button', class: 'btn s', text: 'Als CSV (Excel)', onclick: () => ovDownload(list) })),
      ordered.length ? h('section', { class: 'card ovgroups' }, ...ordered.map(([k, l]) => {
        const closed = !!ovState.closed[k];
        return h('div', null,
          h('button', { type: 'button', class: 'ovgh', 'aria-expanded': String(!closed), onclick: () => { ovState.closed[k] = !closed; again(); } },
            h('span', { text: closed ? '▸' : '▾' }), h('strong', { text: k }), h('span', { class: 'cnt', text: String(l.length) }), h('span', { class: 'grow' }),
            h('span', { class: 'muted', text: l.filter(i => i.open).length + ' offen' })),
          closed ? null : ovList(l, ovState.group !== 'Kunde'));
      })) : h('p', { class: 'muted', text: 'Nichts gefunden.' }));
  };

  const viewC = () => {
    const today = new Date().toISOString().slice(0, 10);
    const cards = names.map(n => {
      const c = (t) => nOpen(n, t);
      const level = c('Incident') > 0 ? 0 : (c('Change') + c('App') + c('Problem') > 0 ? 1 : 2);
      const next = d.releases.find(r => r.customer.toLowerCase() === n.toLowerCase() && r.planned >= today);
      const todo = items.filter(i => i.customer === n && i.open).sort((a, b) => ['Incident', 'Change', 'App', 'Problem'].indexOf(a.type) - ['Incident', 'Change', 'App', 'Problem'].indexOf(b.type)).slice(0, 3);
      return { n, level, next, todo, c };
    }).sort((a, b) => a.level - b.level || a.n.localeCompare(b.n, 'de'));
    return h('div', { class: 'stack' },
      h('p', { class: 'muted mt0', text: 'Nach Dringlichkeit sortiert: aktive Incidents zuerst, dann offene Changes, Updates und Problems.' }),
      h('div', { class: 'ovcards' }, ...cards.map(({ n, level, next, todo, c }) => h('section', { class: 'card stack' },
        h('div', { class: 'row' }, h('h3', { class: 'mt0 grow', text: n }), pill(['Dringend', 'Beobachten', 'Ruhig'][level], ['bad', 'warn', 'ok'][level])),
        h('div', { class: 'muted', text: next ? 'Nächstes Release: ' + next.name + ' am ' + ovDate(next.planned) : 'Kein Release geplant' }),
        h('div', { class: 'ovkpis small' }, ...[['App', 'Apps'], ['Change', 'Changes'], ['Incident', 'Incid.'], ['Problem', 'Probl.']].map(([t, l]) =>
          h('div', { class: 'ovkpi' }, h('b', { text: String(c(t)) }), h('span', { text: l })))),
        todo.length ? h('ul', { class: 'plain' }, ...todo.map(i => h('li', null, ovTag(i.type), ' ' + (i.nr ? i.nr + ': ' : '') + i.title))) : h('p', { class: 'muted', text: 'Nichts offen.' }),
        h('div', null, h('button', { type: 'button', class: 'btn s', text: 'Alles zu ' + n + ' öffnen', onclick: () => { ovState.cust = n; ovState.view = 'A'; again(); } }))))));
  };

  const draw = () => {
    const tabs = h('nav', { class: 'tabs', 'aria-label': 'Ansicht' }, ...[['A', 'Kundenseite'], ['B', 'Gruppieren'], ['C', 'Kunden-Cockpit']].map(([k, t]) =>
      h('button', { type: 'button', class: ovState.view === k ? 'on' : '', 'aria-pressed': String(ovState.view === k), text: t, onclick: () => { ovState.view = k; draw(); } })));
    body.replaceChildren(tabs, ovState.view === 'B' ? viewB() : ovState.view === 'C' ? viewC() : viewA());
  };
  setPage(head('Bibliothek', 'Alles pro Kunde', 'Applikationen, Changes, Incidents und Problems nach Kunde sortiert. Der Kunde eines Tickets kommt aus der Spalte Organization des Exports; ohne diese Angabe landet es unter «' + OV_NONE + '».'), body);
  draw();
}

// Kundenkartei
const WEEKDAYS = ['', 'Montag', 'Dienstag', 'Mittwoch', 'Donnerstag', 'Freitag', 'Samstag', 'Sonntag'];
const NTHS = [['', 'kein Rhythmus'], ['1', '1.'], ['2', '2.'], ['3', '3.'], ['4', '4.'], ['5', 'letzten']];

async function customersPage(id) {
  const list = await api('/api/customers');
  const sel = id || (list[0] && list[0].id);
  const nav = h('ul', { class: 'custlist' }, ...list.map(c => h('li', null, h('a', { class: 'custrow' + (c.id === sel ? ' on' : ''), href: '#/kunden/' + c.id, 'aria-current': c.id === sel ? 'page' : null },
    h('strong', { text: c.name }), h('span', { class: 'muted', text: c.open + ' offen · ' + c.apps + ' Apps' + (c.hasRhythm ? ' · Rhythmus' : '') })))));
  const add = can('Autor') ? h('form', { class: 'row', onsubmit: async ev => { ev.preventDefault();
    try { const r = await api('/api/customers', 'POST', { name: ev.target.elements.name.value }); location.hash = '#/kunden/' + r.id; } catch (e) { fail(e); } } },
    h('input', { name: 'name', placeholder: 'Neuer Kunde', 'aria-label': 'Name des neuen Kunden', required: true, class: 'grow' }), h('button', { class: 'btn s', text: 'Anlegen' })) : null;
  const detail = sel ? await customerDetail(sel) : h('div', { class: 'card' }, note('Noch keine Kunden. Kunden entstehen auch von selbst, sobald ein Release oder eine Applikation einen Kunden nennt.', 'info'));
  setPage(head('Bibliothek', 'Kundenkartei', 'Alles zu einem Kunden auf einer Karte: Kontakte, Freeze-Fenster, Rhythmus, feste Applikationen, Zuordnung im Ticket-System, Logo und Prüfer-Zugang.',
      h('a', { class: 'btn', href: '#/uebersicht', text: 'Alles pro Kunde' }),
      can('Autor') ? h('button', { type: 'button', class: 'btn', text: 'Importieren …', onclick: importCustomersDialog }) : null),
    h('div', { class: 'custgrid' }, h('aside', { class: 'card stack' }, nav, add), detail));
}

/** Kunde löschen: nur ohne Releases, Applikationen, Prüfer-Links und Inventar; sonst steht da, was noch dranhängt. */
function deleteCustomerDialog(id, s, c) {
  const u = c.usage, parts = [[u.releases, 'Releases', '#/'], [u.apps, 'Applikationen', '#/applikationen'], [u.links, 'Prüfer-Links'], [u.snapshots, 'Inventare']].filter(x => x[0] > 0);
  if (parts.length) {
    const d = assistDialog('«' + s.name + '» lässt sich nicht löschen',
      h('p', { text: 'Daran hängt noch:' }),
      h('ul', null, ...parts.map(x => h('li', null, h('strong', { text: x[0] + ' ' + x[1] }), x[2] ? h('span', null, ' · ', h('a', { href: x[2], text: 'ansehen', onclick: () => d.close() })) : null))),
      h('p', { class: 'muted', text: 'Erst Releases löschen oder archivieren und die Applikationen entfernen oder einem anderen Kunden zuordnen. Dann ist die Karte frei.' }),
      h('button', { type: 'button', class: 'btn', text: 'Schliessen', onclick: () => d.close() }));
    return;
  }
  const inp = h('input', { id: 'delcust', placeholder: s.name, autocomplete: 'off' });
  const ok = h('button', { type: 'button', class: 'btn p', text: 'Kunde löschen', disabled: true });
  inp.addEventListener('input', () => { ok.disabled = inp.value.trim() !== s.name; });
  const d = assistDialog('«' + s.name + '» endgültig löschen?',
    h('p', { text: 'Die Karte hat keine Releases, Applikationen, Prüfer-Links und kein Inventar. Gelöscht werden ' + s.contacts + ' Kontakte und ' + s.freezes + ' Freeze-Fenster dieses Kunden. Der Vorgang steht im Audit-Trail.' }),
    field('Zur Bestätigung den Namen eintippen', inp),
    h('div', { class: 'row' }, ok, h('button', { type: 'button', class: 'btn', text: 'Abbrechen', onclick: () => d.close() })));
  ok.addEventListener('click', async () => { try { await api('/api/customers/' + id, 'DELETE'); d.close(); toast('«' + s.name + '» gelöscht.'); location.hash = '#/kunden'; } catch (e) { fail(e); } });
  inp.focus();
}

/** Kunden und Kontakte aus Excel/CSV: Datei lesen, Spalten zuordnen, Vorschau, speichern. */
function importCustomersDialog() {
  const st = { read: null, tables: [], audience: 'it', pv: null };
  const body = h('div', { class: 'stack' });
  const d = assistDialog('Kunden und Kontakte importieren', body);
  const req = () => ({ file: st.read.file, defaultAudience: st.audience, tables: st.tables.filter(t => t.use).map(t => ({ name: t.name, header: t.header, rows: t.rows, lines: t.lines, mapping: t.mapping })) });
  const draw = () => {
    const file = h('input', { type: 'file', accept: '.xlsx,.csv', 'aria-label': 'Datei auswählen' });
    file.addEventListener('change', async () => {
      const f = file.files[0]; if (!f) return;
      body.replaceChildren(note('Datei wird gelesen …', 'info'));
      try {
        const r = await api('/api/customers/import/read?name=' + encodeURIComponent(f.name), 'POST', undefined, f);
        st.read = r; st.pv = null;
        st.tables = r.tables.map(t => ({ name: t.Name, header: t.Header, rows: t.Rows, lines: t.Lines, mapping: t.mapping.map(m => m.field), use: t.usable }));
      } catch (e) { st.read = null; draw(); body.prepend(note(f.name + ': ' + e.message, 'bad')); return; }
      draw();
    });
    const parts = [h('p', { class: 'muted', text: 'Erkannt werden die eigene Vorlage (Blätter «Kunden» und «Kontakte») und der Export «Customer Export» aus Ivanti. Bestehende Kunden werden ergänzt, nichts wird gelöscht.' }),
      h('div', { class: 'dropzone' }, field(st.read ? 'Andere Datei wählen' : 'Excel- oder CSV-Datei wählen', file))];
    if (st.read) {
      parts.push(h('p', null, h('strong', { text: st.read.file }), ' · ' + st.tables.length + (st.tables.length === 1 ? ' Tabelle' : ' Tabellen')));
      st.tables.forEach(t => {
        const use = h('input', { type: 'checkbox', checked: t.use, disabled: !t.mapping.includes('Kunde') && !t.use, onchange: ev => { t.use = ev.target.checked; st.pv = null; draw(); } });
        parts.push(h('section', { class: 'card stack' },
          h('label', { class: 'checkline' }, use, h('strong', { text: t.name }), h('span', { class: 'muted', text: ' · ' + t.rows.length + ' Zeilen' + (t.mapping.includes('Kunde') ? '' : ' · keine Spalte «Kunde» erkannt') })),
          t.use ? h('div', { class: 'stack tight' }, ...t.header.map((hd, i) => {
            const sel = h('select', { 'aria-label': 'Feld für Spalte ' + hd }, ...st.read.choices.map(c => h('option', { value: c, text: c, selected: c === t.mapping[i] })));
            sel.addEventListener('change', () => { t.mapping[i] = sel.value; st.pv = null; draw(); });
            return h('div', { class: 'row' }, h('span', { class: 'grow', text: hd || '(ohne Kopf)' }), h('span', { class: 'muted', text: (t.rows[0] && t.rows[0][i]) || '' }), sel);
          })) : null));
      });
      const aud = h('select', { 'aria-label': 'Zielgruppe für Zeilen ohne Angabe' }, ...st.read.audiences.map(a => h('option', { value: a.key, text: a.label, selected: a.key === st.audience })));
      aud.addEventListener('change', () => { st.audience = aud.value; st.pv = null; });
      parts.push(field('Zielgruppe für Kontakte ohne Angabe', aud));
      parts.push(h('div', { class: 'row' }, h('button', { type: 'button', class: 'btn', text: 'Vorschau', disabled: !st.tables.some(t => t.use), onclick: async () => {
        try { st.pv = await api('/api/customers/import/preview', 'POST', req()); draw(); } catch (e) { fail(e); } } })));
    }
    if (st.pv) {
      const p = st.pv, TONE = { 'Neu': 'ok', 'Geändert': 'warn', 'Unverändert': '', 'Fehler': 'bad' };
      parts.push(h('div', { class: 'row wrap' }, pill(p.newCustomers + ' neue Kunden', 'ok'), pill(p.changedCustomers + ' Kunden ergänzt', 'warn'), pill(p.newContacts + ' neue Kontakte', 'ok'),
        pill(p.changedContacts + ' Kontakte geändert', 'warn'), pill(p.unchanged + ' unverändert', ''), p.errors ? pill(p.errors + ' Fehler (werden übersprungen)', 'bad') : null));
      parts.push(h('div', { class: 'tablewrap' }, h('table', null,
        h('thead', null, h('tr', null, ...['Art', 'Status', 'Kunde', 'Kontakt', 'Hinweis'].map(x => h('th', { scope: 'col', text: x })))),
        h('tbody', null, ...p.rows.slice(0, 200).map(r => h('tr', null, h('td', { text: r.kind + (r.line ? ' (Zeile ' + r.line + ')' : '') }), h('td', null, pill(r.status, TONE[r.status] || '')), h('td', { text: r.customer }),
          h('td', { text: (r.name ? r.name + ' ' : '') + (r.email ? '<' + r.email + '>' : '') }), h('td', { class: 'muted', text: r.message || r.changes.join('; ') })))))));
      if (p.rows.length > 200) parts.push(h('p', { class: 'muted', text: 'Gezeigt werden die ersten 200 von ' + p.rows.length + ' Zeilen.' }));
      const n = p.newCustomers + p.changedCustomers + p.newContacts + p.changedContacts;
      parts.push(h('div', { class: 'row' }, h('button', { type: 'button', class: 'btn p', text: 'Importieren (' + n + ' Änderungen)', disabled: !n, onclick: async () => {
        try { await api('/api/customers/import/commit', 'POST', req()); d.close(); toast('Import gespeichert.'); customersPage(); } catch (e) { fail(e); } } }),
        h('button', { type: 'button', class: 'btn', text: 'Abbrechen', onclick: () => d.close() })));
    }
    body.replaceChildren(...parts);
  };
  draw();
}

async function customerDetail(id) {
  const c = await api('/api/customers/' + id);
  const s = c.summary;
  const reload = () => customersPage(id);
  const author = can('Autor');
  // Stammdaten und Rhythmus
  const f = h('form', { class: 'stack', onsubmit: async ev => { ev.preventDefault(); const e = ev.target.elements;
    try { await api('/api/customers/' + id, 'PUT', { shortName: e.shortName.value, heatNames: e.heatNames.value, notes: e.notes.value,
      rhythmNth: Number(e.nth.value || 0), rhythmWeekday: e.nth.value ? Number(e.wd.value || 0) : 0, rhythmLead: Number(e.lead.value || 21),
      announce: [...ev.target.querySelectorAll('input[name=ann]:checked')].map(x => Number(x.value)) });
      toast('Kundenkartei gespeichert.'); reload(); } catch (err) { fail(err); } } },
    h('div', { class: 'row wrap' },
      h('div', { class: 'grow' }, field('Kurzname (für Release-Namen)', h('input', { name: 'shortName', value: s.shortName, placeholder: s.name.replace(/\s+(AG|SA|GmbH)$/i, '') }))),
      h('div', { class: 'grow' }, field('So heisst der Kunde im Ticket-System (mit Komma trennen)', h('input', { name: 'heatNames', value: c.heatNames, placeholder: 'z. B. MUBA, Musterbank' })))),
    h('fieldset', { class: 'stack tight plainset' }, h('legend', { class: 'kicker', text: 'Release-Rhythmus' }),
      h('div', { class: 'row wrap' }, h('span', { text: 'Jeden' }),
        h('select', { name: 'nth', 'aria-label': 'Woche im Monat' }, ...NTHS.map(([v, t]) => h('option', { value: v, text: t, selected: String(c.rhythmNth || '') === v }))),
        h('select', { name: 'wd', 'aria-label': 'Wochentag' }, ...WEEKDAYS.map((t, i) => h('option', { value: i ? String(i) : '', text: t || 'Wochentag', selected: c.rhythmWeekday === i && i > 0 }))),
        h('span', { text: 'im Monat, Release' }), h('input', { name: 'lead', type: 'number', min: '1', max: '90', value: String(c.rhythmLead || 21), class: 'num', 'aria-label': 'Vorlauf in Tagen' }),
        h('span', { text: 'Tage vorher anlegen.' })),
      h('p', { class: 'help', text: s.hasRhythm ? 'Nächste Termine: ' + c.upcoming.map(dateCh).join(', ') + '. Das nächste Release legt der Autopilot am ' + dateCh(s.createOn) + ' an und stellt den Entwurf zusammen.' : 'Mit Rhythmus legt die App jedes Release selbst an, verknüpft «Immer dabei», übernimmt die Kontakte und startet den Autopiloten.' }),
      h('div', { class: 'row wrap' }, h('span', { text: 'Vorankündigung an die Empfänger:' }), ...c.announceChoices.map(n => h('label', { class: 'checkline' },
        h('input', { type: 'checkbox', name: 'ann', value: String(n), checked: c.announce.includes(n) }), n + (n === 1 ? ' Tag vorher' : ' Tage vorher'))))),
    field('Notizen', h('textarea', { name: 'notes', rows: '2', text: c.notes })),
    author ? h('div', null, h('button', { class: 'btn p', text: 'Speichern' })) : null);
  // Kontakte
  const contactForm = author ? h('form', { class: 'row wrap', onsubmit: async ev => { ev.preventDefault(); const e = ev.target.elements;
    try { await api('/api/customers/' + id + '/contacts', 'POST', { name: e.cn.value, email: e.ce.value, audience: e.ca.value, role: e.cr.value }); reload(); } catch (err) { fail(err); } } },
    h('input', { name: 'cn', placeholder: 'Name', 'aria-label': 'Name', required: true, class: 'grow' }), h('input', { name: 'ce', type: 'email', placeholder: 'E-Mail', 'aria-label': 'E-Mail', required: true, class: 'grow' }),
    h('select', { name: 'ca', 'aria-label': 'Zielgruppe' }, h('option', { value: 'fach', text: 'Fachbereich' }), h('option', { value: 'it', text: 'IT-Betrieb' }), h('option', { value: 'mgmt', text: 'Management' })),
    h('input', { name: 'cr', placeholder: 'Rolle (freiwillig)', 'aria-label': 'Rolle' }), h('button', { class: 'btn s', text: 'Hinzufügen' })) : null;
  // Freeze-Fenster nur für diesen Kunden (Administratoren)
  const freezeForm = can('Administrator') ? h('form', { class: 'row wrap', onsubmit: async ev => { ev.preventDefault(); const e = ev.target.elements;
    try { await api('/api/freezes', 'POST', { name: e.fn.value, start: e.fs.value, end: e.fe.value, customer: s.name }); reload(); } catch (err) { fail(err); } } },
    h('input', { name: 'fn', placeholder: 'z. B. Jahresabschluss', 'aria-label': 'Name des Freeze-Fensters', required: true, class: 'grow' }),
    h('input', { name: 'fs', type: 'date', 'aria-label': 'Beginn', required: true }), h('input', { name: 'fe', type: 'date', 'aria-label': 'Ende', required: true }),
    h('button', { class: 'btn s', text: 'Nur für diesen Kunden' })) : null;
  // Logo
  const logoIn = h('input', { type: 'file', accept: 'image/png,image/jpeg', 'aria-label': 'Logo wählen' });
  logoIn.addEventListener('change', () => { const file = logoIn.files[0]; if (!file) return; const rd = new FileReader();
    rd.onload = async () => { try { await api('/api/customers/' + id + '/logo', 'PUT', { logo: rd.result }); toast('Logo gespeichert. Es erscheint oben rechts im PDF.'); reload(); } catch (e) { fail(e); } };
    rd.readAsDataURL(file); });
  const rename = async () => { const n = await uiAsk('Kunde umbenennen', 'Neuer Name', { text: 'Der Name wird in allen Releases, Applikationen und Prüfer-Links angepasst; versiegelte Fassungen behalten den alten Namen.', value: s.name, ok: 'Umbenennen' });
    if (!n || n === s.name) return; try { await api('/api/customers/' + id + '/name', 'PUT', { name: n }); toast('Umbenannt.'); reload(); } catch (e) { fail(e); } };
  const section = (title, count, ...kids) => h('section', { class: 'card stack' }, h('div', { class: 'row' }, h('h2', { class: 'grow mt0', text: title }), count !== null ? h('span', { class: 'cnt', text: String(count) }) : null), ...kids);
  return h('div', { class: 'stack' },
    h('section', { class: 'card stack' },
      h('div', { class: 'row wrap' }, c.logo ? h('img', { class: 'custlogo', src: c.logo, alt: 'Logo ' + s.name }) : null,
        h('div', { class: 'grow' }, h('div', { class: 'kicker', text: 'Kunde' }), h('h2', { class: 'mt0 big', text: s.name }),
          h('div', { class: 'muted', text: s.releases + ' Releases · ' + s.apps + ' Applikationen · ' + s.recurring + ' immer dabei · ' + s.contacts + ' Kontakte' + (c.updatedBy ? ' · zuletzt geändert von ' + c.updatedBy : '') })),
        can('Administrator') ? h('button', { type: 'button', class: 'btn s', text: 'Umbenennen …', onclick: rename }) : null,
        can('Administrator') ? h('button', { type: 'button', class: 'btn s', text: 'Löschen …', onclick: () => deleteCustomerDialog(id, s, c) }) : null,
        link('#/zeitleiste', 'Zeitleiste')),
      f),
    section('Kontakte und Empfänger', c.contacts.length,
      h('p', { class: 'help', text: 'Neue Releases dieses Kunden bekommen diese Personen als Empfänger, je mit ihrer Fassung.' }),
      c.contacts.length ? h('ul', { class: 'frows' }, ...c.contacts.map(k => h('li', { class: 'frow' },
        h('div', { class: 'fmain' }, h('strong', { text: k.name }), h('div', { class: 'muted fmeta', text: k.email + (k.role ? ' · ' + k.role : '') })), pill(k.audienceLabel, 'tgt'),
        author ? h('button', { type: 'button', class: 'fx', 'aria-label': k.name + ' entfernen', text: '×', onclick: async () => { try { await api('/api/customer-contacts/' + k.id, 'DELETE'); reload(); } catch (e) { fail(e); } } }) : null)))
        : h('p', { class: 'muted', text: 'Noch keine Kontakte.' }), contactForm),
    h('div', { class: 'cockpit three' },
      section('Feste Applikationen', c.apps.filter(a => a.recurring).length,
        c.apps.length ? h('ul', { class: 'frows' }, ...c.apps.filter(a => a.status === 'Aktiv').map(a => h('li', { class: 'frow app' },
          h('label', { class: 'checkline grow' }, h('input', { type: 'checkbox', checked: a.recurring, disabled: !author, onchange: async ev => {
            try { await api('/api/apps/' + a.id + '/recurring', 'PUT', { recurring: ev.target.checked }); } catch (e) { ev.target.checked = !ev.target.checked; fail(e); } } }),
            h('a', { href: '#/applikationen/' + a.id, text: a.name }), a.version ? h('span', { class: 'muted', text: ' ' + a.version }) : null))))
          : h('p', { class: 'muted', text: 'Noch keine Applikationen.' }),
        h('p', { class: 'help', text: 'Angehakt = «Immer dabei»: kommt in jedes neue Release dieses Kunden.' })),
      section('Freeze-Fenster', c.freezes.length,
        c.freezes.length ? h('ul', { class: 'plain' }, ...c.freezes.map(z => h('li', null, h('strong', { text: z.name }), h('span', { class: 'muted', text: ' ' + dateCh(z.start) + ' bis ' + dateCh(z.end) + (z.own ? ' · nur dieser Kunde' : ' · alle Kunden') }),
          can('Administrator') && z.own ? h('button', { type: 'button', class: 'fx', 'aria-label': z.name + ' entfernen', text: '×', onclick: async () => { try { await api('/api/freezes/' + z.id, 'DELETE'); reload(); } catch (e) { fail(e); } } }) : null)))
          : h('p', { class: 'muted', text: 'Keine Freeze-Fenster.' }), freezeForm),
      section('Prüfer-Zugang', c.links.filter(l => l.active).length,
        c.links.length ? h('ul', { class: 'plain' }, ...c.links.map(l => h('li', null, h('strong', { text: l.name }), h('span', { class: 'muted', text: l.active ? ' · gültig bis ' + dt(l.expires) : ' · abgelaufen oder widerrufen' }))))
          : h('p', { class: 'muted', text: 'Kein Lese-Link für externe Prüfer.' }),
        h('p', { class: 'help', text: 'Neue Links erstellen Administratoren im Prüfer-Modus eines Release dieses Kunden.' }))),
    h('div', { class: 'cockpit three' },
      section('Ticket-System und Inventar', null,
        h('p', { class: 'help', text: c.heatNames ? 'Der Autopilot ordnet Tickets mit «' + c.heatNames + '» in der Spalte Kunde oder Firma diesem Kunden zu.' : 'Ohne Namen im Ticket-System erkennt der Autopilot den Kunden an seinem Namen oder an seinen Applikationen im Ticket.' }),
        c.snapshots.length ? h('ul', { class: 'plain' }, ...c.snapshots.map(x => h('li', { class: 'muted', text: (x.computer || x.file) + ' · ' + dt(x.readAt) }))) : h('p', { class: 'muted', text: 'Noch kein Inventar gespeichert.' }),
        link('#/applikationen/inventar', 'Inventar einlesen')),
      section('Logo für das PDF', null,
        c.logo ? h('img', { class: 'custlogo big', src: c.logo, alt: 'Logo ' + s.name }) : h('p', { class: 'muted', text: 'Kein Logo.' }),
        author ? h('div', { class: 'dropzone' }, field('PNG ohne Transparenz oder JPEG, höchstens 300 KB', logoIn)) : null,
        author && c.logo ? h('button', { type: 'button', class: 'btn s', text: 'Logo entfernen', onclick: async () => { try { await api('/api/customers/' + id + '/logo', 'PUT', { logo: '' }); reload(); } catch (e) { fail(e); } } }) : null),
      section('Letzte Releases', s.releases,
        c.releases.length ? h('ul', { class: 'plain' }, ...c.releases.map(x => h('li', null, h('a', { href: '#/release/' + x.id, text: x.name }), h('span', { class: 'muted', text: ' · ' + dateCh(x.planned) + ' · ' + relStatus(x.status) + (x.archived ? ' · archiviert' : '') }))))
          : h('p', { class: 'muted', text: 'Noch keine Releases.' }))));
}

route();
