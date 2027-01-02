// Release Master, Oberfläche: Anleitung, Tipps, eigene Rückfragen und KI-Dialoge.
// Teil von index.html; alle Dateien teilen sich den globalen Bereich und laden in der Reihenfolge der Nummern.
'use strict';

// ---------- Anleitung ----------
// ---------- Assistent: Tipps als Popup und KI-Hilfen ----------
// Tipps erkennt der Server nach festen Regeln, ohne Sprachmodell. Eine KI-Hilfe läuft erst auf Klick und liefert nur
// Vorschläge. Ruhe-Regeln: immer nur ein Popup, höchstens drei pro Stunde (Wichtiges ausgenommen), nie während man tippt.
// Muss zu AiHelp.All in Domain/AiHelp.cs passen.
const AI_HELPERS = [['text', 'Fach- und Management-Text formulieren'], ['check', 'Kundentext prüfen (Fachjargon, interne Namen)'],
  ['fields', 'Kategorie und Auswirkung vorschlagen'], ['heat', 'Passende Changes zu einem Release finden'], ['summary', 'Zusammenfassung für die Geschäftsleitung'],
  ['names', 'Kurznamen für Tickets vorschlagen'], ['notes', 'Release Notes für drei Leser und fehlende Fachtexte entwerfen'],
  ['ask', '«Fragen Sie das Release» (Fragen mit Quellen, Aktionen als Vorschlag)']];
const TIP_LIMIT = 3, TIP_QUIET_MS = 4000, TIP_SNOOZE_MS = 4 * 3600000, TIP_HIDE_MS = 20000, TIP_REFRESH_MS = 60000;
let tipData = null, tipLoadedAt = 0, tipShowing = null, tipTimer = null, lastTyping = 0;
document.addEventListener('input', () => { lastTyping = Date.now(); }, true);
document.addEventListener('keydown', () => { lastTyping = Date.now(); }, true);

const tipStore = (k, d) => { try { return JSON.parse(localStorage.getItem(k)) || d; } catch { return d; } };
const tipSave = (k, v) => { try { localStorage.setItem(k, JSON.stringify(v)); } catch { /* voll oder gesperrt */ } };
const helperOn = (name) => !!assistantInfo && assistantOn && (assistantInfo.helpers || []).includes(name);
async function ensureAssistant() {
  if (assistantOn === null || !assistantInfo) { try { assistantInfo = await api('/api/assistant'); assistantOn = assistantInfo.configured; } catch { assistantInfo = null; assistantOn = false; } }
  return assistantOn;
}

function tipStack() {
  let s = document.getElementById('tipstack');
  if (!s) { s = h('div', { id: 'tipstack', class: 'tipstack noprint', 'aria-live': 'polite' }); document.body.append(s); }
  return s;
}

async function loadTips(force) {
  if (!me || !canWork()) { tipData = null; return null; }
  if (!force && tipData && Date.now() - tipLoadedAt < TIP_REFRESH_MS) return tipData;
  try { tipData = await api('/api/tips'); tipLoadedAt = Date.now(); } catch { tipData = null; }
  drawBell();
  return tipData;
}

