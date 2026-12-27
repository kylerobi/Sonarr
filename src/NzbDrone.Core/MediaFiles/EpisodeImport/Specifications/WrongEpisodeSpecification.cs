using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NLog;
using NzbDrone.Common.Disk;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.Download;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Tv;

namespace NzbDrone.Core.MediaFiles.EpisodeImport.Specifications
{
    // Release groups and TheTVDB don't always number a show the same way. When a file clearly is another episode than
    // the one its number leads to, it's held for the user instead of being filed under the wrong episode.
    public class WrongEpisodeSpecification : IImportDecisionEngineSpecification
    {
        // How close a file has to be to the length of the other episode
        private const double MatchingMinutes = 1.5;

        // How far it has to be from the episode it was matched to, when the other numbering of the show gives another episode
        private const double OtherNumberingMinutes = 3;

        // Neighbouring episodes have no other reason to be right, so the length has to be far off
        private const double NeighbourMinutes = 5;
        private const double NeighbourRatio = 0.35;
        private const int NeighbourDistance = 2;

        private readonly IEpisodeService _episodeService;
        private readonly IDiskProvider _diskProvider;
        private readonly Logger _logger;

        public WrongEpisodeSpecification(IEpisodeService episodeService, IDiskProvider diskProvider, Logger logger)
        {
            _episodeService = episodeService;
            _diskProvider = diskProvider;
            _logger = logger;
        }

        public ImportSpecDecision IsSatisfiedBy(LocalEpisode localEpisode, DownloadClientItem downloadClientItem)
        {
            if (localEpisode.ExistingFile || localEpisode.Episodes.Count != 1)
            {
                return ImportSpecDecision.Accept();
            }

            var episode = localEpisode.Episodes.Single();

            if (episode.SeasonNumber == 0)
            {
                return ImportSpecDecision.Accept();
            }

            var others = _episodeService.GetEpisodeBySeries(localEpisode.Series.Id)
                                        .Where(e => e.Id != episode.Id && e.SeasonNumber > 0)
                                        .ToList();

            var titles = GetEpisodeTitles(localEpisode);

            if (!ReleaseEpisodeTitle.IsGeneric(episode.Title) && titles.Contains(ReleaseEpisodeTitle.Clean(episode.Title)))
            {
                _logger.Debug("Name has the title of the matched episode, skipping check");
                return ImportSpecDecision.Accept();
            }

            return CheckTitle(localEpisode, episode, others, titles) ??
                   CheckOtherNumbering(localEpisode, episode, others) ??
                   CheckRuntime(localEpisode, episode, others) ??
                   ImportSpecDecision.Accept();
        }

        private ImportSpecDecision CheckTitle(LocalEpisode localEpisode, Episode episode, List<Episode> others, List<string> titles)
        {
            var expected = ReleaseEpisodeTitle.Clean(episode.Title);

            // Titles are often shortened or have more words after them
            if (expected.IsNotNullOrWhiteSpace() && titles.Any(t => t.StartsWith(expected) || expected.StartsWith(t)))
            {
                return null;
            }

            foreach (var title in titles)
            {
                var matches = others.Where(e => !ReleaseEpisodeTitle.IsGeneric(e.Title) && ReleaseEpisodeTitle.Clean(e.Title) == title).ToList();

                if (matches.Count == 1)
                {
                    return Hold(localEpisode, episode, matches.Single(), $"its name says '{matches.Single().Title}'");
                }
            }

            return null;
        }

        private ImportSpecDecision CheckOtherNumbering(LocalEpisode localEpisode, Episode episode, List<Episode> others)
        {
            var fileInfo = localEpisode.FileEpisodeInfo;

            if (!localEpisode.Series.UseSceneNumbering ||
                fileInfo == null ||
                fileInfo.EpisodeNumbers.Length != 1 ||
                fileInfo.SeasonNumbers.Count != 1)
            {
                return null;
            }

            var season = fileInfo.SeasonNumbers.Single();
            var number = fileInfo.EpisodeNumbers.Single();

            // Only when the number was translated, and TheTVDB has an episode with that very number too
            if (episode.SeasonNumber == season && episode.EpisodeNumber == number)
            {
                return null;
            }

            var other = others.FirstOrDefault(e => e.SeasonNumber == season && e.EpisodeNumber == number);

            if (other == null)
            {
                return null;
            }

            if (IsOff(localEpisode, episode, OtherNumberingMinutes) && IsClose(localEpisode, other))
            {
                return Hold(localEpisode, episode, other, $"it's {Minutes(localEpisode):0} minutes long");
            }

            // The release has more episodes in this season than the scene numbering knows, so it uses TheTVDB's numbers
            var sceneNumbers = others.Append(episode)
                                     .Where(e => e.SceneSeasonNumber == season && e.SceneEpisodeNumber.HasValue)
                                     .Select(e => e.SceneEpisodeNumber.Value)
                                     .ToHashSet();

            var unknown = GetReleaseEpisodeNumbers(localEpisode, season)
                .Where(n => !sceneNumbers.Contains(n) && others.Any(e => e.SeasonNumber == season && e.EpisodeNumber == n))
                .ToList();

            // A length that fits the matched episode, and only that one, is better evidence than the number of files
            if (unknown.Any() && !(IsClose(localEpisode, episode) && IsOff(localEpisode, other, OtherNumberingMinutes)))
            {
                return Hold(localEpisode, episode, other, $"the release has more episodes in season {season} than the scene numbering");
            }

            return null;
        }

