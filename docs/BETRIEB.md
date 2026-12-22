# Betrieb: Release Master sicher auf einem Server einführen

Checkliste für IT-Betrieb, Security und Compliance. Sie führt von der Vorbereitung über Installation,
Anmeldung und Netzwerk bis zur Abnahme. Jeden Punkt abhaken, bevor der Server produktiv geht.
Was die Punkte bedeuten, steht im [README](../README.md); hier stehen die Entscheide und Prüfungen.

Gilt für den Stand von `main`. Wo etwas noch nicht gebaut ist, steht es ausdrücklich dabei.

## 1. Vorbereiten (vor der Installation)

- [ ] **Rollen klären:** Wer ist Administrator (mindestens zwei Personen, sonst gibt es kein Vier-Augen-Prinzip
      für Rollenwechsel), wer Freigeber, Prüfer, Autor? Wer ist Ansprechperson für Compliance?
- [ ] **Freigaberegel entscheiden:** «Streng» (Standard, für Banken meist Pflicht), «Mit Begründung» oder «Aus».
- [ ] **Server wählen:** Windows Server (MSI) oder macOS (Paket). Empfohlen: eigener, gehärteter Server nur für
      dieses Werkzeug, in einem Netz, das nur Mitarbeitende erreichen. Kein Internet-Zugang von aussen.
- [ ] **Dimensionierung:** Dienst und SQLite-Datenbank brauchen wenig. Platz einplanen für Datenbank,
      Sicherungen (`backups`) und den Archivzeitraum (Standard 10 Jahre).
- [ ] **Name und Zertifikat:** DNS-Name festlegen (z. B. `release.firma.ch`), Eintrag im DNS anlegen, HTTPS-Zertifikat
      der Firmen-CA mit privatem Schlüssel bestellen. Der Name muss im Zertifikat stehen. Windows-Clients müssen der CA vertrauen.
- [ ] **Anmeldeart wählen:** Windows (Active Directory), SSO mit Entra ID oder anderem OpenID-Connect-Anbieter,
      oder eigene Benutzer. Für Firmen mit Verzeichnis ist SSO oder Windows empfohlen (zweiter Faktor, Sperren und
      Austritte über das Verzeichnis). Eigene Benutzer haben keinen zweiten Faktor.
- [ ] **Betriebsvorgaben:** Wer betreibt den Server, wer patcht ihn, wer wird bei Störungen gerufen, wie lange
      dürfen Daten aufbewahrt werden? Beschluss in die Betriebsdokumentation (ISO 27001 A 5.37).
- [ ] **Datenschutz und Auslagerung:** Wenn der Assistent mit einem KI-Anbieter genutzt werden soll, ist das
      mit Datenschutz und Compliance zu klären (Abschnitt 6). Ohne diesen Entscheid bleibt der Assistent aus.
- [ ] **Signierung der Installer:** Der Bau signiert nur, wenn die Angaben im Repository hinterlegt sind
      ([SIGNIERUNG.md](SIGNIERUNG.md)). Bei einem unsignierten Installer warnen Windows und macOS, und viele
      Firmen blockieren ihn (Intune, Jamf, AppLocker); mit der IT klären. Interne Verteilung nur mit geprüfter Prüfsumme der Datei.

## 2. Server vorbereiten

- [ ] Betriebssystem aktuell, Patchprozess festgelegt, Virenschutz/EDR eingerichtet. Ausnahmen für den
      Datenordner nur nach Absprache (SQLite-Datei).
- [ ] **Uhrzeit** mit der Domäne/NTP synchron. Audit-Trail, Siegel, Sitzungen und Kerberos hängen davon ab.
- [ ] **Zeitzone:** Massgebend ist Einstellungen › Allgemein › Zeitzone (Vorgabe `Europe/Zurich`): «heute», Fristen,
      Vorankündigungen und die Zeitpläne für Sicherung und Updates. Die Zeitzone des Servers spielt dafür keine Rolle.
- [ ] Nur Administratoren dürfen sich am Server anmelden. Keine anderen Dienste auf dem Server.
- [ ] Datenträger verschlüsselt (BitLocker/FileVault), besonders wenn der Server virtuell läuft und Abbilder entstehen.
- [ ] **Dienstkonto:** Der Dienst läuft auf Windows unter dem eingeschränkten Konto `NT SERVICE\ReleaseMaster`, auf
      macOS unter `_releasemaster` (Datenordner `root:_releasemaster`, Modus 1770). Das Setup richtet es ein
      (Windows nachträglich: `ReleaseMaster dienstkonto`). Im Netz tritt das Windows-Konto als Computerkonto auf.
      Noch nicht getestet: Kerberos und Zertifikat aus dem Windows-Speicher auf einem Domänen-Testserver; das vor
      dem Produktivbetrieb auf einem Testserver prüfen.
