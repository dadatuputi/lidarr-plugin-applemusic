"""A throwaway Lidarr container, its API, and a stand-in GitHub to install the plugin from."""
import contextlib
import json
import os
import pathlib
import re
import sqlite3
import subprocess
import tempfile
import time
import urllib.error
import urllib.request
import zipfile

OWNER, REPO = "dadatuputi", "lidarr-plugin-applemusic"
REPO_URL = f"https://github.com/{OWNER}/{REPO}"
IMPLEMENTATION = "AppleMusicPlaylistImportList"
API_KEY = "0123456789abcdef0123456789abcdef"  # only for the throwaway container
HERE = pathlib.Path(__file__).parent


def sh(*args, check=True):
    done = subprocess.run([str(a) for a in args], capture_output=True, text=True)
    if check and done.returncode:
        raise RuntimeError(f"{args[0]} {args[1]} failed: {done.stderr.strip()[-600:]}")
    return done.stdout + (done.stderr if args[:2] == ("docker", "logs") else "")


class Lidarr:
    def __init__(self, image, zips, min_lidarr, port=8686, real_github=False):
        self.image, self.zips, self.min_lidarr, self.port = image, pathlib.Path(zips), min_lidarr, port
        self.real_github = real_github
        self.url = f"http://localhost:{port}"
        self.id = f"e2e-{os.getpid()}"
        self.work = pathlib.Path(tempfile.mkdtemp())
        self.data = self.work / "github"

    # -- containers --

    def start(self, plugin_zip=None):
        """Starts Lidarr, with the plugin in plugin_zip already installed if given."""
        for i in range(3):
            try:
                sh("docker", "pull", "-q", self.image)
                break
            except RuntimeError:
                time.sleep(10 * (i + 1))
        for name in ("config", "music", "github"):
            (self.work / name).mkdir()
        # External authentication: no login page and no first-run "set up authentication" dialog.
        (self.work / "config/config.xml").write_text(
            f"<Config><ApiKey>{API_KEY}</ApiKey><AuthenticationMethod>External</AuthenticationMethod>"
            "<LogLevel>trace</LogLevel><AnalyticsEnabled>False</AnalyticsEnabled></Config>")
        if plugin_zip:
            zipfile.ZipFile(plugin_zip).extractall(self.work / "config/plugins" / OWNER / REPO)
        github = [] if self.real_github else self._start_github()
        sh("docker", "run", "-d", "--name", self.id, *github, "-p", f"127.0.0.1:{self.port}:8686",
           "-e", f"PUID={os.getuid()}", "-e", f"PGID={os.getgid()}", "-e", "TZ=Etc/UTC",
           "-v", f"{self.work / 'config'}:/config", "-v", f"{self.work / 'music'}:/music", self.image)
        self.wait_ready()

    def _start_github(self):
        """Starts the stand-in GitHub. Returns the docker options that make Lidarr use it."""
        self._certificates()
        self.publish(self.build_version())
        sh("docker", "network", "create", self.id)
        sh("docker", "run", "-d", "--name", f"{self.id}-github", "--network", self.id,
           "--network-alias", "api.github.com", "--network-alias", "github.com",
           "-v", f"{self.data}:/data:ro", "-v", f"{HERE / 'fake_github.py'}:/fake_github.py:ro",
           "python:3-alpine", "python", "/fake_github.py")
        return ["--network", self.id, "-v", f"{self.data / 'bundle.crt'}:/etc/ssl/certs/ca-certificates.crt:ro"]

    def stop(self):
        sh("docker", "rm", "-f", self.id, f"{self.id}-github", check=False)
        sh("docker", "network", "rm", self.id, check=False)

    def restart(self):
        sh("docker", "restart", self.id)
        self.wait_ready()

    def wait_ready(self):
        for _ in range(90):
            try:
                if self.get("system/status").get("version"):
                    return
            except (OSError, ValueError, ApiError):
                pass
            time.sleep(2)
        raise RuntimeError("Lidarr did not answer within 3 minutes")

    def log(self):
        """Everything Lidarr logged, trace level included."""
        files = sorted((self.work / "config/logs").glob("*.txt"))
        return sh("docker", "logs", self.id) + "".join(f.read_text(errors="replace") for f in files)

    def print_problems(self):
        errors = [line for line in self.log().splitlines() if re.search(r"\|(Warn|Error|Fatal)\||plugin", line, re.I)]
        print("::group::Lidarr log (warnings and errors)", *errors[-80:], "::endgroup::", sep="\n")

    def _certificates(self):
        d = self.data
        sh("openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "2", "-subj", "/CN=e2e CA",
           "-keyout", d / "ca.key", "-out", d / "ca.crt")
        sh("openssl", "req", "-newkey", "rsa:2048", "-nodes", "-subj", "/CN=github.com",
           "-keyout", d / "server.key", "-out", d / "server.csr")
        (d / "san").write_text("subjectAltName=DNS:github.com,DNS:api.github.com")
        sh("openssl", "x509", "-req", "-days", "2", "-in", d / "server.csr", "-CA", d / "ca.crt", "-CAkey", d / "ca.key",
           "-CAcreateserial", "-extfile", d / "san", "-out", d / "server.crt")
        bundle = sh("docker", "run", "--rm", "--entrypoint", "cat", self.image, "/etc/ssl/certs/ca-certificates.crt")
        (d / "bundle.crt").write_text(bundle + (d / "ca.crt").read_text())
        for f in d.iterdir():
            f.chmod(0o644)

    # -- the stand-in GitHub release --

    def build_version(self):
        return re.search(r"-v([\d.]+)\.net\d", next(self.zips.glob("*.zip")).name).group(1)

    def publish(self, version):
        """Offer the built zips as release v<version>, shaped like the release job in build.yml makes it."""
        assets = []
        for z in self.zips.glob("*.zip"):
            name = re.sub(r"-v[\d.]+(\.net\d+\.0\.zip)$", rf"-v{version}\1", z.name)
            (self.data / name).write_bytes(z.read_bytes())
            assets.append({"name": name, "browser_download_url": f"{REPO_URL}/releases/download/v{version}/{name}"})
        (self.data / "releases.json").write_text(json.dumps([{
            "html_url": f"{REPO_URL}/releases/tag/v{version}", "tag_name": f"v{version}", "target_commitish": "main",
            "draft": False, "published_at": "2026-01-01T00:00:00Z", "assets": assets,
            "body": f"Minimum Lidarr Version: {self.min_lidarr}"}]))

    # -- API --

    def call(self, method, path, body=None):
        req = urllib.request.Request(f"{self.url}/api/v1/{path}", method=method,
                                     data=None if body is None else json.dumps(body).encode(),
                                     headers={"X-Api-Key": API_KEY, "Content-Type": "application/json"})
        try:
            with urllib.request.urlopen(req, timeout=240) as resp:
                text = resp.read().decode()
        except urllib.error.HTTPError as e:
            raise ApiError(e.code, e.read().decode(errors="replace")) from None
        return json.loads(text) if text else None

    def get(self, path):
        return self.call("GET", path)

    def run(self, name, timeout=1500, **args):
        """Runs a Lidarr command and waits for it and whatever it queued."""
        started = self.call("POST", "command", {"name": name, **args})
        self.wait_idle(timeout)
        return self.get(f"command/{started['id']}")

    def wait_idle(self, timeout=1500):
        deadline = time.time() + timeout
        while time.time() < deadline:
            busy = [c for c in self.get("command") if c["status"] in ("queued", "started")]
            if not busy:
                return
            time.sleep(3)
        raise RuntimeError("Lidarr was still busy with " + ", ".join(c["name"] for c in busy))

    def list_config(self, name, monitor="specificAlbum", **fields):
        config = next(s for s in self.get("importlist/schema") if s["implementation"] == IMPLEMENTATION)
        config.update(name=name, enableAutomaticAdd=True, shouldMonitor=monitor, shouldSearch=False,
                      rootFolderPath="/music", qualityProfileId=1, metadataProfileId=1)
        set_fields(config, **fields)
        return config

    def break_list(self, list_id, **settings):
        """Changes a saved list's settings behind Lidarr's back, which refuses to save a list that fails its Test.
        This is what a playlist that was deleted, or a token that expired, looks like after a while."""
        sh("docker", "stop", self.id)
        with contextlib.closing(sqlite3.connect(self.work / "config/lidarr.db")) as db, db:
            saved = json.loads(db.execute("SELECT Settings FROM ImportLists WHERE Id = ?", (list_id,)).fetchone()[0])
            db.execute("UPDATE ImportLists SET Settings = ? WHERE Id = ?", (json.dumps({**saved, **settings}), list_id))
        sh("docker", "start", self.id)
        self.wait_ready()

    def add_root_folder(self):
        self.call("POST", "rootfolder", {
            "name": "Music", "path": "/music", "defaultQualityProfileId": 1, "defaultMetadataProfileId": 1,
            "defaultMonitorOption": "none", "defaultNewItemMonitorOption": "none"})

    def test_list(self, config):
        """Presses the list's Test button. Returns the error messages, empty when it passed."""
        try:
            self.call("POST", "importlist/test", config)
            return []
        except ApiError as e:
            return e.messages()

    def library(self):
        return self.get("artist"), self.get("album?includeAllArtistAlbums=true")


class ApiError(Exception):
    def __init__(self, code, body):
        super().__init__(f"HTTP {code}: {body[:400]}")
        self.code, self.body = code, body

    def messages(self):
        try:
            return [m["errorMessage"] for m in json.loads(self.body)]
        except (ValueError, TypeError, KeyError):
            return [str(self)]


def set_fields(config, **fields):
    known = {f["name"]: f for f in config["fields"]}
    for name, value in fields.items():
        known[name]["value"] = value


def field(config, name):
    return next(f for f in config["fields"] if f["name"] == name).get("value")
