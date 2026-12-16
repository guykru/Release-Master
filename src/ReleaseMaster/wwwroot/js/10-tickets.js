// Release Master, Oberfläche: Changes, Incidents und Testnachweis.
// Teil von index.html; alle Dateien teilen sich den globalen Bereich und laden in der Reihenfolge der Nummern.
'use strict';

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
