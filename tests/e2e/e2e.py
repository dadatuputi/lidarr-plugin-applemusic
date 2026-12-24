#!/usr/bin/env python3
"""End-to-end test of the plugin in a throwaway Lidarr. Never point this at a real one.

  e2e.py public  IMAGE ZIP_DIR OUT_DIR   install, set up in the browser, sync, failures, update, uninstall
  e2e.py private IMAGE ZIP_DIR OUT_DIR   a private playlist named "Lidarr E2E Test" (or $PRIVATE_PLAYLIST) in the
                                         library of $APPLE_MUSIC_USER_TOKEN. Run by hand; CI has no token.

ZIP_DIR holds the plugin's release zips. OUT_DIR gets summary.md and, for "public", screenshots.
The private run prints counts only: no song, album, artist or playlist id, and never Lidarr's log.
"""
import os
import pathlib
import re
import sys
import time
import traceback

from apple_page import compare, expected_albums
from lidarr import IMPLEMENTATION, Lidarr, OWNER, REPO, REPO_URL, field

MIN_LIDARR = re.search(r"AssemblyVersion=(\S+)", (pathlib.Path(__file__).parents[2] / "Directory.Build.rsp").read_text())[1]
# Apple-curated public playlists.
SHORT = "https://music.apple.com/us/playlist/todays-hits/pl.f4d106fed2bd41149aaacabb233eb5eb"
LONG = "https://music.apple.com/us/playlist/10-years-of-apple-music-top-songs/pl.c125e4b2998a4015abbe6b9ae90d5479"
LONG_COUNT = 500
MISSING = "https://music.apple.com/us/playlist/gone/pl.00000000000000000000000000000000"
PRIVATE_PLAYLIST = os.environ.get("PRIVATE_PLAYLIST", "Lidarr E2E Test")


class Report:
    def __init__(self, out, private):
        self.out, self.private, self.rows, self.failed = pathlib.Path(out), private, [], False
        self.out.mkdir(parents=True, exist_ok=True)

    def check(self, name, step):
        """Runs one step. It passes by returning a short description and fails by raising."""
        try:
            self._row("PASS", name, step())
            return True
        except Exception as e:
            # Private runs: an unexpected error may quote playlist data, so show only its type.
            quiet = self.private and not isinstance(e, AssertionError)
            self._row("FAIL", name, type(e).__name__ if quiet else str(e) or type(e).__name__)
            if not self.private and not isinstance(e, AssertionError):
                traceback.print_exc()
            self.failed = True
            return False

    def note(self, name, text):
        self._row("NOTE", name, text)

    def _row(self, result, name, text):
        text = " ".join(str(text).split())[:1500]
        self.rows.append((result, name, text))
        print(f"{result} {name}: {text}", flush=True)

    def save(self, title):
        cells = "".join("| {} | {} | {} |\n".format(*(c.replace("|", "\\|") for c in row)) for row in self.rows)
        text = f"### {title}\n\n| Result | Check | Detail |\n| --- | --- | --- |\n{cells}\n"
        (self.out / "summary.md").write_text(text)
        if path := os.environ.get("GITHUB_STEP_SUMMARY"):
            with open(path, "a") as f:
                f.write(text)


def last(pattern, text):
    found = re.findall(pattern, text)
    assert found, f"Lidarr's log has no line matching: {pattern}"
    return found[-1]


def sync_result(log):
    return tuple(int(n) for n in last(r"Items found: (\d+), Artists added: (\d+), Albums added: (\d+)", log))


def installed(lidarr):
    return next((p for p in lidarr.get("system/plugins") if p["githubUrl"] == REPO_URL), None)


def install_by_api(lidarr):
    lidarr.run("InstallPlugin", githubUrl=REPO_URL)
    lidarr.restart()
    assert installed(lidarr), "Lidarr does not list the plugin after installing it"


