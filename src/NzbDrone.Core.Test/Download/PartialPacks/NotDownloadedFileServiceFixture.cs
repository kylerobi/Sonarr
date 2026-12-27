using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Core.Download;
using NzbDrone.Core.Download.PartialPacks;
using NzbDrone.Core.Test.Framework;
using NzbDrone.Test.Common;

namespace NzbDrone.Core.Test.Download.PartialPacks
{
    [TestFixture]
    public class NotDownloadedFileServiceFixture : CoreTest<NotDownloadedFileService>
    {
        private const string Folder = "/downloads/tv/Series.S01-S02/";

        private DownloadClientItem _item;
        private Mock<IDownloadClient> _client;

        [SetUp]
        public void Setup()
        {
            _item = new DownloadClientItem
            {
                DownloadId = "HASH",
                Title = "Series.S01-S02",
                DownloadClientInfo = new DownloadClientItemClientInfo { Id = 1 }
            };

            _client = new Mock<IDownloadClient>();
            _client.As<ISelectTorrentFiles>();

            Mocker.SetConstant(new Lazy<IProvideDownloadClient>(() => Mocker.GetMock<IProvideDownloadClient>().Object));
            Mocker.GetMock<IProvideDownloadClient>().Setup(s => s.Get(1)).Returns(_client.Object);
            Mocker.GetMock<IProvideDownloadClient>().Setup(s => s.GetDownloadClients(false)).Returns(new[] { _client.Object });
        }

        private void GivenFiles(params TorrentFileSelection[] files)
        {
            var selector = _client.As<ISelectTorrentFiles>();

            selector.Setup(s => s.GetTorrentFileSelection("HASH")).Returns(files.ToList());
            selector.Setup(s => s.FindDownloadIds(It.IsAny<IReadOnlyCollection<string>>())).Returns(new List<string>());
        }

        private TorrentFileSelection File(string path, double progress, bool wanted = true)
        {
            return new TorrentFileSelection { RelativePath = "Series.S01-S02/" + path, Size = 1000, Progress = progress, Wanted = wanted };
        }

        private List<NotDownloadedFile> Find(params string[] paths)
        {
            return Subject.Find(_item, paths.Select(p => Folder + p)).ToList();
        }

        [TestCase(0, false)]
        [TestCase(0.035, false)]
        [TestCase(0.58, true)]
        [TestCase(0.9999, true)]
        public void should_find_incomplete_files(double progress, bool wanted)
        {
            GivenFiles(File("S01E01.mkv", 1), File("S01E06.mkv", progress, wanted));

            var result = Find("S01E01.mkv", "S01E06.mkv").Single();

            result.Path.Should().Be(Folder + "S01E06.mkv");
            result.Incomplete.Should().BeTrue();
            result.Message.Should().NotContain("100%");
        }

        [Test]
        public void should_find_skipped_file_that_is_complete()
        {
            GivenFiles(File("S01E01.mkv", 1), File("S01E06.mkv", 1, false));

            Find("S01E01.mkv", "S01E06.mkv").Single().Incomplete.Should().BeFalse();
        }

        [Test]
        public void should_find_nothing_in_a_finished_pack()
        {
            GivenFiles(File("S01E01.mkv", 1), File("S01E02.mkv", 1));

            Find("S01E01.mkv", "S01E02.mkv").Should().BeEmpty();
        }

        [Test]
        public void should_tell_files_with_the_same_name_apart_by_folder()
        {
            GivenFiles(File("Season 1/05.mkv", 1), File("Season 2/05.mkv", 0.02, false));

            Find("Season 1/05.mkv", "Season 2/05.mkv").Select(f => f.Path).Should().Equal(Folder + "Season 2/05.mkv");
        }

        [Test]
        public void should_match_by_name_when_the_folder_differs()
        {
            GivenFiles(File("Season 1/S01E06.mkv", 0.02, false));

            Subject.Find(_item, new[] { "/elsewhere/s01e06.mkv" }).Should().HaveCount(1);
        }

        [Test]
        public void should_allow_unpacked_file()
        {
            GivenFiles(File("series.rar", 1));

            Find("S01E01.mkv").Should().BeEmpty();
        }

        [Test]
        public void should_find_every_file_when_the_list_is_empty()
        {
            GivenFiles();

            Find("S01E01.mkv", "S01E02.mkv").Should().HaveCount(2);
            Subject.GetReasonToWait(_item).Should().NotBeNull();

            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public void should_find_every_file_when_the_client_fails()
        {
            _client.As<ISelectTorrentFiles>().Setup(s => s.GetTorrentFileSelection("HASH")).Throws(new InvalidOperationException());

            Find("S01E01.mkv", "S01E02.mkv").Should().HaveCount(2);
            Subject.GetReasonToWait(_item).Should().NotBeNull();

            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public void should_find_nothing_for_other_clients()
        {
            var otherClient = new Mock<IDownloadClient>().Object;

            Mocker.GetMock<IProvideDownloadClient>().Setup(s => s.Get(1)).Returns(otherClient);
            Mocker.GetMock<IProvideDownloadClient>().Setup(s => s.GetDownloadClients(false)).Returns(new[] { otherClient });

            Find("S01E01.mkv").Should().BeEmpty();
            Subject.GetReasonToWait(_item).Should().BeNull();
            Subject.Find(null, new[] { Folder + "S01E01.mkv" }).Should().BeEmpty();
        }

        [Test]
        public void should_wait_for_wanted_files_only()
        {
            GivenFiles(File("S01E01.mkv", 1), File("S01E02.mkv", 0.5));
            Subject.GetReasonToWait(_item).Should().NotBeNull();

            GivenFiles(File("S01E01.mkv", 1), File("S01E02.mkv", 0.5, false));
            Subject.GetReasonToWait(_item).Should().BeNull();
        }

        [Test]
        public void should_look_up_the_torrent_when_the_download_is_unknown()
        {
            GivenFiles(File("S01E01.mkv", 0.58));

            _client.As<ISelectTorrentFiles>()
                   .Setup(s => s.FindDownloadIds(It.IsAny<IReadOnlyCollection<string>>()))
                   .Returns(new List<string> { "HASH" });

            Subject.Find(null, new[] { Folder + "S01E01.mkv" }).Single().Incomplete.Should().BeTrue();
        }
    }
}
