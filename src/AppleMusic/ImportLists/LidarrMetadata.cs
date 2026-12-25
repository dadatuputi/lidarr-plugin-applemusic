using System.Net;
using NzbDrone.Common.Http;
using NzbDrone.Common.Serializer;
using NzbDrone.Core.MetadataSource;

namespace Lidarr.Plugin.AppleMusic.ImportLists
{
    /// <summary>
    /// Asks the metadata server directly. Lidarr's own classes for it drop the albums that a metadata profile leaves out,
    /// and singles are left out by default.
    /// </summary>
    public class LidarrMetadata : ILidarrMetadata
    {
        private const int Attempts = 4;

        private readonly IHttpClient _httpClient;
        private readonly IMetadataRequestBuilder _requestBuilder;
        private readonly TimeSpan _retryDelay;

        public LidarrMetadata(IHttpClient httpClient, IMetadataRequestBuilder requestBuilder)
            : this(httpClient, requestBuilder, TimeSpan.FromSeconds(2))
        {
        }

        internal LidarrMetadata(IHttpClient httpClient, IMetadataRequestBuilder requestBuilder, TimeSpan retryDelay)
        {
            _httpClient = httpClient;
            _requestBuilder = requestBuilder;
            _retryDelay = retryDelay;
        }

        public IReadOnlyList<MetadataArtist> SearchArtists(string name) =>
            OrEmpty(Get<List<ArtistJson>>("search", ("type", "artist"), ("query", Query(name)))).Select(ToArtist).ToList();

        public IReadOnlyList<MetadataAlbum> GetAlbums(string artistId) =>
            OrEmpty(Get<ArtistJson>("artist/" + artistId)?.Albums).Select(ToAlbum).ToList();

        public IReadOnlyList<MetadataAlbum> SearchAlbums(string title, string artist) =>
            OrEmpty(Get<List<AlbumJson>>("search", ("type", "album"), ("query", Query(title)), ("artist", Query(artist)), ("includeTracks", "1")))
                .Select(a => (Album: a, Everyone: OrEmpty(a.Artists).Select(ToArtist).ToList()))
                .Select(a => ToAlbum(a.Album) with { Artist = a.Everyone.Find(p => p.Id == a.Album.ArtistId), Everyone = a.Everyone, Editions = ToEditions(a.Album) })
                .ToList();

        public IReadOnlyList<MetadataEdition> GetEditions(string albumId) => ToEditions(Get<AlbumJson>("album/" + albumId));

        // Famous bands have many, some named like a real album. Apple sells few of them. An artist's albums have the statuses as a
        // list, and search results have one per release.
        private static bool IsBootleg(AlbumJson album)
        {
            var statuses = OrEmpty(album.ReleaseStatuses).Concat(OrEmpty(album.Releases).Select(r => r.Status)).ToList();
            return statuses.Count > 0 && statuses.All(s => s == "Bootleg");
        }

        // Lidarr sends its searches in lower case too.
        private static string Query(string text) => text?.Trim().ToLowerInvariant();

        /// <returns>The answer, or null if the server knows no such thing.</returns>
        private T Get<T>(string route, params (string Name, string Value)[] query)
            where T : class, new()
        {
            // The server often answers 500 for a moment.
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    var builder = _requestBuilder.GetRequestBuilder().Create().SetSegment("route", route);
                    foreach (var (name, value) in query.Where(q => q.Value != null))
                    {
                        builder.AddQueryParam(name, value);
                    }

                    var request = builder.Build();
                    request.AllowAutoRedirect = true;
                    request.SuppressHttpError = true;

                    var response = _httpClient.Get(request);
                    if (response.StatusCode == HttpStatusCode.NotFound)
                    {
                        return null;
                    }

                    if (!response.HasHttpError)
                    {
                        return Json.Deserialize<T>(response.Content);
                    }

                    if (attempt == Attempts)
                    {
                        throw new MetadataLookupException($"Lidarr's metadata server answered {(int)response.StatusCode}");
                    }
                }
                catch (Exception ex) when (ex is not MetadataLookupException)
                {
                    if (attempt == Attempts)
                    {
                        throw new MetadataLookupException($"Lidarr's metadata server could not be read: {ex.Message}", ex);
                    }
                }

                Thread.Sleep(_retryDelay * attempt);
            }
        }

        private static IEnumerable<T> OrEmpty<T>(List<T> list) => list ?? Enumerable.Empty<T>();

        private static MetadataArtist ToArtist(ArtistJson a) => new(a.Id, a.ArtistName, a.ArtistAliases ?? new List<string>());

        private static MetadataAlbum ToAlbum(AlbumJson a) =>
            new(a.Id, a.Title, a.Type, OrEmpty(a.SecondaryTypes).Concat(IsBootleg(a) ? new[] { "Bootleg" } : Array.Empty<string>()).ToList(), a.ReleaseDate);

        private static List<MetadataEdition> ToEditions(AlbumJson a) =>
            OrEmpty(a?.Releases).Select(r => new MetadataEdition(r.Title, OrEmpty(r.Tracks).Select(t => t.TrackName).ToList())).ToList();

        private class ArtistJson
        {
            public string Id { get; set; }
            public string ArtistName { get; set; }
            public List<string> ArtistAliases { get; set; }
            public List<AlbumJson> Albums { get; set; }
        }

        private class AlbumJson
        {
            public string Id { get; set; }
            public string ArtistId { get; set; }
            public string Title { get; set; }
            public string Type { get; set; }
            public List<string> SecondaryTypes { get; set; }
            public DateTime? ReleaseDate { get; set; }
            public List<string> ReleaseStatuses { get; set; }
            public List<ArtistJson> Artists { get; set; }
            public List<ReleaseJson> Releases { get; set; }
        }

        private class ReleaseJson
        {
            public string Title { get; set; }
            public string Status { get; set; }
            public List<TrackJson> Tracks { get; set; }
        }

        private class TrackJson
        {
            public string TrackName { get; set; }
        }
    }
}