def public(lidarr, report):
    from ui import Browser

    shots = report.out / "screenshots"

    def install():
        with Browser(lidarr.url, shots) as ui:
            ui.install_plugin(REPO_URL)
        lidarr.restart()
        plugin = installed(lidarr)
        assert plugin, "Lidarr does not list the plugin after installing it"
        built = lidarr.build_version()
        assert plugin["installedVersion"].startswith(built), f"built {built} but Lidarr shows {plugin['installedVersion']}"
        assert not plugin["updateAvailable"], f"Lidarr offers an update to {plugin['availableVersion']} right after installing"
        return f"Lidarr {lidarr.get('system/status')['version']} installed v{plugin['installedVersion']} from its Plugins page"

    if not report.check("Install from System > Plugins", install):
        return

    lidarr.call("POST", "rootfolder", {
        "name": "Music", "path": "/music", "defaultQualityProfileId": 1, "defaultMetadataProfileId": 1,
        "defaultMonitorOption": "none", "defaultNewItemMonitorOption": "none"})

    def set_up():
        with Browser(lidarr.url, shots) as ui:
            ui.open_new_list()
            ui.page.locator('input[name="name"]').fill("Today's Hits")
            ui.type_tags("Playlist URLs", SHORT)
            ui.choose("Monitor", "Specific Album")
            ui.shot("3-list-form")
            assert ui.group("Apple Music User Token").locator("input").get_attribute("type") == "password", "the token box shows its text"
            test = ui.press_and_wait("Test", "/importlist/test")
            assert test.ok, f"Test answered HTTP {test.status}: {test.text()[:300]}"
            saved = ui.press_and_wait("Save", "/importlist")
            assert saved.ok, f"Save answered HTTP {saved.status}: {saved.text()[:300]}"
            ui.page.wait_for_timeout(1500)
            ui.shot("4-list-saved")
        config = next(c for c in lidarr.get("importlist") if c["implementation"] == IMPLEMENTATION)
        assert list(field(config, "playlistUrls")) == [SHORT], f"saved URLs are {field(config, 'playlistUrls')}"
        assert config["shouldMonitor"] == "specificAlbum", f"saved Monitor is {config['shouldMonitor']}"
        assert config["enableAutomaticAdd"], "Enable Automatic Add is off by default, so the list would never sync"
        return "added, tested and saved a list in the browser"

    if not report.check("Set up a list in the browser", set_up):
        lidarr.call("POST", "importlist?forceSave=true", lidarr.list_config("Today's Hits", playlistUrls=[SHORT]))
    list_id = lidarr.get("importlist")[0]["id"]

    def names_with_spaces():
        with Browser(lidarr.url, shots) as ui:
            ui.open_new_list()
            ui.type_tags("Library Playlists", "Road Trip", "Rock & Soul")
            tags = ui.tags("Library Playlists")
            ui.shot("5-library-names")
        assert tags == ["Road Trip", "Rock & Soul"], f"typing two playlist names gave {tags}"
        return "names with spaces are kept whole"

    report.check("Type library playlist names in the browser", names_with_spaces)

    count, expected = expected_albums(SHORT)

    def sync():
        time.sleep(5)
        lidarr.wait_idle()
        log = lidarr.log()
        read, unique = (int(n) for n in last(r"Apple Music: (\d+) tracks became (\d+) unique albums", log))
        assert (read, unique) == (count, len(expected)), \
            f"the page has {count} songs on {len(expected)} albums, the plugin read {read} on {unique}"
        found, artists, albums = sync_result(log)
        assert albums > 0, "Lidarr added no albums"
        return f"{read} songs, {unique} albums; Lidarr added {albums} albums and {artists} artists"

    report.check("First sync", sync)

    def right_albums():
        found, missing, extra = compare(expected, lidarr.library()[1])
        report.note("Skipped, not on Lidarr's metadata server", "; ".join(f"{a} - {t}" for a, t in missing) or "none")
        # The plugin knows more spellings of a title than compare() does, so one or two of these can be right.
        report.note("Added under another title or artist", "; ".join(f"{a} - {t}" for a, t in extra) or "none")
        assert len(extra) <= 2, f"added albums that are not on the playlist: {extra}"
        # The server lists some new releases late, but by far not half of a chart.
        assert len(found) > len(expected) / 2, f"only {len(found)} of {len(expected)} albums added"
        return f"{len(found)} of {len(expected)} added, and {len(extra)} under another title or artist"

    report.check("Right albums added", right_albums)

    def again():
        before = [len(x) for x in lidarr.library()]
        lidarr.run("ImportListSync", definitionId=list_id)
        assert [len(x) for x in lidarr.library()] == before, "the library changed"
        return "a second sync added nothing"

    report.check("Sync again", again)

    def daily():
        reads = lidarr.log().count("Apple Music: ")
        lidarr.restart()
        config = lidarr.get(f"importlist/{list_id}")
        assert list(field(config, "playlistUrls")) == [SHORT], "the list lost its URL"
        lidarr.run("ImportListSync")
        assert lidarr.log().count("Apple Music: ") == reads, "a scheduled sync read Apple Music again within 24 hours"
        return "settings kept, and a scheduled sync the same day does not contact Apple"

    report.check("Restart", daily)

    def rejects():
        bad = {
            "album link": dict(playlistUrls=["https://music.apple.com/us/album/thriller/269572838"]),
            "Spotify link": dict(playlistUrls=["https://open.spotify.com/playlist/abc"]),
            "nothing filled in": {},
            "library playlist without a token": dict(libraryPlaylists=["Mix"]),
            "playlist that does not exist": dict(playlistUrls=[MISSING]),
            "rejected token": dict(libraryPlaylists=["Mix"], userToken="not-a-real-token"),
        }
        for what, fields in bad.items():
            messages = lidarr.test_list(lidarr.list_config("Bad", **fields))
            report.note(f"Message for: {what}", " / ".join(messages))
            assert messages, f"Test passed with: {what}"
        assert "sign-in expired" in messages[0], "a rejected token does not say that the sign-in expired"
        return f"{len(bad)} bad settings are refused"

    report.check("Bad settings", rejects)

    def fails_later(message, **settings):
        """Breaks the saved list, syncs it, checks that nothing changes in the library, and repairs it."""
        before = [len(x) for x in lidarr.library()]
        syncs = lidarr.log().count("Items found: ")
        original = dict(playlistUrls=[SHORT], libraryPlaylists=[], userToken="")
        lidarr.break_list(list_id, **{**original, **settings})
        try:
            lidarr.run("ImportListSync", definitionId=list_id)
            log = lidarr.log()
            shown = field(lidarr.get(f"importlist/{list_id}"), "userToken")
        finally:
            lidarr.break_list(list_id, **original)
        assert message in log, f"Lidarr's log does not say: {message}"
        assert log.count("Items found: ") == syncs and [len(x) for x in lidarr.library()] == before, "it acted on a partial list"
        return log, shown

    def deleted_playlist():
        fails_later("404 Not Found", playlistUrls=[SHORT, MISSING])
        return "one unreadable playlist of two stops that list's sync, says so in the log, and nothing is changed"

    report.check("A playlist disappears later", deleted_playlist)

    def expired_token():
        secret = "e2e-not-a-real-token-5f1c"
        log, shown = fails_later("sign-in expired", libraryPlaylists=["Mix"], userToken=secret)
        assert shown == "********", "Lidarr's API returns the token"
        assert secret not in log, "the token is in Lidarr's log"
        return "the log says the sign-in expired, and the token is masked in the API and absent from trace logs"

    report.check("The token expires later", expired_token)

    def long_playlist():
        results = []
        for everything, songs in ((True, LONG_COUNT), (False, 300)):
            saved = lidarr.call("POST", "importlist?forceSave=true", lidarr.list_config(
                "Long", "none", playlistUrls=[LONG], readAllPages=everything, addItemsAs=1))
            # Lidarr then looks up every artist, which takes minutes and tests nothing of ours: stop at the plugin's part.
            pattern = rf"Apple Music: {songs} tracks became (\d+) unique artists"
            for _ in range(60):
                if found := re.findall(pattern, lidarr.log()):
                    break
                time.sleep(2)
            else:
                got = re.findall(r"Apple Music: \d+ tracks became \d+ unique artists", lidarr.log())
                raise AssertionError(f"expected {songs} songs, the log has {got}")
            results.append(f"{songs} songs by {found[-1]} artists")
            lidarr.call("DELETE", f"importlist/{saved['id']}")
            lidarr.restart()
        assert "has more than the 300 tracks read" in lidarr.log(), "no warning that songs past 300 were left out"
        return f"reads {results[0]}; with Read Past 300 Songs off, {results[1]} and a warning"

    report.check("Long playlist, as artists", long_playlist)

    def update():
        newer = "99.0.0"
        lidarr.publish(newer)
        plugin = installed(lidarr)
        assert plugin["updateAvailable"], f"no update offered; available version is {plugin['availableVersion']}"
        install_by_api(lidarr)
        assert f"v{newer} installed" in lidarr.log(), "Lidarr did not install the update"
        assert lidarr.get(f"importlist/{list_id}"), "the list is gone after updating"
        return "a newer release is offered and installs over the old one, and the list survives"

    report.check("Update", update)

    def uninstall():
        lidarr.run("UninstallPlugin", githubUrl=REPO_URL)
        lidarr.restart()
        assert not installed(lidarr), "still listed after uninstalling"
        assert not (lidarr.work / "config/plugins" / OWNER / REPO).exists(), "files left behind"
        lidarr.get("importlist")
        install_by_api(lidarr)
        config = lidarr.get(f"importlist/{list_id}")
        assert list(field(config, "playlistUrls")) == [SHORT], "the list lost its settings"
        return "Lidarr runs without it, and reinstalling brings the list back"

    report.check("Uninstall and reinstall", uninstall)


