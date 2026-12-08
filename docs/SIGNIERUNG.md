# Installer signieren

## Windows

Ohne Signatur zeigt Windows beim Installieren eine Warnung («Unbekannter Herausgeber»). Der Bau auf GitHub
signiert Programmdateien und MSI automatisch, sobald die folgenden Angaben im Repository hinterlegt sind.
Bis dahin entsteht ein unsigniertes MSI.

Vorbereitet ist der Signierdienst von Microsoft in Azure (Trusted Signing, neu «Artifact Signing»). Das
Zertifikat wird auf die Firma ausgestellt, Microsoft prüft dafür die Identität der Firma. Ob der Dienst für
eine Schweizer Firma verfügbar ist, ist noch nicht geprüft. Die Alternative ist ein OV- oder EV-Zertifikat
einer Zertifizierungsstelle mit Cloud-Signierung; dann wird nur der Signierschritt in
`.github/workflows/build.yml` ausgetauscht.

### Hinterlegen (Settings → Secrets and variables → Actions)

Secrets:

- `AZURE_TENANT_ID`, `AZURE_CLIENT_ID`, `AZURE_CLIENT_SECRET`: App-Registrierung mit der Rolle
  «Trusted Signing Certificate Profile Signer».

Variables:

- `SIGNING_ENDPOINT`: Endpunkt der Region des Signierkontos.
- `SIGNING_ACCOUNT`: Name des Signierkontos.
- `SIGNING_PROFILE`: Name des Zertifikatsprofils.
- `MANUFACTURER`: Firmenname, genau wie im Zertifikat.

### Hinweis zu SmartScreen

Auch ein korrekt signierter Installer eines neuen Herausgebers kann anfangs noch eine SmartScreen-Meldung
auslösen, bis Windows genug Vertrauen in den Herausgeber aufgebaut hat.

## macOS

Ohne Signatur und Notarisierung blockiert macOS das Paket beim Doppelklick (Gatekeeper). Nötig ist eine
Mitgliedschaft im Apple Developer Program auf die Firma. Daraus entstehen zwei Zertifikate:
«Developer ID Application» und «Developer ID Installer».

Secrets:

- `MACOS_CERT_P12_BASE64`: beide Zertifikate mit privatem Schlüssel als eine .p12-Datei, Base64-kodiert.
- `MACOS_CERT_PASSWORD`: Passwort der .p12-Datei.
- `APPLE_ID`, `APPLE_TEAM_ID`, `APPLE_APP_PASSWORD`: Apple-Konto, Team-ID und ein app-spezifisches Passwort
  für die Notarisierung.

Der Signier- und Notarisierungsweg ist vorbereitet, aber mangels Zertifikat noch nie gelaufen.
