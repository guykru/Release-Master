# Sicherung und Wiederherstellung – Design

Stand 08.12.2026. Freigegeben von Guy (Mockup Artboard 19 «Datenbank und Sicherung», Entscheid «Ja, so bauen»,
Ergänzung «Wahl ob mit oder ohne Passwort»).

## Warum

Die Daten (Releases, Einträge, Kommentare, Benutzer, Siegel, Audit-Trail, Einstellungen) sollen Update,
Deinstallation und Neuinstallation überstehen, und Administratoren sollen sie sichern, zurückholen und auf einen
neuen Server mitnehmen können. Zielkunden sind ISO-27001-Dienstleister und Banken unter FINMA: Sicherungen müssen
nachvollziehbar (Audit), prüfbar und gegen Mitlesen geschützt sein können.

## Ziele

1. **Manuell:** Administrator lädt eine Sicherungsdatei herunter, wahlweise mit Passwort verschlüsselt.
2. **Automatisch:** täglich zu einer Uhrzeit in einen Ordner (lokal oder UNC), mit Anzahl Stände, wahlweise
   verschlüsselt. Status der letzten Läufe sichtbar.
3. **Wiederherstellen:** Datei hochladen, Vorschau (Datum, Server, Version, Anzahl Releases und Benutzer,
   Audit-Kette geprüft), Bestätigung durch Eintippen von `WIEDERHERSTELLEN`. Vorher automatische Sicherheitskopie.
4. **Umzug:** Sicherung auf dem alten Server, Installation auf dem neuen, dort wiederherstellen: im Browser bei der
   Ersteinrichtung oder per Kommandozeile `ReleaseMaster restore <Datei>`.
5. Daten bleiben bei Update, Reparatur, Deinstallation und Neuinstallation erhalten (heute schon so: Datenverzeichnis
   ausserhalb des Programmordners, Deinstallation entfernt es nicht; macOS nur mit `--purge`). Das wird in README und
   Oberfläche gesagt und in CI weiter geprüft.

## Nicht-Ziele

- Keine inkrementellen Sicherungen, kein Versand an Cloud-Speicher, keine Sicherung einzelner Releases.
- Kein Zusammenführen: Wiederherstellen ersetzt den ganzen Stand.
- Keine Sicherung von Maschinenteilen: DataProtection-Schlüssel (`keys/`), HTTPS-Zertifikat, `selfsigned.pfx`,
  Servername, Port, `setup.log`, `ersteinrichtung.txt`.

## Anti-Ziele

- Eine Wiederherstellung darf Hash-Ketten (Audit, Siegel) nie brechen: die Datenbank wird als Ganzes ersetzt,
  nie zeilenweise eingespielt.
- Eine fehlerhafte oder falsche Datei darf den laufenden Stand nicht beschädigen: alles wird vorher in einer
  Kopie geprüft.
- Kein Weg, ohne Administratorrechte (bzw. ohne Ersteinrichtungs-Berechtigung) Daten zu lesen oder zu ersetzen.

## Ansätze

| Ansatz | Bewertung |
|---|---|
| **A: Eine Datei `.rmbackup` = ZIP (Manifest, Datenbank-Schnappschuss, Einstellungsauszug), optional als Ganzes verschlüsselt; Wiederherstellen über die SQLite-Backup-API im laufenden Dienst** | Gewählt. Eine Datei, die man herunterladen, ablegen und umziehen kann; kein Dienst-Neustart nötig, weil alle Zugriffe über `Db` laufen. |
| B: Datenverzeichnis als Ganzes kopieren (Datei-Kopie) | Kopiert DPAPI-gebundene Schlüssel mit, die auf einem neuen Server unlesbar sind; Kopie einer offenen SQLite-Datei kann inkonsistent sein. |
| C: Export als JSON und Neuaufbau | Bricht Hash-Ketten bzw. müsste sie nachrechnen; viel mehr Code für dasselbe. |

## Dateiformat

```
Unverschlüsselt:  "RMBK" 0x01 0x00 | ZIP
Verschlüsselt:    "RMBK" 0x01 0x01 | Salz(16) | Iterationen(int32 LE) | Basis-Nonce(12) | Blöcke
Block:            Länge(int32 LE) | Chiffretext | Tag(16)
```

