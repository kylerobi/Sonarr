namespace NzbDrone.Core.Download.PartialPacks
{
    public enum MultiSeasonPackPreference
    {
        PreferSeasonReleases = 0,

        OnlyWhenNoSeasonRelease = 1,

        PreferFewestPacks = 2,

        PreferMultiSeasonPacks = 3
    }
}
