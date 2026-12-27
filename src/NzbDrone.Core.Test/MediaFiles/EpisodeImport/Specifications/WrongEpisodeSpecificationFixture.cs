using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Common.Disk;
using NzbDrone.Core.MediaFiles.EpisodeImport;
using NzbDrone.Core.MediaFiles.EpisodeImport.Specifications;
using NzbDrone.Core.MediaFiles.MediaInfo;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Test.Framework;
using NzbDrone.Core.Tv;
using NzbDrone.Test.Common;

namespace NzbDrone.Core.Test.MediaFiles.EpisodeImport.Specifications
{
    [TestFixture]
    public class WrongEpisodeSpecificationFixture : CoreTest<WrongEpisodeSpecification>
    {
        private static readonly string Folder = @"C:\Test\Downloads\Release".AsOsAgnostic();

        private Series _series;
        private List<Episode> _episodes;

        [SetUp]
        public void Setup()
        {
            _series = new Series { Id = 1, Title = "Series", SeriesType = SeriesTypes.Standard };
            _episodes = [];

            Mocker.GetMock<IEpisodeService>()
                  .Setup(s => s.GetEpisodeBySeries(1))
                  .Returns(() => _episodes);

            GivenFilesInRelease();
        }

        private void GivenFilesInRelease(params string[] names)
        {
            Mocker.GetMock<IDiskProvider>()
                  .Setup(s => s.GetFiles(Folder, false))
                  .Returns(names.Select(n => Path.Combine(Folder, n)).ToArray());
        }

        private Episode GivenEpisode(int season, int number, string title, int runtime, int? sceneSeason = null, int? sceneNumber = null)
        {
            var episode = new Episode
            {
                Id = (season * 100) + number,
                SeriesId = 1,
                SeasonNumber = season,
                EpisodeNumber = number,
                Title = title,
                Runtime = runtime,
                SceneSeasonNumber = sceneSeason,
                SceneEpisodeNumber = sceneNumber
            };

            _episodes.Add(episode);

            return episode;
        }

        private ImportSpecDecision Check(string fileName, Episode episode, double minutes, string embeddedTitle = null, bool otherFiles = false, bool existing = false)
        {
            var localEpisode = new LocalEpisode
            {
                Series = _series,
                Path = Path.Combine(Folder, fileName + ".mkv"),
                Episodes = [episode],
                FileEpisodeInfo = Parser.Parser.ParseTitle(fileName),
                OtherVideoFiles = otherFiles,
                ExistingFile = existing,
                MediaInfo = new MediaInfoModel { RunTime = TimeSpan.FromMinutes(minutes), Title = embeddedTitle }
            };

            return Subject.IsSatisfiedBy(localEpisode, null);
        }

        private void GivenShorts()
        {
            GivenEpisode(1, 10, "The Lost Hat", 11);
            GivenEpisode(1, 11, "Secret Menu Item", 11);
            GivenEpisode(1, 12, "Terror Tales of the Park VII", 23);
            GivenEpisode(1, 13, "Mr. & Mrs. Cool", 11);
            GivenEpisode(1, 14, "Cool Boss", 11);
            GivenEpisode(1, 15, "Pops' Café", 11);
        }

        private Episode Number(int season, int number)
        {
            return _episodes.Single(e => e.SeasonNumber == season && e.EpisodeNumber == number);
        }

        private void GivenLupin()
        {
            _series.UseSceneNumbering = true;

            var first = new[] { 49, 54, 43, 49, 45, 43, 44, 41, 48, 51 };
            var second = new[] { 51, 48, 52, 43, 42, 43, 51 };

            for (var i = 0; i < first.Length; i++)
            {
                GivenEpisode(1, i + 1, $"Chapter {i + 1}", first[i], i < 5 ? 1 : 2, (i % 5) + 1);
            }

            for (var i = 0; i < second.Length; i++)
            {
                GivenEpisode(2, i + 1, $"Chapter {i + 11}", second[i], 3, i + 1);
            }
        }

        [Test]
        public void should_hold_file_named_after_another_episode()
        {
            GivenShorts();

            var result = Check("Series.The.Lost.Tapes.S01E12.Secret.Menu.Item.1080p.AMZN.WEB-DL.DDP5.1.H.264-GROUP", Number(1, 12), 11.3);

            result.Accepted.Should().BeFalse();
            result.Reason.Should().Be(ImportRejectionReason.WrongEpisode);
            result.Message.Should().Contain("1x12").And.Contain("1x11");
        }

        [TestCase("Series.S01E12.Secret.Menu.Item.1080p.WEB-DL.H264-GROUP", 23)]
        [TestCase("Series - S01E12 - Secret Menu Item [WEBDL-1080p]", 23)]
        [TestCase("Series.S01E12.Mr.and.Mrs.Cool.1080p.WEB.H264-GROUP", 23)]
        [TestCase("Series.S01E12.Pops.Cafe.1080p.WEB.H264-GROUP", 23)]
        [TestCase("Series.S01E12.1080p.WEB.H264-GROUP", 11.3)]
        public void should_hold_file_of_another_episode(string name, double minutes)
        {
            GivenShorts();

            Check(name, Number(1, 12), minutes).Accepted.Should().BeFalse();
        }

