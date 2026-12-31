using System;
using System.Collections.Generic;
using System.Linq;
using FizzWare.NBuilder;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.CustomFormats;
using NzbDrone.Core.Datastore;
using NzbDrone.Core.DecisionEngine;
using NzbDrone.Core.DecisionEngine.Specifications;
using NzbDrone.Core.Download;
using NzbDrone.Core.Download.Clients;
using NzbDrone.Core.Download.History;
using NzbDrone.Core.Download.PartialPacks;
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
using NzbDrone.Core.Profiles.Qualities;
using NzbDrone.Core.Qualities;
using NzbDrone.Core.Test.Framework;
using NzbDrone.Core.Tv;
using NzbDrone.Test.Common;

namespace NzbDrone.Core.Test.Download.PartialPacks
{
    public interface ISelectingDownloadClient : IDownloadClient, ISelectTorrentFiles
    {
    }

    [TestFixture]
    public class PartialPackServiceFixture : CoreTest<PartialPackService>
    {
        private RemoteEpisode _remoteEpisode;
        private Mock<ISelectingDownloadClient> _downloadClient;
        private List<TorrentFileSelection> _files;

        [SetUp]
        public void Setup()
        {
            var series = Builder<Series>.CreateNew()
                                        .With(s => s.Id = 1)
                                        .With(s => s.QualityProfile = new LazyLoaded<QualityProfile>(new QualityProfile()))
                                        .Build();

            var episodes = new List<Episode>();

            for (var i = 1; i <= 6; i++)
            {
                episodes.Add(new Episode { Id = i, SeriesId = 1, SeasonNumber = i <= 3 ? 1 : 2, EpisodeNumber = i <= 3 ? i : i - 3, Monitored = i > 3 });
            }

            _remoteEpisode = new RemoteEpisode
            {
                Series = series,
                Episodes = episodes,
                ParsedEpisodeInfo = new ParsedEpisodeInfo { FullSeason = true, SeasonNumbers = [1, 2] },
                Release = new ReleaseInfo { Title = "Series.S01-S02.1080p.WEB-DL-Group", DownloadProtocol = DownloadProtocol.Torrent }
            };

            _files = Enumerable.Range(0, 6)
                               .Select(i => new TorrentFileSelection { Index = i, RelativePath = $"file{i}.mkv", Wanted = true })
                               .ToList();

            _downloadClient = new Mock<ISelectingDownloadClient>();
            _downloadClient.Setup(c => c.GetTorrentFileSelection("HASH")).Returns(() => _files);

            Mocker.GetMock<IConfigService>().SetupGet(c => c.PartialMultiSeasonPacks).Returns(true);
            Mocker.GetMock<IConfigService>().SetupGet(c => c.StopStartedDuplicateFiles).Returns(true);

            Mocker.GetMock<IPackMissingEpisodesRepository>().Setup(r => r.All()).Returns(new List<PackMissingEpisodes>());
            Mocker.GetMock<IPackMissingEpisodesRepository>().Setup(r => r.Insert(It.IsAny<PackMissingEpisodes>())).Returns<PackMissingEpisodes>(m => m);
            Mocker.SetConstant<IPackMissingEpisodesService>(Mocker.Resolve<PackMissingEpisodesService>());
            Mocker.GetMock<IHistoryService>().Setup(h => h.FindByDownloadId(It.IsAny<string>())).Returns(new List<EpisodeHistory>());
        }

        private void GivenSelection(bool matched, params int[] wantedFiles)
        {
            var result = new PackFileSelectionResult { Matched = matched };
            result.WantedFiles.UnionWith(wantedFiles);

            Mocker.GetMock<IPackFileSelector>()
                  .Setup(s => s.Select(It.IsAny<Series>(), It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<List<TorrentFileSelection>>()))
                  .Returns(result);
        }

        [Test]
        public void should_narrow_to_monitored_missing_episodes()
        {
            Subject.NarrowToWantedEpisodes(_remoteEpisode, null);

            _remoteEpisode.IsPartialPack.Should().BeTrue();
            _remoteEpisode.Episodes.Select(e => e.Id).Should().BeEquivalentTo(new[] { 4, 5, 6 });
            _remoteEpisode.PackEpisodes.Should().HaveCount(6);
        }

        [TestCase(6, true)]
        [TestCase(2, false)]
        public void should_narrow_a_pack_named_after_its_episodes_but_not_a_double_episode(int episodesInName, bool partial)
        {
            _remoteEpisode.ParsedEpisodeInfo = new ParsedEpisodeInfo { AbsoluteEpisodeNumbers = Enumerable.Range(1, episodesInName).ToArray() };

            Subject.NarrowToWantedEpisodes(_remoteEpisode, null);

            _remoteEpisode.IsPartialPack.Should().Be(partial);
        }

        [Test]
        public void should_include_unmonitored_episodes_that_were_searched_for()
        {
            var criteria = new SeasonSearchCriteria { Episodes = _remoteEpisode.Episodes.Where(e => e.Id == 1).ToList() };

            Subject.NarrowToWantedEpisodes(_remoteEpisode, criteria);

            _remoteEpisode.Episodes.Select(e => e.Id).Should().BeEquivalentTo(new[] { 1, 4, 5, 6 });
        }

        [Test]
        public void should_skip_extras_of_a_downloading_season_pack_once_its_file_list_is_there()
        {
            _files.Clear();

            var tracked = new TrackedDownload
            {
                DownloadClient = 5,
                State = TrackedDownloadState.Downloading,
                DownloadItem = new DownloadClientItem { DownloadId = "HASH", Title = _remoteEpisode.Release.Title, Status = DownloadItemStatus.Downloading },
                RemoteEpisode = _remoteEpisode
            };

            Mocker.GetMock<IProvideDownloadClient>().Setup(c => c.Get(5)).Returns(_downloadClient.Object);
            Mocker.GetMock<IHistoryService>().Setup(h => h.FindByDownloadId("HASH"))
                  .Returns(new List<EpisodeHistory> { new EpisodeHistory { EventType = EpisodeHistoryEventType.Grabbed } });
            Mocker.GetMock<IPackFileSelector>()
                  .Setup(s => s.FindExtraFiles(It.IsAny<Series>(), It.IsAny<List<TorrentFileSelection>>()))
                  .Returns(new HashSet<int> { 4, 5 });

            var refreshed = new TrackedDownloadRefreshedEvent(new List<TrackedDownload> { tracked });

            // A magnet link has no file list yet
            Subject.Handle(refreshed);

            _downloadClient.Verify(c => c.SetTorrentFilesWanted(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<int>>(), false), Times.Never());

            _files.AddRange(Enumerable.Range(0, 6).Select(i => new TorrentFileSelection { Index = i, RelativePath = $"file{i}.mkv", Wanted = true }));

            Subject.Handle(refreshed);
            Subject.Handle(refreshed);

            _downloadClient.Verify(c => c.SetTorrentFilesWanted("HASH", It.Is<IReadOnlyCollection<int>>(l => l.SequenceEqual(new[] { 4, 5 })), false), Times.Once());
        }

