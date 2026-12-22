// Release Master, Oberfläche: Ablauf in fünf Schritten und Cockpit.
// Teil von index.html; alle Dateien teilen sich den globalen Bereich und laden in der Reihenfolge der Nummern.
'use strict';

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
  const [c, detail] = await Promise.all([api('/api/releases/' + rid + '/cockpit'), api('/api/releases/' + rid)]);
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
