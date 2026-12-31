using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NLog;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.CustomFormats;
using NzbDrone.Core.DecisionEngine;
using NzbDrone.Core.DecisionEngine.Specifications;
using NzbDrone.Core.Download.History;
using NzbDrone.Core.Download.TrackedDownloads;
using NzbDrone.Core.History;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.IndexerSearch;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.Messaging.Commands;
using NzbDrone.Core.Messaging.Events;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Qualities;
using NzbDrone.Core.Tv;

namespace NzbDrone.Core.Download.PartialPacks
{
    public interface IPartialPackService
    {
        /// <summary>
        /// Limits a multi-season torrent to the episodes that are wanted, so it's judged, grabbed and imported for those only.
        /// </summary>
        void NarrowToWantedEpisodes(RemoteEpisode remoteEpisode, SearchCriteriaBase searchCriteria);

        /// <summary>
        /// Turns off the files of a partial pack that aren't wanted. Returns false when the client doesn't have the file list yet.
        /// </summary>
        bool ApplyFileSelection(IDownloadClient downloadClient, string downloadId, RemoteEpisode remoteEpisode);

        /// <summary>
        /// Turns on the files of missing episodes in a pack that is still in the download client, instead of grabbing another release.
        /// Returns the episodes that are now being downloaded. The pack is left as it was when anything fails.
        /// </summary>
        IEnumerable<Episode> DownloadFromExistingPacks(Series series, List<Episode> episodes);

        /// <summary>
        /// Stops the files of a pack that didn't finish, so what was downloaded from it stays and keeps seeding.
        /// Returns true when the pack must be kept in the download client.
        /// </summary>
        bool KeepFailedPack(TrackedDownload trackedDownload);
    }

    public class PartialPackService : IPartialPackService, IHandle<TrackedDownloadRefreshedEvent>
    {
        private readonly IConfigService _configService;
        private readonly IPackFileSelector _packFileSelector;
        private readonly IProvideDownloadClient _downloadClientProvider;
        private readonly IUpgradableSpecification _upgradableSpecification;
        private readonly ICustomFormatCalculationService _formatService;
        private readonly ITrackedDownloadService _trackedDownloadService;
        private readonly IHistoryService _historyService;
        private readonly IDownloadHistoryService _downloadHistoryService;
        private readonly IParsingService _parsingService;
        private readonly IEventAggregator _eventAggregator;
        private readonly IManageCommandQueue _commandQueueManager;
        private readonly IPackMissingEpisodesService _packMissingEpisodes;
        private readonly Logger _logger;

        // Downloads whose extras were already looked at, so a refresh doesn't do it again
        private readonly ConcurrentDictionary<string, bool> _extrasChecked = new(StringComparer.OrdinalIgnoreCase);

        // Episodes already searched for separately, by download, so a refresh doesn't search for them again
        private readonly ConcurrentDictionary<string, HashSet<int>> _searchedSeparately = new(StringComparer.OrdinalIgnoreCase);

        // Episodes in the files chosen in the download client, by download, kept until the choice changes
        private readonly ConcurrentDictionary<string, ChosenFiles> _chosenFiles = new(StringComparer.OrdinalIgnoreCase);

        // Series to search on the next refresh, once the queue no longer lists the episodes a pack lacks
        private readonly ConcurrentDictionary<int, byte> _searchOnNextRefresh = new();

        // Imported episodes whose files were already turned off, by download, so files someone turns on again stay on
        private readonly ConcurrentDictionary<string, HashSet<int>> _skippedImported = new(StringComparer.OrdinalIgnoreCase);

        private record ChosenFiles(string Signature, HashSet<int> EpisodeIds);

        public PartialPackService(IConfigService configService,
                                  IPackFileSelector packFileSelector,
                                  IProvideDownloadClient downloadClientProvider,
                                  IUpgradableSpecification upgradableSpecification,
                                  ICustomFormatCalculationService formatService,
                                  ITrackedDownloadService trackedDownloadService,
                                  IHistoryService historyService,
                                  IDownloadHistoryService downloadHistoryService,
                                  IParsingService parsingService,
                                  IEventAggregator eventAggregator,
                                  IManageCommandQueue commandQueueManager,
                                  IPackMissingEpisodesService packMissingEpisodes,
                                  Logger logger)
        {
            _configService = configService;
            _packFileSelector = packFileSelector;
            _downloadClientProvider = downloadClientProvider;
            _upgradableSpecification = upgradableSpecification;
            _formatService = formatService;
            _trackedDownloadService = trackedDownloadService;
            _historyService = historyService;
            _downloadHistoryService = downloadHistoryService;
            _parsingService = parsingService;
            _eventAggregator = eventAggregator;
            _commandQueueManager = commandQueueManager;
            _packMissingEpisodes = packMissingEpisodes;
            _logger = logger;
        }

