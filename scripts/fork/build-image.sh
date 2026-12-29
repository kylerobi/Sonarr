#!/usr/bin/env bash
# Tests the source, builds the image and checks that it starts and upgrades. Doesn't push.
# Usage: build-image.sh IMAGE:TAG VERSION [PREVIOUS_IMAGE:TAG]
set -euo pipefail
image=$1 version=$2 previous=${3:-}
cd "$(dirname "$0")/../.."
name=sonarr-check-$$

cleanup() { docker rm -f "$name" >/dev/null 2>&1 || true; docker volume rm "$name" >/dev/null 2>&1 || true; }
trap cleanup EXIT

# No network and no ports, so a check can't reach anything.
start() {
  docker rm -f "$name" >/dev/null 2>&1 || true
  docker run -d --name "$name" --network none -v "$name:/config" "$1" >/dev/null
  for _ in $(seq 60); do
    if docker exec "$name" curl -fsS http://localhost:8989/ping >/dev/null 2>&1; then return 0; fi
    sleep 2
  done
  echo "FAIL: $1 did not start" >&2; docker logs --tail 40 "$name" >&2; return 1
}

# Refresh the small base image; the large SDK image stays cached.
docker pull -q lscr.io/linuxserver/sonarr:latest || echo "Using the cached base image."
docker build -f docker/fork/Dockerfile --target tests --build-arg "SONARR_VERSION=$version" .
docker build -f docker/fork/Dockerfile --build-arg "SONARR_VERSION=$version" -t "$image" .

if [ -n "$previous" ]; then start "$previous"; docker stop -t 30 "$name" >/dev/null; fi
start "$image"
logs=$(docker logs "$name" 2>&1)
grep -qF "Version $version" <<< "$logs" || { echo "FAIL: Sonarr did not report version $version" >&2; exit 1; }
if grep -E '\[Fatal\]|SQLiteException|Migration.*(failed|error)' <<< "$logs"; then echo "FAIL: errors at startup" >&2; exit 1; fi
docker exec -u abc "$name" /app/sonarr/bin/ffprobe -version >/dev/null || { echo "FAIL: Sonarr's user can't run ffprobe" >&2; exit 1; }
filters=$(docker exec -u abc "$name" ffmpeg -hide_banner -filters) || { echo "FAIL: Sonarr's user can't run ffmpeg" >&2; exit 1; }
for filter in tonemap zscale; do
  grep -qw "$filter" <<< "$filters" || { echo "FAIL: ffmpeg has no $filter filter" >&2; exit 1; }
done
docker exec -u abc "$name" sh -c 'ffmpeg -v error -f lavfi -i testsrc=d=1 -f lavfi -i sine=d=1 -c:v libx264 -c:a aac -f mpegts - | wc -c | grep -qvx 0' || { echo "FAIL: ffmpeg can't make a preview" >&2; exit 1; }
if [ -n "$previous" ]; then
  docker exec "$name" sh -c 'ls /config/Backups/pre-upgrade/*.tar.gz' || { echo "FAIL: no backup before the upgrade" >&2; exit 1; }
fi
echo "Image checks passed: $image"