        [Test]
        public void should_not_narrow_when_disabled()
        {
            Mocker.GetMock<IConfigService>().SetupGet(c => c.PartialMultiSeasonPacks).Returns(false);

            Subject.NarrowToWantedEpisodes(_remoteEpisode, null);

            _remoteEpisode.IsPartialPack.Should().BeFalse();
            _remoteEpisode.Episodes.Should().HaveCount(6);
        }

        [Test]
        public void should_not_narrow_usenet_releases()
        {
            _remoteEpisode.Release.DownloadProtocol = DownloadProtocol.Usenet;

            Subject.NarrowToWantedEpisodes(_remoteEpisode, null);

            _remoteEpisode.IsPartialPack.Should().BeFalse();
        }

        [Test]
        public void should_narrow_a_single_season_pack()
        {
            _remoteEpisode.ParsedEpisodeInfo.SeasonNumbers = [2];

            Subject.NarrowToWantedEpisodes(_remoteEpisode, null);

            _remoteEpisode.IsPartialPack.Should().BeTrue();
        }

        [Test]
        public void should_not_narrow_when_every_episode_is_wanted()
        {
            _remoteEpisode.Episodes.ForEach(e => e.Monitored = true);

            Subject.NarrowToWantedEpisodes(_remoteEpisode, null);

            _remoteEpisode.IsPartialPack.Should().BeFalse();
            _remoteEpisode.SkipPackExtras.Should().BeTrue();
        }

        [Test]
        public void should_turn_off_only_the_extras_of_a_pack_downloaded_whole()
        {
            _remoteEpisode.Episodes.ForEach(e => e.Monitored = true);
            Subject.NarrowToWantedEpisodes(_remoteEpisode, null);

            Mocker.GetMock<IPackFileSelector>()
                  .Setup(s => s.FindExtraFiles(It.IsAny<Series>(), It.IsAny<List<TorrentFileSelection>>()))
                  .Returns(new HashSet<int> { 4, 5 });

            Subject.ApplyFileSelection(_downloadClient.Object, "HASH", _remoteEpisode).Should().BeTrue();

            _downloadClient.Verify(c => c.SetTorrentFilesWanted("HASH", It.Is<IReadOnlyCollection<int>>(l => l.SequenceEqual(new[] { 4, 5 })), false), Times.Once());
            _downloadClient.Verify(c => c.MarkTorrentFileSelectionApplied(It.IsAny<string>()), Times.Never());
            _downloadClient.Verify(c => c.HoldTorrentWithoutWantedFiles(It.IsAny<string>()), Times.Never());
        }

        [Test]
        public void should_not_narrow_when_no_episode_is_wanted()
        {
            _remoteEpisode.Episodes.ForEach(e => e.Monitored = false);

            Subject.NarrowToWantedEpisodes(_remoteEpisode, null);

            _remoteEpisode.IsPartialPack.Should().BeFalse();
            _remoteEpisode.Episodes.Should().HaveCount(6);
        }

        [Test]
        public void should_turn_off_unwanted_files_and_mark_the_torrent()
        {
            Subject.NarrowToWantedEpisodes(_remoteEpisode, null);
            GivenSelection(true, 3, 4, 5);

            Subject.ApplyFileSelection(_downloadClient.Object, "HASH", _remoteEpisode).Should().BeTrue();

            _downloadClient.Verify(c => c.SetTorrentFilesWanted("HASH", It.Is<IReadOnlyCollection<int>>(l => l.SequenceEqual(new[] { 0, 1, 2 })), false), Times.Once());
            _downloadClient.Verify(c => c.MarkTorrentFileSelectionApplied("HASH"), Times.Once());
        }

        [Test]
        public void should_wait_when_the_file_list_is_not_available()
        {
            Subject.NarrowToWantedEpisodes(_remoteEpisode, null);
            _files = new List<TorrentFileSelection>();

            Subject.ApplyFileSelection(_downloadClient.Object, "HASH", _remoteEpisode).Should().BeFalse();

            _downloadClient.Verify(c => c.SetTorrentFilesWanted(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<bool>()), Times.Never());
            _downloadClient.Verify(c => c.MarkTorrentFileSelectionApplied(It.IsAny<string>()), Times.Never());
        }

        [Test]
        public void should_start_and_only_turn_off_other_episodes_when_files_cannot_be_matched()
        {
            Subject.NarrowToWantedEpisodes(_remoteEpisode, null);
            GivenSelectionWithOtherEpisodes(false, false, 0, 1);

            Subject.ApplyFileSelection(_downloadClient.Object, "HASH", _remoteEpisode).Should().BeTrue();

            _downloadClient.Verify(c => c.SetTorrentFilesWanted("HASH", It.Is<IReadOnlyCollection<int>>(l => l.SequenceEqual(new[] { 0, 1 })), false), Times.Once());
            _downloadClient.Verify(c => c.HoldTorrentWithoutWantedFiles(It.IsAny<string>()), Times.Never());
            _downloadClient.Verify(c => c.StartAfterFileSelection("HASH"), Times.Once());
            _downloadClient.Verify(c => c.MarkTorrentFileSelectionApplied("HASH"), Times.Once());
        }

        [Test]
        public void should_hold_a_pack_with_only_other_episodes_until_it_is_removed()
        {
            Subject.NarrowToWantedEpisodes(_remoteEpisode, null);
            GivenSelectionWithOtherEpisodes(false, true, 0, 1, 2);

            Subject.ApplyFileSelection(_downloadClient.Object, "HASH", _remoteEpisode).Should().BeTrue();

            _downloadClient.Verify(c => c.HoldTorrentWithoutWantedFiles("HASH"), Times.Once());
            _downloadClient.Verify(c => c.StartAfterFileSelection(It.IsAny<string>()), Times.Never());
        }

        [Test]
        public void should_try_again_when_the_torrent_could_not_be_started()
        {
            Subject.NarrowToWantedEpisodes(_remoteEpisode, null);
            GivenSelection(true, 3, 4, 5);
            _downloadClient.Setup(c => c.StartAfterFileSelection("HASH")).Throws(new DownloadClientException("offline"));

            Assert.Throws<DownloadClientException>(() => Subject.ApplyFileSelection(_downloadClient.Object, "HASH", _remoteEpisode));

            _downloadClient.Verify(c => c.MarkTorrentFileSelectionApplied(It.IsAny<string>()), Times.Never());
        }

        private void GivenSelectionWithOtherEpisodes(bool matched, bool onlyOtherEpisodes, params int[] otherFiles)
        {
            var result = new PackFileSelectionResult { Matched = matched, OnlyOtherEpisodes = onlyOtherEpisodes };
            result.OtherEpisodeFiles.UnionWith(otherFiles);

            Mocker.GetMock<IPackFileSelector>()
                  .Setup(s => s.Select(It.IsAny<Series>(), It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<List<TorrentFileSelection>>()))
                  .Returns(result);
        }

        [Test]
        public void should_not_touch_a_release_that_is_wanted_as_a_whole()
        {
            Subject.ApplyFileSelection(_downloadClient.Object, "HASH", _remoteEpisode).Should().BeTrue();

            _downloadClient.Verify(c => c.GetTorrentFileSelection(It.IsAny<string>()), Times.Never());
        }

