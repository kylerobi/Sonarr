using System;
using System.Collections.Generic;
using System.Linq;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Download.PartialPacks;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Parser.Model;
using NzbDrone.Core.Profiles.Delay;
using NzbDrone.Core.Qualities;
using NzbDrone.Core.Tv;

namespace NzbDrone.Core.DecisionEngine
{
    public class DownloadDecisionComparer : IComparer<DownloadDecision>
    {
        private readonly IConfigService _configService;
        private readonly IDelayProfileService _delayProfileService;

        public delegate int CompareDelegate(DownloadDecision x, DownloadDecision y);
        public delegate int CompareDelegate<TSubject, TValue>(DownloadDecision x, DownloadDecision y);

        public DownloadDecisionComparer(IConfigService configService, IDelayProfileService delayProfileService)
        {
            _configService = configService;
            _delayProfileService = delayProfileService;
        }

        public int Compare(DownloadDecision x, DownloadDecision y)
        {
            var packPreference = _configService.PartialMultiSeasonPacks
                ? _configService.MultiSeasonPackPreference
                : MultiSeasonPackPreference.PreferSeasonReleases;

            var comparers = new List<CompareDelegate>();

            if (packPreference == MultiSeasonPackPreference.OnlyWhenNoSeasonRelease)
            {
                comparers.Add(CompareNotMultiSeason);
            }

            var packComparer = packPreference switch
            {
                MultiSeasonPackPreference.PreferFewestPacks => CompareWantedEpisodesCovered,
                MultiSeasonPackPreference.PreferMultiSeasonPacks => CompareMultiSeasonFirst,
                _ => (CompareDelegate)null
            };

            // Packs can rank above quality, among releases the quality profile allows
            var packsOverQuality = packComparer != null && _configService.PreferMultiSeasonPacksOverQuality;

            if (packsOverQuality)
            {
                comparers.Add(packComparer);
            }

            // Season packs can rank above quality too, so single episodes don't win on quality alone
            if (_configService.PreferSeasonPacksOverQuality)
            {
                comparers.Add(CompareSeasonPackFirst);
            }

            comparers.Add(CompareQuality);
            comparers.Add(CompareCustomFormatScore);

            if (packComparer != null && !packsOverQuality)
            {
                comparers.Add(packComparer);
            }

            comparers.AddRange(new List<CompareDelegate>
            {
                CompareProtocol,
                CompareWholeRelease,
                CompareEpisodeCount,
                CompareEpisodeNumber,
                CompareIndexerPriority,
                ComparePeersIfTorrent,
                CompareAgeIfUsenet,
                CompareSize
            });

            return comparers.Select(comparer => comparer(x, y)).FirstOrDefault(result => result != 0);
        }

        private int CompareBy<TSubject, TValue>(TSubject left, TSubject right, Func<TSubject, TValue> funcValue)
            where TValue : IComparable<TValue>
        {
            var leftValue = funcValue(left);
            var rightValue = funcValue(right);

            return leftValue.CompareTo(rightValue);
        }

        private int CompareByReverse<TSubject, TValue>(TSubject left, TSubject right, Func<TSubject, TValue> funcValue)
            where TValue : IComparable<TValue>
        {
            return CompareBy(left, right, funcValue) * -1;
        }

        private int CompareAll(params int[] comparers)
        {
            return comparers.Select(comparer => comparer).FirstOrDefault(result => result != 0);
        }

        private int CompareIndexerPriority(DownloadDecision x, DownloadDecision y)
        {
            return CompareByReverse(x.RemoteEpisode.Release, y.RemoteEpisode.Release, release => release.IndexerPriority);
        }

        private int CompareQuality(DownloadDecision x, DownloadDecision y)
        {
            if (_configService.DownloadPropersAndRepacks == ProperDownloadTypes.DoNotPrefer)
            {
                return CompareBy(x.RemoteEpisode, y.RemoteEpisode, remoteEpisode => remoteEpisode.Series.QualityProfile.Value.GetIndex(remoteEpisode.ParsedEpisodeInfo.Quality.Quality));
            }

            return CompareAll(
                CompareBy(x.RemoteEpisode, y.RemoteEpisode, remoteEpisode => remoteEpisode.Series.QualityProfile.Value.GetIndex(remoteEpisode.ParsedEpisodeInfo.Quality.Quality)),
                CompareBy(x.RemoteEpisode, y.RemoteEpisode, remoteEpisode => remoteEpisode.ParsedEpisodeInfo.Quality.Revision));
        }

