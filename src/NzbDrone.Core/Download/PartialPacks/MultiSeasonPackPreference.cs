namespace NzbDrone.Core.Download.PartialPacks
{
    /// <summary>
    /// How multi-season packs rank against single-season releases when only part of the pack is wanted.
    /// </summary>
    public enum MultiSeasonPackPreference
    {
        /// <summary>
        /// A single-season release wins when it's as good as the multi-season pack (same quality, custom format score and protocol).
        /// </summary>
        PreferSeasonReleases = 0,

        /// <summary>
        /// A multi-season pack is only used when no acceptable single-season release is found, whatever its quality.
        /// </summary>
        OnlyWhenNoSeasonRelease = 1,

        /// <summary>
        /// After quality and custom format score, the release that covers the most wanted episodes wins,
        /// whether it's a multi-season pack or not, so a series comes from as few releases as possible.
        /// </summary>
        PreferFewestPacks = 2,

        /// <summary>
        /// After quality and custom format score, a multi-season pack wins over single-season releases, and the
        /// pack that covers the most wanted episodes wins, so a series comes from as few multi-season packs as possible.
        /// </summary>
        PreferMultiSeasonPacks = 3
    }
}
