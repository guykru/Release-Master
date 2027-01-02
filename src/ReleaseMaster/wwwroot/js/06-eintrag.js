// Release Master, Oberfläche: Eintrag bearbeiten.
// Teil von index.html; alle Dateien teilen sich den globalen Bereich und laden in der Reihenfolge der Nummern.
'use strict';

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
  const owners = editable ? await api('/api/releases/' + e.releaseId + '/owner-suggestions').catch(x => { if (x && x.stale) throw x; return []; }) : [];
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
  let savedAt = null, dirty = false, autoTimer = null, syncing = false, edits = 0;
  const saveState = h('span', { class: 'savestate', role: 'status' });
  const drawSaveState = () => { saveState.textContent = dirty ? 'Noch nicht gespeichert' : savedAt ? 'Gespeichert um ' + savedAt.toLocaleTimeString('de-CH', { hour: '2-digit', minute: '2-digit' }) : ''; };
  const markSaved = () => { savedAt = new Date(); dirty = false; drawSaveState(); };
  const autoSaves = () => editable && e.status === 'Entwurf' && !(e.origin && !e.confirmedAt);
  const touched = () => { if (syncing) return; dirty = true; edits++; drawSaveState(); clearTimeout(autoTimer);
    if (autoSaves()) { const here = location.hash; autoTimer = setTimeout(() => { if (location.hash === here && dirty) persist(true); }, 4000); } };
  // Immer nur ein Speichern unterwegs: Sonst lehnt der Server das zweite mit dem alten Stand ab, und die Seite meldete
  // fälschlich, jemand anderes habe geändert.
  let saving = Promise.resolve();
  const persist = (quiet) => { const run = saving.then(() => persistNow(quiet)); saving = run.catch(() => false); return run; };
  const persistNow = async (quiet) => {
    clearTimeout(autoTimer);
    const sentAt = edits;
    const body = Object.fromEntries(Object.entries(inp).map(([k, v]) => [k, v.value])); body.rev = e.rev; if (e.origin && !e.confirmedAt) body.confirm = true;
    if (cabShown) {
      if (!simple() && cabOn.checked && !cabWhy.value.trim()) { if (quiet) return false; toast('Bitte begründen, warum der Eintrag ohne CAB-Freigabe ins Release darf.', 'bad'); cabWhy.focus(); return false; }
      body.cabException = cabOn.checked ? cabWhy.value.trim() : '';
    }
    if (testShown) { body.specialTest = testOn.checked; body.testHint = testOn.checked ? testHint.value.trim() : ''; }
    try { const r = await api('/api/entries/' + eid, 'PUT', body); e.rev = r.rev;
      if (cabShown && (e.cabException || '') !== body.cabException) { e.cabException = body.cabException; e.cabExceptionBy = body.cabException ? me.login : ''; e.cabExceptionAt = new Date().toISOString(); }
      if (testShown) { e.specialTest = body.specialTest; e.testHint = body.testHint; }
      // Wurde während des Speicherns weitergetippt, ist das Neueste noch nicht gespeichert: der nächste Lauf holt es nach.
      const txt = savedText(e, r); if (edits !== sentAt) { if (quiet) touched(); } else markSaved(); if (!quiet) toast(txt); return true; }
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
  if (editable) {
    // Seite verlassen mit ungespeicherten Eingaben: Entwürfe speichern sich noch, sonst fragt die Seite nach.
    leaveGuard = async () => {
      clearTimeout(autoTimer);
      if (!dirty) return true;
      if (autoSaves() && await persist(true) && !dirty) return true;
      return uiConfirm('Änderungen nicht gespeichert', 'Ihre Änderungen an diesem Eintrag sind noch nicht gespeichert. Die Seite trotzdem verlassen?', { ok: 'Verlassen', danger: true });
    };
    const unload = (ev) => { if (dirty) { ev.preventDefault(); ev.returnValue = ''; } };
    window.addEventListener('beforeunload', unload);
    cleanup.push(() => { clearTimeout(autoTimer); window.removeEventListener('beforeunload', unload); });
  }
  const del = async () => { if (!await uiConfirm('Eintrag entfernen', 'Eintrag wirklich entfernen? Das steht danach im Audit-Trail.', { ok: 'Entfernen', danger: true })) return;
    try { await api('/api/entries/' + eid, 'DELETE'); dirty = false; location.hash = '#/board/' + e.releaseId; } catch (x) { fail(x); } };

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
      // Nur speichern, wenn etwas geändert wurde (oder ein Vorschlag des Autopiloten damit bestätigt wird): Speichern trägt
      // die Person als Autorin ein, und wer mitgeschrieben hat, darf nicht selbst freigeben.
      if (editable && (dirty || (e.origin && !e.confirmedAt)) && !(await persist())) return;
      const go = async (reason) => { await api('/api/entries/' + eid + '/move', 'POST', reason ? { status, reason, rev: e.rev } : { status, rev: e.rev });
        toast(status === 'In Prüfung' ? 'Zur Prüfung gegeben. Eine zweite Person prüft.' : 'Eintrag freigegeben.'); dirty = false; location.hash = '#/board/' + e.releaseId; };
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
