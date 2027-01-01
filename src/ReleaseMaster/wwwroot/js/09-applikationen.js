// Release Master, Oberfläche: Import, Applikationsliste und Import-Hilfe.
// Teil von index.html; alle Dateien teilen sich den globalen Bereich und laden in der Reihenfolge der Nummern.
'use strict';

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
  let committing = false;
  const commit = async () => {
    if (committing) return;
    committing = true;
    const rid = relSel.value, take = importState.items.filter(i => i.state === 'ok');
    try {
      for (const i of take) {
        await api('/api/releases/' + rid + '/entries', 'POST', { category: i.category, title: i.title, description: i.description, reference: i.reference });
        // Angelegt: aus der Liste nehmen. Scheitert ein späterer, legt ein zweiter Versuch die früheren nicht doppelt an.
        importState.items.splice(importState.items.indexOf(i), 1);
      }
      importState = null; location.hash = '#/board/' + rid;
    } catch (e) { committing = false; fail(e); if (!e.stale && importState) draw(); }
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
  const soon = dayKeyIn(30);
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
    if (a) body.stamp = a.stamp;
    try {
      if (a) { await api('/api/apps/' + a.id, 'PUT', body); appEditing = null; toast('Gespeichert.'); appsPage(a.id); }
      else { const r = await api('/api/apps', 'POST', body); appEditing = null; toast('Erfasst.'); location.hash = '#/applikationen/' + r.id; }
    } catch (e) { if (!(await editConflict(e, () => { appEditing = null; appsPage(a.id); }))) fail(e); }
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
      until = await uiAsk('Applikation sperren', 'Gesperrt bis', { type: 'date', text: 'Zum Beispiel bis zum Ende eines Freeze.', value: dayKeyIn(30), minDate: todayKey(), ok: 'Weiter' }) || '';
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
