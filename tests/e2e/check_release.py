#!/usr/bin/env python3
"""Checks a published release in throwaway Lidarr containers, from the real GitHub. Never point this at a real Lidarr.

  check_release.py IMAGE OLD_ZIP_DIR OLD NEW OUT_DIR

Updates from version OLD to NEW, then installs NEW from scratch, and syncs a public playlist each time.
OLD_ZIP_DIR holds the zips of release OLD. OUT_DIR gets summary.md.
"""
import pathlib
import re
import sys
import time

from e2e import SHORT, Report, install_by_api, installed, sync_result
from lidarr import Lidarr, field


def is_new(lidarr, new):
    plugin = installed(lidarr)
    # Lidarr shows 0.4.1 as 0.4.1.0.
    assert plugin["installedVersion"] in (new, f"{new}.0"), f"shows {plugin['installedVersion']}"
    assert not plugin["updateAvailable"], f"still offers {plugin['availableVersion']}"
    return f"Lidarr {lidarr.get('system/status')['version']} shows v{plugin['installedVersion']}"


def add_list(lidarr):
    """Adds a list, which Lidarr then syncs."""
    lidarr.add_root_folder()
    config = lidarr.list_config("Today's Hits", playlistUrls=[SHORT])
    errors = lidarr.test_list(config)
    assert not errors, errors
    saved = lidarr.call("POST", "importlist", config)
    time.sleep(5)
    lidarr.wait_idle()
    return saved["id"]


def syncs(lidarr):
    return len(re.findall("Items found: ", lidarr.log()))


def update(lidarr, old, new):
    plugin = installed(lidarr)
    assert plugin["installedVersion"].startswith(old), f"starts with {plugin['installedVersion']}"
    assert plugin["updateAvailable"] and new in plugin["availableVersion"], f"offers {plugin['availableVersion']}"
    list_id = add_list(lidarr)
    install_by_api(lidarr)
    shown = is_new(lidarr, new)
    assert list(field(lidarr.get(f"importlist/{list_id}"), "playlistUrls")) == [SHORT], "the list lost its URL"

    before = syncs(lidarr)
    lidarr.run("ImportListSync", definitionId=list_id)
    assert syncs(lidarr) > before, "no sync ran after the update"
    found, _, _ = sync_result(lidarr.log())
    assert found > 0, "the sync after the update found nothing"
    return f"offered and installed, and the list is kept and finds {found} items. {shown}"


def fresh(lidarr, new):
    install_by_api(lidarr)
    shown = is_new(lidarr, new)
    add_list(lidarr)
    found, artists, albums = sync_result(lidarr.log())
    assert albums > 0, f"found {found} items but added no albums"
    return f"{found} items found, {artists} artists and {albums} albums added. {shown}"


def main():
    image, zips, old, new, out = sys.argv[1:]
    report = Report(out, private=False)
    runtime = "net8.0" if ":3." in image else "net10.0"
    old_zip = next(pathlib.Path(zips).glob(f"*{runtime}.zip"))
    for name, plugin_zip, check in (
        (f"Update v{old} to v{new}", old_zip, lambda lidarr: update(lidarr, old, new)),
        (f"New install of v{new}", None, lambda lidarr: fresh(lidarr, new)),
    ):
        lidarr = Lidarr(image, zips, None, real_github=True)

        def step():
            lidarr.start(plugin_zip)
            return check(lidarr)

        try:
            if not report.check(name, step):
                lidarr.print_problems()
        finally:
            lidarr.stop()
    report.save(f"Release v{new} on {image}")
    sys.exit(report.failed)


if __name__ == "__main__":
    main()
