using FluentValidation.Results;
using NLog;
using NzbDrone.Common.Http;
using NzbDrone.Common.Http.Proxy;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.ImportLists;
using NzbDrone.Core.MetadataSource;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Parser.Model;

namespace Lidarr.Plugin.AppleMusic.ImportLists
{
    public class AppleMusicPlaylistImportList : ImportListBase<AppleMusicPlaylistSettings>
    {
        // For each playlist, not for the whole sync.
        private static readonly TimeSpan ReadTimeout = TimeSpan.FromMinutes(2);

        // After failed lookups for this many artists in a row the metadata server is down, and the rest would only take long to fail.
        private const int MaxFailuresInARow = 5;

        private readonly IPlaylistReader _reader;
        private readonly ILidarrMetadata _metadata;

        public AppleMusicPlaylistImportList(IHttpProxySettingsProvider proxySettingsProvider,
                                            ICreateManagedWebProxy webProxyFactory,
                                            IHttpClient httpClient,
                                            IMetadataRequestBuilder metadataRequestBuilder,
                                            IImportListStatusService importListStatusService,
                                            IConfigService configService,
                                            IParsingService parsingService,
                                            Logger logger)
            : this(new AppleMusicPlaylistReader(proxySettingsProvider, webProxyFactory), new LidarrMetadata(httpClient, metadataRequestBuilder), importListStatusService, configService, parsingService, logger)
        {
        }

        internal AppleMusicPlaylistImportList(IPlaylistReader reader,
                                              ILidarrMetadata metadata,
                                              IImportListStatusService importListStatusService,
                                              IConfigService configService,
                                              IParsingService parsingService,
                                              Logger logger)
            : base(importListStatusService, configService, parsingService, logger)
        {
            _reader = reader;
            _metadata = metadata;
        }

        public override string Name => "Apple Music Playlist";

        public override ImportListType ListType => ImportListType.Other;

        // One read per playlist per day keeps the footprint on Apple's site small.
        public override TimeSpan MinRefreshInterval => TimeSpan.FromHours(24);

        public override IList<ImportListItemInfo> Fetch()
        {
            List<ImportListItemInfo> items;
            try
            {
                items = FetchItems();
            }
            catch
            {
                _importListStatusService.RecordFailure(Definition.Id);
                throw;
            }

            _importListStatusService.RecordSuccess(Definition.Id);

            return CleanupListItems(items);
        }

        // A playlist that can't be read throws: Lidarr then skips this sync rather than acting on a partial list.
        private List<ImportListItemInfo> FetchItems()
        {
            var tracks = new List<PlaylistTrack>();
            var playlists = ReadAll();

            foreach (var playlist in playlists)
            {
                tracks.AddRange(playlist.Tracks);

                if (playlist.TruncationReason != null)
                {
                    _logger.Warn("Apple Music playlist '{0}' has more than the {1} tracks read: {2}", playlist.Name, playlist.Tracks.Count, playlist.TruncationReason);
                }

                _logger.Info("Apple Music playlist '{0}': {1} tracks", playlist.Name, playlist.Tracks.Count);
            }

            var matcher = new AlbumMatcher(_metadata);

            if ((AppleMusicAddItemsAs)Settings.AddItemsAs == AppleMusicAddItemsAs.Artists)
            {
                var artists = PlaylistItemMapper.Artists(tracks);
                _logger.Info("Apple Music: {0} tracks became {1} unique artists", tracks.Count, artists.Count);

                return Match("artists", artists, name => name, name => $"'{name}'", matcher.MatchArtists);
            }

            var albums = PlaylistItemMapper.Albums(tracks);
            _logger.Info("Apple Music: {0} tracks became {1} unique albums", tracks.Count, albums.Count);

            return Match("albums", albums, a => a.Artist, a => $"'{a.Title}' by '{a.Artist}'", a => matcher.Match(a) is { } item ? new[] { item } : Array.Empty<ImportListItemInfo>());
        }

        /// <summary>
        /// Gives Lidarr the exact id of each item. Given only names, Lidarr adds the first result of a search that
        /// misses many albums it does have, and one failed lookup ends its whole sync until the next day.
        /// </summary>
        private List<ImportListItemInfo> Match<T>(string what, List<T> wanted, Func<T, string> artistOf, Func<T, string> describe, Func<T, IReadOnlyList<ImportListItemInfo>> match)
        {
            var items = new List<ImportListItemInfo>();
            var found = 0;
            var failed = 0;
            var failedInARow = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var one in wanted)
            {
                try
                {
                    var matches = match(one);
                    failedInARow.Clear();
                    if (matches.Count == 0)
                    {
                        _logger.Info("Skipped {0}: not found on Lidarr's metadata server, or several fit", describe(one));
                        continue;
                    }

                    _logger.Debug("Matched {0} to {1}", describe(one), string.Join(", ", matches.Select(m => m.AlbumMusicBrainzId ?? m.ArtistMusicBrainzId)));
                    found++;
                    items.AddRange(matches);
                }
                catch (MetadataLookupException ex)
                {
                    failed++;

                    // One artist can be broken on a server that is fine otherwise, so count artists.
                    failedInARow.Add(artistOf(one));
                    if (failedInARow.Count == MaxFailuresInARow || failed == wanted.Count)
                    {
                        // Lidarr then tries again sooner than tomorrow.
                        throw;
                    }

                    _logger.Warn("Skipped {0} until the next sync: {1}", describe(one), ex.Message);
                }
            }