def private(lidarr, report):
    token = os.environ["APPLE_MUSIC_USER_TOKEN"].strip()
    install_by_api(lidarr)
    lidarr.call("POST", "rootfolder", {
        "name": "Music", "path": "/music", "defaultQualityProfileId": 1, "defaultMetadataProfileId": 1,
        "defaultMonitorOption": "none", "defaultNewItemMonitorOption": "none"})
    config = lidarr.list_config("Private", libraryPlaylists=[PRIVATE_PLAYLIST], userToken=token)

    def reads():
        messages = " ".join(lidarr.test_list(config))
        assert "sign-in expired" not in messages, "Apple rejected the token"
        assert "No playlist named" not in messages, f"the token works, but the library has no playlist named '{PRIVATE_PLAYLIST}'"
        # library playlist ids and names are not for the log.
        safe = re.sub(r"p\.\w+", "p.***", messages.replace(token, "***").split("Similar:")[0])
        assert not messages, f"the list's Test failed: {safe[:400]}"
        return "Apple accepted the token from a server, and the playlist was found"

    if not report.check("Read the private playlist", reads):
        return

    def sync():
        lidarr.call("POST", "importlist?forceSave=true", config)
        time.sleep(5)
        lidarr.wait_idle()
        log = lidarr.log()
        songs, unique = (int(n) for n in last(r"Apple Music: (\d+) tracks became (\d+) unique albums", log))
        found, artists, albums = sync_result(log)
        monitored = sum(a["monitored"] for a in lidarr.library()[1])
        assert songs > 0, "the playlist is empty"
        assert albums > 0, f"{songs} songs on {unique} albums were read, but Lidarr added none"
        return f"{songs} songs on {unique} albums; Lidarr added {albums} albums and {artists} artists, {monitored} albums monitored"

    report.check("Sync the private playlist", sync)

    def wrong_name():
        other = lidarr.list_config("Other", libraryPlaylists=["No such playlist e2e"], userToken=token)
        assert "No playlist named" in " ".join(lidarr.test_list(other)), "a wrong name is not explained"
        return "a playlist name that is not in the library is refused with a clear message"

    report.check("Wrong playlist name", wrong_name)

    def by_id():
        # Part of the name matches nothing, and the message then offers the id.
        part = lidarr.list_config("Part", libraryPlaylists=[PRIVATE_PLAYLIST[:-1]], userToken=token)
        ids = re.findall(re.escape(PRIVATE_PLAYLIST) + r" = (p\.\w+)", " ".join(lidarr.test_list(part)))
        assert ids, "part of a playlist name does not get its id as a hint"
        refused = lidarr.test_list(lidarr.list_config("By id", libraryPlaylists=[ids[0]], userToken=token))
        assert not refused, "the id from the hint is refused"
        return "the id that Test shows works in place of the name"

    report.check("Pick the playlist by its id", by_id)

    def hidden():
        saved = next(c for c in lidarr.get("importlist") if c["implementation"] == IMPLEMENTATION)
        assert field(saved, "userToken") == "********", "Lidarr's API returns the token"
        assert token not in lidarr.log(), "the token is in Lidarr's log"
        return "masked in the API and absent from trace logs"

    report.check("Token stays secret", hidden)


def main():
    mode, image, zips, out = sys.argv[1:]
    report = Report(out, mode == "private")
    lidarr = Lidarr(image, zips, MIN_LIDARR)
    try:
        if report.check("Start Lidarr", lambda: lidarr.start() or image):
            {"public": public, "private": private}[mode](lidarr, report)
    except Exception as e:
        report.check("Finish the run", lambda: (_ for _ in ()).throw(e))
    finally:
        if report.failed and mode == "public":
            errors = [line for line in lidarr.log().splitlines() if re.search(r"\|(Warn|Error|Fatal)\||plugin", line, re.I)]
            print("::group::Lidarr log (warnings and errors)", *errors[-80:], "::endgroup::", sep="\n")
        report.save(f"{mode.capitalize()} playlists on {image}")
        lidarr.stop()
    sys.exit(report.failed)


if __name__ == "__main__":
    main()