        public void NarrowToWantedEpisodes(RemoteEpisode remoteEpisode, SearchCriteriaBase searchCriteria)
        {
            if (!_configService.PartialMultiSeasonPacks ||
                remoteEpisode.IsPartialPack ||
                remoteEpisode.Release?.DownloadProtocol != DownloadProtocol.Torrent ||
                remoteEpisode.ParsedEpisodeInfo == null ||
                !(remoteEpisode.ParsedEpisodeInfo.FullSeason || remoteEpisode.ParsedEpisodeInfo.IsEpisodeRangePack()) ||
                remoteEpisode.Series == null ||
                remoteEpisode.Episodes.Empty())
            {
                return;
            }

            var requested = searchCriteria?.Episodes?.Select(e => e.Id).ToHashSet() ?? new HashSet<int>();

            var wanted = remoteEpisode.Episodes
                                      .Where(e => (e.Monitored || requested.Contains(e.Id)) && IsMissingOrUpgradable(e, remoteEpisode))
                                      .ToList();

            var missingFromPack = _packMissingEpisodes.Get(remoteEpisode.Series.Id, remoteEpisode.Release.Title);

            if (remoteEpisode.Release is TorrentInfo { InfoHash: not null } torrentInfo)
            {
                missingFromPack.UnionWith(_packMissingEpisodes.Get(remoteEpisode.Series.Id, InfoHashKey(torrentInfo.InfoHash)));
            }

            if (wanted.Any(e => missingFromPack.Contains(e.Id)))
            {
                _logger.Debug("{0} doesn't contain every episode its title lists, those episodes aren't wanted from it", remoteEpisode.Release.Title);

                remoteEpisode.PackEpisodes = remoteEpisode.Episodes;
                remoteEpisode.Episodes = wanted.Where(e => !missingFromPack.Contains(e.Id)).ToList();

                return;
            }

            if (wanted.Empty() || wanted.Count == remoteEpisode.Episodes.Count)
            {
                // Downloaded whole, but not the OVAs, openings and other extras in it
                remoteEpisode.SkipPackExtras = true;

                return;
            }

            _logger.Debug("Release {0} has {1} episodes, {2} of them are wanted", remoteEpisode.Release.Title, remoteEpisode.Episodes.Count, wanted.Count);

            remoteEpisode.PackEpisodes = remoteEpisode.Episodes;
            remoteEpisode.Episodes = wanted;
        }

        public bool ApplyFileSelection(IDownloadClient downloadClient, string downloadId, RemoteEpisode remoteEpisode)
        {
            if (downloadClient is not ISelectTorrentFiles fileSelector || !(remoteEpisode.IsPartialPack || remoteEpisode.SkipPackExtras))
            {
                return true;
            }

            var files = fileSelector.GetTorrentFileSelection(downloadId);

            if (files.Empty())
            {
                _logger.Debug("File list of {0} isn't available yet", remoteEpisode.Release?.Title ?? downloadId);

                return false;
            }

            if (!remoteEpisode.IsPartialPack)
            {
                var extras = _packFileSelector.FindExtraFiles(remoteEpisode.Series, files)
                                              .Where(index => files.Any(f => f.Index == index && f.Wanted))
                                              .ToList();

                if (extras.Any())
                {
                    fileSelector.SetTorrentFilesWanted(downloadId, extras, false);

                    _logger.Info("Skipping {0} OVA, opening and extra files of {1}", extras.Count, remoteEpisode.Release?.Title ?? downloadId);
                }

                return true;
            }

            var wantedEpisodeIds = remoteEpisode.Episodes.Select(e => e.Id).ToList();
            var selection = _packFileSelector.Select(remoteEpisode.Series, wantedEpisodeIds, files);

            // A torrent that already had files chosen is downloading other episodes too: only add to what it downloads
            if (selection.Matched && fileSelector.IsTorrentFileSelectionApplied(downloadId))
            {
                var more = files.Where(f => !f.Wanted && selection.WantedFiles.Contains(f.Index)).Select(f => f.Index).ToList();

                fileSelector.SetTorrentFilesWanted(downloadId, more, true);
                fileSelector.ContinueTorrent(downloadId);

                _logger.Info("Downloading {0} more files from {1}, which was already in the download client", more.Count, remoteEpisode.Release?.Title ?? downloadId);

                return true;
            }

            // The torrent is already in the download client for other episodes: leave what it downloads as it is.
            // The episodes it lacks are searched for separately when the queue is refreshed.
            if (!selection.Matched && fileSelector.IsTorrentFileSelectionApplied(downloadId) && !fileSelector.IsHeldWithoutWantedFiles(downloadId))
            {
                _logger.Info("{0} is already downloading other episodes and doesn't contain the wanted ones, left it as it was", remoteEpisode.Release?.Title ?? downloadId);

                return true;
            }

            if (selection.Matched)
            {
                var skip = files.Where(f => f.Wanted && !selection.WantedFiles.Contains(f.Index)).Select(f => f.Index).ToList();
                var enable = files.Where(f => !f.Wanted && selection.WantedFiles.Contains(f.Index)).Select(f => f.Index).ToList();

                fileSelector.SetTorrentFilesWanted(downloadId, skip, false);
                fileSelector.SetTorrentFilesWanted(downloadId, enable, true);

                _logger.Info("Downloading {0} of {1} files from {2}", files.Count(f => selection.WantedFiles.Contains(f.Index)), files.Count, remoteEpisode.Release?.Title ?? downloadId);
            }
            else if (selection.OnlyOtherEpisodes)
            {
                // It has nothing that's wanted: held until the next refresh, which removes it, or seeds what it already has
                fileSelector.HoldTorrentWithoutWantedFiles(downloadId);

                return true;
            }
            else
            {
                SkipOtherEpisodes(fileSelector, downloadId, remoteEpisode, selection, files);
            }

            // Marked last: when starting it fails, the next refresh tries again instead of leaving it stopped
            fileSelector.StartAfterFileSelection(downloadId);
            fileSelector.MarkTorrentFileSelectionApplied(downloadId);

            return true;
        }

        // Some files couldn't be matched to an episode, and may be the wanted ones. The torrent is never stopped for that:
        // only the files that are clearly other episodes are turned off.
        private void SkipOtherEpisodes(ISelectTorrentFiles fileSelector, string downloadId, RemoteEpisode remoteEpisode, PackFileSelectionResult selection, List<TorrentFileSelection> files)
        {
            var skip = files.Where(f => f.Wanted && f.Progress < 1 && selection.OtherEpisodeFiles.Contains(f.Index)).Select(f => f.Index).ToList();

            fileSelector.SetTorrentFilesWanted(downloadId, skip, false);

            _logger.Warn("Couldn't match every file in {0} to an episode, turned off {1} files that are other episodes and downloading the rest", remoteEpisode.Release?.Title ?? downloadId, skip.Count);
        }

