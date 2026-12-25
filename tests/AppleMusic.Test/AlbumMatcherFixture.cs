using FluentAssertions;
using Lidarr.Plugin.AppleMusic.ImportLists;
using Moq;
using NUnit.Framework;

namespace AppleMusic.Test
{
    /// <summary>The names are real ones from Apple's Today's Hits playlist and Lidarr's metadata server in December 2026.</summary>
    [TestFixture]
    public class AlbumMatcherFixture
    {
        private static readonly string[] None = Array.Empty<string>();

        private Mock<ILidarrMetadata> _metadata;
        private AlbumMatcher _subject;

        [SetUp]
        public void Setup()
        {
            _metadata = new Mock<ILidarrMetadata>();
            _metadata.Setup(m => m.SearchArtists(It.IsAny<string>())).Returns(Array.Empty<MetadataArtist>());
            _metadata.Setup(m => m.GetAlbums(It.IsAny<string>())).Returns(Array.Empty<MetadataAlbum>());
            _metadata.Setup(m => m.SearchAlbums(It.IsAny<string>(), It.IsAny<string>())).Returns(Array.Empty<MetadataAlbum>());
            _metadata.Setup(m => m.GetEditions(It.IsAny<string>())).Returns(Array.Empty<MetadataEdition>());
            _subject = new AlbumMatcher(_metadata.Object);
        }

        private void GivenArtist(string name, params MetadataAlbum[] albums)
        {
            _metadata.Setup(m => m.SearchArtists(name)).Returns(new[] { new MetadataArtist(name, name, None) });
            _metadata.Setup(m => m.GetAlbums(name)).Returns(albums);
        }

        private static MetadataAlbum Album(string id, string title, string type = "Album", string date = "2026-01-01", params string[] secondary) =>
            new(id, title, type, secondary, DateTime.Parse(date));

        private static MetadataEdition[] Editions(params string[] titles) => titles.Select(t => new MetadataEdition(t, None)).ToArray();

        private static MetadataEdition[] WithSongs(params string[] songs) => new[] { new MetadataEdition("Any", songs) };

        private string Match(string artist, string title, ReleaseKind kind = ReleaseKind.Album, params string[] songs) =>
            _subject.Match(new PlaylistAlbum(artist, title, kind) { Songs = songs })?.AlbumMusicBrainzId;

        [Test]
        public void finds_an_album_that_the_name_search_misses()
        {
            GivenArtist("Drake", Album("other", "HABIBTI"), Album("iceman", "ICEMAN"));

            var item = _subject.Match(new PlaylistAlbum("Drake", "ICEMAN", ReleaseKind.Album));

            (item.Artist, item.ArtistMusicBrainzId, item.Album, item.AlbumMusicBrainzId).Should().Be(("Drake", "Drake", "ICEMAN", "iceman"));
            _metadata.Verify(m => m.SearchAlbums(It.IsAny<string>(), It.IsAny<string>()), Times.Never());
        }

        [Test]
        public void picks_the_artist_who_made_the_album_among_namesakes()
        {
            _metadata.Setup(m => m.SearchArtists("Steve Lacy")).Returns(new[]
            {
                new MetadataArtist("jazz", "Steve Lacy", None),
                new MetadataArtist("trio", "Steve Lacy Trio", None),
                new MetadataArtist("internet", "Steve Lacy", None)
            });
            _metadata.Setup(m => m.GetAlbums("jazz")).Returns(new[] { Album("a", "Soprano Sax") });
            _metadata.Setup(m => m.GetAlbums("trio")).Returns(new[] { Album("b", "Oh yeah?") });
            _metadata.Setup(m => m.GetAlbums("internet")).Returns(new[] { Album("c", "Oh yeah?") });

            Match("Steve Lacy", "Oh yeah?").Should().Be("c");
        }

        [Test]
        public void looks_at_exact_names_before_other_spellings()
        {
            _metadata.Setup(m => m.SearchArtists("ROSÉ")).Returns(new[] { new MetadataArtist("techno", "Rose", None), new MetadataArtist("blackpink", "ROSÉ", None) });
            _metadata.Setup(m => m.GetAlbums("techno")).Returns(new[] { Album("a", "new trick", "Single") });
            _metadata.Setup(m => m.GetAlbums("blackpink")).Returns(new[] { Album("b", "new trick", "Single") });

            Match("ROSÉ", "new trick", ReleaseKind.Single).Should().Be("b");
        }

