using System.Linq;
using NLog;
using NzbDrone.Core.Download;
using NzbDrone.Core.Download.PartialPacks;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Tv;

namespace NzbDrone.Core.MediaFiles.EpisodeImport.Specifications
{
    public class MultiSeasonPackSpecification : IImportDecisionEngineSpecification
    {
        private readonly IPackNumberingService _packNumberingService;
        private readonly Logger _logger;

        public MultiSeasonPackSpecification(IPackNumberingService packNumberingService, Logger logger)
        {
            _packNumberingService = packNumberingService;
            _logger = logger;
        }

        public ImportSpecDecision IsSatisfiedBy(LocalEpisode localEpisode, DownloadClientItem downloadClientItem)
        {
            if (localEpisode.ExistingFile)
            {
                return ImportSpecDecision.Accept();
            }

            var isMultiSeasonPack = (localEpisode.DownloadClientEpisodeInfo?.IsMultiSeason ?? false) ||
                                    (localEpisode.FolderEpisodeInfo?.IsMultiSeason ?? false);

            if (!isMultiSeasonPack)
            {
                return ImportSpecDecision.Accept();
            }

            if (!HasOwnSeason(localEpisode.FileEpisodeInfo, localEpisode.Series))
            {
                _logger.Debug("File in multi-season pack has no season number of its own, unable to tell which season it belongs to");

                return ImportSpecDecision.Reject(ImportRejectionReason.MultiSeason, "Unable to determine season of file in multi-season pack. Review file name or manually import");
            }

            if (PackNumberingService.IsAbsoluteOnly(localEpisode.FileEpisodeInfo))
            {
                // Packs often restart absolute numbering each season, so the folder is the only hint of which season the file belongs to
                var folderSeason = PackNumberingService.GetFolderSeason(localEpisode.Path);

                if (folderSeason.HasValue && !localEpisode.Episodes.All(e => e.SeasonNumber == folderSeason || e.SceneSeasonNumber == folderSeason))
                {
                    // The release and TheTVDB can split a show into seasons differently, and then the number is right and the folder isn't
                    if (_packNumberingService.ContinuesAcrossSeasons(localEpisode.Series, localEpisode.Path, downloadClientItem))
                    {
                        _logger.Debug("File in multi-season pack is in a season {0} folder, but the pack's absolute numbering carries on across seasons, using the number", folderSeason);

                        return ImportSpecDecision.Accept();
                    }

                    _logger.Debug("File in multi-season pack is in a season {0} folder, but its absolute episode number maps to a different season", folderSeason);

                    return ImportSpecDecision.Reject(ImportRejectionReason.MultiSeason, "File is in a season {0} folder, but its absolute episode number maps to a different season. Manually import", folderSeason);
                }
            }

            return ImportSpecDecision.Accept();
        }

        private static bool HasOwnSeason(ParsedEpisodeInfo fileEpisodeInfo, Series series)
        {
            if (fileEpisodeInfo == null)
            {
                return false;
            }

            if (fileEpisodeInfo.IsDaily)
            {
                return true;
            }

            if (PackNumberingService.IsAbsoluteOnly(fileEpisodeInfo))
            {
                return series.SeriesType == SeriesTypes.Anime;
            }

            return fileEpisodeInfo.SeasonNumbers.Any() && !fileEpisodeInfo.IsMiniSeries;
        }
    }
}
