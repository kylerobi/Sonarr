using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Disk;
using NzbDrone.Core.DataAugmentation.Scene;
using NzbDrone.Core.Datastore;
using NzbDrone.Core.Download;
using NzbDrone.Core.Download.PartialPacks;
using NzbDrone.Core.Download.TrackedDownloads;
using NzbDrone.Core.History;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.MediaFiles.EpisodeImport;
using NzbDrone.Core.MediaFiles.EpisodeImport.Aggregation;
using NzbDrone.Core.MediaFiles.EpisodeImport.Aggregation.Aggregators;
using NzbDrone.Core.MediaFiles.EpisodeImport.Specifications;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Profiles.Qualities;
using NzbDrone.Core.Qualities;
using NzbDrone.Core.Test.Framework;
using NzbDrone.Core.Tv;
using NzbDrone.Test.Common;

namespace NzbDrone.Core.Test.MediaFiles.EpisodeImport
{
    [TestFixture]
    public class MultiSeasonImportFixture : CoreTest<CompletedDownloadService>
    {
        private const string Title = "Friends.S01-S03.1080p.BluRay.x264-GRP";

        private Series _series;
        private List<Episode> _episodes;
        private string _root;
        private List<string> _files;
        private TrackedDownload _trackedDownload;

        [SetUp]
        public void Setup()
        {
            _series = new Series
            {
                Id = 1,
                Title = "Friends",
                CleanTitle = "friends",
                SeriesType = SeriesTypes.Standard,
                SeasonType = SeasonType.Official,
                QualityProfile = new QualityProfile { Items = Qualities.QualityFixture.GetDefaultQualities() },
                Path = @"C:\TV\Friends".AsOsAgnostic()
            };

            _episodes = Enumerable.Range(1, 3)
                .SelectMany(s => Enumerable.Range(1, 2).Select(e => new Episode { Id = (s * 10) + e, SeriesId = 1, SeasonNumber = s, EpisodeNumber = e }))
                .ToList();

            _root = Path.Combine(@"C:\Downloads".AsOsAgnostic(), Title);

            _files = _episodes.Select(e => Path.Combine(_root, $"Season {e.SeasonNumber}", $"Friends.S{e.SeasonNumber:00}E{e.EpisodeNumber:00}.1080p.BluRay.x264-GRP.mkv")).ToList();

            _trackedDownload = new TrackedDownload
            {
                State = TrackedDownloadState.ImportPending,
                DownloadItem = new DownloadClientItem
                {
                    Title = Title,
                    DownloadId = "abc",
                    Status = DownloadItemStatus.Completed,
                    OutputPath = new OsPath(_root),
                    DownloadClientInfo = new DownloadClientItemClientInfo()
                },
                RemoteEpisode = new RemoteEpisode
                {
                    Series = _series,
                    Episodes = _episodes,
                    ParsedEpisodeInfo = Parser.Parser.ParseTitle(Title)
                }
            };

            Mocker.GetMock<IEpisodeService>()
                  .Setup(s => s.FindEpisode(1, It.IsAny<int>(), It.IsAny<int>()))
                  .Returns<int, int, int>((_, s, e) => _episodes.SingleOrDefault(x => x.SeasonNumber == s && x.EpisodeNumber == e));

            Mocker.GetMock<IEpisodeService>()
                  .Setup(s => s.GetEpisodesBySeason(1, It.IsAny<int>()))
                  .Returns<int, int>((_, s) => _episodes.Where(x => x.SeasonNumber == s).ToList());

            Mocker.GetMock<IEpisodeService>()
                  .Setup(s => s.GetEpisodeBySeries(1))
                  .Returns(() => _episodes);

            Mocker.GetMock<ISceneMappingService>()
                  .Setup(s => s.FindSceneMappings(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<IEnumerable<int>>()))
                  .Returns(new Dictionary<int, SceneMapping>());

            Mocker.GetMock<ISeriesService>()
                  .Setup(s => s.FindAllByTitle(It.IsAny<string>()))
                  .Returns(new List<Series> { _series });

            Mocker.GetMock<IHistoryService>()
                  .Setup(s => s.FindByDownloadId(It.IsAny<string>()))
                  .Returns(new List<EpisodeHistory>());

            Mocker.GetMock<IHistoryService>()
                  .Setup(s => s.FindByEpisodeId(It.IsAny<int>()))
                  .Returns(new List<EpisodeHistory>());

            Mocker.GetMock<IMediaFileService>()
                  .Setup(s => s.FilterExistingFiles(It.IsAny<List<string>>(), It.IsAny<Series>()))
                  .Returns<List<string>, Series>((f, _) => f);

            Mocker.GetMock<IMediaFileService>()
                  .Setup(s => s.Add(It.IsAny<EpisodeFile>()))
                  .Returns<EpisodeFile>(f => f);

            Mocker.GetMock<IUpgradeMediaFiles>()
                  .Setup(s => s.UpgradeEpisodeFile(It.IsAny<EpisodeFile>(), It.IsAny<LocalEpisode>(), It.IsAny<bool>()))
                  .Returns(new EpisodeFileMoveResult());

            Mocker.GetMock<IDetectSample>()
                  .Setup(s => s.IsSample(It.IsAny<Series>(), It.IsAny<string>(), It.IsAny<bool>()))
                  .Returns(DetectSampleResult.NotSample);

            Mocker.GetMock<IDiskProvider>()
                  .Setup(s => s.FolderExists(_root))
                  .Returns(true);

            Mocker.GetMock<IDiskProvider>()
                  .Setup(s => s.GetFileSize(It.IsAny<string>()))
                  .Returns(1000000000);

            Mocker.GetMock<IDiskScanService>()
                  .Setup(s => s.GetVideoFiles(_root, true))
                  .Returns(() => _files.ToArray());

            Mocker.GetMock<IDiskScanService>()
                  .Setup(s => s.FilterPaths(It.IsAny<string>(), It.IsAny<IEnumerable<string>>(), It.IsAny<bool>()))
                  .Returns<string, IEnumerable<string>, bool>((_, f, _) => f.ToList());

            Mocker.GetMock<IProvideImportItemService>()
                  .Setup(s => s.ProvideImportItem(It.IsAny<DownloadClientItem>(), It.IsAny<DownloadClientItem>()))
                  .Returns<DownloadClientItem, DownloadClientItem>((i, _) => i);

            Mocker.SetConstant<IParsingService>(Mocker.Resolve<ParsingService>());

            Mocker.SetConstant<IEnumerable<IAggregateLocalEpisode>>(new IAggregateLocalEpisode[]
            {
                Mocker.Resolve<AggregateReleaseInfo>(),
                Mocker.Resolve<AggregateQuality>(),
                Mocker.Resolve<AggregateEpisodes>()
            });

            Mocker.SetConstant<IAggregationService>(Mocker.Resolve<AggregationService>());

            Mocker.SetConstant(new Lazy<IProvideDownloadClient>(() => Mocker.GetMock<IProvideDownloadClient>().Object));
            Mocker.SetConstant<IPackFileSelector>(Mocker.Resolve<PackFileSelector>());
            Mocker.SetConstant<IPackNumberingService>(Mocker.Resolve<PackNumberingService>());

            Mocker.SetConstant<IEnumerable<IImportDecisionEngineSpecification>>(new IImportDecisionEngineSpecification[]
            {
                Mocker.Resolve<FullSeasonSpecification>(),
                Mocker.Resolve<MultiSeasonPackSpecification>(),
                Mocker.Resolve<MatchesFolderSpecification>(),
                Mocker.Resolve<MatchesGrabSpecification>(),
                Mocker.Resolve<AlreadyImportedSpecification>(),
                Mocker.Resolve<UpgradeSpecification>()
            });

            Mocker.SetConstant<IMakeImportDecision>(Mocker.Resolve<ImportDecisionMaker>());
            Mocker.SetConstant<IImportApprovedEpisodes>(Mocker.Resolve<ImportApprovedEpisodes>());
            Mocker.SetConstant<IDownloadedEpisodesImportService>(Mocker.Resolve<DownloadedEpisodesImportService>());
        }

