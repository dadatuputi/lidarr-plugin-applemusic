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
            _metadata.Setup(m => m.GetEditionTitles(It.IsAny<string>())).Returns(None);
            _subject = new AlbumMatcher(_metadata.Object);
        }

        private void GivenArtist(string name, params MetadataAlbum[] albums)
        {
            _metadata.Setup(m => m.SearchArtists(name)).Returns(new[] { new MetadataArtist(name, name, None) });
            _metadata.Setup(m => m.GetAlbums(name)).Returns(albums);
        }

        private static MetadataAlbum Album(string id, string title, string type = "Album", string date = "2026-01-01", params string[] secondary) =>
            new(id, title, type, secondary, DateTime.Parse(date));

        private string Match(string artist, string title, ReleaseKind kind = ReleaseKind.Album) =>
            _subject.Match(new PlaylistAlbum(artist, title, kind))?.AlbumMusicBrainzId;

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

        [Test]
        public void single_is_never_added_for_an_album()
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
        [TestCase("÷ (Deluxe)", "÷")]
        [TestCase("x (Deluxe Edition)", "×")]
        [TestCase("アルバム", "アルバム")]
        public void same_title_written_differently(string apple, string musicBrainz)
        {
            GivenArtist("Artist", Album("a", "Other"), Album("b", musicBrainz));

            Match("Artist", apple).Should().Be("b");
        }

        [TestCase("NO ME ARREPIENTO DE SENTIR TANTO", "Ya no te creo")]
        [TestCase("1989 (Taylor's Version)", "1989")]
        [TestCase("Rein Me In (Live at London Stadium)", "Rein Me In")]
        [TestCase("Dracula (Remixes)", "Dracula")]
        [TestCase("÷", "=")]
        [TestCase("(Deluxe)", "")]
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
            _metadata.Setup(m => m.GetEditionTitles("album")).Returns(new[] { "The Great Divide", "The Great Divide: The Last Of The Bugs" });

            Match("Noah Kahan", "The Great Divide: The Last Of The Bugs").Should().Be("album");
            Match("Noah Kahan", "The Great Divide: Live in Boston").Should().BeNull();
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
