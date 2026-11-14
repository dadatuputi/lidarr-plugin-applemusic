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
- A **public** Apple Music playlist link (Share > Copy Link). Private library playlists can't be read.

## Install

System > Plugins > paste `https://github.com/dadatuputi/lidarr-plugin-applemusic` > Install, then
restart Lidarr.

## Set up

Settings > Import Lists > + > **Apple Music Playlist**.

| Setting | Meaning |
| --- | --- |
| Playlist URLs | One or more `https://music.apple.com/<country>/playlist/<name>/pl.<id>` links. |
| Add Items As | **Albums** (default): each song becomes the album it is on, de-duplicated. **Artists**: only the artists. |
| Read Past 300 Songs (advanced) | On by default. See "How it reads Apple Music". |

Suggested first run: **Monitor = None**, **Search on add = off**, then review what Lidarr matched before
switching to **Specific Album** and turning search on.

Notes:

- Lidarr matches each item by name (album title + artist, first search result). Expect a few
  mismatches or misses; Lidarr logs items it can't find.
- Apple's " - Single" and " - EP" suffixes are stripped before matching. Singles and EPs are still
  skipped if your **Metadata Profile** doesn't allow them.
- The list refreshes at most once a day.
- If any playlist can't be read, the whole sync is skipped rather than acting on a partial list.

## How it reads Apple Music

1. It loads the public playlist page from `music.apple.com`, which holds up to 300 songs.
2. For longer playlists, it reads the rest from Apple's catalog API (`amp-api.music.apple.com`) using
   the web player's own token, taken from the Apple Music website on each run. This is undocumented,
   is not a token issued to this project, and may conflict with Apple's terms. Turn off
   **Read Past 300 Songs** to only read the first 300.

No Apple account, cookies or developer key is used.

## Development

Everything builds in GitHub Actions; no local .NET install is needed. `.github/workflows/build.yml`:

1. builds against Lidarr at the commit pinned in `Submodules/Lidarr` (tag `v3.1.6.5079`),
2. runs the unit tests,
3. starts a throwaway Lidarr container with the plugin installed, checks the import list appears and
   that its Test reads a live public playlist,
4. on a `v*` tag, publishes a release with `Lidarr.Plugin.AppleMusic-v<version>.net8.0.zip`, which is
   what Lidarr's plugin installer looks for.

To build locally anyway: `git submodule update --init --recursive`, then
`dotnet build Lidarr.Plugin.AppleMusic.sln -c Release` (.NET 8 SDK).

Layout follows [Tubifarry](https://github.com/TypNull/Tubifarry).

## Disclosure

This code was written with an AI assistant (Claude).

## License

MIT
