"""scene.py - combines the chunks of a model file into one viewable / exportable scene, plus GLB and PNG writers."""
import json
import os
import re
import struct
import zlib
from array import array

import bittown as bt

ARTICULATIONS = {  # node type -> slider group (control surfaces are split by channel)
    2: "Wing sweep", 3: "Nozzles", 4: "Canopy", 6: "Gear doors", 7: "Missile bays", 9: "Landing gear",
    18: "Moving gates", 22: "Turrets", 30: "VTOL nozzles", 36: "Type 36 parts", 37: "Type 37 parts",
}


def png(w, h, rgba):
    raw = b"".join(b"\0" + rgba[y * w * 4:(y + 1) * w * 4] for y in range(h))

    def ch(t, d):
        return struct.pack(">I", len(d)) + t + d + struct.pack(">I", zlib.crc32(t + d))
    return (b"\x89PNG\r\n\x1a\n" + ch(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 6, 0, 0, 0)) +
            ch(b"IDAT", zlib.compress(raw, 6)) + ch(b"IEND", b""))


def crop(tex, x, y, w, h):
    """RGBA rectangle of a texture page; parts outside the sheet stay transparent."""
    src = tex.rgba()
    if (x, y, w, h) == (0, 0, tex.w, tex.h):
        return src
    out = bytearray(w * h * 4)
    x0, x1 = max(0, x), min(tex.w, x + w)
    if x1 > x0:
        for j in range(h):
            if 0 <= y + j < tex.h:
                s = ((y + j) * tex.w + x0) * 4
                d = (j * w + x0 - x) * 4
                out[d:d + (x1 - x0) * 4] = src[s:s + (x1 - x0) * 4]
    return bytes(out)


def rect_in(m, t):
    """Texel rectangle of a material inside a sheet; some sheets (BALLOON) ignore their stored VRAM position."""
    x, y = m["x"] - t.vx, m["y"] - t.vy % 512
    return (x if 0 <= x < t.w else m["x"] % t.w, y if 0 <= y < t.h else m["y"] % t.h, m["w"], m["h"])


def channel(n):
    """Slider groups a node reacts to: [(group name, weight, kind)], kind = 'bi' (-1..1) or 'uni' (0..1)."""
    if not n.poses:
        return []
    if n.type == 1:
        c, out = n.code, []
        if c & 128:
            if c & 1:
                out.append(("Pitch", 1, "bi"))
            if c & 2:
                out.append(("Yaw", 1, "bi"))
            if c & 4:
                out.append(("Roll", -1 if c & 16 else 1, "bi"))
        elif c & 64:
            out.append(("Airbrake", 1, "uni"))
        elif c & 32:
            out.append(("Slats" if c & 8 else "Flaps", 1, "uni"))
        return out
    g = ARTICULATIONS.get(n.type)
    if not g:
        return []
    return [(g, 1, "bi" if n.type in (3, 22) else "uni")]


def pose_path(n):
    """(poses towards -1, poses towards +1), excluding the rest pose."""
    p = n.poses
    if len(p) == 3 and n.neutral == 1:
        return [p[0]], [p[2]]
    if len(p) == 2 and n.neutral < 0:
        return [p[0]], [p[1]]
    out = []
    for k, q in enumerate(p):
        if k != n.neutral and (not out or q != out[-1]):  # drop repeats ([rest, open, open])
            out.append(q)
    return [], out