        public IEnumerable<Episode> DownloadFromExistingPacks(Series series, List<Episode> episodes)
        {
            var added = new List<Episode>();

            if (!_configService.PartialMultiSeasonPacks || !_configService.ReuseMultiSeasonPacks)
            {
                return added;
            }

            // Packs are found through the history, so one that was imported and isn't in the queue anymore is found too
            var packGrabs = _historyService.GetBySeries(series.Id, EpisodeHistoryEventType.Grabbed)
                                           .Where(h => h.DownloadId.IsNotNullOrWhiteSpace() &&
                                                       h.Data.GetValueOrDefault("releaseType") == ReleaseType.MultiSeasonPack.ToString())
                                           .GroupBy(h => h.DownloadId)
                                           .ToList();

            foreach (var packGrab in packGrabs)
            {
                var remaining = episodes.Where(e => added.All(a => a.Id != e.Id)).ToList();

                if (remaining.Empty())
                {
                    break;
                }

                try
                {
                    added.AddRange(DownloadFromExistingPack(packGrab.Key, packGrab.ToList(), series, remaining));
                }
                catch (Exception ex)
                {
                    _logger.Warn(ex, "Couldn't download more episodes from {0}, it is left as it was", packGrab.First().SourceTitle);
                }
            }

            return added;
        }

        public bool KeepFailedPack(TrackedDownload trackedDownload)
        {
            if (trackedDownload?.RemoteEpisode is not { IsPartialPack: true })
            {
                return false;
            }

            try
            {
                var downloadClient = _downloadClientProvider.Get(trackedDownload.DownloadClient);

                if (downloadClient is not ISelectTorrentFiles fileSelector)
                {
                    return false;
                }

                var downloadId = trackedDownload.DownloadItem.DownloadId;
                var files = fileSelector.GetTorrentFileSelection(downloadId);

                // Nothing of it was downloaded, there is nothing to keep
                if (files.Empty() || !files.Any(f => f.Wanted && f.Progress >= 1))
                {
                    return false;
                }

                var unfinished = files.Where(f => f.Wanted && f.Progress < 1).Select(f => f.Index).ToList();

                fileSelector.SetTorrentFilesWanted(downloadId, unfinished, false);

                _logger.Info("{0} failed, stopped its {1} unfinished files and kept the rest in the download client", trackedDownload.DownloadItem.Title, unfinished.Count);
            }
            catch (Exception ex)
            {
                _logger.Warn(ex, "Couldn't stop the unfinished files of {0}, it is kept in the download client", trackedDownload.DownloadItem.Title);
            }

            return true;
        }

        private List<Episode> DownloadFromExistingPack(string downloadId, List<EpisodeHistory> grabs, Series series, List<Episode> wanted)
        {
            var none = new List<Episode>();
            var downloadHistory = _downloadHistoryService.GetLatestDownloadHistoryItem(downloadId);

            if (downloadHistory == null ||
                downloadHistory.Protocol != DownloadProtocol.Torrent ||
                downloadHistory.EventType is DownloadHistoryEventType.DownloadFailed or DownloadHistoryEventType.DownloadIgnored)
            {
                return none;
            }

            var sourceTitle = grabs.First().SourceTitle;
            var parsedEpisodeInfo = Parser.Parser.ParseTitle(sourceTitle);

            if (parsedEpisodeInfo is not { FullSeason: true, IsMultiSeason: true })
            {
                return none;
            }

            var remoteEpisode = _parsingService.Map(parsedEpisodeInfo, series);
            var packEpisodeIds = remoteEpisode.Episodes.Select(e => e.Id).ToHashSet();
            var inPack = wanted.Where(e => packEpisodeIds.Contains(e.Id)).ToList();

            if (inPack.Empty())
            {
                return none;
            }

            remoteEpisode.Release = downloadHistory.Release ?? new ReleaseInfo();
            remoteEpisode.Release.Title ??= sourceTitle;
            remoteEpisode.Release.DownloadProtocol = DownloadProtocol.Torrent;
            remoteEpisode.Release.Indexer ??= grabs.First().Data.GetValueOrDefault(EpisodeHistory.INDEXER);
            remoteEpisode.ReleaseSource = ReleaseSourceType.Search;

            var grabbedEpisodeIds = grabs.Select(h => h.EpisodeId).ToHashSet();
            var imports = _historyService.FindByDownloadId(downloadId).Where(h => h.EventType == EpisodeHistoryEventType.DownloadFolderImported).ToList();
            var importedEpisodeIds = imports.Select(h => h.EpisodeId).ToHashSet();

            // An episode that was already imported from this pack isn't taken from it again
            var candidates = inPack.Where(e => !importedEpisodeIds.Contains(e.Id) && (!e.HasFile || IsBetterQuality(e, parsedEpisodeInfo.Quality, series))).ToList();

            if (candidates.Empty())
            {
                return none;
            }

            var downloadClient = _downloadClientProvider.Get(downloadHistory.DownloadClientId);

            if (downloadClient is not ISelectTorrentFiles fileSelector)
            {
                return none;
            }

            List<TorrentFileSelection> files;

            try
            {
                files = fileSelector.GetTorrentFileSelection(downloadId);
            }
            catch (Exception ex)
            {
                _logger.Debug(ex, "{0} isn't in {1} anymore", sourceTitle, downloadClient.Definition.Name);

                return none;
            }

            var present = candidates.Where(e => e.HasFile).ToList();

            if (present.Any())
            {
                var better = FindBetterCopies(series, present, imports, files, parsedEpisodeInfo.Quality);

                candidates = candidates.Where(e => !e.HasFile || better.Contains(e.Id)).ToList();

                if (candidates.Empty())
                {
                    _logger.Debug("{0} has no better copies of the wanted episodes", sourceTitle);

                    return none;
                }
            }

            // Sonarr is done with it: it was imported, or isn't in the queue
            var trackedDownload = _trackedDownloadService.Find(downloadId);
            var isDone = trackedDownload == null
                ? !downloadClient.GetItems().Any(i => downloadId.Equals(i.DownloadId, StringComparison.OrdinalIgnoreCase))
                : trackedDownload.State == TrackedDownloadState.Imported;

            // Episodes it was grabbed for but that never were imported: only when their files were downloaded, and once,
            // so a file that can't be imported doesn't keep other releases from being searched for
            var neverImported = candidates.Where(e => grabbedEpisodeIds.Contains(e.Id)).ToList();

            if (neverImported.Any())
            {
                var triedIds = grabs.Where(h => ExistingPackGrabs.GetSince(h) != null).Select(h => h.EpisodeId).ToHashSet();
                var retry = isDone ? neverImported.Where(e => !triedIds.Contains(e.Id)).ToList() : none;

                if (retry.Any())
                {
                    var downloaded = _packFileSelector.Select(series, retry.Select(e => e.Id).ToList(), files.Where(f => f.Wanted && f.Progress >= 1).ToList());

                    retry = downloaded.Matched ? retry.Where(e => downloaded.CoveredEpisodeIds.Contains(e.Id)).ToList() : none;
                }

                candidates = candidates.Where(e => !grabbedEpisodeIds.Contains(e.Id) || retry.Contains(e)).ToList();

                if (candidates.Empty())
                {
                    return none;
                }
            }

            var selection = _packFileSelector.Select(series, candidates.Select(e => e.Id).ToList(), files);

            if (!selection.Matched)
            {
                _logger.Debug("Couldn't find the files of the wanted episodes in {0}", sourceTitle);

                return none;
            }

            var covered = candidates.Where(e => selection.CoveredEpisodeIds.Contains(e.Id)).ToList();
            var enable = files.Where(f => !f.Wanted && selection.WantedFiles.Contains(f.Index)).Select(f => f.Index).ToList();

            fileSelector.SetTorrentFilesWanted(downloadId, enable, true);

            try
            {
                // Its files were chosen long ago: what it seeds isn't turned off for being other episodes
                if (isDone)
                {
                    fileSelector.MarkTorrentFileSelectionApplied(downloadId);
                }

                fileSelector.ContinueTorrent(downloadId);
            }
            catch
            {
                // Back to how it was, so it isn't left half downloaded and keeps seeding what it has
                fileSelector.SetTorrentFilesWanted(downloadId, enable, false);

                throw;
            }

            _logger.Info("Using {0} more episode(s) from {1}, which is already in {2} ({3} files still have to be downloaded)", covered.Count, sourceTitle, downloadClient.Definition.Name, enable.Count);

            // The grab is recorded for the added episodes, so they're expected when the download is imported
            remoteEpisode.PackEpisodes = remoteEpisode.Episodes;
            remoteEpisode.Episodes = covered;
            remoteEpisode.ExistingPackSince = isDone ? DateTime.UtcNow : null;
            remoteEpisode.CustomFormats = _formatService.ParseCustomFormat(remoteEpisode, remoteEpisode.Release.Size);
            remoteEpisode.CustomFormatScore = series.QualityProfile?.Value?.CalculateCustomFormatScore(remoteEpisode.CustomFormats) ?? 0;

            if (trackedDownload?.RemoteEpisode is { IsPartialPack: true } && trackedDownload.State == TrackedDownloadState.Downloading)
            {
                trackedDownload.RemoteEpisode.Episodes = trackedDownload.RemoteEpisode.Episodes
                                                                        .Concat(covered.Where(e => trackedDownload.RemoteEpisode.Episodes.All(t => t.Id != e.Id)))
                                                                        .ToList();
            }

            _eventAggregator.PublishEvent(new EpisodeGrabbedEvent(remoteEpisode)
            {
                DownloadClient = downloadClient.Name,
                DownloadClientId = downloadClient.Definition.Id,
                DownloadClientName = downloadClient.Definition.Name,
                DownloadId = downloadId
            });

            return covered;
        }

