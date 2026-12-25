using System;
using System.Collections.Generic;
using System.Linq;
using NzbDrone.Core.Messaging.Events;
using NzbDrone.Core.Tv.Events;

namespace NzbDrone.Core.Download.PartialPacks
{
    public interface IPackMissingEpisodesService
    {
        /// <summary>
        /// Episodes the release turned out not to contain, or an empty set.
        /// </summary>
        HashSet<int> Get(int seriesId, string releaseTitle);

        void Add(int seriesId, string releaseTitle, IEnumerable<int> episodeIds);
    }

    // Kept in the database so a release isn't grabbed again for episodes it lacks after a restart.
    // The release can still be grabbed for its other episodes, which a blocklist entry wouldn't allow.
    public class PackMissingEpisodesService : IPackMissingEpisodesService, IHandleAsync<SeriesDeletedEvent>
    {
        private readonly IPackMissingEpisodesRepository _repository;
        private readonly object _lock = new();
        private Dictionary<(int SeriesId, string Title), PackMissingEpisodes> _cache;

        public PackMissingEpisodesService(IPackMissingEpisodesRepository repository)
        {
            _repository = repository;
        }

        public HashSet<int> Get(int seriesId, string releaseTitle)
        {
            if (string.IsNullOrWhiteSpace(releaseTitle))
            {
                return new HashSet<int>();
            }

            lock (_lock)
            {
                return Cache().TryGetValue(Key(seriesId, releaseTitle), out var entry)
                    ? entry.EpisodeIds.ToHashSet()
                    : new HashSet<int>();
            }
        }

        public void Add(int seriesId, string releaseTitle, IEnumerable<int> episodeIds)
        {
            if (string.IsNullOrWhiteSpace(releaseTitle))
            {
                return;
            }

            var ids = episodeIds.ToHashSet();

            lock (_lock)
            {
                var cache = Cache();

                if (cache.TryGetValue(Key(seriesId, releaseTitle), out var entry))
                {
                    if (ids.IsSubsetOf(entry.EpisodeIds))
                    {
                        return;
                    }

                    entry.EpisodeIds = entry.EpisodeIds.Union(ids).ToList();
                    entry.Date = DateTime.UtcNow;
                    _repository.Update(entry);

                    return;
                }

                entry = _repository.Insert(new PackMissingEpisodes
                {
                    SeriesId = seriesId,
                    ReleaseTitle = releaseTitle,
                    EpisodeIds = ids.ToList(),
                    Date = DateTime.UtcNow
                });

                cache[Key(seriesId, releaseTitle)] = entry;
            }
        }

        public void HandleAsync(SeriesDeletedEvent message)
        {
            var seriesIds = message.Series.Select(s => s.Id).ToList();

            lock (_lock)
            {
                _repository.DeleteForSeriesIds(seriesIds);
                _cache = null;
            }
        }

        private Dictionary<(int SeriesId, string Title), PackMissingEpisodes> Cache()
        {
            return _cache ??= _repository.All()
                                         .GroupBy(e => Key(e.SeriesId, e.ReleaseTitle))
                                         .ToDictionary(g => g.Key, g => g.Last());
        }

        private static (int SeriesId, string Title) Key(int seriesId, string releaseTitle)
        {
            return (seriesId, releaseTitle.ToLowerInvariant());
        }
    }
}