        [Test]
        public void should_keep_a_failed_pack_that_has_finished_files_and_stop_the_rest()
        {
            Subject.NarrowToWantedEpisodes(_remoteEpisode, null);

            _files[3].Progress = 1;
            _files[4].Progress = 0.4;
            _files[5].Progress = 0;
            _files.Take(3).ToList().ForEach(f => f.Wanted = false);

            Mocker.GetMock<IProvideDownloadClient>().Setup(c => c.Get(5)).Returns(_downloadClient.Object);

            var trackedDownload = new TrackedDownload
            {
                DownloadClient = 5,
                DownloadItem = new DownloadClientItem { DownloadId = "HASH", Title = "Series.S01-S02" },
                RemoteEpisode = _remoteEpisode
            };

            Subject.KeepFailedPack(trackedDownload).Should().BeTrue();

            _downloadClient.Verify(c => c.SetTorrentFilesWanted("HASH", It.Is<IReadOnlyCollection<int>>(l => l.SequenceEqual(new[] { 4, 5 })), false), Times.Once());
        }

        [Test]
        public void should_not_keep_a_failed_pack_without_finished_files()
        {
            Subject.NarrowToWantedEpisodes(_remoteEpisode, null);

            Mocker.GetMock<IProvideDownloadClient>().Setup(c => c.Get(5)).Returns(_downloadClient.Object);

            var trackedDownload = new TrackedDownload
            {
                DownloadClient = 5,
                DownloadItem = new DownloadClientItem { DownloadId = "HASH", Title = "Series.S01-S02" },
                RemoteEpisode = _remoteEpisode
            };

            Subject.KeepFailedPack(trackedDownload).Should().BeFalse();

            _downloadClient.Verify(c => c.SetTorrentFilesWanted(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<bool>()), Times.Never());
        }

        private TrackedDownload GivenTrackedPack(params int[] coveredEpisodeIds)
        {
            Subject.NarrowToWantedEpisodes(_remoteEpisode, null);

            var result = new PackFileSelectionResult { Matched = true };
            result.CoveredEpisodeIds.UnionWith(coveredEpisodeIds);

            Mocker.GetMock<IPackFileSelector>()
                  .Setup(s => s.Select(It.IsAny<Series>(), It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<List<TorrentFileSelection>>()))
                  .Returns(result);

            Mocker.GetMock<IProvideDownloadClient>().Setup(c => c.Get(5)).Returns(_downloadClient.Object);
            _downloadClient.Setup(c => c.IsTorrentFileSelectionApplied("HASH")).Returns(true);

            return new TrackedDownload
            {
                DownloadClient = 5,
                State = TrackedDownloadState.Downloading,
                DownloadItem = new DownloadClientItem { DownloadId = "HASH", Title = _remoteEpisode.Release.Title, Status = DownloadItemStatus.Downloading },
                RemoteEpisode = _remoteEpisode
            };
        }

        [Test]
        public void should_search_separately_for_wanted_episodes_the_pack_does_not_contain()
        {
            var trackedDownload = GivenTrackedPack(4, 5);

            Subject.Handle(new TrackedDownloadRefreshedEvent(new List<TrackedDownload> { trackedDownload }));

            trackedDownload.RemoteEpisode.Episodes.Select(e => e.Id).Should().BeEquivalentTo(new[] { 4, 5 });

            Mocker.GetMock<IManageCommandQueue>()
                  .Verify(c => c.Push(It.IsAny<MissingEpisodeSearchCommand>(), It.IsAny<CommandPriority>(), It.IsAny<CommandTrigger>()), Times.Never());

            // Searched on the next refresh, when the queue no longer lists the missing episodes
            Subject.Handle(new TrackedDownloadRefreshedEvent(new List<TrackedDownload>()));

            Mocker.GetMock<IManageCommandQueue>()
                  .Verify(c => c.Push(It.Is<MissingEpisodeSearchCommand>(m => m.SeriesId == 1), It.IsAny<CommandPriority>(), It.IsAny<CommandTrigger>()), Times.Once());
        }

        [Test]
        public void should_not_want_missing_episodes_from_the_same_pack_again()
        {
            var trackedDownload = GivenTrackedPack(4, 5);
            var episodes = _remoteEpisode.PackEpisodes;

            Subject.Handle(new TrackedDownloadRefreshedEvent(new List<TrackedDownload> { trackedDownload }));

            var again = new RemoteEpisode
            {
                Series = _remoteEpisode.Series,
                Episodes = episodes,
                ParsedEpisodeInfo = _remoteEpisode.ParsedEpisodeInfo,
                Release = new ReleaseInfo { Title = _remoteEpisode.Release.Title, DownloadProtocol = DownloadProtocol.Torrent }
            };

            Subject.NarrowToWantedEpisodes(again, null);

            again.Episodes.Select(e => e.Id).Should().BeEquivalentTo(new[] { 4, 5 });
        }

        [Test]
        public void should_not_search_when_the_pack_has_every_wanted_episode()
        {
            var trackedDownload = GivenTrackedPack(4, 5, 6);

            Subject.Handle(new TrackedDownloadRefreshedEvent(new List<TrackedDownload> { trackedDownload }));

            trackedDownload.RemoteEpisode.Episodes.Should().HaveCount(3);

            Mocker.GetMock<IManageCommandQueue>()
                  .Verify(c => c.Push(It.IsAny<MissingEpisodeSearchCommand>(), It.IsAny<CommandPriority>(), It.IsAny<CommandTrigger>()), Times.Never());
        }

        [Test]
        public void should_not_reuse_packs_when_turned_off()
        {
            Mocker.GetMock<IConfigService>().SetupGet(c => c.ReuseMultiSeasonPacks).Returns(false);

            Subject.DownloadFromExistingPacks(_remoteEpisode.Series, _remoteEpisode.Episodes).Should().BeEmpty();

            Mocker.GetMock<NzbDrone.Core.History.IHistoryService>()
                  .Verify(c => c.GetBySeries(It.IsAny<int>(), It.IsAny<NzbDrone.Core.History.EpisodeHistoryEventType?>()), Times.Never());
        }

        // A finished pack (seasons 1 and 2, 1080p) with episodes 1-3 in it that were grabbed, and 4-6 that weren't.
        // Every episode has an SDTV file, except the missing ones.
        private List<EpisodeHistory> GivenFinishedPack(params int[] missing)
        {
            const string title = "Series.S01-S02.1080p.WEB-DL.x264-GRP";
            var profile = new QualityProfile { UpgradeAllowed = true, Cutoff = Quality.WEBDL1080p.Id, Items = Qualities.QualityFixture.GetDefaultQualities() };

            _remoteEpisode.Series.QualityProfile = new LazyLoaded<QualityProfile>(profile);
            _remoteEpisode.ParsedEpisodeInfo = NzbDrone.Core.Parser.Parser.ParseTitle(title);

            foreach (var episode in _remoteEpisode.Episodes.Where(e => !missing.Contains(e.Id)))
            {
                GivenFile(episode, Quality.SDTV);
            }

            var history = Enumerable.Range(1, 3).Select(i => new EpisodeHistory
            {
                EventType = EpisodeHistoryEventType.Grabbed,
                EpisodeId = i,
                DownloadId = "HASH",
                SourceTitle = title,
                Date = DateTime.UtcNow.AddDays(-2),
                Quality = new QualityModel(Quality.WEBDL1080p),
                Data = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { "releaseType", "MultiSeasonPack" } }
            }).ToList();

