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
        private static readonly TimeSpan PlaylistTimeout = TimeSpan.FromMinutes(2);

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
            foreach (var url in Settings.PlaylistUrls)
            {
                PlaylistReadResult playlist;
                try
                {
                    playlist = Read(url.Trim());
                }
                catch
                {
                    _importListStatusService.RecordFailure(Definition.Id);
                    throw;
                }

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
            foreach (var url in Settings.PlaylistUrls)
            {
                try
                {
                    var playlist = Read(url.Trim());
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
        }

        private PlaylistReadResult Read(string url)
        {
            using var cts = new CancellationTokenSource(PlaylistTimeout);
            return _reader.ReadAsync(url, Settings.ReadAllPages, cts.Token).GetAwaiter().GetResult();
        }
    }
}
