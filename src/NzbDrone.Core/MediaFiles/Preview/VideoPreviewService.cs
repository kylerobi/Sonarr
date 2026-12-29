using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NLog;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Disk;
using NzbDrone.Common.EnvironmentInfo;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.MediaFiles.MediaInfo;

namespace NzbDrone.Core.MediaFiles.Preview
{
    public interface IVideoPreviewService
    {
        VideoPreview GetPreview(string path);
        string GetPlaylist(string path, Func<int, string> getSegmentUrl);
        Task<byte[]> GetSegment(string path, int index, CancellationToken cancellationToken);
    }

    // Browsers can't play most video files as they are, so a preview is converted to a small H.264 video.
    // Every segment is made when the player asks for it, so jumping ahead doesn't convert what was skipped,
    // and nothing is written to disk or left running when the preview is closed.
    public class VideoPreviewService : IVideoPreviewService
    {
        private const int MaximumConversions = 2;

        // The files come from strangers. Only real video formats are opened, never playlists that can point to other files or addresses.
        private const string AllowedFormats = "matroska,mov,avi,mpegts,mpeg,mpegvideo,asf,flv,ogg,rm,wtv,nuv,nsv,pva,dv,ty,m4v,h263,h264,hevc,vc1,vivo";

        // These files have no index, so ffmpeg can land seconds too late
        private const double TransportStreamMargin = 10;

        private const string ScaleFilter = @"scale=w='2*trunc(oh*dar/2)':h='2*trunc(min(480,ih)/2)',setsar=1";
        private const string ToneMapFilter = "zscale=t=linear:npl=100,format=gbrpf32le,zscale=p=bt709,tonemap=hable:desat=0,zscale=t=bt709:m=bt709:r=tv";

        private static readonly TimeSpan ConversionTimeout = TimeSpan.FromMinutes(1);
        private static readonly HashSet<string> UnsupportedExtensions = new([".img", ".iso", ".vob", ".m3u", ".strm", ".asx", ".wpl", ".ifo", ".nrg", ".bin"], StringComparer.OrdinalIgnoreCase);
        private static readonly string[] HdrTransferFunctions = ["smpte2084", "arib-std-b67"];

        private readonly IDiskProvider _diskProvider;
        private readonly IVideoFileInfoReader _videoFileInfoReader;
        private readonly ICached<VideoPreview> _previews;
        private readonly SemaphoreSlim _conversions = new(MaximumConversions);
        private readonly Logger _logger;

        public VideoPreviewService(IDiskProvider diskProvider, IVideoFileInfoReader videoFileInfoReader, ICacheManager cacheManager, Logger logger)
        {
            _diskProvider = diskProvider;
            _videoFileInfoReader = videoFileInfoReader;
            _previews = cacheManager.GetCache<VideoPreview>(GetType());
            _logger = logger;
        }

        public VideoPreview GetPreview(string path)
        {
            ValidatePath(path);

            if (FindFFmpeg() == null)
            {
                throw new VideoPreviewException("ffmpeg is needed for previews and isn't installed");
            }

            // Size and time are part of the key, the file may still be downloading
            var key = $"{path}|{_diskProvider.GetFileSize(path)}|{_diskProvider.FileGetLastWrite(path).Ticks}";
            var preview = _previews.Find(key);

            if (preview != null)
            {
                return preview;
            }

            var mediaInfo = _videoFileInfoReader.GetMediaInfo(path);

            if (mediaInfo == null || mediaInfo.VideoFormat.IsNullOrWhiteSpace() || mediaInfo.RunTime <= TimeSpan.Zero)
            {
                throw new VideoPreviewException("This file can't be read as a video. It may be damaged or not fully downloaded");
            }

            preview = new VideoPreview(mediaInfo.RunTime,
                HdrTransferFunctions.Contains(mediaInfo.VideoTransferCharacteristics),
                mediaInfo.ContainerFormat?.StartsWith("mpeg") ?? false);

            _previews.ClearExpired();
            _previews.Set(key, preview, TimeSpan.FromHours(1));

            return preview;
        }

        public string GetPlaylist(string path, Func<int, string> getSegmentUrl)
        {
            var preview = GetPreview(path);
            var playlist = new StringBuilder();

            playlist.Append("#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-PLAYLIST-TYPE:VOD\n#EXT-X-MEDIA-SEQUENCE:0\n");
            playlist.Append($"#EXT-X-TARGETDURATION:{VideoPreview.SegmentSeconds + 1}\n");

            for (var i = 0; i < preview.SegmentCount; i++)
            {
                playlist.Append($"#EXTINF:{FormatSeconds(preview.GetSegmentLength(i))},\n{getSegmentUrl(i)}\n");
            }

            playlist.Append("#EXT-X-ENDLIST\n");

            return playlist.ToString();
        }

