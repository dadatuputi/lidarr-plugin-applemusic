using System.Text.RegularExpressions;

namespace Lidarr.Plugin.AppleMusic.ImportLists
{
    /// <param name="Title">Song title.</param>
    /// <param name="Artist">Apple's display artist; a collaboration reads "A &amp; B".</param>
    /// <param name="Album">Album title, or null if unknown.</param>
    /// <param name="AlbumArtist">The album's artist, or null if unknown.</param>
    /// <param name="Artists">Each artist of a collaboration, or null for one artist or if unknown.</param>
    public record PlaylistTrack(string Title, string Artist, string Album, string AlbumArtist = null, IReadOnlyList<string> Artists = null);

    /// <summary>What Apple's title says a release is: "X - Single", "X - EP", or just "X".</summary>
    public enum ReleaseKind
    {
        Album,
        EP,
        Single
    }

    /// <param name="Artist">First artist credited.</param>
    /// <param name="Title">Title without Apple's " - Single" or " - EP".</param>
    /// <param name="Kind">What Apple calls it.</param>
    public record PlaylistAlbum(string Artist, string Title, ReleaseKind Kind)
    {
        /// <summary>Titles of the playlist's songs that are on it.</summary>
        public IReadOnlyList<string> Songs { get; init; } = Array.Empty<string>();

        /// <summary>The playlist has the song that the release is named after.</summary>
        public bool HasTitleSong => Songs.Any(s => s.Equals(Title, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Turns the songs of a playlist into the unique albums or artists on it.</summary>
    public static class PlaylistItemMapper
    {
        // Apple appends " - Single" / " - EP" to release titles; MusicBrainz titles do not have it.
        private static readonly Regex ReleaseTypeSuffix = new(@"\s+-\s+(Single|EP)\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>Unique artist names in playlist order, each artist of a collaboration on their own where Apple says who they are.</summary>
        public static List<string> Artists(IEnumerable<PlaylistTrack> tracks)
        {
            return tracks.SelectMany(t => t.Artists ?? new[] { t.Artist })
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// Unique albums in playlist order. When an album and its title song's single are both there, only the album
        /// is listed, since it has the song too.
        /// </summary>
        public static List<PlaylistAlbum> Albums(IEnumerable<PlaylistTrack> tracks)
        {
            return tracks.Select(ToAlbum)
                .Where(a => a != null)
                .GroupBy(a => a.Artist + "\u001f" + a.Title, StringComparer.OrdinalIgnoreCase)
                .Select(same => same.MinBy(a => a.Kind) with { Songs = same.SelectMany(a => a.Songs).Distinct(StringComparer.OrdinalIgnoreCase).ToList() })
                .ToList();
        }

        private static PlaylistAlbum ToAlbum(PlaylistTrack track)
        {
            var artist = AlbumArtist(track)?.Trim();
            var title = CleanAlbumTitle(track.Album);

            return string.IsNullOrEmpty(artist) || string.IsNullOrEmpty(title) ? null : new PlaylistAlbum(artist, title, KindOf(track.Album))
            {
                Songs = string.IsNullOrWhiteSpace(track.Title) ? Array.Empty<string>() : new[] { track.Title.Trim() }
            };
        }

        private static ReleaseKind KindOf(string album)
        {
            var suffix = ReleaseTypeSuffix.Match(album);
            if (!suffix.Success)
            {
                return ReleaseKind.Album;
            }

            return suffix.Groups[1].Value.Equals("EP", StringComparison.OrdinalIgnoreCase) ? ReleaseKind.EP : ReleaseKind.Single;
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
