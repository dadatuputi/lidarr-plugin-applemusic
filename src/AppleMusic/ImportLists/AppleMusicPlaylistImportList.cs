using FluentValidation.Results;
using NLog;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.ImportLists;
using NzbDrone.Core.Parser;
using NzbDrone.Core.Parser.Model;

namespace Lidarr.Plugin.AppleMusic.ImportLists
{
    public class AppleMusicPlaylistImportList : ImportListBase<AppleMusicPlaylistSettings>
    {
        private static readonly TimeSpan ReadTimeout = TimeSpan.FromMinutes(2);

        private readonly IPlaylistReader _reader;

        public AppleMusicPlaylistImportList(IImportListStatusService importListStatusService,
                                            IConfigService configService,
                                            IParsingService parsingService,
                                            Logger logger)
            : this(new AppleMusicPlaylistReader(), importListStatusService, configService, parsingService, logger)
        {
        }

        internal AppleMusicPlaylistImportList(IPlaylistReader reader,
                                              IImportListStatusService importListStatusService,
                                              IConfigService configService,
                                              IParsingService parsingService,
                                              Logger logger)
            : base(importListStatusService, configService, parsingService, logger)
        {
            _reader = reader;
        }

        public override string Name => "Apple Music Playlist";

        public override ImportListType ListType => ImportListType.Other;

        // One read per playlist per day keeps the footprint on Apple's site small.
        public override TimeSpan MinRefreshInterval => TimeSpan.FromHours(24);

        public override IList<ImportListItemInfo> Fetch()
        {
            var addAs = (AppleMusicAddItemsAs)Settings.AddItemsAs;
            var tracks = new List<PlaylistTrack>();

            // Any failure throws: Lidarr then skips this sync rather than acting on a partial list.
            List<PlaylistReadResult> playlists;
            try
            {
                playlists = ReadAll();
            }
            catch
            {
                _importListStatusService.RecordFailure(Definition.Id);
                throw;
            }

            foreach (var playlist in playlists)
            {
                tracks.AddRange(playlist.Tracks);

                if (playlist.Truncated)
                {
                    _logger.Warn("Apple Music playlist '{0}' was only partly read ({1} tracks): {2}", playlist.Name, playlist.Tracks.Count, playlist.TruncationReason ?? "unknown reason");
                }

                _logger.Info("Apple Music playlist '{0}': {1} tracks", playlist.Name, playlist.Tracks.Count);
            }

            var items = PlaylistItemMapper.Map(tracks, addAs);
            _logger.Info("Apple Music: {0} tracks became {1} unique {2}", tracks.Count, items.Count, addAs == AppleMusicAddItemsAs.Albums ? "albums" : "artists");

            _importListStatusService.RecordSuccess(Definition.Id);

            return CleanupListItems(items);
        }

        protected override void Test(List<ValidationFailure> failures)
        {
            foreach (var url in PlaylistUrls())
            {
                try
                {
                    var playlist = Run(ct => _reader.ReadAsync(url, Settings.ReadAllPages, ct));
                    if (playlist.Tracks.Count == 0)
                    {
                        failures.Add(new ValidationFailure(nameof(Settings.PlaylistUrls), $"Playlist '{playlist.Name}' has no readable tracks. Is it public?"));
                    }
                }
                catch (Exception ex)
                {
                    _logger.Warn(ex, "Unable to read Apple Music playlist {0}", url);
                    failures.Add(new ValidationFailure(nameof(Settings.PlaylistUrls), $"Unable to read {url}: {ex.Message}"));
                }
            }

            var names = LibraryPlaylistNames();
            if (names.Count > 0)
            {
                try
                {
                    Run(ct => _reader.ReadLibraryAsync(Settings.UserToken.Trim(), names, ct));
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
                .Select(url => Run(ct => _reader.ReadAsync(url, Settings.ReadAllPages, ct)))
                .ToList();

            var names = LibraryPlaylistNames();
            if (names.Count > 0)
            {
                results.AddRange(Run(ct => _reader.ReadLibraryAsync(Settings.UserToken.Trim(), names, ct)));
            }

            return results;
        }

        private List<string> PlaylistUrls() =>
            (Settings.PlaylistUrls ?? Enumerable.Empty<string>()).Where(u => !string.IsNullOrWhiteSpace(u)).Select(u => u.Trim()).ToList();

        private List<string> LibraryPlaylistNames() =>
            (Settings.LibraryPlaylists ?? Enumerable.Empty<string>()).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).ToList();

        private static T Run<T>(Func<CancellationToken, Task<T>> read)
        {
            using var cts = new CancellationTokenSource(ReadTimeout);
            return read(cts.Token).GetAwaiter().GetResult();
        }
    }
}