            _files.ForEach(f => f.Progress = 1);

            Mocker.SetConstant<IUpgradableSpecification>(Mocker.Resolve<UpgradableSpecification>());
            Mocker.GetMock<IConfigService>().SetupGet(c => c.ReuseMultiSeasonPacks).Returns(true);
            Mocker.GetMock<IHistoryService>().Setup(h => h.GetBySeries(1, EpisodeHistoryEventType.Grabbed)).Returns(() => history.Where(h => h.EventType == EpisodeHistoryEventType.Grabbed).ToList());
            Mocker.GetMock<IHistoryService>().Setup(h => h.FindByDownloadId("HASH")).Returns(history);
            Mocker.GetMock<IDownloadHistoryService>().Setup(h => h.GetLatestDownloadHistoryItem("HASH"))
                  .Returns(new DownloadHistory { EventType = DownloadHistoryEventType.DownloadImported, Protocol = DownloadProtocol.Torrent, DownloadClientId = 5, Release = new ReleaseInfo { Title = title } });
            Mocker.GetMock<IParsingService>().Setup(p => p.Map(It.IsAny<ParsedEpisodeInfo>(), It.IsAny<Series>())).Returns(() => new RemoteEpisode
            {
                Series = _remoteEpisode.Series,
                Episodes = _remoteEpisode.Episodes.ToList(),
                ParsedEpisodeInfo = _remoteEpisode.ParsedEpisodeInfo
            });
            Mocker.GetMock<IProvideDownloadClient>().Setup(c => c.Get(5)).Returns(_downloadClient.Object);
            Mocker.GetMock<ICustomFormatCalculationService>().Setup(c => c.ParseCustomFormat(It.IsAny<RemoteEpisode>(), It.IsAny<long>())).Returns(new List<CustomFormat>());
            _downloadClient.SetupGet(c => c.Definition).Returns(new DownloadClientDefinition { Id = 5, Name = "qbit" });
            _downloadClient.Setup(c => c.GetItems()).Returns(new List<DownloadClientItem>());

            // File 0 is episode 1, file 1 is episode 2, ...
            Mocker.GetMock<IPackFileSelector>()
                  .Setup(s => s.Select(It.IsAny<Series>(), It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<List<TorrentFileSelection>>()))
                  .Returns((Series s, IReadOnlyCollection<int> ids, List<TorrentFileSelection> files) =>
                  {
                      var result = new PackFileSelectionResult();

                      result.WantedFiles.UnionWith(files.Select(f => f.Index).Where(i => ids.Contains(i + 1)));
                      result.CoveredEpisodeIds.UnionWith(result.WantedFiles.Select(i => i + 1));
                      result.Matched = result.WantedFiles.Any();

                      return result;
                  });

            return history;
        }

        private void GivenFile(Episode episode, Quality quality)
        {
            episode.EpisodeFileId = episode.Id;
            episode.EpisodeFile = new LazyLoaded<EpisodeFile>(new EpisodeFile { Id = episode.Id, Quality = new QualityModel(quality) });
        }

        private List<int> TakenFromPack()
        {
            return Subject.DownloadFromExistingPacks(_remoteEpisode.Series, _remoteEpisode.Episodes).Select(e => e.Id).ToList();
        }

        [Test]
        public void should_take_better_copies_and_missing_episodes_from_a_finished_pack()
        {
            GivenFinishedPack(3, 6);
            GivenFile(_remoteEpisode.Episodes[4], Quality.WEBDL1080p);
            _files.Skip(3).ToList().ForEach(f => (f.Wanted, f.Progress) = (false, 0));

            TakenFromPack().Should().BeEquivalentTo(new[] { 1, 2, 3, 4, 6 });

            _downloadClient.Verify(c => c.SetTorrentFilesWanted("HASH", It.Is<IReadOnlyCollection<int>>(l => l.SequenceEqual(new[] { 3, 5 })), true), Times.Once());
            Mocker.GetMock<IEventAggregator>().Verify(e => e.PublishEvent(It.Is<EpisodeGrabbedEvent>(g => g.DownloadId == "HASH" && g.Episode.ExistingPackSince != null)), Times.Once());
        }

        [Test]
        public void should_not_take_an_episode_again_that_was_imported_from_the_pack()
        {
            var history = GivenFinishedPack(2);

            history.AddRange(new[] { 1, 2 }.Select(id => new EpisodeHistory { EventType = EpisodeHistoryEventType.DownloadFolderImported, EpisodeId = id, DownloadId = "HASH", Quality = new QualityModel(Quality.WEBDL1080p) }));

            TakenFromPack().Should().BeEquivalentTo(new[] { 3, 4, 5, 6 });
        }

        [Test]
        public void should_go_by_the_quality_the_files_of_the_pack_turned_out_to_have()
        {
            var history = GivenFinishedPack();
            GivenFile(_remoteEpisode.Episodes[4], Quality.HDTV720p);

            history.Add(new EpisodeHistory { EventType = EpisodeHistoryEventType.DownloadFolderImported, EpisodeId = 1, DownloadId = "HASH", Quality = new QualityModel(Quality.WEBDL480p) });

            TakenFromPack().Should().BeEquivalentTo(new[] { 2, 3, 4, 6 });
        }

        [Test]
        public void should_go_by_the_quality_in_the_names_of_the_files()
        {
            var history = GivenFinishedPack();
            GivenFile(_remoteEpisode.Episodes[1], Quality.HDTV720p);
            GivenFile(_remoteEpisode.Episodes[4], Quality.HDTV720p);

            // Episodes 1-3 are 480p in a pack named 1080p, and an imported 480p file says nothing about the 1080p ones
            _files.ForEach(f => f.RelativePath = $"Series.S0{(f.Index < 3 ? 1 : 2)}E0{f.Index + 1}.{(f.Index < 3 ? "480p" : "1080p")}.WEB-DL.mkv");
            history.Add(new EpisodeHistory { EventType = EpisodeHistoryEventType.DownloadFolderImported, EpisodeId = 1, DownloadId = "HASH", Quality = new QualityModel(Quality.WEBDL480p) });

            TakenFromPack().Should().BeEquivalentTo(new[] { 3, 4, 5, 6 });
        }

        [Test]
        public void should_try_a_file_that_was_never_imported_only_once()
        {
            var history = GivenFinishedPack();

            history[0].Data[ExistingPackGrabs.SinceKey] = DateTime.UtcNow.AddDays(-2).ToString("o");

            TakenFromPack().Should().BeEquivalentTo(new[] { 2, 3, 4, 5, 6 });
        }

        [Test]
        public void should_not_turn_on_files_again_that_the_pack_was_grabbed_for_and_someone_turned_off()
        {
            GivenFinishedPack(1);
            _files[0].Wanted = false;
            _files[1].Progress = 0.5;

            TakenFromPack().Should().BeEquivalentTo(new[] { 3, 4, 5, 6 });
        }