- [ ] Datenordner: `C:\ProgramData\ReleaseMaster` bzw. `/Library/Application Support/ReleaseMaster`. Der Dienst
      schützt ihn selbst (nur Dienst und Administratoren). Nach der Installation prüfen, dass kein
      Gruppenlaufwerk, Backup-Agent oder Benutzer darüber Lesezugriff hat. Er enthält die Datenbank, Schlüssel,
      `config.json` und bis zur Ersteinrichtung `ersteinrichtung.txt`.

## 3. Netzwerk und Firewall

**Eingehend**

- [ ] **Port 443/TCP** (HTTPS) vom Client-Netz zum Server. Das Setup legt die Windows-Firewallregel
      «Release Master» an; auf macOS und bei Netzfirewalls von Hand freigeben. Bei Einzelplatz gilt nur `127.0.0.1:5080`.
- [ ] Nur aus den Netzen freigeben, in denen Mitarbeitende arbeiten. Empfänger und externe Prüfer
      erreichen ihre Links ebenfalls über diesen Port: Wer extern lesen soll (Kunde, Revision), braucht
      VPN, Reverse Proxy oder eine bewusste Freigabe. Nie den Server direkt ins Internet stellen.
- [ ] Steht ein **Reverse Proxy oder Load Balancer** davor, muss er Name und HTTPS weiterreichen. Der Dienst nimmt nur
      Anfragen an seine eingerichteten Namen an (`AllowedHosts`). Hinter einem Proxy gilt die Ersteinrichtung
      immer mit Code, weil jede Anfrage lokal aussieht.
- [ ] Nur HTTPS. Der Dienst setzt HSTS (ein Jahr). Port 80 bleibt zu.

**Ausgehend** (nur freigeben, was Sie wirklich nutzen)

| Ziel | Wofür | Port | Pflicht? |
|---|---|---|---|
| Domänencontroller, DNS | Windows-Anmeldung (Kerberos), Gruppen | 88, 389/636, 53 | bei Anmeldeart Windows |
| Anmeldeanbieter (z. B. `login.microsoftonline.com`) | SSO über OpenID Connect | 443 | bei Anmeldeart SSO |
| Mailserver (SMTP) | Links für Empfänger, Vorankündigung | meist 25 oder 587 | nur mit Mailversand |
| Ivanti Service Manager (Heat), Cloud oder eigener Server | Changes lesen | 443 | nur mit direkter Anbindung an Ivanti |
| ServiceNow (z. B. `firma.service-now.com`) | Changes lesen (Table-API) | 443 | nur mit direkter Anbindung an ServiceNow |
| Jira Service Management (`firma.atlassian.net` oder eigener Server) | Changes lesen (Suche) | 443 | nur mit direkter Anbindung an Jira |
| `api.anthropic.com` | Assistent mit Claude | 443 | nur wenn gewählt |
| Azure-OpenAI-Ressource der Firma | Assistent mit Azure | 443 | nur wenn gewählt |
| `api.openai.com` | Assistent mit OpenAI | 443 | nur wenn gewählt |
| Sprachmodell im eigenen Netz (z. B. Ollama, vLLM) | Assistent lokal | je nach Server | nur wenn gewählt |
| `api.github.com` und GitHub-Download-Adressen (`objects.githubusercontent.com`, `release-assets.githubusercontent.com`) | Updates suchen und laden; bei privatem Repository mit Lese-Token | 443 | nur mit Update-Suche |
| Freigabe `\\server\freigabe` | automatische Sicherung | 445 | bei Sicherung auf Freigabe |

- [ ] Alles andere ausgehend sperren (Default Deny). Der Dienst braucht kein offenes Internet.
- [ ] **Proxy:** Für die Update-Suche gibt es unter Einstellungen › Updates ein eigenes Feld (z. B.
      `http://proxy.bank.local:8080`). Ticket-System und KI-Anbieter haben kein eigenes Feld und gehen über die Einstellung
      des Systems. Nach der Einrichtung mit dem **Verbindungstest** (Einstellungen › Ticket-System) und einem Testtext (Assistent) prüfen.
      Wenn ein Proxy TLS aufbricht, muss das Firmen-Stammzertifikat auf dem Server vertraut sein.
