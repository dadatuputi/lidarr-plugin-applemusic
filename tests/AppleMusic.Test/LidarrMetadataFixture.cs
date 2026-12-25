using System.Net;
using FluentAssertions;
using Lidarr.Plugin.AppleMusic.ImportLists;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Http;
using NzbDrone.Core.MetadataSource;

namespace AppleMusic.Test
{
    [TestFixture]
    public class LidarrMetadataFixture
    {
        private Mock<IHttpClient> _http;
        private List<string> _urls;
        private LidarrMetadata _subject;

        [SetUp]
        public void Setup()
        {
            var builder = new Mock<IMetadataRequestBuilder>();
            builder.Setup(b => b.GetRequestBuilder()).Returns(new HttpRequestBuilder("https://metadata.test/{route}").CreateFactory());
            _http = new Mock<IHttpClient>();
            _urls = new List<string>();
            _subject = new LidarrMetadata(_http.Object, builder.Object, TimeSpan.Zero);
        }

        private void GivenAnswers(params (HttpStatusCode Status, string Body)[] answers)
        {
            var queue = new Queue<(HttpStatusCode Status, string Body)>(answers);
            _http.Setup(h => h.Get(It.IsAny<HttpRequest>())).Returns((HttpRequest request) =>
            {
                _urls.Add(request.Url.FullUri);
                var (status, body) = queue.Dequeue();
                return new HttpResponse(request, new HttpHeader(), body, status);
            });
        }

        [Test]
        public void reads_the_albums_of_an_artist()
        {
            // The server writes this part in Pascal case and the rest in lower case.
            GivenAnswers((HttpStatusCode.OK, """{"id":"a","artistname":"Drake","Albums":[{"Id":"b","Title":"ICEMAN","Type":"Album","ReleaseDate":"2026-05-15","SecondaryTypes":["Live"]},{"Id":"c","Title":"X","Type":"EP","ReleaseDate":null},{"Id":"d","Title":"X","Type":"EP","ReleaseStatuses":["Bootleg"]}]}"""));

            var albums = _subject.GetAlbums("a");

            _urls.Should().Equal("https://metadata.test/artist/a");
            albums.Select(x => (x.Id, x.Title, x.Type, x.ReleaseDate)).Should().Equal(("b", "ICEMAN", "Album", new DateTime(2026, 5, 15)), ("c", "X", "EP", null), ("d", "X", "EP", null));
            albums.Select(x => string.Join(", ", x.SecondaryTypes)).Should().Equal("Live", "", "Bootleg");
        }

        [Test]
        public void album_search_gives_the_artist_of_each_album()
        {
            GivenAnswers((HttpStatusCode.OK, """[{"id":"b","title":"ICEMAN","type":"Album","artistid":"a","artists":[{"id":"z","artistname":"Guest"},{"id":"a","artistname":"Drake","artistaliases":["Drizzy"]}],"Releases":[{"Title":"ICEMAN (Deluxe)","Tracks":[{"TrackName":"Intro"}]},{"Title":"ICEMAN","Status":"Bootleg"}]},{"id":"d","title":"X","type":"Album","Releases":[{"Title":"X","Status":"Bootleg"}]}]"""));

            var albums = _subject.SearchAlbums("ICEMAN ", "Drake");
            var album = albums[0];

            _urls.Should().Equal("https://metadata.test/search?type=album&query=iceman&artist=drake&includeTracks=1");
            album.Artist.Id.Should().Be("a");
            album.Artist.Aliases.Should().Equal("Drizzy");
            album.Everyone.Select(a => a.Name).Should().Equal("Guest", "Drake");
            album.Editions.Select(e => (e.Title, string.Join(", ", e.Songs))).Should().Equal(("ICEMAN (Deluxe)", "Intro"), ("ICEMAN", ""));
            albums.Select(a => string.Join(", ", a.SecondaryTypes)).Should().Equal("", "Bootleg");
        }

        [Test]
        public void album_search_without_an_artist_asks_for_anyone()
        {
            GivenAnswers((HttpStatusCode.OK, "[]"));

            _subject.SearchAlbums("ICEMAN", null).Should().BeEmpty();

            _urls.Should().Equal("https://metadata.test/search?type=album&query=iceman&includeTracks=1");
        }

        [Test]
        public void short_outage_is_waited_out()
        {
            GivenAnswers((HttpStatusCode.InternalServerError, ""), (HttpStatusCode.OK, """[{"id":"a","artistname":"Bruno Mars"}]"""));

            _subject.SearchArtists("Bruno Mars").Single().Name.Should().Be("Bruno Mars");
        }

        [Test]
        public void long_outage_is_an_error_and_not_an_empty_answer()
        {
            GivenAnswers(Enumerable.Repeat((HttpStatusCode.ServiceUnavailable, ""), 4).ToArray());

            Assert.Throws<MetadataLookupException>(() => _subject.SearchArtists("Bruno Mars")).Message.Should().Contain("503");
        }

        [Test]
        public void unknown_id_is_an_empty_answer()
        {
            GivenAnswers((HttpStatusCode.NotFound, ""));

            _subject.GetEditions("gone").Should().BeEmpty();
        }
    }
}
