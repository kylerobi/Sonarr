using System;

namespace NzbDrone.Core.MediaFiles.Preview
{
    public class VideoPreview
    {
        public const int SegmentSeconds = 6;

        // A tail shorter than this is added to the segment before it, a segment of its own could end up without a picture
        private const double MinimumLastSegment = 1;

        // Damaged files can claim to run for years
        private static readonly TimeSpan MaximumRunTime = TimeSpan.FromHours(24);

        public VideoPreview(TimeSpan runTime, bool isHdr = false, bool isTransportStream = false)
        {
            RunTime = runTime > MaximumRunTime ? MaximumRunTime : runTime;
            IsHdr = isHdr;
            IsTransportStream = isTransportStream;
        }

        public TimeSpan RunTime { get; }
        public bool IsHdr { get; }
        public bool IsTransportStream { get; }

        public int SegmentCount => Math.Max(1, (int)Math.Ceiling((RunTime.TotalSeconds - MinimumLastSegment) / SegmentSeconds));

        public double GetSegmentStart(int index)
        {
            return index * SegmentSeconds;
        }

        public double GetSegmentLength(int index)
        {
            return index == SegmentCount - 1 ? RunTime.TotalSeconds - GetSegmentStart(index) : SegmentSeconds;
        }
    }
}
