// Erzeugt die Bilder für das README aus der laufenden Anwendung. Legt dafür Beispieldaten an:
// Ersteinrichtung, Benutzer mit verschiedenen Rollen, Releases, Einträge, Kommentare und eine Freigabe.
// Erwartet eine frische Installation auf http://127.0.0.1:5080 (ohne Benutzer).
const { chromium } = require('playwright');
const BASE = process.env.RM_URL || 'http://127.0.0.1:5080';
const OUT = process.env.RM_SHOTS || 'docs/screenshots';
const PW = 'beispiel-passwort-1234';
// Fester «Jetzt»-Zeitpunkt für App (Screenshots__Now, nur Entwicklungsumgebung) und Browser: Die Beispieldaten
// (Einführung 12.12.2026, Freeze ab 21.12.2026 …) passen so immer, und die Bilder ändern sich nicht von Tag zu Tag.
const NOW = process.env.Screenshots__Now || '2026-12-10T07:00:00Z';

(async () => {
  const browser = await chromium.launch();
  const errors = [];
  const ctx = async () => {
    const c = await browser.newContext({ viewport: { width: 1360, height: 900 }, deviceScaleFactor: 1, locale: 'de-CH' });
    c.on('page', p => p.on('pageerror', e => errors.push(e.message)));
    await c.clock.setFixedTime(new Date(NOW));
    return c;
  };
  const call = async (page, method, url, data) => {
    const r = await page.request.fetch(BASE + url, { method, data, headers: { 'Content-Type': 'application/json' } });
    if (!r.ok()) throw new Error(`${method} ${url}: ${r.status()} ${await r.text()}`);
    const t = await r.text();
    return t ? JSON.parse(t) : null;
  };
  const shot = async (page, name, sel) => {
    await page.waitForTimeout(400);
    if (sel) await page.locator(sel).first().screenshot({ path: `${OUT}/${name}.png` });
    else await page.screenshot({ path: `${OUT}/${name}.png`, fullPage: true });
  };

  // Ersteinrichtung über die Oberfläche.
  const adminCtx = await ctx();
  const admin = await adminCtx.newPage();
  admin.on('pageerror', e => errors.push(e.message));
  await admin.goto(BASE);
  await admin.getByLabel('Benutzername').fill('rmeier');
  await admin.getByLabel('Name', { exact: true }).fill('R. Meier');
  await admin.getByLabel('Passwort (mindestens 12 Zeichen)').fill(PW);
  await shot(admin, 'ersteinrichtung', 'form');
  await admin.getByRole('button', { name: 'Einrichten und anmelden' }).click();
  await admin.getByRole('heading', { name: 'So funktioniert Release Master' }).waitFor();
  await shot(admin, 'anleitung');

  // Weitere Benutzer. S. Brunner wird als zweite administrierende Person sofort wirksam (es gibt noch keine,
  // die bestätigen könnte); danach braucht jede neue Freigeber- oder Administratorrolle eine Bestätigung.
  const ids = {}, changed = new Set();
  const mk = async (login, display, roles) => { ids[login] = (await call(admin, 'POST', '/api/users', { login, display, roles, password: PW })).id; };
  const loginAs = async (login) => { const c = await ctx(); const p = await c.newPage(); p.on('pageerror', e => errors.push(e.message));
    // Konten aus mk() tragen ein Startpasswort von admin: Bei der ersten Anmeldung wählt die Person ein eigenes (new).
    const own = PW + '-eigen', first = login in ids && !changed.has(login);
    await call(p, 'POST', '/api/auth/login', first ? { login, password: PW, new: own } : { login, password: changed.has(login) ? own : PW });
    if (first) changed.add(login);
    return p; };
  await mk('sbrunner', 'S. Brunner', ['Prüfer', 'Administrator']);
  const brunner = await loginAs('sbrunner');
  for (const [login, display, roles] of [['lfrei', 'L. Frei', ['Freigeber']], ['mkeller', 'M. Keller', ['Autor']], ['bank-it', 'IT-Betrieb Musterbank', ['Leser']], ['phuber', 'P. Huber', ['Autor', 'Freigeber']]])
    await mk(login, display, roles);
  // Bestätigt wird der angezeigte Antrag (wie in der Oberfläche).
  const shown = (await call(brunner, 'GET', '/api/users')).find(u => u.id === ids.lfrei);
  await call(brunner, 'POST', `/api/users/${ids.lfrei}/confirm`, { roles: shown.pendingRoles, change: shown.pendingChange });
  const frei = await loginAs('lfrei');
  const keller = await loginAs('mkeller');

  // Releases und Einträge.
  const rel = async (name, customer, planned) => (await call(admin, 'POST', '/api/releases', { name, customer, planned })).id;
  const add = async (who, rid, e) => (await call(who, 'POST', `/api/releases/${rid}/entries`, e)).id;
  const move = async (who, id, status) => call(who, 'POST', `/api/entries/${id}/move`, { status, rev: (await call(who, 'GET', `/api/entries/${id}`)).rev });
  const full = { owner: 'S. Brunner', testEvidence: 'Testprotokoll Integration 05.12.2026', rollback: 'Getestet' };

  const old = await rel('Kernbankenplattform 2026.11', 'Musterbank AG', '2026-11-14');
  const o1 = await add(admin, old, { category: 'Sicherheit', title: 'TLS 1.3 für alle Schnittstellen', description: 'TLS 1.0 und 1.1 werden abgeschaltet.', reference: 'CHG-10490', impactLevel: 'Mittel', downtime: 'Keine', textBusiness: 'Veraltete Verbindungen werden nicht mehr angenommen.', textMgmt: 'Sicherheitsstandard auf aktuellem Stand.', ...full });
  const o2 = await add(admin, old, { category: 'Neu', title: 'Neues Layout Kontoübersicht', description: 'Die Kontoübersicht erhält ein neues Layout.', reference: 'CHG-10477', impactLevel: 'Gering', downtime: 'Keine', textBusiness: 'Die Kontoübersicht ist übersichtlicher.', ...full });
  for (const id of [o1, o2]) { await move(admin, id, 'In Prüfung'); await move(brunner, id, 'Freigegeben'); }
  // R. Meier hat mitgeschrieben, deshalb gibt L. Frei frei.
  await call(frei, 'POST', `/api/releases/${old}/approve`);

  const cur = await rel('Kernbankenplattform 2026.12', 'Musterbank AG', '2026-12-12');
  const e1 = await add(admin, cur, { category: 'Neu', title: 'Instant-Payments: neue Limitenprüfung', description: 'Zahlungen über der Tageslimite werden vor der Ausführung zur Zweitfreigabe vorgelegt.',
    textBusiness: 'Grössere Sofortzahlungen brauchen künftig eine zweite Freigabe im E-Banking.', textTech: 'Regel-Service limit-check 2.4, Konfiguration LIMIT_DAILY je Mandant',
    impact: 'E-Banking, Zahlungsverkehr', reference: 'CHG-10482', impactLevel: 'Hoch', downtime: 'Keine', ...full });
  const e2 = await add(admin, cur, { category: 'Sicherheit', title: 'TLS 1.3 für alle Schnittstellen', description: 'TLS 1.0 und 1.1 werden abgeschaltet. Umsysteme müssen mindestens TLS 1.2 unterstützen.',
    textBusiness: 'Ältere Verbindungen werden nicht mehr akzeptiert.', textTech: 'Gateway-Profil tls-modern', impact: 'Alle API-Anbindungen', reference: 'CHG-10490',
    impactLevel: 'Hoch', downtime: 'Unter 30 Minuten', owner: 'S. Brunner', rollback: 'Beschrieben, nicht getestet' });
  const e3 = await add(keller, cur, { category: 'Breaking Change', title: 'Export-Schnittstelle v1 wird abgelöst', description: 'Die CSV-Schnittstelle v1 steht nach diesem Release nicht mehr zur Verfügung. Bitte auf v2 umstellen.',
    reference: 'CHG-10503', impactLevel: 'Hoch', downtime: 'Keine', rollback: 'Nicht möglich' });
  const e4 = await add(keller, cur, { category: 'Fehlerbehebung', title: 'Kontoauszug: Valuta bei Sammelbuchungen', description: 'Die Valuta wird bei Sammelbuchungen wieder korrekt pro Einzelposition ausgewiesen.',
    reference: 'CHG-10497', impactLevel: 'Gering', downtime: 'Keine', ...full, owner: 'M. Keller' });
  await move(admin, e1, 'In Prüfung'); await move(admin, e2, 'In Prüfung'); await move(keller, e4, 'In Prüfung'); await move(brunner, e4, 'Freigegeben');
  await call(brunner, 'POST', `/api/entries/${e2}/comments`, { text: 'Zwei Umsysteme der Bank laufen noch mit TLS 1.1. @rmeier bitte im Kundentext erwähnen.' });
  await call(admin, 'POST', `/api/entries/${e2}/comments`, { text: 'Ergänzt. Die Bank hat die Umstellung bis 10.12. bestätigt.' });
  await call(frei, 'POST', `/api/entries/${e2}/comments`, { text: 'Für das Change Advisory Board bitte noch das Testprotokoll anhängen.' });
  const other = await rel('Zahlungsverkehr Gateway 4.1', 'Beispiel Privatbank AG', '2026-12-10');
  await add(admin, other, { category: 'Neu', title: 'ISO 20022 für Rückmeldungen', reference: 'CHG-10520', impactLevel: 'Mittel', downtime: 'Keine', rollback: 'Getestet' });
  // Brunner und Keller sind auf dem Board aktiv.
  await call(brunner, 'GET', '/api/presence?where=Board'); await call(keller, 'GET', '/api/presence?where=Board');
  await call(keller, "POST", `/api/entries/${e3}/lock`);

  // Bilder.
  await admin.goto(BASE + '/#/'); await admin.locator('tbody tr').first().waitFor(); await shot(admin, 'uebersicht');
  await admin.goto(BASE + `/#/board/${cur}`); await admin.locator('.kcard').first().waitFor(); await shot(admin, 'board');
  await admin.goto(BASE + `/#/eintrag/${e2}`); await admin.locator('.comment').first().waitFor(); await shot(admin, 'eintrag');
  await admin.goto(BASE + `/#/pruefung/${cur}`); await admin.locator('tbody tr').first().waitFor(); await shot(admin, 'vollstaendigkeit');
  await admin.goto(BASE + `/#/diff/${cur}`); await admin.locator('select').first().selectOption('previous'); await admin.locator('article').first().waitFor(); await shot(admin, 'diff');
  await admin.goto(BASE + `/#/zielgruppen/${cur}`); await admin.locator('.item').first().waitFor();
  await admin.getByRole('tab', { name: 'Management' }).click(); await shot(admin, 'zielgruppen');
  await admin.goto(BASE + `/#/notes/${cur}`); await admin.locator('.nhero').waitFor(); await shot(admin, 'release-notes');
  await admin.goto(BASE + '/#/zeitleiste'); await admin.locator('.timeline li').first().waitFor(); await shot(admin, 'zeitleiste');
  await admin.goto(BASE + '/#/archiv'); await admin.getByRole('button', { name: 'Prüfen' }).first().click(); await admin.getByText('Unverändert, geprüft').waitFor(); await shot(admin, 'archiv');
  await admin.goto(BASE + '/#/import');
  await admin.locator('select').first().selectOption(String(cur));
  await admin.locator('input[type=file]').setInputFiles({ name: 'Changeliste_Q4.csv', mimeType: 'text/csv', buffer: Buffer.from(
    'Ticket;Titel;Kategorie;Beschreibung\nCHG-10530;Neue Suche im Kontoauszug;Neu;Suche nach Betrag und Gegenpartei\nCHG-10531;Fehler beim Login behoben;;Abbruch bei langsamer Verbindung\n;Tabelle Seite 7;;\n') });
  await admin.locator('.preview').first().waitFor(); await shot(admin, 'import');
  await admin.goto(BASE + '/#/einstellungen'); await admin.getByRole('button', { name: 'Benutzer und Rollen' }).click(); await admin.locator('tbody tr').first().waitFor(); await shot(admin, 'benutzer');
  await admin.getByRole('button', { name: 'Anmeldung' }).click(); await admin.locator('.choice').first().waitFor(); await shot(admin, 'einstellungen');
  await admin.getByRole('button', { name: 'Freigabe', exact: true }).click(); await admin.getByText('Darf ein Mitautor freigeben?').waitFor(); await shot(admin, 'freigaberegel');
  await admin.getByRole('button', { name: 'Ticket-System' }).click(); await admin.getByRole('tab', { name: /Direkte Anbindung/ }).click();
  await admin.getByLabel('Adresse von Ivanti Service Manager (Heat)').fill('musterbank.ivanticloud.com');
  await admin.getByRole('button', { name: 'Weiter' }).click(); await admin.getByText(/Das muss der Admin von/).waitFor(); await shot(admin, 'heat');

  // Sicherung: automatische Sicherung in einen Ordner, ein Lauf, dann die Vorschau einer Wiederherstellung.
  const folder = require('fs').mkdtempSync(require('path').join(require('os').tmpdir(), 'rm-sicherung-'));
  await call(admin, 'PUT', '/api/backup/settings', { enabled: true, folder, time: '02:00', keep: 30, encrypt: true, password: PW });
  await call(admin, 'POST', '/api/backup/run');
  await admin.getByRole('button', { name: 'Datenbank und Sicherung' }).click();
  await admin.getByRole('tab', { name: 'Automatisch' }).click(); await admin.locator('tbody tr').first().waitFor(); await shot(admin, 'sicherung');
  const file = await (await admin.request.fetch(BASE + '/api/backup/download', { method: 'POST', data: { password: PW }, headers: { 'Content-Type': 'application/json' } })).body();
  await admin.getByRole('tab', { name: 'Wiederherstellen' }).click();
  await admin.locator('input[type=file]').setInputFiles({ name: 'ReleaseMaster_2026-12-08_0200.rmbackup', mimeType: 'application/octet-stream', buffer: file });
  await admin.getByLabel('Passwort der Sicherung', { exact: false }).fill(PW);
  await admin.getByRole('button', { name: 'Datei prüfen' }).click(); await admin.locator('.fact').first().waitFor(); await shot(admin, 'wiederherstellen');

  // Neues Design: Cockpit, Board mit Panel, Kalender, Verteilen, Empfang, Prüfer-Modus, Befehlspalette.
  await call(admin, 'POST', '/api/freezes', { name: 'Jahresabschluss', start: '2026-12-21', end: '2027-01-04' });
  await call(admin, 'POST', '/api/events', { date: '2026-12-15', title: 'Change Advisory Board' });
  const rcp = [['IT-Betrieb Musterbank', 'it-betrieb@musterbank.example', 'it'], ['A. Steiner, Zahlungsverkehr', 'a.steiner@musterbank.example', 'fach'],
    ['C. Rossi, Geschäftsleitung', 'c.rossi@musterbank.example', 'mgmt'], ['Servicedesk', 'servicedesk@musterbank.example', 'fach']];
  for (const [name, email, audience] of rcp) await call(admin, 'POST', `/api/releases/${old}/recipients`, { name, email, audience });
  const sent = await call(admin, 'POST', `/api/releases/${old}/send`);
  const pub = async (url, method, data) => { const r = await admin.request.fetch(BASE + url, { method, data, headers: { 'Content-Type': 'application/json', 'X-Access-Token': sent.links[0].url.split('#')[1] } }); return r; };
  await pub('/api/public/recipient/ack', 'POST');
  const recvCtx = await ctx(); const recv = await recvCtx.newPage(); recv.on('pageerror', e => errors.push(e.message));
  await recv.goto(sent.links[1].url.replace(/^https?:\/\/[^/]+/, BASE)); await recv.locator('.pubcard').first().waitFor(); await shot(recv, 'empfang');

  // Applikationsliste: Excel über die Oberfläche, Word über die Schnittstelle, dann mit dem aktuellen Release verknüpfen.
  const sample = (f) => require('path').join(__dirname, 'beispiele', f);
  await call(admin, 'POST', '/api/apps', { name: 'Kernbanken-System', customer: 'Musterbank AG', version: '2026.09', owner: 'R. Meier', criticality: 'sehr hoch', vendor: 'intern', operatingHours: '24/7', dataClass: 'streng vertraulich' });
  await call(admin, 'POST', '/api/apps', { name: 'E-Banking Portal', customer: 'Musterbank AG', version: '8.2', owner: 'T. Frei', criticality: 'hoch', vendor: 'Partner X', operatingHours: '24/7', dataClass: 'vertraulich' });
  await admin.goto(BASE + '/#/applikationen/import');
  await admin.setInputFiles('input[type=file]', sample('Applikationsliste_2026.xlsx'));
  await admin.getByText('Was soll mit jedem Blatt geschehen?').waitFor();
  await admin.getByLabel('Ziel für Blatt «Legende»').selectOption('skip'); await shot(admin, 'app-import-datei');
  await admin.getByRole('button', { name: 'Weiter zur Zuordnung' }).click(); await admin.locator('.valrow').first().waitFor();
  await admin.getByLabel('Feld für Bemerkung intern').selectOption('Nicht übernehmen'); await shot(admin, 'app-import-spalten');
  await admin.getByRole('tab', { name: /Server/ }).click(); await admin.getByLabel('Schlüsselspalte').waitFor(); await shot(admin, 'import-liste');
  await admin.getByRole('button', { name: 'Vorschau anzeigen' }).click(); await admin.getByRole('button', { name: /Alles speichern/ }).waitFor(); await shot(admin, 'app-import-vorschau');
  await admin.getByRole('button', { name: /Alles speichern/ }).click(); await admin.getByText('Import gespeichert').waitFor();
  // Word über die Oberfläche: Tabelle mit Applikationen, Unterzeichnung als Formular.
  await admin.getByRole('button', { name: 'Weitere Datei importieren' }).click();
  await admin.setInputFiles('input[type=file]', sample('Systemuebersicht_KSN.docx'));
  await admin.getByText('Was soll mit jeder Tabelle geschehen?').waitFor(); await shot(admin, 'import-word');
  await admin.getByRole('button', { name: 'Weiter zur Zuordnung' }).click();
  for (const tab of await admin.getByRole('tab').all()) {
    await tab.click(); await admin.waitForTimeout(300);
    const cust = admin.getByLabel('Kunde für Zeilen ohne Kunden-Spalte');
    if (await cust.count()) await cust.fill('Kantonsspital Nord');
  }
  await admin.getByRole('button', { name: 'Vorschau anzeigen' }).click(); await admin.getByRole('button', { name: /Alles speichern/ }).click();
  await admin.getByText('Import gespeichert').waitFor();
  await admin.goto(BASE + '/#/listen'); await admin.locator('tbody tr').first().waitFor(); await shot(admin, 'listen');
  const lists = await call(admin, 'GET', '/api/lists');
  await admin.goto(BASE + '/#/listen/' + lists.find(l => l.kind === 'Formular').id); await admin.locator('.facts dt').first().waitFor(); await shot(admin, 'formular');
  const apps = await call(admin, 'GET', '/api/apps');
  const appId = (n) => apps.find(a => a.name === n).id;
  await call(admin, 'PUT', `/api/releases/${cur}/apps`, { appIds: [appId('Kernbanken-System'), appId('Zahlungsverkehr SIC/euroSIC'), appId('Instant Payments Gateway')] });
  await call(admin, 'PUT', `/api/releases/${old}/apps`, { appIds: [appId('Kernbanken-System')] });
  await admin.goto(BASE + `/#/applikationen/${appId('Kernbanken-System')}`); await admin.locator('.panel .relline').first().waitFor(); await shot(admin, 'applikationen');

  await admin.goto(BASE + `/#/release/${cur}`); await admin.locator('.frows li').first().waitFor(); await shot(admin, 'cockpit');
  await admin.goto(BASE + `/#/board/${cur}/${e2}`); await admin.locator('.panel').first().waitFor(); await shot(admin, 'board-panel');
  await admin.goto(BASE + '/#/kalender/2026-12'); await admin.locator('.cal .day').first().waitFor(); await shot(admin, 'kalender');
  await admin.goto(BASE + `/#/verteilen/${old}`); await admin.locator('tbody tr').first().waitFor(); await shot(admin, 'verteilen');
  await admin.goto(BASE + `/#/pruefer/${old}`); await admin.getByRole('button', { name: 'Siegel und Kette prüfen' }).click(); await admin.locator('.msg').first().waitFor(); await shot(admin, 'pruefer');
  await admin.goto(BASE + `/#/release/${cur}`); await admin.locator('.goline li').first().waitFor();
  await admin.keyboard.press('Control+k'); await admin.locator('.pal input').fill('tls'); await admin.waitForTimeout(500); await admin.screenshot({ path: `${OUT}/befehlspalette.png` });

  // Einfacher Modus: R. Meier beantragt, S. Brunner bestätigt (zweite administrierende Person). Danach zurück auf den vollen Ablauf.
  await call(admin, 'PUT', '/api/settings/workflow', { value: 'Einfach' });
  await call(brunner, 'POST', '/api/settings/workflow/confirm', { value: 'Einfach' });
  await admin.goto(BASE + '/#/'); await admin.reload(); await admin.getByRole('heading', { name: /Guten Tag/ }).waitFor(); await admin.waitForTimeout(300);
  const simpleRel = await rel('E-Banking 4.2', 'Regionalbank Seeland', '2026-12-19');
  for (const [title, description] of [['Zahlungen per QR-Rechnung scannen', 'QR-Rechnungen lassen sich direkt in der App scannen. Betrag und Empfänger werden übernommen.'],
    ['Schnellere Anmeldung mit Passkey', 'Die Anmeldung dauert noch rund eine Sekunde.'], ['Kontoauszug als PDF', 'Umlaute im Kontoauszug werden wieder richtig dargestellt.']])
    await add(admin, simpleRel, { category: 'Neu', title, description });
  await admin.goto(BASE + `/#/release/${simpleRel}`); await admin.getByRole('button', { name: 'Als PDF veröffentlichen' }).waitFor(); await shot(admin, 'einfach-release');
  await admin.goto(BASE + '/#/einstellungen'); await admin.getByRole('button', { name: 'Arbeitsweise' }).click(); await admin.getByRole('heading', { name: 'Wie arbeitet ihr mit Release Master?' }).waitFor();
  await admin.getByText('Voller Ablauf', { exact: true }).click(); await shot(admin, 'arbeitsweise');
  await call(admin, 'PUT', '/api/settings/workflow', { value: 'Voll' });
  await admin.goto(BASE + '/#/'); await admin.reload(); await admin.getByRole('heading', { name: /Guten Tag/ }).waitFor(); await admin.waitForTimeout(300);

  // Updates: Der Bilder-Lauf hat kein Setup (Linux). Damit das Bild zeigt, was ein Server unter Windows sieht,
  // kommt der Status hier als Beispiel; die Oberfläche selbst ist die echte.
  await admin.route('**/api/update/status', route => route.fulfill({ contentType: 'application/json', body: JSON.stringify({
    installed: '0.1.142', os: 'windows', arch: 'x64', supported: true, keysConfigured: true, available: true,
    message: 'Version 0.2.0 ist verfügbar.', checkedUtc: '2026-12-08T05:00:00Z', pending: null,
    latest: { version: '0.2.0', name: 'Version 0.2.0', notes: '- Update-Knopf: neue Versionen direkt aus der App installieren\n- Sicherung und Wiederherstellung, auch automatisch jede Nacht\n- Vier-Augen-Regel einstellbar',
      url: 'https://github.com/guykru/Release-Master/releases', publishedUtc: '2026-12-08T09:00:00Z', assetName: 'ReleaseMaster-0.2.0.msi', size: 84000000 },
    runs: [{ ts: '2026-12-01T02:00:00Z', from: '0.1.131', to: '0.1.142', user: 'System (automatisches Update)', ok: true, message: '0.1.131 → 0.1.142' },
      { ts: '2026-11-24T16:12:00Z', from: '0.1.120', to: '0.1.131', user: 'rmeier', ok: true, message: '0.1.120 → 0.1.131' }],
    settings: { check: true, autoInstall: false, time: '03:00', repository: 'guykru/Release-Master', proxy: '' } }) }));
  await admin.goto(BASE + '/#/einstellungen'); await admin.getByRole('button', { name: 'Updates' }).click(); await admin.getByRole('button', { name: 'Jetzt aktualisieren' }).waitFor(); await shot(admin, 'updates');
  await admin.unroute('**/api/update/status');

  await browser.close();
  if (errors.length) { console.error('Fehler im Browser:\n' + errors.join('\n')); process.exit(1); }
  console.log('Bilder geschrieben nach ' + OUT);
})().catch((e) => { console.error(e); process.exit(1); });
