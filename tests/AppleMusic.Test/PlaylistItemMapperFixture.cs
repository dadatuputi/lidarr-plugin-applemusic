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