        [TestCase(TrackedDownloadState.Downloading)]
        [TestCase(TrackedDownloadState.ImportPending)]
        [TestCase(TrackedDownloadState.ImportBlocked)]
        public void should_leave_grabbed_episodes_to_the_import_while_the_pack_is_in_the_queue(TrackedDownloadState state)
        {
            GivenFinishedPack(1);
            Mocker.GetMock<ITrackedDownloadService>().Setup(t => t.Find("HASH")).Returns(new TrackedDownload { State = state });

            TakenFromPack().Should().BeEquivalentTo(new[] { 4, 5, 6 });

            Mocker.GetMock<IEventAggregator>().Verify(e => e.PublishEvent(It.Is<EpisodeGrabbedEvent>(g => g.Episode.ExistingPackSince == null)), Times.Once());
        }

        [Test]
        public void should_leave_grabbed_episodes_alone_when_the_pack_is_not_tracked_yet_after_a_restart()
        {
            GivenFinishedPack(1);
            _downloadClient.Setup(c => c.GetItems()).Returns(new List<DownloadClientItem> { new DownloadClientItem { DownloadId = "hash" } });

            TakenFromPack().Should().BeEquivalentTo(new[] { 4, 5, 6 });
        }

        [Test]
        public void should_only_take_missing_episodes_when_upgrades_are_not_allowed()
        {
            GivenFinishedPack(6);
            _remoteEpisode.Series.QualityProfile.Value.UpgradeAllowed = false;

            TakenFromPack().Should().BeEquivalentTo(new[] { 6 });
        }

        [Test]
        public void should_search_when_the_pack_is_not_in_the_download_client_anymore()
        {
            GivenFinishedPack(6);
            _downloadClient.Setup(c => c.GetTorrentFileSelection("HASH")).Throws(new Exception("gone"));

            TakenFromPack().Should().BeEmpty();
        }

        [Test]
        public void should_only_expect_what_was_taken_last_from_a_finished_pack()
        {
            var since = DateTime.UtcNow;
            var old = new EpisodeHistory { EventType = EpisodeHistoryEventType.Grabbed, EpisodeId = 1, Date = since.AddDays(-1) };
            var imported = new EpisodeHistory { EventType = EpisodeHistoryEventType.DownloadFolderImported, EpisodeId = 1, Date = since.AddHours(-1) };
            var taken = new EpisodeHistory { EventType = EpisodeHistoryEventType.Grabbed, EpisodeId = 2, Date = since.AddMilliseconds(5) };

            ExistingPackGrabs.WithoutEarlierGrabs(new[] { old, imported }).Should().HaveCount(2);

            taken.Data[ExistingPackGrabs.SinceKey] = since.ToString("o");

            ExistingPackGrabs.WithoutEarlierGrabs(new[] { old, imported, taken }).Should().Equal(imported, taken);
        }

        [Test]
        public void should_only_turn_on_files_of_a_pack_that_is_already_downloading_other_episodes()
        {
            Subject.NarrowToWantedEpisodes(_remoteEpisode, null);
            GivenSelection(true, 3, 4, 5);

            _files.ForEach(f => f.Wanted = f.Index < 2);
            _downloadClient.Setup(c => c.IsTorrentFileSelectionApplied("HASH")).Returns(true);

            Subject.ApplyFileSelection(_downloadClient.Object, "HASH", _remoteEpisode).Should().BeTrue();

            _downloadClient.Verify(c => c.SetTorrentFilesWanted("HASH", It.Is<IReadOnlyCollection<int>>(l => l.SequenceEqual(new[] { 3, 4, 5 })), true), Times.Once());
            _downloadClient.Verify(c => c.SetTorrentFilesWanted("HASH", It.IsAny<IReadOnlyCollection<int>>(), false), Times.Never());
            _downloadClient.Verify(c => c.ContinueTorrent("HASH"), Times.Once());
        }

        [Test]
        public void should_not_expect_episodes_of_skipped_files_from_a_finished_pack()
        {
            var trackedDownload = GivenTrackedPack(4, 5);
            trackedDownload.State = TrackedDownloadState.ImportPending;

            Subject.Handle(new TrackedDownloadRefreshedEvent(new List<TrackedDownload> { trackedDownload }));

            trackedDownload.RemoteEpisode.Episodes.Select(e => e.Id).Should().BeEquivalentTo(new[] { 4, 5 });
        }

        [TestCase(false, 6)]
        [TestCase(true, 5)]
        public void should_only_leave_out_turned_off_episodes_of_a_pack_that_was_downloaded_whole(bool turnedOff, int expected)
        {
            // Episode 6 isn't in the pack, episode 1 can be turned off
            _files.RemoveAt(5);
            _files[0].Wanted = !turnedOff;

            Mocker.GetMock<IPackFileSelector>()
                  .Setup(s => s.Select(It.IsAny<Series>(), It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<List<TorrentFileSelection>>()))
                  .Returns<Series, IReadOnlyCollection<int>, List<TorrentFileSelection>>((_, _, files) =>
                  {
                      var result = new PackFileSelectionResult { Matched = true };
                      result.CoveredEpisodeIds.UnionWith(files.Select(f => f.Index + 1));

                      return result;
                  });

            Mocker.GetMock<IProvideDownloadClient>().Setup(c => c.Get(5)).Returns(_downloadClient.Object);

            var trackedDownload = new TrackedDownload
            {
                DownloadClient = 5,
                State = TrackedDownloadState.ImportPending,
                DownloadItem = new DownloadClientItem { DownloadId = "HASH", Title = _remoteEpisode.Release.Title, Status = DownloadItemStatus.Completed },
                RemoteEpisode = _remoteEpisode
            };

            Subject.Handle(new TrackedDownloadRefreshedEvent(new List<TrackedDownload> { trackedDownload }));

            _remoteEpisode.Episodes.Should().HaveCount(expected);
            _remoteEpisode.Episodes.Should().Contain(e => e.Id == 6);
            _remoteEpisode.IsPartialPack.Should().BeFalse();
        }

        [Test]
        public void should_search_for_missing_episodes_only_once_across_refreshes()
        {
            var trackedDownload = GivenTrackedPack(4, 5);
            var grabbed = trackedDownload.RemoteEpisode.Episodes.ToList();

            Subject.Handle(new TrackedDownloadRefreshedEvent(new List<TrackedDownload> { trackedDownload }));

            // A refresh tracks the download again from its history
            trackedDownload.RemoteEpisode.Episodes = grabbed;
            Subject.Handle(new TrackedDownloadRefreshedEvent(new List<TrackedDownload> { trackedDownload }));
            Subject.Handle(new TrackedDownloadRefreshedEvent(new List<TrackedDownload> { trackedDownload }));

            Mocker.GetMock<IManageCommandQueue>()
                  .Verify(c => c.Push(It.IsAny<MissingEpisodeSearchCommand>(), It.IsAny<CommandPriority>(), It.IsAny<CommandTrigger>()), Times.Once());
        }

        [Test]
        public void should_follow_files_chosen_in_the_download_client()
        {
            // Season 1 episode 1 was turned on in the download client as well
            var trackedDownload = GivenTrackedPack(1, 4, 5, 6);

            Subject.Handle(new TrackedDownloadRefreshedEvent(new List<TrackedDownload> { trackedDownload }));

            trackedDownload.RemoteEpisode.Episodes.Select(e => e.Id).Should().BeEquivalentTo(new[] { 1, 4, 5, 6 });
        }

