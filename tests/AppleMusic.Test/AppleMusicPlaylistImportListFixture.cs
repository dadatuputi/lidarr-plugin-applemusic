using FluentAssertions;
using Lidarr.Plugin.AppleMusic.ImportLists;
using Moq;
using NLog;
using NUnit.Framework;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.ImportLists;
using NzbDrone.Core.Parser;

namespace AppleMusic.Test
{
    [TestFixture]
    public class AppleMusicPlaylistImportListFixture
    {
        private const string Url1 = "https://music.apple.com/us/playlist/one/pl.u-aaaa";
        private const string Url2 = "https://music.apple.com/us/playlist/two/pl.u-bbbb";

        private Mock<IPlaylistReader> _reader;
        private Mock<ILidarrMetadata> _metadata;
        private Mock<IImportListStatusService> _status;
        private AppleMusicPlaylistSettings _settings;
        private AppleMusicPlaylistImportList _subject;

        [SetUp]
        public void Setup()
        {
            _reader = new Mock<IPlaylistReader>();

            // A server that knows every artist and album.
            _metadata = new Mock<ILidarrMetadata>();
            _metadata.Setup(m => m.SearchArtists(It.IsAny<string>())).Returns(Array.Empty<MetadataArtist>());
            _metadata.Setup(m => m.SearchAlbums(It.IsAny<string>(), null)).Returns(Array.Empty<MetadataAlbum>());
            _metadata.Setup(m => m.SearchAlbums(It.IsAny<string>(), It.IsNotNull<string>()))
                     .Returns((string title, string artist) => new[] { new MetadataAlbum("id of " + title, title, "Album", Array.Empty<string>(), null, new MetadataArtist("id of " + artist, artist, Array.Empty<string>())) });
            _status = new Mock<IImportListStatusService>();
            _settings = new AppleMusicPlaylistSettings { PlaylistUrls = new[] { Url1, Url2 } };

            _subject = new AppleMusicPlaylistImportList(_reader.Object, _metadata.Object, _status.Object, Mock.Of<IConfigService>(), Mock.Of<IParsingService>(), LogManager.GetLogger("test"))
            {
                Definition = new ImportListDefinition { Id = 7, Name = "Apple", Settings = _settings }
            };
        }

