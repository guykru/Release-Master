// Release Master, Oberfläche: Autopilot, Nur bestätigen, Soll/Ist, Kundenkartei, Cockpit-Liste «Zu tun».
// Teil von index.html; alle Dateien teilen sich den globalen Bereich und laden in der Reihenfolge der Nummern.
'use strict';

// ---------- Autopilot, Nur bestätigen, Soll/Ist, Kundenkartei ----------

// ---------- Autopilot im Cockpit: Neu, Bis Go fehlt noch, Aufpassen, Hypercare, Ihre Woche ----------

/** Lösung eines Punkts: hinführen oder die gewohnten Schnittstellen der Reihe nach aufrufen, danach neu zeichnen. */
async function runFix(fix) {
  if (fix.href) { location.hash = fix.href; return; }
  try {
    for (const c of fix.calls || []) await api(c.url, c.method, c.body === null ? undefined : c.body);
    toast(fix.done || 'Erledigt.', 'ok');
  } catch (e) { fail(e); }
  reroute();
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
    h('span', { class: 'lvl ' + w.level, role: 'img', 'aria-label': 'Stufe ' + w.level }),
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
  const seal = h('button', { type: 'button', class: 'btn p', text: 'Als Nachweis versiegeln', disabled: !sealed || !res.servers.length || !(can('Prüfer') || can('Freigeber')),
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
    const today = todayKey();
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
  ok.addEventListener('click', async () => { try { await api('/api/customers/' + id, 'DELETE'); d.close(); toast('«' + s.name + '» gelöscht.'); if (location.hash === '#/kunden') route(); else location.hash = '#/kunden'; } catch (e) { fail(e); } });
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
      announce: [...ev.target.querySelectorAll('input[name=ann]:checked')].map(x => Number(x.value)), stamp: c.stamp });
      toast('Kundenkartei gespeichert.'); reload(); } catch (err) { if (!(await editConflict(err, reload))) fail(err); } } },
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
