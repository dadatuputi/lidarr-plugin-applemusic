# Notes for coding agents

Read the charter first: https://github.com/dadatuputi/tools/blob/main/charter/CHARTER.md (past work reviewed: v1.3.0)

Known exception (C2, ZT8): reading more than 300 songs and private playlists uses Apple's undocumented web-player API.
The documented Apple Music API needs a paid developer membership. The README lists the risks. Tracked in #18.

Known exception (ZT4): the optional user token for private playlists lasts about 6 months and is kept in Lidarr's own
settings. We know of no shorter one. Tracked in #18.

Merging a new `<Version>` in `src/AppleMusic/AppleMusic.csproj` to `main` publishes a release that can't be undone for
people who install it (C5). Ask the owner before each one, and change the version in a pull request of its own.

Names of commits, pull requests and issues, and release version numbers, follow the shared standards: https://github.com/dadatuputi/tools/blob/main/STANDARDS.md

## Cleanup

| What | Removed by |
|---|---|
| Merged branches | The repository setting "Automatically delete head branches", which is on |
| Workflow artifacts | `retention-days` on every upload, 14 days at most |
| Branches without an open pull request | Nothing yet: the owner deletes them, as cloud sessions can't |
