using System.Collections.Generic;
using System.Linq;
using FizzWare.NBuilder;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Core.Download.PartialPacks;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Test.Framework;
using NzbDrone.Core.Tv;

namespace NzbDrone.Core.Test.Download.PartialPacks
{
    [TestFixture]
    public class PackFileSelectorFixture : CoreTest<PackFileSelector>
    {
        private Series _series;
        private List<Episode> _episodes;

        [SetUp]
        public void Setup()
        {
            _series = Builder<Series>.CreateNew().With(s => s.Id = 1).Build();
            _episodes = new List<Episode>();

            var id = 1;

            for (var season = 1; season <= 3; season++)
            {
                for (var episode = 1; episode <= 3; episode++)
                {
                    _episodes.Add(new Episode { Id = id++, SeriesId = 1, SeasonNumber = season, EpisodeNumber = episode, AbsoluteEpisodeNumber = ((season - 1) * 3) + episode, Title = $"Story {(char)('A' + id)} Begins" });
                }
            }

            Mocker.GetMock<IParsingService>()
                  .Setup(s => s.GetEpisodes(It.IsAny<ParsedEpisodeInfo>(), _series, true, It.IsAny<SearchCriteriaBase>()))
                  .Returns<ParsedEpisodeInfo, Series, bool, SearchCriteriaBase>((info, _, _, _) =>
                      _episodes.Where(e => (info.SeasonNumbers.Contains(e.SeasonNumber) && info.EpisodeNumbers.Contains(e.EpisodeNumber)) ||
                                           (e.AbsoluteEpisodeNumber.HasValue && info.AbsoluteEpisodeNumbers.Contains(e.AbsoluteEpisodeNumber.Value))).ToList());

            Mocker.GetMock<IEpisodeService>()
                  .Setup(s => s.GetEpisodeBySeries(1))
                  .Returns(() => _episodes);
        }

        private void GivenEpisodeTitle(int season, int episode, string title)
        {
            _episodes.Single(e => e.SeasonNumber == season && e.EpisodeNumber == episode).Title = title;
        }

        private static List<TorrentFileSelection> Files(params string[] paths)
        {
            return paths.Select((path, index) => new TorrentFileSelection { Index = index, RelativePath = path, Size = 1000, Wanted = true }).ToList();
        }

        private List<int> Season(int seasonNumber)
        {
            return _episodes.Where(e => e.SeasonNumber == seasonNumber).Select(e => e.Id).ToList();
        }

        [Test]
        public void should_select_only_the_files_of_the_wanted_season()
        {
            var files = Files(
                "Series.S01-S03.1080p/Season 1/Series.S01E01.1080p.mkv",
                "Series.S01-S03.1080p/Season 1/Series.S01E02.1080p.mkv",
                "Series.S01-S03.1080p/Season 2/Series.S02E01.1080p.mkv",
                "Series.S01-S03.1080p/Season 2/Series.S02E02.1080p.mkv",
                "Series.S01-S03.1080p/Season 2/Series.S02E03.1080p.mkv",
                "Series.S01-S03.1080p/Season 3/Series.S03E01.1080p.mkv");

            var result = Subject.Select(_series, Season(2), files);

            result.Matched.Should().BeTrue();
            result.WantedFiles.Should().BeEquivalentTo(new[] { 2, 3, 4 });
            result.CoveredEpisodeIds.Should().BeEquivalentTo(Season(2));
        }

        [Test]
        public void should_select_subtitles_and_extras_that_belong_to_wanted_files()
        {
            var files = Files(
                "Pack/Season 1/Series.S01E01.mkv",
                "Pack/Season 1/Series.S01E01.en.srt",
                "Pack/Season 2/Series.S02E01.mkv",
                "Pack/Season 2/Series.S02E01.en.srt",
                "Pack/Season 2/Subs/Series.S02E01.fr.srt",
                "Pack/Season 2/info.nfo",
                "Pack/pack.nfo");

            var result = Subject.Select(_series, Season(2), files);

            result.WantedFiles.Should().BeEquivalentTo(new[] { 2, 3, 4, 5 });
        }

        [Test]
        public void should_select_matching_subtitles_only_when_seasons_share_a_folder()
        {
            var files = Files(
                "Pack/Series.S01E01.mkv",
                "Pack/Series.S01E01.srt",
                "Pack/Series.S02E01.mkv",
                "Pack/Series.S02E01.srt",
                "Pack/pack.nfo");

            var result = Subject.Select(_series, Season(2), files);

            result.WantedFiles.Should().BeEquivalentTo(new[] { 2, 3 });
        }