        private ImportSpecDecision CheckRuntime(LocalEpisode localEpisode, Episode episode, List<Episode> others)
        {
            if (!IsOff(localEpisode, episode, Math.Max(NeighbourMinutes, episode.Runtime * NeighbourRatio)))
            {
                return null;
            }

            var neighbour = others.Where(e => e.SeasonNumber == episode.SeasonNumber &&
                                              Math.Abs(e.EpisodeNumber - episode.EpisodeNumber) <= NeighbourDistance &&
                                              IsClose(localEpisode, e))
                                  .OrderBy(e => Math.Abs(e.EpisodeNumber - episode.EpisodeNumber))
                                  .ThenBy(e => e.EpisodeNumber)
                                  .FirstOrDefault();

            return neighbour == null ? null : Hold(localEpisode, episode, neighbour, $"it's {Minutes(localEpisode):0} minutes long instead of {episode.Runtime}");
        }

        private static List<string> GetEpisodeTitles(LocalEpisode localEpisode)
        {
            var infos = new List<ParsedEpisodeInfo> { localEpisode.FileEpisodeInfo };

            if (!localEpisode.OtherVideoFiles)
            {
                infos.Add(localEpisode.FolderEpisodeInfo);
                infos.Add(localEpisode.DownloadClientEpisodeInfo);
            }

            return infos.Select(ReleaseEpisodeTitle.FromRelease)
                        .Append(ReleaseEpisodeTitle.FromEmbeddedTitle(localEpisode.MediaInfo?.Title))
                        .Where(t => t.IsNotNullOrWhiteSpace())
                        .ToList();
        }

        private IEnumerable<int> GetReleaseEpisodeNumbers(LocalEpisode localEpisode, int season)
        {
            if (!localEpisode.OtherVideoFiles)
            {
                return [];
            }

            return _diskProvider.GetFiles(Path.GetDirectoryName(localEpisode.Path), false)
                                .Where(f => MediaFileExtensions.Extensions.Contains(Path.GetExtension(f)))
                                .Select(f => Parser.Parser.ParseTitle(Path.GetFileNameWithoutExtension(f)))
                                .Where(i => i != null && i.SeasonNumbers.Count == 1 && i.SeasonNumbers.Single() == season)
                                .SelectMany(i => i.EpisodeNumbers)
                                .Distinct();
        }

        private static double Minutes(LocalEpisode localEpisode)
        {
            return localEpisode.MediaInfo?.RunTime.TotalMinutes ?? 0;
        }

        private static bool IsClose(LocalEpisode localEpisode, Episode episode)
        {
            return episode.Runtime > 0 && Minutes(localEpisode) > 0 && Math.Abs(Minutes(localEpisode) - episode.Runtime) <= MatchingMinutes;
        }

        private static bool IsOff(LocalEpisode localEpisode, Episode episode, double minutes)
        {
            return episode.Runtime > 0 && Minutes(localEpisode) > 0 && Math.Abs(Minutes(localEpisode) - episode.Runtime) >= minutes;
        }

        private ImportSpecDecision Hold(LocalEpisode localEpisode, Episode episode, Episode other, string reason)
        {
            _logger.Debug("{0} was matched to {1}x{2:00}, but looks like {3}x{4:00}: {5}", localEpisode.Path, episode.SeasonNumber, episode.EpisodeNumber, other.SeasonNumber, other.EpisodeNumber, reason);

            return ImportSpecDecision.Reject(ImportRejectionReason.WrongEpisode,
                "Matched to episode {0}x{1:00}, but it looks like {2}x{3:00}: {4}. Import it manually with the right episode",
                episode.SeasonNumber,
                episode.EpisodeNumber,
                other.SeasonNumber,
                other.EpisodeNumber,
                reason);
        }
    }
}
