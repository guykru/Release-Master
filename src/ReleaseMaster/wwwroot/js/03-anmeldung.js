// Release Master, Oberfläche: Anmeldung, Ersteinrichtung, Passwort.
// Teil von index.html; alle Dateien teilen sich den globalen Bereich und laden in der Reihenfolge der Nummern.
'use strict';

// ---------- Anmeldung ----------
// Geführte Ersteinrichtung im Servermodus (Mockup 39): Code, Adresse, Anmeldeart, Datenbank, erster Administrator.
// Was in Umgebung oder config.json steht, zeigt der Server als festgelegt; das lässt sich hier nicht ändern.
function setupWizard() {
  const NAMES = ['Code', 'Adresse', 'Anmeldung', 'Datenbank', 'Administrator'];
  const MODES = [
    ['Local', 'Eigene Benutzer', 'Benutzername und Passwort, in Release Master verwaltet. Läuft überall, braucht kein AD.'],
    ['Oidc', 'Firmenkonto (OpenID Connect)', 'Anmeldung über Entra ID, Keycloak oder einen anderen Anbieter.'],
    ['Windows', 'Windows (Kerberos)', 'Nur mit Keytab und Dienstkonto im AD. Im Container ohne AD-Gruppen.'],
  ];
  let step = 1, ctx = null, mode = 'Local';
  const err = h('div');
  const code = h('input', { name: 'code', autocomplete: 'off', spellcheck: 'false' });
  const baseUrl = h('input', { type: 'url', autocomplete: 'off' });
  const authority = h('input', { autocomplete: 'off', placeholder: 'https://login.microsoftonline.com/<Mandant>/v2.0' });
  const clientId = h('input', { autocomplete: 'off' });
  const login = h('input', { autocomplete: 'username' });
  const display = h('input', { autocomplete: 'name' });
  const pw = h('input', { type: 'password', autocomplete: 'new-password', minlength: '12' });
  const fixedHint = (on) => on ? h('p', { class: 'muted', text: 'Vorgabe aus der Umgebung des Containers bzw. aus config.json.' }) : null;

  const body = () => {
    if (step === 1) return [
      h('h2', { text: '1 · Code eingeben' }),
      h('p', { class: 'sub', text: 'Die Einrichtung ist von aussen erreichbar. Darum braucht es einen Code, den nur kennt, wer Zugriff auf den Server hat. Er steht in der Datei ersteinrichtung.txt im Datenordner.' }),
      h('pre', { class: 'mono', text: 'docker compose exec releasemaster cat /data/ersteinrichtung.txt' }),
      field('Code für die Einrichtung', code),
      h('p', { class: 'muted', text: 'Nach 5 falschen Eingaben 5 Minuten Pause.' })];
    if (step === 2) {
      const b = ctx.baseUrl;
      return [h('h2', { text: '2 · Adresse' }),
        field('Öffentliche Adresse (für Links in E-Mails und die Rückkehr von der Firmenanmeldung)', baseUrl), fixedHint(b.locked),
        ctx.behindProxy ? h('div', { class: 'msg info', text: 'Hinter einem Reverse Proxy (Vorgabe des Containers). ' + (b.https ? 'Der Proxy meldet HTTPS, das passt.' : 'Achtung: Der Proxy meldet kein HTTPS.') }) : null,
        h('div', { class: 'chips' }, h('span', { class: 'pill', text: b.https ? 'Verschlüsselt erreichbar' : 'Nicht verschlüsselt' }), h('span', { class: 'pill', text: 'Aufgerufen als ' + b.detected }))];
    }
    if (step === 3) {
      const a = ctx.auth;
      const opts = MODES.map(([id, title, text]) => {
        const problem = id === 'Local' ? null : a.problems[id];
        const lockedOther = a.locked && id !== a.mode;
        return h('label', { class: 'wiz-opt' + (mode === id ? ' on' : '') },
          h('input', { type: 'radio', name: 'mode', checked: mode === id, disabled: lockedOther || !!problem, onchange: () => { mode = id; draw(); } }),
          h('span', { class: 'stack', style: 'gap:4px' }, h('strong', { text: title }), h('span', { class: 'muted', text: text }),
            problem && !lockedOther ? h('span', { class: 'muted', text: 'Noch nicht möglich: ' + problem }) : null));
      });
      return [h('h2', { text: '3 · Wie melden sich Benutzer an?' }), ...opts, fixedHint(a.locked),
        mode === 'Oidc' ? h('div', { class: 'grid2' },
          h('div', {}, field('Aussteller (Authority)', authority), fixedHint(a.oidcAuthorityLocked)),
          h('div', {}, field('Client-ID', clientId), fixedHint(a.oidcClientIdLocked))) : null,
        mode === 'Oidc' ? h('div', { class: 'msg info', text: 'Das Client-Secret kommt als Datei (Docker-Secret), nie über den Browser. Status: ' + (a.oidcSecret ? 'vorhanden.' : 'fehlt.') + ' Erster Administrator: ' + (a.initialAdmin || 'fehlt') + '.' }) : null,
        mode === 'Windows' ? h('div', { class: 'msg warn', text: 'Im Container liest Release Master keine AD-Gruppen. Erster Administrator ist ' + (a.initialAdmin || '(fehlt)') + ' aus Auth:InitialAdmin.' }) : null,
        h('p', { class: 'muted', text: 'Eine andere Anmeldeart als eigene Benutzer gilt ab dem nächsten Start. Später ändern: Einstellungen › Anmeldung.' })];
    }
    if (step === 4) return [h('h2', { text: '4 · Wo liegen die Daten?' }),
      h('div', { class: 'msg ok', text: 'Datenbank: ' + ctx.db.text }),
      ctx.db.kind === 'Sqlite' ? h('details', {}, h('summary', { text: 'Lieber Microsoft SQL Server?' }),
        h('p', { class: 'muted', text: 'Das Passwort gehört nicht in den Browser. Darum: diese Einrichtung hier verlassen, in der compose-Datei eintragen, Container neu starten. Die Ersteinrichtung beginnt dann auf dem SQL Server. Einrichtung auf dem SQL Server: docs/SQLSERVER.md.' }),
        h('pre', { class: 'mono', text: 'environment:\n  Database__Provider: SqlServer\n  Database__Server: sqlhost.firma.ch\n  Database__Name: ReleaseMaster\n  Database__Auth: Sql\n  Database__User: relmaster\n  Database__Password_FILE: /run/secrets/db_password\n\n# danach prüfen: docker compose run --rm releasemaster db-test' })) : null];
    const a = ctx.auth;
    if (mode !== 'Local') return [h('h2', { text: '5 · Erster Administrator' }),
      h('div', { class: 'msg info', text: 'Bei dieser Anmeldeart legt Release Master keinen Benutzer mit Passwort an. Erster Administrator ist, wer sich als ' + a.initialAdmin + ' anmeldet (Auth:InitialAdmin).' })];
    if (a.initialAdmin) { login.value = a.initialAdmin; login.disabled = true; }
    return [h('h2', { text: '5 · Erster Administrator' }),
      h('p', { class: 'sub', text: 'Diese Person erhält zusätzlich die Rollen Autor und Prüfer.' }),
      h('div', { class: 'grid2' }, field('Benutzername', login), field('Name', display)),
      field('Passwort (mindestens 12 Zeichen)', pw)];
  };

  const next = async () => {
    err.replaceChildren();
    try {
      if (step === 1) {
        ctx = await api('/api/setup/check', 'POST', { code: code.value });
        baseUrl.value = ctx.baseUrl.value || ctx.baseUrl.detected; baseUrl.disabled = ctx.baseUrl.locked;
        mode = ctx.auth.mode;
        authority.value = ctx.auth.oidcAuthority; authority.disabled = ctx.auth.oidcAuthorityLocked;
        clientId.value = ctx.auth.oidcClientId; clientId.disabled = ctx.auth.oidcClientIdLocked;
      }
      if (step === 5) return finish();
      step++; draw();
    } catch (e) { err.replaceChildren(note(e.message, 'bad')); }
  };

  const finish = async () => {
    const r = await api('/api/setup', 'POST', { code: code.value, baseUrl: ctx.baseUrl.locked ? '' : baseUrl.value, mode,
      oidcAuthority: authority.value, oidcClientId: clientId.value, login: login.value, display: display.value, password: pw.value });
    if (mode === 'Local') { me = null; location.hash = '#/hilfe'; route(); return; }
    step = 6; draw(r && r.restart === 'auto');
  };

  const draw = (auto) => {
    if (step === 6 && auto) setTimeout(() => location.reload(), 30000);
    if (step === 6) return setPage(h('div', { class: 'card stack login wide' }, h('h1', { text: 'Eingerichtet' }),
      h('p', { text: auto ? 'Release Master startet jetzt neu, damit die neue Anmeldeart gilt. Die Seite lädt in einer halben Minute neu. Kommt sie nicht wieder: docker compose up -d.'
        : 'Die neue Anmeldeart gilt nach dem Neustart des Dienstes. Bitte den Dienst bzw. Container neu starten, dann anmelden.' }),
      h('div', { class: 'chips' }, h('span', { class: 'pill', text: 'Code gelöscht' }), h('span', { class: 'pill', text: 'Einrichtung gesperrt' }), h('span', { class: 'pill', text: 'Audit-Eintrag geschrieben' }))));
    const nav = h('nav', { class: 'wiz-steps', 'aria-label': 'Schritte' }, ...NAMES.map((n, i) => h('button', { type: 'button',
      class: 'chip' + (i + 1 === step ? ' on' : ''), disabled: !ctx || i + 1 > step, 'aria-current': i + 1 === step ? 'step' : null,
      onclick: () => { step = i + 1; draw(); }, text: (i + 1 < step ? '✓ ' : (i + 1) + ' · ') + n })));
    setPage(h('form', { class: 'card stack login wide', onsubmit: ev => { ev.preventDefault(); next(); } },
      h('h1', { text: 'Release Master einrichten' }), nav, ...body(), err,
      h('div', { class: 'row', style: 'justify-content:flex-end;gap:8px' },
        step > 1 ? h('button', { type: 'button', class: 'btn', text: 'Zurück', onclick: () => { step--; draw(); } }) : null,
        h('button', { class: 'btn p', text: step === 5 ? 'Einrichten' : 'Weiter' })),
      step === 1 ? h('p', { class: 'muted' }, 'Umzug von einem anderen Server? ', h('a', { href: '#', onclick: ev => { ev.preventDefault(); setPage(h('div', { class: 'stack login wide' },
        h('h1', { text: 'Aus Sicherung übernehmen' }), h('p', { class: 'sub', text: 'Übernimmt alle Daten, Benutzer und Einstellungen aus einer Sicherung.' }),
        restoreCard(code.value, () => { me = null; authStatus = null; location.hash = '#/'; route(); }))); } }, 'Aus Sicherung übernehmen')) : null));
    (step === 1 ? code : step === 5 && mode === 'Local' ? (login.disabled ? display : login) : null)?.focus();
  };
  draw();
}

