using System.Text.RegularExpressions;
using NzbDrone.Core.Parser.Model;

namespace Lidarr.Plugin.AppleMusic.ImportLists
{
    public record PlaylistTrack(string Title, string Artist, string Album);

    /// <summary>
    /// Turns a track playlist into unique Lidarr list items. Lidarr resolves the names to
    /// MusicBrainz itself (first metadata search result), so only names are emitted.
    /// </summary>
    public static class PlaylistItemMapper
    {
        // Apple appends " - Single" / " - EP" to release titles; MusicBrainz titles do not have it.
        private static readonly Regex ReleaseTypeSuffix = new(@"\s+-\s+(Single|EP)\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static List<ImportListItemInfo> Map(IEnumerable<PlaylistTrack> tracks, AppleMusicAddItemsAs addAs)
        {
            var items = new List<ImportListItemInfo>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var track in tracks)
            {
                var artist = track.Artist?.Trim();
                if (string.IsNullOrEmpty(artist))
                {
                    continue;
                }

                if (addAs == AppleMusicAddItemsAs.Artists)
                {
                    if (seen.Add(artist))
                    {
                        items.Add(new ImportListItemInfo { Artist = artist });
                    }

                    continue;
                }

                var album = CleanAlbumTitle(track.Album);
                if (string.IsNullOrEmpty(album))
                {
                    continue;
                }

                if (seen.Add(artist + "\u001f" + album))
                {
                    items.Add(new ImportListItemInfo { Artist = artist, Album = album });
                }
            }

            return items;
        }

        public static string CleanAlbumTitle(string album)
        {
            if (string.IsNullOrWhiteSpace(album))
            {
                return null;
            }

            return ReleaseTypeSuffix.Replace(album.Trim(), string.Empty);
        }
    }
}
