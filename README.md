# Lidarr Apple Music plugin

An import list for [Lidarr](https://lidarr.audio) that reads **public Apple Music playlists** and adds
the albums (or artists) on them to Lidarr. Lidarr then searches your own indexers and download
clients as usual. Apple's audio is never downloaded.

Reading the playlist is done by the standalone library
[applemusic-playlist-scraper](https://github.com/dadatuputi/applemusic-playlist-scraper), bundled into
the plugin DLL.

## Requirements

- A Lidarr build with plugin support (System > Plugins exists), version 3.1.6.5079 or later.
  Built and tested against Lidarr `v3.1.6.5079` (linuxserver `3.1.6.5079-ls47`).
- A **public** Apple Music playlist link (Share > Copy Link), or, for private playlists in your own
  library, an Apple Music user token (see "Private library playlists").

## Install

System > Plugins > paste `https://github.com/dadatuputi/lidarr-plugin-applemusic` > Install, then
restart Lidarr.

## Set up

Settings > Import Lists > + > **Apple Music Playlist**.

| Setting | Meaning |
| --- | --- |
| Playlist URLs | One or more `https://music.apple.com/<country>/playlist/<name>/pl.<id>` links. |
| Add Items As | **Albums** (default): each song becomes the album it is on, de-duplicated. **Artists**: only the artists, with each artist of a collaboration on their own (library playlists give only joint names; see the notes below). |
| Read Past 300 Songs (advanced) | On by default. See "How it reads Apple Music". |
| Library Playlists | Optional. Names (or `p.` ids) of playlists in your own library, public or private. |
| Apple Music User Token | Needed only for Library Playlists. |

Suggested first run: **Monitor = Specific Album** and **Search for New Items = off**. The matched albums then appear
under Wanted > Missing (one that isn't out yet appears on its release date), and nothing is downloaded. Unmonitor any
you don't want, press **Search All** there for the rest, then turn **Search for New Items** on for later additions.
**Monitor = None** adds the albums unmonitored, so Lidarr doesn't show which ones came from the playlist.

**Test** answers with a green check mark for a moment when it can read every playlist, and with a message when it can't.

Notes:

- Albums are matched by looking through the artist's releases on Lidarr's own metadata server, and Lidarr gets the exact
  id of each. An album that isn't there is skipped and tried again at the next sync. Lidarr's log names each one
  skipped.
- Library playlists give joint names such as "Artist A & Artist B". The plugin looks up the whole name first, then each
  artist in it. It takes an album only if it is the only one of that title among all of them, or the only one that has
  the playlist's songs. A song that is named like the album doesn't decide between two artists. If the server doesn't
  know everyone in the name, an artist who shares a name with others isn't used.
- If several of an artist's albums fit equally well (up to five with the same title, such as Weezer's), the plugin takes
  the only one that has all the playlist's songs from that album, and otherwise skips them rather than guess; of singles
  and EPs it takes the newest. Of two artists with the same name, it takes the first that has the album.
- If only the artist or only the title is written differently ("Lila" and "Lila Moon", or a subtitle added), the album
  is taken when it has those songs, and one of them isn't just named like the album. Live, remix and demo versions,
  parts and volumes still count as other albums.
- A song on someone else's album is matched to it when Lidarr's metadata server lists the song's artist on it, and it is a
  soundtrack, a compilation by various artists, or an album with that song. Lidarr then adds the album's own artist, such
  as the composer or Various Artists.
- A single is matched to a single or EP, and an album to an album or EP. Only if there is none, an album is matched to
  the single of that name or the other way round, as Apple and MusicBrainz sometimes disagree on which it is. The
  release must be named after a song on the playlist, or have the playlist's songs, one of them named differently. The
  artist must then be the only one of that name. A deluxe edition counts as its album.
- With **Add Items As** set to Artists, artists are matched by name or alias only, so expect a few namesakes. One that isn't
  on Lidarr's metadata server is skipped, and so is a joint name when any artist in it isn't.
- The list refreshes once a day. After a failed read Lidarr tries again sooner, waiting longer each time.
- If any playlist can't be read in full, the whole sync is skipped rather than acting on a partial list. The one exception is a playlist of more than 5000 songs: the first 5000 are used.
- Requests to Apple use the proxy set in Lidarr under Settings > General.

## Private library playlists

Optional. Reads playlists from your own library (including private ones) with your Apple Music
user token, the same token the Apple Music website uses after you sign in.

1. Sign in at <https://music.apple.com> in a desktop browser.
2. On that tab, run this (paste it into the address bar as a bookmark's URL and click the bookmark, or
   paste the part after `javascript:` into the browser console):

   ```
   javascript:(()=>{const t=MusicKit.getInstance().musicUserToken;if(!t){alert('Sign in to Apple Music first');return}navigator.clipboard.writeText(t).then(()=>alert('Apple Music user token copied'))})()
   ```

3. Paste it into **Apple Music User Token** and list the playlist names under **Library Playlists**,
   exactly as they appear in Apple Music. Test the list. If two playlists have the same name, the Test
   shows their ids; enter the id of the one you want. Do the same for a name with a comma, which Lidarr splits in two.

The token lasts about 6 months, and signing out of music.apple.com may end it sooner. When Apple
rejects it, the sync fails with "Apple Music sign-in expired" (nothing is added or removed); repeat
the steps above. Treat the token like a password: it can read your Apple Music library.

Risk: this calls Apple's private web-player API with your account's token. It is outside Apple's
terms; Apple could block it, or in theory act on the account. The plugin only reads, once a day.

## How it reads Apple Music

1. It loads the public playlist page from `music.apple.com`, which holds up to 300 songs.
2. For longer playlists, it reads the rest from Apple's catalog API (`amp-api.music.apple.com`) using
   the web player's own token, taken from the Apple Music website on each run. This is undocumented,
   is not a token issued to this project, and may conflict with Apple's terms. Turn off
   **Read Past 300 Songs** to only read the first 300.

For public playlists no Apple account, cookies or developer key is used.

## Development

Everything builds in GitHub Actions; no local .NET install is needed. `.github/workflows/build.yml`, by way of
`lidarr-compat.yml`:

1. builds against Lidarr at the commit pinned in `Submodules/Lidarr` (tag `v3.1.6.5079`),
2. runs the unit tests,
3. starts a throwaway Lidarr container with the plugin installed, checks the import list appears, that
   its Test reads a live public playlist, and that Lidarr gets the items when it syncs the list,
4. on `main`, when `<Version>` in `src/AppleMusic/AppleMusic.csproj` has no release yet, tags the commit and publishes a release with `Lidarr.Plugin.AppleMusic-v<version>.net8.0.zip` (Lidarr 3) and
   the same build as `.net10.0.zip` (Lidarr 4), which are what Lidarr's plugin installer looks for.

`.github/workflows/lidarr-compat.yml` watches for new Lidarr releases (stable and develop) once a day. When
there is one, it runs the latest plugin release (or, before the first release, a fresh build) in the new
version, the oldest supported version and the newest five others, then opens an issue labelled
`lidarr-update` with the results, assigned to the repo owner. A version without a clear result (it could not be tested, or
the oldest supported version failed too) is tried again the next day. Pull requests run the same tests without opening an issue; pushes to main, releases included,
test only the oldest supported version. GitHub only runs the daily check from the repo's default branch, and turns it
off after 60 days without activity in the repo. `keepalive.yml` renews it twice a month while it is still on, which
should prevent that. If it still stops, enable it in the Actions tab.

`.github/workflows/e2e.yml` takes the whole path a user takes, on Lidarr 3 and 4: install from the Plugins page,
set up a list in the browser, sync public playlists, then failures, update and uninstall (`tests/e2e/`). It runs on
every pull request. Private playlists need a personal token, so CI does not test them; run
`tests/e2e/e2e.py private` by hand with Docker.

To build locally anyway: `git submodule update --init --recursive`, then
`dotnet build Lidarr.Plugin.AppleMusic.sln @Directory.Build.rsp -c Release` (.NET 8 SDK).

Layout follows [Tubifarry](https://github.com/TypNull/Tubifarry).

`.github/workflows/check-release.yml` runs after each release. It installs the published release from GitHub on Lidarr 3
and 4, both new and as an update from the release before it.

To require the tests before a merge to `main`, require the checks `passed`, `build`, `Lidarr 3` and `Lidarr 4`. The names of the
others change with the Lidarr versions.

## Disclosure

This code was written with an AI assistant (Claude).

## License

MIT