        private int CompareCustomFormatScore(DownloadDecision x, DownloadDecision y)
        {
            return CompareBy(x.RemoteEpisode, y.RemoteEpisode, remoteMovie => remoteMovie.CustomFormatScore);
        }

        private int CompareProtocol(DownloadDecision x, DownloadDecision y)
        {
            var result = CompareBy(x.RemoteEpisode, y.RemoteEpisode, remoteEpisode =>
            {
                var delayProfile = _delayProfileService.BestForTags(remoteEpisode.Series.Tags);
                var downloadProtocol = remoteEpisode.Release.DownloadProtocol;
                return downloadProtocol == delayProfile.PreferredProtocol;
            });

            return result;
        }

        private int CompareWholeRelease(DownloadDecision x, DownloadDecision y)
        {
            // Prefer a release that is wanted as a whole over a pack only part of which is wanted
            return CompareBy(x.RemoteEpisode, y.RemoteEpisode, remoteEpisode => !remoteEpisode.IsPartialPack);
        }

        private int CompareNotMultiSeason(DownloadDecision x, DownloadDecision y)
        {
            // Multi-season packs only when no single-season release is acceptable
            return CompareBy(x.RemoteEpisode, y.RemoteEpisode, remoteEpisode => !remoteEpisode.ParsedEpisodeInfo.IsMultiSeason);
        }

        private int CompareWantedEpisodesCovered(DownloadDecision x, DownloadDecision y)
        {
            // Only between multi-season packs and other releases, so ordinary releases keep Sonarr's usual order
            if (!x.RemoteEpisode.ParsedEpisodeInfo.IsMultiSeason && !y.RemoteEpisode.ParsedEpisodeInfo.IsMultiSeason)
            {
                return 0;
            }

            // A "Complete Series" pack of a show that's still running may stop seasons short, so it isn't counted as covering more
            if (HasUnknownSeasons(x.RemoteEpisode) || HasUnknownSeasons(y.RemoteEpisode))
            {
                return 0;
            }

            // Episodes of a partial pack are the wanted ones, so more means fewer downloads for the series
            return CompareBy(x.RemoteEpisode, y.RemoteEpisode, remoteEpisode => remoteEpisode.Episodes.Count);
        }

        private static bool HasUnknownSeasons(RemoteEpisode remoteEpisode)
        {
            return remoteEpisode.ParsedEpisodeInfo.IsCompleteSeries &&
                   remoteEpisode.ParsedEpisodeInfo.SeasonNumbers.Count < 2 &&
                   remoteEpisode.Series?.Status != SeriesStatusType.Ended;
        }

        private int CompareMultiSeasonFirst(DownloadDecision x, DownloadDecision y)
        {
            var multiSeason = CompareBy(x.RemoteEpisode, y.RemoteEpisode, remoteEpisode => remoteEpisode.ParsedEpisodeInfo.IsMultiSeason && !HasUnknownSeasons(remoteEpisode));

            if (multiSeason != 0 || !x.RemoteEpisode.ParsedEpisodeInfo.IsMultiSeason || HasUnknownSeasons(x.RemoteEpisode) || HasUnknownSeasons(y.RemoteEpisode))
            {
                return multiSeason;
            }

            // Episodes of a partial pack are the wanted ones, so more means fewer packs for the series
            return CompareBy(x.RemoteEpisode, y.RemoteEpisode, remoteEpisode => remoteEpisode.Episodes.Count);
        }

        private int CompareSeasonPackFirst(DownloadDecision x, DownloadDecision y)
        {
            return CompareBy(x.RemoteEpisode, y.RemoteEpisode, remoteEpisode => remoteEpisode.ParsedEpisodeInfo.FullSeason);
        }