        public async Task<byte[]> GetSegment(string path, int index, CancellationToken cancellationToken)
        {
            var preview = GetPreview(path);

            if (index < 0 || index >= preview.SegmentCount)
            {
                throw new VideoPreviewException("The preview has no such part");
            }

            await _conversions.WaitAsync(cancellationToken);

            try
            {
                var segment = await Convert(path, preview, index, preview.IsHdr, cancellationToken);

                if (segment.Length == 0 && preview.IsHdr)
                {
                    // Not every ffmpeg has the filters for HDR. Without them the colours are pale, but it plays.
                    segment = await Convert(path, preview, index, false, cancellationToken);
                }

                if (segment.Length == 0)
                {
                    throw new VideoPreviewException("This part of the video can't be played. The file may be damaged or not fully downloaded");
                }

                return segment;
            }
            finally
            {
                _conversions.Release();
            }
        }

        public static List<string> GetArguments(string path, VideoPreview preview, int index, bool toneMap)
        {
            var start = preview.GetSegmentStart(index);
            var margin = preview.IsTransportStream ? Math.Min(TransportStreamMargin, start) : 0;
            var arguments = new List<string>
            {
                "-nostdin", "-hide_banner", "-loglevel", "error",
                "-protocol_whitelist", "file",
                "-format_whitelist", AllowedFormats
            };

            // Seeking to 0 would fail on files cut off before their index
            if (start - margin > 0)
            {
                arguments.AddRange(["-ss", FormatSeconds(start - margin)]);
            }

            arguments.AddRange(["-i", "file:" + path]);

            if (margin > 0)
            {
                arguments.AddRange(["-ss", FormatSeconds(margin)]);
            }

            arguments.AddRange(
            [
                "-t", FormatSeconds(preview.GetSegmentLength(index)),
                "-map", "0:V:0", "-map", "0:a:0?", "-sn", "-dn",
                "-map_metadata", "-1", "-map_chapters", "-1",
                "-vf", $"{ScaleFilter}{(toneMap ? "," + ToneMapFilter : "")},format=yuv420p",
                "-c:v", "libx264", "-preset", "veryfast", "-bf", "0", "-crf", "26", "-maxrate", "2M", "-bufsize", "4M",
                "-c:a", "aac", "-ac", "2", "-ar", "48000", "-b:a", "128k",
                "-output_ts_offset", FormatSeconds(start),
                "-muxdelay", "0", "-muxpreload", "0",
                "-f", "mpegts", "pipe:1"
            ]);

            return arguments;
        }

        private async Task<byte[]> Convert(string path, VideoPreview preview, int index, bool toneMap, CancellationToken cancellationToken)
        {
            var startInfo = new ProcessStartInfo(FindFFmpeg())
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            GetArguments(path, preview, index, toneMap).ForEach(startInfo.ArgumentList.Add);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(ConversionTimeout);

            using var process = new Process { StartInfo = startInfo };
            using var output = new MemoryStream();

            process.Start();

            try
            {
                LowerPriority(process);

                var errors = process.StandardError.ReadToEndAsync(timeout.Token);

                await process.StandardOutput.BaseStream.CopyToAsync(output, timeout.Token);
                await process.WaitForExitAsync(timeout.Token);

                var message = (await errors).Trim();

                if (message.IsNotNullOrWhiteSpace())
                {
                    _logger.Debug("ffmpeg reported a problem in the preview of {0}: {1}", path, message.Length > 1000 ? message[..1000] : message);
                }

                return process.ExitCode == 0 ? output.ToArray() : [];
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.Warn("Preview of {0} took too long to convert", path);
                throw new VideoPreviewException("Converting this part of the video took too long");
            }
            finally
            {
                Kill(process);
            }
        }

        private void ValidatePath(string path)
        {
            if (path.IsNullOrWhiteSpace() || !path.IsPathValid(PathValidationType.CurrentOs))
            {
                throw new VideoPreviewException("The path isn't valid");
            }

            var extension = Path.GetExtension(path);

            if (!MediaFileExtensions.Extensions.Contains(extension) || UnsupportedExtensions.Contains(extension))
            {
                throw new VideoPreviewException($"Files of this type can't be previewed: {extension}");
            }

            if (!_diskProvider.FileExists(path))
            {
                throw new VideoPreviewException("The file no longer exists");
            }
        }

        private string FindFFmpeg()
        {
            var name = OsInfo.IsWindows ? "ffmpeg.exe" : "ffmpeg";
            var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);

            return folders.Prepend(AppDomain.CurrentDomain.BaseDirectory)
                .Select(folder => Path.Combine(folder, name))
                .FirstOrDefault(_diskProvider.FileExists);
        }

        private static void LowerPriority(Process process)
        {
            try
            {
                process.PriorityClass = ProcessPriorityClass.BelowNormal;
            }
            catch (Exception)
            {
                // Already finished, or not allowed. It works without.
            }
        }

        private static void Kill(Process process)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill();
                }
            }
            catch (InvalidOperationException)
            {
                // Finished in the meantime
            }
        }

        private static string FormatSeconds(double seconds)
        {
            return seconds.ToString("0.###", CultureInfo.InvariantCulture);
        }
    }
}
