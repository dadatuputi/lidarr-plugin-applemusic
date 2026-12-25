"""One-off: update from OLD to NEW and a fresh install, from the real GitHub releases. Usage: IMAGE OLD_ZIP_DIR OLD NEW OUT"""
import os, pathlib, re, sys, time, zipfile
from e2e import SHORT, Report, install_by_api, installed, sync_result
from lidarr import API_KEY, OWNER, REPO, REPO_URL, Lidarr, field, sh


class Real(Lidarr):
    def start(self, old_zip=None):
        for name in ("config", "music"):
            (self.work / name).mkdir()
        (self.work / "config/config.xml").write_text(
            f"<Config><ApiKey>{API_KEY}</ApiKey><AuthenticationMethod>External</AuthenticationMethod>"
            "<LogLevel>trace</LogLevel><AnalyticsEnabled>False</AnalyticsEnabled></Config>")
        if old_zip:
            zipfile.ZipFile(old_zip).extractall(self.work / "config/plugins" / OWNER / REPO)
        sh("docker", "run", "-d", "--name", self.id, "-p", f"127.0.0.1:{self.port}:8686",
           "-e", f"PUID={os.getuid()}", "-e", f"PGID={os.getgid()}", "-e", "TZ=Etc/UTC",
           "-v", f"{self.work / 'config'}:/config", "-v", f"{self.work / 'music'}:/music", self.image)
        self.wait_ready()


image, zips, old, new, out = sys.argv[1:]
report = Report(out, False)
sh("docker", "pull", "-q", image)


def is_new(lidarr):
    p = installed(lidarr)
    assert p["installedVersion"].startswith(new), f"shows {p['installedVersion']}"
    assert not p["updateAvailable"], f"still offers {p['availableVersion']}"
    return f"Lidarr {lidarr.get('system/status')['version']} shows v{p['installedVersion']}"


def sync(lidarr, list_id, first):
    # Saving a list already syncs it.
    if first:
        time.sleep(5)
        lidarr.wait_idle()
    else:
        lidarr.run("ImportListSync", definitionId=list_id)
    log = lidarr.log()
    assert len(re.findall("Items found: ", log)) >= (1 if first else 2), "no sync ran"
    got = sync_result(log)
    assert got[0] > 0 and (got[2] > 0 or not first), f"items, artists, albums: {got}"
    return "items found, artists added, albums added: {}, {}, {}".format(*got)


def add_list(lidarr):
    lidarr.call("POST", "rootfolder", {"name": "Music", "path": "/music", "defaultQualityProfileId": 1,
        "defaultMetadataProfileId": 1, "defaultMonitorOption": "none", "defaultNewItemMonitorOption": "none"})
    config = lidarr.list_config("Today's Hits", playlistUrls=[SHORT])
    errors = lidarr.test_list(config)
    assert not errors, errors
    return lidarr.call("POST", "importlist", config)["id"]


net = "net8.0" if ":3." in image else "net10.0"
a = Real(image, zips, "", 8686)
try:
    a.start(next(pathlib.Path(zips).glob(f"*{net}.zip")))
    ids = []

    def update():
        p = installed(a)
        assert p["installedVersion"].startswith(old), p
        assert p["updateAvailable"] and new in p["availableVersion"], p
        ids.append(add_list(a))
        time.sleep(5)
        a.wait_idle()
        install_by_api(a)
        assert list(field(a.get(f"importlist/{ids[0]}"), "playlistUrls")) == [SHORT], "list lost"
        return "offered, installed, list kept. " + is_new(a)
    if report.check(f"Update v{old} to v{new}", update):
        report.check("Sync after the update", lambda: sync(a, ids[0], False))
finally:
    a.stop()

b = Real(image, zips, "", 8687)
b.id += "-fresh"
try:
    b.start()

    def fresh():
        install_by_api(b)
        return is_new(b)
    if report.check(f"Fresh install of v{new}", fresh):
        report.check("Sync after a fresh install", lambda: sync(b, add_list(b), True))
finally:
    b.stop()
report.save(image)
sys.exit(report.failed)
