"""Reads a public playlist page independently of the plugin's own scraper, to check what the plugin found."""
import html
import json
import re
import unicodedata
import urllib.parse
import urllib.request

AGENT = "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0 Safari/537.36"


def expected_albums(url):
    """Returns (track count, [(artist, album)]) for a playlist short enough to fit on its page."""
    req = urllib.request.Request(url, headers={"User-Agent": AGENT, "Accept-Language": "en-US"})
    page = urllib.request.urlopen(req, timeout=60).read().decode()
    raw = re.search(r'<script[^>]*id="serialized-server-data"[^>]*>(.*?)</script>', page, re.S).group(1)
    try:
        data = json.loads(raw)
    except ValueError:
        data = json.loads(html.unescape(raw))
    songs = [o for o in _objects(data) if str(o.get("id", "")).startswith("track-lockup")]
    albums = {}
    for song in songs:
        album = re.sub(r"\s+-\s+(Single|EP)\s*$", "", song["tertiaryLinks"][0]["title"].strip(), flags=re.I)
        # The first artist credited. Lidarr can't find an album by "A & B".
        artist = song["subtitleLinks"][0]["title"].strip()
        albums.setdefault((artist.lower(), album.lower()), (artist, album))
    return len(songs), list(albums.values())


def compare(expected, albums):
    """Splits expected albums into (found, missing), and returns Lidarr's monitored albums nobody asked for."""
    monitored = [(a["artist"]["artistName"], a["title"]) for a in albums if a["monitored"]]
    found, missing, used = [], [], set()
    for want in expected:
        hit = next((m for m in monitored if same_album(want, m)), None)
        if hit:
            found.append(want)
            used.add(hit)
        else:
            missing.append(want)
    return found, missing, [m for m in monitored if m not in used]


def top_match(artist, album):
    """The first album Lidarr's metadata server returns for these names, which is the one Lidarr adds.
    Returns (artist, album), or None if the server knows no such album."""
    query = urllib.parse.urlencode({"type": "album", "query": album.lower(), "artist": artist.lower(), "includeTracks": 1})
    req = urllib.request.Request(f"https://api.lidarr.audio/api/v0.4/search?{query}", headers={"User-Agent": "lidarr-plugin-applemusic-e2e"})
    results = json.load(urllib.request.urlopen(req, timeout=60))
    return (results[0]["artists"][0]["artistname"], results[0]["title"]) if results else None


def _objects(node):
    if isinstance(node, dict):
        yield node
        node = list(node.values())
    if isinstance(node, list):
        for child in node:
            yield from _objects(child)


def _plain(text):
    text = unicodedata.normalize("NFKD", text.lower().replace("&", "and"))
    return "".join(c for c in text if c.isalnum())


def same_album(want, got):
    (artist, album), (got_artist, got_album) = want, got
    base = _plain(re.sub(r"\s*[(\[].*", "", album)) or _plain(album)
    title_ok = _plain(got_album) in (_plain(album), base) or _plain(re.sub(r"\s*[(\[].*", "", got_album)) == base
    return title_ok and (_plain(got_artist) in _plain(artist) or _plain(artist) in _plain(got_artist))