        [TestCase("Series.S01E11.Secret.Menu.Item.1080p.WEB-DL.H264-GROUP", 11, 11.3)]
        [TestCase("Series.S01E11.Secret.Menu.Item.1080p.WEB-DL.H264-GROUP", 11, 23)]
        [TestCase("Series.S01E12.Terror.Tales.of.the.Park.7.1080p.WEB-DL.H264-GROUP", 12, 22.5)]
        [TestCase("Series.S01E12.Terror.Tales.1080p.WEB-DL.H264-GROUP", 12, 22.5)]
        [TestCase("Series.S01E12.1080p.WEB-DL.H264-GROUP", 12, 22.5)]
        [TestCase("Series.S01E13.Mr.and.Mrs.Cool.720p.WEB-DL.H264-GROUP", 13, 11)]
        [TestCase("Series.S01E14.Some.Other.Name.1080p.WEB-DL.H264-GROUP", 14, 11)]
        [TestCase("Series.S01E14.1080p.WEB-DL.H264-GROUP", 14, 14)]
        [TestCase("Series.S01E14.1080p.WEB-DL.H264-GROUP", 14, 0)]
        [TestCase("Series.S01E14.1080p.WEB-DL.H264-GROUP", 14, 45)]
        public void should_accept_right_or_unclear_file(string name, int number, double minutes)
        {
            GivenShorts();

            Check(name, Number(1, number), minutes).Accepted.Should().BeTrue();
        }

        [Test]
        public void should_hold_file_with_embedded_title_of_another_episode()
        {
            GivenShorts();

            Check("Series.S01E15.1080p.WEB-DL.H264-GROUP", Number(1, 15), 11, "S01E14 Cool Boss").Accepted.Should().BeFalse();
            Check("Series.S01E14.1080p.WEB-DL.H264-GROUP", Number(1, 14), 11, "Series - S01E14 - Cool Boss").Accepted.Should().BeTrue();
            Check("Series.S01E14.1080p.WEB-DL.H264-GROUP", Number(1, 14), 11, "Encoded by GROUP").Accepted.Should().BeTrue();
        }

        [Test]
        public void should_not_check_files_in_the_library()
        {
            GivenShorts();

            Check("Series.S01E12.Secret.Menu.Item.1080p.WEB-DL.H264-GROUP", Number(1, 12), 11, existing: true).Accepted.Should().BeTrue();
        }

        [Test]
        public void should_not_go_by_a_title_that_two_episodes_have()
        {
            GivenShorts();
            GivenEpisode(2, 1, "Secret Menu Item", 11);

            Check("Series.S01E13.Secret.Menu.Item.1080p.WEB-DL.H264-GROUP", Number(1, 13), 11).Accepted.Should().BeTrue();
        }

        [Test]
        public void should_not_go_by_titles_that_are_numbers()
        {
            GivenEpisode(1, 1, "Episode 1", 45);
            GivenEpisode(1, 2, "Episode 2", 45);

            Check("Series.S01E01.Episode.2.1080p.WEB-DL.H264-GROUP", Number(1, 1), 45).Accepted.Should().BeTrue();
        }

        [Test]
        public void should_hold_release_that_uses_tvdb_numbers_where_scene_numbers_differ()
        {
            GivenLupin();

            var minutes = new[] { 51.2, 48.4, 52.4, 42.9, 42.2 };

            for (var i = 1; i <= 5; i++)
            {
                var name = $"Lupin.S02E0{i}.1080p.Netflix.WEB-DL.AVC.DDP.5.1.Atmos-DBTV";

                Check(name, Number(1, i + 5), minutes[i - 1], otherFiles: true).Accepted.Should().BeFalse(name);
            }
        }

        [Test]
        public void should_hold_release_with_more_episodes_than_the_scene_season()
        {
            GivenLupin();
            _episodes.ForEach(e => e.Runtime = 45);
            GivenFilesInRelease(Enumerable.Range(1, 7).Select(i => $"Lupin.S02E0{i}.1080p.WEB-DL.H264-GROUP.mkv").ToArray());

            Check("Lupin.S02E01.1080p.WEB-DL.H264-GROUP", Number(1, 6), 45, otherFiles: true).Accepted.Should().BeFalse();
            Check("Lupin.S02E07.1080p.WEB-DL.H264-GROUP", Number(2, 7), 45, otherFiles: true).Accepted.Should().BeTrue();
        }

        [Test]
        public void should_accept_release_that_uses_scene_numbers()
        {
            GivenLupin();
            GivenFilesInRelease(Enumerable.Range(1, 5).Select(i => $"Lupin.S02E0{i}.1080p.WEB-DL.H264-HdT.mkv").ToArray());

            var minutes = new[] { 43.2, 44.1, 41.3, 48.2, 51.0 };

            for (var i = 1; i <= 5; i++)
            {
                Check($"Lupin.S02E0{i}.1080p.WEB-DL.H264-HdT", Number(1, i + 5), minutes[i - 1], otherFiles: true).Accepted.Should().BeTrue();
            }

            for (var i = 1; i <= 7; i++)
            {
                Check($"Lupin.S03E0{i}.1080p.WEB-DL.H264-HdT", Number(2, i), Number(2, i).Runtime, otherFiles: true).Accepted.Should().BeTrue();
            }
        }
    }
}
