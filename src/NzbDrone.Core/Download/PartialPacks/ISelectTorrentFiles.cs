using System.Collections.Generic;

namespace NzbDrone.Core.Download.PartialPacks
{
    public interface ISelectTorrentFiles
    {
        List<TorrentFileSelection> GetTorrentFileSelection(string downloadId);

        void SetTorrentFilesWanted(string downloadId, IReadOnlyCollection<int> fileIndexes, bool wanted);

        bool IsTorrentFileSelectionApplied(string downloadId);

        void MarkTorrentFileSelectionApplied(string downloadId);

        void PauseTorrentForFileChoice(string downloadId);

        bool IsWaitingForFileChoice(string downloadId);

        void ContinueTorrent(string downloadId);

        void StartAfterFileSelection(string downloadId);

        void SeedWhatWasDownloaded(string downloadId);
    }

    public class TorrentFileSelection
    {
        public int Index { get; set; }
        public string RelativePath { get; set; }
        public long Size { get; set; }
        public bool Wanted { get; set; }
        public double Progress { get; set; }
    }
}