        [Test]
        public void knows_an_artist_by_an_alias()
        {
            _metadata.Setup(m => m.SearchArtists("Kanye West")).Returns(new[] { new MetadataArtist("ye", "Ye", new[] { "Kanye West" }) });
            _metadata.Setup(m => m.GetAlbums("ye")).Returns(new[] { Album("a", "Graduation") });

            Match("Kanye West", "Graduation").Should().Be("a");
        }

        [Test]
        public void leading_the_in_an_artist_name_does_not_matter()
        {
            _metadata.Setup(m => m.SearchArtists("The Goo Goo Dolls")).Returns(new[] { new MetadataArtist("goo", "Goo Goo Dolls", None) });
            _metadata.Setup(m => m.GetAlbums("goo")).Returns(new[] { Album("a", "Dizzy Up the Girl") });

            Match("The Goo Goo Dolls", "Dizzy Up The Girl").Should().Be("a");
        }

        [Test]
        public void single_and_album_of_one_name_are_told_apart()
        {
            GivenArtist("Ella Langley", Album("single", "Dandelion", "Single"), Album("album", "Dandelion"));

            Match("Ella Langley", "Dandelion").Should().Be("album");
            Match("Ella Langley", "Dandelion", ReleaseKind.Single).Should().Be("single");
        }

        [TestCase(ReleaseKind.Album, "Single")]
        [TestCase(ReleaseKind.Single, "Album")]
        public void title_song_is_found_when_the_sources_disagree_on_what_is_a_single(ReleaseKind apple, string musicBrainz)
        {
            GivenArtist("Lila", Album("a", "Harbour", musicBrainz), Album("b", "Harbour (Night remix)", musicBrainz));

            _subject.Match(new PlaylistAlbum("Lila", "Harbour", apple) { Songs = new[] { "Harbour" } }).AlbumMusicBrainzId.Should().Be("a");
            _subject.Match(new PlaylistAlbum("Lila & Sofia", "Harbour", apple) { Songs = new[] { "Harbour" } }).AlbumMusicBrainzId.Should().Be("a");
            _subject.Match(new PlaylistAlbum("Lila", "Harbour", apple)).Should().BeNull();
        }

        [Test]
        public void type_is_only_ignored_for_an_artist_without_namesakes()
        {
            _metadata.Setup(m => m.SearchArtists("Lila")).Returns(new[] { new MetadataArtist("one", "Lila", None), new MetadataArtist("two", "Lila", None) });
            _metadata.Setup(m => m.GetAlbums("one")).Returns(new[] { Album("a", "Harbour", "Single") });

            GivenArtist("Sofia");

            _subject.Match(new PlaylistAlbum("Lila", "Harbour", ReleaseKind.Album) { Songs = new[] { "Harbour" } }).Should().BeNull();
            _subject.Match(new PlaylistAlbum("Lila & Sofia", "Harbour", ReleaseKind.Album) { Songs = new[] { "Harbour" } }).Should().BeNull();
        }

        [TestCase("Harbour", "Album", "Live", null)]
        [TestCase("Harbour", "Album", "Compilation", null)]
        [TestCase("Harbour (Night Remix)", "Single", "Remix", "a")]
        public void type_is_only_ignored_for_the_same_recording(string title, string type, string secondary, string expected)
        {
            GivenArtist("Lila", Album("a", title, type, "2026-01-01", secondary));
            var apple = type == "Album" ? ReleaseKind.Single : ReleaseKind.Album;

            var match = _subject.Match(new PlaylistAlbum("Lila", title, apple) { Songs = new[] { title } });

            (match?.AlbumMusicBrainzId).Should().Be(expected);
        }

        [Test]
        public void release_of_the_right_type_comes_first()
        {
            GivenArtist("Lila", Album("single", "Harbour", "Single"), Album("ep", "Harbour EP", "EP"));

            _subject.Match(new PlaylistAlbum("Lila", "Harbour", ReleaseKind.Album) { Songs = new[] { "Harbour" } }).AlbumMusicBrainzId.Should().Be("ep");
        }

        [Test]
        public void single_is_not_added_for_an_album_without_its_title_song()
        {
            GivenArtist("Noah Kahan", Album("single", "The Great Divide", "Single"));

            Match("Noah Kahan", "The Great Divide").Should().BeNull();
        }

        [Test]
        public void studio_album_wins_over_a_live_one_of_the_same_name()
        {
            GivenArtist("Artist", Album("live", "Title", "Album", "2026-02-02", "Live"), Album("studio", "Title"));

            Match("Artist", "Title").Should().Be("studio");
        }

