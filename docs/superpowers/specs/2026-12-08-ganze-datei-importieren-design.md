# Ganze Datei importieren: Design (kurz)

**Anlass:** Guy will eine Excel- oder Word-Datei mit allen Blättern, Tabellen und Spalten übernehmen und eine geladene Datei wieder aus dem Import entfernen können. Einzeilige Word-Tabellen (Unterzeichnungsblatt) zeigten bisher «0 Zeilen».

**Entscheid (Guy, 08.12.2026):** «Beides, pro Blatt wählbar», Mockup Artboards 8 und 9, «baue es».

## Ansätze
- **Ziel je Blatt (gewählt):** Applikationsliste, eigene Liste, Formular oder überspringen; Vorschlag aus den Spaltenköpfen.
- Alles in die Applikationsliste: verliert Tabellen, die keine Applikationen sind (Server, Legende).
- Alles als eigene Liste: verliert Abgleich und Release-Verknüpfung der Applikationsliste.

## Umsetzung
- Schema 5: `lists` (Name eindeutig, Art Tabelle oder Formular, Spalten als JSON, Schlüsselspalte, Herkunft) und `list_rows` (Zellen als JSON-Objekt Spalte → Wert).
- Eigene Liste: mit Schlüsselspalte Upsert (leere Zellen ändern nichts, Zeilen ohne oder mit doppeltem Schlüssel werden übersprungen), ohne Schlüssel Ersetzen. Spalten werden vereinigt.
- Formular: erste Zeile der Tabelle gilt als Daten. Zwei Spalten mit einzeiligen Feldnamen: links Feld, rechts Wert. Sonst jede Zelle ein Eintrag: erster Absatz Wert, Rest Feld («Peter Gerber / Leiter Betrieb»). Wird bei jedem Import ersetzt.
- Word-Zellen behalten Absätze (`\n`); Spaltenköpfe und Werte der Applikationsliste bleiben einzeilig.
- `POST /api/import/commit-all` speichert alle Blätter in einer Transaktion; ein Audit-Eintrag je Blatt.
- «Datei entfernen» (Schritt 1) und «Abbrechen und Datei entfernen» (Schritt 2 und 3) verwerfen den Zustand im Browser; auf dem Server wird nichts abgelegt.
- Seite «Listen» mit Übersicht, Tabelle mit allen Spalten und Suche, Formular als Feld/Wert. Löschen nur für Administratoren.