        [Test]
        public void should_only_expect_what_was_taken_from_a_finished_pack_whose_files_are_all_on()
        {
            var trackedDownload = GivenTrackedPack(1, 2, 3, 4, 5, 6);
            var expected = trackedDownload.RemoteEpisode.Episodes.Select(e => e.Id).ToList();

            trackedDownload.RemoteEpisode.ExistingPackSince = DateTime.UtcNow;

            Subject.Handle(new TrackedDownloadRefreshedEvent(new List<TrackedDownload> { trackedDownload }));

            expected.Count.Should().BeLessThan(6);
            trackedDownload.RemoteEpisode.Episodes.Select(e => e.Id).Should().BeEquivalentTo(expected);
        }

        [Test]
        public void should_start_the_torrent_once_its_files_are_chosen()
        {
            Subject.NarrowToWantedEpisodes(_remoteEpisode, null);
            GivenSelection(true, 3, 4, 5);

            Subject.ApplyFileSelection(_downloadClient.Object, "HASH", _remoteEpisode);

            _downloadClient.Verify(c => c.StartAfterFileSelection("HASH"), Times.Once());
        }

        private TrackedDownload GivenPackWaitingForFileChoice(bool onlyOtherEpisodes)
        {
            var trackedDownload = GivenTrackedPack();

            Mocker.GetMock<IPackFileSelector>()
                  .Setup(s => s.Select(It.IsAny<Series>(), It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<List<TorrentFileSelection>>()))
                  .Returns(new PackFileSelectionResult { Matched = false, OnlyOtherEpisodes = onlyOtherEpisodes });

            _downloadClient.Setup(c => c.IsHeldWithoutWantedFiles("HASH")).Returns(true);
            trackedDownload.DownloadItem.Status = DownloadItemStatus.Paused;

            return trackedDownload;
        }

        [Test]
        public void should_remove_a_pack_without_any_wanted_episode_and_search_again()
        {
            var trackedDownload = GivenPackWaitingForFileChoice(true);
            var packEpisodes = _remoteEpisode.PackEpisodes;

            // The torrent's name in the download client isn't the title it was grabbed as
            trackedDownload.DownloadItem.Title = "Series.S01-S02.Other.Name";
            _remoteEpisode.Release.Title = "Series.S01-S02.Other.Name";

            Mocker.GetMock<IHistoryService>()
                  .Setup(h => h.FindByDownloadId("HASH"))
                  .Returns(new List<EpisodeHistory> { new EpisodeHistory { EventType = EpisodeHistoryEventType.Grabbed, SourceTitle = "Series.Complete.Series.1080p.WEB-DL-Group" } });

            Subject.Handle(new TrackedDownloadRefreshedEvent(new List<TrackedDownload> { trackedDownload }));

            _downloadClient.Verify(c => c.RemoveItem(trackedDownload.DownloadItem, true), Times.Once());
            trackedDownload.State.Should().Be(TrackedDownloadState.Ignored);
            Mocker.GetMock<IEventAggregator>().Verify(e => e.PublishEvent(It.Is<DownloadIgnoredEvent>(d => d.DownloadId == "HASH")), Times.Once());
            Mocker.GetMock<IPackMissingEpisodesRepository>().Verify(r => r.Insert(It.Is<PackMissingEpisodes>(m => m.EpisodeIds.Count == 3)), Times.AtLeastOnce());

            Subject.Handle(new TrackedDownloadRefreshedEvent(new List<TrackedDownload>()));

            Mocker.GetMock<IManageCommandQueue>()
                  .Verify(c => c.Push(It.Is<MissingEpisodeSearchCommand>(m => m.SeriesId == 1), It.IsAny<CommandPriority>(), It.IsAny<CommandTrigger>()), Times.Once());

            // Not wanted again for those episodes, but still for the episodes it has
            var again = new RemoteEpisode
            {
                Series = _remoteEpisode.Series,
                Episodes = packEpisodes,
                ParsedEpisodeInfo = _remoteEpisode.ParsedEpisodeInfo,
                Release = new ReleaseInfo { Title = "Series.Complete.Series.1080p.WEB-DL-Group", DownloadProtocol = DownloadProtocol.Torrent }
            };

            Subject.NarrowToWantedEpisodes(again, null);
            again.Episodes.Should().BeEmpty();

            packEpisodes.Where(e => e.SeasonNumber == 1).ToList().ForEach(e => e.Monitored = true);
            again.Episodes = packEpisodes;
            again.PackEpisodes = null;

            Subject.NarrowToWantedEpisodes(again, null);
            again.Episodes.Select(e => e.Id).Should().BeEquivalentTo(new[] { 1, 2, 3 });
        }

        [Test]
        public void should_start_a_held_pack_whose_files_could_be_wanted_episodes()
        {
            var trackedDownload = GivenPackWaitingForFileChoice(false);

            Subject.Handle(new TrackedDownloadRefreshedEvent(new List<TrackedDownload> { trackedDownload }));

            _downloadClient.Verify(c => c.RemoveItem(It.IsAny<DownloadClientItem>(), It.IsAny<bool>()), Times.Never());
            _downloadClient.Verify(c => c.StartAfterFileSelection("HASH"), Times.Once());
            trackedDownload.State.Should().Be(TrackedDownloadState.Downloading);
        }

        [Test]
        public void should_keep_seeding_a_pack_that_downloaded_anything_and_search_again()
        {
            var trackedDownload = GivenPackWaitingForFileChoice(true);
            _files[0].Progress = 0.5;

            Subject.Handle(new TrackedDownloadRefreshedEvent(new List<TrackedDownload> { trackedDownload }));

            _downloadClient.Verify(c => c.RemoveItem(It.IsAny<DownloadClientItem>(), It.IsAny<bool>()), Times.Never());
            _downloadClient.Verify(c => c.SeedWhatWasDownloaded("HASH"), Times.Once());
            trackedDownload.State.Should().Be(TrackedDownloadState.Ignored);

            Subject.Handle(new TrackedDownloadRefreshedEvent(new List<TrackedDownload>()));

            Mocker.GetMock<IManageCommandQueue>()
                  .Verify(c => c.Push(It.Is<MissingEpisodeSearchCommand>(m => m.SeriesId == 1), It.IsAny<CommandPriority>(), It.IsAny<CommandTrigger>()), Times.Once());
        }

        [Test]
        public void should_leave_a_pack_downloading_other_episodes_as_it_is_when_it_lacks_the_wanted_ones()
        {
            Subject.NarrowToWantedEpisodes(_remoteEpisode, null);
            GivenSelection(false);
            _downloadClient.Setup(c => c.IsTorrentFileSelectionApplied("HASH")).Returns(true);

            Subject.ApplyFileSelection(_downloadClient.Object, "HASH", _remoteEpisode).Should().BeTrue();

            _downloadClient.Verify(c => c.HoldTorrentWithoutWantedFiles(It.IsAny<string>()), Times.Never());
            _downloadClient.Verify(c => c.SetTorrentFilesWanted(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<bool>()), Times.Never());
        }

