using System;
using System.Collections.Generic;
using NzbDrone.Core.Datastore;

namespace NzbDrone.Core.Download.PartialPacks
{
    /// <summary>
    /// Episodes a multi-season release was grabbed for but turned out not to contain.
    /// </summary>
    public class PackMissingEpisodes : ModelBase
    {
        public int SeriesId { get; set; }
        public string ReleaseTitle { get; set; }
        public List<int> EpisodeIds { get; set; }
        public DateTime Date { get; set; }
    }
}
