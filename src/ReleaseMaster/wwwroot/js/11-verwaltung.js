// Release Master, Oberfläche: Archiv, Audit-Trail, Sicherung, Updates, Einstellungen.
// Teil von index.html; alle Dateien teilen sich den globalen Bereich und laden in der Reihenfolge der Nummern.
'use strict';

// Zähler der Warteschleife nach einem Update (siehe waitForRestart).
let updateWatch = 0;

// ---------- Archiv ----------
async function archivePage() {
  const list = await api('/api/archive');
  const body = h('tbody', null, ...list.map(s => {
    if (s.deletedAt) return h('tr', { class: 'muted' }, h('td', null, h('s', { text: s.name }), h('div', { class: 'muted', text: s.customer })), h('td', { text: s.version }),
      h('td', null, dt(s.ts), h('div', { class: 'muted', text: s.approvedBy })), h('td', { class: 'mono', text: s.hash.slice(0, 8) + ' … ' + s.hash.slice(-8), title: s.hash }),
      h('td', null, pill('Gelöscht', 'bad')), h('td', { text: dt(s.deletedAt) + ' · ' + s.deletedBy + ' · ' + s.deleteReason }));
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

// ---------- Kennzahlen (Optimierung 3) ----------
let kpiFilter = { period: '12m', customer: '' };
const KPI_PERIODS = [['12m', 'Letzte 12 Monate'], ['6m', 'Letzte 6 Monate'], ['jahr', 'Dieses Jahr']];
const KPI_PARTS = [['Erfolgreich', 'success', 'ok'], ['Mit Problemen', 'problems', 'mid'], ['Zurückgerollt', 'rolledBack', 'bad'], ['', 'open', 'open']];
const kpiDate = (iso) => iso ? iso.slice(8, 10) + '.' + iso.slice(5, 7) + '.' + iso.slice(0, 4) : 'offen';

/** Vergleich mit dem Zeitraum davor als kurzer Text, z. B. «+6 Punkte gegenüber Vorjahr». Höher ist besser, ausser bei Tagen und Rollbacks. */
function kpiTrend(now, before, unit, compare, lowerIsBetter) {
  if (now === null || now === undefined || before === null || before === undefined) return h('span', { class: 'muted', text: 'Kein Vergleich möglich' });
  const d = now - before;
  if (d === 0) return h('span', { class: 'trend', text: 'gleich wie ' + compare.replace(/^gegenüber /, '') });
  const good = lowerIsBetter ? d < 0 : d > 0;
  const text = unit === 'Tage' ? Math.abs(d) + (Math.abs(d) === 1 ? ' Tag ' : ' Tage ') + (d < 0 ? 'schneller' : 'langsamer') + ' ' + compare.replace(/^gegenüber /, 'als ')
    : (d > 0 ? '+' : '−') + Math.abs(d) + ' ' + unit + ' ' + compare;
  return h('span', { class: 'trend ' + (good ? 'up' : 'down'), text });
}

async function kpiPage() {
  const p = new URLSearchParams({ period: kpiFilter.period, customer: kpiFilter.customer });
  const k = await api('/api/kpi?' + p);
  const n = k.now, b = k.before;
  let show = null;
  const sel = (label, value, options, onchange) => field(label, h('select', { class: 'sel', onchange: (e) => onchange(e.target.value) },
    ...options.map(([v, t]) => h('option', { value: v, text: t, selected: v === value }))));
  const exp = async (format) => {
    try {
      const r = await fetch('/api/kpi/export?' + new URLSearchParams({ format, period: kpiFilter.period, customer: kpiFilter.customer }));
      if (!r.ok) throw new ApiError(r.status, await r.json().catch(() => 'Fehler ' + r.status));
      const name = fileNameOf(r) || 'Kennzahlen.' + format;
      const a = h('a', { href: URL.createObjectURL(await r.blob()), download: name });
      document.body.append(a); a.click(); a.remove(); setTimeout(() => URL.revokeObjectURL(a.href), 10000);
      toast(name + ' heruntergeladen.');
    } catch (e) { fail(e); }
  };
  const tile = (label, value, trend, text) => h('div', { class: 'card kpi' }, h('div', { class: 'lbl', text: label }), h('div', { class: 'n tnum', text: value }), trend, h('div', { class: 'd', text: text }));
  const pct = (v) => v === null || v === undefined ? '–' : v + ' %';
  const days = (v) => v === null || v === undefined ? '–' : v + (v === 1 ? ' Tag' : ' Tage');
  const counts = { success: n.success, problems: n.problems, rolledBack: n.rolledBack, open: n.base - n.reviewed };
  const names = { success: 'Erfolgreich', problems: 'Mit Problemen', rolledBack: 'Zurückgerollt', open: 'Ohne Nachbetrachtung' };
  const matches = (r, key) => key === 'open' ? !r.result : r.result === names[key];

  const body = h('tbody');
  const caption = h('span', { class: 'muted' });
  const drawRows = () => {
    const rows = show ? k.rows.filter(r => matches(r, show)) : k.rows;
    caption.textContent = show ? 'Nur «' + names[show] + '», ' + rows.length + ' von ' + k.rows.length : 'Sortiert nach Einführung, neueste zuerst';
    body.replaceChildren(...rows.map(r => h('tr', { class: 'rowlink', tabindex: '0', title: 'Release öffnen' + (r.archived ? ' (archiviert, nur lesen)' : ''),
      onclick: () => { location.hash = '#/release/' + r.id; }, onkeydown: (e) => { if (e.key === 'Enter') location.hash = '#/release/' + r.id; } },
      h('td', null, h('strong', { text: r.name })), h('td', { text: r.customer }), h('td', { class: 'tnum', text: kpiDate(r.planned) }),
      h('td', { class: 'tnum', text: r.moved }), h('td', { class: 'tnum', text: days(r.lead) }), h('td', { class: 'tnum', text: String(r.exceptions) }),
      h('td', null, r.result ? pill(r.result, r.result === 'Erfolgreich' ? 'ok' : r.result === 'Zurückgerollt' ? 'bad' : 'warn') : pill('Nachbetrachtung offen')))));
    clear.hidden = !show;
  };
  const clear = h('button', { type: 'button', class: 'btn s', text: 'Alle zeigen', hidden: true, onclick: () => { show = null; drawRows(); } });
  const pick = (key) => { show = show === key ? null : key; drawRows(); };
  const parts = KPI_PARTS.map(([, key, cls]) => [key, cls]).filter(([key]) => counts[key] > 0);
  const seg = n.base ? h('div', { class: 'kseg', role: 'group', 'aria-label': 'Ergebnis der Nachbetrachtung' },
    ...parts.map(([key, cls]) => h('button', { type: 'button', class: 'k-' + cls, style: 'flex:' + counts[key], title: names[key] + ': ' + counts[key],
      'aria-label': names[key] + ': ' + counts[key] + ', Releases zeigen', onclick: () => pick(key) }))) : null;
  const legend = h('div', { class: 'klegend' }, ...KPI_PARTS.map(([, key, cls]) => h('button', { type: 'button', class: 'linkish', onclick: () => pick(key) },
    h('i', { class: 'k-' + cls }), names[key] + ' ', h('strong', { class: 'tnum', text: String(counts[key]) }))));
  const max = Math.max(1, ...k.quarters.map(q => q.median || 0));
  const bars = h('div', { class: 'kbars' }, ...k.quarters.map(q => h('div', { title: q.count + (q.count === 1 ? ' Release' : ' Releases') },
    h('small', { class: 'tnum', text: q.median === null ? '–' : String(q.median) }),
    q.median === null ? null : h('b', { style: 'height:' + Math.max(4, Math.round(q.median / max * 100)) + '%' }))));
  const axis = h('div', { class: 'kaxis' }, ...k.quarters.map(q => h('span', { text: q.label })));
  const rb = k.rollbacks.length ? k.rollbacks.map(r => r.name + (r.month ? ' (' + r.month + ')' : '')).join(', ') + '.' : 'Keines im Zeitraum.';

  setPage(head('Kennzahlen', 'Wie gut laufen unsere Releases?', 'Gerechnet aus Nachbetrachtung, Audit-Trail und Go. Es muss nichts zusätzlich erfasst werden.'),
    h('div', { class: 'card row kfilter' },
      sel('Zeitraum', k.period, KPI_PERIODS, (v) => { kpiFilter.period = v; kpiPage().catch(fail); }),
      sel('Kunde', k.customer, [['', 'Alle Kunden']].concat(k.customers.map(c => [c, c])), (v) => { kpiFilter.customer = v; kpiPage().catch(fail); }),
      h('span', { class: 'grow muted', text: 'Grundlage: ' + n.base + (n.base === 1 ? ' Release' : ' Releases') + ' mit Go, davon ' + n.reviewed + ' mit Nachbetrachtung.' }),
      h('span', { class: 'row', role: 'group', 'aria-label': 'Kennzahlen exportieren' },
        h('button', { type: 'button', class: 'btn s', text: 'Als Excel', onclick: () => exp('xlsx') }),
        h('button', { type: 'button', class: 'btn s', text: 'Als PDF', onclick: () => exp('pdf') }))),
    h('div', { class: 'kgrid' },
      tile('Erfolgreich eingeführt', pct(n.successPct), kpiTrend(n.successPct, b.successPct, 'Punkte', k.compare), n.success + ' von ' + n.reviewed + ' Nachbetrachtungen «Erfolgreich».'),
      tile('Termintreue', pct(n.punctualPct), kpiTrend(n.punctualPct, b.punctualPct, 'Punkte', k.compare), n.punctual + ' von ' + n.base + ' nach dem Go nicht mehr verschoben.'),
      tile('Durchlaufzeit (Median)', days(n.medianLead), kpiTrend(n.medianLead, b.medianLead, 'Tage', k.compare, true), 'Von «Release angelegt» bis Go.'),
      tile('Zurückgerollt', String(n.rolledBack), kpiTrend(n.rolledBack, b.rolledBack, '', k.compare, true), rb)),
    h('div', { class: 'grid2' },
      h('div', { class: 'card stack' }, h('h2', { text: 'Ergebnis der Nachbetrachtung' }), seg || h('p', { class: 'muted', text: 'Im Zeitraum hat kein Release ein Go.' }), legend,
        h('p', { class: 'muted', text: 'Ein Klick auf einen Teil zeigt die Releases dahinter.' })),
      h('div', { class: 'card stack' }, h('h2', { text: 'Durchlaufzeit je Quartal, Median in Tagen' }), bars, axis)),
    h('div', { class: 'card stack' }, h('div', { class: 'row' }, h('h2', { class: 'grow', text: 'Releases im Zeitraum' }), caption, clear),
      k.rows.length ? h('div', { class: 'scroll' }, h('table', null, h('thead', null, h('tr', null,
        ...['Release', 'Kunde', 'Einführung', 'Verschoben nach Go', 'Durchlaufzeit', 'Ausnahmen', 'Ergebnis'].map(t => h('th', { text: t })))), body))
        : h('p', { class: 'muted', text: 'Im Zeitraum hat kein Release ein Go.' }),
      h('p', { class: 'muted', text: '«Verschoben» zählt nur Verschiebungen nach dem Go. «Ausnahmen» zählt Vier-Augen-Ausnahmen aus dem Audit-Trail. Ein Klick auf eine Zeile öffnet das Release, auch archivierte (nur lesen).' })));
  drawRows();
}

// ---------- Audit-Trail ----------
async function auditPage() {
  let q = '', rows = [];
  const res = h('span'), body = h('tbody'), info = h('span', { class: 'muted' });
  const more = h('button', { type: 'button', class: 'btn', text: 'Ältere laden', onclick: () => load(false) });
  const load = async (fresh) => {
    try {
      const page = await api('/api/audit?q=' + encodeURIComponent(q) + (fresh || !rows.length ? '' : '&before=' + rows[rows.length - 1].id));
      rows = fresh ? page : rows.concat(page);
      body.replaceChildren(...rows.map(a => h('tr', null, h('td', { text: dt(a.ts) }), h('td', { text: a.user }), h('td', { text: a.action }), h('td', { text: a.detail }), h('td', { class: 'mono', text: a.hash.slice(0, 12) + '…' }))));
      more.hidden = page.length < 200;
      info.textContent = rows.length + (rows.length === 1 ? ' Eintrag' : ' Einträge') + (more.hidden ? '' : ', neueste zuerst') + (q ? ' zu «' + q + '»' : '');
    } catch (e) { fail(e); }
  };
  const search = h('input', { type: 'search', placeholder: 'Benutzer, Ereignis oder Detail', 'aria-label': 'Audit-Trail durchsuchen', oninput: debounce((ev) => { q = ev.target.value.trim(); load(true); }, 300) });
  setPage(head('', 'Audit-Trail', 'Jede Änderung mit Person und Zeit. Einträge lassen sich nicht ändern oder löschen.',
      h('button', { type: 'button', class: 'btn', text: 'Kette prüfen', onclick: async () => { const v = await api('/api/audit/verify');
        res.replaceChildren(pill(v.ok ? v.count + ' Einträge, Kette unverändert' : 'Kette gebrochen bei Eintrag ' + v.brokenAt, v.ok ? 'ok' : 'bad')); } }), res),
    h('div', { class: 'card stack' }, h('div', { class: 'row' }, search, h('span', { class: 'grow' }), info),
      h('div', { class: 'scroll' }, h('table', null, h('thead', null, h('tr', null, ...['Zeit', 'Benutzer', 'Ereignis', 'Detail', 'Prüfwert'].map(t => h('th', { text: t })))), body)),
      h('div', { class: 'row' }, more)));
  await load(true);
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
  const tabs = ['Jetzt sichern', 'Automatisch', 'Wiederherstellen', 'Umzug', 'Datenbank'];
  const body = h('div', { class: 'stack' });
  const bar = h('div', { class: 'tabs', role: 'tablist', 'aria-label': 'Sicherung' });
  const show = (t) => {
    backupTab = t;
    bar.replaceChildren(...tabs.map(n => h('button', { type: 'button', role: 'tab', class: n === t ? 'on' : '', 'aria-selected': n === t ? 'true' : 'false', text: n, onclick: () => show(n) })));
    body.replaceChildren(t === 'Jetzt sichern' ? backupNow() : t === 'Automatisch' ? backupAuto(s) : t === 'Wiederherstellen' ? restoreCard(null, () => { me = null; route(); }) : t === 'Datenbank' ? backupDatabase(s.database) : backupMove());
  };
  show(tabs.includes(backupTab) ? backupTab : tabs[0]);
  return h('div', { class: 'stack' },
    h('div', { class: 'msg ok' }, h('strong', { text: 'Ihre Daten bleiben erhalten. ' }),
      s.database.kind === 'SqlServer'
        ? 'Die Datenbank liegt auf dem SQL Server (' + s.database.describe + '). Update, Reparatur, Deinstallation und Neuinstallation lassen sie unangetastet.'
        : 'Die Datenbank liegt ausserhalb des Programmordners in ' + s.dataDir + '. Update, Reparatur, Deinstallation und Neuinstallation lassen sie unangetastet.'),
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
      const name = fileNameOf(r) || 'ReleaseMaster.rmbackup';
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
  const head2 = (n) => [h('h2', { text: 'Wiederherstellen' }), h('ol', { class: 'flowsteps' }, ...steps.map((t, i) => h('li', { class: i + 1 === n ? 'on' : i + 1 < n ? 'done' : '', text: t })))];
  const headers = (pw) => { const x = { 'Content-Type': 'application/octet-stream' }; if (pw) x['X-Backup-Password-B64'] = btoa(unescape(encodeURIComponent(pw))); if (setupCode) x['X-Setup-Code'] = setupCode; return x; };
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
      ['Releases', String(preview.releases)], ['Benutzer', String(preview.users)], ['Audit-Trail', '✓ in sich lückenlos (' + preview.auditEntries + ' Einträge)'],
      ['Herkunft', preview.ownServer ? '✓ von diesem Server, unverändert' : preview.encrypted ? 'Anderer Server, mit Passwort geschützt' : 'Nicht prüfbar']];
    card.replaceChildren(...head2(2), h('div', { class: 'tiles facts' }, ...facts.map(([k, v]) => h('div', { class: 'fact' }, h('div', { class: 'muted', text: k }), h('strong', { text: v })))),
      preview.ownServer || preview.encrypted ? null : note('Diese Sicherung ist ohne Passwort und stammt nicht nachweisbar von diesem Server. Ob sie unterwegs verändert wurde, lässt sich nicht feststellen. Nur wiederherstellen, wenn Sie der Quelle vertrauen. Die Herkunft wird im Audit-Trail vermerkt.', 'warn'),
      !preview.ownServer && preview.totpUsers > 0 ? note((preview.totpUsers === 1 ? '1 Konto nutzt' : preview.totpUsers + ' Konten nutzen') + ' die Zwei-Faktor-Anmeldung. Deren Schlüssel gehört zum Server, auf dem die Sicherung entstand. Auf einem anderen Server kommen diese Personen danach nur noch mit ihren Wiederherstellungscodes hinein. Ohne Codes hilft «release-master notfall-admin» bzw. ein Zurücksetzen durch Administratoren.', 'warn') : null,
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
        if (data && data.waiting) { waiting(); return; }
        card.replaceChildren(h('h2', { text: 'Wiederhergestellt' }),
          note('Der Stand vom ' + dt(preview.createdUtc) + ' ist aktiv. Sicherheitskopie des vorherigen Stands: ' + data.safety + '. Eintrag im Audit-Trail erstellt.'
            + (data.restartNeeded ? ' Die Anmeldeart hat sich geändert: Bitte den Dienst neu starten.' : ''), data.restartNeeded ? 'warn' : 'ok'),
          h('div', null, h('button', { type: 'button', class: 'btn p', text: 'Fertig', onclick: onDone })));
      } catch (e) { err.replaceChildren(note(e.message, 'bad')); go.disabled = false; } } },
      field('Zur Bestätigung WIEDERHERSTELLEN eintippen', word), err,
      h('div', { class: 'row' }, h('button', { type: 'button', class: 'btn', text: 'Zurück', onclick: step2 }), go)));
    word.focus();
  };
  // Mit zweiter administrierender Person: Der Antrag wartet, bis sie zustimmt. Beide sehen hier, was eingespielt würde.
  const restored = (data, createdUtc) => card.replaceChildren(h('h2', { text: 'Wiederhergestellt' }),
    note('Der Stand vom ' + dt(createdUtc) + ' ist aktiv. Sicherheitskopie des vorherigen Stands: ' + data.safety + '. Eintrag im Audit-Trail erstellt.'
      + (data.restartNeeded ? ' Die Anmeldeart hat sich geändert: Bitte den Dienst neu starten.' : ''), data.restartNeeded ? 'warn' : 'ok'),
    h('div', null, h('button', { type: 'button', class: 'btn p', text: 'Fertig', onclick: onDone })));
  const waiting = async () => {
    let q; try { q = await api('/api/backup/restore/request'); } catch (e) { q = null; }
    if (!q || !q.waiting) { step1(); return; }
    const facts = [['Beantragt von', q.by + ', ' + dt(q.at)], ['Sicherung erstellt', dt(q.createdUtc)], ['Von Server', q.machine], ['App-Version', q.appVersion + ' (jetzt ' + q.currentVersion + ')'],
      ['Releases', q.releases + ' (jetzt ' + q.currentReleases + ')'], ['Benutzer', String(q.users)], ['Audit-Trail', q.auditEntries + ' Einträge'],
      ['Herkunft', q.ownServer ? '✓ von diesem Server, unverändert' : q.encrypted ? 'Anderer Server, mit Passwort geschützt' : 'Nicht prüfbar']];
    const err = h('div');
    const drop = (text) => h('button', { type: 'button', class: 'btn', text, onclick: async () => { try { await api('/api/backup/restore/request', 'DELETE'); step1(); } catch (e) { err.replaceChildren(note(e.message, 'bad')); } } });
    const word = h('input', { autocomplete: 'off', placeholder: 'WIEDERHERSTELLEN' });
    const go = h('button', { class: 'btn danger', text: 'Wiederherstellen bestätigen', disabled: true });
    word.addEventListener('input', () => { go.disabled = word.value.trim() !== 'WIEDERHERSTELLEN'; });
    card.replaceChildren(h('h2', { text: 'Wiederherstellen wartet auf Bestätigung' }),
      h('div', { class: 'tiles facts' }, ...facts.map(([k, v]) => h('div', { class: 'fact' }, h('div', { class: 'muted', text: k }), h('strong', { text: v })))),
      q.ownServer || q.encrypted ? null : note('Diese Sicherung ist ohne Passwort und stammt nicht nachweisbar von diesem Server. Ob sie verändert wurde, lässt sich nicht feststellen.', 'warn'),
      q.mine
        ? h('div', { class: 'stack' }, note('Wiederherstellen ersetzt auch Benutzer, Rollen und den Audit-Trail. Deshalb bestätigt eine zweite administrierende Person, unter Einstellungen, Sicherung, Wiederherstellen. Der Antrag gilt bis ' + dt(q.until) + '. Im Notfall ohne zweite Person: «ReleaseMaster restore» am Server.', 'info'),
            err, h('div', null, drop('Antrag zurückziehen')))
        : h('form', { class: 'stack', onsubmit: async ev => { ev.preventDefault(); go.disabled = true;
            try { restored(await api('/api/backup/restore/request/confirm', 'POST', { confirm: word.value.trim(), request: q.request }), q.createdUtc); }
            catch (e) { if (e.status === 409) { waiting(); toast(e.message, 'warn'); return; } err.replaceChildren(note(e.message, 'bad')); go.disabled = false; } } },
            note('Der jetzige Stand (' + q.currentReleases + ' Releases) wird vollständig ersetzt, auch Benutzer, Rollen und der Audit-Trail. Vorher wird er als Sicherheitskopie im Datenverzeichnis gesichert. Bestätigen Sie nur, wenn Sie die Sicherung und den Grund kennen.', 'warn'),
            field('Zur Bestätigung WIEDERHERSTELLEN eintippen', word), err, h('div', { class: 'row' }, drop('Ablehnen'), go)));
  };
  // Angemeldet (ohne Code der Ersteinrichtung): zuerst nachsehen, ob schon ein Antrag wartet.
  if (setupCode === null && me) waiting(); else step1();
  return card;
}