- [ ] Ticket-System: Der Server wird nur mit `https://` angesprochen. Ein eigener Server (Ivanti, Jira Data Center) braucht ein Zertifikat,
      dem dieser Server vertraut. In Ivanti die Freigabe der Server-IP für die API prüfen.
- [ ] Mail: Relay erlaubt Versand von der Server-IP (Release Master meldet sich am Relay nicht an). Absenderadresse
      freigeben; SPF/DKIM der Absenderdomäne beachten, sonst landen Links im Spam.

## 4. Installation

- [ ] Installer von der vorgesehenen Quelle holen und die Prüfsumme mit der des Herausgebers vergleichen.
- [ ] **Windows:** als Administrator, Modus «Server». Ohne Dialog:
      `msiexec /i ReleaseMaster.msi /qn MODE=Server PORT=443 HOSTNAME=release.firma.ch CERT_THUMBPRINT=<Fingerabdruck> AUTH=Windows ADMIN_GROUP=RM-Admins`
      (Eigenschaften siehe README, «Installation auf einem Server»). Das Zertifikat liegt in «Lokaler Computer\Eigene
      Zertifikate»; der Dienst muss den privaten Schlüssel lesen können. Ohne Zertifikat entsteht ein selbstsigniertes:
      nur zum Testen.
- [ ] **PFX statt Zertifikatsspeicher:** `ReleaseMaster.exe configure --cert-path <Datei> --cert-password <Passwort>`
      (Passwort nicht in Installationsprotokollen). PFX-Datei danach löschen oder im Tresor ablegen.
- [ ] **macOS:** Paket für den Prozessor wählen (`osx-arm64` oder `osx-x64`). Daten unter
      `/Library/Application Support/ReleaseMaster`, Protokoll `/Library/Logs/ReleaseMaster.log`.
- [ ] Scheitert die Installation, steht der Grund in `C:\ProgramData\ReleaseMaster\setup.log`.
- [ ] **Zertifikatserneuerung einplanen:** Ablaufdatum in den Kalender, Zuständigkeit festlegen. Ein neues Zertifikat
      wird mit `configure --cert-thumbprint …` hinterlegt, danach Dienst neu starten. Ein abgelaufenes oder
      nicht lesbares Zertifikat lässt den Dienst auf `http://127.0.0.1:5080` zurückfallen (Grund im Ereignisprotokoll).
- [ ] Dienst läuft automatisch beim Systemstart (Windows-Dienst `ReleaseMaster`, macOS launchd
      `ch.releasemaster.service`). Neustart des Servers testen.

## 5. Anmeldung und Benutzer

- [ ] **Ersteinrichtung** (bei eigenen Benutzern): Am Server mit dem Code aus `ersteinrichtung.txt`. Ersten Administrator
      anlegen, dann die Datei löschen lassen/prüfen, dass sie weg ist. Die Seite nicht über das Netz offenlassen.
- [ ] **Windows/Active Directory:** AD-Gruppe der Administratoren (`ADMIN_GROUP`) angelegt, Mitglieder geprüft. Alle anderen
      werden bei der ersten Anmeldung Leser. Für Kerberos muss der DNS-Name auf den Server zeigen und der Dienstname
      `HTTP/release.firma.ch` auf dem Konto stehen, unter dem der Dienst läuft (heute das Computerkonto; bei einem
      DNS-Alias den SPN setzen, sonst fällt die Anmeldung auf NTLM zurück oder scheitert). Browser (Edge, Chrome)
      müssen die Adresse als «Lokales Intranet» kennen. Mit `klist` am Client prüfen.
- [ ] **SSO (Entra ID oder anderer OIDC-Anbieter):** App-Registrierung anlegen, Rückruf-Adresse
      `https://release.firma.ch/signin-oidc`, `Authority`, `ClientId`, `ClientSecret` eintragen, `Auth:InitialAdmin` setzen
      (Pflicht). Ablaufdatum des Client-Secrets in den Kalender. Zugriff in Entra auf die richtigen Gruppen
      beschränken («Benutzerzuweisung erforderlich»), Conditional Access mit zweitem Faktor einschalten.