            _logger.Info("Apple Music: found {0} of {1} {2} on Lidarr's metadata server, {3} lookups failed", found, wanted.Count, what, failed);

            // Songs credited to different guests can be on one album.
            return items.DistinctBy(i => i.AlbumMusicBrainzId ?? i.ArtistMusicBrainzId).ToList();
        }

        protected override void Test(List<ValidationFailure> failures)
        {
            foreach (var url in PlaylistUrls())
            {
                try
                {
                    var playlist = ReadPublic(url);
                    if (playlist.Tracks.Count == 0)
                    {
                        failures.Add(new ValidationFailure(nameof(Settings.PlaylistUrls), $"Playlist '{playlist.Name}' has no songs"));
                    }
                }
                catch (Exception ex)
                {
                    _logger.Warn(ex, "Unable to read Apple Music playlist {0}", url);
                    failures.Add(new ValidationFailure(nameof(Settings.PlaylistUrls), ex.Message));
                }
            }

            var names = LibraryPlaylistNames();
            if (names.Count > 0)
            {
                try
                {
                    ReadLibrary(names);
                }
                catch (Exception ex)
                {
                    _logger.Warn(ex, "Unable to read Apple Music library playlists");
                    failures.Add(new ValidationFailure(ex is AppleMusicSignInExpiredException ? nameof(Settings.UserToken) : nameof(Settings.LibraryPlaylists), ex.Message));
                }
            }
        }

        private List<PlaylistReadResult> ReadAll()
        {
            var results = PlaylistUrls()
                .Select(ReadPublic)
                .ToList();

            var names = LibraryPlaylistNames();
            if (names.Count > 0)
            {
                results.AddRange(ReadLibrary(names));
            }

            return results;
        }

        private PlaylistReadResult ReadPublic(string url) =>
            Run(url, ct => _reader.ReadAsync(url, Settings.ReadAllPages, ct));

        private List<PlaylistReadResult> ReadLibrary(List<string> names)
        {
            var token = Settings.UserToken.Trim();
            var library = Run("your Apple Music library", ct => _reader.ListLibraryAsync(token, ct));

            // Find every playlist before reading any, so a wrong name fails fast.
            return names.Select(name => FindInLibrary(library, name)).ToList()
                .Select(playlist => Run($"library playlist '{playlist.Name}'", ct => _reader.ReadLibraryPlaylistAsync(token, playlist.Id, ct)))
                .ToList();
        }

        private static LibraryPlaylistInfo FindInLibrary(IReadOnlyList<LibraryPlaylistInfo> library, string nameOrId)
        {
            var matches = library.Where(p => p.Id == nameOrId).ToList();
            if (matches.Count == 0)
            {
                matches = library.Where(p => string.Equals(p.Name?.Trim(), nameOrId, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            if (matches.Count == 1)
            {
                return matches[0];
            }

            if (matches.Count > 1)
            {
                throw new PlaylistReadException($"Your Apple Music library has {matches.Count} playlists named '{nameOrId}'. Rename one, or enter an id instead of the name: {string.Join(", ", matches.Select(p => p.Id))}");
            }

            // Lidarr splits what is typed here at commas, so "Rock, Pop" arrives as "Rock" and "Pop".
            var similar = library.Where(p => p.Name?.Contains(nameOrId, StringComparison.OrdinalIgnoreCase) == true).Take(5).ToList();
            var hint = similar.Count == 0 ? string.Empty : $". For a name with a comma, enter the id instead. Similar: {string.Join("; ", similar.Select(p => $"{p.Name} = {p.Id}"))}";
            throw new PlaylistReadException($"No playlist named '{nameOrId}' in your Apple Music library{hint}");
        }

        private List<string> PlaylistUrls() =>
            (Settings.PlaylistUrls ?? Enumerable.Empty<string>()).Where(u => !string.IsNullOrWhiteSpace(u)).Select(u => u.Trim()).ToList();

        private List<string> LibraryPlaylistNames() =>
            (Settings.LibraryPlaylists ?? Enumerable.Empty<string>()).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).ToList();

        private static T Run<T>(string what, Func<CancellationToken, Task<T>> read)
        {
            using var cts = new CancellationTokenSource(ReadTimeout);
            try
            {
                return read(cts.Token).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException ex)
            {
                throw new PlaylistReadException($"Unable to read {what}: Apple Music took too long to answer", ex);
            }
            catch (Exception ex) when (ex is not AppleMusicSignInExpiredException)
            {
                throw new PlaylistReadException($"Unable to read {what}: {ex.Message}", ex);
            }
        }
    }
}
