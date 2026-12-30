"""
viewer.py - BIT TOWN model viewer (Lethal Skies I / II, Space War Attack)

  python viewer.py                      start the viewer and open it in the browser
  python viewer.py --export FILE [OUT]  convert a model file to GLB and its textures to PNG
  options: --root DIR (folder holding the three games), --port N, --no-browser
"""
import argparse
import json
import os
import sys
import threading
import urllib.parse
import webbrowser
from functools import lru_cache
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

import bittown as bt
import scene

HERE = os.path.dirname(os.path.abspath(__file__))
WEB = os.path.join(HERE, "web")
MIME = dict(html="text/html; charset=utf-8", js="text/javascript; charset=utf-8", css="text/css; charset=utf-8")
SKIP_DIRS = {"module", "sound", "voice", "movie", "mvbf", "theat", "wav", "modelviewer"}
lock = threading.Lock()


class Library:
    def __init__(self, root):
        self.root = os.path.realpath(root)
        self._index = None

    def resolve(self, rel):
        p = os.path.realpath(os.path.join(self.root, rel))
        if os.path.commonpath([p, self.root]) != self.root or not os.path.isfile(p):
            raise FileNotFoundError(rel)
        return p

    def rel(self, path):
        return os.path.relpath(path, self.root).replace(os.sep, "/")

    def index(self):
        if self._index is None:
            self._index = [dict(name=g, files=self._scan(g)) for g in sorted(os.listdir(self.root))
                           if os.path.isdir(os.path.join(self.root, g)) and self._is_game(g)]
        return self._index

    def _is_game(self, g):
        return any(d.lower() == "data" for d in os.listdir(os.path.join(self.root, g)))

    def _scan(self, g):
        out = []
        top = os.path.join(self.root, g)
        for r, dirs, files in os.walk(top):
            dirs[:] = sorted(d for d in dirs if d.lower() not in SKIP_DIRS)
            rel = os.path.relpath(r, top).replace(os.sep, "/") + "/"
            for cut in ("data/bit/", "DATA/", "data/"):
                if rel.startswith(cut):
                    rel = rel[len(cut):]
                    break
            for f in sorted(files, key=str.lower):
                p = os.path.join(r, f)
                kind = self._sniff(p)
                if kind:
                    out.append(dict(path=self.rel(p), name=f, dir=rel.strip("/") or ".", kind=kind,
                                    size=os.path.getsize(p)))
        return out

    @staticmethod
    def _sniff(p):
        ext = p.lower().rsplit(".", 1)[-1]
        size = os.path.getsize(p)
        if ext == "tim":
            return "texture"
        if ext in ("vty", "hei"):
            return "terrain"
        if ext not in ("rsx", "dat", "pac", "grp"):
            return None
        with open(p, "rb") as f:
            h = f.read(4096)
            if len(h) < 16:
                return None
            if ext == "rsx":
                if bt.u32(h, 0)[0] & 0xFFFFFF == 1600:
                    return None if os.path.exists(p[:-3] + "vty") and os.path.exists(p[:-3] + "map") else "terrain"
                return "model"
            if h[:4] == bt.TIM_MAGIC:
                return "texture"
            if h[:4] == b"BTPK":
                return "text" if "mission" in p.lower() else "model"
            if h[:9] == b"MapEditor":
                return "text"
            t = bt.pack_table(h, size)
            if not t:
                return "texture" if h[1:5] == b"TM++" else None
            kinds = set()
            for o, z in t[:12]:
                if z < 4:
                    continue
                f.seek(o)
                try:
                    b = bt.lz8(f.read(min(z, 24)), 8)
                except ValueError:
                    continue
                c = bt.u32(b + b"\0" * 4, 0)[0]
                if b[:4] in (bt.TIM_MAGIC, b"TM++"):
                    kinds.add("texture")
                elif b[:3] == b"TOX" or 0 < c & 0xFFFFFF < 5000 and 1 <= c >> 24 <= 5:
                    kinds.add("model")
                elif b[:3] == b"Map":
                    kinds.add("text")
        for k in ("model", "texture", "text"):
            if k in kinds:
                return k
        return None


@lru_cache(maxsize=6)
def get_scene(path):
    return scene.Scene(path)


@lru_cache(maxsize=12)
def get_chunks(path):
    return bt.load_chunks(path)


def parse_override(s):
    """'16.0.2,4.1.0' -> {(slot, number): candidate}"""
    out = {}
    for part in (s or "").split(","):
        v = part.split(".")
        if len(v) == 3:
            out[int(v[0]), int(v[1])] = int(v[2])
    return out


def terrain_colour_files(path):
    if path.lower().endswith(".rsx"):
        return [path]
    d = os.path.dirname(path)
    return [os.path.join(d, f) for f in sorted(os.listdir(d)) if f.lower().endswith(".map")]


