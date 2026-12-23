# TEMPORARY: how does Lidarr's metadata search answer for each playlist album, by artist spelling?
import json,re,time,urllib.parse,urllib.request
import apple_page as ap
SHORT="https://music.apple.com/us/playlist/todays-hits/pl.f4d106fed2bd41149aaacabb233eb5eb"
def search(q,artist):
    u="https://api.lidarr.audio/api/v0.4/search?"+urllib.parse.urlencode(dict(type="album",query=q.lower(),artist=artist.lower(),includeTracks=1))
    for i in range(3):
        try:
            r=json.load(urllib.request.urlopen(urllib.request.Request(u,headers={"User-Agent":"lidarr-plugin-applemusic-e2e"}),timeout=60)); break
        except Exception as e: r=None; err=e; time.sleep(2)
    if r is None: return f"ERR {err}"
    return " / ".join(f"{(x.get('artists') or [{}])[0].get('artistname')} - {x.get('title')} [{x.get('type')}{x.get('secondarytypes') or ''}]" for x in r[:3]) or "nothing"
page=urllib.request.urlopen(urllib.request.Request(SHORT,headers={"User-Agent":ap.AGENT}),timeout=60).read().decode()
data=json.loads(re.search(r'<script[^>]*id="serialized-server-data"[^>]*>(.*?)</script>',page,re.S).group(1))
seen=set()
for o in ap._objects(data):
    if not str(o.get("id","")).startswith("track-lockup"): continue
    raw=o["tertiaryLinks"][0]["title"]; al=re.sub(r"\s+-\s+(Single|EP)\s*$","",raw,flags=re.I); ar=o["artistName"]; links=[l["title"] for l in o["subtitleLinks"]]
    if (ar,al) in seen: continue
    seen.add((ar,al))
    print("DIAG",ar,"|",raw,"| links",links,"| full:",search(al,ar),end="")
    if links[0]!=ar: print(" | first:",search(al,links[0]),end="")
    b=re.sub(r"\s*[(\[].*","",al)
    if b!=al and b: print(" | noparen:",search(b,links[0]),end="")
    print(flush=True)