class Scene:
    def __init__(self, path):
        self.path = path
        self.chunks = bt.load_chunks(path)
        self.warnings = []
        self.sets, self.juds, self.textures, self.tox, self.texts = [], [], [], None, []
        self.materials, self._mat = [], {}
        for i, c in enumerate(self.chunks):
            try:
                if c.kind == "RSX":
                    self._add_rsx(i, c)
                elif c.kind == "JUD":
                    self.juds.append((c.name, [bt.parse_jud(c.data, o) if o != 0xFFFFFFFF else None
                                               for o in bt.rsx_offsets(c.data)[1]]))
                elif c.kind in ("TIM", "TIM++"):
                    t = bt.parse_texture(c)
                    t.src, t.chunk = path, i
                    self.textures.append(t)
                elif c.kind == "TOX" and self.tox is None:
                    self.tox = bt.parse_tox(c.data)
                elif c.kind in ("TEXT", "INF"):
                    self.texts.append(c)
            except (ValueError, struct.error, IndexError) as e:
                self.warnings.append("%s: %s" % (c.name, e))
        self._find_external()

    def _add_rsx(self, i, c):
        ver, offs = bt.rsx_offsets(c.data)
        meshes = []
        for o in offs:
            if o == 0xFFFFFFFF or o + 16 > len(c.data):
                meshes.append(None)
                continue
            m = bt.parse_mesh(c.data, o)
            m.mats = [(self._material(k), idx) for k, idx in m.groups.items()]
            meshes.append(m if m.count else None)
        self.sets.append(dict(name=c.name, version=ver, chunk=i, meshes=meshes))

    def _material(self, key):
        if key in self._mat:
            return self._mat[key]
        tex0, prim, alpha, test = key
        m = dict(textured=bool(tex0), blend=bool(prim & 64), gouraud=bool(prim & 8), aa=bool(prim & 128),
                 alpha=alpha & 0xFF, fix=alpha >> 32 & 0xFF, atest=test & 1, atst=test >> 1 & 7,
                 aref=test >> 4 & 255, afail=test >> 12 & 3, tex0="%016x" % tex0)
        if tex0:
            m.update(bt.decode_tex0(tex0))
        self._mat[key] = len(self.materials)
        self.materials.append(m)
        return self._mat[key]

    def _find_external(self):
        need = {m["slot"] for m in self.materials if m["textured"]}
        have = {t.slot for t in self.textures}
        self.external = bt.find_textures(self.path, need - have) if need - have else []
        if have & need:  # AIRCV.dat carries sheet 1 and uses AIRCV2.tim / AIRCV3.tim as sheets 2 and 3
            stem = os.path.splitext(os.path.basename(self.path))[0].lower()
            self.external += [(q, s) for q, s in bt.find_textures(self.path, need & have)
                              if os.path.basename(q).lower().startswith(stem)]

    # -- texture choice -----------------------------------------------------------------
    def candidates(self, slot):
        """Every sheet for a palette slot: [(label, path, chunk index, sheet number)], best guess first."""
        out = [(t.name, t.src, t.chunk, 1) for t in self.textures if t.slot == slot]
        out += [(os.path.basename(q), q, 0, bt.texture_number(q)) for q, s in self.external if s == slot]
        return out

    def tex_numbers(self):
        """Texture sheet number inherited from 'texture group' nodes: node index -> number."""
        out = {}
        if not self.tox:
            return out
        by = {n.i: n for n in self.tox.nodes}
        for n in self.tox.nodes:
            k, guard, v = n, 0, 0
            while k and guard < 256:
                if k.tex:
                    v = k.tex
                    break
                k, guard = by.get(k.parent), guard + 1
            out[n.i] = v
        return out

    def pick(self, slot, number, override=None):
        c = self.candidates(slot)
        if override and (slot, number) in override:
            k = override[slot, number]
            return c[k] if 0 <= k < len(c) else None
        stem = os.path.splitext(os.path.basename(self.path))[0].lower()
        stem = bt.SHEET_ALIAS.get(stem, stem)
        own = [x for x in c if x[1] == self.path or os.path.basename(x[1]).lower().startswith(stem)]
        for x in own or c:
            if number and x[3] == number:
                return x
        return (own or c)[0] if c else None


# --------------------------------------------------------------------------------------
# Packed form for the browser: json header + 4-byte aligned binary
# --------------------------------------------------------------------------------------


