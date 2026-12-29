using System;
using System.IO;
using System.Linq;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Disk;
using NzbDrone.Core.MediaFiles.MediaInfo;
using NzbDrone.Core.MediaFiles.Preview;
using NzbDrone.Core.Test.Framework;
using NzbDrone.Test.Common;

namespace NzbDrone.Core.Test.MediaFiles.Preview
{
    [TestFixture]
    public class VideoPreviewServiceFixture : CoreTest<VideoPreviewService>
    {
        private readonly string _path = @"C:\Downloads\Series.Title.S01E01.mkv".AsOsAgnostic();
        private MediaInfoModel _mediaInfo;

        [SetUp]
        public void Setup()
        {
            _mediaInfo = new MediaInfoModel { VideoFormat = "hevc", RunTime = TimeSpan.FromSeconds(20) };

            Mocker.GetMock<IDiskProvider>()
                  .Setup(s => s.FileExists(It.IsAny<string>()))
                  .Returns(true);

            Mocker.GetMock<IVideoFileInfoReader>()
                  .Setup(s => s.GetMediaInfo(It.IsAny<string>()))
                  .Returns(() => _mediaInfo);
        }

        [TestCase(0.5, 1)]
        [TestCase(6, 1)]
        [TestCase(6.9, 1)]
        [TestCase(7.1, 2)]
        [TestCase(12, 2)]
        [TestCase(20, 4)]
        [TestCase(1500, 250)]
        public void should_cover_the_whole_run_time(double seconds, int count)
        {
            var preview = new VideoPreview(TimeSpan.FromSeconds(seconds));
            var lengths = Enumerable.Range(0, preview.SegmentCount).Select(preview.GetSegmentLength).ToList();

            preview.SegmentCount.Should().Be(count);
            lengths.Sum().Should().BeApproximately(seconds, 0.001);
            lengths.Should().OnlyContain(l => l > 0 && l <= 7);
        }

        [Test]
        public void should_limit_impossible_run_times()
        {
            new VideoPreview(TimeSpan.FromDays(10000)).SegmentCount.Should().Be(14400);
        }

        [Test]
        public void should_list_every_segment_in_playlist()
        {
            var playlist = Subject.GetPlaylist(_path, i => $"segment-{i}");

            playlist.Split('\n').Where(l => l.StartsWith("segment-")).Should().Equal("segment-0", "segment-1", "segment-2", "segment-3");
            playlist.Should().Contain("#EXTINF:2,\nsegment-3\n#EXT-X-ENDLIST");
        }

        [TestCase(@"C:\Downloads\disc.iso")]
        [TestCase(@"C:\Downloads\link.strm")]
        [TestCase(@"C:\Downloads\list.m3u")]
        [TestCase(@"C:\Downloads\config.xml")]
        [TestCase(@"C:\Downloads\noextension")]
        public void should_refuse_other_files(string path)
        {
            Assert.Throws<VideoPreviewException>(() => Subject.GetPreview(path.AsOsAgnostic()));

            Mocker.GetMock<IVideoFileInfoReader>()
                  .Verify(v => v.GetMediaInfo(It.IsAny<string>()), Times.Never());
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("relative.mkv")]
        [TestCase("http://localhost/video.mkv")]
        public void should_refuse_invalid_paths(string path)
        {
            Assert.Throws<VideoPreviewException>(() => Subject.GetPreview(path));
        }

        [Test]
        public void should_explain_missing_file()
        {
            Mocker.GetMock<IDiskProvider>()
                  .Setup(s => s.FileExists(_path))
                  .Returns(false);

            Assert.Throws<VideoPreviewException>(() => Subject.GetPreview(_path)).Message.Should().Contain("no longer exists");
        }

        [Test]
        public void should_explain_missing_ffmpeg()
        {
            Mocker.GetMock<IDiskProvider>()
                  .Setup(s => s.FileExists(It.Is<string>(p => Path.GetFileNameWithoutExtension(p) == "ffmpeg")))
                  .Returns(false);

            Assert.Throws<VideoPreviewException>(() => Subject.GetPreview(_path)).Message.Should().Contain("ffmpeg");
        }

        [Test]
        public void should_refuse_unreadable_video()
        {
            _mediaInfo = null;

            Assert.Throws<VideoPreviewException>(() => Subject.GetPreview(_path));
        }

        [Test]
        public void should_refuse_video_without_run_time()
        {
            _mediaInfo.RunTime = TimeSpan.Zero;

            Assert.Throws<VideoPreviewException>(() => Subject.GetPreview(_path));
        }

        [Test]
        public void should_read_file_again_only_after_it_changed()
        {
            Subject.GetPreview(_path);
            Subject.GetPreview(_path);

            Mocker.GetMock<IVideoFileInfoReader>().Verify(v => v.GetMediaInfo(_path), Times.Once());

            Mocker.GetMock<IDiskProvider>()
                  .Setup(s => s.GetFileSize(_path))
                  .Returns(1000);

            Subject.GetPreview(_path);

            Mocker.GetMock<IVideoFileInfoReader>().Verify(v => v.GetMediaInfo(_path), Times.Exactly(2));
        }

        [TestCase(-1)]
        [TestCase(4)]
        public void should_refuse_segment_outside_video(int index)
        {
            Assert.ThrowsAsync<VideoPreviewException>(() => Subject.GetSegment(_path, index, default));
        }

        [Test]
        public void should_only_open_local_video_formats()
        {
            var arguments = VideoPreviewService.GetArguments(_path, new VideoPreview(TimeSpan.FromSeconds(20)), 3, false);

            arguments[arguments.IndexOf("-protocol_whitelist") + 1].Should().Be("file");
            arguments[arguments.IndexOf("-format_whitelist") + 1].Split(',').Should().NotContain(["hls", "concat", "dash"]);
            arguments[arguments.IndexOf("-i") + 1].Should().Be("file:" + _path);
            arguments[arguments.IndexOf("-ss") + 1].Should().Be("18");
            arguments[arguments.IndexOf("-t") + 1].Should().Be("2");
        }

        [Test]
        public void should_not_seek_for_first_segment()
        {
            VideoPreviewService.GetArguments(_path, new VideoPreview(TimeSpan.FromSeconds(20), isTransportStream: true), 0, false).Should().NotContain("-ss");
        }

        [TestCase(1, null, "6")]
        [TestCase(3, "8", "10")]
        public void should_seek_early_in_transport_streams(int index, string before, string after)
        {
            var arguments = VideoPreviewService.GetArguments(_path, new VideoPreview(TimeSpan.FromSeconds(30), isTransportStream: true), index, false);
            var input = arguments.IndexOf("-i");

            arguments.Take(input).SkipWhile(a => a != "-ss").Skip(1).FirstOrDefault().Should().Be(before);
            arguments.Skip(input).SkipWhile(a => a != "-ss").Skip(1).First().Should().Be(after);
        }
    }
}
