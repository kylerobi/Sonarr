using System.Collections.Generic;
using NzbDrone.Core.Datastore;
using NzbDrone.Core.Messaging.Events;

namespace NzbDrone.Core.Download.PartialPacks
{
    public interface IPackMissingEpisodesRepository : IBasicRepository<PackMissingEpisodes>
    {
        void DeleteForSeriesIds(List<int> seriesIds);
    }

    public class PackMissingEpisodesRepository : BasicRepository<PackMissingEpisodes>, IPackMissingEpisodesRepository
    {
        public PackMissingEpisodesRepository(IMainDatabase database, IEventAggregator eventAggregator)
            : base(database, eventAggregator)
        {
        }

        public void DeleteForSeriesIds(List<int> seriesIds)
        {
            Delete(x => seriesIds.Contains(x.SeriesId));
        }
    }
}