        public void Handle(TrackedDownloadRefreshedEvent message)
        {
            foreach (var seriesId in _searchOnNextRefresh.Keys.ToList())
            {
                _searchOnNextRefresh.TryRemove(seriesId, out _);

                // Searches the series' missing episodes by season, so season releases are grabbed where they exist and single episodes otherwise
                _commandQueueManager.Push(new MissingEpisodeSearchCommand(seriesId));
            }

            foreach (var trackedDownload in message.TrackedDownloads)
            {
                SkipImportedEpisodes(trackedDownload);
                StartTorrentLeftWaiting(trackedDownload);
                SkipExtrasOfDownloadingPack(trackedDownload);

                if (trackedDownload.State == TrackedDownloadState.ImportPending)
                {
                    FollowChosenFilesBeforeImport(trackedDownload);
                }

                if (trackedDownload.FileSelectionChecked ||
                    trackedDownload.State != TrackedDownloadState.Downloading ||
                    trackedDownload.RemoteEpisode is not { IsPartialPack: true })
                {
                    continue;
                }

                try
                {
                    var downloadClient = _downloadClientProvider.Get(trackedDownload.DownloadClient);
                    var downloadId = trackedDownload.DownloadItem.DownloadId;

                    if (downloadClient is not ISelectTorrentFiles fileSelector)
                    {
                        trackedDownload.FileSelectionChecked = true;
                        continue;
                    }

                    if (RemovePackWithoutWantedEpisodes(trackedDownload, downloadClient, fileSelector))
                    {
                        continue;
                    }

                    if (StartHeldPack(trackedDownload, fileSelector))
                    {
                        continue;
                    }

                    // Magnet links only have a file list once the client has the torrent's metadata
                    if (!fileSelector.IsTorrentFileSelectionApplied(downloadId) &&
                        !ApplyFileSelection(downloadClient, downloadId, trackedDownload.RemoteEpisode))
                    {
                        continue;
                    }

                    FollowChosenFiles(trackedDownload, fileSelector);
                }
                catch (Exception ex)
                {
                    _logger.Warn(ex, "Couldn't select the wanted files of {0}", trackedDownload.DownloadItem.Title);
                }
            }
        }

