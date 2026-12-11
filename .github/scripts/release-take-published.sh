#!/usr/bin/env bash
# Vor dem Signieren, bei einem zweiten Lauf für dasselbe Tag: Liegt ein Setup schon im Release, ersetzt die veröffentlichte
# Datei die frisch gebaute. Die Signatur (.sig) entsteht so immer für genau die Datei, die Installationen herunterladen.
# Sonst könnte zu einem alten Setup die Signatur eines neuen Baus hochgeladen werden: Das Update würde angeboten und
# bei jeder Prüfung abgelehnt.
# Aufruf: release-take-published.sh <tag> <datei>...
set -euo pipefail
tag="$1"; shift
have=$(gh release view "$tag" --json assets --jq '.assets[].name' 2>/dev/null || true)
for f in "$@"; do
  name=$(basename "$f")
  if grep -qxF "$name" <<< "$have"; then
    mkdir -p "$(dirname "$f")"
    gh release download "$tag" --pattern "$name" --dir "$(dirname "$f")" --clobber
    echo "Aus dem Release übernommen: $name"
  fi
done
