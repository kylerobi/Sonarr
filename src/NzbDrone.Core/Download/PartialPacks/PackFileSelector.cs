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

        /// <summary>
        /// Indexes of the OVA, opening/ending and other extra files that aren't episodes, for a torrent that is otherwise downloaded whole.
        /// Never every video of the torrent.
        /// </summary>
        HashSet<int> FindExtraFiles(Series series, List<TorrentFileSelection> files);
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
        /// Video files that are clearly other episodes than the wanted ones.
        /// </summary>
        public HashSet<int> OtherEpisodeFiles { get; } = new();

        /// <summary>
        /// False when the files couldn't be matched to the wanted episodes, so everything but the other episodes should be downloaded.
        /// </summary>
        public bool Matched { get; set; }

        /// <summary>
        /// True when every video file is clearly another episode or from another season, so the torrent has none of the wanted episodes.
        /// </summary>
        public bool OnlyOtherEpisodes { get; set; }
    }

    public class PackFileSelector : IPackFileSelector
    {
        private const string SpecialFollow = @"(?=[ ._]*(?:\d|v\d|$|[-\[\](){}+&,~]))";

        // Names that are never part of a regular episode, wherever they are in the name
        private const string StrongSpecialPattern = @"(?<![a-z0-9])(?:ovas?|oads?|nc[ ._-]*(?:op|ed|od|opening|ending)s?|creditless|textless|clean[ ._-]+(?:opening|ending|op|ed)s?)(?:[ ._-]*\d+[a-z]?)?(?![a-z0-9])";

        // Names that can also be ordinary words, so only when nothing but a number or a separator follows ("Special 3", not "Special Training")
        private const string WeakSpecialPattern = @"(?<![a-z0-9])(?:specials?|sps?|extras?|bonus|trailers?|teasers?|previews?|pvs?|cms?|menus?|featurettes?|behind[ ._-]+the[ ._-]+scenes|making[ ._-]+of)(?![a-z])" + SpecialFollow;

        private static readonly Regex SeasonFolderRegex = new(@"(?<![a-z0-9])(?:s|season|series|saison|staffel|temporada)[ ._-]*(?<season>\d{1,2})(?![0-9])(?!x\d|[ ._-]*e\d)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex SeasonRangeRegex = new(@"(?:s|season)[ ._-]*\d{1,2}[ ._]*(?:-|to|&)[ ._]*(?:s|season)?[ ._-]*\d{1,2}(?![0-9])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex StrongSpecialRegex = new(StrongSpecialPattern, RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex WeakSpecialRegex = new(WeakSpecialPattern, RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex SpecialFolderRegex = new(StrongSpecialPattern + "|" + WeakSpecialPattern + @"|(?<![a-z0-9])(?:ncs?|onas?|movies?)(?![a-z0-9])" + SpecialFollow, RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RegularContentRegex = new(@"(?<![a-z0-9])(?:tv|complete|batch|collection|(?:s|season|series)[ ._-]*0*[1-9]\d?|\d{1,3}[ ._]*[-~][ ._]*\d{1,3})(?![a-z0-9])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex ExplicitEpisodeRegex = new(@"(?<![a-z0-9])(?:s\d{1,4}[ ._-]*e(?:p[ ._-]*)?\d|\d{1,2}x\d{2,3}(?![0-9])|season[ ._-]*\d{1,2}[ ._-]*(?:episode|ep|e)[ ._-]*\d)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex EpisodeNumberRegex = new(@"(?<!(?:^|[^a-z])(?:s|season|series|part|cour)[ ._-]*)(?<![a-z0-9])(?:e|ep|episode)?[ ._-]*\d{1,3}(?:v\d)?(?![a-z0-9]|\.\d)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex LeadingGroupRegex = new(@"^\s*\[[^\]]*\]", RegexOptions.Compiled);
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
            var sharedDirectory = GetSharedDirectory(videos);
            var specials = videos.Where(v => IsSpecial(series, v.RelativePath, sharedDirectory, seriesEpisodes)).ToHashSet();
            var matchedSpecials = new List<(TorrentFileSelection Video, List<int> EpisodeIds)>();

            foreach (var video in videos)
            {
                var special = specials.Contains(video);

                // "OVA/05.mkv" isn't episode 5 of the show: a special needs its season and episode in its name
                var episodeIds = special && !HasExplicitEpisode(video.RelativePath)
                    ? null
                    : GetEpisodeIds(series, video.RelativePath, seriesEpisodes);

                if (special && episodeIds != null)
                {
                    matchedSpecials.Add((video, episodeIds));
                    continue;
                }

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
                    result.OtherEpisodeFiles.Add(video.Index);
                }
            }

            // "OVA/Show S01E01.mkv" is only episode 1 when no regular file is
            foreach (var (video, episodeIds) in matchedSpecials)
            {
                var missing = episodeIds.Where(id => wanted.Contains(id) && !result.CoveredEpisodeIds.Contains(id)).ToList();

                if (missing.Any())
                {
                    wantedVideos.Add(video);
                    result.CoveredEpisodeIds.UnionWith(missing);
                }
            }

            if (wantedVideos.Empty())
            {
                _logger.Debug("None of the {0} video files could be matched to the wanted episodes", videos.Count);

                var wantedSeasons = seriesEpisodes.Value.Where(e => wanted.Contains(e.Id)).Select(e => e.SeasonNumber).ToHashSet();

                // A file that couldn't be matched may still be a wanted episode, unless it's clearly from another season,
                // or an OVA or extra in a pack of other episodes
                var specialsAreOther = unknownVideos.Count < videos.Count && !wantedSeasons.Contains(0);

                result.OnlyOtherEpisodes = videos.Any() &&
                                           wantedSeasons.Any() &&
                                           unknownVideos.All(v => (specialsAreOther && specials.Contains(v)) || (GetSeason(series, v.RelativePath) is { } season && !wantedSeasons.Contains(season)));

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

                var sizes = wantedVideos.Select(v => v.Size).OrderBy(size => size).ToList();
                var smallestSize = sizes[sizes.Count / 2] / 4;

                var candidates = unknownVideos.Where(v =>
                {
                    // OVAs, specials and extras are never guessed, nor are files far too small to be an episode (openings, trailers)
                    if (specials.Contains(v) || v.Size < smallestSize)
                    {
                        return false;
                    }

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

            // A skipped OVA or extras folder keeps its own subtitles out too
            unwantedVideoDirectories.UnionWith(specials.Select(v => GetDirectory(v.RelativePath)).Where(d => !wantedDirectories.Contains(d)));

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

        public HashSet<int> FindExtraFiles(Series series, List<TorrentFileSelection> files)
        {
            var extras = new HashSet<int>();
            var videos = files.Where(f => MediaFileExtensions.Extensions.Contains(Path.GetExtension(f.RelativePath))).ToList();
            var seriesEpisodes = new Lazy<List<Episode>>(() => _episodeService.GetEpisodeBySeries(series.Id));
            var sharedDirectory = GetSharedDirectory(videos);

            // A special that names its season and episode is a real episode of the show, so only the others are extras
            var extraVideos = videos.Where(v => !HasExplicitEpisode(v.RelativePath) && IsSpecial(series, v.RelativePath, sharedDirectory, seriesEpisodes)).ToList();

            if (extraVideos.Empty() || extraVideos.Count == videos.Count)
            {
                return extras;
            }

            extras.UnionWith(extraVideos.Select(v => v.Index));

            var regularDirectories = videos.Except(extraVideos).Select(v => GetDirectory(v.RelativePath)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var extraDirectories = extraVideos.Select(v => GetDirectory(v.RelativePath)).Where(d => !regularDirectories.Contains(d)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var extraNames = extraVideos.Select(v => WithoutExtension(v.RelativePath)).ToList();

            // Their subtitles and other files go too, and everything in a folder that only has extras
            foreach (var file in files.Except(videos))
            {
                if (extraDirectories.Contains(GetDirectory(file.RelativePath)) || extraNames.Any(name => file.RelativePath.StartsWith(name, StringComparison.OrdinalIgnoreCase)))
                {
                    extras.Add(file.Index);
                }
            }

            return extras;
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

                    // "Season 0/05.mkv" is a special, not absolute episode 5
                    if (GetSeasonFromFolders(GetDirectory(relativePath), series) == 0)
                    {
                        return null;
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

        // OVAs, specials, openings without credits and other extras, told by the file name or one of its folders
        private static bool IsSpecial(Series series, string relativePath, string sharedDirectory, Lazy<List<Episode>> seriesEpisodes)
        {
            var directory = GetDirectory(relativePath);

            while (directory.Length > 0)
            {
                var shared = sharedDirectory == directory || sharedDirectory.StartsWith(directory + "/", StringComparison.Ordinal);

                if (IsSpecialFolder(series, directory.Substring(directory.LastIndexOf('/') + 1), shared))
                {
                    return true;
                }

                directory = GetDirectory(directory);
            }

            var fileName = Path.GetFileNameWithoutExtension(Normalize(relativePath));
            var name = WithoutSeriesTitle(series, fileName);
            var strong = StrongSpecialRegex.Match(name);
            var weak = WeakSpecialRegex.Match(name);

            // "05 - Special.mkv" is episode 5
            var special = strong.Success || (weak.Success && !EpisodeNumberRegex.IsMatch(name.AsSpan(0, weak.Index)));

            if (!special)
            {
                return false;
            }

            // An episode can be called "The Special" or "Trailer"
            var byTitle = GetEpisodeByTitle(fileName, null, seriesEpisodes.Value);

            return byTitle == null || !(StrongSpecialRegex.IsMatch(byTitle.Title) || WeakSpecialRegex.IsMatch(byTitle.Title));
        }

        private static bool IsSpecialFolder(Series series, string folderName, bool shared)
        {
            var name = WithoutSeriesTitle(series, folderName);
            var match = SpecialFolderRegex.Match(name);

            if (!match.Success)
            {
                return false;
            }

            // "Season 2 + OVA" and "S01-S03 Specials" hold regular episodes too, "Season 2 OVA" and "OVA + Specials" don't
            if (name.Substring(0, match.Index).IndexOfAny(new[] { '+', '&', ',' }) >= 0 || SeasonRangeRegex.IsMatch(name))
            {
                return false;
            }

            // The folder every video is in says what the pack has, so it only counts when it names nothing else.
            // "Show (ONA)" is a web series, so those are its regular episodes.
            return !shared || !(RegularContentRegex.IsMatch(name) || match.Value.StartsWith("ona", StringComparison.OrdinalIgnoreCase));
        }

        private static bool HasExplicitEpisode(string relativePath)
        {
            var fileName = Path.GetFileNameWithoutExtension(Normalize(relativePath));

            return ExplicitEpisodeRegex.IsMatch(fileName) || Parser.Parser.ParseTitle(fileName)?.IsDaily == true;
        }

        // The show itself can be called "Extras" or "Special A"
        private static string WithoutSeriesTitle(Series series, string name)
        {
            name = LeadingGroupRegex.Replace(name, string.Empty);

            var title = Clean(series.Title);

            if (title.Length == 0)
            {
                return name;
            }

            var titleRegex = new Regex("(?<![a-z0-9])" + title.Replace(" ", "[^a-z0-9]+") + "(?![a-z0-9])", RegexOptions.IgnoreCase);

            return titleRegex.Replace(name, string.Empty, 1);
        }

        private static string GetSharedDirectory(List<TorrentFileSelection> videos)
        {
            if (videos.Empty())
            {
                return string.Empty;
            }

            var shared = GetDirectory(videos[0].RelativePath);

            while (shared.Length > 0 && !videos.All(v => Normalize(v.RelativePath).StartsWith(shared + "/", StringComparison.Ordinal)))
            {
                shared = GetDirectory(shared);
            }

            return shared;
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
