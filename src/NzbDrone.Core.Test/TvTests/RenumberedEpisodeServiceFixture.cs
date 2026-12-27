using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Core.MediaFiles;
using NzbDrone.Core.MediaFiles.Commands;
using NzbDrone.Core.MediaFiles.MediaInfo;
using NzbDrone.Core.Messaging.Commands;
using NzbDrone.Core.Organizer;
using NzbDrone.Core.Test.Framework;
using NzbDrone.Core.Tv;
using NzbDrone.Test.Common;

namespace NzbDrone.Core.Test.TvTests
{
    [TestFixture]
    public class RenumberedEpisodeServiceFixture : CoreTest<RenumberedEpisodeService>
    {
        private Series _series;
        private List<Episode> _existing;
        private List<EpisodeFile> _files;

        [SetUp]
        public void Setup()
        {
            _series = new Series { Id = 1, Title = "Series", Seasons = [new Season { SeasonNumber = 1, Monitored = true }] };
            _files = [];

            // 1x01 to 1x06, the second one without a file
            _existing =
            [
                Episode(1, 101, "First Story", 11, 1),
                Episode(2, 102, "Announcement", 11, 0),
                Episode(3, 103, "Secret Menu Item", 11, 3),
                Episode(4, 104, "Cool Boss", 11, 4),
                Episode(5, 105, "Halloween Special", 23, 5),
                Episode(6, 106, "That's Funny", 11, 6)
            ];

            foreach (var number in new[] { 1, 3, 4, 5, 6 })
            {
                _files.Add(new EpisodeFile
                {
                    Id = number,
                    SeriesId = 1,
                    SeasonNumber = 1,
                    SceneName = $"Series.S01E0{number}.1080p.WEB-DL.H264-GROUP",
                    MediaInfo = new MediaInfoModel { RunTime = TimeSpan.FromMinutes(number == 5 ? 22.8 : 11.2) }
                });
            }

            Mocker.GetMock<IMediaFileService>()
                  .Setup(s => s.Get(It.IsAny<IEnumerable<int>>()))
                  .Returns<IEnumerable<int>>(ids => _files.Where(f => ids.Contains(f.Id)).ToList());
        }

        private static Episode Episode(int number, int tvdbId, string title, int runtime, int fileId = 0, int season = 1)
        {
            return new Episode
            {
                Id = fileId == 0 && tvdbId > 200 ? 0 : tvdbId,
                SeriesId = 1,
                TvdbId = tvdbId,
                SeasonNumber = season,
                EpisodeNumber = number,
                Title = title,
                Runtime = runtime,
                EpisodeFileId = fileId
            };
        }

        private static List<Episode> WithoutAnnouncement()
        {
            return
            [
                Episode(1, 101, "First Story", 11),
                Episode(2, 103, "Secret Menu Item", 11),
                Episode(3, 104, "Cool Boss", 11),
                Episode(4, 105, "Halloween Special", 23),
                Episode(5, 106, "That's Funny", 11)
            ];
        }

        private Dictionary<(int SeasonNumber, int EpisodeNumber), int> Get(List<Episode> remote)
        {
            return Subject.GetFiles(_series, _existing, remote);
        }

        [Test]
        public void should_move_files_along_when_an_episode_was_taken_out()
        {
            var result = Get(WithoutAnnouncement());

            result.Where(r => r.Value > 0).OrderBy(r => r.Key).Select(r => (r.Key.EpisodeNumber, r.Value)).Should().Equal((1, 1), (2, 3), (3, 4), (4, 5), (5, 6));
        }

        [Test]
        public void should_move_files_along_when_an_episode_was_put_in()
        {
            var remote = WithoutAnnouncement();
            _existing.RemoveAt(1);
            _existing.Skip(1).ToList().ForEach(e => e.EpisodeNumber--);
            remote.Skip(1).ToList().ForEach(e => e.EpisodeNumber++);
            remote.Add(Episode(2, 201, "New", 11));

            var result = Get(remote);

            result[(1, 2)].Should().Be(0);
            result[(1, 5)].Should().Be(5);
            result[(1, 6)].Should().Be(6);
        }

        [Test]
        public void should_go_by_the_title_in_the_release_name()
        {
            _existing.ForEach(e => e.Runtime = 11);
            _files.ForEach(f => f.MediaInfo = null);
            _files.Single(f => f.Id == 3).SceneName = "Series.S01E03.Secret.Menu.Item.1080p.WEB-DL.H264-GROUP";

            var remote = WithoutAnnouncement();
            remote.ForEach(e => e.Runtime = 11);

            Get(remote)[(1, 2)].Should().Be(3);
        }

