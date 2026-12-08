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

async function api(url, method, body, raw) {
  const opt = { method: method || 'GET', headers: {} };
  if (raw) { opt.body = raw; opt.headers['Content-Type'] = 'application/octet-stream'; }
  else if (body !== undefined) { opt.body = JSON.stringify(body); opt.headers['Content-Type'] = 'application/json'; }
  const r = await fetch(url, opt);
  const text = await r.text();
  let data = null;
  try { data = text ? JSON.parse(text) : null; } catch { data = text; }
  if (r.status === 401 && !url.startsWith('/api/auth') && !url.startsWith('/api/setup')) { me = null; route(); throw new ApiError(401, 'Bitte anmelden.'); }
  if (!r.ok) throw new ApiError(r.status, typeof data === 'string' ? data : (data && (data.message || data.title)) || 'Fehler ' + r.status, data);
  return data;
}

function h(tag, attrs, ...kids) {
  const e = document.createElement(tag);
  for (const [k, v] of Object.entries(attrs || {})) {
    if (v === undefined || v === null || v === false) continue;
    if (k === 'class') e.className = v;
    else if (k === 'text') e.textContent = v;
    else if (k.startsWith('on')) e.addEventListener(k.slice(2), v);
    else if (k === 'value') e.value = v;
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
const ICON_GEAR = ['c:12,12,3', 'M19.4 15a1.7 1.7 0 0 0 .3 1.8l.1.1a2 2 0 1 1-2.8 2.8l-.1-.1a1.7 1.7 0 0 0-1.8-.3 1.7 1.7 0 0 0-1 1.5V21a2 2 0 1 1-4 0v-.1a1.7 1.7 0 0 0-1.1-1.5 1.7 1.7 0 0 0-1.8.3l-.1.1a2 2 0 1 1-2.8-2.8l.1-.1a1.7 1.7 0 0 0 .3-1.8 1.7 1.7 0 0 0-1.5-1H3a2 2 0 1 1 0-4h.1a1.7 1.7 0 0 0 1.5-1.1 1.7 1.7 0 0 0-.3-1.8l-.1-.1a2 2 0 1 1 2.8-2.8l.1.1a1.7 1.7 0 0 0 1.8.3H9a1.7 1.7 0 0 0 1-1.5V3a2 2 0 1 1 4 0v.1a1.7 1.7 0 0 0 1 1.5 1.7 1.7 0 0 0 1.8-.3l.1-.1a2 2 0 1 1 2.8 2.8l-.1.1a1.7 1.7 0 0 0-.3 1.8V9a1.7 1.7 0 0 0 1.5 1H21a2 2 0 1 1 0 4h-.1a1.7 1.7 0 0 0-1.5 1z'];

const pill = (text, cls) => h('span', { class: 'pill ' + (cls || ''), text });
const catPill = (c) => pill(c, 'c-' + (c || '').split(' ')[0]);
const riskPill = (r) => pill('Risiko ' + r, 'r-' + r);
const statusPill = (s) => pill(s, 's-' + (s || '').split(' ').pop());
const dt = (iso) => iso ? new Date(iso).toLocaleString('de-CH', { dateStyle: 'short', timeStyle: 'short' }) : '';
const dateCh = (d) => d ? d.split('-').reverse().join('.') : '';
const initials = (name) => name.split(/[\s.@-]+/).filter(Boolean).map(w => w[0]).join('').slice(0, 2).toUpperCase();
const can = (role) => !!me && me.roles.includes(role);
const field = (label, input) => h('label', { class: 'f' }, label, input);
const select = (opts, value, extra) => h('select', extra || {}, ...[''].concat(opts).map(o => h('option', { value: o, text: o || 'Bitte wählen', selected: o === (value || '') })));
const head = (kicker, title, sub, ...actions) => h('div', { class: 'head' },
  h('div', null, kicker ? h('div', { class: 'kicker', text: kicker }) : null, h('h1', { text: title }), sub ? h('p', { class: 'sub', text: sub }) : null),
  h('div', { class: 'row noprint' }, ...actions));
const link = (href, text, primary) => h('a', { class: 'btn' + (primary ? ' p' : ''), href, text });
function note(msg, kind) { return h('div', { class: 'msg ' + (kind || 'warn'), role: 'status', text: msg }); }
function fail(e) { if (e.status !== 401) toast(e.message || String(e), 'bad'); }
function toast(msg, kind) {
  const m = note(msg, kind || 'ok'); m.classList.add('noprint');
  document.getElementById('main').prepend(m); setTimeout(() => m.remove(), 6000);
}

// ---------- Zustand und Navigation ----------
let me = null, authStatus = null, cleanup = [];
const main = () => document.getElementById('main');

function setPage(...nodes) { main().replaceChildren(...nodes); window.scrollTo(0, 0); }

/** Logo und Name in der Kopfzeile. */
function brand() {
  return h('div', { class: 'brand' }, h('img', { src: 'logo-negativ.svg', alt: '', width: 30, height: 30 }), 'Release Master');
}

function renderTop(active) {
  const top = document.getElementById('top');
  if (!me) { top.replaceChildren(h('div', { class: 'in' }, brand())); return; }
  const nav = [['#/', 'Übersicht'], ['#/zeitleiste', 'Zeitleiste'], ['#/import', 'Import'], ['#/archiv', 'Archiv'], ['#/audit', 'Audit-Trail']];
  top.replaceChildren(h('div', { class: 'in' },
    brand(),
    h('nav', { class: 'main', 'aria-label': 'Hauptnavigation' }, ...nav.map(([href, t]) => h('a', { href, text: t, class: active === href ? 'on' : '' }))),
    h('div', { class: 'tools' },
      h('a', { class: 'icon' + (active === '#/hilfe' ? ' on' : ''), href: '#/hilfe', 'aria-label': 'Anleitung', title: 'Anleitung' }, svg(ICON_INFO)),
      can('Administrator') ? h('a', { class: 'icon' + (active === '#/einstellungen' ? ' on' : ''), href: '#/einstellungen', 'aria-label': 'Einstellungen', title: 'Einstellungen' }, svg(ICON_GEAR)) : null,
      h('div', { class: 'who' }, h('strong', { text: me.display }), h('br'), me.roles.join(', ') || 'keine Rolle', ' · ',
        me.canChangePassword ? h('a', { href: '#/konto', class: 'linkbtn', text: 'Konto' }) : null, me.canChangePassword ? ' · ' : null,
        h('button', { class: 'linkbtn', type: 'button', text: 'Abmelden', onclick: async () => { await api('/api/auth/logout', 'POST'); me = null; location.hash = '#/'; route(); } })))));
}

const routes = [
  [/^#?\/?$/, '#/', overview],
  [/^#\/board\/(\d+)$/, '#/', board],
  [/^#\/eintrag\/(\d+)$/, '#/', entryPage],
  [/^#\/pruefung\/(\d+)$/, '#/', checkPage],
  [/^#\/diff\/(\d+)$/, '#/', diffPage],
  [/^#\/zielgruppen\/(\d+)$/, '#/', audiencePage],
  [/^#\/zeitleiste$/, '#/zeitleiste', timelinePage],
  [/^#\/import$/, '#/import', importPage],
  [/^#\/archiv$/, '#/archiv', archivePage],
  [/^#\/audit$/, '#/audit', auditPage],
  [/^#\/einstellungen$/, '#/einstellungen', settingsPage],
  [/^#\/hilfe$/, '#/hilfe', helpPage],
  [/^#\/konto$/, '', accountPage],
];

async function route() {
  cleanup.forEach(f => { try { f(); } catch { /* egal */ } }); cleanup = [];
  if (!me) {
    try { me = await api('/api/auth/me'); } catch { me = null; }
    if (!me) { authStatus = await api('/api/auth/status'); renderTop(); return loginPage(); }
  }
  const hash = location.hash || '#/';
  for (const [re, active, page] of routes) {
    const m = hash.match(re);
    if (m) { renderTop(active); try { await page(...m.slice(1).map(Number)); } catch (e) { fail(e); } return; }
  }
  renderTop(); setPage(note('Diese Seite gibt es nicht.'));
}
window.addEventListener('hashchange', route);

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
  await tick();
  const t = setInterval(tick, 15000); cleanup.push(() => clearInterval(t));
}

// ---------- Anmeldung ----------
function loginPage() {
  const err = h('div');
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
      field('Code für die Einrichtung (nur von einem anderen Rechner aus nötig)', code),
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
  const login = h('input', { autocomplete: 'username', required: true });
  const pw = h('input', { type: 'password', autocomplete: 'current-password', required: true });
  setPage(h('form', { class: 'card stack login', onsubmit: async ev => { ev.preventDefault();
    try { await api('/api/auth/login', 'POST', { login: login.value, password: pw.value }); me = null; route(); }
    catch (e) { err.replaceChildren(note(e.message, 'bad')); } } },
    h('h1', { text: 'Anmelden' }), field('Benutzername', login), field('Passwort', pw), err, h('button', { class: 'btn p', text: 'Anmelden' })));
  login.focus();
}

function accountPage() {
  const cur = h('input', { type: 'password', autocomplete: 'current-password' });
  const nw = h('input', { type: 'password', autocomplete: 'new-password', minlength: '12' });
  setPage(head('', 'Konto', me.display + ' · ' + me.login), h('form', { class: 'card stack', onsubmit: async ev => { ev.preventDefault();
    try { await api('/api/auth/password', 'POST', { current: cur.value, new: nw.value }); toast('Passwort geändert.'); cur.value = nw.value = ''; } catch (e) { fail(e); } } },
    h('h2', { text: 'Passwort ändern' }), field('Bisheriges Passwort', cur), field('Neues Passwort (mindestens 12 Zeichen)', nw), h('div', null, h('button', { class: 'btn p', text: 'Speichern' }))));
}

// ---------- Übersicht ----------
let overviewFilter = 'Alle';
async function overview() {
  const rels = await api('/api/releases');
  const filters = ['Alle', 'Entwurf', 'In Prüfung', 'Freigegeben'];
  const body = h('tbody');
  const draw = () => {
    body.replaceChildren(...rels.filter(r => overviewFilter === 'Alle' || r.status === overviewFilter).map(r => h('tr', null,
      h('td', null, h('a', { href: '#/board/' + r.id, text: r.name })), h('td', { text: r.customer }), h('td', { text: r.version }),
      h('td', null, statusPill(r.status)), h('td', null, r.entries ? riskPill(r.risk) : '–'), h('td', { text: r.entries }),
      h('td', { text: r.gaps ? r.gaps + ' offen' : (r.entries ? 'vollständig' : '–') }), h('td', { text: dateCh(r.planned) }))));
    if (!body.children.length) body.append(h('tr', null, h('td', { colspan: '8', class: 'muted', text: rels.length ? 'Keine Releases mit diesem Status.' : 'Noch keine Releases. Legen Sie oben das erste an.' })));
    chips.replaceChildren(...filters.map(f => h('button', { type: 'button', class: 'chip' + (f === overviewFilter ? ' on' : ''), text: f, 'aria-pressed': String(f === overviewFilter), onclick: () => { overviewFilter = f; draw(); } })));
  };
  const chips = h('div', { class: 'chips' });
  const form = can('Autor') ? h('form', { class: 'card row', onsubmit: async ev => { ev.preventDefault(); const f = new FormData(ev.target);
    try { const r = await api('/api/releases', 'POST', { name: f.get('name'), customer: f.get('customer'), planned: f.get('planned') }); location.hash = '#/board/' + r.id; } catch (e) { fail(e); } } },
    h('div', { class: 'grow' }, field('Neues Release', h('input', { name: 'name', placeholder: 'z. B. Kernbankenplattform 2027.01', required: true }))),
    h('div', { class: 'grow' }, field('Kunde', h('input', { name: 'customer', placeholder: 'z. B. Musterbank AG' }))),
    field('Einführung', h('input', { name: 'planned', type: 'date' })), h('button', { class: 'btn p', text: 'Release anlegen' })) : null;
  setPage(head('', 'Release Notes', 'Alle Releases an einem Ort, statt Word- und PDF-Dateien per E-Mail.', can('Autor') ? link('#/import', 'Dateien einspielen') : null),
    h('div', { class: 'tiles' }, ...['Entwurf', 'In Prüfung', 'Freigegeben'].map(s => h('div', { class: 'card tile' }, h('div', { class: 'kicker', text: s }), h('div', { class: 'n', text: rels.filter(r => r.status === s).length })))),
    form,
    h('div', { class: 'card stack' }, h('div', { class: 'row' }, h('span', { class: 'kicker', text: 'Status' }), chips),
      h('div', { class: 'scroll' }, h('table', null, h('thead', null, h('tr', null, ...['Release', 'Kunde', 'Version', 'Status', 'Risiko', 'Einträge', 'Vollständigkeit', 'Einführung'].map(t => h('th', { text: t })))), body))));
  draw();
}

// ---------- Board ----------
async function board(rid) {
  const data = await api('/api/releases/' + rid);
  const r = data.release, entries = data.entries;
  const high = entries.filter(e => e.risk === 'Hoch').length, complete = entries.filter(e => !e.gaps.length).length;
  const pres = h('div', { class: 'row muted', role: 'status' });
  const move = async (e, status) => {
    try { await api('/api/entries/' + e.id + '/move', 'POST', { status }); board(rid); }
    catch (x) {
      if (x.status === 403 && data.authorRule === 'Mit Begründung' && status === 'Freigegeben') {
        const reason = prompt('Sie haben an diesem Eintrag mitgeschrieben. Warum geben Sie trotzdem selbst frei? (mindestens 10 Zeichen, steht im Audit-Trail)');
        if (!reason) return;
        try { await api('/api/entries/' + e.id + '/move', 'POST', { status, reason }); board(rid); } catch (y) { fail(y); }
      } else fail(x);
    }
  };
  const card = (e) => {
    const i = STATUSES.indexOf(e.status);
    return h('article', { class: 'kcard' },
      h('div', { class: 'row' }, catPill(e.category), e.reference ? h('span', { class: 'muted', text: 'Heat ' + e.reference }) : null),
      h('a', { class: 't', href: '#/eintrag/' + e.id, text: e.title || '(ohne Titel)' }),
      h('div', { class: 'meta' }, h('span', { class: 'row' }, h('span', { class: 'dot d-' + e.risk, 'aria-hidden': 'true' }), 'Risiko ' + e.risk),
        h('span', { text: 'Vollständig ' + (4 - e.gaps.length) + '/4' }), h('span', { text: e.comments + ' Kommentare' })),
      e.gaps.length ? h('div', { class: 'gap', text: 'Fehlt: ' + e.gaps.join(', ') }) : null,
      e.lockedBy ? h('div', { class: 'lockinfo', text: e.lockedBy + ' bearbeitet diesen Eintrag gerade.' }) : null,
      h('div', { class: 'row' },
        i > 0 ? h('button', { type: 'button', class: 'btn s', text: 'Zurück', onclick: () => move(e, STATUSES[i - 1]) }) : null,
        i < 2 ? h('button', { type: 'button', class: 'btn s', text: i === 0 ? 'Zur Prüfung' : 'Freigeben', disabled: i === 1 && e.gaps.length > 0,
          title: i === 1 && e.gaps.length ? 'Erst vollständig, dann freigeben' : '', onclick: () => move(e, STATUSES[i + 1]) }) : null));
  };
  const add = async () => { try { const x = await api('/api/releases/' + rid + '/entries', 'POST', { category: 'Neu', title: 'Neuer Eintrag' }); location.hash = '#/eintrag/' + x.id; } catch (e) { fail(e); } };
  setPage(head(r.customer + ' · ' + r.version + ' · ' + r.status, r.name, 'Einträge per Knopf weiterschieben. Ampel, Vollständigkeit und Kommentare stehen auf jeder Karte.',
      link('#/diff/' + rid, 'Änderungen'), link('#/zielgruppen/' + rid, 'Zielgruppen'), link('#/pruefung/' + rid, 'Vollständigkeit und Freigabe'),
      can('Autor') ? h('button', { type: 'button', class: 'btn p', text: 'Eintrag hinzufügen', onclick: add }) : null),
    h('div', { class: 'card row' }, h('span', { class: 'kicker', text: 'Release-Risiko' }), riskPill(data.risk),
      h('span', { text: high + ' Einträge mit hohem Risiko, ' + entries.length + ' insgesamt' }), h('span', { class: 'grow' }),
      h('span', { text: complete + ' von ' + entries.length + ' Einträgen vollständig' })),
    pres,
    h('div', { class: 'board' }, ...STATUSES.map(s => { const list = entries.filter(e => e.status === s);
      return h('section', { class: 'col', 'aria-label': s }, h('div', { class: 'row' }, h('h2', { class: 'grow', text: s }), pill(String(list.length))), ...list.map(card)); })),
    h('p', { class: 'muted', text: 'Ein Eintrag mit Lücken kann nicht freigegeben werden. Wer an einem Eintrag mitgeschrieben hat, kann ihn nicht selbst freigeben. Jede Verschiebung steht im Audit-Trail.' }));
  pollPresence('Board ' + r.name, pres);
}

// ---------- Eintrag ----------
async function entryPage(eid) {
  let e = await api('/api/entries/' + eid);
  const rel = (await api('/api/releases/' + e.releaseId)).release;
  const editable = can('Autor');
  let lockMsg = h('div');
  if (editable) {
    const lock = async () => { try { await api('/api/entries/' + eid + '/lock', 'POST'); lockMsg.replaceChildren(); } catch (x) { if (x.status === 423) lockMsg.replaceChildren(note(x.message + ' Sie können lesen und kommentieren.')); } };
    await lock();
    const t = setInterval(lock, 60000);
    cleanup.push(() => { clearInterval(t); fetch('/api/entries/' + eid + '/unlock', { method: 'POST', keepalive: true }); });
  }
  const inp = {
    category: select(CATS, e.category), title: h('input', { value: e.title }), description: h('textarea', { rows: '3', value: e.description }),
    textBusiness: h('textarea', { rows: '3', value: e.textBusiness, placeholder: 'Leer lassen: dann gilt die Beschreibung' }),
    textTech: h('textarea', { rows: '2', value: e.textTech, placeholder: 'Komponenten, Konfiguration, Migrationen' }),
    impact: h('input', { value: e.impact, placeholder: 'z. B. E-Banking, Zahlungsverkehr' }), reference: h('input', { value: e.reference, placeholder: 'z. B. CHG-10490' }),
    owner: h('input', { value: e.owner }), testEvidence: h('input', { value: e.testEvidence, placeholder: 'z. B. Testprotokoll vom 05.12.2026' }),
    impactLevel: select(IMPACT, e.impactLevel), downtime: select(DOWNTIME, e.downtime), rollback: select(ROLLBACK, e.rollback),
  };
  Object.values(inp).forEach(i => { i.disabled = !editable; });
  const riskBox = h('div', { class: 'riskbox' });
  const checks = h('div', { class: 'stack' });
  const LEVEL = (i, d, r) => { const a = IMPACT.indexOf(i), b = DOWNTIME.indexOf(d), c = ROLLBACK.indexOf(r); if (a < 0 || b < 0 || c < 0) return 'Offen';
    const p = a + b + (c === 2 ? 3 : c); return p >= 4 ? 'Hoch' : p >= 2 ? 'Mittel' : 'Niedrig'; };
  const refresh = () => {
    const lv = LEVEL(inp.impactLevel.value, inp.downtime.value, inp.rollback.value);
    riskBox.className = 'riskbox r-' + lv;
    riskBox.replaceChildren(h('span', { class: 'dot d-' + lv, 'aria-hidden': 'true' }), h('strong', { text: 'Risiko ' + lv }),
      h('span', { text: lv === 'Offen' ? 'Bitte alle drei Angaben machen.' : 'Aus Auswirkung, Unterbrechung und Rollback berechnet.' }));
    const items = [['Heat-Ticket', inp.reference.value], ['Testnachweis', inp.testEvidence.value], ['Verantwortliche Person', inp.owner.value], ['Rollback', inp.rollback.value]];
    const open = items.filter(x => !x[1].trim()).length;
    checks.replaceChildren(...items.map(([n, v]) => h('div', { class: 'row' }, pill(v.trim() ? 'Erfüllt' : 'Offen', v.trim() ? 'ok' : 'bad'), h('strong', { text: n }), h('span', { class: 'muted', text: v }))),
      h('p', { class: 'muted', text: open ? open + ' Punkt' + (open > 1 ? 'e' : '') + ' offen. So kann der Eintrag nicht freigegeben werden.' : 'Alles vorhanden.' }));
  };
  Object.values(inp).forEach(i => i.addEventListener('input', refresh));
  const save = async (ev) => {
    ev.preventDefault();
    const body = Object.fromEntries(Object.entries(inp).map(([k, v]) => [k, v.value])); body.rev = e.rev;
    try { const r = await api('/api/entries/' + eid, 'PUT', body); e.rev = r.rev; toast('Gespeichert.'); }
    catch (x) {
      if (x.status === 409) { e = x.body.current; toast('Jemand hat den Eintrag inzwischen geändert. Sie sehen jetzt den aktuellen Stand, Ihre Änderung ist nicht gespeichert.', 'warn');
        for (const k of Object.keys(inp)) inp[k].value = e[k] || ''; refresh(); }
      else fail(x);
    }
  };
  const del = async () => { if (!confirm('Eintrag wirklich entfernen? Das steht danach im Audit-Trail.')) return;
    try { await api('/api/entries/' + eid, 'DELETE'); location.hash = '#/board/' + e.releaseId; } catch (x) { fail(x); } };

  const comments = h('div', { class: 'stack' });
  const loadComments = async () => { const list = await api('/api/entries/' + eid + '/comments');
    comments.replaceChildren(...(list.length ? list.map(c => h('div', { class: 'comment' }, h('span', { class: 'av', 'aria-hidden': 'true', text: initials(c.display) }),
      h('div', { class: 'grow' }, h('div', { class: 'muted' }, h('strong', { text: c.display }), ' · ' + dt(c.ts)), h('p', null, ...mentions(c.text))))) : [h('p', { class: 'muted', text: 'Noch keine Kommentare.' })])); };
  const draft = h('textarea', { rows: '2', placeholder: '@Benutzername erwähnt eine Person' });
  await loadComments();

  setPage(head('Heat ' + (e.reference || '–') + ' · ' + e.status, e.title || '(ohne Titel)', 'Eintrag im Release ' + rel.name + '.', link('#/board/' + e.releaseId, 'Zurück zum Board')),
    lockMsg,
    h('div', { class: 'two' },
      h('form', { class: 'stack', onsubmit: save },
        h('div', { class: 'card stack' }, h('h2', { text: 'Inhalt' }), h('div', { class: 'grid2' }, field('Kategorie', inp.category), field('Heat-Ticket', inp.reference)),
          field('Titel', inp.title), field('Beschreibung für den Kunden', inp.description), field('Fachtext für die Bank', inp.textBusiness),
          field('Technische Details für die IT', inp.textTech), field('Betroffene Systeme', inp.impact)),
        h('div', { class: 'card stack' }, h('h2', { text: 'Risikobewertung' }),
          h('div', { class: 'grid2' }, field('Auswirkung auf den Betrieb', inp.impactLevel), field('Erwartete Unterbrechung', inp.downtime), field('Rollback', inp.rollback)), riskBox,
          h('p', { class: 'muted', text: 'Die Stufe erscheint auf dem Board und in der Management-Fassung für das Change Advisory Board.' })),
        h('div', { class: 'card stack' }, h('h2', { text: 'Nachweise' }), h('div', { class: 'grid2' }, field('Verantwortliche Person', inp.owner), field('Testnachweis', inp.testEvidence))),
        editable ? h('div', { class: 'row' }, h('button', { class: 'btn p', text: 'Speichern' }), h('button', { type: 'button', class: 'btn', text: 'Eintrag entfernen', onclick: del })) : null),
      h('aside', { class: 'stack' },
        h('div', { class: 'card stack' }, h('h2', { text: 'Vollständigkeit' }), checks),
        h('div', { class: 'card stack' }, h('h2', { text: 'Kommentare' }), comments,
          h('form', { class: 'stack', onsubmit: async ev => { ev.preventDefault(); if (!draft.value.trim()) return;
            try { await api('/api/entries/' + eid + '/comments', 'POST', { text: draft.value }); draft.value = ''; await loadComments(); } catch (x) { fail(x); } } },
            field('Neuer Kommentar', draft), h('div', null, h('button', { class: 'btn', text: 'Kommentar speichern' })))))));
  refresh();
}
const mentions = (text) => text.split(/(@[\w.\-äöüÄÖÜ]+)/).map(p => p.startsWith('@') ? h('span', { class: 'mention', text: p }) : p);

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
  else if (open) why = 'Noch ' + open + ' offene Punkte.';
  else if (notApproved) why = 'Noch ' + notApproved + ' Einträge nicht auf dem Board freigegeben.';
  const cell = (ok, t) => h('td', null, pill(ok ? t : 'Fehlt', ok ? 'ok' : 'bad'));
  const exception = isAuthor && data.authorRule !== 'Streng';
  const reasonBox = exception ? h('textarea', { rows: 2, placeholder: 'Warum geben Sie als Mitautor selbst frei? Mindestens 10 Zeichen.' }) : null;
  const approve = async () => { try { const s = await api('/api/releases/' + rid + '/approve', 'POST', { reason: reasonBox ? reasonBox.value : '' }); toast('Freigegeben und versiegelt als ' + s.version + '. Prüfwert ' + s.hash.slice(0, 16) + '…'); checkPage(rid); } catch (e) { fail(e); } };
  setPage(head('Freigabe · ' + r.name, 'Vollständigkeit und Freigabe', 'Erst wenn nichts mehr fehlt, kann eine zweite Person im Vier-Augen-Prinzip freigeben.', link('#/board/' + rid, 'Zurück zum Board')),
    h('div', { class: 'tiles' }, ...[['Einträge', es.length], ['Vollständig', es.filter(e => !e.gaps.length).length], ['Offene Punkte', open], ['Hohes Risiko', es.filter(e => e.risk === 'Hoch').length]]
      .map(([l, n]) => h('div', { class: 'card tile' }, h('div', { class: 'kicker', text: l }), h('div', { class: 'n', text: n })))),
    h('div', { class: 'card stack' }, h('div', { class: 'scroll' }, h('table', null,
      h('thead', null, h('tr', null, ...['Eintrag', 'Status', 'Heat-Ticket', 'Testnachweis', 'Verantwortlich', 'Rollback', 'Risiko'].map(t => h('th', { text: t })))),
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
    h('div', { class: 'row' }, pill(x.kind, K[x.kind]), h('strong', { text: x.title }), x.reference ? h('span', { class: 'muted', text: 'Heat ' + x.reference }) : null),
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
        h('a', { href: (r.status === 'Freigegeben' ? '#/diff/' : '#/board/') + r.id, text: r.status === 'Freigegeben' ? 'Änderungen ansehen' : 'Board öffnen' }))))));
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
          h('strong', { text: i.title }), i.reference ? h('span', { class: 'muted', text: 'Heat ' + i.reference }) : null),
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

// ---------- Archiv ----------
async function archivePage() {
  const list = await api('/api/archive');
  const body = h('tbody', null, ...list.map(s => {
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
  const rows = await api('/api/audit');
  const res = h('span');
  setPage(head('', 'Audit-Trail', 'Jede Änderung mit Person und Zeit. Einträge lassen sich nicht ändern oder löschen.',
      h('button', { type: 'button', class: 'btn', text: 'Kette prüfen', onclick: async () => { const v = await api('/api/audit/verify');
        res.replaceChildren(pill(v.ok ? v.count + ' Einträge, Kette unverändert' : 'Kette gebrochen bei Eintrag ' + v.brokenAt, v.ok ? 'ok' : 'bad')); } }), res),
    h('div', { class: 'card scroll' }, h('table', null, h('thead', null, h('tr', null, ...['Zeit', 'Benutzer', 'Ereignis', 'Detail', 'Prüfwert'].map(t => h('th', { text: t })))),
      h('tbody', null, ...rows.map(a => h('tr', null, h('td', { text: dt(a.ts) }), h('td', { text: a.user }), h('td', { text: a.action }), h('td', { text: a.detail }), h('td', { class: 'mono', text: a.hash.slice(0, 12) + '…' })))))));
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
  const tabs = ['Jetzt sichern', 'Automatisch', 'Wiederherstellen', 'Umzug'];
  const body = h('div', { class: 'stack' });
  const bar = h('div', { class: 'tabs', role: 'tablist', 'aria-label': 'Sicherung' });
  const show = (t) => {
    backupTab = t;
    bar.replaceChildren(...tabs.map(n => h('button', { type: 'button', role: 'tab', class: n === t ? 'on' : '', 'aria-selected': n === t ? 'true' : 'false', text: n, onclick: () => show(n) })));
    body.replaceChildren(t === 'Jetzt sichern' ? backupNow() : t === 'Automatisch' ? backupAuto(s) : t === 'Wiederherstellen' ? restoreCard(null, () => { me = null; route(); }) : backupMove());
  };
  show(tabs.includes(backupTab) ? backupTab : tabs[0]);
  return h('div', { class: 'stack' },
    h('div', { class: 'msg ok' }, h('strong', { text: 'Ihre Daten bleiben erhalten. ' }),
      'Die Datenbank liegt ausserhalb des Programmordners in ' + s.dataDir + '. Update, Reparatur, Deinstallation und Neuinstallation lassen sie unangetastet.'),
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
      const name = (r.headers.get('Content-Disposition') || '').match(/filename="?([^";]+)/)?.[1] || 'ReleaseMaster.rmbackup';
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
  const head2 = (n) => [h('h2', { text: 'Wiederherstellen' }), h('ol', { class: 'stepper' }, ...steps.map((t, i) => h('li', { class: i + 1 === n ? 'on' : i + 1 < n ? 'done' : '', text: t })))];
  const headers = (pw) => { const x = { 'Content-Type': 'application/octet-stream' }; if (pw) x['X-Backup-Password'] = pw; if (setupCode) x['X-Setup-Code'] = setupCode; return x; };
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
      ['Releases', String(preview.releases)], ['Benutzer', String(preview.users)], ['Audit-Trail', '✓ lückenlos geprüft (' + preview.auditEntries + ' Einträge)']];
    card.replaceChildren(...head2(2), h('div', { class: 'tiles facts' }, ...facts.map(([k, v]) => h('div', { class: 'fact' }, h('div', { class: 'muted', text: k }), h('strong', { text: v })))),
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
  const blocked = !s.supported ? 'Updates aus der App gibt es nur unter Windows und macOS.'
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
  const settingsCard = h('form', { class: 'card stack', onsubmit: async ev => { ev.preventDefault();
      try { await api('/api/update/settings', 'PUT', { check: check.checked, autoInstall: auto.checked, time: time.value, repository: repo.value, proxy: proxy.value }); toast('Gespeichert.'); settingsPage(); } catch (e) { fail(e); } } },
    h('h2', { text: 'Einstellungen' }),
    h('label', { class: 'checkline' }, check, 'Täglich nach Updates suchen'),
    h('div', { class: 'row' }, h('label', { class: 'checkline' }, auto, 'Automatisch installieren, nachts um'), time),
    h('div', { class: 'grid2' }, field('Quelle (GitHub-Repository)', repo), field('Proxy (falls nötig)', proxy)),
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
const SECTIONS = ['Allgemein', 'Benutzer und Rollen', 'Freigabe', 'Anmeldung', 'Zertifikate', 'Heat-Anbindung', 'Import', 'Archiv', 'Datenbank und Sicherung', 'Updates'];
const SECTION_KEYS = {
  'Allgemein': [['General:Company', 'Firmenname'], ['General:Language', 'Sprache'], ['General:TimeZone', 'Zeitzone']],
  'Heat-Anbindung': [['Heat:Url', 'Adresse des Heat-Servers'], ['Heat:Account', 'Dienstkonto'], ['Heat:IntervalMinutes', 'Abgleich alle … Minuten']],
  'Import': [['Import:Sure', 'Ampel grün ab (%)'], ['Import:Check', 'Ampel gelb ab (%)']],
  'Archiv': [['Archive:Years', 'Aufbewahrung in Jahren'], ['Archive:Format', 'Format']],
};
let settingsSection = 'Allgemein';
async function settingsPage() {
  const content = h('section', { class: 'stack' });
  const side = h('nav', { class: 'card side', 'aria-label': 'Bereiche der Einstellungen' });
  const show = async (s) => {
    settingsSection = s;
    side.replaceChildren(...SECTIONS.map(n => h('button', { type: 'button', class: n === s ? 'on' : '', 'aria-current': n === s ? 'page' : 'false', text: n, onclick: () => show(n) })));
    try { content.replaceChildren(await (s === 'Benutzer und Rollen' ? usersSection() : s === 'Anmeldung' ? authSection() : s === 'Freigabe' ? ruleSection() : s === 'Zertifikate' ? certSection() : s === 'Datenbank und Sicherung' ? backupSection() : s === 'Updates' ? updateSection() : keySection(s))); }
    catch (e) { fail(e); }
  };
  setPage(head('', 'Einstellungen', 'Alles, was ein Administrator einrichtet, an einem Ort. Jede Änderung steht im Audit-Trail.'), h('div', { class: 'settings' }, side, content));
  await show(settingsSection);
}

async function loadSettings() { return Object.fromEntries((await api('/api/settings')).map(s => [s.key, s])); }

async function keySection(name) {
  const all = await loadSettings();
  const inputs = SECTION_KEYS[name].map(([k, l]) => [k, l, h('input', { value: all[k].value, readonly: k === 'Archive:Format' })]);
  return h('form', { class: 'card stack', onsubmit: async ev => { ev.preventDefault();
    try { await api('/api/settings', 'PUT', Object.fromEntries(inputs.filter(([k]) => k !== 'Archive:Format').map(([k, , i]) => [k, i.value]))); toast('Gespeichert.'); } catch (e) { fail(e); } } },
    h('h2', { text: name }), ...inputs.map(([k, l, i]) => field(l + ' (' + all[k].source + ')', i)),
    name === 'Heat-Anbindung' ? h('p', { class: 'muted', text: 'Der Abgleich mit Heat selbst folgt in einer späteren Version. Die Angaben hier sind schon gespeichert.' }) : null,
    h('div', null, h('button', { class: 'btn p', text: 'Speichern' })));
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
  return h('form', { class: 'card stack', onsubmit: async ev => { ev.preventDefault();
    try { await api('/api/settings', 'PUT', { 'Auth:Mode': mode, 'Auth:AdminGroup': group.value, 'Auth:Oidc:Authority': authority.value, 'Auth:Oidc:ClientId': client.value });
      toast(mode === me.mode ? 'Gespeichert.' : 'Gespeichert. Die neue Anmeldeart gilt nach einem Neustart des Dienstes. Prüfen Sie vorher, dass Sie sich damit anmelden können.', mode === me.mode ? 'ok' : 'warn'); } catch (e) { fail(e); } } },
    h('h2', { text: 'Anmeldung' }), h('p', { class: 'muted', text: 'Aktiv ist jetzt: ' + M.find(m => m[0] === me.mode)[1] + '.' }),
    h('fieldset', { class: 'stack' }, h('legend', { class: 'kicker', text: 'Wie melden sich Benutzer an?' }), box), extra,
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
      : h('button', { type: 'button', class: 'btn s', text: 'Bestätigen', onclick: async () => { try { await api('/api/settings/author-rule/confirm', 'POST'); toast('Bestätigt. Die Regel gilt ab sofort.'); settingsPage(); } catch (e) { fail(e); } } })) : null;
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

async function certSection() {
  const c = await api('/api/settings/certificates');
  return h('div', { class: 'card stack' }, h('h2', { text: 'Zertifikate' }),
    c.certificates.length ? h('table', null, h('thead', null, h('tr', null, ...['Verwendung', 'Ausgestellt für', 'Gültig bis', 'Status'].map(t => h('th', { text: t })))),
      h('tbody', null, ...c.certificates.map(x => h('tr', null, h('td', { text: x.use }), h('td', { text: x.subject }), h('td', { text: dateCh(x.notAfter) }),
        h('td', null, x.daysLeft < 0 ? pill('Nicht verfügbar', 'bad') : x.daysLeft <= 30 ? pill('Läuft in ' + x.daysLeft + ' Tagen ab', 'bad') : x.daysLeft <= 120 ? pill('Läuft in ' + x.daysLeft + ' Tagen ab', 'warn') : pill('Gültig', 'ok'))))))
      : h('p', { text: c.note }),
    h('p', { class: 'muted', text: 'Das HTTPS-Zertifikat wählt das Setup aus dem Windows-Zertifikatsspeicher oder als .pfx-Datei. Zum Ersetzen das Setup erneut ausführen. Das Signaturzertifikat des Installers gehört zum Bauprozess, nicht hierher.' }));
}

async function usersSection() {
  const users = await api('/api/users');
  const roleBoxes = (selected, prefix) => h('div', { class: 'row checks' }, ...ROLES.map(r => h('label', null, h('input', { type: 'checkbox', value: r, checked: selected.includes(r), 'data-g': prefix }), r)));
  const pickRoles = (root) => [...root.querySelectorAll('input[type=checkbox]:checked')].map(i => i.value);
  const rows = users.map(u => {
    const boxes = roleBoxes(u.roles.concat(u.pendingRoles), 'u' + u.id);
    const active = h('input', { type: 'checkbox', checked: u.active });
    return h('tr', null, h('td', null, h('strong', { text: u.display }), h('div', { class: 'muted', text: u.login })),
      h('td', null, boxes, u.pendingRoles.length ? h('div', { class: 'row' }, pill('Wartet auf Bestätigung: ' + u.pendingRoles.join(', '), 'warn'),
        u.pendingBy.toLowerCase() === me.login.toLowerCase() ? h('span', { class: 'muted', text: 'von Ihnen beantragt' }) : h('button', { type: 'button', class: 'btn s', text: 'Bestätigen', onclick: async () => { try { await api('/api/users/' + u.id + '/confirm', 'POST'); toast('Bestätigt.'); settingsPage(); } catch (e) { fail(e); } } })) : null),
      h('td', null, h('label', { class: 'row' }, active, 'Aktiv')),
      h('td', null, h('div', { class: 'stack' }, h('button', { type: 'button', class: 'btn s', text: 'Speichern', onclick: async () => {
        try { const r = await api('/api/users/' + u.id, 'PUT', { roles: pickRoles(boxes), active: active.checked }); toast(r.pending.length ? 'Gespeichert. ' + r.pending.join(', ') + ' wird wirksam, wenn eine zweite administrierende Person bestätigt.' : 'Gespeichert.'); settingsPage(); } catch (e) { fail(e); } } }),
        me.mode === 'Local' ? h('button', { type: 'button', class: 'btn s', text: 'Passwort setzen', onclick: async () => { const pw = prompt('Neues Passwort für ' + u.login + ' (mindestens 12 Zeichen)');
          if (pw) try { await api('/api/users/' + u.id + '/password', 'POST', { new: pw }); toast('Passwort gesetzt.'); } catch (e) { fail(e); } } }) : null)));
  });
  const login = h('input', { required: true }), display = h('input'), pw = h('input', { type: 'password', autocomplete: 'new-password' });
  const newRoles = roleBoxes(['Leser'], 'neu');
  return h('div', { class: 'stack' },
    h('div', { class: 'card stack' }, h('h2', { text: 'Benutzer' }),
      h('div', { class: 'scroll' }, h('table', null, h('thead', null, h('tr', null, ...['Name', 'Rollen', 'Status', ''].map(t => h('th', { text: t })))), h('tbody', null, ...rows))),
      h('p', { class: 'muted', text: 'Freigeber und Administrator werden erst wirksam, wenn eine zweite administrierende Person bestätigt. Wer an einem Release mitgeschrieben hat, kann es nicht freigeben, auch nicht als Administrator.' })),
    h('form', { class: 'card stack', onsubmit: async ev => { ev.preventDefault();
      try { await api('/api/users', 'POST', { login: login.value, display: display.value, password: pw.value, roles: pickRoles(newRoles) }); toast('Benutzer angelegt.'); settingsPage(); } catch (e) { fail(e); } } },
      h('h2', { text: 'Benutzer hinzufügen' }), h('div', { class: 'grid2' }, field('Benutzername', login), field('Name', display),
        me.mode === 'Local' ? field('Startpasswort (mindestens 12 Zeichen)', pw) : null), newRoles,
      me.mode !== 'Local' ? h('p', { class: 'muted', text: 'Bei Windows- oder SSO-Anmeldung entspricht der Benutzername dem Konto. Wer sich zum ersten Mal anmeldet, wird automatisch als Leser angelegt.' }) : null,
      h('div', null, h('button', { class: 'btn p', text: 'Anlegen' }))),
    h('div', { class: 'card' }, h('h2', { text: 'Was jede Rolle darf' }), h('div', { class: 'scroll' }, h('table', null,
      h('thead', null, h('tr', null, h('th', { text: 'Recht' }), ...ROLES.map(r => h('th', { text: r })))),
      h('tbody', null, ...[['Releases und Einträge ansehen, kommentieren', 1, 1, 1, 1, 1], ['Releases und Einträge erfassen und ändern', 0, 1, 0, 0, 0],
        ['Einträge auf dem Board freigeben', 0, 0, 1, 1, 0], ['Release freigeben und versiegeln', 0, 0, 0, 1, 0], ['Einstellungen und Benutzer verwalten', 0, 0, 0, 0, 1]]
        .map(([t, ...v]) => h('tr', null, h('td', { text: t }), ...v.map(x => h('td', { text: x ? 'Ja' : 'Nein' })))))))));
}

// ---------- Anleitung ----------
function helpPage() {
  const steps = [['Release anlegen', 'In der Übersicht ein Release für einen Kunden erfassen. Es startet als Entwurf.'],
    ['Einträge sammeln', 'Einträge auf dem Board von Hand erfassen oder unter «Import» bestehende Word-, Excel- und CSV-Dateien einspielen. Die Import-Vorschau zeigt mit einer Ampel, wie sicher jeder Eintrag erkannt wurde.'],
    ['Auf dem Board bearbeiten', 'Jeder Eintrag ist eine Karte. Risiko, Vollständigkeit und Kommentare stehen direkt darauf. Mit @Benutzername holen Sie Kolleginnen und Kollegen dazu.'],
    ['Risiko bewerten', 'Pro Eintrag Auswirkung, Unterbrechung und Rollback angeben. Daraus entsteht die Ampel Niedrig, Mittel oder Hoch für das Change Advisory Board.'],
    ['Prüfen und freigeben', 'Einträge wandern von Entwurf über In Prüfung nach Freigegeben. Der Vollständigkeits-Check sperrt die Freigabe, solange Heat-Ticket, Testnachweis, Verantwortliche oder Rollback fehlen. Das Release gibt eine zweite Person frei. Ob ein Mitautor ausnahmsweise selbst freigeben darf, legt ein Administrator unter Einstellungen > Freigabe fest.'],
    ['Fassungen verteilen', 'Unter «Zielgruppen» entstehen aus einem Board die IT-Fassung, die Fachfassung für die Bank und die Management-Kurzfassung. Mit «Drucken» als PDF speichern.'],
    ['Archivieren und nachweisen', 'Die Freigabe versiegelt die Fassung mit einem Prüfwert. Im Archiv prüfen Sie jederzeit, dass eine Fassung unverändert ist. «Änderungen» zeigt, was seit der letzten Freigabe neu ist.']];
  const faq = [['Warum kann ich nicht freigeben?', 'Entweder fehlt noch etwas im Vollständigkeits-Check, oder Sie haben selbst an diesem Release geschrieben. Dann muss eine andere Person freigeben.'],
    ['Jemand anderes bearbeitet denselben Eintrag.', 'Der Eintrag ist während der Bearbeitung für zwei Minuten gesperrt. Sie sehen, wer daran arbeitet, und können kommentieren. Speichert jemand eine veraltete Fassung, zeigt die App den aktuellen Stand statt ihn zu überschreiben.'],
    ['Kann ich eine freigegebene Fassung korrigieren?', 'Die versiegelte Fassung bleibt unverändert im Archiv. Eine Korrektur öffnet das Release wieder und braucht eine neue Freigabe. «Änderungen» zeigt den Unterschied.'],
    ['Verlassen Daten unser Netz?', 'Nein. Die App läuft auf Ihrem Server mit eigener Datenbank. Auch der Import liest Dokumente nur auf diesem Server.'],
    ['Wo stelle ich Anmeldung, Zertifikate oder Heat ein?', 'Über das Zahnrad oben rechts. Es ist nur für Administratoren sichtbar.']];
  setPage(head('', 'So funktioniert Release Master', 'Vom ersten Eintrag bis zur versiegelten Fassung in sieben Schritten.'),
    h('div', { class: 'two' },
      h('ol', { class: 'steps' }, ...steps.map(([t, d], i) => h('li', { class: 'card' }, h('span', { class: 'num', 'aria-hidden': 'true', text: i + 1 }), h('div', null, h('h2', { text: t }), h('p', { text: d }))))),
      h('aside', { class: 'stack' },
        h('div', { class: 'card' }, h('h2', { text: 'Häufige Fragen' }), ...faq.map(([q, a], i) => h('details', { open: i === 0 }, h('summary', { text: q }), h('p', { text: a })))),
        h('div', { class: 'card' }, h('h2', { text: 'Rollen' }), h('p', { text: 'Leser sehen alles und kommentieren. Autoren erfassen Einträge. Prüfer geben Einträge auf dem Board frei. Freigeber geben das ganze Release als zweite Person frei. Administratoren verwalten Einstellungen und Benutzer. Eine Person kann mehrere Rollen haben.' })),
        h('p', { class: 'muted', text: 'Sie sind angemeldet als ' + me.display + ' mit den Rollen ' + (me.roles.join(', ') || 'keine') + '.' }))));
}

route();