        private TrackedDownload GivenDuplicateDownload(bool upgrade)
        {
            _remoteEpisode.ParsedEpisodeInfo.Quality = new QualityModel(Quality.HDTV720p);

            _remoteEpisode.Episodes = _remoteEpisode.Episodes.Where(e => e.Id is >= 2 and <= 4).ToList();
            _remoteEpisode.PackEpisodes = _remoteEpisode.Episodes;
            _files.ForEach(f => f.Wanted = f.Index is >= 1 and <= 3);

            var selection = new PackFileSelectionResult { Matched = true };
            selection.WantedFiles.UnionWith(new[] { 2, 3 });
            selection.OtherEpisodeFiles.Add(1);

            Mocker.GetMock<IPackFileSelector>()
                  .Setup(s => s.Select(It.IsAny<Series>(), It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<List<TorrentFileSelection>>()))
                  .Returns(selection);

            Mocker.GetMock<IProvideDownloadClient>().Setup(c => c.Get(5)).Returns(_downloadClient.Object);
            _downloadClient.Setup(c => c.IsTorrentFileSelectionApplied("HASH")).Returns(true);

            var trackedDownload = new TrackedDownload
            {
                DownloadClient = 5,
                Protocol = DownloadProtocol.Torrent,
                Added = System.DateTime.UtcNow.AddDays(-1),
                State = TrackedDownloadState.Downloading,
                DownloadItem = new DownloadClientItem { DownloadId = "HASH", Title = _remoteEpisode.Release.Title, Status = DownloadItemStatus.Downloading },
                RemoteEpisode = _remoteEpisode
            };

            Mocker.GetMock<IUpgradableSpecification>()
                  .Setup(u => u.CutoffNotMet(It.IsAny<QualityProfile>(), It.IsAny<QualityModel>(), It.IsAny<List<NzbDrone.Core.CustomFormats.CustomFormat>>(), It.IsAny<QualityModel>()))
                  .Returns(upgrade);

            Mocker.GetMock<IUpgradableSpecification>()
                  .Setup(u => u.IsUpgradable(It.IsAny<QualityProfile>(), It.IsAny<QualityModel>(), It.IsAny<List<NzbDrone.Core.CustomFormats.CustomFormat>>(), It.IsAny<QualityModel>(), It.IsAny<List<NzbDrone.Core.CustomFormats.CustomFormat>>()))
                  .Returns(upgrade ? UpgradeableRejectReason.None : UpgradeableRejectReason.QualityCutoff);

            Mocker.GetMock<ITrackedDownloadService>().Setup(t => t.GetTrackedDownloads()).Returns(new List<TrackedDownload> { trackedDownload });

            return trackedDownload;
        }

        private void WhenEpisodeIsImportedAndRefreshed(int episodeId, int hoursAfterGrab = 1)
        {
            var trackedDownload = Mocker.GetMock<ITrackedDownloadService>().Object.GetTrackedDownloads().Single();
            var episode = _remoteEpisode.Episodes.Single(e => e.Id == episodeId);

            episode.EpisodeFileId = 10 + episodeId;
            episode.EpisodeFile = new LazyLoaded<EpisodeFile>(new EpisodeFile { Quality = new QualityModel(Quality.Bluray1080p), DateAdded = trackedDownload.Added.Value.AddHours(hoursAfterGrab) });

            WhenRefreshed(trackedDownload);
        }

        private void WhenRefreshed(TrackedDownload trackedDownload)
        {
            Subject.Handle(new TrackedDownloadRefreshedEvent(new List<TrackedDownload> { trackedDownload }));
        }

        [Test]
        public void should_not_touch_a_release_grabbed_over_a_file_that_was_already_there()
        {
            GivenDuplicateDownload(false);

            WhenEpisodeIsImportedAndRefreshed(2, -1);

            _downloadClient.Verify(c => c.SetTorrentFilesWanted(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<int>>(), false), Times.Never());
        }

        [Test]
        public void should_try_again_when_the_download_client_was_offline()
        {
            var trackedDownload = GivenDuplicateDownload(false);
            GivenSingleEpisodeRelease();
            var files = _files;
            _downloadClient.SetupSequence(c => c.GetTorrentFileSelection("HASH")).Throws(new DownloadClientException("offline")).Returns(files);

            WhenEpisodeIsImportedAndRefreshed(2);
            WhenRefreshed(trackedDownload);

            _downloadClient.Verify(c => c.SetTorrentFilesWanted("HASH", It.Is<IReadOnlyCollection<int>>(l => l.SequenceEqual(new[] { 0 })), false), Times.Once());
            ExceptionVerification.ExpectedWarns(1);
        }

        [TestCase(TrackedDownloadState.ImportPending)]
        [TestCase(TrackedDownloadState.ImportBlocked)]
        public void should_not_import_a_release_whose_files_were_all_turned_off_before_a_restart(TrackedDownloadState state)
        {
            var trackedDownload = GivenDuplicateDownload(false);
            GivenSingleEpisodeRelease();
            _files[0].Wanted = false;
            trackedDownload.State = state;

            WhenEpisodeIsImportedAndRefreshed(2);

            trackedDownload.State.Should().Be(TrackedDownloadState.Ignored);
            Mocker.GetMock<IEventAggregator>().Verify(e => e.PublishEvent(It.Is<DownloadIgnoredEvent>(d => d.DownloadId == "HASH" && d.EpisodeIds.SequenceEqual(new[] { 2 }))), Times.Once());
            VerifyNeverStopped();
        }

        [Test]
        public void should_leave_a_finished_release_to_the_import()
        {
            var trackedDownload = GivenDuplicateDownload(false);
            GivenSingleEpisodeRelease();
            _files[0].Progress = 1;
            trackedDownload.State = TrackedDownloadState.ImportPending;

            WhenEpisodeIsImportedAndRefreshed(2);

            trackedDownload.State.Should().Be(TrackedDownloadState.ImportPending);
            _downloadClient.Verify(c => c.SetTorrentFilesWanted(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<int>>(), false), Times.Never());
        }

        [Test]
        public void should_leave_files_on_that_someone_turned_on_again()
        {
            var trackedDownload = GivenDuplicateDownload(false);

            WhenEpisodeIsImportedAndRefreshed(2);
            _remoteEpisode.Episodes = _remoteEpisode.PackEpisodes;
            WhenRefreshed(trackedDownload);

            _downloadClient.Verify(c => c.SetTorrentFilesWanted("HASH", It.IsAny<IReadOnlyCollection<int>>(), false), Times.Once());
        }

        [Test]
        public void should_stop_a_file_downloading_for_an_episode_imported_by_another_download()
        {
            var trackedDownload = GivenDuplicateDownload(false);

            WhenEpisodeIsImportedAndRefreshed(2);

            // The selection of the remaining episodes decides which files stay on, file 1 (episode 2) is turned off
            _downloadClient.Verify(c => c.SetTorrentFilesWanted("HASH", It.Is<IReadOnlyCollection<int>>(i => i.Count == 1 && i.Contains(1)), false), Times.Once());
            trackedDownload.RemoteEpisode.Episodes.Select(e => e.Id).Should().BeEquivalentTo(new[] { 3, 4 });
        }

        [Test]
        public void should_keep_downloading_an_episode_that_would_upgrade_the_imported_file()
        {
            GivenDuplicateDownload(true);

            WhenEpisodeIsImportedAndRefreshed(2);

            _downloadClient.Verify(c => c.SetTorrentFilesWanted(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<int>>(), false), Times.Never());
        }

