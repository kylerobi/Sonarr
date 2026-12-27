using System;
using System.Collections.Generic;
using System.Linq;
using NLog;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.MediaFiles.EpisodeImport;

namespace NzbDrone.Core.Tv
{
    public interface IRenumberedEpisodeService
    {
        // The file every episode should have after TheTVDB gave episodes other numbers, empty to leave the files where they are
        Dictionary<(int SeasonNumber, int EpisodeNumber), int> GetFiles(Series series, List<Episode> existingEpisodes, List<Episode> remoteEpisodes);
    }

    // Episodes are updated by number. When TheTVDB takes an episode out of a season, all later ones get another number,
    // and their files would stay behind and end up under the title of the next episode.
    public class RenumberedEpisodeService : IRenumberedEpisodeService
    {
        private const double MatchingMinutes = 1.5;
        private const double DifferentMinutes = 5;

        private readonly IMediaFileService _mediaFileService;
        private readonly Logger _logger;

        public RenumberedEpisodeService(IMediaFileService mediaFileService, Logger logger)
        {
            _mediaFileService = mediaFileService;
            _logger = logger;
        }

        public Dictionary<(int SeasonNumber, int EpisodeNumber), int> GetFiles(Series series, List<Episode> existingEpisodes, List<Episode> remoteEpisodes)
        {
            var none = new Dictionary<(int SeasonNumber, int EpisodeNumber), int>();

            if (existingEpisodes.None(e => e.EpisodeFileId > 0) ||
                !HasUniqueIds(existingEpisodes) ||
                !HasUniqueIds(remoteEpisodes) ||
                existingEpisodes.DistinctBy(e => (e.SeasonNumber, e.EpisodeNumber)).Count() != existingEpisodes.Count)
            {
                return none;
            }

            var remoteById = remoteEpisodes.ToDictionary(e => e.TvdbId);
            var moved = existingEpisodes.Where(e => e.EpisodeFileId > 0 &&
                                                    remoteById.TryGetValue(e.TvdbId, out var remote) &&
                                                    (remote.SeasonNumber != e.SeasonNumber || remote.EpisodeNumber != e.EpisodeNumber))
                                        .ToList();

            if (moved.Empty())
            {
                return none;
            }

            var existingById = existingEpisodes.ToDictionary(e => e.TvdbId);
            var existingByNumber = existingEpisodes.ToDictionary(e => (e.SeasonNumber, e.EpisodeNumber));
            var result = new Dictionary<(int SeasonNumber, int EpisodeNumber), int>();

            foreach (var remote in remoteEpisodes)
            {
                var number = (remote.SeasonNumber, remote.EpisodeNumber);

                if (existingById.TryGetValue(remote.TvdbId, out var sameEpisode))
                {
                    result[number] = sameEpisode.EpisodeFileId;
                }
                else if (existingByNumber.TryGetValue(number, out var sameNumber) && !remoteById.ContainsKey(sameNumber.TvdbId))
                {
                    // Same episode with a new id
                    result[number] = sameNumber.EpisodeFileId;
                }
                else
                {
                    result[number] = 0;
                }
            }

            var before = existingEpisodes.Select(e => e.EpisodeFileId).Where(id => id > 0).Order();
            var after = result.Values.Where(id => id > 0).Order();

            if (!before.SequenceEqual(after))
            {
                _logger.Warn("TheTVDB changed the episode numbers of {0}, but not every file has an episode in the new list. Leaving the files where they are, check that they're the right episodes", series.Title);
                return none;
            }

            // A new number can also be a correction that makes the files right. Only follow it when the files themselves say so.
            var files = _mediaFileService.Get(moved.Select(e => e.EpisodeFileId).Distinct()).ToDictionary(f => f.Id);
            var remoteByNumber = remoteEpisodes.ToDictionary(e => (e.SeasonNumber, e.EpisodeNumber));
            var follow = 0;
            var stay = 0;

            foreach (var episode in moved.Where(e => files.ContainsKey(e.EpisodeFileId)))
            {
                remoteByNumber.TryGetValue((episode.SeasonNumber, episode.EpisodeNumber), out var current);

                switch (Compare(files[episode.EpisodeFileId], remoteById[episode.TvdbId], current))
                {
                    case > 0:
                        follow++;
                        break;
                    case < 0:
                        stay++;
                        break;
                }
            }

            if (follow == 0 || stay > 0)
            {
                _logger.Debug("TheTVDB changed the episode numbers of {0}, leaving the files at their numbers. Files that belong to the new number: {1}, to the old one: {2}", series.Title, follow, stay);
                return none;
            }

            var seasonChanges = moved.Where(e => files.ContainsKey(e.EpisodeFileId) && remoteById[e.TvdbId].SeasonNumber != e.SeasonNumber).ToList();

            foreach (var episode in seasonChanges)
            {
                files[episode.EpisodeFileId].SeasonNumber = remoteById[episode.TvdbId].SeasonNumber;
                _mediaFileService.Update(files[episode.EpisodeFileId]);
            }

            _logger.Info("TheTVDB changed the episode numbers of {0}, moving {1} files along: {2}",
                series.Title,
                moved.Count,
                string.Join(", ", moved.Select(e => $"{e.SeasonNumber}x{e.EpisodeNumber:00} to {remoteById[e.TvdbId].SeasonNumber}x{remoteById[e.TvdbId].EpisodeNumber:00}")));

            return result;
        }

        // Above zero when the file is the renumbered episode, below when it's the one that has its number now
        private static int Compare(EpisodeFile file, Episode renumbered, Episode current)
        {
            var title = file.SceneName.IsNullOrWhiteSpace() ? string.Empty : ReleaseEpisodeTitle.FromRelease(Parser.Parser.ParseTitle(file.SceneName));

            if (title.IsNotNullOrWhiteSpace())
            {
                var isRenumbered = !ReleaseEpisodeTitle.IsGeneric(renumbered.Title) && title == ReleaseEpisodeTitle.Clean(renumbered.Title);
                var isCurrent = current != null && !ReleaseEpisodeTitle.IsGeneric(current.Title) && title == ReleaseEpisodeTitle.Clean(current.Title);

                if (isRenumbered != isCurrent)
                {
                    return isRenumbered ? 1 : -1;
                }
            }

            var minutes = file.MediaInfo?.RunTime.TotalMinutes ?? 0;

            if (minutes <= 0 || current == null || current.Runtime <= 0 || renumbered.Runtime <= 0)
            {
                return 0;
            }

            var offRenumbered = Math.Abs(minutes - renumbered.Runtime);
            var offCurrent = Math.Abs(minutes - current.Runtime);

            if (offRenumbered <= MatchingMinutes && offCurrent >= DifferentMinutes)
            {
                return 1;
            }

            return offCurrent <= MatchingMinutes && offRenumbered >= DifferentMinutes ? -1 : 0;
        }

        private static bool HasUniqueIds(List<Episode> episodes)
        {
            return episodes.All(e => e.TvdbId > 0) && episodes.DistinctBy(e => e.TvdbId).Count() == episodes.Count;
        }
    }
}