        private int CompareEpisodeCount(DownloadDecision x, DownloadDecision y)
        {
            var seasonPackCompare = CompareBy(x.RemoteEpisode,
                y.RemoteEpisode,
                remoteEpisode => remoteEpisode.ParsedEpisodeInfo.FullSeason);

            if (seasonPackCompare != 0)
            {
                return seasonPackCompare;
            }

            if (x.RemoteEpisode.Series.SeriesType == SeriesTypes.Anime &&
                y.RemoteEpisode.Series.SeriesType == SeriesTypes.Anime)
            {
                return CompareBy(x.RemoteEpisode, y.RemoteEpisode, remoteEpisode => remoteEpisode.Episodes.Count);
            }

            return CompareByReverse(x.RemoteEpisode, y.RemoteEpisode, remoteEpisode => remoteEpisode.Episodes.Count);
        }

        private int CompareEpisodeNumber(DownloadDecision x, DownloadDecision y)
        {
            return CompareByReverse(x.RemoteEpisode, y.RemoteEpisode, remoteEpisode => remoteEpisode.Episodes.Select(e => e.EpisodeNumber).MinOrDefault());
        }

        private int ComparePeersIfTorrent(DownloadDecision x, DownloadDecision y)
        {
            // Different protocols should get caught when checking the preferred protocol,
            // since we're dealing with the same series in our comparisons
            if (x.RemoteEpisode.Release.DownloadProtocol != DownloadProtocol.Torrent ||
                y.RemoteEpisode.Release.DownloadProtocol != DownloadProtocol.Torrent)
            {
                return 0;
            }

            return CompareAll(
                CompareBy(x.RemoteEpisode, y.RemoteEpisode, remoteEpisode =>
                {
                    var seeders = TorrentInfo.GetSeeders(remoteEpisode.Release);

                    return seeders.HasValue && seeders.Value > 0 ? Math.Round(Math.Log10(seeders.Value)) : 0;
                }),
                CompareBy(x.RemoteEpisode, y.RemoteEpisode, remoteEpisode =>
                {
                    var peers = TorrentInfo.GetPeers(remoteEpisode.Release);

                    return peers.HasValue && peers.Value > 0 ? Math.Round(Math.Log10(peers.Value)) : 0;
                }));
        }

        private int CompareAgeIfUsenet(DownloadDecision x, DownloadDecision y)
        {
            if (x.RemoteEpisode.Release.DownloadProtocol != DownloadProtocol.Usenet ||
                y.RemoteEpisode.Release.DownloadProtocol != DownloadProtocol.Usenet)
            {
                return 0;
            }

            return CompareBy(x.RemoteEpisode, y.RemoteEpisode, remoteEpisode =>
            {
                var ageHours = remoteEpisode.Release.AgeHours;
                var age = remoteEpisode.Release.Age;

                if (ageHours < 1)
                {
                    return 1000;
                }

                if (ageHours <= 24)
                {
                    return 100;
                }

                if (age <= 7)
                {
                    return 10;
                }

                return Math.Round(Math.Log10(age)) * -1;
            });
        }

        private int CompareSize(DownloadDecision x, DownloadDecision y)
        {
            var sizeCompare =  CompareBy(x.RemoteEpisode, y.RemoteEpisode, remoteEpisode =>
            {
                var qualityProfile = remoteEpisode.Series.QualityProfile.Value;
                var qualityIndex = qualityProfile.GetIndex(remoteEpisode.ParsedEpisodeInfo.Quality.Quality, true);
                var qualityOrGroup = qualityProfile.Items[qualityIndex.Index];
                var item = qualityOrGroup.Quality == null ? qualityOrGroup.Items[qualityIndex.GroupIndex] : qualityOrGroup;
                var preferredSize = item.PreferredSize;
                var runtime = GetRuntime(remoteEpisode);

                // If no value for preferred it means unlimited so fallback to sort largest is best
                if (preferredSize.HasValue && runtime > 0)
                {
                    var preferredReleaseSize = runtime * preferredSize.Value.Megabytes();

                    // Calculate closest to the preferred size
                    return Math.Abs((remoteEpisode.Release.Size - preferredReleaseSize).Round(200.Megabytes())) * (-1);
                }
                else
                {
                    return remoteEpisode.Release.Size.Round(200.Megabytes());
                }
            });

            return sizeCompare;
        }

        private static int GetRuntime(RemoteEpisode remoteEpisode)
        {
            if (remoteEpisode.Episodes.Count == 0)
            {
                return remoteEpisode.Series.Runtime;
            }

            return remoteEpisode.Episodes.Sum(episode => episode.Runtime > 0 ? episode.Runtime : remoteEpisode.Series.Runtime);
        }
    }
}
