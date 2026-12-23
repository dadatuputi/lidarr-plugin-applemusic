using FluentAssertions;
using Lidarr.Plugin.AppleMusic.ImportLists;
using NUnit.Framework;

namespace AppleMusic.Test
{
    [TestFixture]
    public class PlaylistItemMapperFixture
    {
        private static readonly PlaylistTrack[] Tracks =
        {
            new("Song A", "Artist 1", "Album X"),
            new("Song B", "Artist 1", "Album X"),
            new("Song C", "Artist 1", "Other Song - Single"),
            new("Song D", "Artist 2", "Album Y - EP"),
            new("Song E", "artist 2", "album y"),
            new("Song F", "", "No Artist"),
            new("Song G", "Artist 3", null),
        };

        [Test]
        public void albums_are_unique_per_artist_and_album()
        {
            var items = PlaylistItemMapper.Map(Tracks, AppleMusicAddItemsAs.Albums);

            items.Select(i => (i.Artist, i.Album)).Should().Equal(
                ("Artist 1", "Album X"),
                ("Artist 1", "Other Song"),
                ("Artist 2", "Album Y"));
        }

        [Test]
        public void artists_mode_emits_artist_only_items()
        {
            var items = PlaylistItemMapper.Map(Tracks, AppleMusicAddItemsAs.Artists);

            items.Select(i => i.Artist).Should().Equal("Artist 1", "Artist 2", "Artist 3");
            items.Should().OnlyContain(i => i.Album == null);
        }

        private static readonly PlaylistTrack[] Credits =
        {
            new("Song H", "Drake & Don Toliver", "Album Z", "Drake", new[] { "Drake", "Don Toliver" }),
            new("Song I", "Ellie Goulding", "Soundtrack", "Various Artists"),
        };

        [Test]
        public void artists_mode_uses_each_song_artist_not_the_album_artist()
        {
            PlaylistItemMapper.Map(Credits, AppleMusicAddItemsAs.Artists).Select(i => i.Artist)
                .Should().Equal("Drake", "Don Toliver", "Ellie Goulding");
        }

        [Test]
        public void albums_mode_prefers_the_album_artist()
        {
            PlaylistItemMapper.Map(Credits, AppleMusicAddItemsAs.Albums).Select(i => (i.Artist, i.Album))
                .Should().Equal(("Drake", "Album Z"), ("Various Artists", "Soundtrack"));
        }

        [Test]
        public void guest_on_one_song_does_not_list_the_album_twice()
        {
            var tracks = new PlaylistTrack[]
            {
                new("Song J", "Cardi B", "Invasion of Privacy"),
                new("Song K", "Cardi B, Bad Bunny & J Balvin", "Invasion of Privacy", null, new[] { "Cardi B", "Bad Bunny", "J Balvin" }),
            };

            PlaylistItemMapper.Map(tracks, AppleMusicAddItemsAs.Albums).Select(i => (i.Artist, i.Album))
                .Should().Equal(("Cardi B", "Invasion of Privacy"));
        }

        [Test]
        public void joint_album_is_one_item_whether_or_not_the_album_artist_is_known()
        {
            var tracks = new PlaylistTrack[]
            {
                new("Drip Too Hard", "Lil Baby & Gunna", "Drip Harder", null, new[] { "Lil Baby", "Gunna" }),
                new("Close Friends", "Lil Baby", "Drip Harder", "Lil Baby & Gunna"),
                new("September", "Earth, Wind & Fire", "The Best Of", "Earth, Wind & Fire"),
            };

            PlaylistItemMapper.Map(tracks, AppleMusicAddItemsAs.Albums).Select(i => (i.Artist, i.Album))
                .Should().Equal(("Lil Baby", "Drip Harder"), ("Earth, Wind & Fire", "The Best Of"));
        }

        [TestCase("Thriller", "Thriller")]
        [TestCase("Hello - Single", "Hello")]
        [TestCase("Something - EP", "Something")]
        [TestCase("Re-Up - Remastered", "Re-Up - Remastered")]
        [TestCase("  Spaced  ", "Spaced")]
        public void cleans_apple_release_type_suffix(string input, string expected)
        {
            PlaylistItemMapper.CleanAlbumTitle(input).Should().Be(expected);
        }
    }
}
