# Release Master

Web-Tool für Release Notes, das autonom beim Kunden läuft: ein Windows-Dienst mit lokaler Datenbank,
bedient im Browser.

Stand: Grundgerüst. Vorhanden sind Releases, Einträge bearbeiten und ein verketteter Audit-Trail.
Noch nicht vorhanden: Anmeldung und Rollen, Freigabe im 4-Augen-Prinzip, Dokumenten-Import, Heat-Anbindung,
PDF-Export. Ohne Anmeldung ist der Dienst bewusst nur lokal erreichbar.

## Installieren

1. Auf GitHub unter Actions den letzten Lauf «Build Installer» öffnen und das MSI herunterladen.
2. MSI ausführen (Administratorrechte nötig).
3. Im Browser http://localhost:5080 öffnen.

Daten liegen in `C:\ProgramData\ReleaseMaster\releasemaster.db`.

## Aufbau

- `src/ReleaseMaster`: Dienst (.NET 8, ASP.NET Core, SQLite) und Oberfläche (`wwwroot`).
- `installer/Package.wxs`: MSI (WiX 5), installiert und startet den Dienst.
- `.github/workflows/build.yml`: baut, signiert (falls eingerichtet), installiert testweise und prüft den Dienst.
- `docs/SIGNIERUNG.md`: was für die Signierung zu hinterlegen ist.

## Lokal bauen

```
dotnet run --project src/ReleaseMaster
```
