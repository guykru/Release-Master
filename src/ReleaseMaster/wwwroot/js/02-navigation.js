// Release Master, Oberfläche: Zustand, Seitenleiste, route() und Anwesenheit.
// Teil von index.html; alle Dateien teilen sich den globalen Bereich und laden in der Reihenfolge der Nummern.
'use strict';

// ---------- Zustand und Navigation ----------
let me = null, authStatus = null, cleanup = [];
// Seiten mit ungespeicherten Eingaben setzen hier eine Rückfrage: false hält die Person auf der Seite.
let leaveGuard = null;
const main = () => document.getElementById('main');

// Meldungen (toast), die noch stehen, bleiben über den Seitenaufbau hinweg: Viele Aktionen melden etwas und zeichnen die Seite gleich neu.
function setPage(...nodes) {
  const toasts = [...main().children].filter(n => n.dataset && n.dataset.toast);
  main().replaceChildren(...toasts.concat([areaTabs()], nodes.flat()).filter(n => n !== null && n !== undefined && n !== false)); window.scrollTo(0, 0);
}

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
    ['#/archiv', 'Archiv', () => '#/archiv'],
    ['#/kennzahlen', 'Kennzahlen', () => '#/kennzahlen', canKpi]],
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
    // Zuerst fragen: Nach dem Abmelden liesse sich ein ungespeicherter Eintrag nicht mehr retten.
    if (!await mayLeave()) return;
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


async function route() {
  const seq = ++navSeq;
  cleanup.forEach(f => { try { f(); } catch { /* egal */ } }); cleanup = [];
  leaveGuard = null;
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
      try { await page(...args); } catch (e) { if (!(e instanceof ApiError) && !e.stale) { console.error(e); reportError(e, 'Seite ' + active); } fail(e); }
      if (seq !== navSeq) return;
      tipsAfterRoute();
      return;
    }
  }
  renderTop(); setPage(note('Diese Seite gibt es nicht.'));
}
// Vor dem Wechsel fragt die Seite nach (z. B. ungespeicherter Eintrag). Bei «bleiben» geht die Adresse zurück.
let shownHash = location.hash, revertingHash = false, askingLeave = false;
// Adresse ohne Seitenwechsel setzen. Nur wenn sie sich wirklich ändert: Sonst käme kein Ereignis, und der nächste echte
// Wechsel würde verschluckt.
const setHashQuietly = (hash) => { if (location.hash !== hash) { revertingHash = true; location.hash = hash; } };
// Darf die Seite verlassen werden? Fragt die Seite (z. B. ungespeicherter Eintrag), wenn sie das wünscht.
async function mayLeave() {
  const guard = leaveGuard;
  if (!guard) return true;
  if (askingLeave) return false;
  askingLeave = true;
  try { return await guard(); } catch { return true; } finally { askingLeave = false; }
}
// Dieselbe Seite neu aufbauen (nach einer Ein-Klick-Aktion von Assistent oder Autopilot), aber nicht über ungespeicherte Eingaben hinweg.
async function reroute() { if (await mayLeave()) route(); }
window.addEventListener('hashchange', async () => {
  if (revertingHash) { revertingHash = false; return; }
  // Während die Rückfrage offen ist (z. B. Browser-Zurück): Die Seite bleibt stehen, bis sie beantwortet ist.
  if (askingLeave) { setHashQuietly(shownHash); return; }
  if (leaveGuard && location.hash !== shownHash) {
    const target = location.hash;
    if (!await mayLeave()) { setHashQuietly(shownHash); return; }
    setHashQuietly(target);
  }
  shownHash = location.hash;
  route();
});
// Ein Klick, dessen Fehler niemand abfängt, soll nicht wirkungslos bleiben.
window.addEventListener('unhandledrejection', ev => { if (ev.reason && ev.reason.stale) { ev.preventDefault(); return; } reportError(ev.reason, 'unhandledrejection'); fail(ev.reason || new Error('Unbekannter Fehler')); });
// Skriptfehler zusätzlich ans Serverprotokoll melden (nicht Antworten des Servers: die stehen dort schon). Je Seitenaufruf
// höchstens 10 verschiedene, damit eine Schleife das Protokoll nicht füllt. Ohne Anmeldung wird nichts gemeldet.
const reportedErrors = new Set();
function reportError(e, source) {
  try {
    if (!e || e.stale || e instanceof ApiError || !me) return;
    const message = String((e && e.message) || e).slice(0, 500);
    if (!message || reportedErrors.has(message) || reportedErrors.size >= 10) return;
    reportedErrors.add(message);
    fetch('/api/client-error', { method: 'POST', keepalive: true, headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ message, stack: String(e.stack || '').slice(0, 4000), page: location.hash.slice(0, 200), source: (source || '').slice(0, 300) }) })
      .catch(() => { /* still: Melden darf nie selbst einen Fehler zeigen */ });
  } catch { /* still */ }
}
window.addEventListener('error', ev => reportError(ev.error || new Error(ev.message), ev.filename ? ev.filename.replace(location.origin, '') + ':' + ev.lineno + ':' + ev.colno : 'window.onerror'));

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