        [TestCase("Choosin' Texas", "Choosin’ Texas")]
        [TestCase("Kiss All The Time. Disco, Occasionally.", "Kiss All the Time. Disco, Occasionally.")]
        [TestCase("Visitor (Deluxe)", "Visitor")]
        [TestCase("Visitor (Deluxe Version) [2026 Remaster]", "Visitor")]
        [TestCase("1989 (Taylor's Version) [Deluxe]", "1989 (Taylor’s version)")]
        [TestCase("Rock & Roll", "Rock and Roll")]
        [TestCase("Love ❤️", "Love ❤")]
        [TestCase("Disco (Reissue)", "Disco")]
        [TestCase("÷ (Deluxe)", "÷")]
        [TestCase("x (Deluxe Edition)", "×")]
        [TestCase("アルバム", "アルバム")]
        [TestCase("Never Ever (feat. Susanne Sundfør) [Edit]", "Never Ever")]
        [TestCase("Selected Ambient Works, Vol. II", "Selected Ambient Works, Volume II")]
        [TestCase("Reflective, Pt. 2", "Reflective, Part 2")]
        [TestCase("AUM, Vol. 2", "AUM Vol.II")]
        [TestCase("Biologica, Vol. 1 (Water)", "Biologica, Volume One (Water)")]
        [TestCase("Reflective, Pt. IV", "Reflective, Part 4")]
        [TestCase("Change the World (feat. Nicole Dash Jones) [Strings]", "Change The World (Strings)")]
        [TestCase("Remixed", "Artist Remixed")]
        [TestCase("Artist Remixes, Vol. I", "Remixes, Vol I")]
        [TestCase("Late Night Tales Presents Artist: Scene Delete", "Scene Delete")]
        [TestCase("Café del Mar by Artist - Essential Feelings", "Essential Feelings")]
        public void same_title_written_differently(string apple, string musicBrainz)
        {
            GivenArtist("Artist", Album("a", "Other"), Album("b", musicBrainz));

            Match("Artist", apple).Should().Be("b");
        }

        [TestCase("AUM, Vol. 2", "AUM, Vol. III")]
        [TestCase("AUM, Vol. 1", "AUM, Vol. 11")]
        [TestCase("AUM X", "AUM 10")]
        [TestCase("Change the World (feat. Nicole Dash Jones) [Strings]", "Change the World")]
        [TestCase("Artist & Friends", "Friends")]
        [TestCase("Artist", "Remixed")]
        [TestCase("Remixed by Artist: Scene Delete", "Scene Delete")]
        [TestCase("A Tribute to Artist: Scene Delete", "Scene Delete")]
        [TestCase("NO ME ARREPIENTO DE SENTIR TANTO", "Ya no te creo")]
        [TestCase("1989 (Taylor's Version)", "1989")]
        [TestCase("Rein Me In (Live at London Stadium)", "Rein Me In")]
        [TestCase("Dracula (Remixes)", "Dracula")]
        [TestCase("Disco (En Vivo)", "Disco")]
        [TestCase("Disco (Part II)", "Disco")]
        [TestCase("Disco (Reimagined)", "Disco")]
        [TestCase("Disco (Someone Edit)", "Disco")]
        [TestCase("Disco (Live Deluxe Edition)", "Disco")]
        [TestCase("ハハ", "パパ")]
        [TestCase("की", "का")]
        [TestCase("÷", "=")]
        [TestCase("(Deluxe)", "")]
        [TestCase("Disco (En Vivo Deluxe)", "Disco")]
        [TestCase("Disco (with the Royal Philharmonic Orchestra)", "Disco")]
        [TestCase("Disco (Piano Edition)", "Disco")]
        [TestCase("Disco (10th Anniversary Concert)", "Disco")]
        [TestCase("Disco (2018)", "Disco")]
        [TestCase("Disco (Original Motion Picture Soundtrack)", "Disco")]
        [TestCase("❤️", "☀️")]
        public void different_album_is_not_a_match(string apple, string musicBrainz)
        {
            GivenArtist("Artist", Album("a", musicBrainz));

            Match("Artist", apple).Should().BeNull();
        }

        [Test]
        public void newest_of_equal_singles_is_used()
        {
            GivenArtist("Tame Impala", Album("solo", "Dracula", "Single", "2025-09-24"), Album("jennie", "Dracula", "Single", "2026-02-06"));

            Match("Tame Impala", "Dracula (with JENNIE)", ReleaseKind.Single).Should().Be("jennie");
        }

