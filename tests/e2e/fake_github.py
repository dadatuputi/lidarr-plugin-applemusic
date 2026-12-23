"""Stands in for api.github.com and github.com inside the test's Docker network.

Serves /data/releases.json as the plugin repo's releases and /data/<file> as its release downloads, so
Lidarr's own Plugins page can install a build that has not been published. Everything else is a 404.
"""
import http.server
import pathlib
import ssl

DATA = pathlib.Path("/data")
REPO = "/dadatuputi/lidarr-plugin-applemusic"


class Handler(http.server.BaseHTTPRequestHandler):
    def do_GET(self):
        path = self.path.split("?")[0]
        if path == f"/repos{REPO}/releases":
            return self.reply(DATA / "releases.json", "application/json")
        if path.startswith(f"{REPO}/releases/download/"):
            return self.reply(DATA / pathlib.PurePosixPath(path).name, "application/zip")
        self.send_error(404)

    def reply(self, file, content_type):
        if not file.is_file():
            return self.send_error(404)
        body = file.read_bytes()
        self.send_response(200)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)


server = http.server.ThreadingHTTPServer(("", 443), Handler)
context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
context.load_cert_chain("/data/server.crt", "/data/server.key")
server.socket = context.wrap_socket(server.socket, server_side=True)
server.serve_forever()
