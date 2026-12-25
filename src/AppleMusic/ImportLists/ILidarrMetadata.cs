namespace Lidarr.Plugin.AppleMusic.ImportLists
{
    /// <param name="Id">MusicBrainz artist id.</param>
    /// <param name="Name">Artist name.</param>
    /// <param name="Aliases">Other names of the artist.</param>
    public record MetadataArtist(string Id, string Name, IReadOnlyList<string> Aliases);

    /// <param name="Id">MusicBrainz release group id, which is what Lidarr calls an album.</param>
    /// <param name="Title">Album title.</param>
    /// <param name="Type">Album, EP, Single, Broadcast or Other.</param>
    /// <param name="SecondaryTypes">Such as Live, Remix or Compilation, and Bootleg if it was never released officially. Empty for a studio album.</param>
    /// <param name="ReleaseDate">First release, or null if unknown.</param>
    /// <param name="Artist">The album's artist, or null if the call was for the albums of one.</param>
    /// <param name="Everyone">Every artist on the album, guests too. Set only for search results.</param>
    /// <param name="Editions">Its releases. Set only for search results.</param>
    public record MetadataAlbum(string Id, string Title, string Type, IReadOnlyList<string> SecondaryTypes, DateTime? ReleaseDate, MetadataArtist Artist = null, IReadOnlyList<MetadataArtist> Everyone = null, IReadOnlyList<MetadataEdition> Editions = null);

    /// <param name="Title">Title of this edition, which can differ from the album's own.</param>
    /// <param name="Songs">Titles of the songs on it.</param>
    public record MetadataEdition(string Title, IReadOnlyList<string> Songs);

    /// <summary>Lidarr's metadata server did not answer.</summary>
    public class MetadataLookupException : Exception
    {
        public MetadataLookupException(string message, Exception inner = null)
            : base(message, inner)
        {
        }
    }

    /// <summary>The metadata server that Lidarr itself uses. Every call throws <see cref="MetadataLookupException"/> if it does not answer.</summary>
    public interface ILidarrMetadata
    {
        /// <summary>Artists with this or a similar name, best match first.</summary>
        IReadOnlyList<MetadataArtist> SearchArtists(string name);

        /// <summary>Everything the artist released.</summary>
        IReadOnlyList<MetadataAlbum> GetAlbums(string artistId);

        /// <summary>
        /// Albums with this or a similar title, best match first. Misses many that <see cref="GetAlbums"/> lists. With an artist,
        /// only those the server files under that name; null is anyone.
        /// </summary>
        IReadOnlyList<MetadataAlbum> SearchAlbums(string title, string artist);

        /// <summary>The album's editions with their songs.</summary>
        IReadOnlyList<MetadataEdition> GetEditions(string albumId);
    }
}
