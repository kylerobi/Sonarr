#!/usr/bin/env bash
# Runs before Sonarr starts. When the image is newer than the one that last used /config,
# it saves the database and settings, because database upgrades can't be undone.
# Only the copy from the last version that worked is kept.
CONFIG=${CONFIG_DIR:-/config}
NEW=$(cat "${VERSION_FILE:-/app/sonarr/fork_version}" 2>/dev/null)
MARKER=$CONFIG/.fork_version # written once per version, so its age is how long that version has been in use
DIR=$CONFIG/Backups/pre-upgrade
OLD=$(cat "$MARKER" 2>/dev/null | tr -cd '0-9.')

[ -n "$NEW" ] || exit 0
[ "$OLD" != "$NEW" ] || exit 0

backup() {
  local name files=() f
  name=$DIR/sonarr_${OLD:-unknown}_to_${NEW}_$(date +%Y%m%d-%H%M%S).tar.gz
  # The -wal file can hold changes that aren't in the main file yet, so keep them together.
  for f in sonarr.db sonarr.db-wal sonarr.db-shm config.xml; do
    [ -e "$CONFIG/$f" ] && files+=("$f")
  done
  (umask 077; mkdir -p "$DIR" && tar -czf "$name.part" -C "$CONFIG" "${files[@]}") &&
    gzip -t "$name.part" && mv "$name.part" "$name" &&
    chown --reference="$CONFIG/sonarr.db" "$DIR" "$name" 2>/dev/null
  [ -s "$name" ] || { rm -f "$name.part"; return 1; }
  echo "[pre-upgrade] Saved $name"
  find "$DIR" -maxdepth 1 -name 'sonarr_*.tar.gz' ! -path "$name" -exec rm -f {} +
}

have_copy() { ls "$DIR"/sonarr_*.tar.gz >/dev/null 2>&1; }

if [ -s "$CONFIG/sonarr.db" ]; then
  if have_copy && [ "$(printf '%s\n' "$OLD" "$NEW" | sort -V | tail -1)" != "$NEW" ]; then
    echo "[pre-upgrade] Going back from $OLD to $NEW. Keeping the saved copy as it is."
  elif have_copy && [ -z "$(find "$MARKER" -mmin +1440 2>/dev/null)" ]; then
    echo "[pre-upgrade] $OLD ran for less than a day. Keeping the copy from the version before it."
  else
    # Without a backup there is no way back, so don't let Sonarr start and upgrade.
    until backup; do
      echo "[pre-upgrade] BACKUP FAILED. Sonarr will not start until it works. Check free space and permissions on $CONFIG. Retrying in 60 seconds."
      sleep "${RETRY_SECONDS:-60}"
    done
  fi
fi
echo "$NEW" > "$MARKER"
