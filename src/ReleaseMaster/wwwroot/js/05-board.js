// Release Master, Oberfläche: Board mit Detail-Panel und einfacher Modus.
// Teil von index.html; alle Dateien teilen sich den globalen Bereich und laden in der Reihenfolge der Nummern.
'use strict';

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
    try { await api('/api/entries/' + e.id + '/move', 'POST', { status, rev: e.rev }); board(rid, openId); }
    catch (x) {
      if (x.status === 403 && data.authorRule === 'Mit Begründung' && status === 'Freigegeben') {
        const reason = await uiAsk('Selbst freigeben', 'Begründung (steht im Audit-Trail)', { text: 'Sie haben an diesem Eintrag mitgeschrieben. Warum geben Sie trotzdem selbst frei?', min: 10, multiline: true, ok: 'Freigeben' });
        if (!reason) return;
        try { await api('/api/entries/' + e.id + '/move', 'POST', { status, reason, rev: e.rev }); board(rid, openId); } catch (y) { fail(y); }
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
        i > 0 && (can('Autor') || reviewer) ? h('button', { type: 'button', class: 'btn', text: i === 2 ? 'Zurück in Prüfung' : 'Zurück in Entwurf', onclick: () => move(e, STATUSES[i - 1]) }) : null,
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
        try { const r = await api('/api/entries/' + e.id, 'PUT', bodyIn); const was = e.status; e[key] = value; e.rev = r.rev; toast(savedText(e, r));
          // Der Server setzt einen freigegebenen Eintrag beim Speichern zurück auf «In Prüfung»: Board neu zeichnen.
          if (e.status !== was) route(); } catch (x) { fail(x); }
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
