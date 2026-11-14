namespace Lidarr.Plugin.AppleMusic.ImportLists
{
    public record PlaylistReadResult(string Name, IReadOnlyList<PlaylistTrack> Tracks, bool Truncated, string TruncationReason = null);

    /// <summary>Seam between the import list and the Apple Music scraper library.</summary>
    public interface IPlaylistReader
    {
        Task<PlaylistReadResult> ReadAsync(string playlistUrl, bool readAllPages, CancellationToken cancellationToken);
    }
}
