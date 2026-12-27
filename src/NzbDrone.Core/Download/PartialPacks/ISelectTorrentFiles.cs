using System.Collections.Generic;

namespace NzbDrone.Core.Download.PartialPacks
{
    /// <summary>
    /// Implemented by torrent clients that can choose which files of a torrent are downloaded.
    /// </summary>
    public interface ISelectTorrentFiles
    {
        /// <summary>
        /// Files of the torrent, or an empty list while the client doesn't have the torrent's metadata yet.
        /// </summary>
        List<TorrentFileSelection> GetTorrentFileSelection(string downloadId);

        /// <summary>
        /// Torrents that hold any of these files, whether they're finished or not.
        /// </summary>
        List<string> FindDownloadIds(IReadOnlyCollection<string> paths);

        void SetTorrentFilesWanted(string downloadId, IReadOnlyCollection<int> fileIndexes, bool wanted);

        /// <summary>
        /// True once the initial selection was applied to the torrent, so it's not applied again
        /// (which would undo changes made in the download client).
        /// </summary>
        bool IsTorrentFileSelectionApplied(string downloadId);

        void MarkTorrentFileSelectionApplied(string downloadId);

        /// <summary>
        /// True for a torrent that was added stopped so its files could be chosen first, until it's started.
        /// </summary>
        bool IsWaitingForFileSelection(string downloadId);

        /// <summary>
        /// Holds a torrent that has none of the wanted episodes, until the next refresh removes it or seeds what it already has.
        /// </summary>
        void HoldTorrentWithoutWantedFiles(string downloadId);

        /// <summary>
        /// True when the torrent is held by <see cref="HoldTorrentWithoutWantedFiles"/>.
        /// </summary>
        bool IsHeldWithoutWantedFiles(string downloadId);

        /// <summary>
        /// Makes a torrent that finished earlier download again, and puts it back where it's tracked.
        /// </summary>
        void ContinueTorrent(string downloadId);

        /// <summary>
        /// Starts a torrent that was added stopped so its files could be chosen first, as set in the client's Initial State.
        /// </summary>
        void StartAfterFileSelection(string downloadId);

        /// <summary>
        /// Stops the files that haven't started downloading, finishes the ones that have and seeds them, so a torrent
        /// that isn't wanted after all doesn't have to be removed.
        /// </summary>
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