        [Test]
        public void should_import_every_season_of_a_completed_multi_season_download()
        {
            Subject.Import(_trackedDownload);

            Mocker.GetMock<IUpgradeMediaFiles>()
                  .Verify(s => s.UpgradeEpisodeFile(It.IsAny<EpisodeFile>(), It.IsAny<LocalEpisode>(), It.IsAny<bool>()), Times.Exactly(6));

            _trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
        }

        [Test]
        public void should_not_import_file_without_season_from_multi_season_download()
        {
            var badFile = Path.Combine(_root, "Friends.E02.1080p.BluRay.x264-GRP.mkv");
            _files.Add(badFile);

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IUpgradeMediaFiles>()
                  .Verify(s => s.UpgradeEpisodeFile(It.IsAny<EpisodeFile>(), It.Is<LocalEpisode>(l => l.Path == badFile), It.IsAny<bool>()), Times.Never());

            Mocker.GetMock<IUpgradeMediaFiles>()
                  .Verify(s => s.UpgradeEpisodeFile(It.IsAny<EpisodeFile>(), It.IsAny<LocalEpisode>(), It.IsAny<bool>()), Times.Exactly(6));
        }

        [Test]
        public void should_report_file_without_season_when_its_episodes_are_missing_from_multi_season_download()
        {
            _files.RemoveAll(f => f.Contains("S03E02"));
            _files.Add(Path.Combine(_root, "Friends.E02.1080p.BluRay.x264-GRP.mkv"));

            Subject.Import(_trackedDownload);

            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportBlocked);