        // A torrent added stopped so its files could be chosen is always started, also when it isn't seen as a partial pack
        // (anymore) and no files are chosen. One that someone stopped is left alone.
        private void StartTorrentLeftWaiting(TrackedDownload trackedDownload)
        {
            // Without an added date it's still being grabbed
            if (trackedDownload.DownloadItem?.Status != DownloadItemStatus.Paused || trackedDownload.Added == null)
            {
                return;
            }

            // Its files are chosen below, which starts it
            if (trackedDownload.State == TrackedDownloadState.Downloading && trackedDownload.RemoteEpisode is { IsPartialPack: true, Series: not null })
            {
                return;
            }

            try
            {
                var downloadId = trackedDownload.DownloadItem.DownloadId;

                if (_downloadClientProvider.Get(trackedDownload.DownloadClient) is ISelectTorrentFiles fileSelector &&
                    fileSelector.IsWaitingForFileSelection(downloadId))
                {
                    _logger.Info("{0} was still waiting for its files to be chosen, started it", trackedDownload.DownloadItem.Title);

                    fileSelector.StartAfterFileSelection(downloadId);
                }
            }
            catch (Exception ex)
            {
                _logger.Warn(ex, "Couldn't start {0}", trackedDownload.DownloadItem.Title);
            }
        }

        // Earlier versions stopped a pack whose files couldn't be matched until someone chose them. Those are started again.
        private bool StartHeldPack(TrackedDownload trackedDownload, ISelectTorrentFiles fileSelector)
        {
            var downloadId = trackedDownload.DownloadItem.DownloadId;
            var remoteEpisode = trackedDownload.RemoteEpisode;

            if (remoteEpisode.Series == null || !fileSelector.IsHeldWithoutWantedFiles(downloadId))
            {
                return false;
            }

            var files = fileSelector.GetTorrentFileSelection(downloadId);

            if (files.Empty())
            {
                return true;
            }

            var selection = _packFileSelector.Select(remoteEpisode.Series, remoteEpisode.Episodes.Select(e => e.Id).ToList(), files);

            if (!selection.Matched)
            {
                SkipOtherEpisodes(fileSelector, downloadId, remoteEpisode, selection, files);
            }

            fileSelector.StartAfterFileSelection(downloadId);

            return true;
        }

        // A season pack that is downloaded whole (a magnet link had no file list when it was grabbed, or it was grabbed
        // before extras were skipped) still has its OVAs, openings and other extras turned off, once.
        private void SkipExtrasOfDownloadingPack(TrackedDownload trackedDownload)
        {
            var downloadId = trackedDownload.DownloadItem?.DownloadId;

            if (downloadId.IsNullOrWhiteSpace() ||
                trackedDownload.State != TrackedDownloadState.Downloading ||
                trackedDownload.RemoteEpisode is not { IsPartialPack: false, Series: not null, ParsedEpisodeInfo: { FullSeason: true } } remoteEpisode ||
                !_configService.PartialMultiSeasonPacks ||
                _extrasChecked.ContainsKey(downloadId))
            {
                return;
            }

            try
            {
                var downloadClient = _downloadClientProvider.Get(trackedDownload.DownloadClient);

                if (downloadClient is not ISelectTorrentFiles fileSelector)
                {
                    _extrasChecked[downloadId] = true;

                    return;
                }

                // Only torrents Sonarr grabbed, not ones someone added by hand
                if (_historyService.FindByDownloadId(downloadId).All(h => h.EventType != EpisodeHistoryEventType.Grabbed))
                {
                    _extrasChecked[downloadId] = true;

                    return;
                }

                if (fileSelector.IsHeldWithoutWantedFiles(downloadId))
                {
                    return;
                }

                var files = fileSelector.GetTorrentFileSelection(downloadId);

                // Magnet links only have a file list once the client has the torrent's metadata
                if (files.Empty())
                {
                    return;
                }

                var extras = _packFileSelector.FindExtraFiles(remoteEpisode.Series, files)
                                              .Where(index => files.Any(f => f.Index == index && f.Wanted))
                                              .ToList();

                if (extras.Any())
                {
                    fileSelector.SetTorrentFilesWanted(downloadId, extras, false);

                    _logger.Info("Skipping {0} OVA, opening and extra files of {1}", extras.Count, trackedDownload.DownloadItem.Title);
                }

                _extrasChecked[downloadId] = true;
            }
            catch (Exception ex)
            {
                _logger.Debug(ex, "Couldn't skip the extras of {0}", trackedDownload.DownloadItem.Title);
            }
        }

        // A pack that finished while Sonarr wasn't looking still expects the episodes of files that were turned off
        // meanwhile. Those aren't imported, so it would wait for them forever.
        private void FollowChosenFilesBeforeImport(TrackedDownload trackedDownload)
        {
            if (trackedDownload.RemoteEpisode is not { Series: not null } remoteEpisode)
            {
                return;
            }

            try
            {
                if (_downloadClientProvider.Get(trackedDownload.DownloadClient) is not ISelectTorrentFiles fileSelector)
                {
                    return;
                }

                if (remoteEpisode.IsPartialPack)
                {
                    FollowChosenFiles(trackedDownload, fileSelector);
                }
                else if (remoteEpisode.Episodes.Count > 1)
                {
                    LeaveOutTurnedOffEpisodes(trackedDownload, fileSelector);
                }
            }
            catch (Exception ex)
            {
                _logger.Debug(ex, "Couldn't check the chosen files of {0}", trackedDownload.DownloadItem.Title);
            }
        }

        // A pack that was downloaded whole, except for files that were turned off later: usually episodes that were imported
        // from another download first. An episode the pack doesn't have at all is still expected, so it's reported.
        private void LeaveOutTurnedOffEpisodes(TrackedDownload trackedDownload, ISelectTorrentFiles fileSelector)
        {
            var remoteEpisode = trackedDownload.RemoteEpisode;
            var files = fileSelector.GetTorrentFileSelection(trackedDownload.DownloadItem.DownloadId);
            var chosen = files.Where(f => f.Wanted).ToList();

            if (chosen.Empty() || chosen.Count == files.Count)
            {
                return;
            }

            var episodeIds = remoteEpisode.Episodes.Select(e => e.Id).ToList();
            var turnedOff = _packFileSelector.Select(remoteEpisode.Series, episodeIds, files).CoveredEpisodeIds
                                             .Except(_packFileSelector.Select(remoteEpisode.Series, episodeIds, chosen).CoveredEpisodeIds)
                                             .ToHashSet();

            var remaining = remoteEpisode.Episodes.Where(e => !turnedOff.Contains(e.Id)).ToList();

            if (remaining.Any())
            {
                remoteEpisode.Episodes = remaining;
            }
        }

