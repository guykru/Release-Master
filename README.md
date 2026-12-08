<img src="docs/logo.svg" width="72" alt="Logo von Release Master: Schild mit Zeitleiste">

# Release Master

Web-Tool für Release Notes, das autonom beim Kunden läuft: ein Dienst mit lokaler Datenbank, bedient im
Browser von mehreren Personen gleichzeitig. Für Windows und macOS. Gedacht für IT-Dienstleister mit
ISO 27001 und Bankkunden unter FINMA: Audit-Trail, Vier-Augen-Freigabe und versiegelte Fassungen.

![Board mit Risiko-Ampel, Vollständigkeit und Kommentaren](docs/screenshots/board.png)

Die Bilder erzeugt der Bau auf GitHub bei jedem Stand neu aus der laufenden Anwendung
(`tools/screenshots.js`).

## Was die App kann

| | |
|---|---|
| **Übersicht und Zeitleiste** | Alle Releases mit Status, Risiko und Vollständigkeit; pro Kunde in zeitlicher Folge. |
| **Board** | Einträge wandern von Entwurf über In Prüfung nach Freigegeben. Jede Karte zeigt Risiko, Vollständigkeit, Kommentare und wer gerade daran arbeitet. |
| **Risiko-Ampel** | Aus Auswirkung, Unterbrechung und Rollback berechnet: Niedrig, Mittel oder Hoch. |
| **Vollständigkeits-Check** | Heat-Ticket, Testnachweis, verantwortliche Person und Rollback. Fehlt etwas, ist die Freigabe gesperrt. |
| **Vier-Augen-Freigabe** | Wer an einem Release mitgeschrieben hat, kann es nicht freigeben, auch nicht als Administrator. Ein Administrator kann unter Einstellungen > Freigabe Ausnahmen zulassen: «Streng» (Standard), «Mit Begründung» oder «Aus». Jede Ausnahme steht im Audit-Trail und im versiegelten Dokument; eine Lockerung braucht die Bestätigung einer zweiten administrierenden Person. |
| **Versiegeltes Archiv** | Die Freigabe friert die Fassung ein und versiegelt sie mit SHA-256, verkettet mit der vorherigen. «Prüfen» rechnet nach. Download als PDF/A (PDFsharp, Schrift DejaVu Sans eingebettet) oder HTML. |
| **Release-Diff** | Was sich gegenüber der letzten Freigabe oder dem letzten Release des Kunden geändert hat. |
| **Zielgruppen** | IT-Fassung, Fachfassung für die Bank und Management-Kurzfassung aus demselben Board, druckbar als PDF. |
| **Import-Vorschau** | Word (.docx), Excel (.xlsx) und CSV werden auf dem Server ausgelesen. Jeder erkannte Eintrag erhält eine Ampel für die Sicherheit der Erkennung. |
| **Kommentare** | Direkt am Eintrag, mit `@Benutzername`. |
| **Mehrbenutzer** | Anmeldung wahlweise per Windows (Active Directory), SSO (Entra ID oder anderer OpenID-Connect-Anbieter) oder eigenen Benutzern. Rollen Leser, Autor, Prüfer, Freigeber, Administrator. Gleichzeitiges Bearbeiten ohne Überschreiben (Sperre und Revisionen). |
| **Einstellungen** | Zahnrad oben rechts: Benutzer und Rollen, Anmeldung, Zertifikate, Heat-Anbindung, Import, Archiv, Datenbank und Sicherung. |
| **Sicherung und Wiederherstellung** | Sicherung herunterladen oder jede Nacht automatisch in einen Ordner, wahlweise mit Passwort verschlüsselt (AES-256). Wiederherstellen mit Vorschau, Prüfung des Audit-Trails und automatischer Sicherheitskopie. Umzug auf einen neuen Server im Browser oder per Kommandozeile. |
| **Anleitung** | Info-Knopf oben rechts. |

