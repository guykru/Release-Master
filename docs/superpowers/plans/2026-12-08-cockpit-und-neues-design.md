# Release-Cockpit und neues Design Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Gates mit Go/No-Go, Kalender, Verteilen mit Kenntnisnahme, Prüfer-Zugang mit Nachweis-Paket und Zeitreise, lokaler Assistent und neues Layout.

**Architecture:** Backend bleibt .NET 8 Minimal API + SQLite (`Db.Write` mit Audit in derselben Transaktion). Neue Fachlogik in `Domain/`, neue Endpunkte je Bereich in `Api/`. Oberfläche bleibt Vanilla-JS ohne Build (`wwwroot/app.js`), zwei neue öffentliche Seiten mit eigenem Skript (CSP `'self'`).

**Tech Stack:** .NET 8, Microsoft.Data.Sqlite, System.IO.Compression, System.Net.Mail, xUnit + WebApplicationFactory.

**Spec:** `docs/superpowers/specs/2026-12-08-cockpit-und-neues-design-design.md`

## Global Constraints

- Texte Deutsch (Schweiz), «ss» statt «ß».
- Jede fachliche Änderung schreibt im selben `db.Write` einen Audit-Eintrag.
- Tokens: 32 Byte Zufall, Base64Url; gespeichert nur `SHA256` hex; übertragen im Header `X-Access-Token`, im Browser im URL-Fragment.
- Keine eingebetteten Skripte oder Stile in HTML (CSP `default-src 'self'`), keine externen Schriften.
- Schema-Version wird 3; Migration muss Datenbanken mit Version 0, 1 und 2 heben.
- Tests: `dotnet test tests/ReleaseMaster.Tests`.

## Review Focus

- Go per API trotz offenem Gate (z. B. Freeze) → 409 mit Namen des Gates. Test in Task 1.
- Abgelaufener oder widerrufener Prüfer-Link → 401, kein Inhalt. Test in Task 4.
- Empfänger-Link nach «Erinnern» (alter Token) → 401. Test in Task 3.
- Release ohne Einführungsdatum → Gate G4 offen mit «Einführungsdatum fehlt», kein Absturz im Kalender. Test in Task 2.
- Assistent nicht eingerichtet oder Server nicht erreichbar → 503 mit verständlicher Meldung, nichts gespeichert. Test in Task 5.

---

### Task 1: Schema 3, Management-Text, Gates, Go/No-Go, Lebenszyklus

**Files:** Modify `Db.cs` (MigrateV3), `Domain/Entry.cs` (TextMgmt), `Program.cs` (EntryIn.TextMgmt, Limits), `Api/EntryApi.cs`, `Api/ReleaseApi.cs`; Create `Domain/Gates.cs`, `Api/CockpitApi.cs`; Test `tests/ReleaseMaster.Tests/CockpitTests.cs`.

**Interfaces – Produces:**
- `record Gate(string Id, string Title, bool Active, bool Ok, string Detail)`
- `static Gate[] Gates.Evaluate(ReleaseRow r, IReadOnlyList<Entry> entries, IReadOnlyList<(string Start, string End, string Name)> freezes)`
- `static int Gates.Readiness(Gate[] g)` → Prozent der aktiven erfüllten.
- `static string Lifecycle.Stage(...)` → einer von `Sammeln|Prüfen|Go/No-Go|Verteilen|Kenntnisnahme|Archiviert`.
- `GET /api/releases/{id}/cockpit` → `{ release, gates, readiness, stage, todos, systems, nogo }`
- `POST /api/releases/{id}/nogo {reason}` (Freigeber), `POST /api/releases/{id}/archive` (Freigeber).
- `entry_history`-Schreibhelfer `EntryApi.Snapshot(Db.Tx, long entryId, string user, bool deleted)` bei jedem Insert/Update/Move/Delete.

- [ ] Tests: `Gates_alle_offen_bei_neuem_Eintrag`, `Hoch_ohne_getesteten_Rollback_verletzt_G2`, `Einfuehrung_im_Freeze_verletzt_G4`, `Fehlendes_Datum_meldet_Einfuehrungsdatum_fehlt`, `Management_Text_noetig_fuer_Risiko_Mittel`, `Go_mit_offenem_Gate_gibt_409_mit_Gate_Namen`, `NoGo_braucht_Begruendung_und_steht_im_Audit`, `Cockpit_liefert_Bereitschaft_und_Stufe`, `Migration_von_Schema_2_behaelt_Daten`.
- [ ] Rot laufen lassen, implementieren, grün, committen.

### Task 2: Kalender

**Files:** Create `Api/CalendarApi.cs`, `Domain/Conflicts.cs`; Modify `Api/AdminApi.cs` (Setting `Calendar:MaintenanceDays` = `Sa`); Test `CalendarTests.cs`.

