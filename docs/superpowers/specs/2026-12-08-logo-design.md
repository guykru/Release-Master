# Logo für Release Master (Kurz-Design)

**Wozu:** Die App hatte kein Zeichen. Gesucht war ein eigenes, seriöses Logo für Kunden unter ISO 27001 und FINMA.

**Ansätze:** Vier Entwürfe gezeigt (A Freigabe-Siegel, B Versionsstapel, C Release-Pfeil, D Schild mit Zeitleiste),
Vorschauseite https://claude.ai/artifact/Kib12PN1bi5TRg358MpT9f. Guy hat **D** gewählt (08.12.2026):
Schild = Sicherheit, Zeitleiste mit freigegebenem letzten Punkt = nachvollziehbare Versionen.

**Design**
- Farben aus der App: Marine #0F1B2D, Blau #1D4ED8 (auf dunklem Grund #3B82F6).
- Eine Quelle: `tools/logo/logo.py` erzeugt alle Dateien (SVG, PNG, ICO, ICNS); Rastern mit Chromium/Playwright.
- App: weisses Zeichen links in der Kopfzeile (auch auf der Anmeldeseite), Favicon als marineblaue Fläche mit
  weissem Schild (lesbar in hellen und dunklen Tabs). Keine eingebetteten Stile in SVGs, weil die CSP sie sperrt.
- Windows: Programmsymbol der `ReleaseMaster.exe` (ApplicationIcon) und Symbol in «Apps und Features» (ARPPRODUCTICON).
- macOS: `ReleaseMaster.icns` im Apple-Raster als applet.icns in beide Programme in /Applications (Bau kopiert es vor dem Signieren).
- README: Logo oben, Abschnitt «Logo» mit Hinweis auf den Generator.

**Nicht Teil davon:** Logo im PDF/A-Archiv, Markenprüfung.
