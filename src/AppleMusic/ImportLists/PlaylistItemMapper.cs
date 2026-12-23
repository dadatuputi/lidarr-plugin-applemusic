using System.Text.RegularExpressions;
using NzbDrone.Core.Parser.Model;

namespace Lidarr.Plugin.AppleMusic.ImportLists
{
    /// <param name="Title">Song title.</param>
    /// <param name="Artist">Apple's display artist; a collaboration reads "A &amp; B".</param>
    /// <param name="Album">Album title, or null if unknown.</param>
    /// <param name="AlbumArtist">The album's artist, or null if unknown.</param>
    /// <param name="Artists">Each artist of a collaboration, or null for one artist or if unknown.</param>
    public record PlaylistTrack(string Title, string Artist, string Album, string AlbumArtist = null, IReadOnlyList<string> Artists = null);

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
                if (addAs == AppleMusicAddItemsAs.Artists)
                {
                    // One item per person: Lidarr can't find an artist called "A & B".
                    foreach (var name in track.Artists ?? new[] { track.Artist })
                    {
                        if (!string.IsNullOrWhiteSpace(name) && seen.Add(name.Trim()))
                        {
                            items.Add(new ImportListItemInfo { Artist = name.Trim() });
                        }
                    }

                    continue;
                }

                var artist = AlbumArtist(track)?.Trim();
                var album = CleanAlbumTitle(track.Album);
                if (string.IsNullOrEmpty(artist) || string.IsNullOrEmpty(album))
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

        /// <summary>
        /// The one artist to look an album up by. Songs from the web page have no album artist and songs from the API may
        /// have "A &amp; B" there, so both come down to the first artist credited. Otherwise one album becomes two items.
        /// </summary>
        private static string AlbumArtist(PlaylistTrack track)
        {
            var first = track.Artists?.FirstOrDefault() ?? track.Artist;
            var album = track.AlbumArtist;

            return album == null || album.StartsWith(first + " & ", StringComparison.OrdinalIgnoreCase) || album.StartsWith(first + ", ", StringComparison.OrdinalIgnoreCase)
                ? first
                : album;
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