function loginPage() {
  const err = h('div');
  if (authStatus.restartPending) return setPage(h('div', { class: 'card stack login' }, h('h1', { text: 'Neustart nötig' }),
    h('p', { text: 'Die Ersteinrichtung ist abgeschlossen. Die gewählte Anmeldeart gilt nach dem Neustart des Dienstes bzw. Containers.' })));
  if (authStatus.guided) return setupWizard();
  if (authStatus.needsSetup) {
    const login = h('input', { name: 'login', value: authStatus.initialAdmin || '', autocomplete: 'username', required: true, disabled: !!authStatus.initialAdmin });
    const display = h('input', { name: 'display', autocomplete: 'name' });
    const pw = h('input', { type: 'password', autocomplete: 'new-password', required: true, minlength: '12' });
    const code = h('input', { name: 'code', autocomplete: 'off' });
    return setPage(h('form', { class: 'card stack login', onsubmit: async ev => { ev.preventDefault();
      try { await api('/api/setup', 'POST', { login: login.value, display: display.value, password: pw.value, code: code.value }); me = null; location.hash = '#/hilfe'; route(); }
      catch (e) { err.replaceChildren(note(e.message, 'bad')); } } },
      h('h1', { text: 'Ersteinrichtung' }),
      h('p', { class: 'sub', text: 'Legen Sie den ersten Administrator an. Diese Person erhält zusätzlich die Rollen Autor und Prüfer.' }),
      field('Benutzername', login), field('Name', display), field('Passwort (mindestens 12 Zeichen)', pw),
      field('Code für die Einrichtung (auf einem Server immer nötig, am Einzelplatz nur von einem anderen Rechner aus). Er steht in der Datei ersteinrichtung.txt im Datenverzeichnis.', code),
      h('p', { class: 'muted', text: 'Der Code steht in der Datei ersteinrichtung.txt im Datenverzeichnis des Dienstes.' }),
      err, h('button', { class: 'btn p', text: 'Einrichten und anmelden' }),
      h('p', { class: 'muted' }, 'Umzug von einem anderen Server? ', h('a', { href: '#', onclick: ev => { ev.preventDefault(); setPage(h('div', { class: 'stack login wide' },
        h('h1', { text: 'Aus Sicherung übernehmen' }), h('p', { class: 'sub', text: 'Übernimmt alle Daten, Benutzer und Einstellungen aus einer Sicherung. Danach melden Sie sich mit einem Konto aus der Sicherung an.' }),
        restoreCard(code.value, () => { me = null; authStatus = null; location.hash = '#/'; route(); }))); } }, 'Aus Sicherung übernehmen'))));
  }
  if (authStatus.mode === 'Oidc') return setPage(h('div', { class: 'card stack login' }, h('h1', { text: 'Anmelden' }),
    h('a', { class: 'btn p', href: '/api/auth/oidc', text: 'Mit Firmenkonto anmelden' })));
  if (authStatus.mode === 'Windows') return setPage(h('div', { class: 'card stack login' }, h('h1', { text: 'Anmeldung' }),
    note('Die Anmeldung mit Ihrem Windows-Konto hat nicht geklappt. Bitte öffnen Sie die App im Firmennetz mit einem angemeldeten Windows-Konto oder wenden Sie sich an die IT.')));
  // Link aus der Mail «neues Passwort setzen»: Benutzer und Schlüssel stehen hinter dem #, gehen also nie an den Server oder in Protokolle.
  if (location.hash.startsWith('#/passwort-neu')) {
    const q = new URLSearchParams(location.hash.split('?')[1] || '');
    history.replaceState(null, '', location.pathname + '#/passwort-neu');
    if (q.get('t')) return resetPage(q.get('u') || '', q.get('t'));
  }
  const login = h('input', { autocomplete: 'username', required: true });
  const pw = h('input', { type: 'password', autocomplete: 'current-password', required: true });
  setPage(h('form', { class: 'card stack login', onsubmit: async ev => { ev.preventDefault();
    try { await api('/api/auth/login', 'POST', { login: login.value, password: pw.value }); me = null; route(); }
    catch (e) { err.replaceChildren(note(e.message, 'bad')); } } },
    h('h1', { text: 'Anmelden' }), field('Benutzername', login), field('Passwort', pw), err, h('button', { class: 'btn p', text: 'Anmelden' }),
    h('div', { class: 'row', style: 'justify-content:space-between;gap:12px;flex-wrap:wrap' },
      h('button', { type: 'button', class: 'linkbtn', text: 'Passwort vergessen?', onclick: () => forgotPage(login.value) }),
      h('button', { type: 'button', class: 'linkbtn', text: 'Ich habe einen Code', onclick: () => resetPage(login.value) }))));
  login.focus();
}

