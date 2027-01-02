// Release Master, Oberfläche: Kalender, Verteilen, Go-Live, Vorankündigung, Prüfer-Modus, Strg K, Prüfung, Diff, Zielgruppen, Release Notes, Zeitleiste.
// Teil von index.html; alle Dateien teilen sich den globalen Bereich und laden in der Reihenfolge der Nummern.
'use strict';

// ---------- Kalender ----------
// Tage immer in Ortszeit, nie über toISOString() (das wäre UTC: zwischen Mitternacht und 1 bzw. 2 Uhr noch der Vortag).
const dayKeyIn = (days) => { const d = new Date(); d.setDate(d.getDate() + days); return d.getFullYear() + '-' + String(d.getMonth() + 1).padStart(2, '0') + '-' + String(d.getDate()).padStart(2, '0'); };
const todayKey = () => dayKeyIn(0);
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
      (rels.find(x => String(x.id) === relSel.value) || {}).status === 'Freigegeben' ? note('Dieses Release hat schon ein Go. Ein neues Datum öffnet es wieder; danach braucht es ein neues Go und eine neue Verteilung. Eine schon beantwortete Nachbetrachtung wird zurückgesetzt; ihr Text bleibt im Audit-Trail.', 'warn') : null,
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
        feedCard(),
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

// Kalender-Abo: persönlicher Link für Outlook und andere Kalender. Der Link erscheint nur direkt nach dem Erzeugen.
function feedCard() {
  const box = h('div', { class: 'stack' });
  const card = h('section', { class: 'card stack' }, h('h2', { text: 'In Outlook abonnieren' }),
    h('p', { class: 'muted', text: 'Releases, Freeze-Fenster und Termine erscheinen in Ihrem Kalender und bleiben dort aktuell. Der Link ist persönlich, geben Sie ihn nicht weiter.' }), box);
  const show = async (url) => {
    let active = !!url;
    if (!url) { try { active = (await api('/api/calendar/feed')).active; } catch { /* still */ } }
    const make = async () => { try { show((await api('/api/calendar/feed', 'POST')).url); } catch (e) { fail(e); } };
    const stop = async () => { if (!(await uiConfirm('Kalender-Abo beenden?', 'Ihr Kalender bekommt danach keine Aktualisierungen mehr.', { ok: 'Abo beenden', danger: true }))) return; try { await api('/api/calendar/feed', 'DELETE'); show(); toast('Kalender-Abo beendet.'); } catch (e) { fail(e); } };
    box.replaceChildren(
      url ? h('div', { class: 'stack' },
        h('div', { class: 'row' }, h('input', { value: url, readonly: true, class: 'grow mono', 'aria-label': 'Link für das Kalender-Abo', onfocus: ev => ev.target.select() }),
          h('button', { type: 'button', class: 'btn s', text: 'Kopieren', onclick: () => navigator.clipboard && navigator.clipboard.writeText(url).then(() => toast('Kopiert.')) })),
        h('p', { class: 'muted', text: 'Outlook: Kalender › Kalender hinzufügen › Aus dem Internet abonnieren, Link einfügen. Diesen Link sehen Sie nur jetzt.' })) : null,
      !url && active ? h('p', { class: 'muted', text: 'Ein Abo ist eingerichtet. Ein neuer Link macht den bisherigen ungültig.' }) : null,
      h('div', { class: 'row' }, h('button', { type: 'button', class: 'btn s', text: active ? 'Neuen Link erzeugen' : 'Link erzeugen', onclick: make }),
        active ? h('button', { type: 'button', class: 'btn s', text: 'Abo beenden', onclick: stop }) : null));
  };
  show();
  return card;
}

// Ein freigegebener Eintrag geht nach einer Änderung zurück in die Prüfung; das soll niemand übersehen.
function savedText(e, r) {
  const back = r && r.status && e.status === 'Freigegeben' && r.status !== e.status;
  if (r && r.status) e.status = r.status;
  return back ? 'Gespeichert. Der Eintrag war freigegeben und geht zurück in die Prüfung.' : 'Gespeichert.';
}

// ---------- Verteilen ----------
let previewAudience = 'fach';
// Ergebnis von «Jetzt verteilen» / «Offene erinnern»: Die Seite wird danach neu gezeichnet und zeigt es dann einmal an.
let distributeResult = null;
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
  if (distributeResult && distributeResult.rid === rid) showLinks(distributeResult.res, distributeResult.what);
  distributeResult = null;
  const send = async () => { try { const res = await api('/api/releases/' + rid + '/send', 'POST'); distributeResult = { rid, res, what: 'Verteilt' }; await distributePage(rid); } catch (e) { fail(e); } };
  const remind = async () => { try { const res = await api('/api/releases/' + rid + '/remind', 'POST'); if (!res.sent) { toast('Niemand erinnert: Alle offenen Empfänger haben eben erst einen Link bekommen.', 'warn'); return; } distributeResult = { rid, res, what: 'Erinnert' }; await distributePage(rid); } catch (e) { fail(e); } };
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
            h('td', { text: dt(x.sentAt) || (x.earlier ? 'nur frühere Fassung' : '–') }), h('td', { text: dt(x.openedAt) || '–' }), h('td', null, x.ackAt ? pill(dt(x.ackAt), 'ok') : pill('offen')),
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
    can('Autor') ? h('div', null, h('button', { type: 'button', class: 'btn', text: 'Speichern', onclick: async () => { try { await api('/api/releases/' + rid + '/live/hypercare', 'PUT', { until: until.value, contact: contact.value }); toast('Gespeichert.'); } catch (e) { fail(e); } } })) : null);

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
    ...(canWork() ? [['Aktion', 'Verteilen und Kenntnisnahme', '#/verteilen/' + currentRelease]] : []), ['Aktion', 'Prüfer-Modus und Nachweis-Paket', '#/pruefer/' + currentRelease],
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