        [Test]
        public void should_leave_files_when_the_new_numbers_make_them_right()
        {
            // The release was numbered as it aired, TheTVDB had the two the wrong way around
            _files.Single(f => f.Id == 3).SceneName = "Series.S01E03.Cool.Boss.1080p.WEB-DL.H264-GROUP";
            _files.Single(f => f.Id == 4).SceneName = "Series.S01E04.Secret.Menu.Item.1080p.WEB-DL.H264-GROUP";

            var remote = _existing.Select(e => Episode(e.EpisodeNumber, e.TvdbId, e.Title, e.Runtime)).ToList();
            remote[2].EpisodeNumber = 4;
            remote[3].EpisodeNumber = 3;

            Get(remote).Should().BeEmpty();
        }

        [Test]
        public void should_leave_files_when_nothing_shows_which_is_right()
        {
            _existing.ForEach(e => e.Runtime = 11);
            var remote = WithoutAnnouncement();
            remote.ForEach(e => e.Runtime = 11);

            Get(remote).Should().BeEmpty();
        }

        [Test]
        public void should_leave_files_when_they_disagree()
        {
            _files.Single(f => f.Id == 3).SceneName = "Series.S01E03.Cool.Boss.1080p.WEB-DL.H264-GROUP";

            Get(WithoutAnnouncement()).Should().BeEmpty();
        }

        [Test]
        public void should_leave_files_when_one_would_be_without_episode()
        {
            _existing[1].EpisodeFileId = 2;

            Get(WithoutAnnouncement()).Should().BeEmpty();

            ExceptionVerification.ExpectedWarns(1);
        }

        [Test]
        public void should_take_file_to_another_season()
        {
            _existing[1].EpisodeFileId = 2;
            _files.Add(new EpisodeFile { Id = 2, SeriesId = 1, SeasonNumber = 1 });

            var remote = WithoutAnnouncement();
            remote.Add(Episode(7, 102, "Announcement", 11, 0, 0));

            var result = Get(remote);

            result[(0, 7)].Should().Be(2);
            result[(1, 2)].Should().Be(3);
            _files.Single(f => f.Id == 2).SeasonNumber.Should().Be(0);
        }

        [Test]
        public void should_keep_file_when_only_the_id_changed()
        {
            var remote = WithoutAnnouncement();
            remote[0].TvdbId = 201;

            Get(remote)[(1, 1)].Should().Be(1);
        }

        [Test]
        public void should_do_nothing_when_numbers_are_the_same_or_ids_are_unusable()
        {
            Get(_existing.Select(e => Episode(e.EpisodeNumber, e.TvdbId, e.Title, e.Runtime)).ToList()).Should().BeEmpty();

            var remote = WithoutAnnouncement();
            remote.ForEach(e => e.TvdbId = 0);
            Get(remote).Should().BeEmpty();
        }

        [Test]
        public void should_never_lose_or_double_a_file()
        {
            var random = new Random(5);

            for (var i = 0; i < 2000; i++)
            {
                var remote = _existing.Select(e => Episode(e.EpisodeNumber, e.TvdbId, e.Title, e.Runtime))
                                      .Where(_ => random.Next(8) > 0)
                                      .OrderBy(_ => random.Next(3))
                                      .ToList();

                for (var n = 0; n < remote.Count; n++)
                {
                    remote[n].EpisodeNumber = n + 1;
                    remote[n].TvdbId += random.Next(10) == 0 ? 100 : 0;
                }

                var result = Get(remote);

                if (result.Any())
                {
                    result.Values.Where(v => v > 0).Order().Should().Equal(1, 3, 4, 5, 6);
                }
            }

            ExceptionVerification.IgnoreWarns();
        }

        [Test]
        public void should_save_and_rename_moved_files_on_refresh()
        {
            Mocker.SetConstant<IRenumberedEpisodeService>(Subject);
            Mocker.GetMock<INamingConfigService>().Setup(s => s.GetConfig()).Returns(new NamingConfig { RenameEpisodes = true });
            Mocker.GetMock<IEpisodeService>().Setup(s => s.GetEpisodeBySeries(1)).Returns(_existing.ToList());

            List<Episode> updated = null;
            Mocker.GetMock<IEpisodeService>().Setup(s => s.UpdateMany(It.IsAny<List<Episode>>())).Callback<List<Episode>>(e => updated = e);

            Mocker.Resolve<RefreshEpisodeService>().RefreshEpisodeInfo(_series, WithoutAnnouncement());

            updated.OrderBy(e => e.EpisodeNumber).Select(e => (e.Title, e.EpisodeFileId))
                   .Should().Equal(("First Story", 1), ("Secret Menu Item", 3), ("Cool Boss", 4), ("Halloween Special", 5), ("That's Funny", 6));

            Mocker.GetMock<IManageCommandQueue>()
                  .Verify(s => s.Push(It.Is<RenameFilesCommand>(c => c.Files.Order().SequenceEqual(new[] { 3, 4, 5, 6 })), It.IsAny<CommandPriority>(), It.IsAny<CommandTrigger>()), Times.Once());
        }
    }
}