        // The tracked download covers the episodes in the files chosen in the download client, whether Sonarr or
        // someone else chose them. Wanted episodes the pack doesn't have are searched for separately, once.
        private void FollowChosenFiles(TrackedDownload trackedDownload, ISelectTorrentFiles fileSelector)
        {
            var downloadId = trackedDownload.DownloadItem.DownloadId;
            var remoteEpisode = trackedDownload.RemoteEpisode;

            if (remoteEpisode.Series == null || fileSelector.IsHeldWithoutWantedFiles(downloadId))
            {
                return;
            }

            var chosen = fileSelector.GetTorrentFileSelection(downloadId).Where(f => f.Wanted).ToList();

            if (chosen.Empty())
            {
                return;
            }

            var packEpisodes = remoteEpisode.PackEpisodes ?? remoteEpisode.Episodes;
            var signature = string.Join(",", chosen.Select(f => f.Index).OrderBy(i => i));

            if (!_chosenFiles.TryGetValue(downloadId, out var known) || known.Signature != signature)
            {
                var selection = _packFileSelector.Select(remoteEpisode.Series, packEpisodes.Select(e => e.Id).ToList(), chosen);

                known = new ChosenFiles(signature, selection.CoveredEpisodeIds.ToHashSet());
                _chosenFiles[downloadId] = known;
            }

            // When no episode was found in them, someone chooses its files in the download client
            if (known.EpisodeIds.Count == 0)
            {
                return;
            }

            var missing = remoteEpisode.Episodes.Where(e => !known.EpisodeIds.Contains(e.Id)).ToList();

            // Every file of a finished pack that more was taken from is still on, but only what was taken now is expected
            var expected = remoteEpisode.ExistingPackSince == null ? packEpisodes : remoteEpisode.Episodes;

            remoteEpisode.PackEpisodes = packEpisodes;
            remoteEpisode.Episodes = expected.Where(e => known.EpisodeIds.Contains(e.Id)).ToList();

            if (missing.Empty())
            {
                return;
            }

            RememberMissing(trackedDownload, missing);

            var searched = _searchedSeparately.GetOrAdd(downloadId, _ => new HashSet<int>());

            lock (searched)
            {
                if (missing.All(e => searched.Contains(e.Id)))
                {
                    return;
                }

                searched.UnionWith(missing.Select(e => e.Id));
            }

            _logger.Info("{0} doesn't contain {1} of the wanted episodes ({2}), searching for them separately",
                trackedDownload.DownloadItem.Title,
                missing.Count,
                string.Join(", ", missing.Select(e => $"S{e.SeasonNumber:00}E{e.EpisodeNumber:00}")));

            // The queue still lists these episodes until it's rebuilt after this refresh, and the search skips queued episodes
            _searchOnNextRefresh.TryAdd(remoteEpisode.Series.Id, 0);
        }

        // A pack whose files are all other episodes is removed (or left seeding, when it has downloaded anything), and
        // the episodes are searched for again. It isn't blocklisted, so it can still be grabbed for the episodes it does have.
        private bool RemovePackWithoutWantedEpisodes(TrackedDownload trackedDownload, IDownloadClient downloadClient, ISelectTorrentFiles fileSelector)
        {
            var downloadId = trackedDownload.DownloadItem.DownloadId;
            var remoteEpisode = trackedDownload.RemoteEpisode;

            if (remoteEpisode.Series == null || remoteEpisode.Episodes.Empty() || !fileSelector.IsHeldWithoutWantedFiles(downloadId))
            {
                return false;
            }

            var files = fileSelector.GetTorrentFileSelection(downloadId);

            if (files.Empty())
            {
                return false;
            }

            var selection = _packFileSelector.Select(remoteEpisode.Series, remoteEpisode.Episodes.Select(e => e.Id).ToList(), files);

            if (selection.Matched || !selection.OnlyOtherEpisodes)
            {
                return false;
            }

            var episodes = remoteEpisode.Episodes;
            var episodeList = string.Join(", ", episodes.Select(e => $"S{e.SeasonNumber:00}E{e.EpisodeNumber:00}"));

            RememberMissing(trackedDownload, episodes);

            // A torrent that has downloaded anything is never removed: removing it could hurt the ratio on a private
            // tracker. Only what it started downloading is finished, and it's left seeding.
            var keep = files.Any(f => f.Progress > 0);

            if (keep)
            {
                _logger.Info("{0} doesn't contain any of the wanted episodes ({1}), left it seeding what it downloaded, searching for them again", trackedDownload.DownloadItem.Title, episodeList);

                fileSelector.SeedWhatWasDownloaded(downloadId);
            }
            else
            {
                _logger.Info("{0} doesn't contain any of the wanted episodes ({1}), removed it from the download client and searching for them again", trackedDownload.DownloadItem.Title, episodeList);

                downloadClient.RemoveItem(trackedDownload.DownloadItem, true);
            }

            trackedDownload.State = TrackedDownloadState.Ignored;

            _eventAggregator.PublishEvent(new DownloadIgnoredEvent
            {
                SeriesId = remoteEpisode.Series.Id,
                EpisodeIds = episodes.Select(e => e.Id).ToList(),
                Languages = remoteEpisode.Languages,
                Quality = remoteEpisode.ParsedEpisodeInfo?.Quality,
                SourceTitle = trackedDownload.DownloadItem.Title,
                DownloadClientInfo = trackedDownload.DownloadItem.DownloadClientInfo,
                DownloadId = downloadId,
                TrackedDownload = trackedDownload,
                Message = keep
                    ? "The release doesn't contain the wanted episodes. It was left seeding what it downloaded, and they are searched for again"
                    : "The release doesn't contain the wanted episodes. It was removed and they are searched for again"
            });

            // The queue still lists these episodes until it's rebuilt after this refresh, and the search skips queued episodes
            _searchOnNextRefresh.TryAdd(remoteEpisode.Series.Id, 0);

            return true;
        }

