# Sicherung und Wiederherstellung – Umsetzungsplan

> **For agentic workers:** REQUIRED SUB-SKILL: superpowers:executing-plans. Steps use checkbox (`- [ ]`) syntax.

**Goal:** Sichern (manuell, automatisch, verschlüsselt oder nicht), prüfen und wiederherstellen inkl. Umzug.

**Architecture:** `BackupFile` (Format, Ver-/Entschlüsselung), `Backups` (Erstellen, Prüfen, Wiederherstellen gegen
`Db`), `BackupScheduler` (BackgroundService), `BackupApi` (Endpunkte), CLI in `Program.cs`, Oberfläche in `app.js`.

**Tech Stack:** .NET 8, Microsoft.Data.Sqlite, System.IO.Compression, AES-GCM, xUnit.

**Spec:** `docs/superpowers/specs/2026-12-08-sicherung-design.md`

## Global Constraints

- PBKDF2-SHA256 600 000 Iterationen, AES-256-GCM, Blockgrösse 1 MiB, Kopf `RMBK` 0x01 0x00|0x01.
- Passwort, wenn gesetzt, mindestens 12 Zeichen. Bestätigungswort `WIEDERHERSTELLEN`.
- Dateimuster `ReleaseMaster_yyyy-MM-dd_HHmm.rmbackup`; Aufräumen nur nach diesem Muster.
- Wiederherstellung ersetzt die Datenbank als Ganzes über die SQLite-Backup-API unter der `Db`-Sperre.
- Texte Deutsch (Schweiz), «ss» statt «ß».

## Review Focus

1. Falsches Passwort / beschädigte / abgeschnittene Datei → klare Meldung, Live-Stand unverändert.
2. Sicherung aus neuerer Schemaversion → abgelehnt; ältere → migriert.
3. Gebrochene Audit-Kette in der Sicherung → abgelehnt.
4. Aufräumen löscht nie fremde Dateien im Zielordner.
5. Wiederherstellen ohne Anmeldung nur in der Ersteinrichtung und nur lokal oder mit Code.

---

### Task 1: Dateiformat `BackupFile`
**Files:** Create `src/ReleaseMaster/Backup/BackupFile.cs`; Test `tests/ReleaseMaster.Tests/BackupFileTests.cs`
- Produces: `static void Write(Stream zipContent, Stream output, string? password)`,
  `static void Read(Stream input, Stream zipOutput, string? password)` (wirft `BackupException`),
  `static bool IsEncrypted(Stream input)`.
- [ ] Tests: Rundlauf ohne/mit Passwort (3 MiB Zufallsdaten), falsches Passwort → BackupException
  «Passwort stimmt nicht», abgeschnittene Datei → BackupException, vertauschter Block → BackupException,
  fremde Datei → «keine Sicherung von Release Master», verschlüsselt ohne Passwort → «Passwort nötig».
- [ ] Implementieren, grün, Commit.

### Task 2: Erstellen und Prüfen `Backups`
**Files:** Create `src/ReleaseMaster/Backup/Backups.cs`; Modify `Db.cs` (Schema 3, `Path`, `SchemaVersion` public,
`ReplaceFrom(string path)`); Test `BackupTests.cs`
- Produces: `static void Create(Db db, string dataDir, Stream output, string? password)`,
  `static BackupPreview Check(Stream input, string? password, string workDir)` → geprüfte DB in workDir,
  `record BackupPreview(DateTime CreatedUtc, string Machine, string AppVersion, int Releases, int Users, int AuditEntries, string DbPath, Dictionary<string,string> Settings)`,
  `static string Restore(Db db, string dataDir, BackupPreview p, string user)` → Name der Sicherheitskopie.
- [ ] Tests: Create→Check zeigt Releases/Users; Restore ersetzt Daten und hängt Audit-Eintrag an, Kette bleibt ok;
  Sicherheitskopie entsteht; neuere `user_version` → abgelehnt; manipulierte Audit-Zeile → abgelehnt;
  Einstellungsauszug enthält Auth/General, nicht Https/Server; Restore übernimmt Auth in config.json, lässt Server.
- [ ] Implementieren, grün, Commit.

### Task 3: Automatisch `BackupScheduler`
**Files:** Create `src/ReleaseMaster/Backup/BackupScheduler.cs`; Test `BackupTests.cs`
- Produces: `static BackupRun RunNow(Db db, string dataDir, BackupSettings s, DateTime now)`,
  `static bool Due(BackupSettings s, DateTime now, DateTime? lastOk)`, `static void Prune(string folder, int keep)`,
  `static string? TestFolder(string folder)`.
- [ ] Tests: Due vor/nach Uhrzeit, nicht zweimal am Tag; Prune behält N neueste, lässt `fremd.txt` und
  `Anderes.rmbackup`; RunNow schreibt geprüfte Datei und Eintrag in `backup_runs`; Fehlerordner → Eintrag ok=false.
- [ ] Implementieren, grün, Commit.

### Task 4: API und Ersteinrichtung
**Files:** Create `src/ReleaseMaster/Api/BackupApi.cs`; Modify `Program.cs`; Test `BackupApiTests.cs`
- [ ] Tests (WebApplicationFactory wie ApiTests): Download als Admin, 403 als Leser; Restore-Check + Restore mit
  falschem Bestätigungswort → 400, richtig → Daten zurück; Ersteinrichtung: Restore ohne Anmeldung lokal erlaubt,
  nach Einrichtung 401; Einstellungen speichern liefert Passwort nie zurück.
- [ ] Implementieren, grün, Commit.

### Task 5: Kommandozeile
**Files:** Modify `Program.cs`, Create `src/ReleaseMaster/Backup/BackupCommand.cs`; Test `BackupTests.cs`
- [ ] Tests: `backup` dann `restore --yes` mit `--password-file` stellt Daten her; Rückgabewert ≠ 0 bei Fehler.
- [ ] Implementieren, grün, Commit.

### Task 6: Oberfläche, README, CI
**Files:** `wwwroot/app.js`, `app.css`, `README.md`, `.github/workflows/build.yml` (Screenshot der neuen Seite,
Windows-Test: Sicherung per CLI, Deinstallation, Neuinstallation, Daten noch da)
- [ ] Im Browser (Playwright) durchklicken, Screenshot, Commit, PR.
