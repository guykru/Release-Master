# Heat-Anbindung (Ivanti Service Manager)

Stand 08.12.2026, Entscheide von Guy im Projekt-Thread.

## Ziel
Administratoren sollen ohne Rückfragen wissen, was für den Heat-Zugang nötig ist, und die Verbindung selbst prüfen
können. Das Gate «Heat-Changes vom CAB genehmigt» wird damit aktiv.

## Entscheide
- Heat ist Ivanti Service Manager. Beide Varianten werden unterstützt: Cloud (`*.ivanticloud.com`) und eigener Server.
- Hauptweg: API-Schlüssel (REST, `Authorization: rest_api_key=…`) mit einem eigenen Konto, das nur lesen darf.
  Verfügbar in der Cloud und auf eigenen Servern ab Ivanti Service Manager 2017.3.
- Notlösung und Weg für ältere Versionen: Export aus Heat (CSV/Excel mit ChangeNumber und Status) importieren.
- Kein Passwort-Speicher, keine Anmeldung als Person, kein Browser-Scraping.

## Ansätze
1. Assistent mit Verbindungstest (gewählt): führt durch Adresse, Checkliste für den Ivanti-Admin, Schlüssel, Test.
2. Nur Hilfetext: günstiger, aber Fehler beim Einrichten zeigen sich erst im Betrieb.
3. Anmeldung als Benutzer mit Passwort und Mandant: nachvollziehbarer pro Person, aber Passwort im System, kein MFA.

## Umsetzung
- Schlüssel mit ASP.NET Data Protection geschützt (wie das Sicherungspasswort), nie an den Browser zurück, nie im Audit.
- Test liest einen Change (`/api/odata/businessobject/changes?$top=1`) und unterscheidet Adresse/Zertifikat (Netz, 404),
  Schlüssel (401) und Rechte (403).
- Abgleich im Hintergrund alle n Minuten (5–1440), nur Nummern aus Einträgen nicht archivierter Releases.
  Ticketnummern sind Zahlen ab drei Stellen im Feld «Heat-Ticket».
- Tabellen `heat_changes` und `heat_runs`. Jeder geänderte Status steht im Audit-Trail.
- Gate: aktiv, sobald ein Schlüssel hinterlegt oder ein Export importiert ist. Erfüllt, wenn jeder Eintrag eine
  Ticketnummer hat, alle Changes gefunden sind, ihr Status als genehmigt gilt (einstellbar, Vorgabe
  «Approved, Scheduled, Implemented») und der Stand höchstens 24 Stunden alt ist.

## Offen
- Die genauen Status-Namen nach dem CAB-Entscheid beim Kunden prüfen und in den Einstellungen anpassen.
- Ob der Kunde Cloud oder eigenen Server nutzt (beides ist eingebaut).
