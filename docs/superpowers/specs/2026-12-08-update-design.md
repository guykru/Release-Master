# Update-Knopf – Design

Stand 08.12.2026. Freigegeben von Guy (Mockup Artboard 20 «Updates», Entscheid «Ja, so bauen»).

## Warum

Neue Versionen sollen ohne Gang auf den Server installiert werden können, direkt aus dem GitHub-Repository.
Für Banken ohne Internetzugang gibt es dasselbe per Datei. Eine fremde oder veränderte Datei darf nie installiert werden.

## Ziele

1. Admin sieht installierte und neueste Version, Änderungen und Echtheit; «Jetzt aktualisieren» führt aus:
   Sicherung → Download → Echtheit prüfen → Installation (Dienst startet neu) → Prüfung nach dem Start.
2. Täglich nach Updates suchen (abschaltbar), wahlweise nachts automatisch installieren (Vorgabe aus).
3. Update per Datei: Setup-Datei und Signaturdatei hochladen, gleiche Prüfung.
4. Verlauf der Updates; jeder Schritt im Audit-Trail.

## Nicht-Ziele

Kein Downgrade. Keine Delta-Updates. Kein Update der Signier-Zertifikate von Windows/Apple (folgt, sobald Guy sie hat;
dann prüft die App zusätzlich die Betriebssystem-Signatur).

## Echtheit

- Eigener Update-Schlüssel ECDSA P-256. Der private Schlüssel liegt nur als GitHub-Secret `UPDATE_SIGNING_KEY` (PEM)
  und bei Guy; der öffentliche Schlüssel ist im Programm fest eingebaut (`Update/UpdateKeys.cs`).
- Pro Setup-Datei eine Signaturdatei `<Datei>.sig` (JSON): `file`, `version`, `sha256`, `signature`.
  Signiert wird der Text `ReleaseMaster-Update\n{file}\n{version}\n{sha256}` (SHA-256, DER, Base64).
- Geprüft wird: Signatur mit einem vertrauten Schlüssel, SHA-256 der Datei, Dateiname passt zu Plattform und
  Architektur, Version höher als die installierte.
- Zusätzliche vertraute Schlüssel nur über `config.json` (`Update:TrustedKeys`, Liste PEM), nicht über die Oberfläche –
  für Tests in CI und für Betreiber mit eigenem Bau.
- Signieren: `ReleaseMaster sign-update <Datei> <Version>` mit dem Schlüssel aus der Umgebungsvariable
  `RM_UPDATE_SIGNING_KEY`.

## Veröffentlichung

Tag `v1.2.3` → CI baut mit Version 1.2.3, signiert alle Setups (`.msi`, zwei `.pkg`) und legt ein GitHub-Release mit
Setups und `.sig`-Dateien an. Ohne Secret wird kein Release erstellt (Fehler im Lauf).

## Ablauf in der App

- Suche: `GET https://api.github.com/repos/{Update:Repository}/releases/latest` (Vorgabe `guykru/Release-Master`),
  passende Assets: Windows `ReleaseMaster-{v}.msi`, macOS `ReleaseMaster-{v}-osx-arm64|osx-x64.pkg`, jeweils mit `.sig`.
  Proxy aus `Update:Proxy`, sonst Systemeinstellung.
- Installation: Sicherung `backups/Vor-Update_….rmbackup` (unverschlüsselt im geschützten Datenverzeichnis, die letzten 5),
  Download nach `Datenverzeichnis/updates`, Prüfung, Eintrag «Update gestartet» und `meta.update_pending`, dann:
  - Windows: `msiexec /i <msi> /qn /l*v <log>` als eigener Prozess; das MSI hält den Dienst an und startet ihn neu.
  - macOS: temporärer LaunchDaemon `ch.releasemaster.update`, der `installer -pkg` ausführt und sich danach entfernt
    (ein Kindprozess würde beim Anhalten des Dienstes mit beendet).
- Nach dem Start: Ist ein Update offen und läuft die neue Version → Audit «Update abgeschlossen», Verlauf ok.
  Läuft noch die alte → «Update fehlgeschlagen» mit Verweis auf das Protokoll.
- Gleichzeitig nur ein Update; während der Installation zeigt die Oberfläche den Fortschritt und wartet, bis
  `/api/health` die neue Version meldet.

## Einstellungen (Tabelle settings)

`Update:Check` (true), `Update:AutoInstall` (false), `Update:Time` (03:00), `Update:Repository`, `Update:Proxy`.

## API (nur Administrator)

| Methode | Pfad | Zweck |
|---|---|---|
| GET | `/api/update/status` | installiert, gefunden, Einstellungen, Verlauf, laufendes Update |
| POST | `/api/update/check` | jetzt suchen |
| POST | `/api/update/install` | gefundene Version installieren |
| POST | `/api/update/upload` | Body Setup-Datei, Kopf `X-Update-Signature` (Base64 der .sig) → prüfen und installieren |
| PUT | `/api/update/settings` | speichern |

## Schema

Tabelle `update_runs(id, ts, from_version, to_version, user, ok, message)`, wie `backup_runs` unabhängig von der
Schemaversion angelegt.
