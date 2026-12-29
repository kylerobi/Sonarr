using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Disk;
using NzbDrone.Core.Download;
using NzbDrone.Core.Download.Clients;
using NzbDrone.Core.Download.PartialPacks;
using NzbDrone.Core.Test.Framework;
using NzbDrone.Core.Tv;
using NzbDrone.Test.Common;

namespace NzbDrone.Core.Test.Download.PartialPacks
{
    [TestFixture]
    public class PackNumberingServiceFixture : CoreTest<PackNumberingService>
    {
        private const string Pack = "[RlsGrp] Series Title (TV) S01-S04 [1080p]";

        private Series _series;
        private DownloadClientItem _item;
        private Mock<IDownloadClient> _client;
        private string _root;

        [SetUp]
        public void Setup()
        {
            _series = new Series { Id = 1, Title = "Series Title", SeriesType = SeriesTypes.Anime };
            _root = (@"C:\Downloads\" + Pack).AsOsAgnostic();

            _item = new DownloadClientItem
            {
                DownloadId = "HASH",
                Title = Pack,
                OutputPath = new OsPath(_root),
                DownloadClientInfo = new DownloadClientItemClientInfo { Id = 1 }
            };

            _client = new Mock<IDownloadClient>();
            _client.As<ISelectTorrentFiles>();

            Mocker.GetMock<IEpisodeService>().Setup(s => s.GetEpisodeBySeries(1)).Returns(new List<Episode>());
            Mocker.GetMock<IProvideDownloadClient>().Setup(s => s.Get(1)).Returns(_client.Object);
            Mocker.SetConstant(new Lazy<IProvideDownloadClient>(() => Mocker.GetMock<IProvideDownloadClient>().Object));
            Mocker.SetConstant<IPackFileSelector>(Mocker.Resolve<PackFileSelector>());
        }

        private static IEnumerable<string> Season(string folder, int first, int last)
        {
            return Enumerable.Range(first, last - first + 1).Select(n => $"{folder}/Series Title (TV) - {n:00}.mkv");
        }

        private static List<string> OldSeasons()
        {
            return Season("Season 1", 1, 51).Concat(Season("Season 2", 52, 102)).Concat(Season("Season 3", 103, 154)).Concat(Season("Season 4", 155, 170)).ToList();
        }

        private void GivenClientFiles(IEnumerable<string> files)
        {
            _client.As<ISelectTorrentFiles>()
                   .Setup(s => s.GetTorrentFileSelection("HASH"))
                   .Returns(files.Select((f, i) => new TorrentFileSelection { Index = i, RelativePath = Pack + "/" + f, Size = 1000, Progress = 1, Wanted = true }).ToList());
        }

        private void GivenDiskFiles(IEnumerable<string> files)
        {
            Mocker.GetMock<IDiskProvider>().Setup(s => s.FolderExists(_root)).Returns(true);
            Mocker.GetMock<IDiskProvider>().Setup(s => s.GetFiles(_root, true)).Returns(files.Select(FullPath).ToList());
        }

        private string FullPath(string file)
        {
            return System.IO.Path.Combine(_root, file.Replace('/', System.IO.Path.DirectorySeparatorChar));
        }

        private bool Continues(string file)
        {
            return Subject.ContinuesAcrossSeasons(_series, FullPath(file), _item);
        }

        [TestCase("Season 2/Series Title (TV) - 52.mkv")]
        [TestCase("Season 2/Series Title (TV) - 102.mkv")]
        [TestCase("Season 4/Series Title (TV) - 170.mkv")]
        public void should_continue_when_every_season_carries_on(string file)
        {
            GivenClientFiles(OldSeasons());

            Continues(file).Should().BeTrue();
        }

        [Test]
        public void should_continue_in_batch_that_names_its_seasons_with_brackets()
        {
            const string batch = "[RlsGrp] Series Title (TV) - Full Series [S1+S2+S3+S4+SP][1080p][HEVC 10bit x265][AAC][Multi Sub] [Batch]";

            _root = (@"C:\Downloads\" + batch).AsOsAgnostic();
            _item.OutputPath = new OsPath(_root);

            var files = OldSeasons();

            _client.As<ISelectTorrentFiles>()
                   .Setup(s => s.GetTorrentFileSelection("HASH"))
                   .Returns(files.Append("SP/Series Title (TV)  SP.mkv").Select((f, i) => new TorrentFileSelection { Index = i, RelativePath = batch + "/" + f }).ToList());

            files.Should().OnlyContain(f => Continues(f));
            Continues("SP/Series Title (TV)  SP.mkv").Should().BeFalse();
        }

        [Test]
        public void should_not_continue_when_every_season_starts_again()
        {
            GivenClientFiles(Season("Season 1", 1, 51).Concat(Season("Season 2", 1, 51)));

            Continues("Season 2/Series Title (TV) - 05.mkv").Should().BeFalse();
        }

        [Test]
        public void should_not_continue_when_a_later_season_starts_again()
        {
            GivenClientFiles(Season("Season 1", 1, 51).Concat(Season("Season 2", 52, 102)).Concat(Season("Season 3", 1, 52)));

            Continues("Season 2/Series Title (TV) - 52.mkv").Should().BeFalse();
        }

        [Test]
        public void should_not_continue_when_one_number_is_in_two_seasons()
        {
            GivenClientFiles(OldSeasons().Append("Season 2/Series Title (TV) - 51.mkv"));

            Continues("Season 2/Series Title (TV) - 52.mkv").Should().BeFalse();
        }

        [Test]
        public void should_not_continue_when_there_is_a_gap_between_seasons()
        {
            GivenClientFiles(OldSeasons().Where(f => !f.Contains(" - 51.")));

            Continues("Season 2/Series Title (TV) - 52.mkv").Should().BeFalse();
        }

        [Test]
        public void should_continue_when_a_file_is_missing_inside_a_season()
        {
            GivenClientFiles(OldSeasons().Where(f => !f.Contains(" - 60.")));

            Continues("Season 2/Series Title (TV) - 52.mkv").Should().BeTrue();
        }

        [Test]
        public void should_not_continue_when_the_first_season_is_missing()
        {
            GivenClientFiles(Season("Season 2", 1, 51).Concat(Season("Season 3", 52, 102)));

            Continues("Season 3/Series Title (TV) - 52.mkv").Should().BeFalse();
        }

        [Test]
        public void should_not_continue_when_a_season_in_between_is_missing()
        {
            GivenClientFiles(Season("Season 1", 1, 51).Concat(Season("Season 3", 52, 102)));

            Continues("Season 3/Series Title (TV) - 52.mkv").Should().BeFalse();
        }

        [Test]
        public void should_not_continue_with_only_one_season()
        {
            GivenClientFiles(Season("Season 1", 1, 51));

            Continues("Season 1/Series Title (TV) - 05.mkv").Should().BeFalse();
        }

        [Test]
        public void should_not_continue_for_files_that_are_not_in_a_regular_season()
        {
            GivenClientFiles(OldSeasons().Append("Season 0/Series Title (TV) - 01.mkv"));

            Continues("Season 2/Series Title (TV) - 52.mkv").Should().BeTrue();
            Continues("Season 0/Series Title (TV) - 01.mkv").Should().BeFalse();
            Continues("Series Title (TV) - 01.mkv").Should().BeFalse();
        }

        [Test]
        public void should_ignore_extras_but_never_accept_one()
        {
            GivenClientFiles(OldSeasons().Append("Season 2/OVA/Series Title (TV) - 01.mkv").Append("Season 2/Series Title (TV) - 52.srt"));

            Continues("Season 2/Series Title (TV) - 52.mkv").Should().BeTrue();
            Continues("Season 2/OVA/Series Title (TV) - 01.mkv").Should().BeFalse();
        }

        [Test]
        public void should_use_files_on_disk_when_client_fails()
        {
            _client.As<ISelectTorrentFiles>().Setup(s => s.GetTorrentFileSelection("HASH")).Throws(new DownloadClientException("Offline"));
            GivenDiskFiles(OldSeasons());

            Continues("Season 2/Series Title (TV) - 52.mkv").Should().BeTrue();
        }

        [Test]
        public void should_use_files_of_pack_folder_without_a_download()
        {
            GivenDiskFiles(OldSeasons());

            Subject.ContinuesAcrossSeasons(_series, FullPath("Season 2/Series Title (TV) - 52.mkv"), null).Should().BeTrue();
        }

        [Test]
        public void should_not_continue_when_only_part_of_the_pack_is_on_disk()
        {
            GivenDiskFiles(Season("Season 1", 1, 20).Concat(Season("Season 2", 52, 68)));

            Subject.ContinuesAcrossSeasons(_series, FullPath("Season 2/Series Title (TV) - 52.mkv"), null).Should().BeFalse();
        }

        [Test]
        public void should_not_look_at_unrelated_folders()
        {
            Subject.ContinuesAcrossSeasons(_series, @"C:\Downloads\Season 2\Series Title (TV) - 52.mkv".AsOsAgnostic(), null).Should().BeFalse();

            Mocker.GetMock<IDiskProvider>().Verify(s => s.GetFiles(It.IsAny<string>(), It.IsAny<bool>()), Times.Never());
        }

        [Test]
        public void should_ask_the_client_once_for_a_large_pack()
        {
            var files = Enumerable.Range(1, 40).SelectMany(s => Season($"Season {s}", ((s - 1) * 24) + 1, s * 24)).ToList();
            GivenClientFiles(files);

            files.Should().OnlyContain(f => Continues(f));

            _client.As<ISelectTorrentFiles>().Verify(s => s.GetTorrentFileSelection("HASH"), Times.Once());
        }
    }
}
