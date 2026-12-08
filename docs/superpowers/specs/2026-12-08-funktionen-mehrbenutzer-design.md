# Neue Funktionen und Mehrbenutzerbetrieb

Stand 08.12.2026. Freigegeben von Guy anhand der Mockups 8 bis 18
(https://claude.ai/artifact/A7NF9A88FRVDpVToiB8dEy).

## Ziel

Release Master wird vom Grundgerüst zum Arbeitswerkzeug für mehrere Personen:
Release Manager erfassen Einträge auf einem Board, bewerten das Risiko, prüfen
Vollständigkeit, geben im Vier-Augen-Prinzip frei und legen die Fassung
versiegelt ab. Zielgruppe sind IT-Dienstleister mit ISO 27001 und Bankkunden
unter FINMA.

Nicht-Ziele in diesem Schritt: Heat-Abgleich (nur Einstellungen), Kundenportal,
Benachrichtigung per Mail, lokales Sprachmodell für den Import.

## Bausteine

| Baustein | Inhalt |
|---|---|
| Anmeldung | Drei Arten, gewählt über `Auth:Mode`: `Windows` (Negotiate/Kerberos, Rollen aus AD-Gruppen), `Oidc` (z. B. Entra ID), `Local` (eigene Benutzer mit Passwort, PBKDF2). Ohne Konfiguration: `Local`. Gibt es noch keinen Benutzer, führt die App durch die Ersteinrichtung (erster Administrator). |
| Rollen | Leser, Autor, Prüfer, Freigeber, Administrator. Rechte hängen an der Rolle. Eine neue Freigeber- oder Administratorrolle wird erst wirksam, wenn eine zweite administrierende Person sie bestätigt. |
| Funktionstrennung | Wer an einem Release etwas geschrieben hat, kann es nicht freigeben, auch nicht als Administrator. |
| Board | Einträge haben einen Status (Entwurf, In Prüfung, Freigegeben) und werden per Knopf verschoben. Nach «Freigegeben» nur, wenn der Eintrag vollständig ist. |
| Risiko-Ampel | Aus Auswirkung (Gering/Mittel/Hoch), Unterbrechung (Keine/Unter 30 Minuten/Über 30 Minuten) und Rollback (Getestet/Beschrieben/Nicht möglich). Punkte 0/1/2, 0/1/2, 0/1/3; ab 4 Hoch, ab 2 Mittel, sonst Niedrig. Fehlende Angaben zählen als «Offen». |
| Vollständigkeit | Heat-Ticket, Testnachweis, verantwortliche Person, Rollback-Angabe. |
| Kommentare | Pro Eintrag, mit `@Name`. Stehen im Audit-Trail. |
| Gleichzeitiges Arbeiten | Jeder Eintrag hat eine Revisionsnummer. Wer eine veraltete Fassung speichert, erhält 409 und sieht den aktuellen Stand. Wer einen Eintrag bearbeitet, sperrt ihn für zwei Minuten. Anwesenheit über Abfrage alle 15 Sekunden. |
| Release-Diff | Vergleich mit der letzten versiegelten Fassung desselben Release oder mit dem letzten versiegelten Release desselben Kunden. |
| Zielgruppen | IT (technischer Text), Fachbereich (eigener Text, sonst Beschreibung), Management (Kennzahlen, nur Mittel/Hoch und Breaking Changes). |
| Import-Vorschau | Word (.docx), Excel (.xlsx) und CSV werden lokal ausgelesen. Jeder erkannte Eintrag erhält eine Sicherheit in Prozent und eine Ampel (über 90 sicher, 60 bis 90 prüfen, darunter unsicher). Übernehmen oder verwerfen pro Eintrag. |
| Archiv | Freigabe erzeugt eine eingefrorene Fassung (JSON) mit SHA-256-Prüfwert, verkettet mit der vorherigen Fassung. «Prüfen» rechnet nach. Download als druckbares HTML. |
| Einstellungen | Allgemein, Anmeldung, Zertifikate (Anzeige mit Ablaufwarnung), Heat-Anbindung (Werte speichern), Import-Schwellen, Archiv, Kategorien, Datenbank. Werte aus `config.json` sind Startwerte; Änderungen in der App liegen in der Datenbank. Ein Wechsel der Anmeldeart wird nach Neustart des Dienstes aktiv. |
| Anleitung | Info-Knopf, sieben Schritte, häufige Fragen, Rollen. |
| Zeitleiste | Releases eines Kunden nach Einführungsdatum. |

## Abgrenzung zu anderen Arbeiten

- Baut auf PR 1 auf: Änderungen über `db.Write(tx => …; tx.Audit(…))`, Migrationen ab `user_version` 2, strenge CSP (kein Inline-Code).
- Setup und HTTPS-Bindung liefert der Installer-Thread (`config.json`, `Server:*`, `Https:*`). Diese App liest `Auth:*`.

## Bewusst später

- PDF/A: braucht eine Bibliothek (PDFsharp, MIT, PDF/A nur teilweise; QuestPDF mit Lizenzbedingungen). Bis zum Entscheid wird die versiegelte Fassung als JSON und druckbares HTML abgelegt.
- PDF-Import (braucht ebenfalls eine Bibliothek) und zweiter Faktor für eigene Benutzer (TOTP).
- Heat-Abgleich selbst.

## Entscheide, die ich getroffen habe

- Aufbewahrung 10 Jahre als Vorgabe, Löschen gibt es in diesem Schritt nicht.
- Fehlende Risikoangaben machen einen Eintrag unvollständig.
- Eine Person kann mehrere Rollen haben (z. B. Autor und Prüfer). Leser sehen alles ausser Einstellungen und Benutzern. Der erste Administrator erhält zusätzlich Autor und Prüfer, damit eine kleine Installation sofort arbeiten kann.