def to_web(sc):
    blob = bytearray()

    def put(a):
        o = len(blob)
        blob.extend(a.tobytes() if isinstance(a, array) else a)
        while len(blob) & 3:
            blob.append(0)
        return o

    sets = []
    for s in sc.sets:
        ms = []
        for m in s["meshes"]:
            if m is None:
                ms.append(None)
                continue
            ms.append(dict(n=m.count, pos=put(m.pos), nrm=put(m.nrm), col=put(m.col), st=put(m.st), strips=m.strips,
                           groups=[dict(m=k, o=put(i), c=len(i)) for k, i in m.mats]))
        sets.append(dict(name=s["name"], version=s["version"], meshes=ms))
    juds = [dict(name=nm, items=[None if j is None else
                                 dict(sphere=j["sphere"], pos=put(j["pos"]), n=len(j["pos"]) // 3,
                                      idx=put(j["idx"]), c=len(j["idx"])) for j in js]) for nm, js in sc.juds]
    tox = None
    if sc.tox:
        nums = sc.tex_numbers()
        tox = dict(version=sc.tox.version, lights=sc.tox.lights, effects=sc.tox.effects, nodes=[], anims=[])
        for n in sc.tox.nodes:
            neg, pos = pose_path(n)
            tox["nodes"].append(dict(
                i=n.i, parent=n.parent, model=n.model, alt=n.alt, pivot=n.pivot, ext=n.ext, pos=n.pos, rot=n.rot,
                type=n.type, typeName=bt.NODE_TYPES.get(n.type, "Type %d" % n.type), code=n.code, sub=n.sub,
                flags=n.flags, name=n.name, tex=nums[n.i], neg=neg, path=pos, channels=channel(n),
                control=bt.control_name(n.code) if n.type == 1 else None))
        for a in sc.tox.anims:
            tox["anims"].append(dict(frames=max([len(f) for _, f in a.values()] or [0]), tracks=[
                dict(node=k, pos=hp, n=len(fr), o=put(array("f", [v for f in fr for v in f])))
                for k, (hp, fr) in a.items()]))
    slots = sorted({m["slot"] for m in sc.materials if m["textured"]})
    own = [dict(name=t.name, chunk=t.chunk, w=t.w, h=t.h, slot=t.slot, vx=t.vx, vy=t.vy, note=t.note)
           for t in sc.textures]
    texts = [dict(name=c.name, text=c.data.decode("shift_jis", "replace") if c.kind == "TEXT" else describe_inf(c.data))
             for c in sc.texts]
    head = dict(file=os.path.basename(sc.path), sets=sets, juds=juds, tox=tox, materials=sc.materials,
                textures=own, texts=texts, warnings=sc.warnings,
                slots={s: [dict(label=a, path=b, chunk=c, num=d) for a, b, c, d in sc.candidates(s)] for s in slots},
                chunks=[dict(name=c.name, kind=c.kind, size=len(c.data)) for c in sc.chunks])
    return head, bytes(blob)


def describe_inf(b):
    """SWA settings block: bounding box and the files it names, then the raw bytes."""
    box = struct.unpack_from("<3f4x3f", b, 0x10)
    names = [m.decode() for m in re.findall(rb"[\w.\\]+\.(?:tox|rsx|jud|tim)", b[0x504:])]
    return "box min  %.2f %.2f %.2f\nbox max  %.2f %.2f %.2f\nfiles    %s\n\n%s" % (
        *box, ", ".join(names), hexdump(b))


def hexdump(b):
    out = []
    for i in range(0, len(b), 16):
        r = b[i:i + 16]
        if i and not any(r):
            if out[-1] != "*":
                out.append("*")
            continue
        out.append("%05x  %-47s  %s" % (i, r.hex(" "), "".join(chr(c) if 32 <= c < 127 else "." for c in r)))
    return "\n".join(out)


# --------------------------------------------------------------------------------------
# glTF binary export
# --------------------------------------------------------------------------------------