        private void RememberMissing(TrackedDownload trackedDownload, List<Episode> missing)
        {
            var remoteEpisode = trackedDownload.RemoteEpisode;

            // The release's title on the indexer may differ from the torrent's name in the download client
            var grabbedTitles = _historyService.FindByDownloadId(trackedDownload.DownloadItem.DownloadId)
                                               .Where(h => h.EventType == EpisodeHistoryEventType.Grabbed)
                                               .Select(h => h.SourceTitle);

            var titles = new[] { remoteEpisode.Release?.Title, trackedDownload.DownloadItem.Title, InfoHashKey(trackedDownload.DownloadItem.DownloadId) }.Concat(grabbedTitles);

            foreach (var title in titles.Where(t => t.IsNotNullOrWhiteSpace()).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                _packMissingEpisodes.Add(remoteEpisode.Series.Id, title, missing.Select(e => e.Id));
            }
        }

        private static string InfoHashKey(string infoHash)
        {
            return infoHash.IsNullOrWhiteSpace() ? null : "infohash:" + infoHash.ToLowerInvariant();
        }

        // One pack can have several qualities, so it goes by each file's name, and by the pack's name only where the file's says nothing
        private HashSet<int> FindBetterCopies(Series series, List<Episode> episodes, List<EpisodeHistory> imports, List<TorrentFileSelection> files, QualityModel packQuality)
        {
            var better = new HashSet<int>();
            var importedIds = imports.Select(h => h.EpisodeId).Distinct().ToList();
            var videos = files.Where(f => MediaFileExtensions.Extensions.Contains(Path.GetExtension(f.RelativePath)));

            foreach (var group in videos.Select(f => (File: f, Quality: GetFileQuality(f, packQuality))).GroupBy(f => f.Quality.Quality.Id))
            {
                var groupFiles = group.Select(f => f.File).ToList();
                var importedFromGroup = importedIds.Any() ? _packFileSelector.Select(series, importedIds, groupFiles).CoveredEpisodeIds : new HashSet<int>();
                var quality = GetActualQuality(group.First().Quality, imports.Where(h => importedFromGroup.Contains(h.EpisodeId)).ToList(), series);
                var covered = _packFileSelector.Select(series, episodes.Select(e => e.Id).ToList(), groupFiles).CoveredEpisodeIds;

                better.UnionWith(episodes.Where(e => covered.Contains(e.Id) && IsBetterQuality(e, quality, series)).Select(e => e.Id));
            }

            return better;
        }

        private static QualityModel GetFileQuality(TorrentFileSelection file, QualityModel packQuality)
        {
            var quality = QualityParser.ParseQualityName(Path.GetFileNameWithoutExtension(file.RelativePath));

            return quality.Quality == Quality.Unknown ? packQuality : quality;
        }

        // What was imported from the pack shows what its files really are ("1080p" in the name, 480p in the files)
        private static QualityModel GetActualQuality(QualityModel quality, List<EpisodeHistory> imports, Series series)
        {
            var comparer = new QualityModelComparer(series.QualityProfile.Value);

            return imports.Where(h => h.Quality?.Quality != null)
                          .Select(h => h.Quality)
                          .Append(quality)
                          .Aggregate((lowest, q) => comparer.Compare(q.Quality, lowest.Quality) < 0 ? q : lowest);
        }

        // Only the quality counts: a custom format in the pack's name may not be in the names of its files, which the import goes by
        private bool IsBetterQuality(Episode episode, QualityModel quality, Series series)
        {
            if (episode.EpisodeFile?.Value is not { } file)
            {
                return false;
            }

            var profile = series.QualityProfile.Value;

            return new QualityModelComparer(profile).Compare(quality, file.Quality) > 0 &&
                   _upgradableSpecification.QualityCutoffNotMet(profile, file.Quality, quality) &&
                   _upgradableSpecification.IsUpgradeAllowed(profile, file.Quality, new List<CustomFormat>(), quality, new List<CustomFormat>());
        }

        private bool IsMissingOrUpgradable(Episode episode, RemoteEpisode remoteEpisode)
        {
            if (episode.EpisodeFileId == 0)
            {
                return true;
            }

            var file = episode.EpisodeFile?.Value;

            return file == null || IsUpgradeOver(file, remoteEpisode);
        }

        private bool IsUpgradeOver(EpisodeFile file, RemoteEpisode remoteEpisode)
        {
            var qualityProfile = remoteEpisode.Series.QualityProfile.Value;
            var fileCustomFormats = _formatService.ParseCustomFormat(file);

            if (!_upgradableSpecification.CutoffNotMet(qualityProfile, file.Quality, fileCustomFormats, remoteEpisode.ParsedEpisodeInfo.Quality))
            {
                return false;
            }

            return _upgradableSpecification.IsUpgradable(qualityProfile,
                       file.Quality,
                       fileCustomFormats,
                       remoteEpisode.ParsedEpisodeInfo.Quality,
                       remoteEpisode.CustomFormats) == UpgradeableRejectReason.None;
        }

