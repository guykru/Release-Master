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

**Windows:** MSI ausführen (Administratorrechte nötig), dann http://localhost:5080 öffnen.
Daten liegen in `C:\ProgramData\ReleaseMaster`.

**macOS:** Paket für den eigenen Prozessor wählen (`osx-arm64` für Apple Silicon, `osx-x64` für Intel),
installieren, dann http://localhost:5080 öffnen. Daten liegen in
`/Library/Application Support/ReleaseMaster`.

Solange keine Zertifikate hinterlegt sind, sind die Installer unsigniert und beide Systeme warnen beim
Öffnen. Was zu hinterlegen ist, steht in [docs/SIGNIERUNG.md](docs/SIGNIERUNG.md).

## Betrieb

- Der Dienst nimmt nur Anfragen an `localhost`, `127.0.0.1` und `[::1]` an. Für den Serverbetrieb müssen
  `Urls` und `AllowedHosts` (Namen mit `;` getrennt) gesetzt werden, zum Beispiel als Umgebungsvariablen
  des Dienstes. Solange es keine Anmeldung gibt, ist davon abzuraten.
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
