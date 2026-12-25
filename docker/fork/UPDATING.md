# Updating the fork

The fork is Sonarr's `develop` branch plus the multi-season pack changes. Updates are merged, never rebased, so both histories stay intact.

1. **Merge:** `scripts/fork/sync-upstream.sh` lists the new Sonarr commits and merges them. It stops on conflicts. Keep both sides' intent, commit, then run `scripts/fork/check-fork.sh`.
2. **Test:** build and run `Sonarr.Core.Test`, including the `PartialPacks` tests. Tests that need `skyhook.sonarr.tv` or `services.sonarr.tv` fail without internet access; compare against plain upstream before ignoring a failure.
3. **Build the image** from the merged source. The build machine is Linux only.
4. **Try the image on a copy of the current config** without network or media access: series, episode, history and settings counts must match, and the log must have no fatal, database or migration errors.
5. **Back up the config**, then change the image tag. Database upgrades are one way, so going back means restoring the backup.

Rules:

- Never renumber or remove migration `10001`. Installed databases have already run it.
- Every image gets a new tag. Don't reuse one or publish `latest`.
- `Build` runs on pull requests into `develop`. Put `[skip ci]` in the last commit message when the tests were already run elsewhere.

## Backup before an upgrade

The image saves the database and `config.xml` to `/config/Backups/pre-upgrade` the first time a different version starts, and keeps one copy. The copy is only replaced once the running version has been in use for a day, and never when going back to an older version. If the backup fails, Sonarr doesn't start and the container log says why. To go back, stop the container, restore the files from the backup (removing newer `-wal` and `-shm` files) and set the previous image tag.