        [Test]
        public void should_not_match_when_no_file_is_for_a_wanted_episode()
        {
            var files = Files(
                "Pack/Season 1/Series.S01E01.mkv",
                "Pack/Season 1/Series.S01E02.mkv");

            var result = Subject.Select(_series, Season(2), files);

            result.Matched.Should().BeFalse();
            result.WantedFiles.Should().BeEmpty();
        }

        [Test]
        public void should_also_select_files_that_cannot_be_parsed_when_a_wanted_episode_was_not_found()
        {
            var files = Files(
                "Pack/Season 1/Series.S01E01.mkv",
                "Pack/Season 2/Series.S02E01.mkv",
                "Pack/Season 2/Series.S02E02.mkv",
                "Pack/Season 2/finale.mkv");

            var result = Subject.Select(_series, Season(2), files);

            result.WantedFiles.Should().BeEquivalentTo(new[] { 1, 2, 3 });
        }

        [Test]
        public void should_skip_files_that_cannot_be_parsed_when_every_wanted_episode_was_found()
        {
            var files = Files(
                "Pack/Season 2/Series.S02E01.mkv",
                "Pack/Season 2/Series.S02E02.mkv",
                "Pack/Season 2/Series.S02E03.mkv",
                "Pack/Extras/making of.mkv");

            var result = Subject.Select(_series, Season(2), files);

            result.WantedFiles.Should().BeEquivalentTo(new[] { 0, 1, 2 });
        }

        [Test]
        public void should_select_a_multi_episode_file_when_one_of_its_episodes_is_wanted()
        {
            var files = Files(
                "Pack/Series.S02E01E02.mkv",
                "Pack/Series.S02E03.mkv");

            var result = Subject.Select(_series, new List<int> { _episodes.Single(e => e.SeasonNumber == 2 && e.EpisodeNumber == 2).Id }, files);

            result.WantedFiles.Should().BeEquivalentTo(new[] { 0 });
        }

        [TestCase("Pack/Season 2/{0}.mkv")]
        [TestCase("Pack/Season2/{0}.mkv")]
        [TestCase("Pack/S2/{0}.mkv")]
        [TestCase("Pack/S02/{0}.mkv")]
        [TestCase("Pack/Series Title S02/{0}.mkv")]
        [TestCase("Pack/Series Title Season 2/{0}.mkv")]
        [TestCase("Pack/Series.Title.S02.1080p.BluRay.x264/{0}.mkv")]
        [TestCase("Pack/Series Title (2010)/Season 02/{0}.mkv")]
        public void should_match_numbered_files_using_the_season_folder(string pathFormat)
        {
            var files = Files(
                string.Format(pathFormat.Replace("2", "1"), "01"),
                string.Format(pathFormat, "01"),
                string.Format(pathFormat, "02 - Episode Name"),
                string.Format(pathFormat, "Episode 3"));

            var result = Subject.Select(_series, Season(2), files);

            result.Matched.Should().BeTrue();
            result.WantedFiles.Should().BeEquivalentTo(new[] { 1, 2, 3 });
            result.CoveredEpisodeIds.Should().BeEquivalentTo(Season(2));
        }

        [Test]
        public void should_match_season_prefixed_numbers_in_a_season_folder()
        {
            var files = Files(
                "Pack/Season 1/101.mkv",
                "Pack/Season 2/201.mkv",
                "Pack/Season 2/202.mkv");

            var result = Subject.Select(_series, Season(2), files);

            result.WantedFiles.Should().BeEquivalentTo(new[] { 1, 2 });
        }

        [TestCase("Pack/Series.S01-S03.1080p/01.mkv")]
        [TestCase("Pack/Season 1 - 3/01.mkv")]
        [TestCase("Pack/Extras/01.mkv")]
        [TestCase("Pack/Season 2/1080p.mkv")]
        public void should_not_guess_episodes_without_a_single_season_folder(string path)
        {
            var result = Subject.Select(_series, Season(2), Files(path));

            result.Matched.Should().BeFalse();
        }

        [TestCase("Pack/Season Two/{0}.mkv")]
        [TestCase("Pack/Second Season/{0}.mkv")]
        [TestCase("Pack/Series.Title.Season.Two.1080p/{0}.mkv")]
        [TestCase("Pack/Book Two - Earth/{0}.mkv")]
        public void should_match_numbered_files_using_worded_or_titled_season_folders(string pathFormat)
        {
            _series.Seasons = new List<Season>
            {
                new Season { SeasonNumber = 1, Title = "Book One: Water" },
                new Season { SeasonNumber = 2, Title = "Book Two: Earth" }
            };

            var files = Files(
                "Pack/Season One/01.mkv",
                string.Format(pathFormat, "01"),
                string.Format(pathFormat, "02 - Name"),
                string.Format(pathFormat, "Episode 3"));

            var result = Subject.Select(_series, Season(2), files);

            result.Matched.Should().BeTrue();
            result.WantedFiles.Should().BeEquivalentTo(new[] { 1, 2, 3 });
        }