/** Passwort vergessen: Antrag an die Administratoren (oder Link per Mail, wenn eingeschaltet und eine Adresse hinterlegt ist). */
function forgotPage(prefill) {
  const err = h('div');
  const login = h('input', { autocomplete: 'username', required: true, value: prefill || '' });
  const back = h('button', { type: 'button', class: 'linkbtn', text: 'Zurück zur Anmeldung', onclick: () => loginPage() });
  setPage(h('form', { class: 'card stack login', onsubmit: async ev => { ev.preventDefault();
    try {
      const r = await api('/api/auth/forgot', 'POST', { login: login.value });
      setPage(h('div', { class: 'card stack login' }, h('h1', { text: 'Antrag ist unterwegs' }),
        note(r.message, 'info'),
        h('p', { text: 'Melden Sie sich bei Ihren Administratoren. Sie prüfen, ob Sie es wirklich sind, und geben Ihnen einen Einmal-Code. Er gilt 30 Minuten und nur einmal. Bis dahin gilt Ihr bisheriges Passwort weiter.' }),
        h('div', null, h('button', { type: 'button', class: 'btn p', text: 'Ich habe einen Code', onclick: () => resetPage(login.value) })), back));
    } catch (e) { err.replaceChildren(note(e.message, 'bad')); } } },
    h('h1', { text: 'Neues Passwort anfordern' }),
    h('p', { class: 'sub', text: 'Ihr Antrag geht an die Administratoren. Sie prüfen, ob Sie es wirklich sind (z. B. mit einem Rückruf), und geben Ihnen einen Einmal-Code.' }),
    field('Benutzername', login), err, h('button', { class: 'btn p', text: 'Antrag senden' }), back));
  login.focus();
}