- [ ] **Eigene Benutzer:** Passwortregeln mitteilen, für jede Person ein eigenes Konto, keine Sammelkonten.
- [ ] **Rollen vergeben** nach dem Prinzip der minimalen Rechte (README, «Rollen»). Mindestens zwei Administratoren.
      Rolle Freigeber nur an Personen, die Releases verantworten.
- [ ] Sitzungen enden nach 30 Minuten ohne Aktivität und spätestens nach 12 Stunden; Sperren und Passwortwechsel
      beenden alle Sitzungen sofort. Für Austritte einen Ablauf festlegen: Person sperren (oder im Verzeichnis deaktivieren).
- [ ] **Passwort vergessen:** festlegen, wie Administratoren die Identität prüfen, bevor sie einen Einmal-Code
      erstellen (Rückruf auf die bekannte Nummer, persönlich), und dass der Code nur mündlich weitergeht.
      Link per Mail (Einstellungen › Anmeldung) nur einschalten, wenn die Mailadressen der Benutzer gepflegt sind
      und das zur Sicherheitsvorgabe passt; für Administratoren und Freigeber gilt er nie.
- [ ] **Zwei-Faktor-Anmeldung:** Administratoren und Freigeber bitten, sie unter «Mein Konto» einzuschalten und
      die Wiederherstellungscodes sicher abzulegen. Festlegen, wie die Identität geprüft wird, bevor jemand sie
      für eine andere Person zurücksetzt (wie beim Passwort).
- [ ] **Notfallzugang testen und beschreiben:** `ReleaseMaster.exe notfall-admin <Anmeldename>` am Server als
      Administrator. Wer darf das, wo steht die Anleitung, wie wird es nachträglich geprüft (Audit-Trail)?
- [ ] **Freigaberegel** unter Einstellungen › Freigabe gesetzt; Wechsel auf eine lockerere Regel braucht eine zweite
      administrierende Person.

## 6. Anbindungen einrichten

Unter Einstellungen (Administratoren). Jede Änderung steht im Audit-Trail.

- [ ] **Allgemein:** Adresse des Tools (`https://release.firma.ch`), Firmenname, Zeitzone. Die Adresse steht
      in allen Links für Empfänger und Prüfer.
- [ ] **E-Mail:** SMTP-Server, Port, Verschlüsselung, Absender; oder nur Ablageordner (`.eml`-Dateien mit persönlichen
      Links: Ordner nur für Dienst und Mailserver zugänglich). Test: Empfänger verteilen und Mail ankommen sehen.
      Die Vorankündigung und Erinnerungen laufen über denselben Weg.
- [ ] **Kalender:** Wartungstage und Freeze-Fenster (Banken: Quartalsabschluss, Jahresende, Regulatorik) hinterlegen.
- [ ] **Heat/Ivanti-Anbindung:** Assistent in Einstellungen › Ticket-System, Tool Ivanti (liest Changes, Incidents und Problems). Beim Ivanti-Admin ein Lese-Konto und einen
      API-Schlüssel anfordern (die Checkliste im Assistenten nennt die Rechte). Eigener Server: ab ISM 2017.3.
      Verbindungstest bestehen. CAB-Status-Namen des Kunden prüfen (Vorgabe: Approved, Scheduled, Implemented).
      Ohne API-Zugang: Export als CSV oder Excel importieren. ServiceNow und Jira werden gleich eingerichtet (Lese-Konto, Schlüssel oder Token, Verbindungstest); die übrigen Tools nur über den Export. Der Schlüssel wird verschlüsselt gespeichert;
      Konto in Ivanti nur lesend.
- [ ] **Assistent (KI):** Nur geschäftliche Konten, keine privaten. Claude (Anthropic) ist empfohlen, daneben Azure OpenAI,
      OpenAI mit Firmen-Organisation oder ein eigenes Sprachmodell im Netz (Daten verlassen das Netz nicht).
      Bei einem Anbieter hinterlegt jede Person ihren eigenen Schlüssel unter «Mein Konto»; es gibt keinen
      gemeinsamen. Vorher klären: Vertrag und Datenverarbeitung des Anbieters, Datenstandort, Auslagerung nach
      FINMA-RS 2018/3 bzw. Ihrer Policy, Ausschluss von Kundendaten in Texten, Schulung der Nutzer. Ohne Entscheid
      den Assistenten leer lassen (dann ist er ausgeblendet).
