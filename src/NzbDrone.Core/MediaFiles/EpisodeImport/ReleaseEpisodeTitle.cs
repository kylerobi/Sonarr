using System.Linq;
using System.Text.RegularExpressions;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.Parser.Model;

namespace NzbDrone.Core.MediaFiles.EpisodeImport
{
    // Compares the episode title in a release name with the titles on TheTVDB
    public static class ReleaseEpisodeTitle
    {
        // Titles like "Episode 4" or "Chapter 12" follow the numbering, they say nothing about the content
        private static readonly Regex GenericTitleRegex = new Regex(@"^(?:the\s)?(?:episode|chapter|part|folge|episodio|capitulo|chapitre|day|week|round|tba|tbd|pilot|finale|special)?s?\s?(?:\d+|[ivx]+|one|two|three|four|five|six|seven|eight|nine|ten)?$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // The first thing after the episode title in a release name
        private static readonly Regex EndOfTitleRegex = new Regex(@"(?:^|[-_. \[\(]+)(?:(?:480|540|576|720|1080|2160|4320)[pi]\b|(?:WEB|WEBRip|WEBDL|BluRay|Blu-Ray|BDRip|BRRip|BDMux|DVD|DVDRip|HDTV|PDTV|SDTV|UHD|REMUX|HYBRID|PROPER|REPACK\d?|RERIP|REAL|INTERNAL|UNCENSORED|UNRATED|EXTENDED|MULTI|DUAL|AMZN|NF|DSNP|HMAX|MAX|HULU|ATVP|PCOK|PMTP|CR|iP|ITV|STAN|CC|HBO|SHO|DV|HDR\d*|SDR|HEVC|AVC|x26[45]|h[. ]?26[45]|AAC|DDP?\d?|AC3|E-?AC-?3|FLAC|OPUS|10bit)\b)|[\[\{]",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex EmbeddedNumberRegex = new Regex(@"^.*?\bS\d{1,4}[-_. ]?E\d{1,4}\b[-_. ]*",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // The clean episode title in a release of a single episode, empty when there's none
        public static string FromRelease(ParsedEpisodeInfo info)
        {
            if (info == null || info.FullSeason || info.ReleaseTokens.IsNullOrWhiteSpace() || info.ReleaseTokens == info.ReleaseTitle)
            {
                return string.Empty;
            }

            // The tokens can start with the episode number itself
            return Clean(CutEnd(EmbeddedNumberRegex.Replace(info.ReleaseTokens, string.Empty)));
        }

        // The clean episode title in the title tag of a video file, empty when there's none
        public static string FromEmbeddedTitle(string title)
        {
            return title.IsNullOrWhiteSpace() ? string.Empty : Clean(CutEnd(EmbeddedNumberRegex.Replace(title, string.Empty)));
        }

        public static string Clean(string title)
        {
            if (title.IsNullOrWhiteSpace())
            {
                return string.Empty;
            }

            return new string(title.Replace("&", "and").RemoveDiacritics().Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        }

        public static bool IsGeneric(string title)
        {
            return Clean(title).Length < 4 || GenericTitleRegex.IsMatch(Parser.Parser.NormalizeEpisodeTitle(title));
        }

        private static string CutEnd(string text)
        {
            var end = EndOfTitleRegex.Match(text);

            return end.Success ? text.Substring(0, end.Index) : text;
        }
    }
}