/** Einmal-Code (vom Administrator) oder Link aus der Mail einlösen und selbst ein neues Passwort setzen. */
function resetPage(prefill, token) {
  const err = h('div');
  const login = h('input', { autocomplete: 'username', required: true, value: prefill || '', readonly: !!token });
  const code = h('input', { autocomplete: 'one-time-code', required: !token, placeholder: 'XXXX-XXXX', spellcheck: 'false' });
  const pw = h('input', { type: 'password', autocomplete: 'new-password', required: true, minlength: '12' });
  const pw2 = h('input', { type: 'password', autocomplete: 'new-password', required: true, minlength: '12' });
  setPage(h('form', { class: 'card stack login', onsubmit: async ev => { ev.preventDefault();
    if (pw.value !== pw2.value) { err.replaceChildren(note('Die beiden Passwörter sind nicht gleich.', 'bad')); return; }
    try { await api('/api/auth/reset', 'POST', { login: login.value, code: token || code.value, new: pw.value }); me = null; location.hash = '#/'; await route(); toast('Passwort geändert. Alle anderen Sitzungen dieses Kontos sind beendet.'); }
    catch (e) { err.replaceChildren(note(e.message, 'bad')); } } },
    h('h1', { text: 'Neues Passwort setzen' }),
    h('p', { class: 'sub', text: token ? 'Der Link gilt 30 Minuten und nur einmal.' : 'Den Einmal-Code erhalten Sie von Ihren Administratoren. Er gilt 30 Minuten und nur einmal.' }),
    field('Benutzername', login), token ? null : field('Einmal-Code', code),
    field('Neues Passwort (mindestens 12 Zeichen)', pw), field('Neues Passwort wiederholen', pw2), err,
    h('button', { class: 'btn p', text: 'Passwort setzen und anmelden' }),
    h('button', { type: 'button', class: 'linkbtn', text: 'Zurück zur Anmeldung', onclick: () => { location.hash = '#/'; loginPage(); } })));
  (token || prefill ? (token ? pw : code) : login).focus();
}

