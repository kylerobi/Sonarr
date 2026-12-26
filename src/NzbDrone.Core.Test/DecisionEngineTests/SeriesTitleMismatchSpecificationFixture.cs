using FluentAssertions;
using NUnit.Framework;
using NzbDrone.Core.DecisionEngine;
using NzbDrone.Core.DecisionEngine.Specifications;
using NzbDrone.Core.IndexerSearch.Definitions;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Test.Framework;
using NzbDrone.Core.Tv;

namespace NzbDrone.Core.Test.DecisionEngineTests
{
    [TestFixture]
    public class SeriesTitleMismatchSpecificationFixture : CoreTest<SeriesTitleMismatchSpecification>
    {
        private RemoteEpisode GivenRelease(string seriesTitle, SeriesMatchType matchType, params string[] allTitles)
        {
            return new RemoteEpisode
            {
                Series = new Series { Title = "Tokyo Ghoul", CleanTitle = "Tokyo Ghoul".CleanSeriesTitle(), OriginalTitle = "Tokyo Ghoul", CleanOriginalTitle = "Tokyo Ghoul".CleanSeriesTitle() },
                SeriesMatchType = matchType,
                ParsedEpisodeInfo = new ParsedEpisodeInfo
                {
                    SeriesTitle = seriesTitle,
                    SeriesTitleInfo = new SeriesTitleInfo { AllTitles = allTitles }
                }
            };
        }

        [Test]
        public void should_reject_spin_off_title_matched_by_id()
        {
            var remote = GivenRelease("Tokyo Ghoul:re | Tokyo Ghoul Re", SeriesMatchType.Id, "Tokyo Ghoul:re", "Tokyo Ghoul Re");

            var decision = Subject.IsSatisfiedBy(remote, new ReleaseDecisionInformation(false, null));

            decision.Accepted.Should().BeFalse();
            decision.Reason.Should().Be(DownloadRejectionReason.SeriesTitleMismatch);
        }

        [Test]
        public void should_accept_when_one_of_the_titles_is_the_series()
        {
            var remote = GivenRelease("Tokyo Ghoul | Tokyo Ghoul Re", SeriesMatchType.Id, "Tokyo Ghoul", "Tokyo Ghoul Re");

            Subject.IsSatisfiedBy(remote, new ReleaseDecisionInformation(false, null)).Accepted.Should().BeTrue();
        }

        [Test]
        public void should_accept_foreign_title_matched_by_id()
        {
            var remote = GivenRelease("Tokyo Gurru", SeriesMatchType.Id, "Tokyo Gurru");

            Subject.IsSatisfiedBy(remote, new ReleaseDecisionInformation(false, null)).Accepted.Should().BeTrue();
        }

        [Test]
        public void should_accept_when_matched_by_title()
        {
            var remote = GivenRelease("Tokyo Ghoul Re", SeriesMatchType.Title, "Tokyo Ghoul Re");

            Subject.IsSatisfiedBy(remote, new ReleaseDecisionInformation(false, null)).Accepted.Should().BeTrue();
        }

        [Test]
        public void should_accept_in_interactive_search()
        {
            var remote = GivenRelease("Tokyo Ghoul Re", SeriesMatchType.Id, "Tokyo Ghoul Re");
            var criteria = new SeasonSearchCriteria { InteractiveSearch = true };

            Subject.IsSatisfiedBy(remote, new ReleaseDecisionInformation(false, criteria)).Accepted.Should().BeTrue();
        }
    }
}