- [ ] **Import:** Schwellen der Erkennungssicherheit prüfen (Einstellungen › Import), Beispiel-Datei des Kunden testen.
- [ ] **Archiv:** Aufbewahrungsdauer (Standard 10 Jahre) mit Compliance abgleichen.
- [ ] **Applikationsliste:** Inventar je Kunde importieren und mit Releases verknüpfen; Kritikalitätsstufen des Kunden
      übersetzen (README, «Applikationsliste»).
- [ ] **Externe Prüfer:** Vorgehen festlegen, wer Lese-Links erstellt (nur Administratoren, höchstens 90 Tage,
      widerrufbar). Der Prüfer-Link muss von dort erreichbar sein, wo die Revision arbeitet.

## 7. Sicherung und Wiederherstellung

- [ ] **Automatische Sicherung** einschalten: Zielordner auf einem anderen System (`\\server\freigabe`), Uhrzeit,
      Anzahl Stände, **mit Passwort** (mindestens 12 Zeichen, AES-256). Bei der OIDC-Anmeldung steckt das
      Client-Secret in der Sicherung, deshalb immer mit Passwort.
- [ ] **Freigabe erlauben:** Netzwerkfreigaben gelten in der Weboberfläche nur, wenn sie in `config.json` stehen,
      z. B. `"Network:AllowedShares": "\\\\server\\freigabe"` (mehrere mit Komma). Gilt auch für den Mail-Ablageordner.
      So kann kein einzelnes Admin-Konto den Server per UNC-Pfad bei einem fremden Rechner anmelden lassen (NTLM-Relay).
      Eine schon vor dem Update eingetragene Freigabe bleibt gültig.
- [ ] Auf der Freigabe braucht das **Computerkonto** (`DOMÄNE\SERVER$`) Schreibrechte, (das Dienstkonto
      tritt im Netz als Computerkonto auf). Freigabe nur für diesen Zweck, nur lesbar für die Sicherungsstelle.
- [ ] **Passwort der Sicherung** in den Tresor, getrennt von der Sicherung. Ohne Passwort ist sie unbrauchbar.
- [ ] Sicherung zusätzlich in die Firmen-Datensicherung (Band/Cloud/Offsite, unveränderbar) aufnehmen.
- [ ] **Wiederherstellen braucht zwei Personen:** Gibt es eine zweite administrierende Person, wartet das Wiederherstellen
      in der Oberfläche auf ihre Bestätigung (Einstellungen, Datenbank und Sicherung, Wiederherstellen; der Antrag gilt 12 Stunden
      und verfällt bei einem Neustart). Im Notfall ohne zweite Person: `ReleaseMaster restore` am Server selbst.
- [ ] **Wiederherstellung üben:** auf einem Testserver die Datei einspielen (Vorschau prüfen, Audit-Trail wird nachgerechnet).
      Zeit messen und Ziele festhalten (RPO: höchstens ein Tag, RTO nach Ihrer Vorgabe). Mindestens einmal jährlich wiederholen.
- [ ] **Nicht in der Sicherung:** HTTPS-Zertifikat, Servername, Port, Sitzungen, das Passwort der automatischen
      Sicherung. Schlüssel für Ticket-System und Assistent sind an den Server gebunden: nach einem Umzug Verbindungstest des Ticket-Systems
      machen und Schlüssel prüfen bzw. neu eingeben. Dienst vor `restore` anhalten.
- [ ] Überwachung: Fehlgeschlagene Sicherungen stehen in der Liste und im Ereignisprotokoll. Alarm dafür einrichten.
- [ ] **Demo-Modus** (Einstellungen › Demo-Modus): Die Beispieldaten liegen im Ordner `demo` des Datenverzeichnisses und
      sind nie Teil der Sicherung; die automatische Sicherung sichert auch während der Demo die echten Daten. Sicherung,
      Wiederherstellen und Updates sind in der Oberfläche gesperrt, solange die Demo läuft. Auf einem produktiven Server
      nur nach Absprache einschalten: Er gilt für alle Benutzer. Ein- und Ausschalten steht im Audit-Trail.

## 8. Updates und Versionen

- [ ] Entscheid: Updates aus der App (tägliche Suche, auf Knopfdruck) oder nur manuell per Datei ohne Internetzugang
      (Setup und `.sig` aus dem GitHub-Release, «Update per Datei»). Banken wählen oft Datei und Change-Prozess.
