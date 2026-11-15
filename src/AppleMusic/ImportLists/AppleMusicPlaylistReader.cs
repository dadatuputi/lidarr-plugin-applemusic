using AppleMusicPlaylist;

namespace Lidarr.Plugin.AppleMusic.ImportLists
{
    /// <summary>Adapter over the applemusic-playlist-scraper library.</summary>
    public class AppleMusicPlaylistReader : IPlaylistReader
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

        public async Task<PlaylistReadResult> ReadAsync(string playlistUrl, bool readAllPages, CancellationToken cancellationToken)
        {
            var options = new AppleMusicPlaylistOptions { FetchAllPages = readAllPages };
            using var client = new AppleMusicPlaylistClient(Http, options);

            return ToResult(await client.GetPlaylistAsync(playlistUrl, cancellationToken).ConfigureAwait(false));
        }

        public async Task<IReadOnlyList<PlaylistReadResult>> ReadLibraryAsync(string userToken, IReadOnlyCollection<string> playlistNames, CancellationToken cancellationToken)
        {
            using var client = new AppleMusicPlaylistClient(Http);
            try
            {
                var library = await client.GetLibraryPlaylistsAsync(userToken, cancellationToken).ConfigureAwait(false);
                var results = new List<PlaylistReadResult>();

                foreach (var name in playlistNames)
                {
                    var match = library.FirstOrDefault(p => string.Equals(p.Name?.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidOperationException($"No playlist named '{name}' in your Apple Music library");

                    results.Add(ToResult(await client.GetLibraryPlaylistAsync(userToken, match.Id, cancellationToken).ConfigureAwait(false)));
                }

                return results;
            }
            catch (AppleMusicAuthException ex)
            {
                throw new AppleMusicSignInExpiredException(ex);
            }
        }

        private static PlaylistReadResult ToResult(Playlist playlist)
        {
            var tracks = playlist.Tracks
                // Lidarr finds an album by title + artist, so prefer the album artist over "A & B" track credits.
                .Select(t => new PlaylistTrack(t.Title, t.AlbumArtistName ?? t.ArtistName, t.AlbumName))
                .ToList();

            return new PlaylistReadResult(playlist.Name, tracks, playlist.Truncated, playlist.TruncationReason);
        }
    }
}
