using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NLog;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Disk;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Tv;

namespace NzbDrone.Core.Download.PartialPacks
{
    public interface IPackNumberingService
    {
        /// <summary>
        /// True when the absolute numbers in the pack's season folders carry on from one season to the next (1-51, 52-102, 103-154),
        /// so a number means the same episode whichever folder it's in. False when they start again, or when that isn't certain.
        /// </summary>
        bool ContinuesAcrossSeasons(Series series, string path, DownloadClientItem downloadClientItem);
    }

    public class PackNumberingService : IPackNumberingService
    {
        private const int MaxFolderDepth = 3;

        // Lazy, because some download clients need the services that decide what is imported
        private readonly Lazy<IProvideDownloadClient> _downloadClientProvider;
        private readonly IPackFileSelector _packFileSelector;
        private readonly IDiskProvider _diskProvider;
        private readonly ICached<PackNumbering> _cache;
        private readonly Logger _logger;

        public PackNumberingService(Lazy<IProvideDownloadClient> downloadClientProvider, IPackFileSelector packFileSelector, IDiskProvider diskProvider, ICacheManager cacheManager, Logger logger)
        {
            _downloadClientProvider = downloadClientProvider;
            _packFileSelector = packFileSelector;
            _diskProvider = diskProvider;
            _cache = cacheManager.GetCache<PackNumbering>(GetType());
            _logger = logger;
        }

        public bool ContinuesAcrossSeasons(Series series, string path, DownloadClientItem downloadClientItem)
        {
            // Season 0 has its own numbers
            if (GetFolderSeason(path) is not > 0)
            {
                return false;
            }

            var root = GetPackFolder(path, downloadClientItem);
            var key = $"{series.Id}|{downloadClientItem?.DownloadId}|{root}";

            // Every file of the pack asks the same question
            var numbering = _cache.Get(key, () => GetNumbering(series, root, downloadClientItem), TimeSpan.FromMinutes(1));

            return numbering.Continues && !numbering.ExtraFiles.Any(f => Normalize(path).EndsWith("/" + f, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// The season named by the folder the file is in, or by one of the folders above it inside the pack.
        /// </summary>
        public static int? GetFolderSeason(string path)
        {
            var folder = Path.GetDirectoryName(path);

            for (var depth = 0; depth < MaxFolderDepth && folder.IsNotNullOrWhiteSpace(); depth++)
            {
                var folderName = Path.GetFileName(folder);

                if (folderName.IsNotNullOrWhiteSpace())
                {
                    var season = Parser.Parser.ParseSeasonFolder(folderName);

                    if (season.HasValue)
                    {
                        return season;
                    }

                    // Stop at the pack's own folder, anything above it is unrelated to the file
                    if (Parser.Parser.ParseTitle(folderName)?.IsMultiSeason == true)
                    {
                        return null;
                    }
                }

                folder = Path.GetDirectoryName(folder);
            }

            return null;
        }

        public static bool IsAbsoluteOnly(ParsedEpisodeInfo episodeInfo)
        {
            return episodeInfo.IsAbsoluteNumbering && episodeInfo.EpisodeNumbers.Length == 0;
        }

        private PackNumbering GetNumbering(Series series, string root, DownloadClientItem downloadClientItem)
        {
            // The client also knows the files that were skipped, or were moved after an earlier import
            var files = GetClientFiles(downloadClientItem) ?? GetDiskFiles(root);
            var extras = _packFileSelector.FindExtraFiles(series, files);

            return new PackNumbering
            {
                Continues = Continues(files.Where(f => !extras.Contains(f.Index))),
                ExtraFiles = files.Where(f => extras.Contains(f.Index)).Select(f => Normalize(f.RelativePath)).ToList()
            };
        }

        private bool Continues(IEnumerable<TorrentFileSelection> files)
        {
            var seasons = new SortedDictionary<int, List<int>>();

            foreach (var file in files.Where(f => MediaFileExtensions.Extensions.Contains(Path.GetExtension(f.RelativePath))))
            {
                var season = GetFolderSeason(file.RelativePath);
                var parsed = season > 0 ? Parser.Parser.ParsePath(file.RelativePath) : null;

                if (parsed == null || !IsAbsoluteOnly(parsed) || parsed.AbsoluteEpisodeNumbers.Empty())
                {
                    continue;
                }

                if (!seasons.TryGetValue(season.Value, out var numbers))
                {
                    seasons[season.Value] = numbers = new List<int>();
                }

                numbers.AddRange(parsed.AbsoluteEpisodeNumbers);
            }

            // Only certain from the very first episode on, and without a gap where the next season starts:
            // a pack that starts again each season can never look like that
            if (seasons.Count < 2 || seasons.First().Key != 1 || seasons.First().Value.Min() > 1)
            {
                return false;
            }

            var previous = seasons.First();

            foreach (var season in seasons.Skip(1))
            {
                if (season.Key != previous.Key + 1 || season.Value.Min() != previous.Value.Max() + 1)
                {
                    return false;
                }

                previous = season;
            }

            return true;
        }

        private List<TorrentFileSelection> GetClientFiles(DownloadClientItem downloadClientItem)
        {
            if (downloadClientItem?.DownloadClientInfo == null)
            {
                return null;
            }

            try
            {
                var files = (_downloadClientProvider.Value.Get(downloadClientItem.DownloadClientInfo.Id) as ISelectTorrentFiles)?.GetTorrentFileSelection(downloadClientItem.DownloadId);

                return files?.Any() == true ? files : null;
            }
            catch (Exception ex)
            {
                _logger.Debug(ex, "Unable to get the file list of {0} from the download client", downloadClientItem.Title);

                return null;
            }
        }

        private List<TorrentFileSelection> GetDiskFiles(string root)
        {
            if (root == null || !_diskProvider.FolderExists(root))
            {
                return new List<TorrentFileSelection>();
            }

            return _diskProvider.GetFiles(root, true)
                                .Select((f, index) => new TorrentFileSelection { Index = index, RelativePath = Path.GetRelativePath(root, f) })
                                .ToList();
        }

        // Without a folder that is clearly the pack's own, the files next to it can be from anything
        private static string GetPackFolder(string path, DownloadClientItem downloadClientItem)
        {
            var outputPath = downloadClientItem?.OutputPath.FullPath;

            if (outputPath.IsNotNullOrWhiteSpace() && outputPath.IsParentPath(path))
            {
                return outputPath;
            }

            var folder = Path.GetDirectoryName(path);

            for (var depth = 0; depth <= MaxFolderDepth && folder.IsNotNullOrWhiteSpace(); depth++)
            {
                if (Parser.Parser.ParseTitle(Path.GetFileName(folder))?.IsMultiSeason == true)
                {
                    return folder;
                }

                folder = Path.GetDirectoryName(folder);
            }

            return null;
        }

        private static string Normalize(string path)
        {
            return path.Replace('\\', '/');
        }

        private class PackNumbering
        {
            public bool Continues { get; set; }
            public List<string> ExtraFiles { get; set; }
        }
    }
}