function backupDatabase(d) {
  const sql = d.kind === 'SqlServer';
  const steps = (items) => h('ol', { class: 'steps' }, ...items.map((x, i) => h('li', null, h('span', { class: 'num', text: String(i + 1) }), h('div', { class: 'stack' }, ...x))));
  return h('div', { class: 'stack' },
    h('div', { class: 'card stack' }, h('h2', { text: 'Wo die Daten liegen' }),
      h('div', { class: 'scroll' }, h('table', null, h('tbody', null,
        h('tr', null, h('td', { text: 'Datenbank' }), h('td', null, pill(sql ? 'Microsoft SQL Server' : 'Lokal (SQLite)', 'ok'))),
        h('tr', null, h('td', { text: 'Verbindung' }), h('td', { text: d.describe })),
        d.warning ? h('tr', null, h('td', { text: 'Hinweis' }), h('td', null, pill(d.warning, 'warn'))) : null))),
      sql && d.localFileLeft ? h('p', { class: 'muted', text: 'Die frühere lokale Datei liegt noch im Datenordner und wird nicht mehr verwendet. Sie kann nach einer Sicherung gelöscht werden.' }) : null),
    sql
      ? h('div', { class: 'card stack' }, h('h2', { text: 'Zurück auf lokal' }),
          steps([['Unter «Jetzt sichern» eine Sicherung herunterladen.'],
            ['Dienst anhalten und auf dem Server als Administrator:', h('code', { class: 'cmd', text: 'ReleaseMaster.exe configure --db Sqlite' })],
            ['Dienst starten, dann unter «Wiederherstellen» die Sicherung einspielen.']]))
      : h('div', { class: 'card stack' }, h('h2', { text: 'Auf einen SQL Server umziehen' }),
          h('p', { text: 'Der SQL Server kann auch auf einer anderen Maschine stehen. Der DBA legt vorher eine leere Datenbank und die Anmeldung an (Computerkonto, gMSA oder SQL-Login).' }),
          steps([['Dienst «Release Master» anhalten.'],
            ['Auf dem Server als Administrator den SQL Server eintragen; die Verbindung wird dabei geprüft:', h('code', { class: 'cmd', text: 'ReleaseMaster.exe configure --db SqlServer --db-server sqlhost.firma.local --db-name ReleaseMaster --db-auth Windows' })],
            ['Daten übernehmen. Geprüft wird vorher und nachher: Audit-Trail, Siegel und Anzahl.', h('code', { class: 'cmd', text: 'ReleaseMaster.exe db-umzug' })],
            ['Dienst starten. Die lokale Datei bleibt als Rückweg liegen.']]),
          h('p', { class: 'muted', text: 'Anleitung für DBA und AD (Rechte, Firewall, TLS, gMSA): docs/SQLSERVER.md im Paket bzw. im Repository.' })));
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
  const blocked = !s.supported ? (s.message && /Container/.test(s.message) ? s.message : 'Updates aus der App gibt es nur unter Windows und macOS. Im Container: Sicherung machen, dann «docker compose pull» und «docker compose up -d».')
    : !s.keysConfigured ? 'Updates sind noch nicht eingerichtet: Der Herausgeber hat noch keinen Update-Schlüssel im Programm hinterlegt. Ohne Schlüssel installiert Release Master nichts.' : null;

  const runSteps = (n, done) => h('ol', { class: 'stepper vertical' }, ...UPDATE_STEPS.map(([t, d], i) =>
    h('li', { class: i < n ? 'done' : i === n ? 'on' : '' }, h('strong', { text: (i < n ? '✓ ' : '') + t }), h('span', { class: 'muted', text: i < n && done[i] ? ' ' + done[i] : ' ' + d }))));

  // Nur eine Warteschleife, und nur solange diese Seite offen ist: Wer weitergeht, wird nicht mitten in einer Eingabe neu geladen.
  const waitForRestart = async (target, watch) => {
    const until = Date.now() + 15 * 60 * 1000;
    while (Date.now() < until) {
      await new Promise(r => setTimeout(r, 3000));
      if (watch !== updateWatch) return null;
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
    const watch = ++updateWatch;
    cleanup.push(() => { if (watch === updateWatch) updateWatch++; });
    const ok = await waitForRestart(pending.to, watch);
    if (ok === null) return;
    progress.replaceChildren(h('div', { class: 'card stack' }, h('h2', { text: 'Update auf ' + pending.to }),
      ok ? runSteps(5, [...done, 'Dienst neu gestartet', 'Version ' + pending.to + ' läuft']) : runSteps(3, done),
      ok ? note('Fertig. Version ' + pending.to + ' läuft. Die Seite wird neu geladen.', 'ok')
        : note('Die neue Version meldet sich nicht. Schlägt die Installation fehl, bleibt die bisherige Version installiert. Protokoll: ' + pending.log, 'bad')));
    if (ok) setTimeout(() => { if (watch === updateWatch) location.reload(); }, 2500);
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
  const token = h('input', { type: 'password', autocomplete: 'new-password', spellcheck: false,
    placeholder: st.hasToken ? 'Gespeichert. Leer lassen, um ihn zu behalten.' : 'github_pat_… (nur bei privatem Repository)' });
  const settingsCard = h('form', { class: 'card stack', onsubmit: async ev => { ev.preventDefault();
      try { await api('/api/update/settings', 'PUT', { check: check.checked, autoInstall: auto.checked, time: time.value, repository: repo.value, proxy: proxy.value, token: token.value.trim() }); toast('Gespeichert.'); settingsPage(); } catch (e) { fail(e); } } },
    h('h2', { text: 'Einstellungen' }),
    h('label', { class: 'checkline' }, check, 'Täglich nach Updates suchen'),
    h('div', { class: 'row' }, h('label', { class: 'checkline' }, auto, 'Automatisch installieren, nachts um'), time),
    h('div', { class: 'grid2' }, field('Quelle (GitHub-Repository)', repo), field('Proxy (falls nötig)', proxy)),
    field('Lese-Token für privates Repository', token),
    st.tokenUnreadable ? note('Der gespeicherte Token lässt sich auf diesem Server nicht entschlüsseln (z. B. nach einem Umzug). Bitte neu eintragen.', 'bad') : null,
    h('p', { class: 'muted', text: 'Nur nötig, wenn das Repository privat ist. Auf GitHub einen «Fine-grained token» nur für dieses Repository mit dem einzigen Recht «Contents: Read-only» anlegen. Der Token wird verschlüsselt gespeichert, nie angezeigt und nur an api.github.com gesendet.' }),
    st.hasToken ? h('div', null, h('button', { type: 'button', class: 'btn s danger', text: 'Gespeicherten Token entfernen', onclick: async () => {
      try { await api('/api/update/settings', 'PUT', { removeToken: true }); toast('Token entfernt.'); settingsPage(); } catch (e) { fail(e); } } })) : null,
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
const ADMIN_SECTIONS = ['Allgemein', 'Arbeitsweise', 'Nutzung', 'Demo-Modus', 'Benutzer und Rollen', 'Freigabe', 'Anmeldung', 'Zertifikate', 'E-Mail', 'Benachrichtigungen', 'Kalender', 'Assistent', 'Ticket-System', 'Import', 'Archiv', 'Datenbank und Sicherung', 'Updates'];
/** Nicht-Administrierende sehen nur, was sie selbst brauchen und ändern dürfen (die API prüft die Rolle ohnehin). */
const sectionsFor = () => can('Administrator') ? ['Mein Konto', ...ADMIN_SECTIONS] : ['Mein Konto'];
const SECTION_KEYS = {
  'Allgemein': [['General:Company', 'Firmenname'], ['General:TimeZone', 'Zeitzone (für «heute», Fristen und Vorankündigungen, z. B. Europe/Zurich)'], ['General:BaseUrl', 'Adresse des Tools für Links in E-Mails']],
  'E-Mail': [['Mail:Host', 'SMTP-Server'], ['Mail:Port', 'Port'], ['Mail:Ssl', 'Verschlüsselt (ja/nein)'], ['Mail:From', 'Absender'], ['Mail:PickupDirectory', 'Oder: Ablageordner statt SMTP']],
  'Benachrichtigungen': [['Notify:ReviewMail', 'E-Mail an Prüfer, sobald ein Eintrag zur Prüfung kommt (an/aus)'],
    ['Notify:Digest', 'Tageszusammenfassung «Was auf Sie wartet» per E-Mail, Montag bis Freitag (an/aus)'], ['Notify:DigestTime', 'Uhrzeit der Zusammenfassung (HH:MM)'],
    ['Notify:TeamsWebhook', 'Teams: Adresse des Workflows (leer = aus)']],
  'Kalender': [['Calendar:MaintenanceDays', 'Wartungstage (z. B. Sa, So)']],
  'Import': [['Import:Sure', 'Ampel grün ab (%)'], ['Import:Check', 'Ampel gelb ab (%)']],
  'Archiv': [['Archive:Years', 'Aufbewahrung in Jahren'], ['Archive:Format', 'Format']],
};
const SECTION_HINTS = {
  'Allgemein': 'Die Adresse brauchen E-Mails an Empfänger und Prüfer-Links, z. B. https://release.firma.ch. Leer: die Adresse, unter der Sie gerade arbeiten.',
  'E-Mail': 'Ohne SMTP-Server zeigt das Tool die persönlichen Links zum Kopieren an. Ein Ablageordner legt jede Mail als Datei ab, die Ihr Mailserver abholt.',
  'Benachrichtigungen': 'E-Mails gehen an die Adresse jeder Person aus «Benutzer und Rollen», über den Server aus «E-Mail». Für Teams im Kanal einen Workflow «Wenn eine Webhook-Anforderung empfangen wird» anlegen und dessen Adresse hier eintragen; Teams bekommt «Zur Prüfung» und einen Tagesüberblick. Im Demo-Modus geht nichts hinaus.',
  'Kalender': 'An diesen Wochentagen schlägt der Kalender Einführungen vor. Freeze-Fenster und Termine pflegen Sie direkt im Kalender.',
};
let settingsSection = 'Allgemein';
async function settingsPage() {
  const content = h('section', { class: 'stack' });
  const side = h('nav', { class: 'card side', 'aria-label': 'Bereiche der Einstellungen' });
  const show = async (s) => {
    if (!sectionsFor().includes(s)) s = 'Mein Konto';
    settingsSection = s;
    side.replaceChildren(...sectionsFor().filter(n => !(simple() && n === 'Freigabe')).map(n => h('button', { type: 'button', class: n === s ? 'on' : '', 'aria-current': n === s ? 'page' : 'false', text: n, onclick: () => show(n) })));
    if (me.demo && (s === 'Datenbank und Sicherung' || s === 'Updates')) { content.replaceChildren(note('Im Demo-Modus gesperrt: ' + s + ' betrifft die echten Daten. Bitte zuerst den Demo-Modus beenden.', 'info')); return; }
    try { content.replaceChildren(await (s === 'Mein Konto' ? accountSection() : s === 'Nutzung' ? usageSection() : s === 'Benutzer und Rollen' ? usersSection() : s === 'Anmeldung' ? authSection() : s === 'Freigabe' ? ruleSection() : s === 'Arbeitsweise' ? workflowSection() : s === 'Demo-Modus' ? demoSection() : s === 'Zertifikate' ? certSection() : s === 'Datenbank und Sicherung' ? backupSection() : s === 'Updates' ? updateSection() : s === 'Assistent' ? assistantSection() : s === 'Ticket-System' || s === 'Heat-Anbindung' ? heatSection() : keySection(s))); }
    catch (e) { fail(e); }
  };
  const admin = can('Administrator');
  setPage(head('', admin ? 'Einstellungen' : 'Mein Konto', admin ? 'Alles, was ein Administrator einrichtet, an einem Ort. Jede Änderung steht im Audit-Trail.' : me.display + ' · ' + me.login),
    admin ? h('div', { class: 'settings' }, side, content) : h('div', { class: 'settings-one' }, content));
  await show(settingsSection);
}

async function loadSettings() { return Object.fromEntries((await api('/api/settings')).map(s => [s.key, s])); }

async function keySection(name) {
  const all = await loadSettings();
  const inputs = SECTION_KEYS[name].map(([k, l]) => [k, l, h('input', { value: all[k].value, readonly: k === 'Archive:Format' })]);
  return h('form', { class: 'card stack', onsubmit: async ev => { ev.preventDefault();
    try { await api('/api/settings', 'PUT', Object.fromEntries(inputs.filter(([k]) => k !== 'Archive:Format').map(([k, , i]) => [k, i.value]))); toast('Gespeichert.'); } catch (e) { fail(e); } } },
    h('h2', { text: name }), ...inputs.map(([k, l, i]) => field(l + ' (' + all[k].source + ')', i)),
    SECTION_HINTS[name] ? h('p', { class: 'muted', text: SECTION_HINTS[name] }) : null,
    h('div', { class: 'row' }, h('button', { class: 'btn p', text: 'Speichern' }),
      name === 'Benachrichtigungen' ? h('button', { type: 'button', class: 'btn s', text: 'Probe an Teams senden', onclick: async () => {
        try { await api('/api/notify/teams-test', 'POST'); toast('Teams hat die Probe-Nachricht angenommen.'); } catch (e) { fail(e); } } }) : null));
}

// Modelle zur Auswahl. Muss zu AssistantModels in Domain/Assistant.cs passen.
const MODEL_CHOICES = {
  Claude: [['claude-opus-5-5', 'Claude Opus 5.5, empfohlen'], ['claude-sonnet-5-5', 'Claude Sonnet 5.5, günstiger und schneller'],
    ['claude-haiku-5-5', 'Claude Haiku 5.5, am günstigsten'], ['claude-fable-5-2', 'Claude Fable 5.2, am stärksten und teuersten']],
  OpenAI: [['gpt-6.2-astra', 'GPT-6.2 Astra'], ['gpt-6.2-sol', 'GPT-6.2 Sol'], ['gpt-6-luna', 'GPT-6 Luna']],
};
const OTHER_MODEL = '__andere';

/** Wie AssistantModels.Normalize: «Claude Opus 5.5» wird «claude-opus-5-5». Azure und eigenes Netz bleiben unverändert. */
function normalizeModel(provider, m) {
  m = (m || '').trim();
  if (!m) return m;
  if (provider === 'Claude') { m = m.toLowerCase().replace(/[\s._]+/g, '-').replace(/^-+|-+$/g, ''); return !m || m.startsWith('claude-') ? m : 'claude-' + m; }
  if (provider === 'OpenAI') return m.toLowerCase().replace(/\s+/g, '-');
  return m;
}

/** Schritt-für-Schritt-Anleitung je Anbieter, direkt unter der Auswahl. */
const SETUP_GUIDE = {
  Claude: [
    'Melden Sie sich in der Claude Console mit dem Firmenkonto an: platform.claude.com. Private Konten sind nicht erlaubt.',
    'Als Administrator hier: «Claude (Anthropic)» wählen, ein Modell aus der Liste nehmen (empfohlen: Claude Opus 5.5) und speichern.',
    'Jede Person erstellt in der Claude Console unter «API Keys» › «Create Key» einen eigenen Schlüssel. Er beginnt mit sk-ant- und wird nur einmal angezeigt.',
    'Den Schlüssel in Release Master im Menü unter dem eigenen Namen bei «Mein Konto» einfügen und speichern.',
    'Auf «Mein Konto» «Verbindung testen» klicken. Erscheint «Verbindung klappt», ist alles bereit.'],
  AzureOpenAI: [
    'Im Azure-Portal der Firma die Azure-OpenAI-Ressource öffnen (oder in Azure AI Foundry anlegen lassen).',
    'Unter «Bereitstellungen» (Deployments) ein Modell bereitstellen. Den Namen der Bereitstellung genau so übernehmen, wie er dort steht.',
    'Als Administrator hier: «Azure OpenAI» wählen, unter «Schlüssel und Endpunkt» die Adresse der Ressource kopieren (z. B. https://firma.openai.azure.com), den Namen der Bereitstellung eintragen und speichern.',
    'Jede Person holt sich den Schlüssel unter «Schlüssel und Endpunkt» der Ressource oder bekommt ihn zugeteilt und fügt ihn unter «Mein Konto» ein.',
    'Auf «Mein Konto» «Verbindung testen» klicken.'],
  OpenAI: [
    'Auf platform.openai.com mit dem Firmenkonto anmelden und die Organisation der Firma wählen.',
    'Unter «Settings» › «Organization» › «General» die Organisations-ID kopieren. Sie beginnt mit org-.',
    'Als Administrator hier: «OpenAI» wählen, ein Modell aus der Liste nehmen, die Organisations-ID eintragen und speichern.',
    'Jede Person erstellt unter «API keys» › «Create new secret key» in der Organisation der Firma einen eigenen Schlüssel und fügt ihn unter «Mein Konto» ein.',
    'Auf «Mein Konto» «Verbindung testen» klicken.'],
  Lokal: [
    'Auf einem Server im Firmennetz ein Sprachmodell mit OpenAI-kompatibler Schnittstelle betreiben, z. B. Ollama oder vLLM.',
    'Als Administrator hier: «Sprachmodell im eigenen Netz» wählen und die Adresse des Servers eintragen, z. B. http://llm.intern:11434/v1.',
    'Den Modellnamen genau so eintragen, wie ihn der Server kennt (bei Ollama zeigt «ollama list» die Namen, z. B. llama3.1). Speichern.',
    'Es braucht keine Schlüssel. Zum Prüfen im Detail eines Eintrags einen Vorschlag des Assistenten holen.'],
};

async function assistantSection() {
  const all = await loadSettings();
  let pick = all['Assistant:Provider'].value;
  const P = [['Claude', 'Claude (Anthropic), empfohlen', 'Über das Firmenkonto in der Claude Console. Jede Person hinterlegt ihren eigenen Schlüssel.'],
    ['AzureOpenAI', 'Azure OpenAI', 'Über die Azure-OpenAI-Ressource im Azure-Mandanten der Firma. Jede Person hinterlegt ihren eigenen Schlüssel.'],
    ['OpenAI', 'OpenAI', 'Nur mit der Organisation der Firma (Organisations-ID). Jede Person hinterlegt ihren eigenen Schlüssel.'],
    ['Lokal', 'Sprachmodell im eigenen Netz', 'Eigener Server mit OpenAI-kompatibler Schnittstelle (z. B. Ollama oder vLLM). Es gehen keine Daten ins Internet, es braucht keine Schlüssel.']];
  const url = h('input', { value: all['Assistant:Url'].value }), org = h('input', { value: all['Assistant:OpenAIOrg'].value, placeholder: 'org-…' });
  const imp = h('input', { type: 'checkbox', checked: (all['Assistant:Import'] ? all['Assistant:Import'].value : 'aus') === 'an' });
  const helpersNow = (all['Assistant:Helpers'] ? all['Assistant:Helpers'].value : AI_HELPERS.map(([k]) => k).join(',')).split(',').map(x => x.trim());
  const helperBoxes = AI_HELPERS.map(([k, t]) => ({ k, cb: h('input', { type: 'checkbox', checked: helpersNow.includes(k) }), t }));
  // Freies Feld für Azure (Bereitstellung), eigenes Netz und «Andere Kennung». Alte Anzeigenamen werden gleich umgewandelt.
  const model = h('input', { value: normalizeModel(pick, all['Assistant:Model'].value), spellcheck: 'false', autocomplete: 'off' });
  const modelSel = h('select', { onchange: () => draw() });
  const box = h('div', { class: 'stack' }), extra = h('div', { class: 'stack' });
  const modelValue = () => MODEL_CHOICES[pick] && modelSel.value !== OTHER_MODEL ? modelSel.value : normalizeModel(pick, model.value);
  const fillModels = () => {
    const list = MODEL_CHOICES[pick] || [];
    const cur = normalizeModel(pick, model.value);
    const known = list.some(([id]) => id === cur);
    const chosen = known ? cur : cur ? OTHER_MODEL : list[0][0];
    modelSel.replaceChildren(...list.map(([id, t]) => h('option', { value: id, text: t + ' (' + id + ')', selected: id === chosen })),
      h('option', { value: OTHER_MODEL, text: 'Andere Kennung eingeben …', selected: chosen === OTHER_MODEL }));
    if (!known && !cur) model.value = '';
  };
  const guide = () => h('details', { class: 'guide' }, h('summary', { text: 'Anleitung: So richten Sie ' + P.find(([k]) => k === pick)[1].replace(', empfohlen', '') + ' ein' }),
    h('ol', { class: 'plain-ol stack' }, ...SETUP_GUIDE[pick].map(t => h('li', { text: t }))),
    h('p', { class: 'muted', text: pick === 'AzureOpenAI'
      ? 'Meldet der Test «Antwort 404», stimmt der Name der Bereitstellung oder die Adresse nicht. Meldet er 401, stimmt der Schlüssel nicht.'
      : 'Meldet der Test «Antwort 404», kennt der Anbieter den Modellnamen nicht: Tragen Sie die genaue Kennung ein (z. B. claude-opus-5-5), nicht den Anzeigenamen wie «Claude Opus 5.5». Meldet er 401, stimmt der Schlüssel nicht.' }));
  const draw = () => {
    box.replaceChildren(...P.map(([k, t, d]) => h('label', { class: 'choice' + (k === pick ? ' on' : '') },
      h('input', { type: 'radio', name: 'prov', value: k, checked: k === pick, onchange: () => { pick = k; if (Object.values(MODEL_CHOICES).flat().some(([id]) => id === model.value)) model.value = ''; if (MODEL_CHOICES[pick]) fillModels(); draw(); } }), h('span', null, h('strong', { text: t }), h('br'), h('span', { class: 'muted', text: d })))));
    url.placeholder = pick === 'Lokal' ? 'http://llm.intern:11434/v1' : 'https://firma.openai.azure.com';
    model.placeholder = pick === 'Claude' ? 'claude-opus-5-5' : pick === 'Lokal' ? 'llama3.1' : pick === 'AzureOpenAI' ? 'Name wie im Azure-Portal' : '';
    const list = MODEL_CHOICES[pick];
    extra.replaceChildren(...[
      pick === 'Lokal' || pick === 'AzureOpenAI' ? field(pick === 'Lokal' ? 'Adresse des Sprachmodell-Servers (leer: Assistent aus)' : 'Adresse der Azure-OpenAI-Ressource', url) : null,
      list ? field('Modell', modelSel) : null,
      !list || modelSel.value === OTHER_MODEL ? field(pick === 'AzureOpenAI' ? 'Name der Bereitstellung (Deployment)' : list ? 'Genaue Kennung des Modells' : 'Modellname', model) : null,
      pick === 'OpenAI' ? field('Organisations-ID der Firma', org) : null,
      guide(),
      pick !== 'Lokal' ? h('div', { class: 'msg warn' }, h('strong', { text: 'Nur Firmenkonten. ' }),
        'Private Konten bei KI-Anbietern sind nicht erlaubt. Es gibt keinen gemeinsamen Schlüssel: Jede Person hinterlegt unter «Mein Konto» den Schlüssel ihres eigenen Firmenkontos. Niemand, auch kein Administrator, kann den Schlüssel einer anderen Person sehen oder benutzen. ',
        'Die Texte eines Eintrags gehen beim Formulieren an den Anbieter. Klären Sie vorher mit Datenschutz und Compliance, ob das für Ihre Daten zulässig ist.') : null].filter(Boolean));
  };
  if (MODEL_CHOICES[pick]) fillModels();
  draw();
  return h('form', { class: 'card stack', onsubmit: async ev => { ev.preventDefault();
    const m = modelValue(); model.value = m;
    try { await api('/api/settings', 'PUT', { 'Assistant:Provider': pick, 'Assistant:Url': url.value, 'Assistant:Model': m, 'Assistant:OpenAIOrg': org.value, 'Assistant:Import': imp.checked ? 'an' : 'aus', 'Assistant:Helpers': helperBoxes.filter(b => b.cb.checked).map(b => b.k).join(',') }); assistantOn = null; assistantInfo = null; tipLoadedAt = 0; toast(pick === 'Lokal' ? 'Gespeichert.' : 'Gespeichert. Jetzt unter «Mein Konto» den eigenen Schlüssel hinterlegen und die Verbindung testen.'); } catch (e) { fail(e); } } },
    h('h2', { text: 'Assistent' }), h('p', { class: 'muted', text: 'Der Assistent schlägt Texte für Fachbereich und Management vor. Nichts wird ohne «Übernehmen» gespeichert.' }),
    h('fieldset', { class: 'stack' }, h('legend', { class: 'kicker', text: 'Welches Sprachmodell formuliert?' }), box), extra,
    h('fieldset', { class: 'stack tight' }, h('legend', { class: 'kicker', text: 'KI-Hilfen in der App (jede einzeln)' }),
      ...helperBoxes.map(b => h('label', { class: 'checkline' }, b.cb, b.t)),
      h('p', { class: 'muted mt0', text: 'Die Hilfen laufen nur auf Klick, mit dem Schlüssel der Person, und liefern Vorschläge. Es geht nur das nötige Feld an den Anbieter; Personen, E-Mail-Adressen und Telefonnummern sind maskiert. Die Tipps nach festen Regeln (Freeze, offene Incidents, fehlende Angaben …) laufen immer, auch ohne KI.' })),
    h('label', { class: 'checkline' }, imp, 'Auch beim Import helfen: Spalten zuordnen und Namen und Werte abgleichen'),
    h('p', { class: 'muted mt0', text: 'Dabei gehen nur Spaltenköpfe, höchstens fünf Beispielzeilen mit maskierten Personen, E-Mail-Adressen und Telefonnummern sowie Applikationsnamen an den Anbieter, nie die ganze Datei. Die Regeln zum Bereinigen (Schreibweisen, doppelte Zeilen, leere Felder) laufen immer nur auf diesem Server.' }),
    h('div', null, h('button', { class: 'btn p', text: 'Speichern' })));
}
