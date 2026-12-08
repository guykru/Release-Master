# Release-Cockpit und neues Design

Stand 08.12.2026. Grundlage: klickbares Mockup https://claude.ai/artifact/RZ85wPa2cRyQAuvu7cwkEP
(Bildschirme 1 bis 5 und Recherche). Guy hat am 08.12.2026 «alle Ideen» freigegeben.

## Absicht

Release Master wird vom Notizen-Board zum Release-Cockpit. Eine Frage steht im Zentrum: Dürfen wir live gehen?
Regeln (Gates) beantworten sie. Danach wird verteilt, Empfänger bestätigen die Kenntnisnahme, und die Revision
bekommt einen fertigen Nachweis. Alles läuft weiterhin on-premise, ohne Cloud-Dienst.

## Ziele

1. Cockpit pro Release: Lebenszyklus (Sammeln, Prüfen, Go/No-Go, Verteilen, Kenntnisnahme, Archiviert),
   Bereitschaft in Prozent, Release-Gates, Go und No-Go, «Was jetzt zu tun ist», Risiko nach System.
2. Neues Grundlayout: Seitenleiste mit Logo, Detail-Panel neben dem Board statt eigener Seite, Befehlspalette Strg K.
3. Change-Kalender: Monat mit Releases, Freeze-Fenstern, eigenen Terminen; Konfliktprüfung beim Verschieben.
4. Verteilen mit Kenntnisnahme: Empfänger je Zielgruppe, Link per E-Mail oder zum Kopieren, Empfängerseite mit
   «Gelesen und verstanden» und «Frage stellen», Erinnern.
5. Prüfer-Modus: zeitlich begrenzter Lese-Link für die Revision, Siegel und Kette prüfen, Nachweis-Paket (ZIP),
   Zeitreise (Stand an einem Tag).
6. Lokaler Assistent: formuliert den IT-Text für Fachbereich oder Management um. Nur wenn ein Sprachmodell im
   Netz des Kunden eingerichtet ist.

## Nicht-Ziele

- Keine Heat-Anbindung in diesem Schritt. Das Gate «Heat-Changes vom CAB genehmigt» erscheint als «folgt mit der
  Heat-Anbindung» und zählt nicht.
- Kein Dunkelmodus, keine öffentliche Changelog-Seite, kein Lese-Tracking über die Kenntnisnahme hinaus.
- Kein Cloud-Sprachmodell.

## Anti-Ziele

- Ein Go darf nie möglich sein, solange ein aktives Gate offen ist (auch nicht per API).
- Empfänger- und Prüfer-Links dürfen nichts ändern ausser der eigenen Kenntnisnahme oder Frage.
- Tokens nie im Klartext in der Datenbank, nie in Server-Logs (Token steht im URL-Fragment und geht per Header).

## Ansätze (betrachtet)

1. **Gewählt: bestehende Einzelseiten-App umbauen** (Vanilla-JS, gleiche CSP, gleiche API-Muster). Kein Build-Schritt,
   passt zu MSI und macOS-Paket.
2. Umstieg auf ein Frontend-Framework (React/Vite): moderner Werkzeugkasten, aber neuer Build-Schritt im Installer
   und alles neu schreiben. Verworfen.
3. Neue Funktionen als getrennte Mini-Apps: wenig Konflikte, aber kein einheitliches Design. Verworfen.

## Entscheide (meine, als Vorschlag dokumentiert)

- **Gates** (Domain/Gates.cs), alle serverseitig berechnet:
  G1 Alle Einträge vollständig · G2 Einträge mit Risiko Hoch haben Rollback «Getestet» · G3 Alle Einträge
  freigegeben (Vier-Augen) · G4 Einführungsdatum gesetzt und ausserhalb jedes Freeze-Fensters ·
  G5 Heat/CAB (inaktiv) · G6 Texte je Zielgruppe: jeder Eintrag hat Fachtext, jeder Eintrag der
  Management-Fassung (Risiko Mittel/Hoch oder Breaking Change) hat Management-Text.
  Bereitschaft = erfüllte aktive Gates / aktive Gates.
- **Go** = bestehende Freigabe mit Siegel (`/approve`), zusätzlich müssen alle aktiven Gates erfüllt sein.
  **No-Go** mit Begründung: Audit-Eintrag und Vermerk am Release.
- **Lebenszyklus** wird aus Daten abgeleitet, nicht gespeichert (ausser «Archiviert» per Knopf).
- **Kalender**: Freeze-Fenster und Termine pflegen Administratoren; Wartungstage als Einstellung
  (`Calendar:MaintenanceDays`, Vorgabe «Sa»). Konflikte: Freeze, anderes Release am selben Tag beim selben Kunden,
  kein Wartungstag, eigener Termin am selben Tag.
- **Empfänger**: Link `/empfang.html#<token>`, 256 Bit Zufall, in der DB nur SHA-256. Ohne Mailserver zeigt die App
  die Links einmal zum Kopieren. Erinnern erzeugt einen neuen Link, der alte wird ungültig. E-Mail über
  den Mailserver des Kunden (`Mail:Host`, `Mail:Port`, `Mail:From`, `Mail:Ssl`), ohne Anmeldung am Mailserver.
  Empfänger sehen die zuletzt versiegelte Fassung ihrer Zielgruppe.
- **Prüfer-Links**: `/pruefung.html#<token>`, Laufzeit in Tagen (max. 90), widerrufbar, jeder Aufruf im Audit-Trail.
  Nur lesen: Releases mit Siegel, Kette prüfen, Nachweis-Paket, Zeitreise.
- **Nachweis-Paket** (ZIP): `release.json` (versiegelter Stand), `release-notes-it|fach|management.html`,
  `audit-trail.csv` (ganze Kette mit Prüfwerten), `freigaben.csv`, `kenntnisnahmen.csv`, `SHA256SUMS.txt`,
  `LIESMICH.txt`. PDF/A kommt dazu, sobald PR 3 gemergt ist.
- **Zeitreise**: neue Tabelle `entry_history` mit einer Momentaufnahme je Änderung. Zeigt den Stand an einem
  Zeitpunkt; gilt für Änderungen ab dieser Version.
- **Assistent**: OpenAI-kompatible Schnittstelle (`Assistant:Url`, z. B. Ollama `http://localhost:11434/v1`,
  `Assistant:Model`). Leer = aus. Der Vorschlag wird nur nach Klick auf «Übernehmen» gespeichert.
- **Management-Text**: neues Feld `text_mgmt` am Eintrag.
- **Design**: Farben und Schriften wie im Mockup; Schriften lokal mitgeliefert ist nicht nötig, Systemschrift als
  Ersatz (keine Google-Fonts wegen CSP und Offline-Betrieb). Titel und Zahlen in der Systemschrift, fett.

## Schema 3

`entries.text_mgmt`, `releases.nogo_reason`, `releases.archived_at`, Tabellen `freeze_windows`, `calendar_events`,
`recipients`, `auditor_links`, `entry_history`.

## Für den Bauenden offen

Feinheiten der Texte, Anordnung im Panel, genaue Fehlermeldungen.

## Nachtrag 08.12.2026 (Entscheid Guy)

Ein Prüfer-Link gilt für genau einen Kunden. Der Prüfer sieht nur dessen versiegelte Releases und Siegel; im Nachweis-Paket enthält audit-trail.csv nur die Zeilen zu diesem Release, jede mit vorherigem Prüfwert, damit sie einzeln nachrechenbar bleibt. Das interne Nachweis-Paket enthält weiterhin den ganzen Audit-Trail.
