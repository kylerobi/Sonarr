using System;
using NzbDrone.Core.Parser.Model;

namespace NzbDrone.Core.Download.PartialPacks
{
    public static class EpisodeRangeExtensions
    {
        // A single file can hold a few episodes, more than that is a pack
        private const int MostEpisodesInOneFile = 3;

        /// <summary>
        /// True for a pack that is named after its first and last episode instead of its season: "Show - 080 ~ 500" or "Show S01E01-E12".
        /// </summary>
        public static bool IsEpisodeRangePack(this ParsedEpisodeInfo parsedEpisodeInfo)
        {
            return parsedEpisodeInfo is { FullSeason: false } &&
                   Math.Max(parsedEpisodeInfo.EpisodeNumbers.Length, parsedEpisodeInfo.AbsoluteEpisodeNumbers.Length) > MostEpisodesInOneFile;
        }
    }
}