- Schlüssel: PBKDF2-HMAC-SHA256, 600 000 Iterationen, 32 Byte. Verschlüsselung AES-256-GCM in Blöcken zu 1 MiB.
  Nonce = Basis-Nonce XOR Blocknummer (die letzten 8 Byte), AAD = Kopf + Blocknummer + Kennzeichen «letzter Block»,
  damit Vertauschen, Weglassen und Abschneiden auffallen.
- ZIP-Inhalt:
  - `manifest.json`: `format` 1, `createdUtc`, `machine`, `appVersion`, `schemaVersion`, `releases`, `users`,
    `auditEntries`, `dbSha256`.
  - `releasemaster.db`: Schnappschuss per `VACUUM INTO` (konsistent, auch während Schreibzugriffen).
  - `settings.json`: aus `config.json` nur die Schlüssel `Auth:*` (inkl. `Auth:Oidc:ClientSecret`) und `General:*`.
    Klartext innerhalb der Datei; deshalb empfiehlt die Oberfläche das Passwort, besonders bei OIDC.
- Passwort: mindestens 12 Zeichen, wenn gesetzt. Ohne Passwort: Warnhinweis in Oberfläche und Audit-Eintrag
  «unverschlüsselt».
- Dateiname: `ReleaseMaster_<Servername>_yyyy-MM-dd_HHmm.rmbackup` (lokale Zeit des Servers). Der Servername verhindert, dass zwei Server im selben Ordner sich gegenseitig überschreiben oder wegräumen.

## Prüfung einer Datei (vor jeder Wiederherstellung und nach jeder automatischen Sicherung)

1. Kopf lesen, ggf. entschlüsseln (falsches Passwort → klare Meldung, nichts verändert).
2. Datenbank in ein temporäres Verzeichnis unter dem Datenverzeichnis entpacken, SHA-256 gegen Manifest.
3. `PRAGMA integrity_check` = ok.
4. `user_version` > aktuelle Schemaversion → ablehnen: «Sicherung aus neuerer Version, zuerst Release Master
   aktualisieren». Kleiner → Migration (`Db.Init`) an der Kopie.
5. Audit-Kette und Kette der versiegelten Fassungen der Kopie prüfen. Gebrochene Kette → nicht wiederherstellen, mit Angabe des Eintrags.
5a. Aufbau prüfen: Tabellen, Indizes und Trigger müssen genau denen entsprechen, die diese Version selbst anlegt (Trigger wörtlich). Zusätzliche oder fehlende Objekte → ablehnen. Entpacken höchstens 8 GB, `trusted_schema = OFF`.
6. Vorschau-Werte aus der Kopie.

## Wiederherstellen

Zweistufig über ein Token: `POST /api/backup/restore/check` (Passwort im Kopf `X-Backup-Password`, nie in der Adresse) lädt hoch, prüft, legt die geprüfte Kopie ab und gibt
Vorschau + Token (gültig 15 Minuten, einmal verwendbar; nur eine geprüfte Kopie zur Zeit, die vorherige wird verworfen). Entschlüsselte Kopien werden bei Ablauf, Fehler und Start des Dienstes entfernt. `POST /api/backup/restore` mit Token und
`confirm = "WIEDERHERSTELLEN"`:

1. Sicherheitskopie des aktuellen Stands nach `Datenverzeichnis/backups/Vor-Wiederherstellung_….rmbackup`
   (unverschlüsselt, liegt im geschützten Datenverzeichnis; die letzten 5 bleiben).
2. Unter der Sperre von `Db`: SQLite-Backup-API von der geprüften Kopie in die Live-Datenbank.
3. Einstellungsauszug in `config.json` übernehmen (nur `Auth:*`, `General:*`; Netzwerk/Zertifikat bleiben).
4. Audit-Eintrag in der wiederhergestellten Datenbank: «Sicherung wiederhergestellt», mit Datum der Sicherung,
   Server, Benutzer und Name der Sicherheitskopie.
5. Antwort `restartNeeded`, wenn sich `Auth:Mode` dadurch ändert (Anmeldeart wird beim Start gewählt).

Sitzungen bleiben formal gültig, aber die Rollen werden bei jeder Anfrage aus der Datenbank geladen; wer im
wiederhergestellten Stand nicht oder ohne Rechte existiert, hat sofort keinen Zugriff mehr. (Abweichung vom Mockup:
kein Ausfall von einer Minute, keine erzwungene Abmeldung.)

