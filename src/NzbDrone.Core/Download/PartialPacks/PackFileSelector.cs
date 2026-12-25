using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NLog;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Tv;

namespace NzbDrone.Core.Download.PartialPacks
{
    public interface IPackFileSelector
    {
        PackFileSelectionResult Select(Series series, IReadOnlyCollection<int> wantedEpisodeIds, List<TorrentFileSelection> files);
    }

    public class PackFileSelectionResult
    {
        /// <summary>
        /// Indexes of the files to download. Every other file can be skipped.
        /// </summary>
        public HashSet<int> WantedFiles { get; } = new();

        /// <summary>
        /// Wanted episodes that are in the files to download.
        /// </summary>
        public HashSet<int> CoveredEpisodeIds { get; } = new();

        /// <summary>
        /// False when the files couldn't be matched to the wanted episodes, so the whole torrent should be downloaded.
        /// </summary>
        public bool Matched { get; set; }

        /// <summary>
        /// True when every video file is clearly another episode or from another season, so the torrent has none of the wanted episodes.
        /// </summary>
        public bool OnlyOtherEpisodes { get; set; }
    }

    public class PackFileSelector : IPackFileSelector
    {
        private static readonly Regex SeasonFolderRegex = new(@"(?<![a-z0-9])(?:s|season|series|saison|staffel|temporada)[ ._-]*(?<season>\d{1,2})(?![0-9])(?!x\d|[ ._-]*e\d)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex SeasonRangeRegex = new(@"(?:s|season)[ ._-]*\d{1,2}[ ._]*(?:-|to|&)[ ._]*(?:s|season)?[ ._-]*\d{1,2}(?![0-9])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex EpisodeFileNameRegex = new(@"^(?:(?:e|ep|episode)[ ._-]*)?(?<episode>\d{1,3})(?![0-9])(?![ ._-]*(?:p|i)\b)|(?<![a-z0-9])(?:e|ep|episode)[ ._-]*(?<episode>\d{1,3})(?![0-9])", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly string[] SeasonWords =
        {
            "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten",
            "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen", "twenty"
        };

        private static readonly string[] OrdinalWords =
        {
            "first", "second", "third", "fourth", "fifth", "sixth", "seventh", "eighth", "ninth", "tenth",
            "eleventh", "twelfth", "thirteenth", "fourteenth", "fifteenth", "sixteenth", "seventeenth", "eighteenth", "nineteenth", "twentieth"
        };

        private static readonly Regex WordedSeasonRegex = new(@"(?<![a-z0-9])(?:season|series|saison|staffel)[ ._-]*(?<word>" + string.Join("|", SeasonWords) + @")(?![a-z0-9])|(?<![a-z0-9])(?<ordinal>" + string.Join("|", OrdinalWords) + @")[ ._-]*(?:season|series)(?![a-z0-9])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex NonWordRegex = new(@"[^a-z0-9]+", RegexOptions.Compiled);

        private readonly IParsingService _parsingService;
        private readonly IEpisodeService _episodeService;
        private readonly Logger _logger;

        public PackFileSelector(IParsingService parsingService, IEpisodeService episodeService, Logger logger)
        {
            _parsingService = parsingService;
            _episodeService = episodeService;
            _logger = logger;
        }

        public PackFileSelectionResult Select(Series series, IReadOnlyCollection<int> wantedEpisodeIds, List<TorrentFileSelection> files)
        {
            var result = new PackFileSelectionResult();
            var wanted = wantedEpisodeIds.ToHashSet();
            var videoExtensions = MediaFileExtensions.Extensions;

            var videos = files.Where(f => videoExtensions.Contains(Path.GetExtension(f.RelativePath))).ToList();
            var unknownVideos = new List<TorrentFileSelection>();
            var wantedVideos = new List<TorrentFileSelection>();
            var unwantedVideoDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seriesEpisodes = new Lazy<List<Episode>>(() => _episodeService.GetEpisodeBySeries(series.Id));

            foreach (var video in videos)
            {
                var episodeIds = GetEpisodeIds(series, video.RelativePath, seriesEpisodes);

                if (episodeIds == null)
                {
                    unknownVideos.Add(video);
                    continue;
                }

                if (episodeIds.Any(wanted.Contains))
                {
                    wantedVideos.Add(video);
                    result.CoveredEpisodeIds.UnionWith(episodeIds.Where(wanted.Contains));
                }
                else
                {
                    unwantedVideoDirectories.Add(GetDirectory(video.RelativePath));
                }
            }

            if (wantedVideos.Empty())
            {
                _logger.Debug("None of the {0} video files could be matched to the wanted episodes", videos.Count);

                var wantedSeasons = seriesEpisodes.Value.Where(e => wanted.Contains(e.Id)).Select(e => e.SeasonNumber).ToHashSet();

                // A file that couldn't be matched may still be a wanted episode, unless it's clearly from another season
                result.OnlyOtherEpisodes = videos.Any() &&
                                           wantedSeasons.Any() &&
                                           unknownVideos.All(v => GetSeason(series, v.RelativePath) is { } season && !wantedSeasons.Contains(season));

                return result;
            }

            result.Matched = true;

            // A wanted episode without a file may be in one of the files that couldn't be matched, so get those too,
            // but only from the seasons it could be in: never a file that's clearly from another season
            var uncovered = wanted.Where(id => !result.CoveredEpisodeIds.Contains(id)).ToHashSet();

            if (unknownVideos.Any() && uncovered.Any())
            {
                var uncoveredSeasons = seriesEpisodes.Value.Where(e => uncovered.Contains(e.Id)).Select(e => e.SeasonNumber).ToHashSet();
                var directoriesWithWanted = wantedVideos.Select(v => GetDirectory(v.RelativePath)).ToHashSet(StringComparer.OrdinalIgnoreCase);

                var candidates = unknownVideos.Where(v =>
                {
                    var season = GetSeason(series, v.RelativePath);

                    return season.HasValue
                        ? uncoveredSeasons.Contains(season.Value)
                        : directoriesWithWanted.Contains(GetDirectory(v.RelativePath));
                }).ToList();

                if (candidates.Any())
                {
                    _logger.Debug("Not every wanted episode was found, also downloading {0} video files of those seasons that couldn't be matched to an episode", candidates.Count);
                    wantedVideos.AddRange(candidates);
                }
            }

            result.WantedFiles.UnionWith(wantedVideos.Select(v => v.Index));

            var wantedDirectories = wantedVideos.Select(v => GetDirectory(v.RelativePath)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var wantedNames = wantedVideos.Select(v => WithoutExtension(v.RelativePath)).ToList();

            // Subtitles and other extras go with the video they belong to.
            foreach (var file in files.Except(videos))
            {
                var directory = GetDirectory(file.RelativePath);

                var belongsToWantedVideo = wantedNames.Any(name => file.RelativePath.StartsWith(name, StringComparison.OrdinalIgnoreCase));
                var videoDirectory = GetNearestVideoDirectory(directory, wantedDirectories, unwantedVideoDirectories);
                var inWantedOnlyDirectory = videoDirectory != null &&
                                            wantedDirectories.Contains(videoDirectory) &&
                                            !unwantedVideoDirectories.Contains(videoDirectory);

                if (belongsToWantedVideo || inWantedOnlyDirectory)
                {
                    result.WantedFiles.Add(file.Index);
                }
            }

            return result;
        }

        private List<int> GetEpisodeIds(Series series, string relativePath, Lazy<List<Episode>> seriesEpisodes)
        {
            try
            {
                var parsed = Parser.Parser.ParsePath(relativePath);

                if (parsed == null || parsed.FullSeason)
                {
                    return GetEpisodeIdsFromNames(series, relativePath, seriesEpisodes);
                }

                // "Season 2/01.mkv" parses as absolute episode 1. When a folder names the season, try that first.
                var absoluteOnly = parsed.IsAbsoluteNumbering && parsed.EpisodeNumbers.Empty();
                var triedNames = absoluteOnly && GetSeasonFromFolders(GetDirectory(relativePath), series).HasValue;

                if (triedNames)
                {
                    var fromNames = GetEpisodeIdsFromNames(series, relativePath, seriesEpisodes);

                    if (fromNames != null)
                    {
                        return fromNames;
                    }
                }

                var episodes = _parsingService.GetEpisodes(parsed, series, true);

                if (episodes.Any())
                {
                    return episodes.Select(e => e.Id).ToList();
                }

                return triedNames ? null : GetEpisodeIdsFromNames(series, relativePath, seriesEpisodes);
            }
            catch (Exception ex)
            {
                _logger.Debug(ex, "Couldn't parse {0}", relativePath);

                return null;
            }
        }

        // Packs often name only the season in a folder ("S02", "Season Two", "Show S02 1080p", or the season's own title)
        // and number or title the files inside it ("05.mkv", "Episode 5.mkv", "05 - Name.mkv", "Name.mkv").
        private List<int> GetEpisodeIdsFromNames(Series series, string relativePath, Lazy<List<Episode>> seriesEpisodes)
        {
            var fileName = Path.GetFileNameWithoutExtension(Normalize(relativePath));
            var seasonNumber = GetSeasonFromFolders(GetDirectory(relativePath), series);

            if (seasonNumber.HasValue)
            {
                foreach (var episodeNumber in GetEpisodesFromFileName(fileName, seasonNumber.Value))
                {
                    var parsed = new ParsedEpisodeInfo
                    {
                        ReleaseTitle = relativePath,
                        SeriesTitle = series.Title,
                        SeasonNumbers = new List<int> { seasonNumber.Value },
                        EpisodeNumbers = new[] { episodeNumber }
                    };

                    var episodes = _parsingService.GetEpisodes(parsed, series, true);

                    if (episodes.Any())
                    {
                        _logger.Trace("Matched {0} to S{1:00}E{2:00} using its folder name", relativePath, seasonNumber.Value, episodeNumber);

                        return episodes.Select(e => e.Id).ToList();
                    }
                }
            }

            // Without a season folder, a bare number ("27.mkv", "Show.E27.mkv") is most likely an absolute episode number,
            // as in anime packs that keep every episode in one folder.
            if (!seasonNumber.HasValue)
            {
                var absoluteMatch = EpisodeFileNameRegex.Match(fileName);

                if (absoluteMatch.Success && int.TryParse(absoluteMatch.Groups["episode"].Value, out var absoluteNumber) && absoluteNumber > 0)
                {
                    var parsed = new ParsedEpisodeInfo
                    {
                        ReleaseTitle = relativePath,
                        SeriesTitle = series.Title,
                        AbsoluteEpisodeNumbers = new[] { absoluteNumber }
                    };

                    var episodes = _parsingService.GetEpisodes(parsed, series, true);

                    if (episodes.Any())
                    {
                        _logger.Trace("Matched {0} to absolute episode {1}", relativePath, absoluteNumber);

                        return episodes.Select(e => e.Id).ToList();
                    }
                }
            }

            var byTitle = GetEpisodeByTitle(fileName, seasonNumber, seriesEpisodes.Value);

            if (byTitle != null)
            {
                _logger.Trace("Matched {0} to S{1:00}E{2:00} using the episode title", relativePath, byTitle.SeasonNumber, byTitle.EpisodeNumber);

                return new List<int> { byTitle.Id };
            }

            return null;
        }

        // The longest episode title found as whole words in the file name wins. Titles shared by
        // more than one episode (or too short to be meaningful) are never used to guess.
        private static Episode GetEpisodeByTitle(string fileName, int? seasonNumber, List<Episode> seriesEpisodes)
        {
            var name = " " + Clean(fileName) + " ";
            var candidates = seriesEpisodes
                .Where(e => e.SeasonNumber > 0 && (!seasonNumber.HasValue || e.SeasonNumber == seasonNumber.Value))
                .Select(e => new { Episode = e, Title = Clean(e.Title) })
                .Where(e => e.Title.Length >= 4 && e.Title.Any(char.IsLetter))
                .ToList();

            var matches = candidates.Where(e => name.Contains(" " + e.Title + " ")).ToList();

            if (matches.Empty())
            {
                return null;
            }

            var longest = matches.Max(e => e.Title.Length);
            var best = matches.Where(e => e.Title.Length == longest).ToList();

            if (best.Count != 1 || candidates.Count(e => e.Title == best[0].Title) != 1)
            {
                return null;
            }

            return best[0].Episode;
        }

        private static string Clean(string text)
        {
            if (text.IsNullOrWhiteSpace())
            {
                return string.Empty;
            }

            return NonWordRegex.Replace(text.ToLowerInvariant().RemoveDiacritics().Replace("'", string.Empty).Replace("\u2019", string.Empty).Replace("&", " and "), " ").Trim();
        }

        private static int? GetSeason(Series series, string relativePath)
        {
            try
            {
                var parsed = Parser.Parser.ParsePath(relativePath);

                if (parsed != null && parsed.SeasonNumbers.Count == 1 && parsed.EpisodeNumbers.Any())
                {
                    return parsed.SeasonNumbers[0];
                }
            }
            catch (Exception)
            {
                // Falls back to the folder names
            }

            return GetSeasonFromFolders(GetDirectory(relativePath), series);
        }

        private static int? GetSeasonFromFolders(string directory, Series series)
        {
            var current = directory;

            while (current.Length > 0)
            {
                var name = current.Substring(current.LastIndexOf('/') + 1);
                var matches = SeasonFolderRegex.Matches(name);

                // A folder that names more than one season ("S01-S03", "Season 1 - 5") holds the whole pack, not one season.
                if (matches.Count == 1 && !SeasonRangeRegex.IsMatch(name))
                {
                    return int.Parse(matches[0].Groups["season"].Value);
                }

                if (matches.Count > 1)
                {
                    return null;
                }

                var worded = WordedSeasonRegex.Matches(name);

                if (worded.Count == 1)
                {
                    var match = worded[0];

                    return match.Groups["word"].Success
                        ? Array.IndexOf(SeasonWords, match.Groups["word"].Value.ToLowerInvariant()) + 1
                        : Array.IndexOf(OrdinalWords, match.Groups["ordinal"].Value.ToLowerInvariant()) + 1;
                }

                if (worded.Count > 1)
                {
                    return null;
                }

                var titled = GetSeasonFromTitle(name, series);

                if (titled.HasValue)
                {
                    return titled;
                }

                current = GetDirectory(current);
            }

            return null;
        }

        // Seasons with their own names, such as "Book Two: Earth".
        private static int? GetSeasonFromTitle(string folderName, Series series)
        {
            if (series.Seasons == null)
            {
                return null;
            }

            var name = " " + Clean(folderName) + " ";
            var matches = series.Seasons
                .Where(s => s.SeasonNumber > 0)
                .Select(s => new { s.SeasonNumber, Title = Clean(s.Title) })
                .Where(s => s.Title.Length >= 4 && name.Contains(" " + s.Title + " "))
                .ToList();

            if (matches.Empty())
            {
                return null;
            }

            var longest = matches.Max(s => s.Title.Length);
            var best = matches.Where(s => s.Title.Length == longest).ToList();

            return best.Count == 1 ? best[0].SeasonNumber : null;
        }

        private static IEnumerable<int> GetEpisodesFromFileName(string fileName, int seasonNumber)
        {
            var match = EpisodeFileNameRegex.Match(fileName);

            if (!match.Success)
            {
                yield break;
            }

            var number = match.Groups["episode"].Value;
            var episode = int.Parse(number);

            if (episode > 0)
            {
                yield return episode;
            }

            // "205" in a season 2 folder is usually season 2, episode 5.
            if (number.Length == 3 && seasonNumber is > 0 and < 10 && number[0] - '0' == seasonNumber)
            {
                episode = int.Parse(number.Substring(1));

                if (episode > 0)
                {
                    yield return episode;
                }
            }
        }

        private static string Normalize(string path)
        {
            return path.Replace('\\', '/');
        }

        private static string GetDirectory(string relativePath)
        {
            var path = Normalize(relativePath);
            var index = path.LastIndexOf('/');

            return index < 0 ? string.Empty : path.Substring(0, index);
        }

        private static string WithoutExtension(string relativePath)
        {
            var extension = Path.GetExtension(relativePath);

            return relativePath.Substring(0, relativePath.Length - extension.Length);
        }

        private static string GetNearestVideoDirectory(string directory, HashSet<string> wantedDirectories, HashSet<string> unwantedDirectories)
        {
            var current = directory;

            while (true)
            {
                if (wantedDirectories.Contains(current) || unwantedDirectories.Contains(current))
                {
                    return current;
                }

                if (current.Length == 0)
                {
                    return null;
                }

                current = GetDirectory(current);
            }
        }
    }
}