        [Test]
        public void album_with_an_edition_of_the_full_title_matches()
        {
            GivenArtist("Noah Kahan", Album("single", "The Great Divide", "Single"), Album("album", "The Great Divide"), Album("the", "The"));
            _metadata.Setup(m => m.GetEditions("album")).Returns(Editions("The Great Divide", "The Great Divide: The Last Of The Bugs"));

            Match("Noah Kahan", "The Great Divide: The Last Of The Bugs").Should().Be("album");
            Match("Noah Kahan", "The Great Divide: Live in Boston").Should().BeNull();
        }

        [TestCase("Voyages EP", "EP")]
        [TestCase("Voyages - Single", "Single")]
        public void type_in_a_musicbrainz_title_does_not_matter(string title, string type)
        {
            GivenArtist("Artist", Album("a", title, type));

            Match("Artist", "Voyages", ReleaseKind.EP).Should().Be("a");
        }

        [Test]
        public void several_albums_of_one_name_are_not_guessed_at()
        {
            GivenArtist("Weezer", Album("blue", "Weezer", "Album", "1994-05-10"), Album("green", "Weezer", "Album", "2001-05-15"));
            _metadata.Setup(m => m.GetEditions("blue")).Returns(Editions("Weezer"));
            _metadata.Setup(m => m.GetEditions("green")).Returns(Editions("Weezer", "Weezer (Green Album)"));

            Match("Weezer", "Weezer").Should().BeNull();
            Match("Weezer", "Weezer (Deluxe Edition)").Should().BeNull();
            Match("Weezer", "Weezer (Green Album)").Should().Be("green");

            // Nor by a search that has only one of them, nor by an edition that both have.
            _metadata.Setup(m => m.SearchAlbums(It.IsAny<string>(), "Weezer")).Returns(new[] { Album("green", "Weezer") with { Artist = new MetadataArtist("Weezer", "Weezer", None) } });
            _metadata.Setup(m => m.GetEditions(It.IsAny<string>())).Returns(Editions("Weezer (Anthology)"));
            Match("Weezer", "Weezer").Should().BeNull();
            Match("Weezer", "Weezer (Anthology)").Should().BeNull();
        }

        [TestCase("Marshmello & Bastille", "Marshmello")]
        [TestCase("Bastille & Marshmello", "Marshmello")]
        [TestCase("Marshmello x Bastille", "Marshmello")]
        [TestCase("Someone Unknown, Marshmello & Bastille", "Marshmello")]
        [TestCase("Above & Beyond & Zoë Johnston", "Above & Beyond")]
        [TestCase("anamē & Above & Beyond", "Above & Beyond")]
        [TestCase("Earth, Wind & Fire & Marshmello", "Earth, Wind & Fire")]
        public void joint_name_is_taken_apart(string credit, string artist)
        {
            GivenArtist(artist, Album("a", "Happier", "Single"));

            Match(credit, "Happier", ReleaseKind.Single).Should().Be("a");
        }

        [Test]
        public void band_with_a_separator_in_its_name_is_not_taken_apart()
        {
            GivenArtist("Above & Beyond");
            GivenArtist("Above", Album("a", "Home"));
            GivenArtist("Beyond", Album("b", "Home"));

            Match("Above & Beyond", "Home").Should().BeNull();
            _subject.MatchArtists("Above & Beyond").Select(i => i.ArtistMusicBrainzId).Should().Equal("Above & Beyond");
            _subject.MatchArtists("Above & Beyond & Beyond").Select(i => i.ArtistMusicBrainzId).Should().Equal("Above & Beyond", "Beyond");
        }

        [Test]
        public void joint_name_is_not_guessed_at()
        {
            _metadata.Setup(m => m.SearchArtists("Sofia")).Returns(new[] { new MetadataArtist("s1", "Sofia", None), new MetadataArtist("s2", "Sofia", None) });
            _metadata.Setup(m => m.GetAlbums("s1")).Returns(new[] { Album("a", "Home") });
            GivenArtist("Marshmello", Album("b", "Home"), Album("d", "Joytime"));
            GivenArtist("Bastille", Album("c", "Home"));

            // Lila is unknown, so this may be a band, and Sofia is a common name.
            Match("Sofia & Lila", "Home").Should().BeNull();
            _subject.MatchArtists("Sofia & Lila").Should().BeEmpty();

            // With a Lila, the only album of that name is taken, but not one of two.
            GivenArtist("Lila");
            _subject = new AlbumMatcher(_metadata.Object);
            Match("Sofia & Lila", "Home").Should().Be("a");
            _metadata.Setup(m => m.GetAlbums("s2")).Returns(new[] { Album("a2", "Home") });
            _subject = new AlbumMatcher(_metadata.Object);
            Match("Sofia & Lila", "Home").Should().BeNull();

            // Both have one.
            Match("Marshmello & Bastille", "Home").Should().BeNull();
            Match("Bastille & Marshmello", "Joytime").Should().Be("d");
        }

