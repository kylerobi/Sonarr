using NzbDrone.Common.Exceptions;

namespace NzbDrone.Core.MediaFiles.Preview
{
    public class VideoPreviewException : NzbDroneException
    {
        public VideoPreviewException(string message)
            : base(message)
        {
        }
    }
}