- [ ] Automatische Installation nachts nur, wenn Ihr Change-Prozess das zulässt. Vorgabe ist aus.
- [ ] Installiert wird nur, was mit dem Update-Schlüssel des Herausgebers signiert ist, mit passender Prüfsumme und höherer
      Version. Vor jedem Update sichert die App die Datenbank (`backups\Vor-Update_….rmbackup`, die letzten 5 bleiben).
- [ ] Updates zuerst auf einem Testserver einspielen, dann produktiv; Wartungsfenster mit Nutzern abstimmen (rund eine Minute Ausfall).
- [ ] Release Notes jeder neuen Version lesen und die Abnahme (Abschnitt 10) in Kurzform wiederholen.
- [ ] Zuständigkeit für Schwachstellenmeldungen der Komponenten (.NET, Betriebssystem) und für Patches des Servers.

## 9. Logging, Audit und Überwachung

- [ ] **Audit-Trail** gehört zum Nachweis: Hash-Kette, nur ergänzbar. Regelmässig «Kette prüfen» im Prüfer-Modus oder
      `GET /api/audit/verify`. Eine Person aus Compliance soll Zugriff als Prüfer haben.
- [ ] **Betriebsprotokoll:** Windows: Ereignisanzeige (Quelle `ReleaseMaster`); macOS: `/Library/Logs/ReleaseMaster.log`.
      Ins zentrale Logging/SIEM weiterleiten. Anfragen werden standardmässig nicht einzeln protokolliert; Fehler und Warnungen schon.
- [ ] Überwachung: `GET https://release.firma.ch/api/health` (ohne Anmeldung) abfragen, Ablauf des Zertifikats,
      Plattenplatz, Dienst läuft, Sicherung erfolgreich.
- [ ] Meldewege bei Auffälligkeiten (mehrfach fehlgeschlagene Anmeldungen, Prüfer-Link-Aufrufe, unerwartete
      Rollenänderungen) mit dem SOC/Security festlegen. Die Anmeldebremse sperrt wiederholte Fehlversuche kurzzeitig.

## 10. Härtung (Prüfliste)

- [ ] Nur HTTPS erreichbar, gültiges Zertifikat der Firmen-CA, TLS 1.2 oder höher laut Betriebssystemvorgabe.
- [ ] Der Server ist nicht aus dem Internet erreichbar; externe Zugriffe nur über VPN oder einen geprüften Reverse Proxy.
- [ ] Nur die oben genannten ausgehenden Verbindungen offen.
- [ ] Datenordner nur für Dienst und Administratoren lesbar; keine Freigabe darauf; Ordner mit Sicherungen und
      `.eml`-Ablage getrennt geschützt.
- [ ] Mindestens zwei Administratoren, Notfallzugang beschrieben und getestet.
- [ ] Freigaberegel «Streng» (oder bewusst begründet anders).
- [ ] Anmeldung über Verzeichnis oder SSO mit zweitem Faktor, wo möglich.
- [ ] Sicherungen verschlüsselt, ausserhalb des Servers, Wiederherstellung geübt.
- [ ] Updates: Signatur geprüft (`Update:TrustedKeys` nur bei eigenem Bau), Änderungen über Change-Prozess.
- [ ] Server: Patches, Virenschutz/EDR, Disk-Verschlüsselung, nur Administratoren, Zeit synchron.
- [ ] Dienstkonto (`NT SERVICE\ReleaseMaster` bzw. `_releasemaster`) geprüft; offenes Restrisiko: Kerberos und Zertifikatsspeicher ohne Domänentest.
- [ ] Beim Assistenten: nur Firmenkonten, Datenschutz und Auslagerung geklärt, Schlüssel nie weitergeben.

## 11. Abnahmetest (vor dem Go-Live)

Mit einem Testkunden und Testdaten durchführen und das Ergebnis mit Datum, Version und Namen festhalten.

