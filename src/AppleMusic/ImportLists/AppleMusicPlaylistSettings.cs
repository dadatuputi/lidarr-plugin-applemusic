using FluentValidation;
using NzbDrone.Core.Annotations;
using NzbDrone.Core.ImportLists;
using NzbDrone.Core.Validation;

namespace Lidarr.Plugin.AppleMusic.ImportLists
{
    public enum AppleMusicAddItemsAs
    {
        [FieldOption(Label = "Albums")]
        Albums = 0,

        [FieldOption(Label = "Artists")]
        Artists = 1
    }

    public class AppleMusicPlaylistSettingsValidator : AbstractValidator<AppleMusicPlaylistSettings>
    {
        public AppleMusicPlaylistSettingsValidator()
        {
            RuleFor(c => c)
                .Must(c => HasAny(c.PlaylistUrls) || HasAny(c.LibraryPlaylists))
                .WithName("Playlist URLs")
                .WithMessage("Add at least one Apple Music playlist URL or library playlist");

            RuleFor(c => c.UserToken)
                .NotEmpty()
                .When(c => HasAny(c.LibraryPlaylists))
                .WithMessage("Library playlists need an Apple Music user token");

            RuleForEach(c => c.PlaylistUrls)
                .Must(url => AppleMusicPlaylist.PlaylistUrl.TryParse(url, out _, out _))
                .When(c => c.PlaylistUrls != null)
                .WithMessage("'{PropertyValue}' is not a public Apple Music playlist URL (https://music.apple.com/<country>/playlist/<name>/pl.<id>)");
        }

        private static bool HasAny(IEnumerable<string> values) => values != null && values.Any(v => !string.IsNullOrWhiteSpace(v));
    }

    public class AppleMusicPlaylistSettings : IImportListSettings
    {
        private static readonly AppleMusicPlaylistSettingsValidator Validator = new();

        public AppleMusicPlaylistSettings()
        {
            BaseUrl = "https://music.apple.com";
            PlaylistUrls = Array.Empty<string>();
            LibraryPlaylists = Array.Empty<string>();
            AddItemsAs = (int)AppleMusicAddItemsAs.Albums;
            ReadAllPages = true;
        }

        public string BaseUrl { get; set; }

        [FieldDefinition(0, Label = "Playlist URLs", Type = FieldType.Tag, Placeholder = "https://music.apple.com/us/playlist/name/pl.u-xxxx", HelpText = "Public Apple Music playlist links (Share > Copy Link).")]
        public IEnumerable<string> PlaylistUrls { get; set; }

        [FieldDefinition(1, Label = "Add Items As", Type = FieldType.Select, SelectOptions = typeof(AppleMusicAddItemsAs), HelpText = "Albums: add the album each song is on. Artists: add only the artists, each artist of a collaboration on their own (pair with Monitor = None or Entire Artist).")]
        public int AddItemsAs { get; set; }

        [FieldDefinition(2, Label = "Read Past 300 Songs", Type = FieldType.Checkbox, Advanced = true, HelpText = "Apple's public page lists only the first 300 songs. When on, the rest are read from Apple's web player API using the token the Apple Music website itself uses. Turn off to read only the first 300.")]
        public bool ReadAllPages { get; set; }

        [FieldDefinition(3, Label = "Library Playlists", Type = FieldType.Tag, Placeholder = "Favorite Songs", HelpText = "Optional. Names of playlists in your own Apple Music library, including private ones. If two have the same name, use the id that Test shows. Needs the user token below.")]
        public IEnumerable<string> LibraryPlaylists { get; set; }

        [FieldDefinition(4, Label = "Apple Music User Token", Type = FieldType.Password, Privacy = PrivacyLevel.Password, HelpText = "Only for Library Playlists. Sign in at music.apple.com and copy the token with the snippet in the plugin README. It lasts about 6 months.", HelpLink = "https://github.com/dadatuputi/lidarr-plugin-applemusic#private-library-playlists")]
        public string UserToken { get; set; }

        public NzbDroneValidationResult Validate() => new(Validator.Validate(this));
    }
}
