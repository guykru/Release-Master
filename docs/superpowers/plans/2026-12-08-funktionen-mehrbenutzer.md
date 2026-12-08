# Neue Funktionen und Mehrbenutzer: Umsetzungsplan

> **For agentic workers:** REQUIRED SUB-SKILL: superpowers:executing-plans. Schritte mit `- [ ]`.

**Goal:** Board, Risiko-Ampel, Vollständigkeit, Kommentare, Diff, Zielgruppen, Import-Vorschau, Zeitleiste, versiegeltes Archiv, Anmeldung mit Rollen, Einstellungen und Anleitung.

**Architecture:** Bestehender .NET-8-Minimal-API-Dienst mit SQLite. Fachlogik in kleinen statischen Klassen (`Risk`, `Completeness`, `Seal`, `Importer`), Endpunkte nach Bereich in eigenen Dateien unter `src/ReleaseMaster/Api/`. Oberfläche als Single-Page-App ohne Inline-Code (`wwwroot/app.js`, `app.css`), Navigation per `#/…`.

**Tech Stack:** .NET 8, Microsoft.Data.Sqlite, Microsoft.AspNetCore.Authentication.Negotiate und .OpenIdConnect 8.0.11, xUnit.

**Spec:** `docs/superpowers/specs/2026-12-08-funktionen-mehrbenutzer-design.md`

## Global Constraints

- Jede Änderung über `db.Write(tx => …)` mit `tx.Audit(user, …)` in derselben Transaktion.
- Schema-Migration als `user_version` 2.
- CSP `default-src 'self'` bleibt: kein Inline-Skript, kein `style`-Attribut im HTML.
- Texte Deutsch (Schweiz), «ss» statt «ß».
- Konfigurationsschlüssel des Setups: `Auth:Mode` (Windows | Oidc | Local), `Auth:AdminGroup`, `Auth:InitialAdmin`, `Auth:Oidc:Authority|ClientId|ClientSecret`.
- Rollen: Leser, Autor, Prüfer, Freigeber, Administrator.

## Review Focus

1. Selbstfreigabe: Autor eines Eintrags/Release gibt frei → 403, auch als Administrator.
2. Veraltete Revision beim Speichern → 409 mit aktuellem Stand, nichts überschrieben.
3. Unangemeldeter Aufruf jeder `/api`-Route ausser `health`, `auth/*`, `setup` → 401.
4. Manipulierte versiegelte Fassung → Prüfung meldet «verändert».
5. Kaputte oder fremde Datei im Import → 400 mit Meldung, kein Absturz.

---

### Task 1: Schema 2 und Benutzer
**Files:** `Db.cs` (Migration), `Auth/Users.cs`, `Auth/Passwords.cs`, Test `tests/…/UserTests.cs`
- Tabellen: `users(id, login UNIQUE, display, roles, pending_roles, password_hash, active)`, Spalten an `entries`: `status, owner, test_evidence, rollback, impact_level, downtime, systems, text_business, text_tech, rev, locked_by, locked_until`, `comments(id, entry_id, user, ts, text)`, `release_authors(release_id, user)`, `seals(id, release_id, version, ts, approved_by, content, hash, prev_hash)`, `settings(key, value)`.
- `Passwords.Hash(string) -> string`, `Passwords.Verify(string pw, string hash) -> bool` (PBKDF2-SHA256, 210 000 Runden).
- Tests: Migration von Schema 1 behält Daten; Hash/Verify; falsches Passwort false.

### Task 2: Anmeldung und Rollen
**Files:** `Auth/AuthSetup.cs`, `Api/AuthApi.cs`, Tests `AuthTests.cs`
- Cookie-Anmeldung für Local und Oidc, Negotiate für Windows; Rollen als Claims aus `users.roles`, bei Windows aus AD-Gruppen `Auth:AdminGroup` usw.
- `POST /api/setup` legt den ersten Administrator an, nur solange kein Benutzer existiert.
- `POST /api/auth/login`, `POST /api/auth/logout`, `GET /api/auth/me`.
- Tests: Review Focus 3; Setup zweimal → 409; Login falsches Passwort → 401.

### Task 3: Fachlogik
**Files:** `Domain/Risk.cs`, `Domain/Completeness.cs`, Tests `DomainTests.cs`
- `Risk.Level(string? impact, string? downtime, string? rollback) -> string` (Niedrig|Mittel|Hoch|Offen), Punkte laut Spec.
- `Completeness.Gaps(Entry e) -> string[]` (Heat-Ticket, Testnachweis, Verantwortliche Person, Rollback).
- Tests: Hoch/Getestet/Keine = Mittel (2); Hoch/Über 30/Nicht möglich = Hoch; Gering/Keine/Getestet = Niedrig; fehlende Angabe = Offen.

### Task 4: Einträge, Board, Sperre, Kommentare
**Files:** `Api/EntryApi.cs`, Tests `EntryTests.cs`
- `PUT /api/entries/{id}` mit `rev` → 409 bei Abweichung (Review Focus 2). `POST /api/entries/{id}/move` mit Zielstatus; nach Freigegeben nur ohne Lücken und nicht durch Autor (Review Focus 1). `POST /api/entries/{id}/lock`. Kommentare GET/POST. `GET /api/presence`.

### Task 5: Freigabe, Siegel, Archiv, Diff
**Files:** `Domain/Seal.cs`, `Api/ReleaseApi.cs`, Tests `SealTests.cs`
- `POST /api/releases/{id}/approve` (Freigeber, kein Autor, alle vollständig) erzeugt Siegel: kanonisches JSON, `hash = SHA256(prev_hash + content)`.
- `GET /api/archive`, `GET /api/archive/{id}/verify`, `GET /api/archive/{id}/html`, `GET /api/releases/{id}/diff?base=sealed|previous`.
- Tests: Review Focus 4; Diff erkennt neu/geändert/entfernt.

### Task 6: Import-Vorschau
**Files:** `Domain/Importer.cs`, `Api/ImportApi.cs`, Tests `ImportTests.cs`
- `.docx` (Überschriften + Absätze), `.xlsx` (Zeilen, erste Zeile Spaltenköpfe), `.csv`. Ergebnis `ImportCandidate(category, title, description, reference, source, confidence)`.
- Tests: Review Focus 5; Kategorie aus Stichworten erkannt.

### Task 7: Einstellungen und Benutzerverwaltung
**Files:** `Api/SettingsApi.cs`, Tests `SettingsTests.cs`
- Settings lesen/schreiben (Administrator). Zertifikat aus `Https:CertificateThumbprint`/`Https:CertificatePath` anzeigen. Benutzer anlegen, Rollen ändern; Freigeber/Administrator landet in `pending_roles`, eine andere administrierende Person bestätigt.

### Task 8: Oberfläche, Anleitung, README
**Files:** `wwwroot/index.html`, `app.js`, `app.css`, `tools/screenshots.js`, `README.md`
- Bildschirme wie Mockups 1 und 8 bis 18. Screenshot-Skript meldet sich an, README-Bilder aktualisieren.