def to_glb(sc, set_index=0, override=None, fps=30.0):
    """Textured GLB with the node hierarchy, motion clips and one clip per articulation group."""
    blob = bytearray()
    g = dict(asset=dict(version="2.0", generator="BIT TOWN model viewer"), scene=0, scenes=[dict(nodes=[0])],
             nodes=[dict(name=os.path.splitext(os.path.basename(sc.path))[0], rotation=[1, 0, 0, 0], children=[])],
             meshes=[], materials=[], accessors=[], bufferViews=[], buffers=[],
             samplers=[dict(magFilter=9729, minFilter=9987, wrapS=10497, wrapT=10497)], textures=[], images=[])

    def view(data, target=None):
        while len(blob) & 3:
            blob.append(0)
        v = dict(buffer=0, byteOffset=len(blob), byteLength=len(data))
        if target:
            v["target"] = target
        blob.extend(data)
        g["bufferViews"].append(v)
        return len(g["bufferViews"]) - 1

    def acc(a, kind, comp=5126, target=None, minmax=False):
        k = dict(SCALAR=1, VEC2=2, VEC3=3, VEC4=4)[kind]
        d = dict(bufferView=view(a.tobytes(), target), componentType=comp, count=len(a) // k, type=kind)
        if minmax:
            d["min"] = [min(a[i::k]) for i in range(k)]
            d["max"] = [max(a[i::k]) for i in range(k)]
        g["accessors"].append(d)
        return len(g["accessors"]) - 1

    sheets, images, mats, meshes = {}, {}, {}, {}

    def sheet(path, chunk):
        if (path, chunk) not in sheets:
            own = [t for t in sc.textures if t.src == path and t.chunk == chunk]
            sheets[path, chunk] = own[0] if own else bt.parse_texture(bt.load_chunks(path)[chunk])
        return sheets[path, chunk]

    def material(k, number):
        m = sc.materials[k]
        pick = sc.pick(m["slot"], number, override) if m["textured"] else None
        key = (k, pick)
        if key in mats:
            return mats[key]
        pbr = dict(metallicFactor=0.0, roughnessFactor=0.8)
        out = dict(name="mat%d" % k, pbrMetallicRoughness=pbr, doubleSided=False)
        if pick:
            t = sheet(pick[1], pick[2])
            r = rect_in(m, t)
            if (pick, r) not in images:
                g["images"].append(dict(mimeType="image/png", name=pick[0] + "_%d_%d" % r[:2],
                                        bufferView=view(png(r[2], r[3], crop(t, *r)))))
                g["textures"].append(dict(sampler=0, source=len(g["images"]) - 1))
                images[pick, r] = len(g["textures"]) - 1
            pbr["baseColorTexture"] = dict(index=images[pick, r])
        if m["blend"]:
            out["alphaMode"] = "BLEND"
            if m["alpha"] == 0x64:
                pbr["baseColorFactor"] = [1, 1, 1, min(1.0, m["fix"] / 128)]
        g["materials"].append(out)
        mats[key] = len(g["materials"]) - 1
        return mats[key]

    def mesh(mi, number):
        src = sc.sets[set_index]["meshes"]
        if mi < 0 or mi >= len(src) or src[mi] is None:
            return None
        if (mi, number) in meshes:
            return meshes[mi, number]
        m = src[mi]
        col = array("f", [min(1.0, max(0.0, v / 128)) for v in m.col])
        at = dict(POSITION=acc(m.pos, "VEC3", target=34962, minmax=True), TEXCOORD_0=acc(m.st, "VEC2", target=34962))
        nrm, lit = array("f"), True
        for i in range(0, len(m.nrm), 3):
            x, y, z = m.nrm[i:i + 3]
            s = (x * x + y * y + z * z) ** .5
            if s < 1e-6:
                lit = False
                break
            nrm.extend((x / s, y / s, z / s))
        if lit:
            at["NORMAL"] = acc(nrm, "VEC3", target=34962)
        opaque = None
        prims = []
        for k, idx in m.mats:
            a = dict(at)
            if sc.materials[k]["blend"]:
                a["COLOR_0"] = acc(col, "VEC4", target=34962)
            else:  # vertex alpha is a specular term on opaque surfaces
                if opaque is None:
                    c2 = array("f", col)
                    for i in range(3, len(c2), 4):
                        c2[i] = 1.0
                    opaque = acc(c2, "VEC4", target=34962)
                a["COLOR_0"] = opaque
            prims.append(dict(attributes=a, indices=acc(idx, "SCALAR", 5125, 34963), material=material(k, number)))
        g["meshes"].append(dict(name="mesh%d" % mi, primitives=prims))
        meshes[mi, number] = len(g["meshes"]) - 1
        return meshes[mi, number]

    if sc.tox is None:
        for i in range(len(sc.sets[set_index]["meshes"])):
            k = mesh(i, 0)
            if k is not None:
                g["nodes"].append(dict(name="object%d" % i, mesh=k))
                g["nodes"][0]["children"].append(len(g["nodes"]) - 1)
    else:
        _export_tree(sc, g, acc, mesh, fps)
    for n in g["nodes"]:
        if n.get("children") == []:
            del n["children"]
    for k in ("textures", "images", "meshes", "materials"):
        if not g[k]:
            del g[k]
    while len(blob) & 3:
        blob.append(0)
    g["buffers"] = [dict(byteLength=len(blob))]
    js = json.dumps(g, separators=(",", ":")).encode()
    js += b" " * (-len(js) % 4)
    return (struct.pack("<4sII", b"glTF", 2, 28 + len(js) + len(blob)) + struct.pack("<I4s", len(js), b"JSON") + js +
            struct.pack("<I4s", len(blob), b"BIN\0") + bytes(blob))


def _export_tree(sc, g, acc, mesh, fps):
    nums = sc.tex_numbers()
    index = {}

    by = {n.i: n for n in sc.tox.nodes}

    def trs(n, pos, rot):
        r, t = bt.local_matrix(pos, rot, n.ext)
        up = by.get(n.parent)
        if sc.tox.version == 4 and up and up.pivot:  # TOX4 children inherit the pivot offset
            t = [a + c for a, c in zip(t, up.pivot)]
        return list(t), list(bt.quat(r))

    for n in sc.tox.nodes:
        t, r = trs(n, n.pos, n.rot)
        label = n.name or bt.NODE_TYPES.get(n.type, "node")
        g["nodes"].append(dict(name="%03d %s" % (n.i, label), translation=t, rotation=r, children=[]))
        index[n.i] = len(g["nodes"]) - 1
    for n in sc.tox.nodes:
        g["nodes"][index.get(n.parent, 0)]["children"].append(index[n.i])
        k = mesh(n.model, nums[n.i])
        if k is not None:
            g["nodes"].append(dict(name="%03d mesh" % n.i, mesh=k, translation=list(n.pivot or (0, 0, 0))))
            g["nodes"][index[n.i]]["children"].append(len(g["nodes"]) - 1)
    clips = []
    for k, a in enumerate(sc.tox.anims):
        tr = {}
        for n in sc.tox.nodes:
            if n.i in a:
                hp, fr = a[n.i]
                tr[n] = ([j / fps for j in range(len(fr))], [(f[:3], f[3:]) if hp else (n.pos, f) for f in fr])
        clips.append(("motion %d" % (k + 1), tr))
    groups = {}
    for n in sc.tox.nodes:
        for name, w, _ in channel(n):
            neg, pos = pose_path(n)
            rest = (n.pos, n.rot)
            if neg and pos:
                seq = [rest, pos[-1], rest, neg[0], rest] if w > 0 else [rest, neg[0], rest, pos[-1], rest]
            else:
                seq = [rest] + (pos or neg)
            groups.setdefault(name, {})[n] = ([float(j) for j in range(len(seq))], seq)
    for name, tr in clips + sorted(groups.items()):
        an = dict(name=name, channels=[], samplers=[])
        for n, (times, poses) in tr.items():
            if len(times) < 2:
                continue
            ti = acc(array("f", times), "SCALAR", minmax=True)
            T, R, last = array("f"), array("f"), None
            for p, r in poses:
                t, q = trs(n, p, r)
                if last and sum(x * y for x, y in zip(q, last)) < 0:
                    q = [-x for x in q]
                last = q
                T.extend(t)
                R.extend(q)
            for data, kind, path in ((T, "VEC3", "translation"), (R, "VEC4", "rotation")):
                an["samplers"].append(dict(input=ti, output=acc(data, kind), interpolation="LINEAR"))
                an["channels"].append(dict(sampler=len(an["samplers"]) - 1, target=dict(node=index[n.i], path=path)))
        if an["channels"]:
            g.setdefault("animations", []).append(an)
