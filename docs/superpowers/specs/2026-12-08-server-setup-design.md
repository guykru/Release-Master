# Setup, das alles mitbringt (inkl. Server) – Entwurf

Freigegeben von Guy am 08.12.2026 («Weg 3»). Mit «meine Wahl» markierte Punkte hat Claude entschieden.

## Absicht

Nach der Installation soll man ohne weitere Schritte arbeiten können, als Einzelplatz oder auf einem
Windows Server, den mehrere Personen über den Browser nutzen. Das MSI bringt Laufzeit, Webserver und
Datenbank bereits mit; es fehlt die Einrichtung für den Serverbetrieb.

## Ziele

- Setup-Dialog: Einzelplatz oder Server. Bei Server: Hostname, Port, HTTPS-Zertifikat, Anmeldeart, Admin.
- Stille Installation mit denselben Angaben als msiexec-Eigenschaften.
- Firewall-Regel bei Server automatisch, beim Deinstallieren entfernt.
- Der Dienst ist erst im Netz erreichbar, wenn HTTPS und eine funktionierende Anmeldung vorhanden sind.
  Vorher nur auf 127.0.0.1.
- Nach der Installation mit Dialog öffnet sich der Browser.
- Der Bau prüft Einzelplatz und Server (mit Testzertifikat) durch echte Installation.

## Nicht-Ziele

- Die Anmeldung selbst, Benutzer, Rollen, Einstellungen, Ersteinrichtung im Browser: Thread «Neue Ideen».
- Zentrale Datenbank auf einem anderen Server.
- Servermodus auf macOS (macOS bleibt Einzelplatz; meine Wahl, YAGNI).

## Anti-Ziele

- Ein Update oder eine Reparatur überschreibt eine bestehende Konfiguration ohne ausdrückliche Angabe.
- Deinstallieren löscht Daten oder Audit-Trail.
- Servermodus ohne Anmeldung im Netz erreichbar.

## Ansätze

1. Alles im Installer-Dialog: viele Seiten, später schwer änderbar.
2. Nur in der App: auf dem Server muss jemand an der Konsole fertig einrichten.
3. **Gewählt:** Installer fragt nur, was vor dem Netzzugang feststehen muss; Rest im Browser.

## Entscheidungen

- Konfigurationsdatei `config.json` im Datenverzeichnis (`C:\ProgramData\ReleaseMaster`, macOS
  `/Library/Application Support/ReleaseMaster`). Vom Setup geschriebener Startwert; spätere Änderungen in
  der App liegen in der Datenbank (Thread «Neue Ideen»).
- Schlüssel (mit Thread «Neue Ideen» abgestimmt): `Server:Mode` (`Desktop` | `Server`), `Server:Port`,
  `AllowedHosts`, `Https:CertificateThumbprint` (Speicher LocalMachine\My) oder `Https:CertificatePath` +
  `Https:CertificatePassword`, `Auth:Mode` (`Windows` | `Oidc` | `Local`), `Auth:AdminGroup`,
  `Auth:InitialAdmin`. OIDC-Details kommen in der Ersteinrichtung im Browser.
- Die Datei schreibt die Anwendung selbst: `ReleaseMaster.exe configure --mode … --port …` (meine Wahl).
  Das MSI ruft diesen Befehl auf. So ist die Logik testbar und auch ohne MSI nutzbar.
- `configure` ändert nur übergebene Werte; fehlt die Datei, entsteht sie mit Standardwerten. Ein Update
  ohne Angaben ändert also nichts.
- Ohne Zertifikatsangabe im Servermodus erzeugt `configure` ein selbstsigniertes Zertifikat (PFX im
  Datenverzeichnis, 2 Jahre gültig, Hostname als SAN), damit sofort HTTPS läuft (meine Wahl). Browser
  warnen dann; Einstellungen zeigen das an (Thread «Neue Ideen»).
- Eine angegebene Thumbprint muss im Speicher existieren und einen privaten Schlüssel haben, sonst
  bricht `configure` und damit die Installation mit klarer Meldung ab.
- Port Standard: Einzelplatz 5080 (HTTP, nur lokal), Server 443.
- `AllowedHosts` im Servermodus: angegebener Hostname, Kurzname, FQDN des Rechners, localhost.
- Netzfreigabe: Die Anwendung bindet `0.0.0.0` nur, wenn Modus Server, Zertifikat ladbar und
  `AuthAvailable` wahr ist. `AuthAvailable` ist eine Konstante, die der Thread «Neue Ideen» auf wahr setzt,
  sobald die Anmeldung erzwungen wird. Bis dahin: HTTPS auf 127.0.0.1 am Server-Port, Warnung im Log.
- Firewall über die WiX-Firewall-Erweiterung, Bedingung `MODE="Server"`.
- Daten und `config.json` bleiben beim Deinstallieren erhalten.

## Dem Umsetzer überlassen

Wortlaut im Dialog, Aufteilung der Dialogseiten, Logformat.
