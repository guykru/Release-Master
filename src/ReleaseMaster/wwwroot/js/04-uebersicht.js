// Release Master, Oberfläche: Übersicht «Mein Tag» und Release-Liste.
// Teil von index.html; alle Dateien teilen sich den globalen Bereich und laden in der Reihenfolge der Nummern.
'use strict';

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
    api('/api/first-steps').catch(() => null)]);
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

/** «Erste Schritte» einer neuen Installation, nur mit den Schritten, die die eigenen Rollen erlauben; verschwindet, wenn nichts offen oder ausgeblendet ist. */
function firstStepsCard(d) {
  if (!d || d.hidden || !d.steps.length || d.steps.every(x => x.done)) return null;
  const done = d.steps.filter(x => x.done).length;
  const card = h('section', { class: 'card stack', 'aria-label': 'Erste Schritte' },
    h('div', { class: 'row wrap' }, h('h2', { class: 'grow mt0', text: 'Erste Schritte' }), h('span', { class: 'muted tnum', text: done + ' von ' + d.steps.length + ' erledigt' }),
      h('button', { type: 'button', class: 'btn s', text: 'Ausblenden', onclick: async () => {
        try { await api('/api/first-steps/hide', 'POST'); card.remove(); toast(can('Administrator') ? 'Für alle ausgeblendet. Die Einstellungen bleiben jederzeit erreichbar.' : 'Ausgeblendet.'); } catch (e) { fail(e); } } })),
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