<table>
<tr><td><img src="docs/screenshots/eintrag.png" alt="Eintrag mit Risikobewertung, Vollständigkeit und Kommentaren"></td>
<td><img src="docs/screenshots/vollstaendigkeit.png" alt="Vollständigkeits-Check vor der Freigabe"></td></tr>
<tr><td><img src="docs/screenshots/diff.png" alt="Release-Diff"></td>
<td><img src="docs/screenshots/zielgruppen.png" alt="Management-Kurzfassung"></td></tr>
<tr><td><img src="docs/screenshots/import.png" alt="Import-Vorschau mit Ampel"></td>
<td><img src="docs/screenshots/archiv.png" alt="Versiegeltes Archiv"></td></tr>
<tr><td><img src="docs/screenshots/uebersicht.png" alt="Übersicht"></td>
<td><img src="docs/screenshots/zeitleiste.png" alt="Zeitleiste pro Kunde"></td></tr>
<tr><td><img src="docs/screenshots/benutzer.png" alt="Benutzer und Rollen"></td>
<td><img src="docs/screenshots/einstellungen.png" alt="Anmeldeart wählen"></td></tr>
<tr><td><img src="docs/screenshots/anleitung.png" alt="Anleitung"></td>
<td><img src="docs/screenshots/ersteinrichtung.png" alt="Ersteinrichtung"></td></tr>
<tr><td><img src="docs/screenshots/sicherung.png" alt="Automatische Sicherung"></td>
<td><img src="docs/screenshots/wiederherstellen.png" alt="Wiederherstellen mit Vorschau"></td></tr>
<tr><td><img src="docs/screenshots/freigaberegel.png" alt="Einstellung der Freigaberegel"></td><td></td></tr>
</table>

## Noch nicht enthalten

- PDF-Import und der Abgleich mit Heat selbst (die Einstellungen sind da).
- Zweiter Faktor für eigene Benutzer.

## Installieren

Die Installer liegen auf GitHub unter Actions im letzten Lauf «Build Installer» auf `main` als Artefakte.
Jeder Lauf installiert alle Pakete testweise: das Windows-MSI als Einzelplatz und als Server, die beiden
macOS-Pakete auf Apple Silicon und auf Intel. Geprüft werden jeweils Dienst, Anmeldung, Update auf eine höhere
Version mit Datenerhalt, Sicherung, Deinstallation (Daten bleiben) und Neuinstallation (Daten wieder da).

**Windows:** MSI ausführen (Administratorrechte nötig). Das Setup bringt alles mit: .NET-Laufzeit,
Webserver und Datenbank. IIS, SQL Server oder eine eigene .NET-Installation braucht es nicht. Im Setup
wählt man:

- **Einzelplatz:** nur auf diesem Computer, danach öffnet sich http://localhost:5080.
- **Server:** mehrere Personen arbeiten über den Browser. Abgefragt werden Adresse (DNS-Name), Port
  (Standard 443), HTTPS-Zertifikat, Anmeldeart (Windows/Active Directory, SSO über Entra ID oder OIDC,
  eigene Benutzer) und die Administratoren. Die Firewallregel wird automatisch angelegt.

Daten und Konfiguration liegen in `C:\ProgramData\ReleaseMaster` und bleiben beim Deinstallieren erhalten.

### Installation auf einem Server

Mit Dialog: MSI starten und «Server» wählen. Ohne Dialog, etwa für die Softwareverteilung:

```
msiexec /i ReleaseMaster.msi /qn MODE=Server PORT=443 HOSTNAME=releases.bank.local ^
  CERT_THUMBPRINT=<Fingerabdruck> AUTH=Windows ADMIN_GROUP=RM-Admins
```

| Eigenschaft | Bedeutung |
| --- | --- |
| `MODE` | `Desktop` oder `Server` |
| `PORT` | Standard 5080 (Einzelplatz) bzw. 443 (Server) |
| `HOSTNAME` | DNS-Name, unter dem der Server erreichbar ist |
| `CERT_THUMBPRINT` | Zertifikat aus «Lokaler Computer\Eigene Zertifikate» mit privatem Schlüssel |
| `AUTH` | `Windows`, `Oidc` oder `Local` |
| `ADMIN_GROUP` | AD-Gruppe der Administratoren (Pflicht bei `Windows` auf einem Server) |
| `INITIAL_ADMIN` | erster Administrator bei `Local` oder `Oidc` (optional, sonst Ersteinrichtung im Browser) |

Eine PFX-Datei statt eines Zertifikats aus dem Speicher wird nach der Installation mit
`ReleaseMaster.exe configure --cert-path <Datei> --cert-password <Passwort>` hinterlegt, damit das Passwort
nicht in Installationsprotokollen landet. Ohne Zertifikat erzeugt das Setup ein selbstsigniertes; Browser warnen dann, bis ein echtes hinterlegt ist.
Ein Update oder eine Reparatur ohne Angaben ändert die Einrichtung nicht, auch nicht die Firewallregel.
Scheitert die Installation, etwa weil der Port belegt ist, wird die vorherige Einrichtung wiederhergestellt.
Bricht das Setup ab, steht der Grund in `C:\ProgramData\ReleaseMaster\setup.log`.

