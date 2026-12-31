using System;
using System.Collections.Generic;
using System.Linq;
using NzbDrone.Core.CustomFormats;
using NzbDrone.Core.DataAugmentation.Scene;
using NzbDrone.Core.Download.Clients;
using NzbDrone.Core.Languages;
using NzbDrone.Core.Tv;

namespace NzbDrone.Core.Parser.Model
{
    public class RemoteEpisode
    {
        public ReleaseInfo Release { get; set; }
        public ParsedEpisodeInfo ParsedEpisodeInfo { get; set; }
        public SceneMapping SceneMapping { get; set; }
        public int? MappedSeasonNumber { get; set; }
        public Series Series { get; set; }
        public List<Series> AmbiguousSeries { get; set; } = new List<Series>();
        public List<Episode> Episodes { get; set; }

        /// <summary>
        /// Every episode in the release, set only when <see cref="Episodes"/> was narrowed to the
        /// wanted part of a multi-season pack so only those files are downloaded.
        /// </summary>
        public List<Episode> PackEpisodes { get; set; }
        public bool IsPartialPack => PackEpisodes != null;

        /// <summary>
        /// Set on a multi-season or full-season torrent that is downloaded whole (every episode is wanted, or none),
        /// so only its OVAs, openings and other extras are turned off.
        /// </summary>
        public bool SkipPackExtras { get; set; }

        /// <summary>
        /// Set when the episodes are taken from a pack that is still in the download client and that Sonarr was done with.
        /// </summary>
        public DateTime? ExistingPackSince { get; set; }
        public bool EpisodeRequested { get; set; }
        public bool DownloadAllowed { get; set; }
        public TorrentSeedConfiguration SeedConfiguration { get; set; }
        public List<CustomFormat> CustomFormats { get; set; }
        public int CustomFormatScore { get; set; }
        public SeriesMatchType SeriesMatchType { get; set; }
        public List<Language> Languages { get; set; }
        public ReleaseSourceType ReleaseSource { get; set; }

        public RemoteEpisode()
        {
            Episodes = new List<Episode>();
            CustomFormats = new List<CustomFormat>();
            Languages = new List<Language>();
        }

        public bool IsRecentEpisode()
        {
            return Episodes.Any(e => e.AirDateUtc >= DateTime.UtcNow.Date.AddDays(-14));
        }

        public override string ToString()
        {
            return Release.Title;
        }
    }

    public enum ReleaseSourceType
    {
        Unknown = 0,
        Rss = 1,
        Search = 2,
        UserInvokedSearch = 3,
        InteractiveSearch = 4,
        ReleasePush = 5
    }
}