const PROVIDER_NAMES = { Lokal: 'Sprachmodell im eigenen Netz', Claude: 'Claude (Anthropic)', AzureOpenAI: 'Azure OpenAI', OpenAI: 'OpenAI' };
const KEY_HELP = {
  Claude: 'Schlüssel aus der Claude Console Ihrer Firma (platform.claude.com › API Keys). Er beginnt mit sk-ant-.',
  AzureOpenAI: 'Schlüssel Ihrer Azure-OpenAI-Ressource (Azure-Portal › Ressource › Schlüssel und Endpunkt) oder den Ihnen zugeteilten Schlüssel.',
  OpenAI: 'Schlüssel aus dem Firmenkonto bei OpenAI (platform.openai.com › API keys), in der Organisation Ihrer Firma.',
};

/** «Mein Konto» ist ein Reiter der Einstellungen und für alle da. */
async function accountPage() { settingsSection = 'Mein Konto'; await settingsPage(); }
async function accountSection() {
  const cur = h('input', { type: 'password', autocomplete: 'current-password' });
  const nw = h('input', { type: 'password', autocomplete: 'new-password', minlength: '12' });
  const pw = me.canChangePassword && me.demo ? h('section', { class: 'card stack' }, h('h2', { text: 'Passwort ändern' }),
      note('Im Demo-Modus nicht möglich: Ein neues Passwort würde nur in der Demo gelten und beim Beenden verfallen.', 'warn'))
    : me.canChangePassword ? h('form', { class: 'card stack', onsubmit: async ev => { ev.preventDefault();
    try { await api('/api/auth/password', 'POST', { current: cur.value, new: nw.value }); toast('Passwort geändert.'); cur.value = nw.value = ''; } catch (e) { fail(e); } } },
    h('h2', { text: 'Passwort ändern' }), field('Bisheriges Passwort', cur), field('Neues Passwort (mindestens 12 Zeichen)', nw), h('div', null, h('button', { class: 'btn p', text: 'Speichern' }))) : null;
  return h('div', { class: 'stack' }, await tipsCard(), await myKeyCard(), pw);
}