**Produces:** `GET /api/calendar?month=YYYY-MM` → `{ days:[{date, freeze:bool, events:[{kind,title,releaseId?}]}] }`; `GET/POST/DELETE /api/freezes` und `/api/events` (Admin schreibt, alle lesen); `GET /api/releases/{id}/conflicts?date=YYYY-MM-DD` → `[{ok, text}]`; `PUT /api/releases/{id}/planned {planned}` (Autor, Audit).

- [ ] Tests: `Konflikt_im_Freeze`, `Konflikt_mit_anderem_Release_gleicher_Kunde_gleicher_Tag`, `Kein_Wartungstag_meldet_Hinweis`, `Monat_enthaelt_Releases_und_Freeze`, `Freeze_anlegen_nur_Admin`.

### Task 3: Verteilen und Kenntnisnahme

**Files:** Create `Domain/Tokens.cs`, `Domain/Mailer.cs` (`IMailer`, `SmtpMailer`), `Api/DistributionApi.cs`, `wwwroot/empfang.html`, `wwwroot/empfang.js`; Test `DistributionTests.cs`.

**Produces:** `Tokens.New() -> (string Token, string Hash)`, `Tokens.Hash(string)`. Endpunkte: `GET/POST/DELETE /api/releases/{id}/recipients`, `POST /api/releases/{id}/send` → `{ sent, links:[{name, url}] }` (Links nur ohne Mailserver), `POST /api/releases/{id}/remind`, öffentlich `GET /api/public/recipient`, `POST /api/public/recipient/ack`, `POST /api/public/recipient/question`.

- [ ] Tests: `Senden_ohne_Siegel_gibt_409`, `Empfaenger_sieht_nur_seine_Zielgruppe`, `Bestaetigung_wird_gespeichert_und_auditiert`, `Alter_Link_nach_Erinnern_ungueltig`, `Mail_wird_ueber_IMailer_verschickt` (Fake), `Oeffentliche_Route_ohne_Token_401`.

### Task 4: Prüfer-Zugang, Nachweis-Paket, Zeitreise

**Files:** Create `Domain/EvidencePack.cs`, `Api/AuditorApi.cs`, `wwwroot/pruefung.html`, `wwwroot/pruefung.js`; Test `AuditorTests.cs`.

**Produces:** `EvidencePack.Build(Db db, long releaseId) -> byte[]`; `GET /api/releases/{id}/evidence` (angemeldet); `GET /api/releases/{id}/at?ts=` (Zeitreise); Admin `GET/POST /api/auditor-links`, `DELETE /api/auditor-links/{id}`; öffentlich `GET /api/public/audit/releases`, `/api/public/audit/verify`, `/api/public/audit/releases/{id}/evidence`, `/api/public/audit/releases/{id}/at?ts=`.

- [ ] Tests: `Paket_enthaelt_Dateien_und_stimmige_Pruefsummen`, `Abgelaufener_Link_401`, `Widerrufener_Link_401`, `Pruefer_Zugriff_steht_im_Audit`, `Zeitreise_zeigt_alten_Titel`, `Laufzeit_ueber_90_Tage_abgelehnt`.

### Task 5: Lokaler Assistent

**Files:** Create `Domain/Assistant.cs` (`IAssistant`, `OpenAiCompatibleAssistant`), `Api/AssistantApi.cs`; Settings `Assistant:Url`, `Assistant:Model`; Test `AssistantTests.cs`.

**Produces:** `POST /api/entries/{id}/suggest {audience:"fach"|"mgmt"}` → `{ text }`; 503 «Assistent ist nicht eingerichtet» / «Assistent nicht erreichbar».

- [ ] Tests: `Ohne_Einstellung_503`, `Vorschlag_aus_Fake_Server`, `Unbekannte_Zielgruppe_400`, `Server_nicht_erreichbar_503`.

### Task 6: Oberfläche

**Files:** Modify `wwwroot/index.html`, `wwwroot/app.css`, `wwwroot/app.js`.

- [ ] Seitenleiste (Logo `logo-negativ.svg`, Release-Wahl, Suche, Navigation Cockpit/Board/Kalender/Verteilen/Prüfer-Modus, Übersicht, Import, Archiv, Audit, Anleitung, Einstellungen).
- [ ] Cockpit-Seite `#/release/{id}`; Board mit Detail-Panel (Tabs Inhalt, Texte je Zielgruppe mit Assistent, Nachweise, Kommentare, Verlauf); Befehlspalette Strg K; Kalender `#/kalender`; Verteilen `#/verteilen/{id}`; Prüfer-Modus `#/pruefer/{id}`; Einstellungen: Mail, Assistent, Kalender, Prüfer-Links.
- [ ] Anleitung ergänzen. Im Browser (Playwright) durchklicken, keine Konsolenfehler.

### Task 7: README und Abschluss

- [ ] README-Abschnitte und Bilder aktualisieren (Werkzeug `tools/` wie bisher), ganze Testsuite grün, PR.