        [Test]
        public void should_match_files_named_only_by_episode_title()
        {
            GivenEpisodeTitle(1, 1, "Pilot");
            GivenEpisodeTitle(2, 1, "The Long Night");
            GivenEpisodeTitle(2, 2, "Winter's Coming & Going");
            GivenEpisodeTitle(2, 3, "Night");

            var files = Files(
                "Pack/Pilot.mkv",
                "Pack/The Long Night.mkv",
                "Pack/Winters Coming and Going 1080p.mkv",
                "Pack/Night.mkv");

            var result = Subject.Select(_series, Season(2), files);

            result.Matched.Should().BeTrue();
            result.WantedFiles.Should().BeEquivalentTo(new[] { 1, 2, 3 });
            result.CoveredEpisodeIds.Should().BeEquivalentTo(Season(2));
        }

        [Test]
        public void should_only_use_titles_from_the_season_folder()
        {
            GivenEpisodeTitle(1, 1, "Homecoming");
            GivenEpisodeTitle(2, 1, "Homecoming");

            var files = Files(
                "Pack/Season 1/Homecoming.mkv",
                "Pack/Season 2/Homecoming.mkv");

            var result = Subject.Select(_series, Season(2), files);

            result.WantedFiles.Should().BeEquivalentTo(new[] { 1 });
        }

        [Test]
        public void should_not_guess_when_episode_titles_are_shared_without_a_season_folder()
        {
            GivenEpisodeTitle(1, 1, "Homecoming");
            GivenEpisodeTitle(2, 1, "Homecoming");

            var result = Subject.Select(_series, Season(2), Files("Pack/Homecoming.mkv"));

            result.Matched.Should().BeFalse();
        }

        [Test]
        public void should_match_files_in_one_folder_by_absolute_episode_number()
        {
            var files = Files(
                "[Group] Series Title (01-09) [1080p]/[Group] Series Title - 03 [1080p].mkv",
                "[Group] Series Title (01-09) [1080p]/[Group] Series Title - 04 [1080p].mkv",
                "[Group] Series Title (01-09) [1080p]/[Group] Series Title - 05 [1080p].mkv",
                "[Group] Series Title (01-09) [1080p]/[Group] Series Title - 06 [1080p].mkv",
                "[Group] Series Title (01-09) [1080p]/[Group] Series Title - 07 [1080p].mkv");

            var result = Subject.Select(_series, Season(2), files);

            result.Matched.Should().BeTrue();
            result.WantedFiles.Should().BeEquivalentTo(new[] { 1, 2, 3 });
            result.CoveredEpisodeIds.Should().BeEquivalentTo(Season(2));
        }

        [TestCase("Pack/05.mkv")]
        [TestCase("Pack/Series.Title.E05.1080p.mkv")]
        public void should_treat_bare_numbers_without_a_season_folder_as_absolute(string path)
        {
            var result = Subject.Select(_series, Season(2), Files(path));

            result.Matched.Should().BeTrue();
            result.CoveredEpisodeIds.Should().BeEquivalentTo(new[] { 5 });
        }

        [Test]
        public void should_not_get_unmatched_files_of_other_seasons()
        {
            var files = Files(
                "Pack/Season 2/Series.S02E01.mkv",
                "Pack/Season 2/Series.S02E02.mkv",
                "Pack/Season 2/bonus.mkv",
                "Pack/Season 3/Series.S03E26.mkv",
                "Pack/Series.S03E27.mkv");

            var result = Subject.Select(_series, Season(2), files);

            result.WantedFiles.Should().BeEquivalentTo(new[] { 0, 1, 2 });
        }

        [Test]
        public void should_tell_when_every_file_is_another_episode()
        {
            var files = Files(
                "Pack/Season 1/Series.S01E01.mkv",
                "Pack/Season 1/Series.S01E26.mkv",
                "Pack/Season 2/Series.S02E01.mkv",
                "Pack/Season 2/Series.S02E02.mkv");

            var result = Subject.Select(_series, Season(3), files);

            result.Matched.Should().BeFalse();
            result.OnlyOtherEpisodes.Should().BeTrue();
        }

        [Test]
        public void should_not_tell_the_wanted_episodes_are_missing_when_a_file_could_be_one()
        {
            var files = Files(
                "Pack/Season 1/Series.S01E01.mkv",
                "Pack/Season 3/bonus.mkv",
                "Pack/extra.mkv");

            var result = Subject.Select(_series, Season(3), files);

            result.Matched.Should().BeFalse();
            result.OnlyOtherEpisodes.Should().BeFalse();
        }
    }
}
