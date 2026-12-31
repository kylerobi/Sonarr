# <img width="24px" src="./Logo/256.png" alt="Sonarr"></img> Sonarr

> [!IMPORTANT]
> This is an independent fork of Sonarr that adds multi-season and partial pack support, and video previews in Manual Import. The Sonarr team has not reviewed or approved these changes.
> Open pull requests and issues for it [in this repository](https://github.com/kylerobi/Sonarr), never at Sonarr/Sonarr, and don't ask the Sonarr team for support with it.

[![Translated](https://translate.servarr.com/widget/servarr/sonarr/svg-badge.svg)](https://translate.servarr.com/engage/servarr/)
[![Backers on Open Collective](https://opencollective.com/Sonarr/backers/badge.svg)](#backers)
[![Sponsors on Open Collective](https://opencollective.com/Sonarr/sponsors/badge.svg)](#sponsors)
[![Mega Sponsors on Open Collective](https://opencollective.com/Sonarr/megasponsors/badge.svg)](#mega-sponsors)

Sonarr is a PVR for Usenet and BitTorrent users. It can monitor multiple RSS feeds for new episodes of your favorite shows and will grab, sort and rename them. It can also be configured to automatically upgrade the quality of files already downloaded when a better quality format becomes available.

## Why use this fork?

Many older and finished shows are only shared as big torrents: "Seasons 1-8", "Complete Series". Official Sonarr doesn't grab those automatically. You have to find one yourself, and it downloads all of it, even if you only need three episodes.

This fork grabs those packs for you and downloads only the episodes you're missing or want to upgrade. When a file needs importing by hand, you can also play it first to see which episode it is.

**It's a good fit if you:**

- are filling in older shows whose single seasons are hard to find or have no seeders
- have gaps across several seasons and would rather use one torrent than dozens
- want to save disk space and bandwidth by not downloading episodes you already have
- use private trackers and want fewer grabs, with packs left to seed

**Stay with official Sonarr if you:**

- don't use qBittorrent, the only client this fork can choose files in
- only download from Usenet
- want support from the Sonarr team

Everything else works as it does in Sonarr's `develop` branch (v5), which this fork follows.

### What's different

| | Official Sonarr | This fork |
| --- | --- | --- |
| Multi-season torrents | Only when you pick one in interactive search | Grabbed automatically |
| What's downloaded from a season or multi-season torrent | Every file | Only the episodes you want, without OVAs and other extras |
| The same episode in two downloads | Both finish | Once one is imported, the episode's file is unchecked in the other, unless it's an upgrade |
| "Complete Series" titles without season numbers | Not recognized as a pack | Recognized as the whole series |
| Automatic search for one episode | Looks for that episode | Looks for the whole season if you need more of it |
| Video previews in Manual Import | None, only the file's name and details | A play button on each file, so you can watch it before importing ([more](#video-previews-in-manual-import)) |

### How it handles packs

- **Finds the right files.** It matches episodes by season folder, episode number, absolute number or episode title, even when the torrent's name doesn't list a season. Anime packs that keep counting across seasons work too, like "S02E33" for the first episode of season 2.
- **Works on single seasons too.** If you only need part of a season, the rest of its torrent is skipped. This includes packs named after a range of episodes, like "001 ~ 220".
- **Skips the extras.** OVAs, creditless openings and endings, and trailers are left out, even when you want every episode in the pack. A file is kept if its name gives the season and number of an episode you want.
- **Imports only finished files.** A file that qBittorrent skipped or has not fully downloaded is never imported, even when the rest of the pack is done. This also applies to folder scans and manual imports.
- **Files episodes under the right number.** If a file's title or length, or the way its release is numbered, shows it's another episode, it waits in the queue for you to choose the episode instead of being imported under the wrong one. When TheTVDB renumbers episodes you already have, their files move along if the files themselves show they belong to the new number.
- **Doesn't download an episode twice.** Once an episode is imported, its file is unchecked in other torrents still downloading it, unless it would be an upgrade. This covers single episodes, season packs and multi-season packs.
- **Starts fresh when you grab a pack again.** If you removed a torrent and it's grabbed again later, only the episodes wanted this time are downloaded, not those from earlier grabs.
- **Unchecks files, doesn't stop torrents.** The rest of the torrent keeps downloading, and what it already has keeps seeding.
- **Survives restarts.** It checks your library again after Sonarr or qBittorrent restarts, so nothing is missed in between.
- **Uses what you already have.** Before searching, it takes missing episodes and better quality copies from a multi-season pack that's already in qBittorrent, finished or not. It goes by the quality in each file's name, takes only what's better than the copy you have, and leaves the pack seeding.
- **Fills the gaps.** Episodes a pack turns out not to have are searched for separately.
- **Keeps going when it isn't sure.** If it can't match every file to an episode, it unchecks only the ones that are clearly other episodes and downloads the rest.
- **Avoids mix-ups with sequels.** Automatic searches reject a release that an indexer lists under your show's ID when its title looks like a sequel or spin-off.
- **Looks after your ratio.** If a pack turns out to have none of the episodes you want but has already downloaded something, it's left to seed instead of being removed.

### Video previews in Manual Import

When a file's name doesn't tell you which episode it is, press the play button next to it in Manual Import. A player opens where you can skip to any point, such as the title card.

- **Plays most formats.** The video is converted to a small 480p version while you watch, so files that browsers can't normally play, like 4K HDR in MKV, work too. Disc images (ISO, IMG) and VOB files can't be previewed.
- **Leaves nothing behind.** The file itself isn't changed, no converted video is saved to disk, and converting stops when you close the player.
- **Goes easy on the server.** Only a few seconds are converted at a time, at low priority, with at most two conversions running at once. Large 4K files take a few seconds longer to start.
- **Handles unfinished files.** If part of a file is damaged or not downloaded yet, you see a message and can skip to another part.

There's nothing to turn on. Previews need `ffmpeg`, which the Docker image includes. Without Docker, install `ffmpeg` so that Sonarr can find it in the `PATH`, or put it in the same folder as Sonarr. Without it, everything else still works.

### Settings

You'll find these in **Settings > Download Clients**, under **Multi-Season Packs**. The defaults work without changing anything.

| Setting | What it does | Default |
| --- | --- | --- |
| Download Wanted Parts of Multi-Season Packs | Turns on automatic grabbing of multi-season packs, partial downloads, and skipping extras and duplicates | On |
| Multi-Season Pack Preference | How strongly to favor packs over single-season releases | Prefer Fewest Multi-Season Packs |
| Prefer Multi-Season Packs Over Quality | Picks a pack even when another release has better quality | Off |
| Use Multi-Season Packs Already in the Download Client First | Before searching, takes missing episodes and better quality copies from a multi-season pack that's already in the download client, finished or not | On |
| Uncheck Duplicate Files That Already Started | Unchecks a duplicate episode even if it's partly downloaded. When off, files that already started finish | On |
| Prefer Season Packs Over Quality | Picks a season pack even when single episodes have better quality | Off |
| Search Whole Season For One Episode | Searches the season when you need more than one of its episodes | On |

Your quality profile still decides which releases are allowed.

### qBittorrent tags

This fork uses these tags to keep track of torrents. Leave them in place while a torrent is downloading.

| Tag | Meaning |
| --- | --- |
| `sonarr-selecting` | Added stopped until its files are chosen, then started. Magnet links wait for their file list first |
| `sonarr-partial` | Only the files of the episodes you want were chosen |
| `sonarr-choose-files` | Has none of the episodes you want. It's removed on the next check, or left to seed if it already downloaded something |

There's also a **Multi-Season Pack** filter in interactive search. In **Settings > Media Management**, season packs may replace a season if they improve any of its episodes, where official Sonarr requires all of them by default.

### Before you switch

- **Back up first.** Official Sonarr can't open the database once this fork has upgraded it, so going back means restoring your backup.
- **Pack searches have limits.** Searching specifically for multi-season packs works for Standard series on Torznab indexers, not for Anime or Daily series.

## Getting Started

- [Download/Installation](https://sonarr.tv/#downloads-v3)
- [FAQ](https://wiki.servarr.com/sonarr/faq)
- [Wiki](https://wiki.servarr.com/Sonarr)
- [API Documentation](https://sonarr.tv/docs/api)
- [Donate](https://sonarr.tv/donate)

### Docker

Build an image of this fork, based on [linuxserver/sonarr](https://docs.linuxserver.io/images/docker-sonarr/), from the repository root:

```sh
docker build -f docker/fork/Dockerfile -t sonarr-multi-season .
```

It takes the same settings and `/config` folder as linuxserver/sonarr, and adds `ffmpeg` for video previews. Back up `/config` first, because an upgraded database can't be opened by an older or official Sonarr version.

## Support

Note: GitHub Issues are for Bugs and Feature Requests Only

- [Forums](https://forums.sonarr.tv/)
- [Discord](https://discord.gg/M6BvZn5)
- [GitHub - Bugs and Feature Requests Only](https://github.com/kylerobi/Sonarr/issues)
- [IRC](https://web.libera.chat/?channels=#sonarr)
- [Reddit](https://www.reddit.com/r/sonarr)
- [Wiki](https://wiki.servarr.com/sonarr)

## Features

### Current Features

- Support for major platforms: Windows, Linux, macOS, Raspberry Pi, etc.
- Automatically detects new episodes
- Can scan your existing library and download any missing episodes
- Can watch for better quality of the episodes you already have and do an automatic upgrade. _eg. from DVD to Blu-Ray_
- Automatic failed download handling will try another release if one fails
- Manual search so you can pick any release or to see why a release was not downloaded automatically
- Fully configurable episode renaming
- Full integration with SABnzbd and NZBGet
- Full integration with Kodi, Plex (notification, library update, metadata)
- Full support for specials and multi-episode releases
- And a beautiful UI

## Contributing

### Development

This fork is maintained by [kylerobi](https://github.com/kylerobi). [Contribute](CONTRIBUTING.md).

It exists thanks to all the people who contribute to the original Sonarr:

<a href="https://github.com/Sonarr/Sonarr/graphs/contributors"><img src="https://opencollective.com/Sonarr/contributors.svg?width=890&button=false" /></a>

### Supporters

This project would not be possible without the support of our users and software providers.
[**Become a sponsor or backer**](https://opencollective.com/sonarr) to help us out!

#### Mega Sponsors

[![Sponsors](https://opencollective.com/sonarr/tiers/mega-sponsor.svg?width=890)](https://opencollective.com/sonarr/contribute/mega-sponsor-21443/checkout)

#### Sponsors

[![Flexible Sponsors](https://opencollective.com/sonarr/sponsors.svg?width=890)](https://opencollective.com/sonarr/contribute/sponsor-21457/checkout)

#### Backers

[![Backers](https://opencollective.com/sonarr/backers.svg?width=890)](https://opencollective.com/sonarr/contribute/backer-21442/checkout)

#### JetBrains

Thank you to [<img src="https://resources.jetbrains.com/storage/products/company/brand/logos/jetbrains.png" alt="JetBrains" width="96">](http://www.jetbrains.com/) for providing us with free licenses to their great tools

[<img src="https://resources.jetbrains.com/storage/products/company/brand/logos/TeamCity.png" alt="TeamCity" width="64">](http://www.jetbrains.com/teamcity/)

[<img src="https://resources.jetbrains.com/storage/products/company/brand/logos/ReSharper.png" alt="ReSharper" width="64">](http://www.jetbrains.com/resharper/)

[<img src="https://resources.jetbrains.com/storage/products/company/brand/logos/dotTrace.png" alt="dotTrace" width="64">](http://www.jetbrains.com/dottrace/)

[<img src="https://resources.jetbrains.com/storage/products/company/brand/logos/Rider.png" alt="Rider" width="64">](http://www.jetbrains.com/rider/)

### Licenses

- [GNU GPL v3](http://www.gnu.org/licenses/gpl.html)
- Copyright 2010-2025