        [Test]
        public void soundtrack_wins_over_a_studio_album_of_the_same_name()
        {
            GivenArtist("Artist", Album("studio", "Title"), Album("film", "Title", "Album", "2026-01-01", "Soundtrack"));

            Match("Artist", "Title (Original Motion Picture Soundtrack)").Should().Be("film");
            Match("Artist", "Title").Should().Be("studio");
        }

        [Test]
        public void soundtrack_is_worded_differently_but_a_score_is_another_album()
        {
            GivenArtist("Composer", Album("a", "Film: Music From the Motion Picture", "Album", "2026-01-01", "Soundtrack"), Album("c", "Film: Limited Event Series Soundtrack", "Album", "2026-01-01", "Soundtrack"), Album("b", "Film: Original Motion Picture Score", "Album", "2026-01-01", "Soundtrack"));

            Match("Composer", "Film (Original Soundtrack)").Should().Be("a");
            Match("Composer", "Film (Original Motion Picture Score)").Should().Be("b");
            Match("Composer", "Film (Complete Motion Picture Score)").Should().BeNull();
            Match("Composer", "Film (Original Broadway Cast Recording)").Should().BeNull();
        }

        [TestCase("Show (Music from the Series, Season 3)", "Show: Music From the Series, Season 2")]
        [TestCase("Show (Season Two: Original Series Soundtrack)", "Show")]
        [TestCase("Film (Music from the Motion Picture, Vol. 2)", "Film: Music From the Motion Picture")]
        [TestCase("Film (Music from the Motion Picture)", "Film: Music From the Motion Picture, Volume 2")]
        [TestCase("Film (Original Broadway Cast Recording)", "Film")]
        [TestCase("Show (Soundtrack From)", "Show: Music From the Limited Event Series")]
        [TestCase("Show (Music from the Series, Pt. 2)", "Show: Music From the Series")]
        [TestCase("Film (Korean Original Motion Picture Soundtrack)", "Film: Original Motion Picture Soundtrack")]
        [TestCase("Film (Deluxe Edition Soundtrack)", "Film")]
        [TestCase("Film (Original Motion Picture Score)", "Film: Original Motion Picture Soundtrack")]
        public void one_of_several_soundtracks_is_not_taken_for_another(string apple, string musicBrainz)
        {
            GivenArtist("Composer", Album("a", musicBrainz, "Album", "2026-01-01", "Soundtrack"));

            Match("Composer", apple).Should().BeNull();
        }

        [Test]
        public void guest_finds_an_album_of_someone_else_only_if_the_song_is_on_it()
        {
            var guest = new MetadataArtist("g", "Sheena Easton", None);
            var host = new MetadataArtist("h", "Kenny Rogers", None);
            var various = new MetadataArtist("v", "Various Artists", None);
            _metadata.Setup(m => m.SearchAlbums(It.IsAny<string>(), null)).Returns(new[]
            {
                Album("host", "Greatest Hits", "Album", "2026-01-01", "Compilation") with { Artist = host, Everyone = new[] { host, guest }, Editions = WithSongs("Duet", "Solo") },
                Album("various", "Party Hits", "Album", "2026-01-01", "Compilation") with { Artist = various, Everyone = new[] { various, guest }, Editions = WithSongs("Strut") },
                Album("untyped", "Ambient Layers") with { Artist = various, Everyone = new[] { various, guest }, Editions = WithSongs("Strut (12\" Mix)") },
                Album("others", "Night Layers") with { Artist = various, Everyone = new[] { various, host }, Editions = WithSongs("Strut") }
            });

            Match("Sheena Easton", "Greatest Hits", songs: "Strut").Should().BeNull();
            Match("Sheena Easton", "Greatest Hits").Should().BeNull();
            Match("Sheena Easton", "Greatest Hits", songs: "Duet").Should().Be("host");
            Match("Sheena Easton", "Party Hits", songs: "Strut").Should().Be("various");
            Match("Sheena Easton", "Ambient Layers", songs: "Strut").Should().Be("untyped");
            Match("Sheena Easton", "Night Layers", songs: "Strut").Should().BeNull();
        }

