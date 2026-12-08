# Updates veröffentlichen

Release Master installiert Updates nur, wenn die Setup-Datei mit dem Update-Schlüssel des Herausgebers
signiert ist. So bleibt eine fremde oder veränderte Datei draussen, auch wenn jemand das GitHub-Konto oder
eine Download-Seite manipuliert.

## Einmalig: Schlüssel erzeugen

Auf dem eigenen Rechner (macOS oder Linux, `openssl` ist dabei):

```
openssl ecparam -genkey -name prime256v1 -noout -out rm-update.pem
openssl ec -in rm-update.pem -pubout
```

1. Den Inhalt von `rm-update.pem` (privater Schlüssel) im Repository unter Settings › Secrets and variables ›
   Actions › New repository secret als `UPDATE_SIGNING_KEY` speichern.
2. Die Datei `rm-update.pem` sicher aufbewahren (Passwort-Tresor, offline). Nie ins Repository, nie per Chat
   oder Mail.
3. Den öffentlichen Schlüssel (Ausgabe des zweiten Befehls, `-----BEGIN PUBLIC KEY-----` …) in
   `src/ReleaseMaster/Update/UpdateKeys.cs` unter `Embedded` eintragen. Ab der nächsten Version, die diesen
   Schlüssel enthält, sind Updates aus der App eingeschaltet.

## Eine Version veröffentlichen

```
git tag v0.2.0
git push origin v0.2.0
```

Der Bau erstellt das MSI und beide Mac-Pakete mit dieser Version, prüft sie wie immer, signiert sie mit
`UPDATE_SIGNING_KEY` und legt ein GitHub-Release mit Setups und `.sig`-Dateien an. Ohne Secret bricht der
Release-Schritt ab. Die Versionen von `main` heissen `0.1.<Laufnummer>`; ein Tag muss höher sein (z. B. ab
`v0.2.0`), sonst bieten installierte Versionen das Update nicht an.

Von Hand signieren (z. B. für einen eigenen Bau):

```
RM_UPDATE_SIGNING_KEY="$(cat rm-update.pem)" ReleaseMaster sign-update ReleaseMaster-0.2.0.msi 0.2.0
```

## Schlüssel wechseln

Neuen Schlüssel zusätzlich in `Embedded` eintragen, eine Version mit beiden Schlüsseln (signiert mit dem
alten) veröffentlichen, danach das Secret auf den neuen Schlüssel umstellen und den alten aus `Embedded`
entfernen. Betreiber mit eigenem Bau können weitere öffentliche Schlüssel in `config.json` unter
`Update:TrustedKeys` (Liste) eintragen; über die Oberfläche geht das bewusst nicht.
