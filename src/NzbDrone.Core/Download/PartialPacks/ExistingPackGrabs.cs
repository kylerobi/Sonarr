using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.History;

namespace NzbDrone.Core.Download.PartialPacks
{
    /// <summary>
    /// Grabs of episodes from a pack that was already in the download client and that Sonarr was done with.
    /// </summary>
    public static class ExistingPackGrabs
    {
        // In the history of such a grab: when it started. Earlier grabs of the same download are over, whether or not everything was imported.
        public const string SinceKey = "existingPackSince";

        public static DateTime? GetSince(EpisodeHistory history)
        {
            return DateTime.TryParse(history.Data.GetValueOrDefault(SinceKey), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var since)
                ? since.ToUniversalTime()
                : null;
        }

        /// <summary>
        /// Leaves out the grabs from before the last time more was taken from the pack, so only what it was taken for is expected and imported.
        /// </summary>
        public static List<EpisodeHistory> WithoutEarlierGrabs(IEnumerable<EpisodeHistory> historyItems)
        {
            var items = historyItems.ToList();
            var since = items.Where(h => h.EventType == EpisodeHistoryEventType.Grabbed).Max(GetSince);

            return since == null
                ? items
                : items.Where(h => h.EventType != EpisodeHistoryEventType.Grabbed || h.Date >= since.Value).ToList();
        }
    }
}