        [Test]
        public void songs_tell_albums_of_one_name_apart()
        {
            GivenArtist("Weezer", Album("blue", "Weezer", "Album", "1994-05-10"), Album("green", "Weezer", "Album", "2001-05-15"));
            _metadata.Setup(m => m.GetEditions("blue")).Returns(WithSongs("Say It Ain't So", "Surf Wax America"));
            _metadata.Setup(m => m.GetEditions("green")).Returns(WithSongs("Island in the Sun", "Photograph"));

            Match("Weezer", "Weezer", songs: "Say It Ain’t So (Remastered)").Should().Be("blue");
            Match("Weezer", "Weezer (Green Album)", songs: new[] { "Photograph", "Island in the Sun (feat. Someone) [Remastered]" }).Should().Be("green");
            Match("Weezer", "Weezer", songs: new[] { "Photograph", "Surf Wax America" }).Should().BeNull();
            Match("Weezer", "Weezer", songs: "Photograph (Live)").Should().BeNull();
        }

        [TestCase("Harbour (The Blue Album)", "Tide", "a")]
        [TestCase("Harbour (The Blue Album)", "Shore", null)]
        [TestCase("Harbour (Found Reels)", "Harbour (Found Reels)", null)]
        [TestCase("Harbour (The Blue Album)", "Harbour", null)]
        [TestCase("Harbour (2018)", "Tide", null)]
        [TestCase("Harbour (2018)", "Tide (2018)", "a")]
        [TestCase("Harbour (Act II)", "Tide", null)]
        [TestCase("Harbour (Vol. Two)", "Tide", null)]
        [TestCase("Harbour (Re-Recording)", "Tide", null)]
        [TestCase("Harbour (Lo-Fi)", "Tide", null)]
        [TestCase("Harbour (Live in Boston)", "Tide", null)]
        [TestCase("Harbour (Lila's Version)", "Tide", null)]
        [TestCase("Harbour (Reimagined)", "Tide", null)]
        [TestCase("Harbour [From \"Film\"]", "Tide", "a")]
        [TestCase("Harbour [From \"Film\"]", "Harbour (From \"Film\")", null)]
        public void unknown_brackets_are_ignored_if_the_songs_are_on_the_album(string title, string song, string expected)
        {
            GivenArtist("Lila", Album("a", "Harbour"));
            _metadata.Setup(m => m.GetEditions("a")).Returns(WithSongs("Harbour", "Tide", "Tide (2018)"));

            Match("Lila", title, songs: song).Should().Be(expected);
        }

        [TestCase("Lila", "Harbour Lights", "Lila Moon", "Harbour Lights", "Tide", "a")]
        [TestCase("Lila", "Harbour Lights", "Lila", "Harbour Lights: Songs for the Sea", "Tide", "a")]
        [TestCase("Lila", "Harbour: Season 6 (Music from the HBO Series)", "Lila", "Harbour: Music From the HBO Series, Season 6", "Tide", "a")]
        [TestCase("Lila", "Harbour: Season 6 (Music from the HBO Series)", "Lila", "Harbour: Music From the HBO Series, Season 7", "Tide", null)]
        [TestCase("Lila", "Harbour Lights", "Lila", "Harbour Lights with Friends", "Tide", null)]
        [TestCase("Lila", "Harbour Lights II", "Lila", "Harbour Lights", "Tide", null)]
        [TestCase("Lila", "Harbour Lights", "Lila", "Harbour Lights: Two", "Tide", null)]
        [TestCase("Lila", "Harbour Lights", "Lila Tribute Band", "Harbour Lights", "Tide", null)]
        [TestCase("Lila", "Harbour Lights (20 Year Edition)", "Lila", "Moon: Harbour Lights", "Tide", "a")]
        [TestCase("Lila", "Lights of the Harbour", "Lila", "The Harbour of Lights", "Tide", "a")]
        [TestCase("Lila", "Harbour Lights Part 3", "Lila", "Harbour Lights", "Tide", null)]
        [TestCase("Lila", "Harbour Lights, Vol. II", "Lila", "Harbour Lights Volume 2: Boston", "Tide", "a")]
        [TestCase("Lila", "Harbour Lights", "Lila Moon", "Harbour Lights", "Shore", null)]
        [TestCase("Lila", "Harbour Lights", "Lila Moon", "Harbour Lights", "Harbour Lights", null)]
        [TestCase("Lila", "Harbour Lights", "Lila Moon", "Harbour Lights at Night", "Tide", null)]
        [TestCase("Lila", "Harbour Lights", "Sofia", "Harbour Lights", "Tide", null)]
        [TestCase("Lila", "Harbour Lights", "Lila", "Harbour Lights Live", "Tide", null)]
        public void other_wording_of_the_artist_or_the_title_needs_the_song(string artist, string title, string otherArtist, string otherTitle, string song, string expected)
        {
            var other = new MetadataArtist("o", otherArtist, None);
            _metadata.Setup(m => m.SearchAlbums(title, null)).Returns(new[] { Album("a", otherTitle) with { Artist = other, Everyone = new[] { other }, Editions = WithSongs("Tide", "Harbour Lights") } });

            Match(artist, title, songs: song).Should().Be(expected);
        }