        [Test]
        public void should_stop_the_files_when_every_episode_was_imported_elsewhere()
        {
            var trackedDownload = GivenDuplicateDownload(false);
            _remoteEpisode.Episodes = _remoteEpisode.Episodes.Where(e => e.Id == 2).ToList();

            WhenEpisodeIsImportedAndRefreshed(2);

            _downloadClient.Verify(c => c.SetTorrentFilesWanted("HASH", It.Is<IReadOnlyCollection<int>>(i => i.Contains(1)), false), Times.Once());
            trackedDownload.State.Should().Be(TrackedDownloadState.Ignored);
        }

        [Test]
        public void should_let_started_files_finish_when_stopping_them_is_turned_off()
        {
            Mocker.GetMock<IConfigService>().SetupGet(c => c.StopStartedDuplicateFiles).Returns(false);
            var trackedDownload = GivenDuplicateDownload(false);
            _remoteEpisode.Episodes = _remoteEpisode.Episodes.Where(e => e.Id == 2).ToList();
            _files[1].Progress = 0.4;

            WhenEpisodeIsImportedAndRefreshed(2);

            _downloadClient.Verify(c => c.SeedWhatWasDownloaded("HASH"), Times.Once());
            trackedDownload.State.Should().Be(TrackedDownloadState.Ignored);
        }

        private void GivenSingleEpisodeRelease()
        {
            _remoteEpisode.Episodes = _remoteEpisode.Episodes.Where(e => e.Id == 2).ToList();
            _remoteEpisode.PackEpisodes = null;
            _remoteEpisode.ParsedEpisodeInfo.FullSeason = false;
            _files = new List<TorrentFileSelection> { new() { Index = 0, RelativePath = "Series.S01E02.mkv", Wanted = true, Progress = 0.4 } };
        }

        private void VerifyNeverStopped()
        {
            _downloadClient.Verify(c => c.HoldTorrentWithoutWantedFiles(It.IsAny<string>()), Times.Never());
            _downloadClient.Verify(c => c.RemoveItem(It.IsAny<DownloadClientItem>(), It.IsAny<bool>()), Times.Never());
        }

        [Test]
        public void should_only_turn_off_the_file_of_a_single_episode_release()
        {
            GivenDuplicateDownload(false);
            GivenSingleEpisodeRelease();

            WhenEpisodeIsImportedAndRefreshed(2);

            _downloadClient.Verify(c => c.SetTorrentFilesWanted("HASH", It.Is<IReadOnlyCollection<int>>(l => l.SequenceEqual(new[] { 0 })), false), Times.Once());
            VerifyNeverStopped();
        }

        [Test]
        public void should_keep_a_single_episode_release_that_would_upgrade_the_imported_file()
        {
            GivenDuplicateDownload(true);
            GivenSingleEpisodeRelease();

            WhenEpisodeIsImportedAndRefreshed(2);

            _downloadClient.Verify(c => c.SetTorrentFilesWanted(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<int>>(), false), Times.Never());
            VerifyNeverStopped();
        }

        [Test]
        public void should_turn_off_the_file_of_a_magnet_link_once_its_file_list_is_there()
        {
            var trackedDownload = GivenDuplicateDownload(false);
            GivenSingleEpisodeRelease();
            var files = _files;
            _files = new List<TorrentFileSelection>();

            WhenEpisodeIsImportedAndRefreshed(2);
            _downloadClient.Verify(c => c.SetTorrentFilesWanted(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<int>>(), false), Times.Never());

            _files = files;
            Subject.Handle(new TrackedDownloadRefreshedEvent(new List<TrackedDownload> { trackedDownload }));

            _downloadClient.Verify(c => c.SetTorrentFilesWanted("HASH", It.Is<IReadOnlyCollection<int>>(l => l.SequenceEqual(new[] { 0 })), false), Times.Once());
            VerifyNeverStopped();
        }

        [Test]
        public void should_leave_a_video_on_that_could_not_be_matched_when_another_episode_is_imported()
        {
            GivenDuplicateDownload(false);
            _files[5].Wanted = true;

            WhenEpisodeIsImportedAndRefreshed(2);

            _downloadClient.Verify(c => c.SetTorrentFilesWanted("HASH", It.Is<IReadOnlyCollection<int>>(l => l.SequenceEqual(new[] { 1 })), false), Times.Once());
            VerifyNeverStopped();
        }

        [Test]
        public void should_keep_a_pack_downloaded_whole_running_when_one_of_its_episodes_was_imported_elsewhere()
        {
            GivenDuplicateDownload(false);
            _remoteEpisode.PackEpisodes = null;

            WhenEpisodeIsImportedAndRefreshed(2);

            _remoteEpisode.IsPartialPack.Should().BeFalse();
            _remoteEpisode.Episodes.Should().HaveCount(3);
            _downloadClient.Verify(c => c.SetTorrentFilesWanted("HASH", It.Is<IReadOnlyCollection<int>>(l => l.SequenceEqual(new[] { 1 })), false), Times.Once());
            VerifyNeverStopped();
        }

        [Test]
        public void should_start_a_pack_still_waiting_for_its_selection_when_every_episode_was_imported_elsewhere()
        {
            GivenDuplicateDownload(false);
            _downloadClient.Setup(c => c.IsTorrentFileSelectionApplied("HASH")).Returns(false);
            _remoteEpisode.Episodes = _remoteEpisode.Episodes.Where(e => e.Id == 2).ToList();

            WhenEpisodeIsImportedAndRefreshed(2);

            _downloadClient.Verify(c => c.StartAfterFileSelection("HASH"), Times.Once());
            VerifyNeverStopped();
        }

        private TrackedDownload GivenWholePackStopped(bool waiting)
        {
            var trackedDownload = GivenDuplicateDownload(false);
            _remoteEpisode.PackEpisodes = null;
            trackedDownload.DownloadItem.Status = DownloadItemStatus.Paused;
            _downloadClient.Setup(c => c.IsWaitingForFileSelection("HASH")).Returns(waiting);

            return trackedDownload;
        }

        [Test]
        public void should_start_a_torrent_left_waiting_that_is_not_a_partial_pack()
        {
            var trackedDownload = GivenWholePackStopped(true);

            Subject.Handle(new TrackedDownloadRefreshedEvent(new List<TrackedDownload> { trackedDownload }));

            _downloadClient.Verify(c => c.StartAfterFileSelection("HASH"), Times.Once());
        }

        [Test]
        public void should_not_start_a_torrent_someone_stopped()
        {
            var trackedDownload = GivenWholePackStopped(false);

            Subject.Handle(new TrackedDownloadRefreshedEvent(new List<TrackedDownload> { trackedDownload }));

            _downloadClient.Verify(c => c.StartAfterFileSelection(It.IsAny<string>()), Times.Never());
        }

        [Test]
        public void should_not_start_a_torrent_that_is_still_being_grabbed()
        {
            var trackedDownload = GivenWholePackStopped(true);
            trackedDownload.Added = null;

            Subject.Handle(new TrackedDownloadRefreshedEvent(new List<TrackedDownload> { trackedDownload }));

            _downloadClient.Verify(c => c.StartAfterFileSelection(It.IsAny<string>()), Times.Never());
        }
    }
}
