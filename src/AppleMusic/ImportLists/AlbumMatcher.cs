using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using NzbDrone.Core.Parser.Model;

namespace Lidarr.Plugin.AppleMusic.ImportLists
{
    /// <summary>
    /// Finds playlist albums on Lidarr's metadata server by looking through the releases of the artist. An album that is
    /// not there is skipped, never replaced by something similar. Use one instance per sync: it remembers what it looked up.
    /// </summary>
    public class AlbumMatcher
    {
        private const string VariousArtists = "Various Artists";

        // Some names are shared by dozens of artists.
        private const int MaxArtists = 10;
        private const int MaxEditionLookups = 3;

        private static readonly Regex TrailingBrackets = new(@"\s*[(\[][^()\[\]]*[)\]]\s*$", RegexOptions.Compiled);

        // Brackets that name another recording, so the title without them is another album. "(Deluxe Version)" is not one.
        private static readonly Regex OtherRecording = new(
            @"\b(live|remix(es|ed)?|acoustic|unplugged|instrumentals?|a cappella|demos?|karaoke|sessions?|sped|slowed)\b|^(?!.*\b(deluxe|expanded|bonus|remaster(ed)?|edition|anniversary|explicit|clean)\b).*\bversion\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private readonly ILidarrMetadata _metadata;
        private readonly Dictionary<string, List<MetadataArtist>> _artists = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, IReadOnlyList<MetadataAlbum>> _albums = new();

        public AlbumMatcher(ILidarrMetadata metadata)
        {
            _metadata = metadata;
        }

        /// <returns>The album with its ids, or null if the server does not have it.</returns>
        /// <exception cref="MetadataLookupException">The server did not answer.</exception>
        public ImportListItemInfo Match(PlaylistAlbum wanted)
        {
            var artists = ArtistsNamed(wanted.Artist);
            foreach (var artist in artists)
            {
                if (Find(wanted, AlbumsOf(artist)) is { } album)
                {
                    return ToItem(wanted, artist, album);
                }
            }

            foreach (var artist in artists)
            {
                if (FindByEdition(wanted, AlbumsOf(artist)) is { } album)
                {
                    return ToItem(wanted, artist, album);
                }
            }

            // The artist search may have missed the artist.
            var results = _metadata.SearchAlbums(wanted.Title, wanted.Artist).Where(a => a.Artist != null && IsNamed(a.Artist, wanted.Artist));
            return Find(wanted, results) is { } found ? ToItem(wanted, found.Artist, found) : null;
        }

        private List<MetadataArtist> ArtistsNamed(string name)
        {
            if (name.Equals(VariousArtists, StringComparison.OrdinalIgnoreCase))
            {
                return new List<MetadataArtist>();
            }

            if (!_artists.TryGetValue(name, out var artists))
            {
                artists = _metadata.SearchArtists(name)
                    .Where(a => IsNamed(a, name))
                    .OrderBy(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                    .Take(MaxArtists)
                    .ToList();
                _artists[name] = artists;
            }

            return artists;
        }

        private IReadOnlyList<MetadataAlbum> AlbumsOf(MetadataArtist artist)
        {
            if (!_albums.TryGetValue(artist.Id, out var albums))
            {
                albums = _metadata.GetAlbums(artist.Id);
                _albums[artist.Id] = albums;
            }

            return albums;
        }

        private static MetadataAlbum Find(PlaylistAlbum wanted, IEnumerable<MetadataAlbum> albums)
        {
            var candidates = albums.Where(a => TypeRank(wanted.Kind, a.Type) != null).ToList();

            return Titles(wanted.Title)
                .Select(title => candidates
                    .Where(a => IsSame(a.Title, title))
                    .OrderBy(a => TypeRank(wanted.Kind, a.Type))
                    .ThenBy(a => a.SecondaryTypes.Count)
                    .ThenByDescending(a => a.ReleaseDate ?? DateTime.MinValue)
                    .FirstOrDefault())
                .FirstOrDefault(a => a != null);
        }

        /// <summary>
        /// MusicBrainz files "The Great Divide: The Last Of The Bugs" as an edition of "The Great Divide". The editions
        /// must have the full title, or any longer title would match.
        /// </summary>
        private MetadataAlbum FindByEdition(PlaylistAlbum wanted, IEnumerable<MetadataAlbum> albums)
        {
            var title = Plain(wanted.Title);

            return albums
                .Where(a => TypeRank(wanted.Kind, a.Type) != null && Plain(a.Title) is { Length: > 0 } start && title.StartsWith(start, StringComparison.Ordinal))
                .OrderByDescending(a => a.Title.Length)
                .ThenBy(a => TypeRank(wanted.Kind, a.Type))
                .Take(MaxEditionLookups)
                .FirstOrDefault(a => _metadata.GetEditionTitles(a.Id).Any(t => IsSame(t, wanted.Title)));
        }

        /// <summary>The title, then the title without its last brackets, and so on: "Visitor (Deluxe)", "Visitor".</summary>
        private static IEnumerable<string> Titles(string title)
        {
            yield return title;

            while (TrailingBrackets.Match(title) is { Success: true, Index: > 0 } brackets && !OtherRecording.IsMatch(brackets.Value))
            {
                title = title[..brackets.Index];
                yield return title;
            }
        }

        /// <summary>
        /// How well a MusicBrainz type fits what Apple calls the release, best first, or null if it can't be the same one.
        /// The two draw the line between single and EP differently, but neither calls a single an album.
        /// </summary>
        private static int? TypeRank(ReleaseKind wanted, string type) => (wanted, type) switch
        {
            (ReleaseKind.Album, "Album") => 0,
            (ReleaseKind.Album, "EP") => 1,
            (ReleaseKind.Album, "Single") => null,
            (ReleaseKind.EP, "EP") => 0,
            (ReleaseKind.EP, "Single") => 1,
            (ReleaseKind.EP, "Album") => 2,
            (ReleaseKind.Single, "Single") => 0,
            (ReleaseKind.Single, "EP") => 1,
            (ReleaseKind.Single, "Album") => null,
            _ => 3
        };

        private static bool IsNamed(MetadataArtist artist, string name) =>
            artist.Aliases.Prepend(artist.Name).Any(n => IsSame(WithoutThe(n), WithoutThe(name)));

        /// <summary>Apple has "The Goo Goo Dolls", MusicBrainz has "Goo Goo Dolls".</summary>
        private static string WithoutThe(string name) => name?.StartsWith("The ", StringComparison.OrdinalIgnoreCase) == true ? name[4..] : name;

        private static bool IsSame(string a, string b)
        {
            var plain = Plain(a);

            // Titles such as "÷" have no letters to compare.
            return plain.Length == 0 ? string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase) : plain == Plain(b);
        }

        /// <summary>Lower-case letters and digits only, without accents: the two sources punctuate differently.</summary>
        private static string Plain(string text)
        {
            var plain = new StringBuilder();
            // Ed Sheeran's "×" is "x" at Apple.
            foreach (var c in (text ?? string.Empty).Replace("&", "and").Replace('×', 'x').Normalize(NormalizationForm.FormKD))
            {
                if (char.IsLetterOrDigit(c))
                {
                    plain.Append(char.ToLower(c, CultureInfo.InvariantCulture));
                }
            }

            return plain.ToString();
        }

        private static ImportListItemInfo ToItem(PlaylistAlbum wanted, MetadataArtist artist, MetadataAlbum album) => new()
        {
            Artist = artist.Name,
            ArtistMusicBrainzId = artist.Id,

            // Apple's title: two albums can have the same one on MusicBrainz, and Lidarr then drops the second from the list.
            Album = wanted.Title,
            AlbumMusicBrainzId = album.Id
        };
    }
}