class Handler(BaseHTTPRequestHandler):
    lib = None
    protocol_version = "HTTP/1.1"

    def log_message(self, *a):
        pass

    def send(self, body, mime="application/octet-stream", name=None, code=200):
        self.send_response(code)
        self.send_header("Content-Type", mime)
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Cache-Control", "no-store")
        if name:
            self.send_header("Content-Disposition", 'attachment; filename="%s"' % name.replace('"', ""))
        self.end_headers()
        self.wfile.write(body)

    def packed(self, head, blob):
        js = json.dumps(head, separators=(",", ":")).encode()
        js += b" " * (-len(js) % 4)
        self.send(len(js).to_bytes(4, "little") + js + blob)

    def do_GET(self):
        host = (self.headers.get("Host") or "").rsplit(":", 1)[0]
        if host not in ("127.0.0.1", "localhost"):
            return self.send(b"forbidden", "text/plain", code=403)
        u = urllib.parse.urlsplit(self.path)
        q = {k: v[0] for k, v in urllib.parse.parse_qs(u.query).items()}
        try:
            if u.path.startswith("/api/"):
                with lock:
                    return self.api(u.path[5:], q)
            f = os.path.basename(u.path) or "index.html"
            with open(os.path.join(WEB, f), "rb") as h:
                self.send(h.read(), MIME.get(f.rsplit(".", 1)[-1], "application/octet-stream"))
        except FileNotFoundError:
            self.send(b"not found", "text/plain", code=404)
        except ConnectionError:
            pass
        except Exception as e:  # show decoder problems on the page instead of dropping the connection
            self.send(("%s: %s" % (type(e).__name__, e)).encode(), "text/plain", code=500)

    def api(self, what, q):
        if what == "library":
            return self.send(json.dumps(self.lib.index()).encode(), "application/json")
        path = self.lib.resolve(q["f"])
        if what == "model":
            head, blob = scene.to_web(get_scene(path))
            for c in head["slots"].values():
                for x in c:
                    x["path"] = self.lib.rel(x["path"])
            return self.packed(head, blob)
        if what in ("tex", "png"):
            c = get_chunks(path)[int(q.get("c", 0))]
            t = bt.parse_texture(c)
            if what == "png":
                return self.send(scene.png(t.w, t.h, t.rgba()), "image/png", c.name.replace("\\", "_") + ".png")
            return self.packed(dict(name=c.name, w=t.w, h=t.h, slot=t.slot, vx=t.vx, vy=t.vy, note=t.note), t.rgba())
        if what == "sheets":
            return self.send(json.dumps([dict(c=i, name=c.name, wh=bt.texture_size(c))
                                         for i, c in enumerate(get_chunks(path)) if c.kind in ("TIM", "TIM++")
                                         ]).encode(), "application/json")
        if what == "text":
            return self.send(json.dumps([dict(name=c.name, text=c.data.decode("shift_jis", "replace"))
                                         for c in get_chunks(path) if c.kind == "TEXT"]).encode(), "application/json")
        if what == "terrain" and path.lower().endswith(".rsx") and bt.rsx_tile_size(path) != 5984:
            pos, st, col, idx, slot = bt.ground_mesh(path)
            t = bt.find_textures(path, {slot})
            parts = [a.tobytes() for a in (pos, st, col, idx)]
            return self.packed(dict(mesh=[len(p) for p in parts], tiles=bt.TILES, tile=bt.TILE_SIZE, maps=[],
                                    sheet=self.lib.rel(t[0][0]) if t else None), b"".join(parts))
        if what == "terrain":
            files = terrain_colour_files(path)
            h = bt.terrain_heights(path)
            k = int(q.get("c", 0))
            size, img = bt.terrain_image(files[k]) if files else (0, b"")
            return self.packed(dict(tiles=bt.TILES, tile=bt.TILE_SIZE, image=size, choice=k,
                                    maps=[os.path.basename(f) for f in files]), h.tobytes() + img)
        if what == "glb":
            b = scene.to_glb(get_scene(path), int(q.get("set", 0)), parse_override(q.get("o")))
            return self.send(b, "model/gltf-binary", os.path.splitext(os.path.basename(path))[0] + ".glb")
        raise FileNotFoundError(what)


def export(path, out):
    sc = scene.Scene(path)
    stem = os.path.splitext(out or os.path.basename(path))[0]
    files = []
    if sc.sets:
        files.append((stem + ".glb", scene.to_glb(sc)))
    for i, t in enumerate(sc.textures):
        n = "%s_%d.png" % (stem, i) if len(sc.textures) > 1 or sc.sets else stem + ".png"
        files.append((n, scene.png(t.w, t.h, t.rgba())))
    for n, data in files:
        with open(n, "wb") as f:
            f.write(data)
        print(n)
    if not files:
        print("nothing to export in " + path)


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--root", default=os.path.abspath(os.path.join(HERE, "..", "..", "..")))
    ap.add_argument("--port", type=int, default=8377)
    ap.add_argument("--no-browser", action="store_true")
    ap.add_argument("--export", nargs="+", metavar="FILE")
    a = ap.parse_args()
    if a.export:
        return export(a.export[0], a.export[1] if len(a.export) > 1 else None)
    Handler.lib = Library(a.root)
    if not Handler.lib.index():
        sys.exit("No game folders found in %s (use --root)" % a.root)
    srv = ThreadingHTTPServer(("127.0.0.1", a.port), Handler)
    url = "http://127.0.0.1:%d/" % srv.server_port
    print("BIT TOWN model viewer: %s  (Ctrl+C to stop)" % url, flush=True)
    if not a.no_browser:
        threading.Timer(0.3, webbrowser.open, (url,)).start()
    try:
        srv.serve_forever()
    except KeyboardInterrupt:
        pass


if __name__ == "__main__":
    main()