// Im Cockpit eines Release steht schon in «Zu tun», was diese Tipps sagen: dort weder Popup noch Zahl an der Glocke.
const COCKPIT_TIP_KINDS = ['fehlt', 'pruefung', 'lehre', 'fachtext', 'hypercare', 'immer', 'freeze', 'incident'];
function tipsShown() {
  if (!tipData) return [];
  const m = location.hash.match(/^#\/release\/(\d+)$/);
  return m ? tipData.tips.filter(t => !(t.releaseId === Number(m[1]) && COCKPIT_TIP_KINDS.includes(t.kind))) : tipData.tips;
}

/** Nach jedem Seitenwechsel: Tipps holen und, wenn es passt, einen zeigen. */
function tipsAfterRoute() {
  clearTimeout(tipTimer);
  drawBell();
  tipTimer = setTimeout(async () => { await loadTips(); maybeShowTip(); }, 2500);
}

function maybeShowTip() {
  clearTimeout(tipTimer);
  if (!tipData || tipShowing || document.hidden || tipData.mode === 'aus') return;
  if (Date.now() - lastTyping < TIP_QUIET_MS || document.querySelector('aside.panel, dialog[open]')) { tipTimer = setTimeout(maybeShowTip, TIP_QUIET_MS); return; }
  const snooze = tipStore('rm-tip-snooze', {}), now = Date.now();
  const seen = new Set(JSON.parse(sessionStorage.getItem('rm-tip-seen') || '[]'));
  const times = tipStore('rm-tip-times', []).filter(t => now - t < 3600000);
  const open = tipsShown().filter(t => !(snooze[t.id] > now) && !seen.has(t.id) && (tipData.mode !== 'wichtig' || t.important));
  const tip = open.find(t => t.important) || (times.length < TIP_LIMIT ? open[0] : null);
  if (!tip) return;
  if (!tip.important) tipSave('rm-tip-times', times.concat([now]));
  seen.add(tip.id); sessionStorage.setItem('rm-tip-seen', JSON.stringify([...seen]));
  showTip(tip);
}

const tipTag = (t) => t.ai ? h('span', { class: 'tiptag ai', text: 'Mit KI' }) : h('span', { class: 'tiptag rule', text: 'Regel' });
function closeTip() { if (tipShowing) { tipShowing.remove(); tipShowing = null; } }

/** Ein Tipp als Popup unten rechts. Wichtiges bleibt stehen, der Rest geht nach einer Weile ins Tipp-Center. */
function showTip(t) {
  closeTip();
  const later = () => { const s = tipStore('rm-tip-snooze', {}); s[t.id] = Date.now() + TIP_SNOOZE_MS; tipSave('rm-tip-snooze', s); closeTip(); };
  const never = async () => { closeTip();
    try { await api('/api/tips/prefs', 'PUT', { mute: t.kind }); await loadTips(true);
      doneToast('Diese Art Tipp wird nicht mehr gezeigt. Unter «Mein Konto» lässt sie sich wieder einschalten.', async () => { await api('/api/tips/prefs', 'PUT', { unmute: t.kind }); await loadTips(true); }); }
    catch (e) { fail(e); } };
  const reqBox = h('div');
  const box = h('div', { class: 'tippop' + (t.ai ? ' ai' : '') + (t.important ? ' important' : ''), role: t.important ? 'alertdialog' : 'dialog', 'aria-label': 'Tipp vom Assistenten', 'aria-describedby': 'tipbody' },
    h('div', { class: 'row' }, tipTag(t), h('span', { class: 'tipwhere grow', text: t.where }),
      h('button', { type: 'button', class: 'tipx', 'aria-label': 'Schliessen', onclick: later }, svg(['M18 6 6 18', 'M6 6l12 12']))),
    h('strong', { class: 'tiptitle', text: t.title }),
    h('p', { id: 'tipbody', class: 'tipbody', text: t.body }),
    t.ai ? h('p', { class: 'tipsend' }, 'Erst nach Ihrem Klick geht etwas an ' + (assistantInfo && assistantInfo.local ? 'das Sprachmodell im eigenen Netz' : PROVIDER_NAMES[assistantInfo && assistantInfo.provider] || 'den Anbieter') + ', Personen maskiert. ',
      h('a', { href: '#', onclick: ev => { ev.preventDefault(); showRequest(t.ai === 'heat' ? '/api/assist/heat' : '/api/assist/summary', { releaseId: t.releaseId }, reqBox); } }, 'Anzeigen, was gesendet wird')) : null,
    reqBox,
    h('div', { class: 'row wrap' },
      h('button', { type: 'button', class: 'btn s p', text: t.action, onclick: () => { closeTip(); runTip(t); } }),
      h('button', { type: 'button', class: 'btn s', text: 'Später', onclick: later }),
      h('button', { type: 'button', class: 'btn s ghost', text: 'Nicht mehr zeigen', onclick: never })));
  tipShowing = box;
  tipStack().append(box);
  if (!t.important) setTimeout(() => { if (tipShowing === box && !box.matches(':hover, :focus-within')) closeTip(); }, TIP_HIDE_MS);
}

/** Was «Übernehmen» tut: eine Korrektur über die gewohnte Schnittstelle (mit Rückgängig), eine KI-Hilfe oder hinführen. */
async function runTip(t) {
  if (t.fix) {
    try {
      await api(t.fix.do.url, t.fix.do.method, t.fix.do.body);
      await loadTips(true);
      doneToast(t.fix.done, t.fix.undo ? async () => { await api(t.fix.undo.url, t.fix.undo.method, t.fix.undo.body); await loadTips(true); reroute(); } : null);
      reroute();
    } catch (e) { fail(e); }
    return;
  }
  if (t.ai === 'summary') return summaryDialog(t.releaseId);
  if (t.ai === 'heat') return heatAssistDialog(t.releaseId);
  if (location.hash === t.href) route(); else location.hash = t.href;
}

/** Kurze Bestätigung mit «Rückgängig», 8 Sekunden sichtbar. */
function doneToast(text, undo) {
  const box = h('div', { class: 'tipdone', role: 'status' }, svg(['M20 6 9 17l-5-5']), h('span', { class: 'grow', text }),
    undo ? h('button', { type: 'button', class: 'btn s', text: 'Rückgängig', onclick: async () => { box.remove(); try { await undo(); toast('Rückgängig gemacht.'); } catch (e) { fail(e); } } }) : null);
  tipStack().prepend(box);
  setTimeout(() => box.remove(), 8000);
}

// Glocke mit Zahl offener Tipps in der Seitenleiste, öffnet das Tipp-Center.
// Kein aria-label: Der Name kommt aus dem sichtbaren Text («Tipps 2»), sonst weicht er je nach Zahl davon ab (axe label-content-name-mismatch).
const bellEl = h('button', { type: 'button', class: 'bell', title: 'Tipp-Center öffnen', 'aria-haspopup': 'dialog', onclick: () => toggleCenter() });
function drawBell() {
  const n = tipsShown().length;
  bellEl.replaceChildren(svg(['M6 8a6 6 0 0 1 12 0c0 7 3 9 3 9H3s3-2 3-9', 'M10.3 21a1.94 1.94 0 0 0 3.4 0']), h('span', { text: 'Tipps' }),
    n ? [' ', h('span', { class: 'bellnum', text: String(n) })] : null);
}
function toggleCenter(force) {
  let c = document.getElementById('tipcenter');
  if (c && !force) { c.remove(); bellEl.setAttribute('aria-expanded', 'false'); return; }
  if (c) c.remove();
  const list = tipsShown();
  c = h('div', { id: 'tipcenter', class: 'tipcenter noprint', role: 'dialog', 'aria-label': 'Tipp-Center' },
    h('div', { class: 'row' }, h('strong', { class: 'grow', text: 'Tipp-Center' }), h('a', { href: '#/konto', onclick: () => toggleCenter(), text: 'Einstellungen' }),
      h('button', { type: 'button', class: 'tipx', 'aria-label': 'Schliessen', onclick: () => toggleCenter() }, svg(['M18 6 6 18', 'M6 6l12 12']))),
    list.length ? h('div', { class: 'stack tight' }, ...list.map(t => h('button', { type: 'button', class: 'tipitem', onclick: () => { toggleCenter(); showTip(t); } },
      tipTag(t), h('span', { class: 'grow' }, h('strong', { text: t.title }), h('span', { class: 'muted', text: t.where })), t.important ? pill('wichtig', 'warn') : null)))
      : h('p', { class: 'muted', text: 'Gerade keine Tipps. Der Assistent meldet sich, wenn ihm etwas auffällt.' }));
  document.body.append(c);
  bellEl.setAttribute('aria-expanded', 'true');
  const first = c.querySelector('.tipitem, a'); if (first) first.focus();
  c.addEventListener('keydown', ev => { if (ev.key === 'Escape') { toggleCenter(); bellEl.focus(); } });
}

// ---------- Eigene Rückfragen statt prompt() und confirm() des Browsers ----------
// Browser-Popups zeigen Passwörter im Klartext, kennen kein Datumsfeld, prüfen keine Mindestlänge und werden in
// manchen eingebetteten Browsern unterdrückt. Beide Helfer geben ein Promise zurück: Text bzw. true, oder null/false.
function uiDialog(title, body, okText, danger, ready, setup) {
  return new Promise(resolve => {
    let result = null;
    const ok = h('button', { type: 'submit', class: 'btn ' + (danger ? 'danger' : 'p'), text: okText || 'OK' });
    const form = h('form', { method: 'dialog', class: 'stack' }, ...body,
      h('div', { class: 'row wrap' }, h('span', { class: 'grow' }),
        h('button', { type: 'button', class: 'btn', text: 'Abbrechen', onclick: () => d.close() }), ok));
    const d = h('dialog', { class: 'assistdlg uidlg', 'aria-label': title }, h('h2', { text: title }), form);
    form.addEventListener('submit', ev => { if (ok.disabled) { ev.preventDefault(); return; } result = ready ? ready() : true; });
    d.addEventListener('close', () => { d.remove(); resolve(result); });
    document.body.append(d); d.showModal();
    if (setup) setup(ok);
    const first = d.querySelector('input, textarea'); (first || ok).focus();
    if (first && first.select && first.type !== 'date') first.select();
  });
}
/** Fragt einen Text ab. type: text, password, date. min: Mindestlänge (ohne Leerzeichen am Rand), match: genau dieser Wert. */
function uiAsk(title, label, opts) {
  const o = opts || {};
  const input = h(o.multiline ? 'textarea' : 'input', { type: o.multiline ? undefined : (o.type || 'text'), value: o.value || '', rows: o.multiline ? 3 : undefined,
    autocomplete: o.type === 'password' ? 'new-password' : 'off', placeholder: o.placeholder, maxlength: o.max || undefined, min: o.type === 'date' ? o.minDate : undefined });
  const hint = h('span', { class: 'help', 'aria-live': 'polite' });
  const check = () => {
    const v = o.type === 'password' ? input.value : input.value.trim();
    const short = o.min ? Math.max(0, o.min - v.length) : 0;
    const okay = (o.optional || v.length > 0) && short === 0 && (o.match === undefined || v === o.match);
    hint.textContent = short && v.length ? 'Noch ' + short + ' Zeichen' : o.match !== undefined && v && v !== o.match ? 'Stimmt noch nicht überein.' : (o.help || '');
    return okay;
  };
  return uiDialog(title, [o.text ? h('p', { class: 'mt0', text: o.text }) : null, h('label', { class: 'f' }, label, input), hint],
    o.ok, o.danger, () => o.type === 'password' ? input.value : input.value.trim(),
    ok => { const sync = () => { ok.disabled = !check(); }; input.addEventListener('input', sync); sync(); });
}
/** Ja/Nein-Rückfrage. Gibt true nur bei «OK» zurück. */
async function uiConfirm(title, text, opts) {
  const o = opts || {};
  return (await uiDialog(title, String(text).split('\n\n').map(t => h('p', { class: 'mt0 prewrap', text: t })), o.ok || 'OK', o.danger)) === true;
}

/** Überschreibschutz: Hat jemand anders inzwischen gespeichert (409 mit conflict), fragt die App, ob neu geladen werden soll.
 *  Bleibt die Person, steht ihr Formular noch da, damit sie ihre Eingaben abschreiben kann. true, wenn es ein solcher Konflikt war. */
async function editConflict(e, reload) {
  if (!(e instanceof ApiError) || e.status !== 409 || !(e.body && e.body.conflict)) return false;
  if (await uiConfirm('Inzwischen geändert', e.message + '\n\nJetzt neu laden? Ihre Eingaben in diesem Formular gehen dabei verloren.', { ok: 'Neu laden' })) reload();
  return true;
}

// ---------- Dialoge der KI-Hilfen ----------
function assistDialog(title, ...kids) {
  const d = h('dialog', { class: 'assistdlg', 'aria-label': title },
    h('div', { class: 'row' }, h('h2', { class: 'grow', text: title }), h('button', { type: 'button', class: 'tipx', 'aria-label': 'Schliessen', onclick: () => d.close() }, svg(['M18 6 6 18', 'M6 6l12 12']))), ...kids);
  d.addEventListener('close', () => d.remove());
  document.body.append(d); d.showModal();
  return d;
}
const sentLine = (what) => h('p', { class: 'muted', text: (assistantInfo && assistantInfo.local ? 'Geht an das Sprachmodell im eigenen Netz: ' : 'Geht mit Ihrem Firmenkonto an ' + (PROVIDER_NAMES[assistantInfo && assistantInfo.provider] || 'den Anbieter') + ': ') + what + ' Personen, E-Mail-Adressen und Telefonnummern sind maskiert. Im Audit steht nur, dass Sie die Hilfe genutzt haben.' });

async function summaryDialog(rid) {
  await ensureAssistant();
  const out = h('div', { class: 'stack' }), req = h('div');
  const get = async (btn) => {
    btn.disabled = true; out.replaceChildren(note('Der Assistent schreibt …', 'info'));
    try {
      const r = await api('/api/assist/summary', 'POST', { releaseId: rid });
      const ta = h('textarea', { rows: '5', value: r.text, 'aria-label': 'Vorschlag für die Zusammenfassung' });
      out.replaceChildren(h('span', { class: 'pill ai', text: 'Vorschlag, bitte prüfen' }), ta,
        h('div', { class: 'row' }, h('button', { type: 'button', class: 'btn p', text: 'Kopieren', onclick: () => navigator.clipboard && navigator.clipboard.writeText(ta.value).then(() => toast('Kopiert. Zum Beispiel ins Deckblatt oder die Mail an die Geschäftsleitung einfügen.')) }),
          h('button', { type: 'button', class: 'btn', text: 'Neu vorschlagen', onclick: ev => get(ev.target) })),
        h('p', { class: 'muted', text: 'Nichts wird gespeichert. Sie entscheiden, wo Sie den Text verwenden.' }));
    } catch (e) { out.replaceChildren(note(e.message, 'bad')); }
    btn.disabled = false;
  };
  const btn = h('button', { type: 'button', class: 'btn p', text: 'Vorschlag holen', onclick: ev => get(ev.target) });
  assistDialog('Zusammenfassung für die Geschäftsleitung', sentLine('Titel, Kategorie und Fachtext (sonst Beschreibung) der Einträge.'),
    h('div', { class: 'row' }, btn, h('a', { href: '#', onclick: ev => { ev.preventDefault(); showRequest('/api/assist/summary', { releaseId: rid }, req); } }, 'Anzeigen, was gesendet wird')), req, out);
}

async function heatAssistDialog(rid) {
  await ensureAssistant();
  const out = h('div', { class: 'stack' }), req = h('div');
  const get = async (btn) => {
    btn.disabled = true; out.replaceChildren(note('Der Assistent sucht passende Changes …', 'info'));
    try {
      const r = await api('/api/assist/heat', 'POST', { releaseId: rid });
      if (r.nothing) { out.replaceChildren(note('Alle Changes sind schon einem Release zugeordnet.', 'ok')); btn.disabled = false; return; }
      if (!r.hints.length) { out.replaceChildren(note('Der Assistent hat keinen Change gefunden, der klar zu diesem Release passt.', 'info')); btn.disabled = false; return; }
      const boxes = r.hints.map(x => ({ x, cb: h('input', { type: 'checkbox', checked: true, 'aria-label': 'Change ' + x.number + ' anhängen' }) }));
      out.replaceChildren(h('span', { class: 'pill ai', text: 'Vorschlag, bitte prüfen' }),
        ...boxes.map(({ x, cb }) => h('label', { class: 'checkline' }, cb, h('span', null, h('strong', { text: x.number + ' · ' + x.subject }), h('br'), h('span', { class: 'muted', text: x.reason })))),
        h('div', null, h('button', { type: 'button', class: 'btn p', text: 'Ausgewählte als Einträge anhängen', onclick: async () => {
          const numbers = boxes.filter(b => b.cb.checked).map(b => b.x.number);
          if (!numbers.length) return;
          try {
            const res = await api('/api/heat/changes/entries', 'POST', { releaseId: rid, numbers });
            d.close(); await loadTips(true);
            doneToast(res.created.length + (res.created.length === 1 ? ' Eintrag' : ' Einträge') + ' als Entwurf angelegt.',
              res.created.length ? async () => { for (const id of res.created) await api('/api/entries/' + id, 'DELETE'); await loadTips(true); reroute(); } : null);
            reroute();
          } catch (e) { fail(e); } } })));
    } catch (e) { out.replaceChildren(note(e.message, 'bad')); }
    btn.disabled = false;
  };
  const btn = h('button', { type: 'button', class: 'btn p', text: 'Vorschlag holen', onclick: ev => get(ev.target) });
  const d = assistDialog('Passende Changes finden', sentLine('Nummer, Titel und Kurzbeschreibung von höchstens 40 Changes ohne Release, dazu die Applikationen des Releases.'),
    h('div', { class: 'row' }, btn, h('a', { href: '#', onclick: ev => { ev.preventDefault(); showRequest('/api/assist/heat', { releaseId: rid }, req); } }, 'Anzeigen, was gesendet wird')), req, out);
}

/** Kurznamen für Tickets mit KI: Vorschläge holen, prüfen, angehakte übernehmen. Gespeichert wird erst mit «Übernehmen». */
async function namesDialog(kind, rows) {
  await ensureAssistant();
  const numbers = rows.slice(0, 40).map(c => c.number);
  const out = h('div', { class: 'stack' }), req = h('div');
  const get = async (btn) => {
    btn.disabled = true; out.replaceChildren(note('Der Assistent schlägt Kurznamen vor …', 'info'));
    try {
      const r = await api('/api/assist/heat-names', 'POST', { kind, numbers });
      if (!r.hints.length) { out.replaceChildren(note('Der Assistent hat keinen brauchbaren Vorschlag geliefert.', 'info')); btn.disabled = false; return; }
      const byNo = Object.fromEntries(rows.map(c => [c.number, c]));
      const boxes = r.hints.map(x => ({ x, cb: h('input', { type: 'checkbox', checked: true, 'aria-label': 'Kurzname für ' + x.number + ' übernehmen' }),
        inp: h('input', { value: x.title, maxlength: '120', 'aria-label': 'Kurzname für ' + x.number }) }));
      out.replaceChildren(h('span', { class: 'pill ai', text: 'Vorschlag, bitte prüfen' }),
        ...boxes.map(({ x, cb, inp }) => h('div', { class: 'checkline namehint' }, cb, h('div', { class: 'grow stack tight' },
          h('span', { class: 'muted mono', text: HEAT_LABEL[kind] + ' ' + x.number + ' · ' + ((byNo[x.number] || {}).original || '') }), inp))),
        h('div', null, h('button', { type: 'button', class: 'btn p', text: 'Angehakte übernehmen', onclick: async (ev) => {
          ev.target.disabled = true;
          let n = 0, moved = 0;
          try {
            for (const b of boxes.filter(b => b.cb.checked && b.inp.value.trim())) {
              const res = await api('/api/heat/' + kind + '/' + encodeURIComponent(b.x.number) + '/short', 'PUT', { title: b.inp.value.trim() }); n++; moved += res.updated;
            }
            d.close(); toast(n + (n === 1 ? ' Kurzname' : ' Kurznamen') + ' übernommen' + (moved ? ', ' + moved + (moved === 1 ? ' Eintrag' : ' Einträge') + ' umbenannt.' : '.'), 'ok'); route();
          } catch (e) { ev.target.disabled = false; fail(e); } } })));
    } catch (e) { out.replaceChildren(note(e.message, 'bad')); }
    btn.disabled = false;
  };
  const btn = h('button', { type: 'button', class: 'btn p', text: 'Vorschläge holen', onclick: ev => get(ev.target) });
  const d = assistDialog('Kurznamen vorschlagen', sentLine('Nummer und Original-Titel von ' + numbers.length + (numbers.length === 1 ? ' Ticket.' : ' Tickets.')),
    h('div', { class: 'row' }, btn, h('a', { href: '#', onclick: ev => { ev.preventDefault(); showRequest('/api/assist/heat-names', { kind, numbers }, req); } }, 'Anzeigen, was gesendet wird')), req, out);
}

/** Text prüfen im Eintrag: Regeln sofort (ohne KI), auf Wunsch auch der Assistent. */
function textCheck(input) {
  const out = h('div', { class: 'stack tight' });
  const draw = (issues, withAi) => out.replaceChildren(issues.length
    ? h('ul', { class: 'issues' }, ...issues.map(i => h('li', null, h('span', { class: 'tiptag ' + (i.source === 'KI' ? 'ai' : 'rule'), text: i.source }), ' ',
      h('strong', { text: '«' + i.text + '»' }), ' ' + i.reason + (i.suggestion ? '. Vorschlag: ' + i.suggestion : ''))))
    : note(withAi ? 'Nichts gefunden, auch der Assistent nicht.' : 'Die Regeln haben nichts gefunden.', 'ok'),
    !withAi && helperOn('check') ? h('div', { class: 'row' }, h('button', { type: 'button', class: 'btn s', text: 'Auch mit KI prüfen (Fachjargon)', onclick: () => run(true) }),
      h('span', { class: 'help', text: 'Nur dieser Text geht an den Assistenten, Personen maskiert.' })) : null);
  const run = async (ai) => {
    if (!input.value.trim()) { out.replaceChildren(note('Das Feld ist noch leer. Geprüft wird der Text, der hier steht.', 'info')); return; }
    out.replaceChildren(note(ai ? 'Der Assistent prüft …' : 'Prüfe …', 'info'));
    try { draw((await api('/api/assist/check', 'POST', { text: input.value, ai })).issues, ai); } catch (e) { out.replaceChildren(note(e.message, 'bad')); }
  };
  return h('div', { class: 'stack tight' }, h('div', null, h('button', { type: 'button', class: 'btn s', text: 'Text prüfen', onclick: () => run(false) })), out);
}

/** Kategorie, Auswirkung und Unterbruch vorschlagen. «Übernehmen» füllt nur das Formular, gespeichert wird wie immer. */
function fieldsAssist(inp, eid) {
  const out = h('div');
  const run = async (btn) => {
    btn.disabled = true; out.replaceChildren(note('Der Assistent schlägt vor …', 'info'));
    try {
      const r = await api('/api/assist/fields', 'POST', { entryId: eid, title: inp.title.value, description: inp.description.value, tech: inp.textTech.value });
      const hnt = r.hint;
      if (!hnt) { out.replaceChildren(note('Kein sicherer Vorschlag. Bitte selbst wählen.', 'info')); btn.disabled = false; return; }
      const parts = [['Art', hnt.category], ['Auswirkung', hnt.impactLevel], ['Unterbrechung', hnt.downtime]].filter(([, v]) => v);
      out.replaceChildren(h('div', { class: 'aihint' }, h('span', { class: 'tiptag ai', text: 'Mit KI' }),
        h('span', { class: 'grow' }, parts.map(([k, v]) => k + ': ' + v).join(' · ') + (hnt.reason ? '. ' + hnt.reason : '')),
        h('button', { type: 'button', class: 'btn s p', text: 'Übernehmen', onclick: () => {
          const set = (sel, v) => { if (v) { sel.value = v; sel.dispatchEvent(new Event('input', { bubbles: true })); } };
          set(inp.category, hnt.category); set(inp.impactLevel, hnt.impactLevel); set(inp.downtime, hnt.downtime);
          out.replaceChildren(note('Übernommen. Bitte prüfen und speichern.', 'ok')); } })));
    } catch (e) { out.replaceChildren(note(e.message, 'bad')); }
    btn.disabled = false;
  };
  return h('div', { class: 'stack tight' }, h('div', { class: 'row' }, h('button', { type: 'button', class: 'btn s', text: '✦ Art und Auswirkung vorschlagen', onclick: ev => run(ev.target) }),
    h('span', { class: 'help', text: 'Nur Titel, Beschreibung und technische Details gehen an den Assistenten, Personen maskiert.' })), out);
}

/** Release Notes für drei Leser: Kunde und Fachbereich, IT und Betrieb, Geschäftsleitung. Mit Selbstprüfung nach Regeln. */
function notesDialog(rid, start) {
  const AUD = [['kunde', 'Kunde und Fachbereich'], ['it', 'IT und Betrieb'], ['gl', 'Geschäftsleitung']];
  const out = h('div', { class: 'stack' }), req = h('div'), tabs = h('div', { class: 'row wrap', role: 'tablist' });
  let cur = start || 'kunde';
  const cache = {};
  const show = (aud) => {
    cur = aud;
    tabs.replaceChildren(...AUD.map(([k, t]) => h('button', { type: 'button', role: 'tab', 'aria-selected': String(k === cur), class: 'btn s' + (k === cur ? ' p' : ''), text: t, onclick: () => show(k) })));
    req.replaceChildren();
    const d = cache[aud];
    if (!d) { out.replaceChildren(h('div', { class: 'row' }, h('button', { type: 'button', class: 'btn ai', text: 'Entwurf schreiben', onclick: ev => get(ev.currentTarget) }),
      h('a', { href: '#', onclick: ev => { ev.preventDefault(); showRequest('/api/assist/notes', { releaseId: rid, audience: cur }, req); } }, 'Anzeigen, was gesendet wird'))); return; }
    const text = d.head + '\n\n' + d.points.map(p => '• ' + p).join('\n');
    out.replaceChildren(h('span', { class: 'pill ai', text: 'Entwurf, bitte prüfen' }),
      h('div', { class: 'notesdraft' }, h('h3', { text: d.head }), h('ul', null, ...d.points.map(p => h('li', { text: p })))),
      h('ul', { class: 'checks' }, ...d.checks.map(x => h('li', { class: x.ok ? 'ok' : 'open', text: (x.ok ? '✓ ' : '! ') + x.text }))),
      h('div', { class: 'row' }, h('button', { type: 'button', class: 'btn p', text: 'Kopieren', onclick: () => navigator.clipboard && navigator.clipboard.writeText(text).then(() => toast('Kopiert, z. B. für die Mail an die Bank oder das Deckblatt.')) }),
        h('button', { type: 'button', class: 'btn', text: 'Neu formulieren', onclick: ev => { delete cache[cur]; get(ev.currentTarget); } })));
  };
  const get = async (btn) => {
    if (btn) btn.disabled = true;
    const aud = cur;
    out.replaceChildren(note('Der Assistent schreibt …', 'info'));
    try { cache[aud] = await api('/api/assist/notes', 'POST', { releaseId: rid, audience: aud }); if (cur === aud) show(aud); }
    catch (e) { out.replaceChildren(note(e.message, 'bad')); }
  };
  assistDialog('Release Notes entwerfen', sentLine('Titel, Art, Auswirkung und Unterbruch aller Einträge, dazu je nach Leser Fachtext, technische Details oder Management-Text.'), tabs, req, out);
  show(cur);
}

/** Fehlende Fach- und Management-Texte aller Einträge auf einmal entwerfen, prüfen, angehakte übernehmen. */
async function textsDialog(rid) {
  await ensureAssistant();
  const out = h('div', { class: 'stack' }), req = h('div');
  const get = async (btn) => {
    btn.disabled = true; out.replaceChildren(note('Der Assistent schreibt die Texte …', 'info'));
    try {
      const r = await api('/api/assist/texts', 'POST', { releaseId: rid });
      if (r.nothing) { out.replaceChildren(note('Alle Einträge haben ihre Texte.', 'ok')); return; }
      if (!r.drafts.length) { out.replaceChildren(note('Der Assistent hat keinen brauchbaren Vorschlag geliefert.', 'info')); btn.disabled = false; return; }
      const rows = r.drafts.map(d => ({ d, cb: h('input', { type: 'checkbox', checked: !d.issues.length, 'aria-label': 'Texte für ' + d.title + ' übernehmen' }),
        b: d.business ? h('textarea', { rows: '3', value: d.business, 'aria-label': 'Fachtext für ' + d.title }) : null,
        m: d.mgmt ? h('textarea', { rows: '2', value: d.mgmt, 'aria-label': 'Management-Text für ' + d.title }) : null }));
      out.replaceChildren(h('span', { class: 'pill ai', text: 'Vorschlag, bitte prüfen' }),
        ...rows.map(({ d, cb, b, m }) => h('div', { class: 'checkline textdraft' }, cb, h('div', { class: 'grow stack tight' }, h('strong', { text: d.title }),
          b ? h('label', { class: 'stack tight' }, h('span', { class: 'muted', text: 'Fachbereich' }), b) : null,
          m ? h('label', { class: 'stack tight' }, h('span', { class: 'muted', text: 'Management' }), m) : null,
          d.issues.length ? note('Regel: ' + d.issues.map(i => '«' + i.text + '» ' + i.reason).join(' · '), 'warn') : null))),
        h('div', null, h('button', { type: 'button', class: 'btn p', text: 'Angehakte übernehmen', onclick: async ev => {
          const picked = rows.filter(x => x.cb.checked);
          if (!picked.length) { toast('Nichts angehakt.'); return; }
          const b = ev.currentTarget; b.disabled = true; let n = 0;
          try { for (const x of picked) { const res = await api('/api/entries/' + x.d.entryId + '/texts', 'POST', { business: x.b ? x.b.value : '', mgmt: x.m ? x.m.value : '' }); if (res.filled) n++; }
            dlg.close(); toast(n === 1 ? '1 Eintrag ergänzt.' : n + ' Einträge ergänzt.', 'ok'); }
          catch (e) { b.disabled = false; fail(n ? new Error(e.message + ' (' + n + ' davor schon ergänzt)') : e); }
          finally { route(); } } })));
    } catch (e) { out.replaceChildren(note(e.message, 'bad')); btn.disabled = false; }
  };
  const dlg = assistDialog('Fehlende Fachtexte entwerfen', sentLine('Titel, Beschreibung, technische Details, Systeme und Unterbruch der Einträge ohne Fachtext (höchstens 20).'),
    h('div', { class: 'row' }, h('button', { type: 'button', class: 'btn ai', text: 'Vorschläge holen', onclick: ev => get(ev.currentTarget) }),
      h('a', { href: '#', onclick: ev => { ev.preventDefault(); showRequest('/api/assist/texts', { releaseId: rid }, req); } }, 'Anzeigen, was gesendet wird')), req, out);
}

/** «Fragen Sie das Release»: Chat mit dem Kontext des Release. Antworten mit Quellen, höchstens eine Aktion als Vorschlag. */
function askDialog(rid, first) {
  const turns = [], log = h('div', { class: 'stack asklog' }), req = h('div');
  const q = h('input', { type: 'text', 'aria-label': 'Frage an das Release', maxlength: '500', placeholder: 'Weitere Frage …' });
  const act = (a) => a.client
    ? h('button', { type: 'button', class: 'btn s p', text: a.label, onclick: () => { dlg.close(); a.client === 'texts' ? textsDialog(rid) : notesDialog(rid, a.client.split(':')[1]); } })
    : a.href ? h('button', { type: 'button', class: 'btn s p', text: a.label, onclick: () => { dlg.close(); location.hash = a.href; } })
    : fixBtn(a, true);
  const ask = async (text) => {
    log.append(h('div', { class: 'askq', text }));
    const wait = note('Der Assistent denkt nach …', 'info'); log.append(wait);
    try {
      const r = await api('/api/assist/ask', 'POST', { releaseId: rid, question: text, history: turns.slice(-4) });
      wait.remove();
      turns.push({ q: text, a: r.answer });
      log.append(h('div', { class: 'aska stack tight' }, h('div', { text: r.answer }),
        r.sources.length ? h('div', { class: 'muted', text: 'Quellen: ' + r.sources.join(' · ') }) : null,
        r.action ? h('div', { class: 'row' }, act(r.action), h('span', { class: 'muted', text: 'Erst Ihr Klick führt das aus.' })) : null));
    } catch (e) { wait.replaceWith(note(e.message, 'bad')); }
    log.scrollTop = log.scrollHeight;
  };
  const dlg = assistDialog('Fragen Sie das Release', sentLine('Einträge (gekürzt, ohne Testnachweise), was bis Go fehlt, Warnungen, Incidents nach dem Go-Live und die letzten drei Releases des Kunden.'),
    h('div', null, h('a', { href: '#', onclick: ev => { ev.preventDefault(); showRequest('/api/assist/ask', { releaseId: rid, question: q.value || first }, req); } }, 'Anzeigen, was gesendet wird')), req,
    log, h('form', { class: 'row askrow', onsubmit: ev => { ev.preventDefault(); const t = q.value.trim(); if (t) { q.value = ''; ask(t); } } },
      h('div', { class: 'grow' }, q), h('button', { class: 'btn ai', text: 'Fragen' })));
  ask(first);
}

/** «Mein Konto»: wie viele Tipps, und ausgeblendete wieder einschalten. */
async function tipsCard() {
  if (!canWork()) return null;
  let d; try { d = await api('/api/tips'); } catch { return null; }
  const modes = [['an', 'Alle Tipps', 'Höchstens drei pro Stunde, Wichtiges immer.'], ['wichtig', 'Nur wichtige', 'Zum Beispiel Freeze oder offener Incident.'], ['aus', 'Keine Popups', 'Tipps stehen nur im Tipp-Center bei der Glocke.']];
  const card = h('div', { class: 'card stack' }, h('h2', { text: 'Tipps vom Assistenten' }),
    h('p', { class: 'muted', text: 'Der Assistent erkennt nach festen Regeln, was fehlt oder schiefgehen kann, und meldet sich mit einem Popup. Dafür geht nichts an eine KI.' }),
    h('fieldset', { class: 'stack' }, h('legend', { class: 'kicker', text: 'Popups' }), ...modes.map(([k, t, s]) => h('label', { class: 'choice' + (d.mode === k ? ' on' : '') },
      h('input', { type: 'radio', name: 'tipmode', value: k, checked: d.mode === k, onchange: async () => { try { await api('/api/tips/prefs', 'PUT', { mode: k }); await loadTips(true); toast('Gespeichert.'); accountPage(); } catch (e) { fail(e); } } }),
      h('span', null, h('strong', { text: t }), h('br'), h('span', { class: 'muted', text: s }))))));
  const labels = Object.fromEntries(d.kinds.map(k => [k.kind, k.label]));
  if (d.muted.length) card.append(h('h3', { text: 'Ausgeblendet' }), ...d.muted.map(k => h('div', { class: 'row' }, h('span', { class: 'grow', text: labels[k] || k }),
    h('button', { type: 'button', class: 'btn s', text: 'Wieder zeigen', onclick: async () => { try { await api('/api/tips/prefs', 'PUT', { unmute: k }); await loadTips(true); accountPage(); } catch (e) { fail(e); } } }))));
  return card;
}

/** Pflichtfelder vorfüllen: aus Heat, Applikationsliste und früheren Einträgen nach Regeln, auf Wunsch die Texte mit KI.
 * «Übernehmen» füllt nur das Formular; gespeichert wird wie immer. Testnachweis, Rollback und Person kommen nie aus der KI. */
function prefillCard(inp, eid) {
  const out = h('div', { class: 'stack tight' });
  const KEYS = ['title', 'description', 'category', 'reference', 'owner', 'testEvidence', 'rollback', 'impactLevel', 'downtime', 'impact', 'textBusiness', 'textMgmt', 'textTech'];
  const current = () => Object.fromEntries(KEYS.map(k => [k, inp[k].value]));
  let rows = [];
  const tagOf = (s) => s === 'KI' ? h('span', { class: 'tiptag ai', text: 'Mit KI' }) : s === 'Heat' ? h('span', { class: 'tiptag heat', text: 'Ticket' }) : h('span', { class: 'tiptag rule', text: 'Regel' });
  const draw = (msg) => {
    const empty = ['textBusiness', 'textMgmt'].filter(k => !inp[k].value.trim() && !rows.some(r => r.field === k));
    out.replaceChildren(
      msg ? note(msg, 'info') : null,
      rows.length ? h('div', { class: 'scroll' }, h('table', { class: 'prefill' },
        h('thead', null, h('tr', null, ...['Nehmen', 'Feld', 'Vorschlag', 'Quelle'].map(t => h('th', { text: t })))),
        h('tbody', null, ...rows.map(r => h('tr', null,
          h('td', null, h('input', { type: 'checkbox', checked: r.on, 'aria-label': r.label + ' übernehmen', onchange: ev => { r.on = ev.target.checked; } })),
          h('td', null, h('strong', { text: r.label })), h('td', { text: r.value }),
          h('td', null, tagOf(r.source), h('br'), h('span', { class: 'help', text: r.from }))))))) : null,
      h('div', { class: 'row wrap' },
        rows.length ? h('button', { type: 'button', class: 'btn p s', text: 'Ausgewählte übernehmen', onclick: () => {
          const taken = rows.filter(r => r.on);
          for (const r of taken) { inp[r.field].value = r.value; inp[r.field].dispatchEvent(new Event('input', { bubbles: true })); }
          rows = rows.filter(r => !r.on);
          draw(taken.length + (taken.length === 1 ? ' Feld' : ' Felder') + ' ins Formular übernommen. Bitte prüfen und speichern.');
          if (taken.some(r => r.field.startsWith('text'))) { const d = inp.textBusiness.closest('details'); if (d) d.open = true; } } }) : null,
        empty.length && helperOn('text') ? h('button', { type: 'button', class: 'btn s', text: 'Texte mit KI vorschlagen', onclick: ev => askAi(ev.target, empty) }) : null,
        empty.length && helperOn('text') ? h('span', { class: 'help', text: 'Für Fachtext und Management-Kurzfassung. Es gehen nur Titel, Beschreibung und technische Details an den Assistenten, Personen maskiert.' }) : null));
  };
  const askAi = async (btn, fields) => {
    btn.disabled = true;
    const pick = (k) => (rows.find(r => r.field === k && r.on) || {}).value || inp[k].value;
    try {
      for (const k of fields) {
        const r = await api('/api/entries/' + eid + '/suggest', 'POST', { audience: k === 'textBusiness' ? 'fach' : 'mgmt', title: pick('title'), description: pick('description'), textTech: pick('textTech') });
        rows.push({ field: k, label: k === 'textBusiness' ? 'Fachtext für die Bank' : 'Management-Kurzfassung', value: r.text, source: 'KI', from: 'Aus Titel, Beschreibung und technischen Details, Personen maskiert', on: true });
      }
      draw();
    } catch (e) { draw(e.message); }
  };
  const run = async (btn) => {
    btn.disabled = true;
    try {
      const r = await api('/api/entries/' + eid + '/prefill', 'POST', { fields: current() });
      rows = r.proposals.map(p => Object.assign({ on: true }, p));
      draw(rows.length ? null : 'Keine Vorschläge aus dem Ticket-System oder früheren Einträgen. Tipp: zuerst das Ticket wählen, dann nochmals.');
    } catch (e) { draw(e.message); }
    btn.disabled = false;
  };
  return h('section', { class: 'card stack prefillcard' },
    h('div', { class: 'row wrap' }, h('span', { class: 'tiptag rule', text: 'Assistent' }), h('strong', { class: 'grow', text: 'Leere Felder vorausfüllen' }),
      h('button', { type: 'button', class: 'btn s', text: 'Vorschläge holen', onclick: ev => run(ev.target) })),
    h('p', { class: 'help', text: 'Aus dem Change, der Applikationsliste und früheren Einträgen, ohne KI. Testnachweis und Rollback kommen nie aus der KI und nie aus alten Releases. Jeder Vorschlag zeigt seine Quelle.' }),
    out);
}

function helpPage() {
  const steps = [['Release anlegen', 'Unter «Releases» ein Release für einen Kunden erfassen. Es startet als Entwurf und wird zum aktuellen Release in der Seitenleiste.'],
    ['Einträge sammeln', 'Einträge auf dem Board von Hand erfassen oder unter «Bibliothek» mit «Importieren» bestehende Word-, Excel- und CSV-Dateien einspielen. Die Import-Vorschau zeigt mit einer Ampel, wie sicher jeder Eintrag erkannt wurde.'],
    ['Auf dem Board bearbeiten', 'Ein Klick auf eine Karte öffnet rechts das Detail-Panel mit den Texten für IT, Fachbereich und Management, dem Überblick und den Kommentaren. Mit @Benutzername holen Sie Kolleginnen und Kollegen dazu. Ist ein Assistent eingerichtet, schlägt er die Texte für Fachbereich und Management vor.'],
    ['Einführung planen', 'Im Kalender sehen Sie Freeze-Fenster, Wartungstage und andere Releases. Wählen Sie ein Datum, prüft das Tool Konflikte, bevor Sie das Release verschieben.'],
    ['Gates erfüllen', 'Das Cockpit zeigt, was vor dem Go erfüllt sein muss: vollständige Einträge, getesteter Rollback bei hohem Risiko, geprüfte Einträge, kein Freeze am Einführungstag und Texte für alle Zielgruppen. Die Liste «Zu tun» unter der Go-Linie nennt alles an einem Ort: was das Go blockiert, Neues vom Autopiloten, Warnungen und wer was erledigen muss.'],
    ['Go oder No-Go', 'Sind alle Gates grün, erteilt eine Person mit der Rolle Freigeber das Go. Das versiegelt die Fassung mit einem Prüfwert. Wer mitgeschrieben hat, darf je nach Einstellung unter «Freigabe» nicht oder nur mit Begründung freigeben. Ein No-Go braucht eine Begründung.'],
    ['Verteilen und Kenntnisnahme', 'Unter «Verteilen» erfassen Sie Empfänger je Zielgruppe. Jede Person erhält einen eigenen Link, liest ihre Fassung ohne Anmeldung, bestätigt «gelesen und verstanden» oder stellt eine Frage. Das Cockpit zählt die Bestätigungen.'],
    ['Vorankündigen', 'Unter «Verteilen» tragen Sie das Wartungsfenster ein und schalten die Vorankündigung 7 und 1 Tag vorher ein. Die App schreibt den Text selbst und schickt bei einem neuen Termin eine Korrektur.'],
    ['Go-Live-Tag', 'Im Tab «Go-Live» planen Sie den Ablauf mit Uhrzeit, Person und Point of no Return, übernehmen ihn auf Wunsch aus einem früheren Release und haken ihn am Einführungstag ab. Ein Rollback braucht einen Grund. Empfänger sehen den Stand über ihren Link.'],
    ['Nachbetrachtung', 'Am Tag nach der Einführung erscheint im Cockpit die Nachbetrachtung: Ergebnis, was nicht wie geplant lief, und eine Lehre. Erst danach lässt sich das Release archivieren. Die Lehre zeigt das Cockpit bei späteren Releases derselben Applikation. Danach fragt das Cockpit, welche neuen Versionen in die Applikationsliste übernommen werden; jede Applikation zeigt dann «Zuletzt aktualisiert in» mit dem Release.'],
    ['Nachweisen', 'Im Prüfer-Modus prüfen Sie Siegel und Audit-Kette, laden das Nachweis-Paket als ZIP und sehen mit der Zeitreise jeden früheren Stand. Externe Prüfer erhalten einen befristeten Lese-Link.']];
  const faq = [['Gibt es eine einfachere Arbeitsweise ohne Prüfung?', 'Ja. Unter Einstellungen › Arbeitsweise schaltet ein Administrator den «Einfachen Modus» ein. Dann gibt es nur Entwurf und Veröffentlicht: Einträge mit Titel und Beschreibung erfassen und mit «Als PDF veröffentlichen» eine versiegelte Fassung ins Archiv legen. Gates, Vier-Augen-Freigabe, Go-Live, Verteilen und Prüfer-Modus sind ausgeblendet, aber nicht gelöscht. Zurückschalten geht jederzeit.'],
    ['Kann ein Change oder Incident ohne CAB-Freigabe ins Release?', 'Ja, als Ausnahme. Im Eintrag «Ohne CAB-Freigabe ins Release nehmen» ankreuzen und begründen, oder beim Anhängen aus Bibliothek › Tickets «ohne CAB-Freigabe» wählen. Das Gate «Changes vom CAB genehmigt» zählt den Eintrag dann als erledigt und nennt ihn im Cockpit. Begründung, Person und Zeit stehen im Audit-Trail und in der versiegelten Fassung.'],
    ['Warum ist «Go erteilen» gesperrt?', 'Neben dem Knopf steht der Grund: offene Gates, fehlende Rolle Freigeber oder Sie haben selbst an diesem Release geschrieben.'],
    ['Wie übernehme ich unsere Applikationsliste?', 'Unter «Bibliothek», Tab «Applikationen», auf «Aus Excel oder Word importieren» klicken. Sie wählen das Tabellenblatt oder die Tabelle im Word-Dokument, ordnen die Spalten zu und sehen vor dem Speichern, was neu ist und was sich ändert. Name und Kunde erkennen eine Applikation wieder, ein zweiter Import aktualisiert also statt doppelt anzulegen. Im Cockpit verknüpfen Sie ein Release mit den betroffenen Applikationen.'],
    ['Kann ich eine ganze Datei mit allen Blättern übernehmen?', 'Ja. Beim Import wählen Sie je Blatt oder Word-Tabelle das Ziel: Applikationsliste, eigene Liste (z. B. Server, alle Spalten), Formular (Tabellen mit nur einer Zeile, etwa Unterzeichnungen) oder überspringen. Alles wird in einem Schritt gespeichert und steht danach unter «Listen».'],
    ['Wie entferne ich eine geladene Datei wieder?', 'Im ersten Schritt neben dem Dateinamen auf «Datei entfernen» klicken, in den weiteren Schritten auf «Abbrechen und Datei entfernen». Gespeichert wird erst mit «Alles speichern».'],
    ['Wie finde ich schnell etwas?', 'Strg K (auf dem Mac Cmd K) öffnet die Suche. Sie findet Releases, Einträge des aktuellen Release und alle Seiten. Pfeiltasten und Enter genügen.'],
    ['Jemand anderes bearbeitet denselben Eintrag.', 'Der Eintrag ist während der Bearbeitung für zwei Minuten gesperrt. Sie sehen, wer daran arbeitet, und können kommentieren. Speichert jemand eine veraltete Fassung, zeigt die App den aktuellen Stand statt ihn zu überschreiben.'],
    ['Wie entferne ich einen Eintrag?', 'Im Board auf der Karte «Entfernen» drücken und bestätigen, als Autor oder Administrator. Das steht im Audit-Trail. Ein Ticket bleibt dabei im Ticket-System unverändert. War das Release schon freigegeben, braucht es danach eine neue Freigabe.'],
    ['Wie lösche ich ein Release?', 'In der Release-Liste mit dem Papierkorb oder im Cockpit mit «Entwurf löschen …», als Autor oder Administrator, mit Eingabe des Namens zur Bestätigung. Das geht nur, solange das Release nie versiegelt wurde. Versiegelte Releases bleiben als Nachweis erhalten und lassen sich archivieren. Archivierte Releases kann eine administrierende Person im Cockpit mit «Archiviertes Release löschen …» zum Löschen beantragen; eine zweite bestätigt. Im Archiv bleibt pro Fassung ein Platzhalter mit Prüfwert.'],
    ['Kann ich eine freigegebene Fassung korrigieren?', 'Die versiegelte Fassung bleibt unverändert im Archiv. Eine Korrektur öffnet das Release wieder und braucht ein neues Go. «Änderungen seit Freigabe» zeigt den Unterschied.'],
    ['Was geht per E-Mail hinaus?', 'Nur der persönliche Link für die Empfänger, wenn ein SMTP-Server eingerichtet ist. Ohne Mailserver zeigt das Tool die Links zum Kopieren.'],
    ['Verlassen Daten unser Netz?', 'Nur wenn Sie es so einrichten. Die App läuft auf Ihrem Server mit eigener Datenbank. Der Import arbeitet nur in Ihrem Netz. Den Assistenten richtet Ihr Administrator ein: entweder im eigenen Netz oder über das Firmenkonto eines KI-Anbieters wie Claude. Dann gehen die Texte des Eintrags, den Sie formulieren lassen, an diesen Anbieter. Beim Import hilft er nur auf Klick: Dann gehen Spaltenköpfe, höchstens fünf Beispielzeilen mit maskierten Personen sowie Applikationsnamen an den Anbieter, nie die ganze Datei.'],
    ['Wo stelle ich Anmeldung, E-Mail oder den Assistenten ein?', 'Unter «Einstellungen» in der Seitenleiste. Sie sind nur für Administratoren sichtbar. Anleitung und Konto finden Sie im Menü unter Ihrem Namen. «Abmelden» steht immer sichtbar unten in der Seitenleiste.']];
  setPage(head('', 'So funktioniert Release Master', 'Vom ersten Eintrag bis zum Nachweis für die Revision in acht Schritten.'),
    h('div', { class: 'two' },
      h('ol', { class: 'steps' }, ...steps.map(([t, d], i) => h('li', { class: 'card' }, h('span', { class: 'num', 'aria-hidden': 'true', text: i + 1 }), h('div', null, h('h2', { text: t }), h('p', { text: d }))))),
      h('aside', { class: 'stack' },
        h('div', { class: 'card' }, h('h2', { text: 'Häufige Fragen' }), ...faq.map(([q, a], i) => h('details', { open: i === 0 }, h('summary', { text: q }), h('p', { text: a })))),
        h('div', { class: 'card' }, h('h2', { text: 'Rollen' }), h('p', { text: 'Leser sehen alles und kommentieren. Autoren erfassen Einträge. Prüfer geben Einträge auf dem Board frei. Freigeber erteilen das Go für das ganze Release als zweite Person. Administratoren verwalten Einstellungen und Benutzer. Eine Person kann mehrere Rollen haben.' })),
        h('p', { class: 'muted', text: 'Sie sind angemeldet als ' + me.display + ' mit den Rollen ' + (me.roles.join(', ') || 'keine') + '.' }))));
}