        // When an episode is imported, other downloads still fetching it stop fetching it, unless they'd be an upgrade
        // over what was imported. The rest of those torrents keeps downloading, and what they already have keeps seeding.
        // It's read from the library on every refresh, so it also works when Sonarr or the download client was restarted
        // or offline in between, and for magnet links that didn't have a file list yet.
        private void SkipImportedEpisodes(TrackedDownload trackedDownload)
        {
            var remoteEpisode = trackedDownload.RemoteEpisode;

            if (!_configService.PartialMultiSeasonPacks ||
                trackedDownload.State is not (TrackedDownloadState.Downloading or TrackedDownloadState.ImportPending or TrackedDownloadState.ImportBlocked) ||
                trackedDownload.Protocol != DownloadProtocol.Torrent ||
                trackedDownload.Added == null ||
                remoteEpisode?.Series == null)
            {
                return;
            }

            try
            {
                // Only what was imported after this was grabbed: a release someone grabbed over an existing file is what they want
                var importedIds = remoteEpisode.Episodes.Where(e => e.EpisodeFileId != 0 &&
                                                                    e.EpisodeFile?.Value is { } file &&
                                                                    file.DateAdded > trackedDownload.Added &&
                                                                    !IsUpgradeOver(file, remoteEpisode))
                                                        .Select(e => e.Id)
                                                        .ToHashSet();

                var downloadId = trackedDownload.DownloadItem.DownloadId;

                if (importedIds.Empty() || (_skippedImported.TryGetValue(downloadId, out var skipped) && importedIds.IsSubsetOf(skipped)))
                {
                    return;
                }

                if (_downloadClientProvider.Get(trackedDownload.DownloadClient) is ISelectTorrentFiles fileSelector &&
                    SkipImportedEpisodes(trackedDownload, importedIds, fileSelector))
                {
                    _skippedImported[downloadId] = importedIds;
                }
            }
            catch (Exception ex)
            {
                _logger.Warn(ex, "Couldn't skip already imported episodes in {0}", trackedDownload.DownloadItem.Title);
            }
        }

        // Returns false when it has to be tried again on the next refresh
        private bool SkipImportedEpisodes(TrackedDownload trackedDownload, HashSet<int> importedIds, ISelectTorrentFiles fileSelector)
        {
            var remoteEpisode = trackedDownload.RemoteEpisode;
            var downloadId = trackedDownload.DownloadItem.DownloadId;
            var files = fileSelector.GetTorrentFileSelection(downloadId);

            // Magnet links only have a file list once the client has the torrent's metadata
            if (files.Empty())
            {
                return false;
            }

            // The client calls a torrent with every file turned off complete, so it can be waiting for an import after a restart.
            // Anything else that is being imported is left to the import.
            if (trackedDownload.State != TrackedDownloadState.Downloading && (files.Any(f => f.Wanted) || remoteEpisode.Episodes.Any(e => !importedIds.Contains(e.Id))))
            {
                return true;
            }

            // It has all it was going to download, the import decides what happens with it
            if (files.Any(f => f.Wanted) && files.Where(f => f.Wanted).All(f => f.Progress >= 1))
            {
                return true;
            }

            var remaining = remoteEpisode.Episodes.Where(e => !importedIds.Contains(e.Id)).ToList();

            if (remaining.Empty())
            {
                _logger.Info("{0} only has episodes that are already imported and not upgraded by it, turned its files off, the torrent keeps running and seeds what it downloaded", trackedDownload.DownloadItem.Title);

                // The torrent stays in the client. Files that already started finish when the setting is off.
                if (_configService.StopStartedDuplicateFiles)
                {
                    var unfinished = files.Where(f => f.Wanted && f.Progress < 1).Select(f => f.Index).ToList();

                    fileSelector.SetTorrentFilesWanted(downloadId, unfinished, false);
                }
                else
                {
                    fileSelector.SeedWhatWasDownloaded(downloadId);
                }

                // Added stopped until its files were chosen, which is done now
                if (remoteEpisode.IsPartialPack && !fileSelector.IsTorrentFileSelectionApplied(downloadId))
                {
                    fileSelector.StartAfterFileSelection(downloadId);
                    fileSelector.MarkTorrentFileSelectionApplied(downloadId);
                }

                // Nothing more to import from it: the queue shouldn't wait for it. Kept in the history, so it's still known after a restart.
                trackedDownload.State = TrackedDownloadState.Ignored;

                _eventAggregator.PublishEvent(new DownloadIgnoredEvent
                {
                    SeriesId = remoteEpisode.Series.Id,
                    EpisodeIds = remoteEpisode.Episodes.Select(e => e.Id).ToList(),
                    Languages = remoteEpisode.Languages,
                    Quality = remoteEpisode.ParsedEpisodeInfo?.Quality,
                    SourceTitle = trackedDownload.DownloadItem.Title,
                    DownloadClientInfo = trackedDownload.DownloadItem.DownloadClientInfo,
                    DownloadId = downloadId,
                    TrackedDownload = trackedDownload,
                    Message = "Its episodes were already imported from another release and it isn't an upgrade. It keeps running in the download client and seeds what it downloaded"
                });

                return true;
            }

            var selection = _packFileSelector.Select(remoteEpisode.Series, remaining.Select(e => e.Id).ToList(), files);

            // Only files that are clearly other episodes, and what belongs to them. A video that couldn't be matched is left on.
            var skip = files.Where(f => f.Wanted && f.Progress < 1 && (f.Progress <= 0 || _configService.StopStartedDuplicateFiles))
                            .Where(f => selection.OtherEpisodeFiles.Contains(f.Index) ||
                                        (selection.Matched && !selection.WantedFiles.Contains(f.Index) && !MediaFileExtensions.Extensions.Contains(Path.GetExtension(f.RelativePath))))
                            .Select(f => f.Index)
                            .ToList();

            if (skip.Any())
            {
                fileSelector.SetTorrentFilesWanted(downloadId, skip, false);
                _logger.Info("{0}: {1} files are already imported and not upgraded by it, turned them off and kept downloading the rest", trackedDownload.DownloadItem.Title, skip.Count);
            }

            // A pack that is downloaded whole stays that way, so it's never held or removed for the episodes that are left
            if (remoteEpisode.IsPartialPack && selection.Matched)
            {
                remoteEpisode.Episodes = remaining;
            }

            return true;
        }
    }
}