        [TestCase("Soundtrack", "a")]
        [TestCase("Remix", null)]
        public void song_from_a_film_is_matched_only_to_its_soundtrack(string secondary, string expected)
        {
            GivenArtist("Lila", Album("a", "Main Theme", "Single", "2001-01-01", secondary));
            _metadata.Setup(m => m.GetEditions("a")).Returns(WithSongs("Main Theme"));

            Match("Lila", "Main Theme (From “Film: Part 2”)", ReleaseKind.Single, "Main Theme (From “Film: Part 2”)").Should().Be(expected);
            Match("Lila", "Main Theme (From “Live”/Soundtrack Version)", ReleaseKind.Single, "Main Theme").Should().Be(expected);
            Match("Lila", "Main Theme (From “Film” - Live)", ReleaseKind.Single, "Main Theme").Should().BeNull();
        }

        [TestCase("Live", null)]
        [TestCase("Demo", null)]
        [TestCase("Compilation", "a")]
        public void songs_do_not_make_a_live_album_the_studio_one(string secondary, string expected)
        {
            var artist = new MetadataArtist("l", "Lila", None);
            var album = Album("a", "Harbour", "Album", "2026-01-01", secondary) with { Artist = artist, Everyone = new[] { artist }, Editions = WithSongs("Tide") };
            _metadata.Setup(m => m.SearchAlbums("Harbour: The Songs", null)).Returns(new[] { album });
            GivenArtist("Sofia", album);
            _metadata.Setup(m => m.GetEditions("a")).Returns(WithSongs("Tide"));

            Match("Lila", "Harbour: The Songs", songs: "Tide").Should().Be(expected);
            Match("Sofia", "Harbour (The Blue Album)", songs: "Tide").Should().Be(expected);
        }

        [Test]
        public void studio_album_comes_before_compilations_named_like_it()
        {
            GivenArtist("Lila", Album("1", "Lila", "Album", "2001-01-01", "Compilation"), Album("2", "Lila", "Album", "2001-01-01", "Compilation"),
                Album("3", "Lila", "Album", "2001-01-01", "Compilation"), Album("a", "Lila"));
            _metadata.Setup(m => m.GetEditions(It.IsAny<string>())).Returns(WithSongs("Tide"));

            Match("Lila", "Lila (The Blue Album)", songs: "Tide").Should().Be("a");
        }

        [Test]
        public void bootleg_is_taken_only_if_there_is_nothing_official()
        {
            GivenArtist("Lila", Album("1", "Harbour", "Album", "2026-01-01", "Bootleg"), Album("a", "Harbour", "Album", "2026-01-01", "Compilation", "Mixtape/Street"),
                Album("b", "Tide", "Album", "2026-01-01", "Bootleg"));

            Match("Lila", "Harbour").Should().Be("a");
            Match("Lila", "Tide").Should().Be("b");
        }

        [TestCase("Tide", "a")]
        [TestCase("Shore", null)]
        public void single_with_the_songs_is_taken_for_an_album(string song, string expected)
        {
            GivenArtist("Lila", Album("a", "Harbour", "Single"));
            _metadata.Setup(m => m.GetEditions("a")).Returns(WithSongs("Harbour", "Tide"));

            Match("Lila", "Harbour", songs: song).Should().Be(expected);
            Match("Lila", "Harbour (Deluxe Edition)", songs: "Harbour").Should().BeNull();
        }

        [TestCase("Işıl Kılıç", "Isil Kilic")]
        [TestCase("Łukasz Søn", "Lukasz Son")]
        public void letters_without_a_separate_accent_are_the_same_as_plain_ones(string there, string atApple)
        {
            _metadata.Setup(m => m.SearchArtists(atApple)).Returns(new[] { new MetadataArtist("l", there, None) });
            _metadata.Setup(m => m.GetAlbums("l")).Returns(new[] { Album("a", "Harbour") });

            Match(atApple, "Harbour").Should().Be("a");
        }

        [Test]
        public void title_song_does_not_decide_between_artists()
        {
            GivenArtist("Lila", Album("a", "Stay", "Single"));
            GivenArtist("Sofia", Album("b", "Stay", "Single"));
            _metadata.Setup(m => m.GetEditions("a")).Returns(WithSongs("Stay (radio mix)"));
            _metadata.Setup(m => m.GetEditions("b")).Returns(WithSongs("Stay", "Tide"));

            Match("Lila & Sofia", "Stay", ReleaseKind.Single, "Stay").Should().BeNull();
            Match("Lila & Sofia", "Stay", ReleaseKind.Single, "Tide").Should().Be("b");
        }