Ein Server ist über HTTPS im Netz erreichbar. Alle Schnittstellen ausser der Anmeldung verlangen eine
Sitzung; ohne lesbares Zertifikat fällt der Dienst auf `http://127.0.0.1:5080` zurück und schreibt den Grund
ins Ereignisprotokoll.

**macOS:** Paket für den eigenen Prozessor wählen (`osx-arm64` für Apple Silicon, `osx-x64` für Intel),
installieren. Der Dienst läuft danach im Hintergrund. In «Programme» liegen zwei Programme:

- **Release Master** öffnet die Oberfläche im Browser (http://localhost:5080).
- **Release Master deinstallieren** entfernt Dienst und Programme. Die Daten bleiben erhalten, ausser man
  wählt «Alles löschen». Ein Ziehen in den Papierkorb genügt nicht, weil macOS dabei den Hintergrunddienst
  nicht beendet.

Im Terminal geht das Deinstallieren mit `sudo /usr/local/lib/releasemaster/uninstall.sh` (mit `--purge`
werden auch die Daten gelöscht). Daten liegen in `/Library/Application Support/ReleaseMaster`.

Solange keine Zertifikate hinterlegt sind, sind die Installer unsigniert und beide Systeme warnen beim
Öffnen. Was zu hinterlegen ist, steht in [docs/SIGNIERUNG.md](docs/SIGNIERUNG.md).

## Erster Start

Mit eigenen Benutzern (Vorgabe) führt die App beim ersten Aufruf durch die **Ersteinrichtung** und legt
den ersten Administrator an. Auf dem Server selbst geht das direkt; von einem anderen Rechner aus braucht
es den Code aus der Datei `ersteinrichtung.txt` im Datenverzeichnis (er steht auch im Protokoll des
Dienstes). Danach unter Einstellungen weitere Benutzer anlegen.

Solange es nur einen Administrator gibt, gelten neue Rollen sofort. Sobald es einen zweiten gibt, wird
eine neue Freigeber- oder Administratorrolle erst wirksam, wenn eine andere administrierende Person sie
bestätigt.

## Anmeldung einstellen

Die Anmeldeart steht in `Auth:Mode` (Konfigurationsdatei des Setups oder Umgebungsvariable `Auth__Mode`)
und lässt sich unter Einstellungen › Anmeldung ändern. Ein Wechsel gilt nach einem Neustart des Dienstes.

| `Auth:Mode` | Weitere Schlüssel |
|---|---|
| `Local` (Vorgabe) | `Auth:InitialAdmin`: Benutzername des ersten Administrators (optional) |
| `Windows` | `Auth:AdminGroup`: AD-Gruppe, deren Mitglieder Administrator sind. Alle anderen werden bei der ersten Anmeldung als Leser angelegt. |
| `Oidc` | `Auth:Oidc:Authority`, `Auth:Oidc:ClientId`, `Auth:Oidc:ClientSecret`; Rückruf-Adresse `/signin-oidc`. `Auth:InitialAdmin` wird Administrator. |

## Betrieb

- Die Einrichtung steht in `config.json` im Datenverzeichnis. Ändern lässt sie sich mit einer neuen
  Installation oder mit `ReleaseMaster.exe configure --mode Server --port 443 …` (gleiche Angaben wie
  oben, als `--mode`, `--port`, `--host`, `--cert-thumbprint`, `--cert-path`, `--cert-password`, `--auth`,
  `--admin-group`, `--initial-admin`), danach den Dienst neu starten. Was in der App unter Einstellungen
  geändert wird, hat Vorrang vor der Datei.
- Der Dienst nimmt nur Anfragen an die eingerichteten Namen an (`AllowedHosts`), im Einzelplatzbetrieb
  nur `localhost`, `127.0.0.1` und `[::1]`.
- Alle Schnittstellen ausser `/api/health`, `/api/auth/*` und `/api/setup` verlangen eine Anmeldung.
- Das Datenverzeichnis ist nur für den Dienst und Administratoren zugänglich. Es enthält die Datenbank,
  `config.json`, die Schlüssel für die Anmelde-Cookies (`keys`) und bis zur Ersteinrichtung
  `ersteinrichtung.txt`.
- Der Audit-Trail und die versiegelten Fassungen lassen sich nur ergänzen. `GET /api/audit/verify` und
  «Prüfen» im Archiv rechnen die Ketten nach.

## Daten sichern und umziehen

Die Daten bleiben bei Update, Reparatur, Deinstallation und Neuinstallation erhalten: Sie liegen im
Datenverzeichnis (`C:\ProgramData\ReleaseMaster`, auf dem Mac `/Library/Application Support/ReleaseMaster`),
nicht im Programmordner. Gelöscht werden sie nur von Hand, auf dem Mac mit `uninstall.sh --purge`.

- **Sicherung herunterladen:** Einstellungen › Datenbank und Sicherung › Jetzt sichern. Ergibt eine Datei
  `.rmbackup` mit Datenbank (Releases, Einträge, Kommentare, Siegel, Benutzer, Einstellungen, Audit-Trail) und
  der Anmeldeeinrichtung aus `config.json`. Mit Passwort (mindestens 12 Zeichen) ist sie mit AES-256-GCM
  verschlüsselt; ohne Passwort kann sie jede Person lesen, die eine Kopie hat. Bei OIDC enthält sie das
  Client-Secret, deshalb dort immer mit Passwort sichern.
- **Automatisch:** Reiter «Automatisch»: Zielordner (lokal oder `\\server\freigabe`), Uhrzeit, Anzahl Stände,
  mit oder ohne Passwort. Jede Sicherung wird nach dem Schreiben geprüft. Der Dienst schreibt mit seinem Konto,
  auf einer Freigabe braucht deshalb das Computerkonto (`DOMÄNE\SERVER$`) Schreibrechte. Gelöscht werden nur
  ältere Dateien `ReleaseMaster_*.rmbackup`. Fehler stehen in der Liste und im Ereignisprotokoll.
- **Wiederherstellen:** Reiter «Wiederherstellen»: Datei und Passwort, Vorschau (Datum, Server, Version,
  Anzahl Releases und Benutzer, Audit-Trail geprüft), Bestätigung mit `WIEDERHERSTELLEN`. Vorher wird der
  jetzige Stand nach `backups\Vor-Wiederherstellung_….rmbackup` im Datenverzeichnis gesichert (die letzten 5
  bleiben). Sicherungen aus älteren Versionen werden angepasst, aus neueren abgelehnt.
- **Umzug:** Auf dem neuen Server installieren, dann auf der Ersteinrichtungsseite «Aus Sicherung übernehmen»
  oder als Administrator auf der Kommandozeile:

  ```
  ReleaseMaster.exe restore D:\Umzug\ReleaseMaster.rmbackup [--password-file pw.txt] [--yes]
  ReleaseMaster.exe backup  D:\Umzug\ReleaseMaster.rmbackup  --password-file pw.txt | --no-password
  ```

  Das Passwort kann auch in der Umgebungsvariable `RM_BACKUP_PASSWORD` stehen. Vor `restore` den Dienst
  anhalten und danach wieder starten. Nicht mit umziehen: HTTPS-Zertifikat, Servername, Port, angemeldete
  Sitzungen und das gespeicherte Passwort der automatischen Sicherung (auf dem neuen Server neu eingeben).

## Aufbau

- `src/ReleaseMaster`: Dienst (.NET 8, ASP.NET Core, SQLite).
  - `Auth/`: Anmeldung, Rollen, Passwörter. `Domain/`: Risiko, Vollständigkeit, Siegel, Diff, Import.
  - `Backup/`: Sicherungsdatei, Sichern und Wiederherstellen, automatische Sicherung, Kommandozeile.
  - `Api/`: Schnittstellen nach Bereich. `wwwroot/`: Oberfläche (eine Seite, ohne eingebetteten Code).
- `tests/ReleaseMaster.Tests`: automatische Tests für Schnittstelle, Rechte, Audit-Trail, Siegel und Import.
- `installer/Package.wxs`: Windows-MSI (WiX 5). `installer/macos`: macOS-Paket (launchd).
- `tools/pdfa-beispiel.sh`: legt eine freigegebene Fassung an und lädt sie als PDF/A; der Bau prüft sie
  mit veraPDF.
- `.github/workflows/build.yml`: testet, prüft das PDF/A mit veraPDF, baut beide Installer, signiert (falls eingerichtet), installiert
  testweise, prüft den Dienst und aktualisiert die Bilder.
- `docs/superpowers/`: Spezifikation und Umsetzungsplan.

## Lokal starten und testen

```
dotnet run --project src/ReleaseMaster
dotnet test tests/ReleaseMaster.Tests
```

## Logo

Das Zeichen ist ein Schild mit einer Zeitleiste: frühere Versionen und die aktuelle, freigegebene Fassung.
Alle Logo-Dateien (SVG für App und README, Favicon, Windows-Symbol `installer/icons/ReleaseMaster.ico`
für Programm und Setup, macOS-Symbol `installer/icons/ReleaseMaster.icns`) entstehen aus
`tools/logo/logo.py`. Nach einer Änderung dort `python3 tools/logo/logo.py` ausführen (braucht Pillow und
Node mit Playwright) und alle erzeugten Dateien einchecken.
