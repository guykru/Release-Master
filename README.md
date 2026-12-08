# Release Master

Web-Tool für Release Notes, das autonom beim Kunden läuft: ein Dienst mit lokaler Datenbank, bedient im
Browser. Für Windows und macOS.

![Übersicht mit Releases und Audit-Trail](docs/screenshots/uebersicht.png)

![Einträge eines Release bearbeiten](docs/screenshots/release.png)

Die Bilder erzeugt der Bau auf GitHub bei jedem Stand neu aus der laufenden Anwendung.

## Stand

Grundgerüst. Vorhanden sind Releases anlegen, Einträge bearbeiten und ein verketteter Audit-Trail.

Noch nicht vorhanden: Anmeldung und Rollen, Freigabe im 4-Augen-Prinzip, Dokumenten-Import (Word, PDF,
Excel), Heat-Anbindung, PDF-Export. Ohne Anmeldung ist der Dienst bewusst nur lokal erreichbar.

## Installieren

Die Installer liegen auf GitHub unter Actions im letzten Lauf «Build Installer» als Artefakte.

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
| `INITIAL_ADMIN` | erster Administrator (Pflicht bei `Local`) |

Eine PFX-Datei statt eines Zertifikats aus dem Speicher wird nach der Installation mit
`ReleaseMaster.exe configure --cert-path <Datei> --cert-password <Passwort>` hinterlegt, damit das Passwort
nicht in Installationsprotokollen landet. Ohne Zertifikat erzeugt das Setup ein selbstsigniertes; Browser warnen dann, bis ein echtes hinterlegt ist.
Ein Update oder eine Reparatur ohne Angaben ändert die Einrichtung nicht, auch nicht die Firewallregel.
Scheitert die Installation, etwa weil der Port belegt ist, wird die vorherige Einrichtung wiederhergestellt.
Bricht das Setup ab, steht der Grund in `C:\ProgramData\ReleaseMaster\setup.log`.

**Wichtig:** Solange die Anmeldung noch nicht eingebaut ist, lauscht auch ein Server nur auf
`https://127.0.0.1:<Port>`. Im Netz erreichbar wird er automatisch mit der Version, welche die Anmeldung
erzwingt.

**macOS:** Paket für den eigenen Prozessor wählen (`osx-arm64` für Apple Silicon, `osx-x64` für Intel),
installieren, dann http://localhost:5080 öffnen. Daten liegen in
`/Library/Application Support/ReleaseMaster`.

Solange keine Zertifikate hinterlegt sind, sind die Installer unsigniert und beide Systeme warnen beim
Öffnen. Was zu hinterlegen ist, steht in [docs/SIGNIERUNG.md](docs/SIGNIERUNG.md).

## Betrieb

- Die Einrichtung steht in `config.json` im Datenverzeichnis. Ändern lässt sie sich mit einer neuen
  Installation oder mit `ReleaseMaster.exe configure --mode Server --port 443 …` (gleiche Angaben wie
  oben, als `--mode`, `--port`, `--host`, `--cert-thumbprint`, `--cert-path`, `--cert-password`, `--auth`,
  `--admin-group`, `--initial-admin`), danach den Dienst neu starten.
- Der Dienst nimmt nur Anfragen an die eingerichteten Namen an (`AllowedHosts`), im Einzelplatzbetrieb
  nur `localhost`, `127.0.0.1` und `[::1]`.
- Das Datenverzeichnis ist nur für den Dienst und Administratoren zugänglich.
- Der Audit-Trail lässt sich nur ergänzen. `GET /api/audit/verify` rechnet die Kette nach und meldet den
  ersten Eintrag, der nicht mehr stimmt. Abgeschnittene letzte Einträge erkennt die Prüfung nicht.

## Aufbau

- `src/ReleaseMaster`: Dienst (.NET 8, ASP.NET Core, SQLite) und Oberfläche (`wwwroot`).
- `tests/ReleaseMaster.Tests`: automatische Tests für Schnittstelle, Audit-Trail und Datenbank.
- `installer/Package.wxs`: Windows-MSI (WiX 5), installiert und startet den Dienst.
- `installer/macos`: macOS-Paket mit Hintergrunddienst (launchd).
- `.github/workflows/build.yml`: testet, baut beide Installer, signiert (falls eingerichtet), installiert
  testweise, prüft den Dienst und aktualisiert die Bilder oben.
- `tools/screenshots.js`: erzeugt die Bilder.

## Lokal starten und testen

```
dotnet run --project src/ReleaseMaster
dotnet test tests/ReleaseMaster.Tests
```
