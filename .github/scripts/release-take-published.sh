#!/usr/bin/env bash
# Vor dem Signieren, bei einem zweiten Lauf für dasselbe Tag: Liegt ein Setup samt Signatur (.sig) schon im Release,
# ersetzt die veröffentlichte Datei die frisch gebaute. Sonst könnte zu einem alten Setup die Signatur eines neuen
# Baus gehören: Das Update würde angeboten und bei jeder Prüfung abgelehnt.
# Liegt ein Setup OHNE Signatur im Release, wird es dort gelöscht und NICHT übernommen: Signiert wird nur, was dieser
# Lauf selbst gebaut hat. Sonst bekäme eine von Hand oder von fremder Seite ins Release gelegte Datei eine gültige
# Signatur, und Installationen spielten sie als Update ein.
# Aufruf: release-take-published.sh <tag> <datei>...
set -euo pipefail
tag="$1"; shift
have=$(gh release view "$tag" --json assets --jq '.assets[].name' 2>/dev/null || true)
for f in "$@"; do
  name=$(basename "$f")
  if ! grep -qxF "$name" <<< "$have"; then continue; fi
  if grep -qxF "$name.sig" <<< "$have"; then
    mkdir -p "$(dirname "$f")"
    gh release download "$tag" --pattern "$name" --dir "$(dirname "$f")" --clobber
    echo "Aus dem Release übernommen (ist signiert): $name"
  else
    gh release delete-asset "$tag" "$name" --yes
    echo "::warning::$name lag ohne Signatur im Release und wurde dort gelöscht. Veröffentlicht wird die Datei aus diesem Lauf."
  fi
done
