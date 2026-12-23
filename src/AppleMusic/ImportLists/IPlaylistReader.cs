namespace Lidarr.Plugin.AppleMusic.ImportLists
{
    public record PlaylistReadResult(string Name, IReadOnlyList<PlaylistTrack> Tracks, bool Truncated, string TruncationReason = null);

    /// <summary>Apple rejected the Music User Token (expired or signed out).</summary>
    public class AppleMusicSignInExpiredException : Exception
    {
        public AppleMusicSignInExpiredException(Exception inner)
            : base("Apple Music sign-in expired or was rejected. Sign in at music.apple.com and paste a new user token.", inner)
        {
        }
    }

    /// <summary>Seam between the import list and the Apple Music scraper library.</summary>
    public interface IPlaylistReader
    {
        Task<PlaylistReadResult> ReadAsync(string playlistUrl, bool readAllPages, CancellationToken cancellationToken);

        /// <summary>Reads the named playlists from the signed-in user's library. Throws if a name isn't found.</summary>
        Task<IReadOnlyList<PlaylistReadResult>> ReadLibraryAsync(string userToken, IReadOnlyCollection<string> playlistNames, CancellationToken cancellationToken);
    }
}
