// Release Master, Oberfläche: Ticket-System (Ivanti/Heat, ServiceNow, Jira und weitere).
// Teil von index.html; alle Dateien teilen sich den globalen Bereich und laden in der Reihenfolge der Nummern.
'use strict';

// ---------- Ticket-System (Ivanti/Heat, ServiceNow, Jira und weitere) ----------
// Muss zur Prüfung in Domain/Heat.cs (HeatSettings.HostProblem) passen; der Server prüft trotzdem.
function heatHostProblem(variant, host, tool) {
  tool = tool || 'ivanti';
  if (!host) return null;
  if (host.includes('://')) return 'Bitte nur den Servernamen eingeben, ohne https://.';
  if (/[\/?# @\\]/.test(host)) return 'Bitte nur den Servernamen eingeben, ohne Pfad.';
  if (!/^[a-z0-9.-]+(:\d{1,5})?$/i.test(host)) return 'Das ist kein gültiger Servername.';
  if (tool === 'ivanti' && variant === 'Cloud' && !/\.ivanticloud\.com$/i.test(host.split(':')[0])) return 'Eine Ivanti-Cloud-Adresse endet auf .ivanticloud.com, z. B. firma.ivanticloud.com.';
  if (tool === 'jira' && variant === 'Cloud' && !/\.atlassian\.net$/i.test(host.split(':')[0])) return 'Eine Jira-Cloud-Adresse endet auf .atlassian.net, z. B. firma.atlassian.net.';
  return null;
}
// Was der Admin des Ticket-Systems einrichten muss, je Tool mit direkter Anbindung.
const ITSM_CHECKLIST = {
  ivanti: [
    'Ein eigenes Konto anlegen, z. B. «svc-releasemaster». Kein persönliches Konto.',
    'Diesem Konto eine Rolle geben, die nur lesen darf: Change-Requests mit Status. Kein Schreiben, keine Admin-Rechte.',
    'Im Configuration Console unter «Security Controls › API Keys» eine REST-API-Schlüsselgruppe anlegen (falls keine besteht) und darin einen API-Schlüssel für dieses Konto und diese Rolle erzeugen.',
    'Den Schlüssel auf die IP-Adresse des Release-Master-Servers beschränken.',
    'Den Schlüssel (Reference ID) sicher übergeben, nicht im Klartext per E-Mail.',
    'Ein Ablaufdatum festlegen und den Schlüssel regelmässig erneuern, z. B. alle 12 Monate.'],
  servicenow: [
    'Einen technischen Benutzer anlegen, z. B. «svc-releasemaster», mit «Web service access only». Kein persönliches Konto.',
    'Dem Benutzer nur Leserechte auf change_request geben (z. B. eine eigene Rolle mit Lese-ACL). Kein Schreiben, keine Admin-Rechte.',
    'Empfohlen: unter «System Web Services › API Access Policies» einen REST-API-Schlüssel für diesen Benutzer erzeugen und eine Authentifizierungsrichtlinie für die Table-API anlegen. Sonst das Passwort des technischen Benutzers verwenden.',
    'Den Zugriff auf die IP-Adresse des Release-Master-Servers beschränken (IP Address Access Control oder Richtlinie).',
    'Schlüssel oder Passwort sicher übergeben, nicht im Klartext per E-Mail.',
    'Ein Ablaufdatum festlegen und regelmässig erneuern, z. B. alle 12 Monate.'],
  jira: [
    'Ein eigenes Konto anlegen, z. B. «svc-releasemaster@firma.ch». Kein persönliches Konto.',
    'Dem Konto im Service-Projekt nur das Recht «Projekte durchsuchen» geben (Leserechte). Kein Bearbeiten, keine Admin-Rechte.',
    'Jira Cloud: mit diesem Konto unter id.atlassian.com › Sicherheit › API-Token ein Token erstellen. Jira Data Center: im Profil ein persönliches Zugriffstoken erstellen.',
    'Den Projektschlüssel nennen, z. B. «ITSM» (steht vor jeder Vorgangsnummer).',
    'Das Token sicher übergeben, nicht im Klartext per E-Mail.',
    'Ein Ablaufdatum festlegen und das Token regelmässig erneuern, z. B. alle 12 Monate.'],
};
let heatTab = '';
async function heatSection() {
  const st = await api('/api/heat');
  const tool = st.tools.find(t => t.id === st.tool) || st.tools[0];
  const TN = st.displayName || tool.name;
  const w = { variant: st.variant, host: st.apiTool === st.tool ? st.host : '', key: '', interval: String(st.intervalMinutes), approved: st.approvedStatuses,
    user: st.apiTool === st.tool ? st.user : '', auth: st.auth || 'apikey', project: st.project || '', step: 1, test: null };
  const keyHere = st.hasKey && st.apiTool === st.tool;
  if (!['api', 'export', 'cols'].includes(heatTab) || (heatTab === 'api' && !tool.api) || (heatTab === 'cols' && tool.id !== 'other'))
    heatTab = tool.id === 'other' && !st.columns.number ? 'cols' : tool.api && keyHere ? 'api' : 'export';
  const wrap = h('div', { class: 'stack' });
  const last = st.runs[0];
  const status = !st.active ? h('div', { class: 'msg warn', role: 'status', text: 'Noch keine Daten. Das Gate «Changes vom CAB genehmigt» ist inaktiv, bis ' + (tool.api ? 'die Anbindung eingerichtet oder ' : '') + 'ein Export importiert ist.' })
    : h('div', { class: 'card row' }, last ? pill(last.ok ? 'Letzter Abgleich erfolgreich' : 'Letzter Abgleich fehlgeschlagen', last.ok ? 'ok' : 'bad') : pill('Noch kein Abgleich', 'warn'),
      h('span', { class: 'grow', text: [last && dt(last.ts), last && (last.source === 'Heat' ? 'API' : last.source), last && last.message, st.changes + ' Changes gespeichert'].filter(Boolean).join(' · ') }),
      st.configured ? h('button', { type: 'button', class: 'btn s', text: 'Jetzt abgleichen', onclick: async () => { try { const x = await api('/api/heat/sync', 'POST'); toast(x.message); show(); } catch (e) { fail(e); } } }) : null);
  const keyWarn = st.keyUnreadable ? note('Der gespeicherte Schlüssel lässt sich auf diesem Server nicht entschlüsseln (z. B. nach einem Umzug). Bitte neu eingeben.', 'bad')
    : st.hasKey && st.apiTool !== st.tool ? note('Eine direkte Anbindung ist noch für ' + ((st.tools.find(t => t.id === st.apiTool) || {}).name || st.apiTool) + ' gespeichert und ruht. Sie gilt wieder, wenn dieses Tool gewählt ist.', 'info') : null;
  const tabs = h('div', { class: 'tabs', role: 'tablist' });
  const body = h('div', { class: 'stack' });
  const show = async () => { try { settingsSection = 'Ticket-System'; wrap.replaceWith(await heatSection()); } catch (e) { fail(e); } };

  // Auswahl des Tools: Karten wie im Mockup. Ein Klick speichert, gespeicherte Tickets bleiben, wie sie sind.
  const picker = h('div', { class: 'itsm-grid', role: 'radiogroup', 'aria-label': 'Ticket-System' }, ...st.tools.map(t => h('label', { class: 'choice' + (t.id === st.tool ? ' on' : '') },
    h('input', { type: 'radio', name: 'itsm-tool', value: t.id, checked: t.id === st.tool, onchange: async () => {
      try { await api('/api/heat/tool', 'PUT', { tool: t.id }); heatTab = ''; toast('Ticket-System: ' + t.name + '.'); show(); } catch (e) { fail(e); } } }),
    h('span', null, h('strong', { text: t.name }), h('br'), h('span', { class: 'muted', text: (t.api ? 'Export und direkte Anbindung' : t.id === 'other' ? 'Export mit eigener Spaltenzuordnung' : 'Export') + (t.examples ? ' · z. B. ' + t.examples : '') })))));
  const dispName = h('input', { value: st.customName || '', placeholder: tool.name, maxlength: '60' });
  const nameRow = h('form', { class: 'row', onsubmit: async ev => { ev.preventDefault();
    try { await api('/api/heat/tool', 'PUT', { tool: st.tool, displayName: dispName.value }); toast('Gespeichert.'); show(); } catch (e) { fail(e); } } },
    h('div', { class: 'grow' }, field('Anzeigename (freiwillig)', dispName)), h('button', { class: 'btn s', text: 'Speichern' }));

  const drawTabs = () => {
    const T = [['export', 'Export importieren']];
    if (tool.api) T.unshift(['api', 'Direkte Anbindung (empfohlen)']);
    if (tool.id === 'other') T.unshift(['cols', 'Spalten zuordnen']);
    tabs.replaceChildren(...T.map(([k, t]) =>
      h('button', { type: 'button', role: 'tab', class: k === heatTab ? 'on' : '', 'aria-selected': String(k === heatTab), text: t, onclick: () => { heatTab = k; drawTabs(); draw(); } })));
  };

  const stepList = () => h('ol', { class: 'steps', 'aria-label': 'Schritte' }, ...['Adresse', 'Zugang einrichten', 'Zugangsdaten', 'Verbindung testen'].map((t, i) =>
    h('li', { 'aria-current': i + 1 === w.step ? 'step' : null }, h('span', { class: 'num' + (i + 1 === w.step ? '' : i + 1 < w.step ? ' done' : ' todo'), text: i + 1 < w.step ? '✓' : String(i + 1) }),
      h('span', { class: 'heat-step' + (i + 1 === w.step ? ' on' : ''), text: t }))));

  const PLACE = { ivanti: { Cloud: 'firma.ivanticloud.com', Server: 'heat.firma.ch' }, servicenow: { Cloud: 'firma.service-now.com', Server: 'firma.service-now.com' }, jira: { Cloud: 'firma.atlassian.net', Server: 'jira.firma.ch' } };
  const VARIANTS = {
    ivanti: [['Cloud', 'Cloud', 'Ivanti Neurons for ITSM, Adresse wie firma.ivanticloud.com. Der API-Schlüssel ist immer verfügbar.'],
      ['Server', 'Eigener Server (On-Premises)', 'Ivanti Service Manager ab Version 2017.3. Ältere Heat-Versionen haben keine REST-Schnittstelle: dann den Export importieren.']],
    jira: [['Cloud', 'Jira Cloud', 'Adresse wie firma.atlassian.net. Anmeldung mit E-Mail und API-Token.'],
      ['Server', 'Jira Data Center (eigener Server)', 'Anmeldung mit persönlichem Zugriffstoken (ab Jira 8.14).']],
  };
  const stepOne = () => {
    const msg = h('div', { role: 'status' });
    const host = h('input', { id: 'heat-host', value: w.host, placeholder: PLACE[tool.id][w.variant] || '', autocomplete: 'off', spellcheck: 'false' });
    const check = () => { w.host = host.value.trim().toLowerCase().replace(/\.$/, ''); const p = heatHostProblem(w.variant, w.host, tool.id);
      msg.replaceChildren(p ? h('span', { class: 'bad-text', text: p }) : w.host ? h('span', { class: 'ok-text', text: '✓ Format passt.' })
        : h('span', { class: 'muted', text: 'Nur der Servername, z. B. ' + (PLACE[tool.id][w.variant] || '') + ', ohne https:// und ohne Pfad. https:// wird ergänzt.' })); };
    host.addEventListener('input', check); check();
    const V = VARIANTS[tool.id];
    return [h('h2', { text: '1 · ' + (V ? 'Welche Variante und welche Adresse?' : 'Welche Adresse?') }),
      V ? h('fieldset', { class: 'stack' }, h('legend', { class: 'kicker', text: 'Wo läuft ' + tool.name + '?' }), ...V.map(([k, t, d]) => h('label', { class: 'choice' + (k === w.variant ? ' on' : '') },
        h('input', { type: 'radio', name: 'heat-variant', value: k, checked: k === w.variant, onchange: () => { w.variant = k; draw(); } }),
        h('span', null, h('strong', { text: t }), h('br'), h('span', { class: 'muted', text: d }))))) : null,
      field('Adresse von ' + tool.name, host), msg,
      w.variant === 'Server' || tool.id === 'servicenow' ? h('p', { class: 'muted', text: 'Der Release-Master-Server muss ' + tool.name + ' über HTTPS erreichen und dessen Zertifikat vertrauen. Bei einem firmeneigenen Zertifikat das Stammzertifikat auf dem Release-Master-Server installieren.' }) : null];
  };

  const stepTwo = () => {
    const list = ITSM_CHECKLIST[tool.id] || [];
    return [h('h2', { text: '2 · Das muss der Admin von ' + tool.name + ' tun' }),
      h('p', { class: 'muted', text: 'Diese Liste können Sie weitergeben. Danach braucht Release Master nur noch die Zugangsdaten.' }),
      h('ol', { class: 'stack plain-ol' }, ...list.map(t => h('li', { text: t }))),
      h('p', { class: 'muted', text: 'Release Master liest nur Changes und ihren Status. Es schreibt nie etwas nach ' + tool.name + '.' }),
      h('div', null, h('button', { type: 'button', class: 'btn s', text: 'Liste kopieren', onclick: async () => {
        try { await navigator.clipboard.writeText('Zugang für Release Master zu ' + tool.name + ' (nur lesen)\n' + list.map((t, i) => (i + 1) + '. ' + t).join('\n')); toast('Kopiert.'); } catch { toast('Kopieren ist hier nicht möglich. Bitte markieren und kopieren.', 'warn'); } } }))];
  };

  const stepThree = () => {
    const keyLabel = tool.id === 'ivanti' ? 'API-Schlüssel (Reference ID)' : tool.id === 'jira' ? (w.variant === 'Server' ? 'Persönliches Zugriffstoken' : 'API-Token')
      : w.auth === 'basic' ? 'Passwort des technischen Benutzers' : 'REST-API-Schlüssel';
    const key = h('input', { id: 'heat-key', type: 'password', value: w.key, autocomplete: 'new-password', placeholder: keyHere ? 'Gespeichert. Leer lassen, um ihn zu behalten.' : 'Einfügen', oninput: () => { w.key = key.value.trim(); } });
    const interval = h('input', { type: 'number', min: '5', max: '1440', value: w.interval, class: 'narrow', oninput: () => { w.interval = interval.value; } });
    const approved = h('input', { value: w.approved, oninput: () => { w.approved = approved.value; } });
    const user = h('input', { value: w.user, autocomplete: 'off', spellcheck: 'false', placeholder: tool.id === 'jira' ? 'svc-releasemaster@firma.ch' : 'svc-releasemaster', oninput: () => { w.user = user.value.trim(); } });
    const project = h('input', { value: w.project, class: 'narrow', autocomplete: 'off', spellcheck: 'false', placeholder: 'ITSM', oninput: () => { w.project = project.value.trim().toUpperCase(); } });
    const authBox = tool.id === 'servicenow' ? h('fieldset', { class: 'stack' }, h('legend', { class: 'kicker', text: 'Anmeldung' }),
      ...[['apikey', 'REST-API-Schlüssel (empfohlen)', 'Ab ServiceNow Washington DC. Der Schlüssel gehört zum technischen Benutzer.'], ['basic', 'Technischer Benutzer mit Passwort', 'Für ältere Versionen. Der Benutzer braucht «Web service access only».']]
        .map(([k, t, d]) => h('label', { class: 'choice' + (k === w.auth ? ' on' : '') }, h('input', { type: 'radio', name: 'sn-auth', value: k, checked: k === w.auth, onchange: () => { w.auth = k; draw(); } }),
          h('span', null, h('strong', { text: t }), h('br'), h('span', { class: 'muted', text: d }))))) : null;
    const needUser = (tool.id === 'jira' && w.variant === 'Cloud') || (tool.id === 'servicenow' && w.auth === 'basic');
    return [h('h2', { text: '3 · Zugangsdaten hinterlegen' }), authBox,
      tool.id === 'jira' ? field('Projektschlüssel', project) : null,
      needUser ? field(tool.id === 'jira' ? 'E-Mail des Lese-Kontos' : 'Technischer Benutzer', user) : null,
      field(keyLabel, key),
      h('div', { class: 'msg info', text: 'Schlüssel, Token oder Passwort werden verschlüsselt gespeichert und nie mehr angezeigt, auch nicht Administratoren. Sie können nur ersetzt oder entfernt werden. Beides steht im Audit-Trail.' }),
      h('div', { class: 'grid2' }, field('Abgleich alle … Minuten', interval), field('Als genehmigt gelten diese Status', approved)),
      h('p', { class: 'muted', text: 'Die Status heissen in jedem Tool etwas anders. Tragen Sie die Status ein, die bei Ihnen nach dem CAB-Entscheid kommen, getrennt mit Komma. Vorgabe für ' + tool.name + ': ' + tool.defaultApproved + '.' }),
      keyHere ? h('div', null, h('button', { type: 'button', class: 'btn s danger', text: 'Gespeicherten Schlüssel entfernen', onclick: async () => {
        try { await api('/api/heat', 'PUT', { removeKey: true }); toast('Schlüssel entfernt. Der Abgleich ist aus.'); show(); } catch (e) { fail(e); } } })) : null];
  };

  const payload = () => ({ variant: tool.id === 'servicenow' ? 'Cloud' : w.variant, host: w.host, apiKey: w.key || null, user: w.user, auth: w.auth, project: w.project });
  const stepFour = () => {
    const out = h('div', { class: 'stack', 'aria-live': 'polite' });
    const drawTest = () => out.replaceChildren(...(w.test ? [
      ...w.test.checks.map(c => h('div', { class: 'msg ' + (c.state === 'ok' ? 'ok' : c.state === 'bad' ? 'bad' : 'info') },
        h('strong', { text: (c.state === 'ok' ? '✓ ' : c.state === 'bad' ? '✕ ' : '– ') + c.title }), h('div', { text: c.detail }))),
      w.test.ok ? h('div', { class: 'msg ok', role: 'status', text: 'Verbindung steht. Mit «Speichern und aktivieren» wird der Abgleich eingeschaltet, und das Gate «Changes vom CAB genehmigt» zählt ab dann.' }) : null] : []));
    drawTest();
    return [h('h2', { text: '4 · Verbindung testen' }),
      h('p', { class: 'muted', text: 'Der Test ruft die Adresse auf, prüft die Anmeldung und liest einen Change zur Probe. Es wird nichts gespeichert und nichts nach ' + tool.name + ' geschrieben.' }),
      h('div', null, h('button', { type: 'button', class: 'btn', text: 'Verbindung testen', onclick: async (ev) => {
        ev.target.disabled = true; ev.target.textContent = 'Teste …';
        try { w.test = await api('/api/heat/test', 'POST', payload()); drawTest(); } catch (e) { fail(e); }
        finally { ev.target.disabled = false; ev.target.textContent = 'Verbindung testen'; } } })), out];
  };

  const draw = () => {
    if (heatTab === 'export') { body.replaceChildren(exportPart()); return; }
    if (heatTab === 'cols') { body.replaceChildren(colsPart()); return; }
    const parts = [stepOne, stepTwo, stepThree, stepFour][w.step - 1]();
    const back = h('button', { type: 'button', class: 'btn', text: 'Zurück', disabled: w.step === 1, onclick: () => { w.step--; draw(); } });
    const next = h('button', { type: 'button', class: 'btn p', text: w.step === 4 ? 'Speichern und aktivieren' : 'Weiter', onclick: async () => {
      if (w.step === 1) { const p = !w.host ? 'Bitte die Adresse eingeben.' : heatHostProblem(w.variant, w.host, tool.id); if (p) { toast(p, 'bad'); return; } }
      if (w.step === 3) {
        if (!w.key && !keyHere) { toast('Bitte Schlüssel, Token oder Passwort eingeben.', 'bad'); return; }
        if (tool.id === 'jira' && !/^[A-Z][A-Z0-9_]{0,19}$/.test(w.project)) { toast('Bitte den Projektschlüssel eingeben, z. B. «ITSM».', 'bad'); return; }
        if (((tool.id === 'jira' && w.variant === 'Cloud') || (tool.id === 'servicenow' && w.auth === 'basic')) && !w.user) { toast(tool.id === 'jira' ? 'Bitte die E-Mail des Lese-Kontos eingeben.' : 'Bitte den technischen Benutzer eingeben.', 'bad'); return; }
      }
      if (w.step < 4) { w.step++; draw(); return; }
      try { await api('/api/heat', 'PUT', Object.assign(payload(), { intervalMinutes: Number(w.interval), approvedStatuses: w.approved }));
        toast(w.test && w.test.ok ? 'Gespeichert. Der Abgleich läuft ab jetzt.' : 'Gespeichert. Der Verbindungstest war noch nicht erfolgreich.', w.test && w.test.ok ? 'ok' : 'warn'); show(); } catch (e) { fail(e); } } });
    body.replaceChildren(h('div', { class: 'heat-wiz' }, stepList(), h('div', { class: 'card stack' }, ...parts, h('div', { class: 'row heat-nav' }, back, next))));
  };

  // «Anderes Tool»: welche Spalte des Exports Nummer, Status, Betreff und (freiwillig) Art enthält. Gross/klein egal.
  const colsPart = () => {
    const c = st.columns;
    const num = h('input', { value: c.number, placeholder: 'z. B. Ticket-Nr.' }), sta = h('input', { value: c.status, placeholder: 'z. B. Status' });
    const sub = h('input', { value: c.subject, placeholder: 'z. B. Titel' }), kin = h('input', { value: c.kind, placeholder: 'z. B. Typ' });
    return h('form', { class: 'card stack', onsubmit: async ev => { ev.preventDefault();
      if (!num.value.trim() || !sta.value.trim()) { toast('Nummer und Status sind nötig.', 'bad'); return; }
      try { await api('/api/heat/tool', 'PUT', { tool: 'other', columns: { number: num.value, status: sta.value, subject: sub.value, kind: kin.value } }); heatTab = 'export'; toast('Zuordnung gespeichert.'); show(); } catch (e) { fail(e); } } },
      h('h2', { text: 'Spalten zuordnen' }),
      h('p', { class: 'muted mt0', text: 'Einmal festlegen, wie die Spalten im Export Ihres Tools heissen. Genau so, wie sie in der Kopfzeile stehen; Gross- und Kleinschreibung spielt keine Rolle.' }),
      h('div', { class: 'grid2' }, field('Spalte mit der Nummer', num), field('Spalte mit dem Status', sta), field('Spalte mit dem Betreff (freiwillig)', sub), field('Spalte mit der Art (freiwillig)', kin)),
      h('p', { class: 'muted', text: 'Art: steht dort z. B. «Change», «Incident» oder «Problem», erkennt der Import die Art pro Zeile. Ohne diese Spalte wählen Sie die Art in der Vorschau.' }),
      h('div', null, h('button', { class: 'btn p', text: 'Speichern' })));
  };

  const exportPart = () => {
    const file = h('input', { type: 'file', accept: '.csv,.xlsx', 'aria-label': 'Export-Datei auswählen' });
    const out = h('div', { class: 'stack' });
    const KL = { Changes: 'Changes', Incidents: 'Incidents', Problems: 'Problems' };
    const ONE = { Changes: 'Change', Incidents: 'Incident', Problems: 'Problem' };
    // Aus welchem Tool die Datei stammt: Vorgabe ist das gewählte, für Kunden mit einem anderen Tool umstellbar.
    const from = h('select', { 'aria-label': 'Aus welchem Tool?' }, ...st.tools.filter(t => t.id !== 'other' || st.columns.number).map(t => h('option', { value: t.id, text: t.name, selected: t.id === st.tool })));
    // Erst Vorschau: das Tool erkennt, ob die Datei Changes, Incidents oder Problems enthält. Die Erkennung lässt sich korrigieren.
    const preview = async (kind) => {
      const f = file.files[0]; if (!f) { toast('Bitte eine Datei wählen.', 'bad'); return; }
      out.replaceChildren(h('p', { class: 'muted', role: 'status', text: 'Datei wird gelesen … Bei grossen Exporten kann das einige Sekunden dauern.' }));
      const q = '&tool=' + encodeURIComponent(from.value);
      try {
        const p = await api('/api/heat/import?name=' + encodeURIComponent(f.name) + (kind ? '&kind=' + kind : '') + q, 'POST', undefined, f);
        const sel = h('select', { 'aria-label': 'Art der Datei', onchange: () => preview(sel.value) }, ...Object.keys(KL).map(k => h('option', { value: k, text: KL[k] })));
        sel.value = p.kind;
        out.replaceChildren(h('div', { class: 'card stack' },
          h('div', { class: 'row' }, h('strong', { text: (kind ? 'Gewählt: ' : 'Erkannt: ') + KL[p.kind] + ' · ' + p.count + (p.count === 1 ? ' Zeile' : ' Zeilen') + ' · gelesen als ' + p.toolName }), h('span', { class: 'grow' }), field('Art', sel)),
          h('div', { class: 'scroll' }, h('table', null, h('thead', null, h('tr', null, ...['Nummer', 'Status', 'Betreff'].map(t => h('th', { text: t })))),
            h('tbody', null, ...p.sample.map(x => h('tr', null, h('td', { text: x.number }), h('td', { text: x.status }), h('td', { text: x.subject || '–' })))))),
          p.info ? h('p', { class: 'muted', text: (p.info.kindReason ? 'Art ' + p.info.kindReason + '. ' : '') + (/^Blatt /.test(p.info.sheet) ? p.info.sheet : 'Blatt «' + p.info.sheet + '»') + ', Kopfzeile in Zeile ' + p.info.headerRow + '. Nummer aus «' + p.info.numberColumn + '», Status aus «' + p.info.statusColumn + '», '
            + (p.info.subjectColumn ? 'Betreff aus «' + p.info.subjectColumn + '».' : 'keine Spalte für den Betreff gefunden.')
            + ' ' + p.info.rows + ' Datenzeilen gelesen, ' + p.count + ' übernommen'
            + (p.info.noNumber ? ', ' + p.info.noNumber + ' ohne gültige Nummer' : '') + (p.info.noStatus ? ', ' + p.info.noStatus + ' ohne Status' : '')
            + (p.info.otherKind ? ', ' + p.info.otherKind + ' einer anderen Art übersprungen (dafür die Art oben umstellen und nochmals importieren)' : '')
            + (p.info.duplicates ? ', ' + p.info.duplicates + ' weitere Zeilen zum gleichen ' + ONE[p.kind] + ' zusammengeführt' : '') + '.' }) : null,
          p.columns.length ? h('p', { class: 'muted', text: 'Weitere Spalten: ' + p.columns.join(', ') + (p.columns.length >= 30 ? ' …' : '') }) : null,
          p.removes ? note(p.removes + ' bisher gespeicherte ' + KL[p.kind] + ' stehen nicht mehr in dieser Datei und hängen an keinem Eintrag. Sie werden beim Importieren entfernt.', 'warn') : null,
          p.kind !== 'Changes' ? note(KL[p.kind] + ' zählen nicht für das Gate «Changes vom CAB genehmigt». Sie stehen unter Bibliothek › Tickets › ' + KL[p.kind] + ' und lassen sich an Releases hängen.', 'ok') : null,
          h('div', { class: 'row' }, h('button', { type: 'button', class: 'btn', text: 'Abbrechen', onclick: () => { file.value = ''; out.replaceChildren(); } }),
            h('button', { type: 'button', class: 'btn p', text: p.count + ' ' + KL[p.kind] + ' importieren', onclick: async (ev) => {
              ev.target.disabled = true;
              try { const x = await api('/api/heat/import?commit=true&kind=' + p.kind + '&name=' + encodeURIComponent(f.name) + q, 'POST', undefined, f);
                const rm = x.removed ? ' ' + x.removed + ' nicht mehr in der Datei, entfernt.' : '';
                toast(x.kind === 'Incidents' || x.kind === 'Problems' ? x.count + ' ' + KL[x.kind] + ' übernommen, ' + x.changed + ' neu.' + rm + ' Zu sehen unter Bibliothek › Tickets › ' + KL[x.kind] + '.'
                  : x.count + ' Changes übernommen, ' + x.changed + ' mit neuem Status.' + rm + ' Zu sehen unter Bibliothek › Tickets.'); show(); }
              catch (e) { ev.target.disabled = false; fail(e); } } }))));
      } catch (e) { out.replaceChildren(note('Die Datei liess sich nicht lesen: ' + (e && e.message ? e.message : e), 'bad')); }
    };
    file.addEventListener('change', () => { out.replaceChildren(); if (file.files[0]) preview(); });
    from.addEventListener('change', () => { out.replaceChildren(); if (file.files[0]) preview(); });
    const check = h('button', { type: 'button', class: 'btn p', text: 'Datei prüfen und importieren', onclick: () => preview() });
    return h('div', { class: 'card stack' }, h('h2', { text: 'Export aus ' + TN + ' importieren' }),
      h('p', { text: tool.api ? 'Ohne Schlüssel und ohne Zugang. Eine berechtigte Person exportiert Changes, Incidents oder Problems mit dem eigenen Konto und lädt die Datei hier hoch.'
        : 'Eine berechtigte Person exportiert Changes, Incidents oder Problems mit dem eigenen Konto und lädt die Datei hier hoch. Eine direkte Anbindung für ' + tool.name + ' folgt später.' }),
      h('ol', { class: 'stack plain-ol' },
        h('li', { text: tool.exportHelp + ' Alle weiteren Spalten werden mitgespeichert.' }),
        h('li', { text: 'Die Datei hier auswählen. Das Tool erkennt, ob es Changes, Incidents oder Problems sind, und zeigt eine Vorschau. Die Erkennung lässt sich dort ändern.' }),
        h('li', { text: 'Bestehende werden aktualisiert, neue ergänzt. Was aus einer früheren Datei stammt, in der neuen fehlt und an keinem Eintrag hängt, wird entfernt; die Vorschau nennt die Anzahl. Changes aus der direkten Anbindung ändert eine Datei nicht. Das Gate rechnet mit dem Stand der Changes. Datei, Person und jeder geänderte Status stehen im Audit-Trail.' })),
      note('Der Stand der Changes ist nur so aktuell wie der letzte Export. Ist er älter als 24 Stunden, ist das Gate nicht erfüllt, bis ein neuer Export importiert ist.'),
      h('div', { class: 'row' }, file, field('Aus welchem Tool?', from), check), out,
      (st.exportChanges || st.incidents || st.problems) ? h('div', { class: 'stack' }, h('h3', { text: 'Importierte Daten löschen' }),
        h('p', { class: 'muted mt0', text: 'Gespeichert aus Exporten: ' + st.exportChanges + ' Changes, ' + st.incidents + ' Incidents und ' + (st.problems || 0) + ' Problems. Löschen entfernt sie aus Release Master. Einträge in Releases bleiben unverändert, auch die Nummer im Feld Ticket. Ohne importierte Changes ist das Gate «Changes vom CAB genehmigt» inaktiv, bis wieder importiert wird (ausser die direkte Anbindung ist eingerichtet).' }),
        h('div', { class: 'row' }, h('button', { type: 'button', class: 'btn', text: 'Alle importierten Tickets löschen', onclick: async (ev) => {
          if (!await uiConfirm('Importierte Tickets löschen', 'Wirklich ' + st.exportChanges + ' Changes, ' + st.incidents + ' Incidents und ' + (st.problems || 0) + ' Problems aus Exporten löschen? Einträge in Releases bleiben unverändert.', { ok: 'Löschen', danger: true })) return;
          ev.target.disabled = true;
          try { const x = await api('/api/heat/imported', 'DELETE'); toast(x.changes + ' Changes, ' + x.incidents + ' Incidents und ' + x.problems + ' Problems gelöscht.', 'ok'); show(); }
          catch (e) { ev.target.disabled = false; fail(e); } } }))) : null);
  };

  drawTabs(); draw();
  wrap.append(h('div', { class: 'card stack' }, h('h2', { text: 'Ticket-System' }),
    h('p', { text: 'Aus welchem Tool kommen Changes, Incidents und Problems? Release Master liest sie nur lesend und speichert ihren Status. Damit wird das Gate «Changes vom CAB genehmigt» aktiv. Jede Einrichtung und jeder geänderte Status steht im Audit-Trail. Ein Wechsel des Tools ändert gespeicherte Tickets und Einträge nicht.' }),
    picker, nameRow),
    status, keyWarn, tabs, body);
  return wrap;
}

async function authSection() {
  const all = await loadSettings();
  let mode = all['Auth:Mode'].value;
  const M = [['Windows', 'Windows-Anmeldung (Active Directory)', 'Automatisch angemeldet im Firmennetz. Administratoren über eine AD-Gruppe.'],
    ['Oidc', 'Firmenkonto per SSO (Entra ID oder anderer OpenID-Connect-Anbieter)', 'Anmeldung über den Browser, auch ausserhalb der Domäne. Den zweiten Faktor regelt Ihr Anbieter.'],
    ['Local', 'Eigene Benutzer im Tool', 'Benutzername und Passwort. Für Installationen ohne Verzeichnis.']];
  const box = h('div', { class: 'stack' });
  const extra = h('div', { class: 'stack' });
  const group = h('input', { value: all['Auth:AdminGroup'].value, placeholder: 'z. B. FIRMA\\RM-Administratoren' });
  const authority = h('input', { value: all['Auth:Oidc:Authority'].value, placeholder: 'https://login.microsoftonline.com/<Mandant>/v2.0' });
  const client = h('input', { value: all['Auth:Oidc:ClientId'].value });
  const draw = () => {
    box.replaceChildren(...M.map(([k, t, d]) => h('label', { class: 'choice' + (k === mode ? ' on' : '') },
      h('input', { type: 'radio', name: 'auth', value: k, checked: k === mode, onchange: () => { mode = k; draw(); } }), h('span', null, h('strong', { text: t }), h('br'), h('span', { class: 'muted', text: d })))));
    extra.replaceChildren(...(mode === 'Windows' ? [field('AD-Gruppe für Administratoren', group)] : mode === 'Oidc'
      ? [field('Aussteller (Authority)', authority), field('Client-ID', client), h('p', { class: 'muted', text: 'Das Client-Secret legt das Setup in der Konfigurationsdatei ab, nicht in der Datenbank.' })] : []));
  };
  draw();
  const ap = await api('/api/settings/auth-pending');
  const NAMES = { 'Auth:Mode': 'Anmeldeart', 'Auth:AdminGroup': 'AD-Gruppe', 'Auth:Oidc:Authority': 'Aussteller', 'Auth:Oidc:ClientId': 'Client-ID' };
  const authPendingBox = ap.values ? h('div', { class: 'card stack' },
    h('div', { class: 'row' }, pill('Wartet auf Bestätigung', 'warn'), h('span', { text: 'Beantragt von ' + ap.by + ':' })),
    h('ul', { class: 'mt0' }, ...Object.entries(ap.values).map(([k, v]) => h('li', { text: (NAMES[k] || k) + ': ' + (v || '(leer)') }))),
    h('div', { class: 'row' },
      ap.by.toLowerCase() === me.login.toLowerCase() ? h('span', { class: 'muted', text: 'Bestätigen muss eine andere administrierende Person.' })
        : h('button', { type: 'button', class: 'btn s', text: 'Bestätigen', onclick: async () => { try { const r = await api('/api/settings/auth-pending/confirm', 'POST', { values: ap.values });
          toast(r.restartNeeded ? 'Bestätigt. Die neue Anmeldeart gilt nach einem Neustart des Dienstes.' : 'Bestätigt. Gilt nach einem Neustart des Dienstes.', 'warn'); settingsPage(); } catch (e) { fail(e); } } }),
      h('button', { type: 'button', class: 'btn s', text: 'Verwerfen', onclick: async () => { try { await api('/api/settings/auth-pending', 'DELETE'); toast('Verworfen.'); settingsPage(); } catch (e) { fail(e); } } }))) : null;
  const byMail = h('input', { type: 'checkbox', checked: (all['Auth:ResetByMail'] ? all['Auth:ResetByMail'].value : 'aus') === 'an' });
  const resetBox = me.mode === 'Local' ? h('fieldset', { class: 'stack' }, h('legend', { class: 'kicker', text: 'Passwort vergessen (eigene Benutzer)' }),
    h('p', { class: 'muted', text: 'Immer möglich: Antrag auf der Anmeldeseite, eine administrierende Person prüft die Identität und gibt einen Einmal-Code mündlich weiter.' }),
    h('label', { class: 'row' }, byMail, 'Zusätzlich: Link per Mail an die hinterlegte Adresse (30 Minuten gültig)'),
    h('p', { class: 'muted', text: 'Gilt nur für Konten mit Mailadresse und nie für Administratoren und Freigeber. Braucht den Mailversand (Bereich E-Mail) und die Adresse des Tools (Bereich Allgemein). Fehlt etwas davon, geht der Antrag an die Administratoren.' })) : null;
  return h('form', { class: 'card stack', onsubmit: async ev => { ev.preventDefault();
    try { const x = await api('/api/settings', 'PUT', Object.assign({ 'Auth:Mode': mode, 'Auth:AdminGroup': group.value, 'Auth:Oidc:Authority': authority.value, 'Auth:Oidc:ClientId': client.value },
      me.mode === 'Local' ? { 'Auth:ResetByMail': byMail.checked ? 'an' : 'aus' } : {}));
      if (x && x.pending) { toast('Beantragt. Die Änderung an der Anmeldung gilt, sobald eine zweite administrierende Person bestätigt.', 'warn'); settingsPage(); return; }
      toast(mode === me.mode ? 'Gespeichert.' : 'Gespeichert. Die neue Anmeldeart gilt nach einem Neustart des Dienstes. Prüfen Sie vorher, dass Sie sich damit anmelden können.', mode === me.mode ? 'ok' : 'warn'); } catch (e) { fail(e); } } },
    h('h2', { text: 'Anmeldung' }), h('p', { class: 'muted', text: 'Aktiv ist jetzt: ' + M.find(m => m[0] === me.mode)[1] + '.' }),
    authPendingBox,
    h('p', { class: 'muted', text: 'Anmeldeart, AD-Gruppe der Administratoren und SSO-Anbieter entscheiden, wer Administrator wird. Eine Änderung gilt erst, wenn eine zweite administrierende Person sie bestätigt (gibt es nur einen Administrator, gilt sie sofort).' }),
    h('fieldset', { class: 'stack' }, h('legend', { class: 'kicker', text: 'Wie melden sich Benutzer an?' }), box), extra, resetBox,
    h('div', null, h('button', { class: 'btn p', text: 'Speichern' })));
}

async function ruleSection() {
  const r = await api('/api/settings/author-rule');
  let pick = r.value;
  const R = [['Streng', 'Streng (empfohlen)', 'Wer an einem Release oder Eintrag mitgeschrieben hat, darf ihn nicht freigeben, auch nicht als Administrator. Freigeben muss eine zweite Person.'],
    ['Mit Begründung', 'Mit Begründung', 'Ein Mitautor darf ausnahmsweise selbst freigeben, muss aber einen Grund angeben (mindestens 10 Zeichen). Der Grund steht im Audit-Trail und im versiegelten Dokument.'],
    ['Aus', 'Aus', 'Mitautoren dürfen ohne Begründung freigeben. Jede solche Freigabe wird trotzdem im Audit-Trail und im versiegelten Dokument als Ausnahme vermerkt.']];
  const box = h('div', { class: 'stack' });
  const draw = () => box.replaceChildren(...R.map(([k, t, d]) => h('label', { class: 'choice' + (k === pick ? ' on' : '') },
    h('input', { type: 'radio', name: 'rule', value: k, checked: k === pick, onchange: () => { pick = k; draw(); } }), h('span', null, h('strong', { text: t }), h('br'), h('span', { class: 'muted', text: d })))));
  draw();
  const pending = r.pending ? h('div', { class: 'card row' }, pill('Wartet auf Bestätigung', 'warn'),
    h('span', { text: 'Änderung auf «' + r.pending + '», beantragt von ' + r.pendingBy + '.' }),
    r.pendingBy.toLowerCase() === me.login.toLowerCase() ? h('span', { class: 'muted', text: 'Bestätigen muss eine andere administrierende Person.' })
      : h('button', { type: 'button', class: 'btn s', text: 'Bestätigen', onclick: async () => { try { await api('/api/settings/author-rule/confirm', 'POST', { value: r.pending }); toast('Bestätigt. Die Regel gilt ab sofort.'); settingsPage(); } catch (e) { fail(e); } } })) : null;
  return h('form', { class: 'card stack', onsubmit: async ev => { ev.preventDefault();
    try { const x = await api('/api/settings/author-rule', 'PUT', { value: pick });
      toast(x.pending ? 'Beantragt. Die Lockerung gilt, sobald eine zweite administrierende Person bestätigt.' : 'Gespeichert. Die Regel gilt ab sofort.', x.pending ? 'warn' : 'ok'); settingsPage(); } catch (e) { fail(e); } } },
    h('h2', { text: 'Freigabe im Vier-Augen-Prinzip' }),
    h('p', { text: 'Diese Regel legt fest, ob jemand, der an einem Release oder Eintrag mitgeschrieben hat, ihn selbst freigeben darf. Nur Administratoren können sie ändern.' }),
    h('div', { class: 'msg warn' }, h('strong', { text: 'Hinweis für regulierte Kunden: ' }),
      'Für Banken unter FINMA-Aufsicht und für ISO-27001-Betriebe ist das Vier-Augen-Prinzip bei Freigaben meist Pflicht. Lassen Sie die Regel auf «Streng», ausser Ihre Weisungen erlauben Ausnahmen. ',
      'Jede Änderung dieser Regel steht im Audit-Trail. Eine Lockerung wird erst wirksam, wenn eine zweite administrierende Person sie bestätigt (gibt es nur einen Administrator, gilt sie sofort). Eine Verschärfung gilt sofort.'),
    pending,
    h('fieldset', { class: 'stack' }, h('legend', { class: 'kicker', text: 'Darf ein Mitautor freigeben?' }), box),
    h('p', { class: 'muted', text: 'Aktiv ist jetzt: ' + r.value + '.' }),
    h('div', null, h('button', { class: 'btn p', text: 'Speichern' })));
}


/** Arbeitsweise: voller Ablauf oder einfacher Modus. Einschalten des einfachen Modus braucht wie jede Lockerung eine zweite administrierende Person. */
/** Welche Funktionen genutzt werden (aus dem Audit-Trail): Grundlage, um Unbenutztes auszublenden. */
async function usageSection(days) {
  const d = await api('/api/admin/usage?days=' + (days || 90));
  const box = h('div', { class: 'card stack' });
  const pick = h('select', { 'aria-label': 'Zeitraum', onchange: async () => box.replaceWith(await usageSection(Number(pick.value))) },
    ...[[30, 'letzte 30 Tage'], [90, 'letzte 90 Tage'], [365, 'letztes Jahr']].map(([v, t]) => h('option', { value: String(v), text: t, selected: v === d.days })));
  const unused = d.features.filter(f => !f.count);
  box.append(
    h('div', { class: 'row' }, h('h2', { class: 'grow mt0', text: 'Nutzung' }), pick),
    h('p', { class: 'muted mt0', text: 'Gezählt aus dem Audit-Trail: wie oft jede Funktion benutzt wurde und von wie vielen Personen. Was lange niemand braucht, lässt sich ausblenden oder mit dem einfachen Modus (Arbeitsweise) weglassen.' }),
    unused.length ? note(unused.length + (unused.length === 1 ? ' Funktion wurde' : ' Funktionen wurden') + ' im Zeitraum nie genutzt: ' + unused.map(f => f.name).join(', ') + '.', 'info') : null,
    h('div', { class: 'scroll' }, h('table', null,
      h('thead', null, h('tr', null, ...['Funktion', 'Wo', 'Aktionen', 'Personen', 'Zuletzt'].map(t => h('th', { text: t })))),
      h('tbody', null, ...d.features.map(f => h('tr', { class: f.count ? '' : 'muted' },
        h('td', { text: f.name }), h('td', { text: f.where }), h('td', { class: 'tnum', text: String(f.count) }),
        h('td', { class: 'tnum', text: String(f.people) }), h('td', { text: f.lastUsed ? dt(f.lastUsed) : 'nie' })))))));
  return box;
}

async function workflowSection() {
  const w = await api('/api/settings/workflow');
  let pick = w.value;
  const O = [['Voll', 'Voller Ablauf', 'Sammeln, Prüfen, Go/No-Go, Go-Live, Nachbetrachtung. Mit Gates, Vier-Augen-Freigabe, Verteilen und Prüfer-Modus. Für Banken und FINMA-Kunden.'],
    ['Einfach', 'Einfacher Modus', 'Release anlegen, Einträge erfassen, als PDF veröffentlichen. Zwei Phasen: Entwurf und Veröffentlicht. Pflicht sind nur Titel und Beschreibung.']];
  const box = h('div', { class: 'stack' });
  const effect = h('div');
  const draw = () => {
    box.replaceChildren(...O.map(([k, t, d]) => h('label', { class: 'choice' + (k === pick ? ' on' : '') },
      h('input', { type: 'radio', name: 'workflow', value: k, checked: k === pick, onchange: () => { pick = k; draw(); } }), h('span', null, h('strong', { text: t }), h('br'), h('span', { class: 'muted', text: d })))));
    const lines = pick === w.value ? [] : pick === 'Einfach'
      ? [w.running.length ? w.running.length + (w.running.length === 1 ? ' Release ist' : ' Releases sind') + ' mitten in der Prüfung (' + w.running.join(', ') + '). Sie lassen sich danach direkt veröffentlichen.' : 'Kein Release ist gerade in der Prüfung.',
         'Bereits erteilte Freigaben bleiben gespeichert und sind nach dem Zurückschalten wieder da.', 'Versiegelte Fassungen im Archiv ändern sich nicht.']
      : ['Releases, die im einfachen Modus veröffentlicht wurden, bleiben versiegelt und tragen im PDF den Vermerk «einfacher Modus».',
         'Entwürfe starten in der Phase «Sammeln». Ihre Einträge brauchen wieder eine Vier-Augen-Freigabe.', 'Fehlende Angaben wie Risiko oder Rollback zeigt das Cockpit als offene Gates.'];
    effect.replaceChildren(lines.length ? h('div', { class: 'msg warn' }, h('strong', { text: pick === 'Einfach' ? 'Was beim Umschalten passiert' : 'Was beim Zurückschalten passiert' }), h('ul', null, ...lines.map(l => h('li', { text: l })))) : '');
  };
  draw();
  const pending = w.pending ? h('div', { class: 'card row' }, pill('Wartet auf Bestätigung', 'warn'),
    h('span', { text: 'Umschalten auf «' + (w.pending === 'Einfach' ? 'Einfacher Modus' : 'Voller Ablauf') + '», beantragt von ' + w.pendingBy + '.' }),
    w.pendingBy.toLowerCase() === me.login.toLowerCase() ? h('span', { class: 'muted', text: 'Bestätigen muss eine andere administrierende Person.' })
      : h('button', { type: 'button', class: 'btn s', text: 'Bestätigen', onclick: async () => { try { await api('/api/settings/workflow/confirm', 'POST', { value: w.pending }); await reloadMe(); toast('Bestätigt. Die Arbeitsweise gilt ab sofort.'); } catch (e) { fail(e); } } })) : null;
  return h('form', { class: 'card stack', onsubmit: async ev => { ev.preventDefault();
    try { const x = await api('/api/settings/workflow', 'PUT', { value: pick });
      await reloadMe();
      toast(x.pending ? 'Beantragt. Der einfache Modus gilt, sobald eine zweite administrierende Person bestätigt.' : 'Gespeichert. Die Arbeitsweise gilt ab sofort.', x.pending ? 'warn' : 'ok'); } catch (e) { fail(e); } } },
    h('h2', { text: 'Wie arbeitet ihr mit Release Master?' }),
    h('p', { text: 'Gilt für die ganze Installation. Umschalten blendet nur aus, gelöscht wird nichts. Zurückschalten ist jederzeit möglich, jede Änderung steht im Audit-Trail.' }),
    h('div', { class: 'msg warn' }, h('strong', { text: 'Hinweis für regulierte Kunden: ' }),
      'Im einfachen Modus veröffentlicht eine einzelne Person ohne zweite Prüfung. Für Banken unter FINMA-Aufsicht ist das meist nicht zulässig. ',
      'Einschalten wird darum erst wirksam, wenn eine zweite administrierende Person bestätigt (gibt es nur einen Administrator, gilt es sofort). Zurück zum vollen Ablauf gilt sofort.'),
    pending,
    h('fieldset', { class: 'stack' }, h('legend', { class: 'kicker', text: 'Arbeitsweise' }), box), effect,
    h('p', { class: 'muted', text: 'Aktiv ist jetzt: ' + (w.value === 'Einfach' ? 'Einfacher Modus' : 'Voller Ablauf') + '.' }),
    h('div', null, h('button', { class: 'btn p', text: 'Speichern' })));
}
/** Nach dem Umschalten: Rollen und Arbeitsweise neu laden, damit Seitenleiste und Seiten passen. */
async function reloadMe() { me = await api('/api/auth/me'); renderTop('#/einstellungen'); await settingsPage(); }

async function demoSection() {
  const d = await api('/api/demo');
  const word = h('input', { id: 'demo-word', autocomplete: 'off', spellcheck: 'false', style: 'max-width:200px' });
  const confirmBox = h('div');
  const TEXT = {
    start: ['Demo-Modus einschalten?', 'Demo einschalten', [
      'Eine eigene Demo-Datenbank wird angelegt und mit den sieben Beispieldateien gefüllt. Das dauert einige Sekunden.',
      'Alle Benutzer arbeiten danach mit den Beispieldaten und melden sich an wie gewohnt. Sie selbst haben in der Demo alle Rollen.',
      'Ihre echten Daten bleiben unverändert. Aus der Demo gehen keine E-Mails, keine Abfragen im Ticket-System und keine KI-Anfragen hinaus.']],
    stop: ['Demo-Modus beenden und Demo-Daten löschen?', 'Demo beenden', [
      'Die Demo-Datenbank wird gelöscht, mit allem, was in der Demo erfasst wurde.',
      'Alle arbeiten danach wieder mit den echten Daten, genau so, wie sie verlassen wurden.']],
    reset: ['Demo-Daten zurücksetzen?', 'Zurücksetzen', [
      'Die Demo-Datenbank wird neu aus den Beispieldaten aufgebaut. Was in der Demo erfasst wurde, geht verloren.', 'Die echten Daten sind nicht betroffen.']],
  };
  const run = async (kind) => {
    try { await api('/api/demo/' + kind, 'POST', { confirm: word.value }); localStorage.removeItem('rm-release'); location.hash = '#/'; location.reload(); }
    catch (e) { fail(e); }
  };
  const ask = (kind) => {
    const [title, label, lines] = TEXT[kind];
    word.value = '';
    confirmBox.replaceChildren(h('div', { class: 'msg warn stack' }, h('strong', { text: title }), h('ul', null, ...lines.map(l => h('li', { text: l }))),
      h('div', { class: 'row' }, h('label', { for: 'demo-word', text: 'Zur Bestätigung «' + d.word + '» tippen:' }), word,
        h('button', { type: 'button', class: 'btn p', text: label, onclick: () => run(kind) }),
        h('button', { type: 'button', class: 'btn', text: 'Abbrechen', onclick: () => confirmBox.replaceChildren() }))));
    word.focus();
  };
  const second = async () => {
    try { const x = await api('/api/demo/second-stand', 'POST');
      toast('Stand 2 eingespielt: ' + x.count + ' Changes in der Datei, ' + x.changed + ' mit neuem Status, ' + x.removed + ' entfernt. Die Ticket-Bibliothek zeigt den neuen Stand.');
      content().replaceChildren(await demoSection()); } catch (e) { fail(e); }
  };
  const content = () => document.querySelector('.settings > section');
  const since = d.since ? new Date(d.since).toLocaleString('de-CH', { dateStyle: 'short', timeStyle: 'short' }) : '';
  const status = h('div', { class: 'card stack' },
    h('div', { class: 'row' }, h('div', { class: 'grow stack', style: 'gap:4px' },
      h('strong', null, 'Demo-Modus: ', pill(d.active ? 'eingeschaltet' : 'ausgeschaltet', d.active ? 'warn' : '')),
      h('span', { class: 'muted', text: d.active ? 'Eingeschaltet am ' + since + ' von ' + d.by + '. Alle arbeiten gerade mit erfundenen Beispieldaten.' : 'Sie arbeiten mit Ihren echten Daten.' }),
      d.summary ? h('span', { class: 'muted', text: 'In der Demo: ' + d.summary.apps + ' Applikationen, ' + d.summary.customers + ' Kunden mit ' + d.summary.contacts + ' Kontakten, '
        + d.summary.changes + ' Changes, ' + d.summary.incidents + ' Incidents, ' + d.summary.problems + ' Problems, ' + d.summary.releases + ' Releases.' }) : null),
      d.active ? h('button', { type: 'button', class: 'btn', text: 'Demo-Daten zurücksetzen', onclick: () => ask('reset') }) : null,
      h('button', { type: 'button', class: 'btn p', text: d.active ? 'Demo-Modus beenden' : 'Demo-Modus einschalten', onclick: () => ask(d.active ? 'stop' : 'start') })),
    confirmBox);
  const files = h('div', { class: 'card stack' },
    h('h2', { text: 'Was die Demo mitbringt: ' + d.files.length + ' Beispieldateien' }),
    h('p', { class: 'muted', text: 'Alle Dateien laufen durch dieselben Importe wie im Alltag (Applikationen, Kunden, Export aus dem Ticket-System). Es sind dieselben Dateien wie in tools/beispiele/ReleaseMaster-Testdaten.zip.' }),
    h('table', null, h('thead', null, h('tr', null, ...['Datei', 'Inhalt', 'Landet in'].map(t => h('th', { text: t })))),
      h('tbody', null, ...d.files.map((f, i) => h('tr', null, h('td', { text: (i + 1) + ' · ' + f.name }), h('td', { text: f.content }), h('td', { text: f.target }))))),
    d.active && !d.secondStand ? h('div', { class: 'row' }, h('span', { class: 'grow muted', text: 'Stand 2 des Change-Exports zeigt den Nachimport: neue Changes, Statuswechsel, fehlende Changes.' }),
      h('button', { type: 'button', class: 'btn', text: 'Nachimport vorführen', onclick: second })) : null,
    h('div', null, h('a', { href: '/api/demo/testdaten.zip', download: 'ReleaseMaster-Testdaten.zip', text: 'Beispieldateien herunterladen (ZIP)' }),
      h('span', { class: 'muted', text: ' · zum Ausprobieren der Importe von Hand' })));
  const prepared = h('div', { class: 'card stack' }, h('h2', { text: 'Dazu fertig vorbereitet' }),
    h('ul', null, ...['Drei Releases: eines versiegelt mit PDF, eines in Prüfung (mit Lücken und «speziell testen»), ein Entwurf',
      'Je Release Applikationen, Changes, Incidents und Problems aus den Beispieldaten, Empfänger aus der Kundenkartei',
      '«Immer dabei»-Applikationen für zwei Kunden, bestätigte Kurznamen, ein Freeze-Fenster im Kalender',
      'Erfundene Personen als Autorin, Prüfer und Freigeber (' + d.people.map(p => p.display).join(', ') + '). Sie können sich nicht anmelden.',
      'Funktioniert im vollen und im einfachen Modus; die Arbeitsweise lässt sich in der Demo getrennt umschalten'].map(t => h('li', { text: t }))));
  const safe = h('div', { class: 'card stack' }, h('h2', { text: 'So bleiben Ihre echten Daten geschützt' }),
    h('ul', null, ...['Getrennt: Die Demo arbeitet mit einer eigenen Datenbank im Datenverzeichnis (Ordner demo). Aus der Demo wird die echte Datenbank weder gelesen noch geändert.',
      'Eigener Audit-Trail und eigene Siegel: Nichts aus der Demo verändert die echte Prüfwert-Kette, Siegel oder Kundenkartei.',
      'Der Betrieb im Hintergrund läuft auf den echten Daten weiter: Sicherungen, Abgleich mit dem Ticket-System, Vorankündigungen und Updates.',
      'Nach aussen still: keine E-Mails, keine Abfrage im Ticket-System, keine KI-Anfrage. Sicherung, Wiederherstellen und Updates sind in der Demo gesperrt.',
      'Deutlich markiert: oranges Band auf jeder Seite, Wasserzeichen «DEMO» in jedem PDF.',
      'Ein- und Ausschalten steht im Audit-Trail der echten Daten (wer, wann). Nur Administratoren dürfen schalten.'].map(t => h('li', { text: t }))));
  return h('div', { class: 'stack' }, h('div', { class: 'card stack' }, h('h2', { text: 'Release Master mit Beispieldaten ausprobieren' }),
    h('p', { text: 'Für Vorführungen, Schulung und Tests. Gilt für die ganze Installation: Solange der Demo-Modus eingeschaltet ist, sehen alle Benutzer die Beispieldaten.' })),
    status, files, h('div', { class: 'grid2' }, prepared, safe));
}

async function certSection() {
  const c = await api('/api/settings/certificates');
  return h('div', { class: 'card stack' }, h('h2', { text: 'Zertifikate' }),
    c.certificates.length ? h('table', null, h('thead', null, h('tr', null, ...['Verwendung', 'Ausgestellt für', 'Gültig bis', 'Status'].map(t => h('th', { text: t })))),
      h('tbody', null, ...c.certificates.map(x => h('tr', null, h('td', { text: x.use }), h('td', { text: x.subject }), h('td', { text: dateCh(x.notAfter) }),
        h('td', null, x.daysLeft < 0 ? pill('Nicht verfügbar', 'bad') : x.daysLeft <= 30 ? pill('Läuft in ' + x.daysLeft + ' Tagen ab', 'bad') : x.daysLeft <= 120 ? pill('Läuft in ' + x.daysLeft + ' Tagen ab', 'warn') : pill('Gültig', 'ok'))))))
      : h('p', { text: c.note }),
    h('p', { class: 'muted', text: 'Das HTTPS-Zertifikat wählt das Setup aus dem Windows-Zertifikatsspeicher oder als .pfx-Datei. Zum Ersetzen das Setup erneut ausführen. Das Signaturzertifikat des Installers gehört zum Bauprozess, nicht hierher.' }));
}

/** Offene Anträge «Passwort vergessen». Der Einmal-Code erscheint nur einmal, direkt hier, und wird mündlich weitergegeben. */
async function resetRequestsCard() {
  const list = await api('/api/password-resets');
  const card = h('div', { class: 'card stack' });
  const time = iso => iso ? new Date(iso).toLocaleTimeString('de-CH', { hour: '2-digit', minute: '2-digit' }) : '';
  const day = iso => iso ? new Date(iso).toLocaleString('de-CH', { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' }) : '';
  const act = (url, msg) => async () => { try { await api(url, 'POST'); toast(msg); settingsPage(); } catch (e) { fail(e); } };
  const showCode = (r, res) => card.replaceChildren(h('h2', { text: 'Einmal-Code für ' + r.display + ' (' + r.login + ')' }),
    h('div', { class: 'code-big', text: res.code, 'aria-label': 'Einmal-Code ' + res.code.split('').join(' ') }),
    note(res.pending ? 'Der Code gilt erst, wenn eine zweite administrierende Person ihn hier bestätigt hat. Ab dann ' + res.minutes + ' Minuten, einmal.'
      : 'Gilt ' + res.minutes + ' Minuten und nur einmal. Er wird nur jetzt angezeigt.', res.pending ? 'warn' : 'info'),
    h('p', { text: 'Bitte nur mündlich weitergeben (Telefon, persönlich), nie per Mail oder Chat. Die Person gibt ihn auf der Anmeldeseite unter «Ich habe einen Code» ein und setzt selbst ein neues Passwort.' }),
    h('div', null, h('button', { type: 'button', class: 'btn', text: 'Fertig', onclick: () => settingsPage() })));
  const rows = list.map(r => {
    const mine = (r.codeBy || '').toLowerCase() === me.login.toLowerCase();
    const status = r.state === 'offen' ? pill('Wartet auf Identitätsprüfung', 'warn')
      : r.state === 'bestaetigen' ? pill('Code erstellt von ' + r.codeBy + ', wartet auf zweite Person', 'warn')
      : pill(r.kind === 'mail' ? 'Link per Mail, gültig bis ' + time(r.expiresAt) : 'Code aktiv bis ' + time(r.expiresAt), 'ok');
    const buttons = [
      r.state === 'offen' && r.login.toLowerCase() !== me.login.toLowerCase() ? h('button', { type: 'button', class: 'btn s p', text: 'Identität geprüft, Code erstellen', onclick: async () => {
        try { showCode(r, await api('/api/password-resets/' + r.id + '/code', 'POST')); } catch (e) { fail(e); } } }) : null,
      r.state === 'bestaetigen' && !mine && r.login.toLowerCase() !== me.login.toLowerCase() ? h('button', { type: 'button', class: 'btn s p', text: 'Bestätigen', onclick: act('/api/password-resets/' + r.id + '/confirm', 'Bestätigt. Der Code gilt jetzt 30 Minuten.') }) : null,
      h('button', { type: 'button', class: 'btn s', text: r.state === 'offen' ? 'Ablehnen' : 'Zurückziehen', onclick: act('/api/password-resets/' + r.id + '/reject', 'Antrag geschlossen.') })];
    return h('tr', null, h('td', null, h('strong', { text: r.display }), h('div', { class: 'muted', text: r.login + (r.privileged ? ' · Administrator oder Freigeber' : '') })),
      h('td', null, day(r.createdAt), h('div', { class: 'muted', text: r.origin ? 'von ' + r.origin : '' })), h('td', null, status), h('td', null, h('div', { class: 'row' }, ...buttons)));
  });
  card.replaceChildren(h('h2', { text: 'Passwort vergessen' + (list.length ? ' (' + list.length + ' offen)' : '') }),
    list.length ? h('div', { class: 'scroll' }, h('table', null, h('thead', null, h('tr', null, ...['Person', 'Antrag', 'Stand', ''].map(t => h('th', { text: t })))), h('tbody', null, ...rows)))
      : h('p', { class: 'muted', text: 'Keine offenen Anträge. Wer das Passwort vergessen hat, stellt auf der Anmeldeseite einen Antrag; er erscheint dann hier.' }),
    h('p', { class: 'muted', text: 'Vor dem Code immer prüfen, ob es wirklich die Person ist: Rückruf auf die bekannte Nummer oder persönlich. Bei Administratoren und Freigebern gilt der Code erst nach dem OK einer zweiten administrierenden Person.' }));
  return card;
}

async function usersSection() {
  const users = await api('/api/users');
  const roleBoxes = (selected, prefix) => h('div', { class: 'row checks' }, ...ROLES.map(r => h('label', null, h('input', { type: 'checkbox', value: r, checked: selected.includes(r), 'data-g': prefix }), r)));
  const pickRoles = (root) => [...root.querySelectorAll('input[type=checkbox]:checked')].map(i => i.value);
  const rows = users.map(u => {
    const boxes = roleBoxes(u.roles.concat(u.pendingRoles), 'u' + u.id);
    // Mitgeschickt wird der angezeigte Antrag: Hat er sich inzwischen geändert, lehnt der Server ab.
    const confirmUser = async () => { try { await api('/api/users/' + u.id + '/confirm', 'POST', { roles: u.pendingRoles, change: u.pendingChange }); toast('Bestätigt.'); settingsPage(); } catch (e) { fail(e); } };
    const active = h('input', { type: 'checkbox', checked: u.active });
    const mail = h('input', { type: 'email', value: u.email || '', placeholder: 'Mailadresse (freiwillig)', 'aria-label': 'Mailadresse von ' + u.login, style: 'margin-top:6px;min-width:180px' });
    return h('tr', null, h('td', null, h('strong', { text: u.display }), h('div', { class: 'muted', text: u.login }), u.totp ? pill('Zwei-Faktor', 'ok') : null, mail),
      h('td', null, boxes, u.pendingRoles.length ? h('div', { class: 'row' }, pill('Wartet auf Bestätigung: ' + u.pendingRoles.join(', '), 'warn'),
        u.pendingBy.toLowerCase() === me.login.toLowerCase() ? h('span', { class: 'muted', text: 'von Ihnen beantragt' }) : h('button', { type: 'button', class: 'btn s', text: 'Bestätigen', onclick: confirmUser })) : null,
        u.pendingChange ? h('div', { class: 'row' }, pill('Wartet auf Bestätigung: ' + u.pendingChange, 'warn'),
          u.pendingChangeBy.toLowerCase() === me.login.toLowerCase() ? h('span', { class: 'muted', text: 'von Ihnen beantragt' })
            : (u.pendingChange === 'Passwort zurücksetzen' || u.pendingChange === 'Zwei-Faktor zurücksetzen') && u.login.toLowerCase() === me.login.toLowerCase() ? h('span', { class: 'muted', text: 'bestätigt eine andere administrierende Person' })
            : h('button', { type: 'button', class: 'btn s', text: 'Bestätigen', onclick: confirmUser }),
          h('button', { type: 'button', class: 'btn s', text: 'Verwerfen', onclick: async () => { try { await api('/api/users/' + u.id + '/reject', 'POST'); toast('Verworfen.'); settingsPage(); } catch (e) { fail(e); } } })) : null),
      h('td', null, h('label', { class: 'row' }, active, 'Aktiv')),
      h('td', null, h('div', { class: 'stack' }, h('button', { type: 'button', class: 'btn s', text: 'Speichern', onclick: async () => {
        try { const r = await api('/api/users/' + u.id, 'PUT', { roles: pickRoles(boxes), active: active.checked, email: mail.value }); const waits = r.pending.concat(r.pendingChange ? [r.pendingChange] : []);
          toast(waits.length ? 'Gespeichert. ' + waits.join(', ') + ' wird wirksam, wenn eine zweite administrierende Person bestätigt.' : 'Gespeichert.'); settingsPage(); } catch (e) { fail(e); } } }),
        me.mode === 'Local' ? h('button', { type: 'button', class: 'btn s', text: 'Passwort setzen', onclick: async () => { const pw = await uiAsk('Passwort setzen', 'Neues Passwort für ' + u.login, { type: 'password', min: 12, help: 'Mindestens 12 Zeichen.', ok: 'Passwort setzen' });
          if (pw) try { const r = await api('/api/users/' + u.id + '/password', 'POST', { new: pw });
            toast(r && r.pending ? 'Beantragt. Das neue Passwort gilt, wenn eine zweite administrierende Person bestätigt.' : 'Passwort gesetzt. Alle Sitzungen dieser Person sind beendet.'); settingsPage(); } catch (e) { fail(e); } } }) : null,
        me.mode === 'Local' && u.totp && u.login.toLowerCase() !== me.login.toLowerCase() ? h('button', { type: 'button', class: 'btn s', text: 'Zwei-Faktor zurücksetzen …', onclick: async () => {
          if (!await uiConfirm('Zwei-Faktor zurücksetzen', u.display + ' meldet sich danach nur noch mit dem Passwort an und kann die Zwei-Faktor-Anmeldung unter «Mein Konto» neu einrichten.\n\nNur tun, wenn Sie sicher sind, dass es wirklich diese Person ist (zum Beispiel mit einem Rückruf).', { ok: 'Zurücksetzen', danger: true })) return;
          try { const r = await api('/api/users/' + u.id + '/totp-reset', 'POST');
            toast(r && r.pending ? 'Beantragt. Gilt, wenn eine zweite administrierende Person bestätigt.' : 'Zurückgesetzt. Alle Sitzungen dieser Person sind beendet.'); settingsPage(); } catch (e) { fail(e); } } }) : null)));
  });
  const login = h('input', { required: true }), display = h('input'), pw = h('input', { type: 'password', autocomplete: 'new-password' });
  const email = h('input', { type: 'email', autocomplete: 'off' });
  const newRoles = roleBoxes(['Leser'], 'neu');
  return h('div', { class: 'stack' },
    me.mode === 'Local' ? await resetRequestsCard() : null,
    h('div', { class: 'card stack' }, h('h2', { text: 'Benutzer' }),
      h('div', { class: 'scroll' }, h('table', null, h('thead', null, h('tr', null, ...['Name', 'Rollen', 'Status', ''].map(t => h('th', { text: t })))), h('tbody', null, ...rows))),
      h('p', { class: 'muted', text: 'Freigeber und Administrator werden erst wirksam, wenn eine zweite administrierende Person bestätigt. Dasselbe gilt, wenn eine andere administrierende Person gesperrt wird, die Rolle verliert oder ein neues Passwort bekommt. Wer an einem Release mitgeschrieben hat, kann es nicht freigeben, auch nicht als Administrator.' })),
    h('form', { class: 'card stack', onsubmit: async ev => { ev.preventDefault();
      try { await api('/api/users', 'POST', { login: login.value, display: display.value, password: pw.value, roles: pickRoles(newRoles), email: email.value }); toast('Benutzer angelegt.'); settingsPage(); } catch (e) { fail(e); } } },
      h('h2', { text: 'Benutzer hinzufügen' }), h('div', { class: 'grid2' }, field('Benutzername', login), field('Name', display),
        me.mode === 'Local' ? field('Startpasswort (mindestens 12 Zeichen; die Person wählt bei der ersten Anmeldung ein eigenes)', pw) : null, field('Mailadresse (freiwillig)', email)), newRoles,
      me.mode !== 'Local' ? h('p', { class: 'muted', text: 'Bei Windows- oder SSO-Anmeldung entspricht der Benutzername dem Konto. Wer sich zum ersten Mal anmeldet, wird automatisch als Leser angelegt.' }) : null,
      h('div', null, h('button', { class: 'btn p', text: 'Anlegen' }))),
    h('div', { class: 'card' }, h('h2', { text: 'Was jede Rolle darf' }), h('div', { class: 'scroll' }, h('table', null,
      h('thead', null, h('tr', null, h('th', { text: 'Recht' }), ...ROLES.map(r => h('th', { text: r })))),
      h('tbody', null, ...[['Releases und Einträge ansehen, kommentieren', 1, 1, 1, 1, 1], ['Releases und Einträge erfassen und ändern', 0, 1, 0, 0, 0],
        ['Einträge auf dem Board freigeben', 0, 0, 1, 1, 0], ['Release freigeben und versiegeln', 0, 0, 0, 1, 0], ['Einstellungen und Benutzer verwalten', 0, 0, 0, 0, 1]]
        .map(([t, ...v]) => h('tr', null, h('td', { text: t }), ...v.map(x => h('td', { text: x ? 'Ja' : 'Nein' })))))))));
}
