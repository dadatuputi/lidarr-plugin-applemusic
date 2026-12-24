using System.Net;
using FluentAssertions;
using Lidarr.Plugin.AppleMusic;
using Lidarr.Plugin.AppleMusic.ImportLists;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Cache;
using NzbDrone.Common.Http.Proxy;
using PluginVersion = NzbDrone.Core.Plugins.PluginVersion;

namespace AppleMusic.Test
{
    [TestFixture]
    public class AppleMusicPlaylistReaderFixture
    {
        private static readonly Uri AppleUrl = new("https://music.apple.com/");

        private const string PlaylistUrl = "https://music.apple.com/us/playlist/long/pl.x";

        // A playlist page with one duet that says there are more songs behind Apple's API.
        private const string Page = """
            <script type="module" src="/assets/index~abc.js"></script>
            <script type="application/json" id="serialized-server-data">
            {"nextIntent":{"url":"/v1/catalog/us/playlists/pl.x/tracks?offset=300"},"sections":[{"id":"track-list - pl.x","items":[
              {"title":"Song","artistName":"A & B","contentDescriptor":{"kind":"song"},
               "subtitleLinks":[{"title":"A"},{"title":"B"}],"tertiaryLinks":[{"title":"Album"}]}]}]}
            </script>
            """;

        private const string ApiPage = """{"data":[{"type":"songs","attributes":{"name":"Two","artistName":"C","albumName":"Hits","albumArtistName":"Various Artists"}}]}""";

        private static AppleMusicPlaylistReader GivenSite(string bundle, HttpStatusCode library = HttpStatusCode.OK) =>
            new(() => new FakeSite(url => url.AbsolutePath switch
            {
                "/us/playlist/pl.x" or "/us/browse" => (HttpStatusCode.OK, Page),
                "/assets/index~abc.js" => (HttpStatusCode.OK, bundle),
                "/v1/catalog/us/playlists/pl.x/tracks" => (HttpStatusCode.OK, ApiPage),
                "/v1/storefronts/us" => (HttpStatusCode.OK, "{}"),
                "/v1/me/library/playlists" => (library, """{"data":[{"id":"p.1","attributes":{"name":"Chill"}}]}"""),
                "/v1/me/library/playlists/p.1" => (library, """{"data":[{"id":"p.1","attributes":{"name":"Chill"}}]}"""),
                "/v1/me/library/playlists/p.1/tracks" => (library, """{"data":[{"type":"library-songs","attributes":{"name":"Song","artistName":"A","albumName":"Album"}}]}"""),
                _ => (HttpStatusCode.NotFound, "")
            }));

        // An unsigned token of the shape the web player uses: header {"kid":"WebPlayKid"}, payload {}.
        private static readonly string Bundle = "t=\"" + Convert.ToBase64String("""{"kid":"WebPlayKid"}"""u8).TrimEnd('=') + ".eyJhIjoxfQ.c2ln\"";

        [Test]
        public async Task keeps_song_and_album_artists_apart()
        {
            var result = await GivenSite(Bundle).ReadAsync(PlaylistUrl, true, CancellationToken.None);

            result.TruncationReason.Should().BeNull();
            result.Tracks.Should().HaveCount(2);
            result.Tracks[0].Artist.Should().Be("A & B");
            result.Tracks[0].Artists.Should().Equal("A", "B");
            result.Tracks[1].Artist.Should().Be("C");
            result.Tracks[1].AlbumArtist.Should().Be("Various Artists");
        }

        [Test]
        public async Task failed_paging_is_an_error_not_a_short_playlist()
        {
            var read = () => GivenSite("no token here").ReadAsync(PlaylistUrl, true, CancellationToken.None);

            (await read.Should().ThrowAsync<PlaylistReadException>()).Which.Message.Should().Contain("token").And.Contain("Read Past 300 Songs");
        }

        [Test]
        public async Task turning_paging_off_is_not_an_error()
        {
            var result = await GivenSite("no token here").ReadAsync(PlaylistUrl, false, CancellationToken.None);

            result.Tracks.Should().HaveCount(1);
            result.TruncationReason.Should().NotBeNull();
        }

        [Test]
        public async Task lists_the_library_and_reports_a_rejected_user_token()
        {
            (await GivenSite(Bundle).ListLibraryAsync("token", CancellationToken.None)).Should().Equal(new LibraryPlaylistInfo("p.1", "Chill"));

            var list = () => GivenSite(Bundle, HttpStatusCode.Unauthorized).ListLibraryAsync("token", CancellationToken.None);
            await list.Should().ThrowAsync<AppleMusicSignInExpiredException>();
        }

        [Test]
        public async Task reads_a_library_playlist_by_id()
        {
            var result = await GivenSite(Bundle).ReadLibraryPlaylistAsync("token", "p.1", CancellationToken.None);

            result.Name.Should().Be("Chill");
            result.TruncationReason.Should().BeNull();
            result.Tracks.Should().Equal(new PlaylistTrack("Song", "A", "Album"));

            var read = () => GivenSite(Bundle, HttpStatusCode.Forbidden).ReadLibraryPlaylistAsync("token", "p.1", CancellationToken.None);
            await read.Should().ThrowAsync<AppleMusicSignInExpiredException>();
        }

        [Test]
        public void uses_the_proxy_from_lidarr_settings_as_it_is_now()
        {
            var settings = new Mock<IHttpProxySettingsProvider>();
            var factory = new ManagedWebProxyFactory(new CacheManager());
            SocketsHttpHandler Handler() => AppleMusicPlaylistReader.CreateHandler(settings.Object, factory);
            Handler().Proxy.Should().BeNull();
            Handler().AllowAutoRedirect.Should().BeFalse("a redirect would pass the user token on");

            settings.Setup(s => s.GetProxySettings()).Returns(new HttpProxySettings(ProxyType.Http, "proxy.example", 3128, "", false));
            Handler().Proxy.GetProxy(AppleUrl).Should().Be(new Uri("http://proxy.example:3128"));

            settings.Setup(s => s.GetProxySettings()).Returns(new HttpProxySettings(ProxyType.Http, "proxy.example", 3128, "*.apple.com", false));
            Handler().Proxy.IsBypassed(AppleUrl).Should().BeTrue();
        }

        [Test]
        public void lidarr_can_read_the_plugin_version()
        {
            var version = typeof(AppleMusicPlugin).Assembly
                .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .Cast<System.Reflection.AssemblyInformationalVersionAttribute>().Single().InformationalVersion;

            PluginVersion.Parse(version).Should().NotBeNull($"Lidarr must be able to parse '{version}'");
            new AppleMusicPlugin().InstalledVersion.Should().Be(PluginVersion.Parse(version));
        }

        private sealed class FakeSite : HttpMessageHandler
        {
            private readonly Func<Uri, (HttpStatusCode Status, string Body)> _respond;

            public FakeSite(Func<Uri, (HttpStatusCode Status, string Body)> respond)
            {
                _respond = respond;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var (status, body) = _respond(request.RequestUri);
                return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
            }
        }
    }
}
