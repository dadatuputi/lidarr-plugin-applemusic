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
        private Mock<IImportListStatusService> _status;
        private AppleMusicPlaylistSettings _settings;
        private AppleMusicPlaylistImportList _subject;

        [SetUp]
        public void Setup()
        {
            _reader = new Mock<IPlaylistReader>();
            _status = new Mock<IImportListStatusService>();
            _settings = new AppleMusicPlaylistSettings { PlaylistUrls = new[] { Url1, Url2 } };

            _subject = new AppleMusicPlaylistImportList(_reader.Object, _status.Object, Mock.Of<IConfigService>(), Mock.Of<IParsingService>(), LogManager.GetLogger("test"))
            {
                Definition = new ImportListDefinition { Id = 7, Name = "Apple", Settings = _settings }
            };
        }

        private void GivenPlaylist(string url, params PlaylistTrack[] tracks)
        {
            _reader.Setup(r => r.ReadAsync(url, It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                   .ReturnsAsync(new PlaylistReadResult(url, tracks, false));
        }

        [Test]
        public void fetch_merges_playlists_into_unique_albums()
        {
            GivenPlaylist(Url1, new PlaylistTrack("a", "Artist", "Album"), new PlaylistTrack("b", "Artist", "Album - Single"));
            GivenPlaylist(Url2, new PlaylistTrack("c", "Artist", "Album"), new PlaylistTrack("d", "Other", "Record"));

            var items = _subject.Fetch();

            items.Select(i => (i.Artist, i.Album)).Should().Equal(("Artist", "Album"), ("Other", "Record"));
            items.Should().OnlyContain(i => i.ImportListId == 7 && i.ImportList == "Apple");
            _status.Verify(s => s.RecordSuccess(7), Times.Once());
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

            Assert.Throws<HttpRequestException>(() => _subject.Fetch());

            _status.Verify(s => s.RecordFailure(7, It.IsAny<TimeSpan>()), Times.Once());
            _status.Verify(s => s.RecordSuccess(It.IsAny<int>()), Times.Never());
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
