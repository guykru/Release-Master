# Applikationsliste mit Import aus Excel und Word – Design

Stand 08.12.2026. Freigegeben von Guy (Mockup Artboards 6 «Applikationsliste» und 7 «Import aus Excel und Word»
im Design-Canvas, Entscheid «beides» und «so bauen»).

## Warum

Guy will bestehende Applikationslisten aus Excel oder Word in die App übernehmen und dort in der Datenbank
pflegen. Die Liste dient zwei Zwecken (Entscheid «beides»):

1. **Verknüpfung:** Releases halten fest, welche Applikationen sie betreffen.
2. **Inventar:** Eine Liste mit mehr Feldern als nur Name und Version, durchsuchbar, je Kunde.

## Ziele

- Seite «Applikationen» in der Seitenleiste: Liste mit Suche und Kundenfilter, Kennzahlen, Detail mit
  verknüpften Releases, weiteren Angaben und Herkunft. Erfassen und Bearbeiten von Hand.
- Import in vier Schritten: Datei (Excel-Blatt oder Word-Tabelle wählen), Spalten zuordnen (mit Vorschlag und
  Übersetzung der Kritikalität), Vorschau (Neu, Geändert mit alt → neu, Unverändert, Fehler), Speichern.
- Wiedererkennung über **Name + Kunde** (ohne Gross/Klein): ein zweiter Import aktualisiert statt doppelt anzulegen.
- Applikationen, die in der Datei fehlen: wahlweise unverändert lassen (Standard) oder «Ausser Betrieb» setzen.
- Zuordnung als Vorlage merken; dieselben Spaltenköpfe ergeben beim nächsten Mal dieselbe Zuordnung.
- Im Release-Cockpit eine Karte «Betroffene Applikationen» zum Verknüpfen.
- Jede Änderung im Audit-Trail; ein Import ist ein Eintrag mit Dateiname, Zahlen und SHA-256 der Datei.

## Nicht-Ziele

- Kein Löschen über den Import, kein Zusammenführen mehrerer Dateien in einem Lauf.
- Keine frei definierbaren Felder in der Oberfläche; Spalten ohne Feld landen als «Weitere Angaben»
  (Name → Wert) und sind durchsuchbar.
- Kein PDF-Import, keine Formeln auswerten (Excel liefert den zuletzt berechneten Wert).
- Die Verknüpfung Release ↔ Applikation gehört nicht zur versiegelten Fassung und öffnet kein Release wieder.

## Anti-Ziele

- Ein Import darf nie stillschweigend Daten überschreiben: gespeichert wird nur, was die Vorschau gezeigt hat,
  und nur nach Klick auf «Import speichern».
- Kein Teilimport bei Fehlern im Speichern: alles in einer Transaktion.
- Dateien verlassen den Server nicht und werden nicht abgelegt.

## Ansätze

| Ansatz | Bewertung |
|---|---|
| **A: Server liest die Datei in Tabellen (alle Blätter bzw. alle Word-Tabellen) und gibt sie zurück; Zuordnung, Vorschau und Speichern sind zustandslose Aufrufe mit Zeilen + Zuordnung** | Gewählt. Kein Zwischenspeicher auf dem Server, Vorschau und Speichern rechnen mit demselben Code, Tests einfach. |
| B: Datei auf dem Server zwischenspeichern, Schritte über eine Import-Sitzung | Zustand, Aufräumen, Datei liegt auf Platte (Anti-Ziel). |
| C: Datei im Browser lesen (JavaScript) | Braucht eine Bibliothek im Browser, doppelte Leselogik neben dem bestehenden C#-Importer. |

## Daten (Schema 4)

```
applications(id, name, customer, version, owner, criticality, status, vendor, data_class, operating_hours,
             description, extra JSON, origin, updated_at, updated_by)
             UNIQUE(name COLLATE NOCASE, customer COLLATE NOCASE)
release_apps(release_id → releases, app_id → applications ON DELETE CASCADE, PRIMARY KEY(release_id, app_id))
import_templates(signature PRIMARY KEY, name, mapping JSON, updated_at)
```

- Kritikalität: '' oder «sehr hoch», «hoch», «mittel», «tief». Status: «Aktiv» oder «Ausser Betrieb».
- `extra`: JSON-Objekt Spaltenname → Wert, Reihenfolge wie in der Datei.
- `origin`: «Datei, Blatt/Tabelle, Zeile N» bzw. «Von Hand erfasst».

## Lesen der Dateien

- Excel: alle Blätter mit Namen aus `workbook.xml`; verbundene Zellen werden mit dem Wert oben links aufgefüllt.
- Word: alle Tabellen (`w:tbl`), Text je Zelle; `gridSpan` und `vMerge` werden aufgefüllt; Name «Tabelle N» plus
  die letzte Überschrift davor.
- CSV wie heute. Kopfzeile = erste nicht leere Zeile. Höchstens 5000 Datenzeilen je Tabelle, 20 MB je Datei.

## Zuordnung

Felder: Name (Pflicht), Kunde, Version, Verantwortlich, Kritikalität, Status, Lieferant, Datenklasse, Betriebszeit,
Beschreibung, Weitere Angaben, Nicht übernehmen. Vorschlag über Stichworte im Spaltenkopf («Sicher» bei
eindeutigem Treffer, sonst «Bitte prüfen» und «Weitere Angaben»). Fehlt eine Kunden-Spalte, gilt der im ersten
Schritt gewählte Kunde. Kritikalität: Werte wie «1», «Stufe 1», «A», «kritisch», «very high» werden vorgeschlagen,
jeder unterschiedliche Wert lässt sich in der Oberfläche umstellen.

## Rollen

Lesen: alle angemeldeten. Erfassen, Bearbeiten, Import, Verknüpfen: Autor. Löschen: Administrator.

## Dem Builder überlassen

Genaue Stichwortlisten, Texte der Oberfläche, Kennzahlen-Auswahl, Darstellung der Herkunft.