        private void GivenPlaylist(string url, params PlaylistTrack[] tracks)
        {
            _reader.Setup(r => r.ReadAsync(url, It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                   .ReturnsAsync(new PlaylistReadResult(url, tracks));
        }

        private void GivenLibrary(params LibraryPlaylistInfo[] playlists)
        {
            _settings.PlaylistUrls = Array.Empty<string>();
            _settings.UserToken = " token ";
            _reader.Setup(r => r.ListLibraryAsync("token", It.IsAny<CancellationToken>())).ReturnsAsync(playlists);
            _reader.Setup(r => r.ReadLibraryPlaylistAsync("token", It.IsAny<string>(), It.IsAny<CancellationToken>()))
                   .ReturnsAsync((string _, string id, CancellationToken _) => new PlaylistReadResult(id, new[] { new PlaylistTrack("a", "Artist", "Album of " + id) }));
        }

        [Test]
        public void fetch_merges_playlists_into_unique_albums()
        {
            GivenPlaylist(Url1, new PlaylistTrack("a", "Artist", "Album"), new PlaylistTrack("b", "Artist", "Album - Single"));
            GivenPlaylist(Url2, new PlaylistTrack("c", "Artist", "Album"), new PlaylistTrack("d", "Other", "Record"));

            var items = _subject.Fetch();

            items.Select(i => (i.Artist, i.Album)).Should().Equal(("Artist", "Album"), ("Other", "Record"));
            items.Should().OnlyContain(i => i.ImportListId == 7 && i.ImportList == "Apple" && i.AlbumMusicBrainzId == "id of " + i.Album && i.ArtistMusicBrainzId == "id of " + i.Artist);
            _status.Verify(s => s.RecordSuccess(7), Times.Once());
        }

        [Test]
        public void unknown_album_and_failed_lookup_are_left_out()
        {
            GivenPlaylist(Url1, new PlaylistTrack("a", "Artist", "Unknown"), new PlaylistTrack("b", "Artist", "Failing"));
            GivenPlaylist(Url2, new PlaylistTrack("c", "Artist", "Album"));
            _metadata.Setup(m => m.SearchAlbums("Unknown", "Artist")).Returns(Array.Empty<MetadataAlbum>());
            _metadata.Setup(m => m.SearchAlbums("Failing", "Artist")).Throws(new MetadataLookupException("500"));

            _subject.Fetch().Select(i => i.Album).Should().Equal("Album");
            _status.Verify(s => s.RecordSuccess(7), Times.Once());
        }

        [TestCase(1, 1, AppleMusicAddItemsAs.Albums)]
        [TestCase(20, 5, AppleMusicAddItemsAs.Albums)]
        [TestCase(20, 5, AppleMusicAddItemsAs.Artists)]
        public void metadata_server_that_is_down_fails_the_sync(int artists, int lookups, AppleMusicAddItemsAs what)
        {
            _settings.AddItemsAs = (int)what;
            GivenPlaylist(Url1, Enumerable.Range(0, artists).Select(i => new PlaylistTrack("a", "Artist " + i, "Album")).ToArray());
            GivenPlaylist(Url2);
            _metadata.Setup(m => m.SearchArtists(It.IsAny<string>())).Throws(new MetadataLookupException("503"));

            Assert.Throws<MetadataLookupException>(() => _subject.Fetch());

            _metadata.Verify(m => m.SearchArtists(It.IsAny<string>()), Times.Exactly(lookups));
            _status.Verify(s => s.RecordFailure(7, It.IsAny<TimeSpan>()), Times.Once());
        }

        [Test]
        public void one_artist_the_server_fails_on_does_not_stop_the_rest()
        {
            GivenPlaylist(Url1, Enumerable.Range(0, 20).Select(i => new PlaylistTrack("a", "Broken", "Album " + i)).ToArray());
            GivenPlaylist(Url2, Enumerable.Range(0, 9).Select(i => new PlaylistTrack("a", "Fine " + i, "Record " + i)).ToArray());
            _metadata.Setup(m => m.SearchArtists("Broken")).Throws(new MetadataLookupException("500"));

            _subject.Fetch().Should().HaveCount(9);
        }

        [Test]
        public void artists_get_their_ids_and_unknown_ones_are_left_out()
        {
            _settings.AddItemsAs = (int)AppleMusicAddItemsAs.Artists;
            GivenPlaylist(Url1, new PlaylistTrack("a", "Known & Unknown", "x", null, new[] { "Known", "Unknown" }));
            GivenPlaylist(Url2);
            _metadata.Setup(m => m.SearchArtists("Known")).Returns(new[] { new MetadataArtist("other", "Knowing", Array.Empty<string>()), new MetadataArtist("k", "Known", Array.Empty<string>()) });

            _subject.Fetch().Select(i => (i.Artist, i.ArtistMusicBrainzId, i.Album)).Should().Equal(("Known", "k", null));
        }

        [Test]
        public void one_album_found_twice_is_listed_once()
        {
            GivenPlaylist(Url1, new PlaylistTrack("a", "Artist", "Album (Deluxe)"), new PlaylistTrack("b", "Artist", "Album"));
            GivenPlaylist(Url2);
            _metadata.Setup(m => m.SearchAlbums("Album (Deluxe)", "Artist")).Returns(_metadata.Object.SearchAlbums("Album", "Artist"));

            _subject.Fetch().Should().ContainSingle();
        }

        [Test]
        public void fetch_passes_read_all_pages_setting()
        {
            _settings.ReadAllPages = false;
            GivenPlaylist(Url1);
            GivenPlaylist(Url2);

            _subject.Fetch();

            _reader.Verify(r => r.ReadAsync(It.IsAny<string>(), false, It.IsAny<CancellationToken>()), Times.Exactly(2));
        }

        [Test]
        public void fetch_fails_whole_sync_when_any_playlist_fails()
        {
            GivenPlaylist(Url1, new PlaylistTrack("a", "Artist", "Album"));
            _reader.Setup(r => r.ReadAsync(Url2, It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                   .ThrowsAsync(new HttpRequestException("404"));

            Assert.Throws<PlaylistReadException>(() => _subject.Fetch()).Message.Should().Contain(Url2).And.Contain("404");

            _status.Verify(s => s.RecordFailure(7, It.IsAny<TimeSpan>()), Times.Once());
            _status.Verify(s => s.RecordSuccess(It.IsAny<int>()), Times.Never());
        }

        [Test]
        public void fetch_includes_library_playlists_with_user_token()
        {
            GivenLibrary(new LibraryPlaylistInfo("p.1", "Favorite Songs"), new LibraryPlaylistInfo("p.2", "Other"));
            _settings.LibraryPlaylists = new[] { " favorite songs " };

            var items = _subject.Fetch();

            items.Select(i => (i.Artist, i.Album)).Should().Equal(("Artist", "Album of p.1"));
        }

        [Test]
        public void same_named_library_playlists_must_be_picked_by_id()
        {
            GivenLibrary(new LibraryPlaylistInfo("p.1", "Chill"), new LibraryPlaylistInfo("p.2", "Chill"));

            _settings.LibraryPlaylists = new[] { "Chill" };
            _subject.Test().Errors.Should().ContainSingle(e => e.ErrorMessage.Contains("p.1, p.2"));

            _settings.LibraryPlaylists = new[] { "p.2" };
            _subject.Fetch().Select(i => i.Album).Should().Equal("Album of p.2");
        }

        [Test]
        public void name_split_at_a_comma_gets_the_id_as_a_hint()
        {
            GivenLibrary(new LibraryPlaylistInfo("p.1", "Rock, Pop & Soul"), new LibraryPlaylistInfo("p.2", "Jazz"));
            _settings.LibraryPlaylists = new[] { "Rock", "Pop & Soul" };

            _subject.Test().Errors.Should().ContainSingle(e => e.ErrorMessage.Contains("Rock, Pop & Soul = p.1") && !e.ErrorMessage.Contains("Jazz"));
        }

        [Test]
        public void slow_answer_is_reported_in_words()
        {
            GivenPlaylist(Url1);
            _reader.Setup(r => r.ReadAsync(Url2, It.IsAny<bool>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TaskCanceledException());

            Assert.Throws<PlaylistReadException>(() => _subject.Fetch()).Message.Should().Contain("took too long");
        }

        [Test]
        public void unknown_library_playlist_fails_before_reading_any()
        {
            GivenLibrary(new LibraryPlaylistInfo("p.1", "Chill"));
            _settings.LibraryPlaylists = new[] { "Chill", "Nope" };

            Assert.Throws<PlaylistReadException>(() => _subject.Fetch()).Message.Should().Contain("'Nope'");
            _reader.Verify(r => r.ReadLibraryPlaylistAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never());
        }

        [Test]
        public void expired_user_token_fails_sync_and_test_with_clear_message()
        {
            _settings.LibraryPlaylists = new[] { "Favorite Songs" };
            _settings.UserToken = "token";
            GivenPlaylist(Url1);
            GivenPlaylist(Url2);
            _reader.Setup(r => r.ListLibraryAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                   .ThrowsAsync(new AppleMusicSignInExpiredException(new Exception("401")));

            Assert.Throws<AppleMusicSignInExpiredException>(() => _subject.Fetch());
            _status.Verify(s => s.RecordFailure(7, It.IsAny<TimeSpan>()), Times.Once());

            var result = _subject.Test();
            result.IsValid.Should().BeFalse();
            result.Errors.Should().ContainSingle(e => e.PropertyName == nameof(AppleMusicPlaylistSettings.UserToken) && e.ErrorMessage.Contains("sign-in expired"));
        }

        [Test]
        public void library_playlists_need_a_user_token()
        {
            new AppleMusicPlaylistSettings { LibraryPlaylists = new[] { "Favorite Songs" } }.Validate().IsValid.Should().BeFalse();
            new AppleMusicPlaylistSettings { LibraryPlaylists = new[] { "Favorite Songs" }, UserToken = "t" }.Validate().IsValid.Should().BeTrue();
        }

        [TestCase("https://music.apple.com/us/playlist/favorite-songs/pl.u-EXAMPLE12345", true)]
        [TestCase("https://music.apple.com/gb/playlist/todays-hits/pl.f4d106fed2bd41149aaacabb233eb5eb?l=en", true)]
        [TestCase("https://music.apple.com/us/album/thriller/269572838", false)]
        [TestCase("https://open.spotify.com/playlist/abc", false)]
        public void settings_validate_playlist_urls(string url, bool valid)
        {
            new AppleMusicPlaylistSettings { PlaylistUrls = new[] { url } }.Validate().IsValid.Should().Be(valid);
        }

        [Test]
        public void settings_require_a_playlist()
        {
            new AppleMusicPlaylistSettings().Validate().IsValid.Should().BeFalse();
        }

        [Test]
        public void defaults_to_albums_and_reading_all_pages()
        {
            var settings = new AppleMusicPlaylistSettings();
            settings.AddItemsAs.Should().Be((int)AppleMusicAddItemsAs.Albums);
            settings.ReadAllPages.Should().BeTrue();
        }
    }
}
