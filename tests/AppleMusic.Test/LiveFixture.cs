using System.Diagnostics;
using System.Net;
using Lidarr.Plugin.AppleMusic.ImportLists;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Http;
using NzbDrone.Common.Http.Proxy;
using NzbDrone.Core.MetadataSource;

namespace AppleMusic.Test
{
    [TestFixture]
    [Explicit]
    public class LiveFixture
    {
        private sealed class Recorder : ILidarrMetadata
        {
            private readonly ILidarrMetadata _inner;
            private readonly Dictionary<string, object> _cache = new();
            public readonly Dictionary<string, string> Names = new();
            public readonly Dictionary<string, (int N, double S, int Failed)> Stats = new();
            public string Last;
            public Recorder(ILidarrMetadata inner) => _inner = inner;

            private T Do<T>(string kind, string key, Func<T> f)
            {
                Last = kind;
                if (_cache.TryGetValue(kind + key, out var c)) return (T)c;
                var w = Stopwatch.StartNew();
                var failed = 0;
                try { var r = f(); _cache[kind + key] = r; return r; }
                catch { failed = 1; throw; }
                finally { Stats.TryGetValue(kind, out var s); Stats[kind] = (s.N + 1, s.S + w.Elapsed.TotalSeconds, s.Failed + failed); }
            }
            public IReadOnlyList<MetadataArtist> SearchArtists(string name)
            {
                var r = Do("artists", name.ToLowerInvariant(), () => _inner.SearchArtists(name));
                foreach (var a in r) Names[a.Id] = a.Name;
                return r;
            }
            public IReadOnlyList<MetadataAlbum> GetAlbums(string id) => Note(Do("page", id, () => _inner.GetAlbums(id)));
            public IReadOnlyList<MetadataAlbum> SearchAlbums(string t, string a) => Note(Do(a == null ? "search-anyone" : "search-artist", t + "|" + a, () => _inner.SearchAlbums(t, a)));
            public IReadOnlyList<string> GetEditionTitles(string id) => Do("editions", id, () => _inner.GetEditionTitles(id));
            private IReadOnlyList<MetadataAlbum> Note(IReadOnlyList<MetadataAlbum> l)
            {
                foreach (var a in l) { Names[a.Id] = $"{a.Title} [{a.Type}{string.Concat(a.SecondaryTypes.Select(s => "+" + s))}]"; if (a.Artist != null) Names[a.Artist.Id] = a.Artist.Name; }
                return l;
            }
        }

        [Test]
        public void Run()
        {
            var web = new System.Net.Http.HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(100) };
            web.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Lidarr/3.1.6.5079 (test)");
            var http = new Mock<IHttpClient>();
            http.Setup(h => h.Get(It.IsAny<HttpRequest>())).Returns((HttpRequest r) =>
            {
                using var resp = web.GetAsync(r.Url.FullUri).GetAwaiter().GetResult();
                return new HttpResponse(r, new HttpHeader(), resp.Content.ReadAsStringAsync().GetAwaiter().GetResult(), resp.StatusCode);
            });
            var builder = new Mock<IMetadataRequestBuilder>();
            builder.Setup(b => b.GetRequestBuilder()).Returns(new HttpRequestBuilder("https://api.lidarr.audio/api/v0.4/{route}").CreateFactory());
            var recorder = new Recorder(new LidarrMetadata(http.Object, builder.Object));
            var reader = new AppleMusicPlaylistReader(Mock.Of<IHttpProxySettingsProvider>(), Mock.Of<ICreateManagedWebProxy>());
            var tracks = reader.ReadAsync(Environment.GetEnvironmentVariable("PLAYLIST"), true, CancellationToken.None).GetAwaiter().GetResult().Tracks.ToList();
            TestContext.Progress.WriteLine($"TRACKS {tracks.Count}");
            var truth = new Dictionary<string, string>();

            foreach (var mode in new[] { "page", "library" })
            {
                var shaped = mode == "page" ? tracks : tracks.Select(t => t with { Artists = null, AlbumArtist = null }).ToList();
                var keys = shaped.Select((t, i) => (t, i)).ToList();
                var matcher = new AlbumMatcher(recorder);
                var albums = PlaylistItemMapper.Albums(shaped);
                int found = 0, joint = 0, jointFound = 0, failed = 0;
                var paths = new Dictionary<string, int>();
                foreach (var a in albums)
                {
                    var isJoint = a.Artist.Contains(" & ") || a.Artist.Contains(", ");
                    if (isJoint) joint++;
                    try
                    {
                        var m = matcher.Match(a);
                        if (m == null) { TestContext.Progress.WriteLine($"SKIP {mode}|{a.Artist}|{a.Title}|{a.Kind}"); continue; }
                        found++;
                        if (isJoint) jointFound++;
                        paths[recorder.Last] = paths.GetValueOrDefault(recorder.Last) + 1;
                        var line = $"{a.Artist}|{a.Title}|{a.Kind} -> {recorder.Names[m.ArtistMusicBrainzId]}|{recorder.Names[m.AlbumMusicBrainzId]}|{recorder.Last}";
                        if (mode == "page") truth[a.Title.ToLowerInvariant() + a.Kind] = truth.GetValueOrDefault(a.Title.ToLowerInvariant() + a.Kind) + m.AlbumMusicBrainzId;
                        else if (truth.TryGetValue(a.Title.ToLowerInvariant() + a.Kind, out var t) && !t.Contains(m.AlbumMusicBrainzId)) TestContext.Progress.WriteLine($"DIFFERS {line}");
                        TestContext.Progress.WriteLine($"MATCH {mode}|{line}");
                    }
                    catch (MetadataLookupException) { failed++; }
                }
                TestContext.Progress.WriteLine($"TOTAL {mode}: {found} of {albums.Count}, joint {jointFound} of {joint}, failed {failed}, paths {string.Join(", ", paths.Select(p => p.Key + "=" + p.Value))}");
                TestContext.Progress.WriteLine("STATS " + string.Join(", ", recorder.Stats.Select(s => $"{s.Key}: {s.Value.N} calls {s.Value.S:0}s failed {s.Value.Failed}")));
            }
        }
    }
}
