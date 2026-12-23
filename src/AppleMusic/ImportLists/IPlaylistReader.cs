namespace Lidarr.Plugin.AppleMusic.ImportLists
{
    /// <param name="Name">Playlist name.</param>
    /// <param name="Tracks">Songs in playlist order.</param>
    /// <param name="TruncationReason">Why songs are missing because of a limit, or null if none are.</param>
    public record PlaylistReadResult(string Name, IReadOnlyList<PlaylistTrack> Tracks, string TruncationReason = null);

    /// <summary>A playlist in the signed-in user's library.</summary>
    public record LibraryPlaylistInfo(string Id, string Name);

    /// <summary>Apple rejected the Music User Token (expired or signed out).</summary>
    public class AppleMusicSignInExpiredException : Exception
    {
        public AppleMusicSignInExpiredException(Exception inner)
            : base("Apple Music sign-in expired or was rejected. Sign in at music.apple.com and paste a new user token.", inner)
        {
        }
    }

    /// <summary>A playlist could not be read, or not in full.</summary>
    public class PlaylistReadException : Exception
    {
        public PlaylistReadException(string message, Exception inner = null)
            : base(message, inner)
        {
        }
    }

    /// <summary>Seam between the import list and the Apple Music scraper library.</summary>
    public interface IPlaylistReader
    {
        /// <exception cref="PlaylistReadException">Reading past the first 300 songs failed.</exception>
        Task<PlaylistReadResult> ReadAsync(string playlistUrl, bool readAllPages, CancellationToken cancellationToken);

        /// <exception cref="AppleMusicSignInExpiredException">Apple rejected the user token.</exception>
        Task<IReadOnlyList<LibraryPlaylistInfo>> ListLibraryAsync(string userToken, CancellationToken cancellationToken);

        /// <exception cref="AppleMusicSignInExpiredException">Apple rejected the user token.</exception>
        Task<PlaylistReadResult> ReadLibraryPlaylistAsync(string userToken, string playlistId, CancellationToken cancellationToken);
    }
}
