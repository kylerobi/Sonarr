#!/usr/bin/env bash
# Quick checks that a merge kept what this fork's installed databases and image rely on.
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"
fail=0
bad() { echo "FAIL: $*" >&2; fail=1; }

# Databases already in use have run migration 10001, so it must never be renumbered.
migrations=src/NzbDrone.Core/Datastore/Migration
[ -f "$migrations/10001_add_pack_missing_episodes.cs" ] || bad "migration 10001 is missing or renumbered"
dupes=$(ls "$migrations" | grep '^[0-9]' | sed 's/_.*//' | sort | uniq -d)
[ -z "$dupes" ] || bad "duplicate migration numbers: $dupes"

for path in src/NzbDrone.Core/Download/PartialPacks src/NzbDrone.Core.Test/Download/PartialPacks docker/fork/Dockerfile; do
  [ -e "$path" ] || bad "$path is missing"
done
grep -rq 'ISelectTorrentFiles' src/NzbDrone.Core/Download/Clients/QBittorrent || bad "qBittorrent no longer selects files"
if git grep -nE '^(<<<<<<<|>>>>>>>) ' -- src frontend docker; then bad "conflict markers left"; fi

[ $fail = 0 ] && echo "Fork checks passed."
exit $fail
