using System.Collections.Generic;
using System.Linq;
using FizzWare.NBuilder;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Core.Download;
using NzbDrone.Core.Download.PartialPacks;
using NzbDrone.Core.Languages;
using NzbDrone.Core.MediaFiles.EpisodeImport;
using NzbDrone.Core.MediaFiles.EpisodeImport.Aggregation;
using NzbDrone.Core.MediaFiles.EpisodeImport.Manual;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Qualities;
using NzbDrone.Core.Test.Framework;
using NzbDrone.Core.Tv;
using NzbDrone.Test.Common;

namespace NzbDrone.Core.Test.MediaFiles.EpisodeImport.Manual
{
    [TestFixture]
    public class ManualImportServiceFixture : CoreTest<ManualImportService>
    {
        private Series _series;
        private string _path;

        [SetUp]
        public void Setup()
        {
            _series = Builder<Series>.CreateNew()
                .With(s => s.Path = @"C:\TV\Series Title".AsOsAgnostic())
                .With(s => s.OriginalLanguage = Language.English)
                .Build();

            _path = @"C:\Downloads\Series.Title.S01-S03\Series.Title.E05.mkv".AsOsAgnostic();

            Mocker.GetMock<ISeriesService>()
                  .Setup(s => s.GetSeries(_series.Id))
                  .Returns(_series);

            Mocker.GetMock<IEpisodeService>()
                  .Setup(s => s.GetEpisodes(It.IsAny<IEnumerable<int>>()))
                  .Returns(new List<Episode> { new Episode { Id = 1, SeasonNumber = 2, EpisodeNumber = 5 } });

            Mocker.GetMock<IAggregationService>()
                  .Setup(s => s.Augment(It.IsAny<LocalEpisode>(), It.IsAny<DownloadClientItem>()))
                  .Returns<LocalEpisode, DownloadClientItem>((l, d) => l);
        }

        private void GivenRejections(params ImportRejection[] rejections)
        {
            Mocker.GetMock<IMakeImportDecision>()
                  .Setup(s => s.GetDecision(It.IsAny<LocalEpisode>(), It.IsAny<DownloadClientItem>()))
                  .Returns<LocalEpisode, DownloadClientItem>((l, d) => new ImportDecision(l, rejections));
        }

        private ManualImportItem Reprocess()
        {
            return Subject.ReprocessItem(_path, null, _series.Id, 2, new List<int> { 1 }, null, new QualityModel(), null, 0, ReleaseType.MultiSeasonPack);
        }

        [Test]
        public void should_drop_multi_season_rejection_when_episodes_were_picked()
        {
            GivenRejections(new ImportRejection(ImportRejectionReason.MultiSeason, "Unable to determine season"));

            Reprocess().Rejections.Should().BeEmpty();
        }

        [Test]
        public void should_keep_other_rejections_when_episodes_were_picked()
        {
            GivenRejections(new ImportRejection(ImportRejectionReason.MultiSeason, "Unable to determine season"),
                            new ImportRejection(ImportRejectionReason.Sample, "Sample"));

            Reprocess().Rejections.Select(r => r.Reason).Should().Equal(ImportRejectionReason.Sample);
        }

        private void GivenNotDownloaded(bool incomplete)
        {
            Mocker.GetMock<INotDownloadedFileService>()
                  .Setup(s => s.Find(It.IsAny<DownloadClientItem>(), It.IsAny<IEnumerable<string>>()))
                  .Returns(new[] { new NotDownloadedFile { Path = _path, Message = "58%", Incomplete = incomplete } });
        }

        [Test]
        public void should_keep_not_downloaded_rejection_when_episodes_were_picked()
        {
            GivenRejections();
            GivenNotDownloaded(true);

            Reprocess().Rejections.Select(r => r.Reason).Should().Equal(ImportRejectionReason.NotDownloaded);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void should_only_import_by_hand_when_the_file_is_complete(bool incomplete)
        {
            GivenNotDownloaded(incomplete);

            Mocker.GetMock<IImportApprovedEpisodes>()
                  .Setup(s => s.Import(It.IsAny<List<ImportDecision>>(), It.IsAny<bool>(), It.IsAny<DownloadClientItem>(), It.IsAny<ImportMode>()))
                  .Returns(new List<ImportResult>());

            Subject.Execute(new ManualImportCommand
            {
                Files = new List<ManualImportFile> { new ManualImportFile { Path = _path, SeriesId = _series.Id, EpisodeIds = new List<int> { 1 } } }
            });

            Mocker.GetMock<IImportApprovedEpisodes>()
                  .Verify(s => s.Import(It.Is<List<ImportDecision>>(d => d.Single().Approved == !incomplete), true, null, It.IsAny<ImportMode>()), Times.Once());

            if (incomplete)
            {
                ExceptionVerification.ExpectedWarns(1);
            }
        }
    }
}
