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

            var playlist = await client.GetPlaylistAsync(playlistUrl, cancellationToken).ConfigureAwait(false);

            var tracks = playlist.Tracks
                // Lidarr finds an album by title + artist, so prefer the album artist over "A & B" track credits.
                .Select(t => new PlaylistTrack(t.Title, t.AlbumArtistName ?? t.ArtistName, t.AlbumName))
                .ToList();

            return new PlaylistReadResult(playlist.Name, tracks, playlist.Truncated, playlist.TruncationReason);
        }
    }
}