/** Eigener Schlüssel für den Assistenten. Er wird nie angezeigt, auch nicht teilweise. */
async function myKeyCard() {
  let a; try { a = await api('/api/assistant'); } catch { return null; }
  const card = h('div', { class: 'card stack' }, h('h2', { text: 'KI-Assistent' }));
  if (!a.setup) { card.append(h('p', { class: 'muted', text: 'Der Assistent ist noch nicht eingerichtet. Das macht ein Administrator unter Einstellungen › Assistent.' })); return card; }
  if (a.local) { card.append(h('p', { class: 'muted', text: 'Der Assistent nutzt ein Sprachmodell im eigenen Netz. Sie brauchen keinen Schlüssel.' })); return card; }
  const state = { ok: pill('Schlüssel hinterlegt', 'ok'), fehlt: pill('Kein Schlüssel', 'warn'), unlesbar: pill('Schlüssel nicht mehr lesbar, bitte neu hinterlegen', 'bad') }[a.key];
  const key = h('input', { type: 'password', autocomplete: 'off', spellcheck: 'false', placeholder: a.key === 'ok' ? 'Neuen Schlüssel einfügen, um ihn zu ersetzen' : 'Schlüssel einfügen' });
  const msg = h('div');
  card.append(
    h('div', { class: 'row' }, h('span', { text: 'Anbieter: ' + PROVIDER_NAMES[a.provider] + (a.model ? ' · ' + a.model : '') }), state),
    h('p', { text: 'Der Assistent arbeitet mit dem Schlüssel Ihres eigenen Firmenkontos. Private Konten sind nicht erlaubt.' }),
    h('p', { class: 'muted', text: KEY_HELP[a.provider] || '' }),
    h('form', { class: 'stack', onsubmit: async ev => { ev.preventDefault();
      try { await api('/api/assistant/my-key', 'PUT', { key: key.value }); key.value = ''; assistantOn = null; toast('Schlüssel gespeichert.'); accountPage(); } catch (e) { fail(e); } } },
      field('API-Schlüssel', key),
      h('div', { class: 'row' }, h('button', { class: 'btn p', text: 'Speichern' }),
        a.key === 'ok' ? h('button', { type: 'button', class: 'btn s', text: 'Verbindung testen', onclick: async () => {
          msg.replaceChildren(note('Teste …', 'ok'));
          try { await api('/api/assistant/test', 'POST'); msg.replaceChildren(note('Verbindung klappt.', 'ok')); } catch (e) { msg.replaceChildren(note(e.message, 'bad')); } } }) : null,
        a.key !== 'fehlt' ? h('button', { type: 'button', class: 'btn s', text: 'Schlüssel löschen', onclick: async () => {
          try { await api('/api/assistant/my-key', 'DELETE'); assistantOn = null; toast('Schlüssel gelöscht.'); accountPage(); } catch (e) { fail(e); } } }) : null)),
    msg,
    h('p', { class: 'muted', text: 'Ihr Schlüssel wird verschlüsselt gespeichert und an Ihr Konto gebunden. Niemand sonst kann ihn sehen oder benutzen, auch Administratoren nicht. Jede Nutzung steht mit Ihrem Namen im Audit-Trail, ohne Inhalt. Die Texte des Eintrags gehen dabei an den Anbieter.' }));
  return card;
}
