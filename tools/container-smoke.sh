#!/usr/bin/env bash
# Prüft ein gebautes Container-Image: Start ohne root, Zustandsabfrage, und dass der Dienst nur über den Proxy
# mit HTTPS antwortet. Aufruf: tools/container-smoke.sh <image>
set -euo pipefail
image="$1"
curl_image="curlimages/curl@sha256:c1fe1679c34d9784c1b0d1e5f62ac0a79fca01fb6377cdd33e90473c6f9f9a69"
net="rm-smoke-$$"
app="rm-smoke-app-$$"

cleanup() { docker rm -f "$app" >/dev/null 2>&1 || true; docker network rm "$net" >/dev/null 2>&1 || true; }
trap cleanup EXIT

docker network create --subnet 172.31.250.0/24 "$net" >/dev/null
docker run -d --name "$app" --network "$net" --ip 172.31.250.20 \
  --read-only --tmpfs /tmp --cap-drop ALL --security-opt no-new-privileges \
  -e Server__TrustedProxies=172.31.250.10 -e AllowedHosts=rm.example.ch "$image" >/dev/null

# Als «proxy» von der eingetragenen Adresse, sonst von einer beliebigen anderen im selben Netz.
status() {
  local ip="$1"; shift
  docker run --rm --network "$net" --ip "$ip" "$curl_image" -s -o /dev/null -w '%{http_code}' "$@" http://172.31.250.20:8080/
}
expect() {
  local want="$1" got="$2" what="$3"
  if [ "$got" = "$want" ]; then echo "ok   $what ($got)"; else echo "FEHLER $what: erwartet $want, erhalten $got"; docker logs "$app" | tail -40; exit 1; fi
}

for i in $(seq 1 30); do
  if docker exec "$app" dotnet /app/ReleaseMaster.dll healthcheck >/dev/null 2>&1; then break; fi
  [ "$i" = 30 ] && { echo "Dienst startet nicht"; docker logs "$app"; exit 1; }
  sleep 2
done
echo "ok   Zustandsabfrage im Container"

uid=$(docker exec "$app" id -u)
[ "$uid" != 0 ] && echo "ok   läuft nicht als root (Benutzer $uid)" || { echo "FEHLER: läuft als root"; exit 1; }
expect 200 "$(status 172.31.250.10 -H 'Host: rm.example.ch' -H 'X-Forwarded-Proto: https')" "über den Proxy mit HTTPS"
expect 403 "$(status 172.31.250.10 -H 'Host: rm.example.ch')" "über den Proxy ohne HTTPS"
expect 403 "$(status 172.31.250.30 -H 'Host: rm.example.ch' -H 'X-Forwarded-Proto: https' -H 'X-Forwarded-For: 172.31.250.10')" "am Proxy vorbei, gefälschte Kopfzeilen"
expect 400 "$(status 172.31.250.10 -H 'Host: fremd.example' -H 'X-Forwarded-Proto: https')" "fremder Hostname"

health=""
for i in $(seq 1 30); do
  health=$(docker inspect -f '{{.State.Health.Status}}' "$app")
  [ "$health" = healthy ] && break
  sleep 3
done
expect healthy "$health" "HEALTHCHECK des Images"
echo "Container-Image $image in Ordnung."