        [Test]
        public void edition_with_the_title_wins_over_another_with_the_song()
        {
            GivenArtist("Lila", Album("a", "Harbour"), Album("b", "Harbour"));
            _metadata.Setup(m => m.GetEditions("a")).Returns(new[] { new MetadataEdition("Harbour (The Blue Album)", new[] { "Tide (2001 mix)" }) });
            _metadata.Setup(m => m.GetEditions("b")).Returns(WithSongs("Tide"));

            Match("Lila", "Harbour (The Blue Album)", songs: "Tide").Should().Be("a");
        }

        [Test]
        public void other_wording_is_not_used_if_the_same_title_is_there_without_the_song()
        {
            var artist = new MetadataArtist("l", "Lila", None);
            _metadata.Setup(m => m.SearchAlbums("Harbour Lights", null)).Returns(new[]
            {
                Album("a", "Harbour Lights") with { Artist = artist, Everyone = new[] { artist }, Editions = WithSongs("Shore") },
                Album("b", "Harbour Lights in French") with { Artist = artist, Everyone = new[] { artist }, Editions = WithSongs("Tide") }
            });

            Match("Lila", "Harbour Lights", songs: "Tide").Should().BeNull();
        }

        [Test]
        public void release_without_a_title_is_passed_over()
        {
            GivenArtist("Artist", Album("a", null, "EP"), Album("b", "Voyages", "EP"));

            Match("Artist", "Voyages", ReleaseKind.EP).Should().Be("b");
        }

        [Test]
        public void guest_finds_a_soundtrack_but_not_a_studio_album_of_someone_else()
        {
            var composer = new MetadataArtist("d", "Dario Marianelli", None);
            var everyone = new[] { composer, new MetadataArtist("r", "Regina Spektor", None) };
            _metadata.Setup(m => m.SearchAlbums("Kubo (Original Motion Picture Soundtrack)", null)).Returns(new[]
            {
                Album("studio", "Kubo") with { Artist = composer, Everyone = everyone, Editions = WithSongs("Gently Weeps") },
                Album("other", "Kubo", "Album", "2026-01-01", "Soundtrack") with { Artist = composer, Everyone = new[] { composer }, Editions = WithSongs("Gently Weeps") },
                Album("kubo", "Kubo: Original Motion Picture Soundtrack", "Album", "2016-01-01", "Soundtrack") with { Artist = composer, Everyone = everyone, Editions = WithSongs("Gently Weeps") }
            });

            var item = _subject.Match(new PlaylistAlbum("Regina Spektor", "Kubo (Original Motion Picture Soundtrack)", ReleaseKind.Album) { Songs = new[] { "Gently Weeps" } });

            (item.ArtistMusicBrainzId, item.AlbumMusicBrainzId).Should().Be(("d", "kubo"));
            Match("Someone Else", "Kubo (Original Motion Picture Soundtrack)", songs: "Gently Weeps").Should().BeNull();
        }

        [Test]
        public void falls_back_to_the_album_search_only_for_the_same_artist_and_title()
        {
            var tribute = new MetadataArtist("t", "Tribute Band", None);
            var artist = new MetadataArtist("a", "KAROL G", None);
            _metadata.Setup(m => m.SearchAlbums("Tropicoqueta", "KAROL G")).Returns(new[]
            {
                Album("1", "Tropicoqueta") with { Artist = tribute },
                Album("2", "Ya no te creo") with { Artist = artist },
                Album("3", "Tropicoqueta") with { Artist = artist }
            });

            Match("KAROL G", "Tropicoqueta").Should().Be("3");
        }

        [Test]
        public void artist_is_looked_up_once()
        {
            GivenArtist("Drake", Album("a", "ICEMAN"), Album("b", "HABIBTI"));

            Match("Drake", "ICEMAN");
            Match("drake", "HABIBTI").Should().Be("b");

            _metadata.Verify(m => m.SearchArtists(It.IsAny<string>()), Times.Once());
            _metadata.Verify(m => m.GetAlbums(It.IsAny<string>()), Times.Once());
        }

        [Test]
        public void various_artists_are_not_looked_up_as_an_artist()
        {
            Match("Various Artists", "Soundtrack").Should().BeNull();

            _metadata.Verify(m => m.SearchArtists(It.IsAny<string>()), Times.Never());
        }
    }
}