**Ersteinrichtung:** solange bei eigenen Benutzern noch niemand eingerichtet ist, darf auch ohne Anmeldung
wiederhergestellt werden, unter denselben Bedingungen wie `/api/setup` (vom Server selbst oder mit dem Code aus
`ersteinrichtung.txt`). Bei Windows/OIDC: nach der ersten Anmeldung als Administrator unter Einstellungen.

**Kommandozeile:** `ReleaseMaster restore <Datei> [--password-file <Datei>]` und `ReleaseMaster backup <Datei>
[--password-file <Datei>]`. Passwort sonst aus Umgebungsvariable `RM_BACKUP_PASSWORD` oder Eingabeaufforderung.
`restore` verlangt die Eingabe `WIEDERHERSTELLEN` oder `--yes`. Danach Hinweis, den Dienst neu zu starten.

## Automatische Sicherung

- Einstellungen in der Tabelle `settings`: `Backup:Enabled` (true/false), `Backup:Folder`, `Backup:Time` (HH:mm,
  Vorgabe 02:00), `Backup:Keep` (1–365, Vorgabe 30), `Backup:Encrypt` (true/false). Passwort als
  `Backup:Password` mit ASP.NET DataProtection geschützt gespeichert (maschinengebunden), wird nie ausgeliefert.
- Hintergrunddienst prüft jede Minute; läuft einmal pro Tag nach der Uhrzeit (letzter Erfolg in `meta`).
- Ablauf: Datei als `.tmp` schreiben, prüfen (Schritte 1–3 oben), umbenennen, dann Stände über der Anzahl löschen –
  nur Dateien nach dem Muster `ReleaseMaster_*.rmbackup` in diesem Ordner.
- Jeder Lauf: Eintrag in Tabelle `backup_runs` (Zeit, Datei, Grösse, ok, Meldung); die letzten 100 bleiben, 30 werden angezeigt.
  Fehler zusätzlich ins Log (Windows-Ereignisprotokoll über den Dienst-Logger) und als Hinweis für Administratoren.
- «Ordner prüfen»: schreibt und löscht eine Testdatei, meldet Fehler im Klartext. «Jetzt sichern»: sofortiger Lauf.

## Oberfläche

Neuer Bereich «Datenbank und Sicherung» in den Einstellungen (nur Administrator), wie Artboard 19:
Hinweisbox «Ihre Daten bleiben erhalten», Reiter «Jetzt sichern», «Automatisch», «Wiederherstellen» (3 Schritte),
«Umzug». Abweichung vom Mockup: kein Kästchen «PDF/A-Dateien mitsichern», weil PDF/A aus den Siegeln in der
Datenbank erzeugt wird und damit immer enthalten ist. Passwortfeld mit Schalter «Mit Passwort verschlüsseln»
(Vorgabe an). Die Ersteinrichtungsseite bekommt den Link «Aus Sicherung übernehmen».

## API (alle Administrator, ausser wo vermerkt)

| Methode | Pfad | Zweck |
|---|---|---|
| POST | `/api/backup/download` | `{password?}` → Datei als Download |
| GET | `/api/backup/settings` | Einstellungen (ohne Passwort, `hasPassword`) und letzte Läufe |
| PUT | `/api/backup/settings` | speichern; Passwort nur wenn mitgegeben |
| POST | `/api/backup/test-folder` | Ordner prüfen |
| POST | `/api/backup/run` | jetzt sichern |
| POST | `/api/backup/restore/check` (Body = Datei, Kopf `X-Backup-Password`, bei Ersteinrichtung `X-Setup-Code`) | prüfen, Vorschau + Token; auch Ersteinrichtung |
| POST | `/api/backup/restore` | `{token, confirm}`; auch Ersteinrichtung |

Upload-Grenze für Wiederherstellung: 2 GB, gestreamt in eine temporäre Datei.

## Schema

Tabelle `backup_runs(id, ts, file, size, ok, message)`, angelegt mit `CREATE TABLE IF NOT EXISTS` unabhängig von der
Schemaversion (abgestimmt mit dem Design-Thread, der die Version 3 belegt).

## Den Builder überlassen

Interne Klassenaufteilung, Texte der Fehlermeldungen im Detail, Gestaltung im bestehenden Stil von `app.css`.