            ExceptionVerification.ExpectedWarns(1);
            _trackedDownload.StatusMessages
                            .Should().Contain(m => m.Title.StartsWith("Friends.E02") &&
                                                   m.Messages.Any(x => x.Contains("multi-season pack")));
        }

        [Test]
        public void should_import_available_seasons_when_download_lists_more_seasons_than_series_has()
        {
            _trackedDownload.DownloadItem.Title = "Friends.S01-S05.1080p.BluRay.x264-GRP";
            _trackedDownload.RemoteEpisode.ParsedEpisodeInfo = Parser.Parser.ParseTitle(_trackedDownload.DownloadItem.Title);

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IUpgradeMediaFiles>()
                  .Verify(s => s.UpgradeEpisodeFile(It.IsAny<EpisodeFile>(), It.IsAny<LocalEpisode>(), It.IsAny<bool>()), Times.Exactly(6));

            _trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
        }

        [Test]
        public void should_not_replace_better_existing_files_from_multi_season_download()
        {
            foreach (var episode in _episodes.Where(e => e.SeasonNumber == 1))
            {
                episode.EpisodeFileId = episode.Id;
                episode.EpisodeFile = new LazyLoaded<EpisodeFile>(new EpisodeFile { Id = episode.Id, Quality = new QualityModel(Quality.Bluray2160p) });
            }

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IUpgradeMediaFiles>()
                  .Verify(s => s.UpgradeEpisodeFile(It.IsAny<EpisodeFile>(), It.Is<LocalEpisode>(l => l.Episodes.Any(e => e.SeasonNumber == 1)), It.IsAny<bool>()), Times.Never());

            Mocker.GetMock<IUpgradeMediaFiles>()
                  .Verify(s => s.UpgradeEpisodeFile(It.IsAny<EpisodeFile>(), It.IsAny<LocalEpisode>(), It.IsAny<bool>()), Times.Exactly(4));

            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportBlocked);

            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public void should_import_anime_pack_that_uses_other_seasons_than_the_series()
        {
            GivenAnimePack(restarts: false);

            Subject.Import(_trackedDownload);

            // 51 episodes in each of the pack's two folders, all of them in season 1 of the series
            Mocker.GetMock<IUpgradeMediaFiles>()
                  .Verify(s => s.UpgradeEpisodeFile(It.IsAny<EpisodeFile>(), It.Is<LocalEpisode>(l => l.Path.Contains($" - {l.Episodes.Single().EpisodeNumber:00}.")), It.IsAny<bool>()), Times.Exactly(102));

            _trackedDownload.State.Should().Be(TrackedDownloadState.Imported);
        }

        [Test]
        public void should_not_import_second_season_of_anime_pack_that_starts_again()
        {
            GivenAnimePack(restarts: true);

            Subject.Import(_trackedDownload);

            Mocker.GetMock<IUpgradeMediaFiles>()
                  .Verify(s => s.UpgradeEpisodeFile(It.IsAny<EpisodeFile>(), It.Is<LocalEpisode>(l => l.Path.Contains("Season 2")), It.IsAny<bool>()), Times.Never());

            Mocker.GetMock<IUpgradeMediaFiles>()
                  .Verify(s => s.UpgradeEpisodeFile(It.IsAny<EpisodeFile>(), It.Is<LocalEpisode>(l => l.Path.Contains("Season 1")), It.IsAny<bool>()), Times.Exactly(51));

            _trackedDownload.State.Should().Be(TrackedDownloadState.ImportBlocked);

            ExceptionVerification.ExpectedWarns(1);
        }

        private void GivenAnimePack(bool restarts)
        {
            _series.SeriesType = SeriesTypes.Anime;
            _episodes.Clear();
            _episodes.AddRange(Enumerable.Range(1, 102).Select(n => new Episode { Id = n, SeriesId = 1, SeasonNumber = 1, EpisodeNumber = n, AbsoluteEpisodeNumber = n }));

            _files = Enumerable.Range(1, 102)
                               .Select(n => Path.Combine(_root, n > 51 ? "Season 2" : "Season 1", $"Friends (TV) - {(restarts && n > 51 ? n - 51 : n):00}.mkv"))
                               .ToList();

            Mocker.GetMock<IEpisodeService>()
                  .Setup(s => s.FindEpisode(1, It.IsAny<int>()))
                  .Returns<int, int>((_, n) => _episodes.SingleOrDefault(e => e.AbsoluteEpisodeNumber == n));

            Mocker.GetMock<IEpisodeService>()
                  .Setup(s => s.FindEpisodesBySceneNumbering(1, It.IsAny<int>()))
                  .Returns(() => new List<Episode>());

            Mocker.GetMock<IDiskProvider>()
                  .Setup(s => s.GetFiles(_root, true))
                  .Returns(() => _files);
        }
    }
}
