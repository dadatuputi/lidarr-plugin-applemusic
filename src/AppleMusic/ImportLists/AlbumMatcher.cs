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

        // The longest band name with separators in it to look for in a joint credit: "Earth, Wind & Fire".
        private const int MaxNameParts = 3;

        private static readonly Regex TrailingBrackets = new(@"\s*[(\[][^()\[\]]*[)\]]\s*$", RegexOptions.Compiled);

        // Brackets that name an edition or a guest. Any other, such as "(Live)" or "(Part II)", may name another album.
        private static readonly Regex SameRecording = new(
            @"\b(deluxe|expanded|bonus|remaster(ed)?|edition|anniversary|explicit|clean|soundtrack|motion picture)\b|^\s*[(\[]\s*((feat|ft|featuring|with)\b.*|((radio|single) )?edit|\d{4}|dj mix)\s*[)\]]",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // Even next to a word from the list above: "(Live Deluxe Edition)".
        private static readonly Regex OtherRecording = new(
            @"\b(live|remix(es|ed)?|acoustic|unplugged|instrumentals?|a cappella|demos?|karaoke|sessions?|sped|slowed)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // MusicBrainz has the type in some titles: "Sparks EP", "Swallow - Single".
        private static readonly Regex TypeSuffix = new(@"(\s+-)?\s+(EP|Single)\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex Volume = new(@"\bvol\b\.?", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex Part = new(@"\bpt\b\.?", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex NameSeparator = new(@"\s*,\s+|\s+(&|x)\s+", RegexOptions.ExplicitCapture | RegexOptions.Compiled);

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
            foreach (var namesakes in CreditedArtists(wanted.Artist))
            {
                foreach (var artist in namesakes)
                {
                    if (Find(wanted, AlbumsOf(artist)) is { } album)
                    {
                        return ToItem(wanted, artist, album);
                    }
                }

                foreach (var artist in namesakes)
                {
                    if (FindByEdition(wanted, AlbumsOf(artist)) is { } album)
                    {
                        return ToItem(wanted, artist, album);
                    }
                }
            }

            // The artist search may have missed the artist.
            var found = Find(wanted, _metadata.SearchAlbums(wanted.Title, wanted.Artist).Where(a => a.Artist != null && IsNamed(a.Artist, wanted.Artist)));

            // An artist who is on a soundtrack or a compilation of someone else, which is all that Apple says about it.
            found ??= Find(wanted, _metadata.SearchAlbums(wanted.Title, null).Where(a => a.Artist != null && IsCollection(a) && IsOn(a, wanted.Artist)));

            return found == null ? null : ToItem(wanted, found.Artist, found);
        }

        /// <summary>The artists that this name stands for: one, or each of a collaboration. Those the server does not have are left out.</summary>
        /// <exception cref="MetadataLookupException">The server did not answer.</exception>
        public List<ImportListItemInfo> MatchArtists(string name) =>
            CreditedArtists(name).Select(namesakes => new ImportListItemInfo { Artist = namesakes[0].Name, ArtistMusicBrainzId = namesakes[0].Id }).ToList();

        /// <summary>
        /// Everyone credited in a name, each as a list of namesakes. A library playlist has only "Above &amp; Beyond &amp; Zoë
        /// Johnston", which does not say where one name ends. So the longest names that the server knows are used.
        /// </summary>
        private IEnumerable<List<MetadataArtist>> CreditedArtists(string name)
        {
            var whole = ArtistsNamed(name);
            if (whole.Count > 0)
            {
                yield return whole;
                yield break;
            }

            var separators = NameSeparator.Matches(name);
            for (var first = 0; first <= separators.Count && separators.Count > 0;)
            {
                var start = first == 0 ? 0 : separators[first - 1].Index + separators[first - 1].Length;
                var next = first + 1;
                for (var last = Math.Min(first + MaxNameParts - 1, separators.Count); last >= first; last--)
                {
                    var end = last == separators.Count ? name.Length : separators[last].Index;
                    if (ArtistsNamed(name[start..end]) is { Count: > 0 } artists)
                    {
                        yield return artists;
                        next = last + 1;
                        break;
                    }
                }

                first = next;
            }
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

            var best = Titles(wanted.Title)
                .Select(title => candidates
                    .Where(a => IsSameTitle(a, title))
                    .GroupBy(a => (Type: TypeRank(wanted.Kind, a.Type), a.SecondaryTypes.Count))
                    .MinBy(same => same.Key)?
                    .OrderByDescending(a => a.ReleaseDate ?? DateTime.MinValue)
                    .ToList())
                .FirstOrDefault(same => same != null);

            // Some artists have several albums of one name ("Weezer"), and nothing here tells which is meant.
            return best == null || (wanted.Kind == ReleaseKind.Album && best.Count > 1) ? null : best[0];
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
                .FirstOrDefault(a => _metadata.GetEditionTitles(a.Id).Any(edition => Titles(wanted.Title).Any(t => IsSame(edition, t) && !IsSame(a.Title, t))));
        }

        /// <summary>The title, then the title without its last brackets, and so on: "Visitor (Deluxe)", "Visitor".</summary>
        private static IEnumerable<string> Titles(string title)
        {
            yield return title;

            while (TrailingBrackets.Match(title) is { Success: true, Index: > 0 } brackets && SameRecording.IsMatch(brackets.Value) && !OtherRecording.IsMatch(brackets.Value))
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

        private static bool IsCollection(MetadataAlbum album) => album.SecondaryTypes.Any(t => t is "Soundtrack" or "Compilation" or "DJ-mix");

        private static bool IsOn(MetadataAlbum album, string name) =>
            NameSeparator.Split(name).Append(name).Any(n => album.Everyone.Any(a => IsNamed(a, n)));

        private static bool IsSameTitle(MetadataAlbum album, string title) =>
            IsSame(album.Title, title) || (album.Type is "EP" or "Single" && IsSame(TypeSuffix.Replace(album.Title, string.Empty), TypeSuffix.Replace(title, string.Empty)));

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

        /// <summary>Lower-case letters and digits only, without accents: the two sources punctuate and abbreviate differently.</summary>
        private static string Plain(string text)
        {
            var plain = new StringBuilder();
            text = Part.Replace(Volume.Replace(text ?? string.Empty, "volume"), "part");
            // Ed Sheeran's "×" is "x" at Apple.
            foreach (var c in text.Replace("&", "and").Replace('×', 'x').Normalize(NormalizationForm.FormKD))
            {
                // U+0300 to U+036F are the accents of Latin, Greek and Cyrillic. In other scripts such marks are vowels.
                if (char.IsLetterOrDigit(c) || (c > '\u036F' && char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark))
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
