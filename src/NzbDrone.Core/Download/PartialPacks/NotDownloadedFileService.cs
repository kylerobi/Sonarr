using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NLog;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.Download.Clients;

namespace NzbDrone.Core.Download.PartialPacks
{
    public interface INotDownloadedFileService
    {
        /// <summary>
        /// The files that must not be imported, because the download client skipped them or hasn't downloaded all of them.
        /// Such a file can have its full size on disk while most of it is empty.
        /// Without a download, the torrents that the files belong to are looked up in the download clients.
        /// Every file is returned when the download client can't tell.
        /// </summary>
        IEnumerable<NotDownloadedFile> Find(DownloadClientItem downloadClientItem, IEnumerable<string> paths);

        /// <summary>
        /// Why the download can't be imported yet, or null when it can: files are still being downloaded,
        /// or the download client can't list them.
        /// </summary>
        string GetReasonToWait(DownloadClientItem downloadClientItem);
    }

    public class NotDownloadedFile
    {
        public string Path { get; set; }
        public string Message { get; set; }

        /// <summary>
        /// False for a file that was downloaded completely, and turned off in the download client.
        /// </summary>
        public bool Incomplete { get; set; }
    }

    public class NotDownloadedFileService : INotDownloadedFileService
    {
        private const string UnknownMessage = "Unable to check in the download client whether the file is fully downloaded";

        // Lazy, because some download clients need the services that decide what is imported
        private readonly Lazy<IProvideDownloadClient> _downloadClientProvider;
        private readonly Logger _logger;

        public NotDownloadedFileService(Lazy<IProvideDownloadClient> downloadClientProvider, Logger logger)
        {
            _downloadClientProvider = downloadClientProvider;
            _logger = logger;
        }

        public IEnumerable<NotDownloadedFile> Find(DownloadClientItem downloadClientItem, IEnumerable<string> paths)
        {
            var pathList = paths.ToList();

            if (pathList.Empty())
            {
                return Enumerable.Empty<NotDownloadedFile>();
            }

            try
            {
                var files = downloadClientItem == null ? GetFilesAt(pathList) : GetFiles(downloadClientItem);

                // Not a client that can skip files
                if (files == null)
                {
                    return Enumerable.Empty<NotDownloadedFile>();
                }

                return pathList.Select(p => Check(p, files)).Where(f => f != null).ToList();
            }
            catch (Exception ex)
            {
                _logger.Warn(ex, "Unable to get the file list from the download client, not importing {0}", downloadClientItem?.Title ?? pathList.First());

                return pathList.Select(p => new NotDownloadedFile { Path = p, Message = UnknownMessage, Incomplete = true }).ToList();
            }
        }

        public string GetReasonToWait(DownloadClientItem downloadClientItem)
        {
            try
            {
                var unfinished = GetFiles(downloadClientItem)?.Count(f => f.Wanted && IsIncomplete(f)) ?? 0;

                return unfinished > 0 ? $"Waiting for {unfinished} files that are still being downloaded" : null;
            }
            catch (Exception ex)
            {
                _logger.Debug(ex, "Unable to get the file list of {0} from the download client", downloadClientItem.Title);

                return "Waiting for the file list from the download client";
            }
        }

        private List<TorrentFileSelection> GetFiles(DownloadClientItem downloadClientItem)
        {
            if (downloadClientItem.DownloadClientInfo == null ||
                _downloadClientProvider.Value.Get(downloadClientItem.DownloadClientInfo.Id) is not ISelectTorrentFiles fileSelector)
            {
                return null;
            }

            return GetFiles(fileSelector, downloadClientItem.DownloadId);
        }

        private List<TorrentFileSelection> GetFiles(ISelectTorrentFiles fileSelector, string downloadId)
        {
            var files = fileSelector.GetTorrentFileSelection(downloadId);

            if (files.Empty())
            {
                throw new DownloadClientException("The file list of {0} isn't available", downloadId);
            }

            return files;
        }

        private List<TorrentFileSelection> GetFilesAt(List<string> paths)
        {
            return _downloadClientProvider.Value.GetDownloadClients()
                                          .OfType<ISelectTorrentFiles>()
                                          .SelectMany(c => c.FindDownloadIds(paths).SelectMany(id => GetFiles(c, id)))
                                          .ToList();
        }

        private NotDownloadedFile Check(string path, List<TorrentFileSelection> files)
        {
            var normalizedPath = Normalize(path);

            // The client's path starts at the download folder, which can be somewhere else for Sonarr.
            // A file that isn't found that way is still matched by its name, an unpacked one is in neither.
            var matches = files.Where(f => normalizedPath.EndsWith("/" + Normalize(f.RelativePath), StringComparison.OrdinalIgnoreCase)).ToList();

            if (matches.Any())
            {
                var longest = matches.Max(f => f.RelativePath.Length);

                matches = matches.Where(f => f.RelativePath.Length == longest).ToList();
            }
            else
            {
                var name = Path.GetFileName(normalizedPath);

                matches = files.Where(f => Path.GetFileName(Normalize(f.RelativePath)).Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            var incomplete = matches.FirstOrDefault(IsIncomplete);

            if (incomplete != null)
            {
                // Rounded down, so it never says 100%
                var message = $"File is only {Math.Floor(incomplete.Progress * 100)}% downloaded";

                _logger.Debug("Not importing {0}: {1}", path, message);

                return new NotDownloadedFile { Path = path, Message = message, Incomplete = true };
            }

            if (matches.Any(f => !f.Wanted))
            {
                _logger.Debug("Not importing {0}: it's turned off in the download client", path);

                return new NotDownloadedFile { Path = path, Message = "File is set not to download in the download client" };
            }

            return null;
        }

        private static bool IsIncomplete(TorrentFileSelection file)
        {
            return file.Size > 0 && file.Progress < 1;
        }

        private static string Normalize(string path)
        {
            return path.Replace('\\', '/').Normalize(NormalizationForm.FormC);
        }
    }
}