- [ ] `https://release.firma.ch` öffnet ohne Zertifikatswarnung, aus dem Client-Netz, nicht von aussen.
- [ ] `/api/health` antwortet `ok` mit der erwarteten Version.
- [ ] Anmeldung funktioniert für Administrator, Freigeber, Autor, Leser (je ein Testkonto). Leser sieht weder Audit-Trail noch Empfängerliste.
- [ ] Sitzung läuft nach 30 Minuten ohne Aktivität ab; Sperren beendet die Sitzung sofort.
- [ ] Release anlegen, Einträge importieren (Word/Excel/CSV), Texte je Zielgruppe schreiben, Applikationen verknüpfen.
- [ ] Eigene Änderung kann nicht selbst freigegeben werden (Vier-Augen-Prinzip, je nach Regel).
- [ ] Gates: ein Release ohne Rollback-Test, ausserhalb eines Freeze-Fensters und mit offenem (nicht genehmigtem) Change kann nicht live gehen.
- [ ] Go erteilen, Siegel entsteht; Fassung als PDF/A und HTML herunterladen.
- [ ] Empfänger verteilen: Mail kommt an, Link öffnet von einem Gerät ohne Anmeldung, Bestätigung «gelesen und verstanden» wird erfasst; ein Erinnerungs-Link macht den alten ungültig.
- [ ] Vorankündigung und Go-Live-Tag (Ablauf, Rollback, Live-Status, Nachbetrachtung) einmal durchspielen.
- [ ] Ticket-System: Verbindungstest grün, Abgleich zeigt die Changes; (falls genutzt) Gate «Changes vom CAB genehmigt».
- [ ] Assistent (falls genutzt): Testtext mit persönlichem Schlüssel; Nutzung steht im Audit-Trail ohne Inhalt.
- [ ] Prüfer-Modus: Kette prüfen ist grün, Nachweis-Paket (ZIP) enthält `SHA256SUMS.txt`, Zeitreise funktioniert; Prüfer-Link
      für einen Testkunden erstellen, nur versiegelte Releases sichtbar, widerrufen.
- [ ] Automatische Sicherung läuft und die Datei liegt auf der Freigabe; Wiederherstellen auf dem Testserver gelingt.
- [ ] Update per Datei auf eine höhere Version (oder Update-Suche) gelingt, Daten bleiben erhalten.
- [ ] Server neu starten: Dienst läuft, Anmeldung und Daten sind wieder da.
- [ ] Notfallzugang (`notfall-admin`) auf dem Testserver ausprobiert.
- [ ] Testdaten entfernen (Entwürfe löschen; versiegelte Releases bleiben im Archiv, deshalb besser einen eigenen Testkunden anlegen oder einen Testserver nutzen).

## 12. Betrieb im Alltag

| Wann | Was |
|---|---|
| täglich | Sicherung erfolgreich? Dienst und Zertifikat in der Überwachung grün? |
| monatlich | Updates des Betriebssystems, neue Version von Release Master prüfen, Benutzer und Rollen prüfen (Austritte), Plattenplatz |
| vierteljährlich | Audit-Kette prüfen, Prüfer-Links und Admin-Rollen durchsehen, Freeze-Fenster fürs nächste Quartal eintragen |
| jährlich | Wiederherstellung üben, Zertifikat und OIDC-Secret erneuern, Rechte und Notfallzugang prüfen, Compliance-Zuordnung (ISO 27001, FINMA) mit der Compliance-Stelle bestätigen |

## 13. Was Firmen oft vergessen

- Wer ersetzt die Administratoren in den Ferien? Mindestens zwei Personen mit Zugang zu Server und Passwort-Tresor.
- Das Passwort der verschlüsselten Sicherung und die Zugangsdaten des Notfallkontos liegen nur im Tresor, nicht beim Server.
- Zertifikat, OIDC-Secret, API-Schlüssel und Tokens (Ticket-System), Schlüssel der KI-Konten: Ablaufdaten kennen, Erneuerung planen.
- Externe Empfänger (Kunden) erreichen die Links nur, wenn Netz und Name von aussen funktionieren; sonst im Test auffällig spät.
- Die Prüfsumme der Installer und die Herkunft: Installer nur aus der eigenen, geprüften Quelle verteilen.
- Der Datenordner gehört zur Sicherungs- und zur Löschvorgabe der Firma (Archivdauer, Löschkonzept bei Kundenende).
- Verträge: Dienstleistungsvertrag mit dem Kunden (wer sieht welche Release Notes), Auftragsbearbeitung, falls ein KI-Anbieter genutzt wird.
- Dokumentation der Konfiguration (Port, Name, Auth-Art, Admin-Gruppe, Anbindungen) in Ihrer CMDB.
- Ein Testserver für Updates und Wiederherstellungsübungen.
- Schulung der Rollen (Autor, Prüfer, Freigeber), die In-App-Anleitung genügt für den Einstieg.
- Ausstiegsplan: Sicherung ist eine Datei; für Revisionen das Nachweis-Paket (ZIP) und die PDF/A-Fassungen aufbewahren.
