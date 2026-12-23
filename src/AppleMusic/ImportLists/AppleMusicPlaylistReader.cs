using System.Net;
using System.Net.Sockets;
using AppleMusicPlaylist;
using NzbDrone.Common.Http.Proxy;

namespace Lidarr.Plugin.AppleMusic.ImportLists
{
    /// <summary>Adapter over the applemusic-playlist-scraper library.</summary>
    public class AppleMusicPlaylistReader : IPlaylistReader
    {
        private readonly Func<HttpMessageHandler> _createHandler;

        public AppleMusicPlaylistReader(IHttpProxySettingsProvider proxySettingsProvider, ICreateManagedWebProxy webProxyFactory)
            : this(() => CreateHandler(proxySettingsProvider, webProxyFactory))
        {
        }

        internal AppleMusicPlaylistReader(Func<HttpMessageHandler> createHandler)
        {
            _createHandler = createHandler;
        }

        public async Task<PlaylistReadResult> ReadAsync(string playlistUrl, bool readAllPages, CancellationToken cancellationToken)
        {
            using var http = CreateHttpClient();
            using var client = new AppleMusicPlaylistClient(http, new AppleMusicPlaylistOptions { FetchAllPages = readAllPages });

            return ToResult(await client.GetPlaylistAsync(playlistUrl, cancellationToken).ConfigureAwait(false));
        }

        public Task<IReadOnlyList<LibraryPlaylistInfo>> ListLibraryAsync(string userToken, CancellationToken cancellationToken) =>
            WithLibraryAsync<IReadOnlyList<LibraryPlaylistInfo>>(async client =>
                (await client.GetLibraryPlaylistsAsync(userToken, cancellationToken).ConfigureAwait(false))
                    .Select(p => new LibraryPlaylistInfo(p.Id, p.Name))
                    .ToList());

        public Task<PlaylistReadResult> ReadLibraryPlaylistAsync(string userToken, string playlistId, CancellationToken cancellationToken) =>
            WithLibraryAsync(async client =>
                ToResult(await client.GetLibraryPlaylistAsync(userToken, playlistId, cancellationToken).ConfigureAwait(false)));

        private static PlaylistReadResult ToResult(Playlist playlist)
        {
            if (playlist.TruncationCause == TruncationCause.ReadFailed)
            {
                throw new PlaylistReadException(
                    $"{playlist.TruncationReason?.TrimEnd('.')}. If this keeps happening, turn off Read Past 300 Songs to use only the first 300.");
            }

            var tracks = playlist.Tracks
                .Select(t => new PlaylistTrack(t.Title, t.ArtistName, t.AlbumName, t.AlbumArtistName, t.Artists))
                .ToList();

            return new PlaylistReadResult(playlist.Name, tracks, playlist.TruncationReason);
        }

        private async Task<T> WithLibraryAsync<T>(Func<AppleMusicPlaylistClient, Task<T>> read)
        {
            using var http = CreateHttpClient();
            using var client = new AppleMusicPlaylistClient(http);

            try
            {
                return await read(client).ConfigureAwait(false);
            }
            catch (AppleMusicAuthException ex)
            {
                throw new AppleMusicSignInExpiredException(ex);
            }
        }

        // Made for each read, so a change to the proxy under Settings > General applies to the next one.
        // Lidarr's own IHttpClient does not fit: it refuses the browser User-Agent that Apple's site needs.
        private HttpClient CreateHttpClient() => new(_createHandler()) { Timeout = TimeSpan.FromSeconds(60) };

        internal static SocketsHttpHandler CreateHandler(IHttpProxySettingsProvider proxySettingsProvider, ICreateManagedWebProxy webProxyFactory)
        {
            var handler = new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.All,

                // The scraper follows page redirects itself; an automatic one would pass the user token on.
                AllowAutoRedirect = false,
                ConnectCallback = ConnectAsync
            };
            var proxySettings = proxySettingsProvider.GetProxySettings();
            if (proxySettings != null)
            {
                handler.Proxy = webProxyFactory.GetWebProxy(proxySettings);
            }

            return handler;
        }

        // Tries IPv4 first. Containers often have an IPv6 address that leads nowhere, and waiting for it to time out
        // would use up the whole request.
        private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
        {
            var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellationToken).ConfigureAwait(false);
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(addresses.OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1).ToArray(), context.DnsEndPoint.Port, cancellationToken).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
    }
}
