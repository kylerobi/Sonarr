using NzbDrone.Core.Configuration;
using NzbDrone.Core.Download.PartialPacks;
using Sonarr.Http.REST;

namespace Sonarr.Api.V3.Config
{
    public class DownloadClientConfigResource : RestResource
    {
        public string DownloadClientWorkingFolders { get; set; }

        public bool EnableCompletedDownloadHandling { get; set; }
        public bool AutoRedownloadFailed { get; set; }
        public bool AutoRedownloadFailedFromInteractiveSearch { get; set; }
        public bool PartialMultiSeasonPacks { get; set; }
        public MultiSeasonPackPreference MultiSeasonPackPreference { get; set; }
        public bool ReuseMultiSeasonPacks { get; set; }
        public bool StopStartedDuplicateFiles { get; set; }
        public bool PreferMultiSeasonPacksOverQuality { get; set; }
        public bool PreferSeasonPacksOverQuality { get; set; }
        public bool SearchSeasonForSingleEpisode { get; set; }
    }

    public static class DownloadClientConfigResourceMapper
    {
        public static DownloadClientConfigResource ToResource(IConfigService model)
        {
            return new DownloadClientConfigResource
            {
                DownloadClientWorkingFolders = model.DownloadClientWorkingFolders,

                EnableCompletedDownloadHandling = model.EnableCompletedDownloadHandling,
                AutoRedownloadFailed = model.AutoRedownloadFailed,
                AutoRedownloadFailedFromInteractiveSearch = model.AutoRedownloadFailedFromInteractiveSearch,
                PartialMultiSeasonPacks = model.PartialMultiSeasonPacks,
                MultiSeasonPackPreference = model.MultiSeasonPackPreference,
                ReuseMultiSeasonPacks = model.ReuseMultiSeasonPacks,
                StopStartedDuplicateFiles = model.StopStartedDuplicateFiles,
                PreferMultiSeasonPacksOverQuality = model.PreferMultiSeasonPacksOverQuality,
                PreferSeasonPacksOverQuality = model.PreferSeasonPacksOverQuality,
                SearchSeasonForSingleEpisode = model.SearchSeasonForSingleEpisode
            };
        }
    }
}
