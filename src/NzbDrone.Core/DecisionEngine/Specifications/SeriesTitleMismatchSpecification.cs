using System;
using System.Linq;
using NLog;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Parser.Model;

namespace NzbDrone.Core.DecisionEngine.Specifications
{
    /// <summary>
    /// A release matched to a series only by an indexer ID can belong to a sequel or spin-off whose title
    /// starts with the series title ("Tokyo Ghoul:re" for "Tokyo Ghoul"). Its season and episode numbers
    /// would then be applied to the wrong series, so it is rejected before it is downloaded.
    /// </summary>
    public class SeriesTitleMismatchSpecification : IDownloadDecisionEngineSpecification
    {
        private readonly Logger _logger;

        public SeriesTitleMismatchSpecification(Logger logger)
        {
            _logger = logger;
        }

        public SpecificationPriority Priority => SpecificationPriority.Default;
        public RejectionType Type => RejectionType.Permanent;

        public DownloadSpecDecision IsSatisfiedBy(RemoteEpisode remoteEpisode, ReleaseDecisionInformation information)
        {
            if (remoteEpisode.SeriesMatchType != SeriesMatchType.Id)
            {
                return DownloadSpecDecision.Accept();
            }

            if (information.SearchCriteria is { InteractiveSearch: true })
            {
                return DownloadSpecDecision.Accept();
            }

            var series = remoteEpisode.Series;
            var parsed = remoteEpisode.ParsedEpisodeInfo;

            if (series == null || parsed == null || string.IsNullOrWhiteSpace(series.CleanTitle))
            {
                return DownloadSpecDecision.Accept();
            }

            var titles = parsed.SeriesTitleInfo?.AllTitles is { Length: > 0 } all
                ? all.Append(parsed.SeriesTitle)
                : new[] { parsed.SeriesTitle };

            var cleanTitles = titles
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Select(t => t.CleanSeriesTitle())
                .Where(t => !string.IsNullOrEmpty(t))
                .Distinct()
                .ToList();

            if (cleanTitles.Empty())
            {
                return DownloadSpecDecision.Accept();
            }

            // Any title that is exactly the series (or its original title) means the release is the series.
            if (cleanTitles.Any(t => t == series.CleanTitle || t == series.CleanOriginalTitle))
            {
                return DownloadSpecDecision.Accept();
            }

            // Only reject the clear sequel / spin-off shape: the title starts with the series title and adds more.
            if (cleanTitles.Any(t => t.Length > series.CleanTitle.Length && t.StartsWith(series.CleanTitle, StringComparison.Ordinal)))
            {
                _logger.Debug("Release title '{0}' extends the series title '{1}', so it is probably a different series matched by ID.", parsed.SeriesTitle, series.Title);

                return DownloadSpecDecision.Reject(DownloadRejectionReason.SeriesTitleMismatch, "Release title '{0}' looks like a different series than '{1}' (matched by ID only)", parsed.SeriesTitle, series.Title);
            }

            return DownloadSpecDecision.Accept();
        }
    }
}
