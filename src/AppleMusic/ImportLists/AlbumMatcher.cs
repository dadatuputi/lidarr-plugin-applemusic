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
            @"\b(deluxe|expanded|bonus|remaster\w*|reissue|edition|anniversary|explicit|clean)\b|^\s*[(\[]\s*((feat|ft|featuring|with)\b.*|((radio|single) )?edit|dj mix)\s*[)\]]",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // "Original Motion Picture Soundtrack" and the like, in brackets at Apple ("Title (Music from the HBO Series)") and after a
        // colon at MusicBrainz ("Title: Music From the Motion Picture"). Any other word may tell apart two of one film or series:
        // "Season 2", "Limited Event Series", "Original Broadway Cast Recording".
        private const string SoundtrackWords =
            @"(\b(the|a|an|and|by|from|inspired|music|original|soundtrack|motion|picture|film|movie|television|tv|series|hbo|netflix|amazon|miramax)\b\W*)+$";

        private static readonly Regex SoundtrackBrackets = new(@"^\W*" + SoundtrackWords.Replace("(the|", "(score|the|"), RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex SoundtrackSuffix = new(@":\s" + SoundtrackWords, RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // Even next to a word from the list above: "(Live Deluxe Edition)".
        private static readonly Regex OtherRecording = new(
            @"\b(live|en vivo|ao vivo|en directo|concert|tour(?! edition)|remix(es|ed)?|acoustic|unplugged|instrumentals?|a cappella|demos?|karaoke|sessions?|sped|slowed|chopped|screwed|stripped|commentary|soundtrack|motion picture|cast|orchestr\w*|philharmon\w*|symphon\w*|piano)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // MusicBrainz has the type in some titles: "Sparks EP", "Swallow - Single".
        private static readonly Regex TypeSuffix = new(@"(\s+-)?\s+(EP|Single)\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // A guest in the middle of a title: "Change the World (feat. Nicole Dash Jones) [Strings]".
        private static readonly Regex GuestBrackets = new(@"\s*[(\[]\s*(feat|ft|featuring)\b[^()\[\]]*[)\]]", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // "Vol. 2", "Volume II", "Pt. Two". Numbers are only read after these words: "X" or "One" alone may be a name.
        private static readonly Regex Numbered = new(
            @"\b((?<volume>vol(ume)?)|pt|part)\b\.?(\s*(?<number>[ivx]+|one|two|three|four|five|six|seven|eight|nine|ten)\b)?",
            RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture | RegexOptions.Compiled);

        private static readonly string[] RomanNumbers = "I II III IV V VI VII VIII IX X XI XII XIII XIV XV XVI XVII XVIII XIX XX".Split(' ');
        private static readonly string[] NumberWords = "one two three four five six seven eight nine ten".Split(' ');
        private static readonly Regex NameSeparator = new(@"\s*,\s+|\s+(&|x)\s+", RegexOptions.ExplicitCapture | RegexOptions.Compiled);

        private readonly ILidarrMetadata _metadata;
        private readonly Dictionary<string, List<MetadataArtist>> _artists = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, IReadOnlyList<MetadataAlbum>> _albums = new();

        public AlbumMatcher(ILidarrMetadata metadata)
        {
            _metadata = metadata;
        }

        /// <returns>The album with its ids, or null if the server does not have it or has several that fit.</returns>
        /// <exception cref="MetadataLookupException">The server did not answer.</exception>
        public ImportListItemInfo Match(PlaylistAlbum wanted)
        {
            var (credited, everyoneFound) = CreditedArtists(wanted.Artist);

            // "Sofia & Lila" may be a duo that the server does not know, and some other Sofia may have this title. So only one album
            // may fit among all the Sofias and Lilas, and if there is no Lila, only a Sofia without namesakes is looked at.
            var artists = credited.Count == 1 && everyoneFound ? credited
                : credited.Where(namesakes => everyoneFound || namesakes.Count == 1).SelectMany(n => n).Select(artist => new List<MetadataArtist> { artist }).ToList();

            // Of namesakes the first that has the album, as the server lists the likeliest first.
            foreach (var find in new Func<PlaylistAlbum, MetadataArtist, List<MetadataAlbum>>[]
            {
                (album, artist) => Find(album, AlbumsOf(artist)),
                (album, artist) => FindByEdition(album, AlbumsOf(artist)),
                FindWithoutArtistName
            })
            {
                var perArtist = artists
                    .Select(namesakes => namesakes.Select(artist => (Artist: artist, Albums: find(wanted, artist))).FirstOrDefault(f => f.Albums?.Count > 0))
                    .Where(f => f.Artist != null)
                    .ToList();

                if (perArtist.Count > 0)
                {
                    return perArtist.SelectMany(f => f.Albums).DistinctBy(a => a.Id).Count() == 1 ? ToItem(wanted, perArtist[0].Artist, perArtist[0].Albums[0]) : null;
                }
            }

            // The artist search may have missed the artist.
            var found = Find(wanted, _metadata.SearchAlbums(wanted.Title, wanted.Artist).Where(a => a.Artist != null && IsNamed(a.Artist, wanted.Artist)));

            // An artist who is on a soundtrack or a compilation of someone else, which is all that Apple says about it.
            if (found.Count == 0)
            {
                found = Find(wanted, _metadata.SearchAlbums(wanted.Title, null).Where(a => a.Artist != null && IsCollection(a)
                    && a.Everyone.Any(e => IsNamed(e, wanted.Artist) || artists.Any(namesakes => namesakes.Any(n => n.Id == e.Id)))));
            }

            if (found.Count == 0 && wanted.HasTitleSong && OtherKind(wanted.Kind) is { } kind)
            {
                // Without the type, a namesake's release of this title fits as well, so only artists without namesakes are looked at.
                // A live or remix album has another recording, unless Apple's title says that it is one.
                var perArtist = credited
                    .Where(namesakes => namesakes.Count == 1)
                    .Select(namesakes => (Artist: namesakes[0], Albums: Find(wanted with { Kind = kind },
                        AlbumsOf(namesakes[0]).Where(a => a.SecondaryTypes.Count == 0 || OtherRecording.IsMatch(wanted.Title)))))
                    .Where(f => f.Albums.Count > 0)
                    .ToList();

                return perArtist.SelectMany(f => f.Albums).DistinctBy(a => a.Id).Count() == 1 ? ToItem(wanted, perArtist[0].Artist, perArtist[0].Albums[0]) : null;
            }

            return found.Count == 1 ? ToItem(wanted, found[0].Artist, found[0]) : null;
        }

        /// <summary>
        /// Apple and MusicBrainz sometimes disagree on what is a single. If the playlist has the song that both are named after,
        /// the other kind almost always has that song too.
        /// </summary>
        private static ReleaseKind? OtherKind(ReleaseKind kind) => kind switch
        {
            ReleaseKind.Album => ReleaseKind.Single,
            ReleaseKind.Single => ReleaseKind.Album,
            _ => null
        };

        /// <summary>The artists that this name stands for: one, or each of a collaboration. None if the server does not have them all.</summary>
        /// <exception cref="MetadataLookupException">The server did not answer.</exception>
        public List<ImportListItemInfo> MatchArtists(string name)
        {
            var (credited, everyoneFound) = CreditedArtists(name);
            return credited
                .Where(_ => everyoneFound)
                .Select(namesakes => new ImportListItemInfo { Artist = namesakes[0].Name, ArtistMusicBrainzId = namesakes[0].Id })
                .ToList();
        }

        /// <summary>
        /// Everyone credited in a name, each as a list of namesakes. A library playlist has only "Above &amp; Beyond &amp; Zoë
        /// Johnston", which does not say where one name ends. So the longest names that the server knows are used.
        /// </summary>
        private (List<List<MetadataArtist>> Credited, bool EveryoneFound) CreditedArtists(string name)
        {
            var credited = new List<List<MetadataArtist>>();
            var everyoneFound = true;

            var whole = ArtistsNamed(name);
            if (whole.Count > 0)
            {
                credited.Add(whole);
                return (credited, true);
            }

            var separators = NameSeparator.Matches(name);
            for (var first = 0; first <= separators.Count && separators.Count > 0;)
            {
                var start = first == 0 ? 0 : separators[first - 1].Index + separators[first - 1].Length;
                var next = first + 1;
                var known = false;
                for (var last = Math.Min(first + MaxNameParts - 1, separators.Count); last >= first && !known; last--)
                {
                    var end = last == separators.Count ? name.Length : separators[last].Index;
                    if (ArtistsNamed(name[start..end]) is { Count: > 0 } artists)
                    {
                        credited.Add(artists);
                        next = last + 1;
                        known = true;
                    }
                }

                everyoneFound &= known;
                first = next;
            }

            return (credited, everyoneFound);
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

        /// <returns>The albums that fit best: none, one, or several that nothing here tells apart ("Weezer").</returns>
        private static List<MetadataAlbum> Find(PlaylistAlbum wanted, IEnumerable<MetadataAlbum> albums)
        {
            var candidates = albums.Where(a => TypeRank(wanted.Kind, a.Type) != null).ToList();

            var best = Titles(wanted.Title)
                .Select(title => candidates
                    .Where(a => title.IsSoundtrack ? IsSameSoundtrack(a, title.Text, wanted.Title) : IsSameTitle(a, title.Text))
                    .GroupBy(a => (Type: TypeRank(wanted.Kind, a.Type), a.SecondaryTypes.Count))
                    .MinBy(same => same.Key)?
                    .OrderByDescending(a => a.ReleaseDate ?? DateTime.MinValue)
                    .ToList())
                .FirstOrDefault(same => same != null) ?? new List<MetadataAlbum>();

            // Singles are often listed again for a new version or guest. The newest is the likeliest.
            return wanted.Kind == ReleaseKind.Album ? best : best.Take(1).ToList();
        }

        /// <summary>
        /// MusicBrainz files "The Great Divide: The Last Of The Bugs" as an edition of "The Great Divide". The editions
        /// must have the full title, or any longer title would match.
        /// </summary>
        private List<MetadataAlbum> FindByEdition(PlaylistAlbum wanted, IEnumerable<MetadataAlbum> albums)
        {
            var title = Plain(wanted.Title);

            var hits = albums
                .Where(a => TypeRank(wanted.Kind, a.Type) != null && Plain(a.Title) is { Length: > 0 } start && title.StartsWith(start, StringComparison.Ordinal))
                .OrderByDescending(a => a.Title.Length)
                .ThenBy(a => TypeRank(wanted.Kind, a.Type))
                .Take(MaxEditionLookups)
                .Where(a => _metadata.GetEditionTitles(a.Id).Any(edition => Titles(wanted.Title).Any(t => IsSame(edition, t.Text) && !IsSame(a.Title, t.Text))))
                .ToList();

            return hits.Where(a => a.Type == hits[0].Type && IsSame(a.Title, hits[0].Title)).ToList();
        }

        /// <summary>One source may put the artist in the title: "Remixed" and "Shpongle Remixed" by Shpongle.</summary>
        private List<MetadataAlbum> FindWithoutArtistName(PlaylistAlbum wanted, MetadataArtist artist)
        {
            // "Shpongle Remixed", "Late Night Tales Presents Sasha: Scene Delete", "Café del Mar by Rue du Soleil - Essential Feelings".
            var name = new Regex(@"^(?<series>.*\b(presents|by)\s+)?" + Regex.Escape(artist.Name) + @"(\s*[:\u2013-]\s*|\s+)(?=\w)", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture);
            string WithoutName(string title) =>
                name.Match(title ?? string.Empty) is { Success: true } match && !OtherRecording.IsMatch(match.Groups["series"].Value) ? title[match.Length..] : title;

            return Find(wanted with { Title = WithoutName(wanted.Title) }, AlbumsOf(artist).Select(a => a with { Title = WithoutName(a.Title) }));
        }

        /// <summary>The title, then the title without its last brackets, and so on: "Visitor (Deluxe)", "Visitor".</summary>
        private static IEnumerable<(string Text, bool IsSoundtrack)> Titles(string title)
        {
            var isSoundtrack = false;
            yield return (title, false);

            var withoutGuest = GuestBrackets.Replace(title, string.Empty);
            if (withoutGuest.Length > 0 && withoutGuest != title)
            {
                title = withoutGuest;
                yield return (title, false);
            }

            while (TrailingBrackets.Match(title) is { Success: true, Index: > 0 } brackets)
            {
                // A film's "Title (Original Soundtrack)" is not the album "Title".
                var namesSoundtrack = SoundtrackBrackets.IsMatch(brackets.Value);
                if (!namesSoundtrack && (!SameRecording.IsMatch(brackets.Value) || OtherRecording.IsMatch(brackets.Value)))
                {
                    yield break;
                }

                isSoundtrack |= namesSoundtrack;
                title = title[..brackets.Index];
                yield return (title, isSoundtrack);
            }
        }

        /// <summary>
        /// How well a MusicBrainz type fits what Apple calls the release, best first, or null if it can't be the same one.
        /// The two draw the line between single and EP differently, and rarely call a single an album (see OtherKind).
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

        // Many artists have a "Greatest Hits", so a guest finds only those of various artists.
        private static bool IsCollection(MetadataAlbum album) =>
            album.SecondaryTypes.Contains("Soundtrack") || album.Artist.Name == VariousArtists;

        private static bool IsSameTitle(MetadataAlbum album, string title) =>
            IsSame(album.Title, title) || (album.Type is "EP" or "Single" && IsSame(TypeSuffix.Replace(album.Title ?? string.Empty, string.Empty), TypeSuffix.Replace(title, string.Empty)));

        private static bool IsSameSoundtrack(MetadataAlbum album, string title, string fullTitle) =>
            album.SecondaryTypes.Contains("Soundtrack")
            && (IsSameTitle(album, title) || (!fullTitle.Contains("score", StringComparison.OrdinalIgnoreCase) && IsSame(SoundtrackSuffix.Replace(album.Title ?? string.Empty, string.Empty), title)));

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
            text = Numbered.Replace(text ?? string.Empty, match => (match.Groups["volume"].Success ? "volume" : "part") + ToDigits(match.Groups["number"].Value));
            // Ed Sheeran's "×" is "x" at Apple.
            foreach (var c in text.Replace("&", "and").Replace('×', 'x').Normalize(NormalizationForm.FormKD))
            {
                // U+0300 to U+036F are the accents of Latin, Greek and Cyrillic. In other scripts such marks are vowels.
                // U+FE00 to U+FE0F only choose between an emoji's looks.
                if (char.IsLetterOrDigit(c) || (c is > '\u036F' and not (>= '\uFE00' and <= '\uFE0F') && char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark))
                {
                    plain.Append(char.ToLower(c, CultureInfo.InvariantCulture));
                }
            }

            return plain.ToString();
        }

        private static string ToDigits(string number)
        {
            var index = Math.Max(Array.FindIndex(RomanNumbers, n => n.Equals(number, StringComparison.OrdinalIgnoreCase)), Array.FindIndex(NumberWords, n => n.Equals(number, StringComparison.OrdinalIgnoreCase)));
            return index < 0 ? number : (index + 1).ToString(CultureInfo.InvariantCulture);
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
