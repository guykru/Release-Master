# Eigenes Dienstkonto – Umsetzungsplan

> Konzept (von Guy am 8.12.2026 freigegeben): https://claude.ai/artifact/SYhUNVwoire7GQg9inmV4R
> Entscheide: Standard ist das virtuelle Konto `NT SERVICE\ReleaseMaster`, gMSA erst auf Kundenwunsch.
> Sicherungen auf Netzlaufwerke laufen über das Computerkonto (`DOMÄNE\SERVER$`), das gehört in die Anleitung.

**Ziel:** Der Dienst läuft nicht mehr als LocalSystem/root. Privilegiert ist nur noch ein kleiner Update-Helfer.

## Globale Regeln
- Der Helfer ist dieselbe Programmdatei (`ReleaseMaster updater`), keine zweite Datei zum Bauen und Signieren.
- Der Helfer vertraut nichts, was der Dienst schreiben kann: Auftrag enthält nur Dateiname, Signatur und Benutzer;
  Setup wird in einen privaten Ordner kopiert und dort erneut geprüft (eingebaute Schlüssel + `config.json`).
- Der Helfer schreibt nie in Ordner, die der Dienst schreiben kann (Schutz gegen Links/Junctions).
- Rechte werden beim Umzug nur ergänzt, nie entzogen; ein Abbruch oder eine ältere Version läuft weiter.
- Abweichung vom Konzept: Der Dienst lädt wie bisher herunter (nötig für das Update per Datei ohne Internet);
  Sicherheit unverändert, weil der Helfer die eigene Kopie prüft.

## Paket 1: Update-Helfer (PR 1)
1. `Update/UpdateHelper.cs`: `UpdateOrder`, `UpdateHelperPaths` (Auftrag `<Daten>/update-auftrag/auftrag.json`,
   privater Ordner `ProgramData\ReleaseMaster-Update` bzw. `/Library/Application Support/ReleaseMaster-Update`
   mit `work` (nur Helfer) und `status` (Protokoll + `.exit`, für den Dienst lesbar)), `UpdateHelper.Run()`.
   Tests: gültiger Auftrag installiert; veränderte Datei, falsche Plattform, ältere Version, Link statt Datei,
   zu grosser Auftrag werden abgelehnt und als `.exit` ≠ 0 gemeldet; Auftrag ist danach immer weg.
2. `IUpdateLauncher`: `LogPath(version)` + `Launch(setup, sig, user)`; `HelperLauncher` legt den Auftrag atomar ab
   und startet unter Windows den Dienst `ReleaseMasterUpdate`; macOS startet launchd über `QueueDirectories`.
3. Installer: zweiter Windows-Dienst (LocalSystem, Start bei Bedarf), macOS LaunchDaemon `ch.releasemaster.updater`.
4. CI: Update-Tests prüfen das Protokoll im Status-Ordner.

## Paket 2: Windows unter `NT SERVICE\ReleaseMaster` (PR 2)
1. `Setup/ServiceAccount.cs`: SID des virtuellen Kontos berechnen (Test mit TrustedInstaller).
2. `DataDir.EnsureProtected` (nur mit Adminrechten): Dienstkonto «Ändern», `config.json` nur lesbar; ohne
   Adminrechte nichts ändern.
3. `config.app.json`: Wiederherstellen schreibt Auth/General dorthin; geladen nach `config.json`; Setup mit
   Anmeldeangaben entfernt die überholten Abschnitte.
4. Befehl `dienstkonto` (MSI, nach InstallServices): Rechte Datenordner, Status-Ordner, Zertifikatsschlüssel,
   lokaler Sicherungsordner, Startrecht auf den Helfer-Dienst, Ereignisquelle.
5. Helfer-Auftrag «Zertifikat»: Leserecht für das eingetragene Zertifikat nachtragen und Dienst neu starten.
6. MSI: `Account="NT SERVICE\ReleaseMaster"`; CI prüft Konto, Rechte und Update.

## Paket 3: macOS unter `_releasemaster` (PR 3)
1. postinstall: Benutzer/Gruppe anlegen (freie ID < 500, versteckt, ohne Shell), Daten und Protokoll übergeben,
   `UserName`/`GroupName` im LaunchDaemon.
2. Befehle mit `sudo` (notfall-admin, backup, restore, configure) geben den Datenordner danach zurück.
3. uninstall.sh: Helfer entfernen, Benutzer mit `--purge` löschen. CI prüft Konto, Port 443 und Update.
