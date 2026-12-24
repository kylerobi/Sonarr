using System;
using System.Collections.Generic;
using NzbDrone.Core.Datastore;

namespace NzbDrone.Core.Download.PartialPacks
{
    public class PackMissingEpisodes : ModelBase
    {
        public int SeriesId { get; set; }
        public string ReleaseTitle { get; set; }
        public List<int> EpisodeIds { get; set; }
        public DateTime Date { get; set; }
    }
}
