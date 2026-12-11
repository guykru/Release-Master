#!/usr/bin/env bash
# Lädt Dateien zu einem bestehenden GitHub-Release hoch, die dort noch fehlen. Vorhandene bleiben unverändert,
# damit ein zweiter Lauf für dasselbe Tag keine schon verteilten Setups oder Signaturen ersetzt.
# Aufruf: release-upload-missing.sh <tag> <datei>...
set -euo pipefail
tag="$1"; shift
have=$(gh release view "$tag" --json assets --jq '.assets[].name')
upload=()
for f in "$@"; do
  name=$(basename "$f")
  if grep -qxF "$name" <<< "$have"; then
    echo "Schon im Release: $name"
  else
    upload+=("$f")
  fi
done
# Signaturen zuletzt: Die App bietet ein Setup erst an, wenn auch seine .sig da ist.
sorted=()
for f in "${upload[@]}"; do [[ "$f" == *.sig ]] || sorted+=("$f"); done
for f in "${upload[@]}"; do [[ "$f" == *.sig ]] && sorted+=("$f"); done
if [ ${#sorted[@]} -gt 0 ]; then
  for f in "${sorted[@]}"; do gh release upload "$tag" "$f"; echo "Hochgeladen: $(basename "$f")"; done
fi
