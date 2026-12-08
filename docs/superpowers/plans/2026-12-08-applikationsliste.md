# Applikationsliste Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Applikationsliste als Inventar mit Import aus Excel/Word/CSV und Verknüpfung zu Releases.

**Architecture:** `Domain/TableReader.cs` liest Dateien in Tabellen, `Domain/AppImport.cs` schlägt Zuordnungen vor und
rechnet Vorschau und Speichern (zustandslos), `Api/AppApi.cs` stellt CRUD, Import und Verknüpfung bereit,
`wwwroot/app.js` bekommt Liste, Detail, Import-Assistent und eine Cockpit-Karte.

**Tech Stack:** .NET 8 Minimal API, SQLite (Microsoft.Data.Sqlite), xUnit, Vanilla JS, Playwright für Bilder.

**Spec:** `docs/superpowers/specs/2026-12-08-applikationsliste-design.md`

## Global Constraints

- Texte Deutsch (Schweiz, «ss» statt «ß»).
- Schema-Version 4; Migration `MigrateV4` legt `applications`, `release_apps`, `import_templates` an.
- Kritikalität: '', «sehr hoch», «hoch», «mittel», «tief». Status: «Aktiv», «Ausser Betrieb».
- Schlüssel: Name + Kunde, ohne Gross/Klein (`COLLATE NOCASE`).
- Höchstens 5000 Datenzeilen je Tabelle, 20 MB je Datei.
- Autor: erfassen, bearbeiten, importieren, verknüpfen. Administrator: löschen.

## Review Focus

- Datei ohne jede Tabelle (Word nur Text) → verständliche Meldung statt leerer Assistent. (Task 1)
- Gleiche Applikation zweimal in derselben Datei → zweite Zeile ist «Fehler: doppelt in der Datei». (Task 2)
- Leere Zelle bei bestehender Applikation → überschreibt nicht mit leer? Entscheid: leere Zelle lässt den Wert stehen. (Task 2)
- Kunde mit anderer Gross-/Kleinschreibung → wird als dieselbe Applikation erkannt. (Task 2)
- Verbundene Zellen in Word/Excel → Wert wird aufgefüllt. (Task 1)

---

### Task 1: TableReader

**Files:** Create `src/ReleaseMaster/Domain/TableReader.cs`; Test `tests/ReleaseMaster.Tests/TableReaderTests.cs`

**Interfaces – Produces:** `record SourceTable(string Name, string[] Header, List<string[]> Rows)`;
`static List<SourceTable> TableReader.Read(string fileName, Stream content)` (wirft `ImportException`).

- [ ] Tests: xlsx mit zwei Blättern ergibt zwei Tabellen mit Blattnamen; verbundene Zelle aufgefüllt; docx mit
  Überschrift «Applikationen» und Tabelle ergibt Name «Tabelle 1 · Applikationen»; `vMerge` aufgefüllt; csv mit `;`;
  docx ohne Tabelle → `ImportException` «keine Tabelle»; über 5000 Zeilen → `ImportException`.
- [ ] Implementieren, Tests grün, Commit.

### Task 2: AppImport (Zuordnung, Vorschau, Speichern) und Schema 4

**Files:** Create `src/ReleaseMaster/Domain/AppImport.cs`; Modify `src/ReleaseMaster/Db.cs` (Schema 4);
Test `tests/ReleaseMaster.Tests/AppImportTests.cs`

**Interfaces – Produces:**
- `static string[] AppImport.Fields` (Name, Kunde, Version, Verantwortlich, Kritikalität, Status, Lieferant,
  Datenklasse, Betriebszeit, Beschreibung, Weitere Angaben, Nicht übernehmen)
- `static (string Field, bool Sure)[] Suggest(string[] header)`; `static string? Criticality(string raw)`
- `record ImportRequest(string File, string Table, string[] Header, List<string[]> Rows, string[] Mapping, string DefaultCustomer, Dictionary<string,string>? Values, bool RetireMissing, string? FileHash)`
- `static ImportPreview Preview(Db db, ImportRequest r)` mit Zeilen `(Row, Status, Name, Customer, Changes[], Message)`
  und Zahlen; `static ImportPreview Commit(Db db, ImportRequest r, string user)` (eine Transaktion, ein Audit-Eintrag).

- [ ] Tests: Vorschlag «Applikation»→Name sicher, «App-Owner»→Verantwortlich, «Mandant»→Kunde; «Stufe 1»→«sehr hoch»;
  Vorschau neu/geändert/unverändert/Fehler (Name leer, doppelt in Datei); andere Schreibweise des Kunden gilt als gleich;
  leere Zelle überschreibt nicht; Commit legt an und aktualisiert, `RetireMissing` setzt «Ausser Betrieb»;
  Audit-Eintrag «Applikationen importiert»; Migration einer Datenbank mit Schema 3.
- [ ] Implementieren, Tests grün, Commit.

### Task 3: AppApi

**Files:** Create `src/ReleaseMaster/Api/AppApi.cs`; Modify `src/ReleaseMaster/Program.cs`;
Test `tests/ReleaseMaster.Tests/AppApiTests.cs`

Endpunkte: `GET /api/apps`, `GET /api/apps/{id}`, `POST /api/apps`, `PUT /api/apps/{id}`, `DELETE /api/apps/{id}` (Admin),
`POST /api/apps/import/read?name=` (Datei → Tabellen + Vorschläge, Vorlage bevorzugt, SHA-256),
`POST /api/apps/import/preview`, `POST /api/apps/import/commit` (speichert auch Vorlage),
`GET /api/releases/{id}/apps`, `PUT /api/releases/{id}/apps` (`{ appIds }`).

- [ ] Tests: Rollen (Leser darf nicht importieren, Autor nicht löschen); Doppel Name+Kunde beim Erfassen → 409;
  Verknüpfen und Detail zeigt Release; Vorlage wird beim zweiten Lesen genutzt.
- [ ] Implementieren, Tests grün, Commit.

### Task 4: Oberfläche

**Files:** Modify `src/ReleaseMaster/wwwroot/app.js`, `app.css`

- [ ] Seitenleiste «Applikationen», Routen `#/applikationen`, `#/applikationen/(\d+)`, `#/applikationen/import`.
- [ ] Liste mit Kennzahlen, Suche, Kundenfilter, Detail-Panel mit Bearbeiten; Import-Assistent in 4 Schritten;
  Cockpit-Karte «Betroffene Applikationen»; Befehlspalette.
- [ ] App starten, durchklicken ohne Konsolenfehler, Commit.

### Task 5: Bilder und README

**Files:** Modify `tools/screenshots.js`, `README.md`

- [ ] Beispieldaten-Datei erzeugen, Bilder `applikationen.png`, `app-import.png` aufnehmen, README-Abschnitt.
- [ ] Ganze Testsuite, Commit, PR.
