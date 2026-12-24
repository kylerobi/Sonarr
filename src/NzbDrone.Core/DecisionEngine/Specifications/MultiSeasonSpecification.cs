using NLog;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Parser.Model;

namespace NzbDrone.Core.DecisionEngine.Specifications
{
    public class MultiSeasonSpecification : IDownloadDecisionEngineSpecification
    {
        private readonly IConfigService _configService;
        private readonly Logger _logger;

        public MultiSeasonSpecification(IConfigService configService, Logger logger)
        {
            _configService = configService;
            _logger = logger;
        }

        public SpecificationPriority Priority => SpecificationPriority.Default;
        public RejectionType Type => RejectionType.Permanent;

        public virtual DownloadSpecDecision IsSatisfiedBy(RemoteEpisode subject, ReleaseDecisionInformation information)
        {
            if (subject.ParsedEpisodeInfo.IsMultiSeason)
            {
                if (_configService.PartialMultiSeasonPacks && subject.Release.DownloadProtocol == DownloadProtocol.Torrent)
                {
                    _logger.Debug("Multi-season release {0} allowed, only its wanted episodes are downloaded", subject.Release.Title);
                    return DownloadSpecDecision.Accept();
                }

                _logger.Debug("Multi-season release {0} rejected. Not grabbed automatically", subject.Release.Title);
                return DownloadSpecDecision.Reject(DownloadRejectionReason.MultiSeason, "Multi-season release, not grabbed automatically. Grab it from interactive search to import all seasons");
            }

            return DownloadSpecDecision.Accept();
        }
    }
}
