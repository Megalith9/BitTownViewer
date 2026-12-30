"""
bittown.py - file formats of BIT TOWN's PS2 engine
  Lethal Skies (LS1) / Lethal Skies II (LS2) / Space War Attack (SWA)

Pure standard-library Python. See FORMATS.md for the layout of everything parsed here.
"""
import math
import os
import re
import struct
import sys
from array import array

u32 = struct.Struct("<I").unpack_from

# --------------------------------------------------------------------------------------
# Compression
# --------------------------------------------------------------------------------------


def lz8(src, limit=1 << 27):
    """DualExpLz8: flag byte MSB first, 1 = literal, 0 = u16 (10 bit window, 6 bit length)."""
    out = bytearray()
    i, n = 0, len(src)
    while i < n and len(out) < limit:
        flags = src[i]
        i += 1
        if flags == 0xFF and i + 8 <= n:
            out += src[i:i + 8]
            i += 8
            continue
        for bit in (128, 64, 32, 16, 8, 4, 2, 1):
            if i >= n:
                break
            if flags & bit:
                out.append(src[i])
                i += 1
                continue
            if i + 1 >= n:
                raise ValueError("truncated LZ8 stream")
            v = src[i] | src[i + 1] << 8
            i += 2
            _copy(out, 0x400 - (v & 0x3FF), (v >> 10) + 2)
    return bytes(out)


def lz8_streams(src):
    """.grp files: LZ8 compressed TIM++ images laid end to end without a table."""
    out, p = [], 0
    while p + 16 < len(src) and src[p + 1:p + 5] == b"TM++":
        buf, need = bytearray(), 1 << 30
        while p < len(src) and len(buf) < need:
            flags = src[p]
            p += 1
            for bit in (128, 64, 32, 16, 8, 4, 2, 1):
                if p >= len(src) or len(buf) >= need:
                    break
                if flags & bit:
                    buf.append(src[p])
                    p += 1
                else:
                    v = src[p] | src[p + 1] << 8
                    p += 2
                    _copy(buf, 0x400 - (v & 0x3FF), (v >> 10) + 2)
            if need == 1 << 30 and len(buf) >= 0x80:
                need = _timpp_size(buf, 0)
        out.append(bytes(buf[:need]))
        p = src.find(b"TM++", p)               # streams may be padded
        if p < 1:
            break
        p -= 1
    return out


def lzx(src, limit=1 << 27):
    """`expand`: like LZ8, but the top 2 bits of byte 0 select a 10/11/12 bit window and 0xFFFF ends it."""
    bits = 10 + (src[0] >> 6)
    window = 1 << bits
    out = bytearray()
    flags, bit, i, n = src[0], 0x20, 1, len(src)
    while len(out) < limit:
        while bit:
            if flags & bit:
                out.append(src[i])
                i += 1
            else:
                v = src[i] | src[i + 1] << 8
                i += 2
                if v == 0xFFFF:
                    return bytes(out)
                _copy(out, window - (v & (window - 1)), (v >> bits) + 2)
            bit >>= 1
        if i >= n:
            break
        flags, bit = src[i], 0x80
        i += 1
    return bytes(out)


def _copy(out, offset, length):
    p = len(out) - offset
    if p < 0:
        raise ValueError("LZ match before start of data")
    if offset >= length:
        out += out[p:p + length]
    else:  # overlapping run
        chunk = bytes(out[p:])
        out += (chunk * (length // offset + 1))[:length]


# --------------------------------------------------------------------------------------
# Containers
# --------------------------------------------------------------------------------------

TIM_MAGIC = b"\x10\x00\x00\x10"


def pack_table(d, size=None):
    """LS1/LS2 pack: u32 count, then count * (offset, packed size)."""
    size = len(d) if size is None else size
    if len(d) < 12:
        return None
    n = u32(d, 0)[0]
    if not 0 < n < 512 or 4 + 8 * n > len(d):
        return None
    t = struct.unpack_from("<%dI" % (2 * n), d, 4)
    e = [(t[2 * i], t[2 * i + 1]) for i in range(n)]
    if min(o for o, _ in e) < 4 + 8 * n or any(o + z > size for o, z in e):
        return None
    return e


def btpk_table(d):
    n = u32(d, 4)[0]
    return [struct.unpack_from("<4I", d, 8 + 16 * i) for i in range(n)]


class Chunk:
    def __init__(self, name, data):
        self.name, self.data, self.kind = name, data, classify(name, data)


def classify(name, b):
    ext = name.lower().rsplit(".", 1)[-1]
    if not b:
        return "EMPTY"
    if b[:4] == TIM_MAGIC:
        return "TIM"
    if b[:4] == b"TM++":
        return "TIM++"
    if b[:3] == b"TOX":
        return "TOX"
    if b[:4] == b"INFO":
        return "INF"
    if ext in ("txt", "cnf") or b[:9] == b"MapEditor":
        return "TEXT"
    if len(b) >= 16:
        c = u32(b, 0)[0]
        n = c & 0xFFFFFF
        if 0 < n < 5000 and 1 <= c >> 24 <= 5 and 4 + 4 * n <= len(b):
            offs = struct.unpack_from("<%dI" % n, b, 4)
            live = [o for o in offs if o != 0xFFFFFFFF]
            if all(o + 8 <= len(b) for o in live):
                if live and u32(b, live[0])[0] >> 28 == 6:
                    return "RSX"
                return "JUD"
    return "RAW"


def load_chunks(path):
    with open(path, "rb") as f:
        d = f.read()
    return chunks_from_bytes(d, os.path.basename(path))


def chunks_from_bytes(d, name):
    if d[:4] == b"BTPK":
        out = []
        for no, nz, o, z in btpk_table(d):
            nm = lzx(d[no:no + nz])
            out.append(Chunk(nm[:128].split(b"\0")[0].decode("latin1"), lzx(d[o:o + z])))
        return out
    kind = classify(name, d)
    if kind not in ("RAW",):
        return [Chunk(name, d)]
    t = pack_table(d)
    if t:
        stem = os.path.splitext(name)[0]
        return [Chunk("%s[%d]" % (stem, i), lz8(d[o:o + z])) for i, (o, z) in enumerate(t)]
    if d[1:5] == b"TM++":
        return [Chunk("%s[%d]" % (name, i), x) for i, x in enumerate(lz8_streams(d))]
    return [Chunk(name, d)]


# --------------------------------------------------------------------------------------
# Textures
# --------------------------------------------------------------------------------------

_SWAP = [(i & ~0x18) | (i & 8) << 1 | (i & 16) >> 1 for i in range(256)]  # GS CSM1 palette order


def _palette_from_gs(raw):
    """256 * RGBA8 in GS CSM1 order -> linear RGBA with PS2 alpha (0x80 = opaque) scaled to 255."""
    pal = []
    for i in range(256):
        r, g, b, a = raw[_SWAP[i] * 4:_SWAP[i] * 4 + 4]
        pal.append((r, g, b, min(255, a * 255 // 128)))
    return pal


class Texture:
    """Indexed or direct colour image with the VRAM slot information needed to bind models to it."""

    def __init__(self, name, w, h, pixels, palette=None, rgba=None, vx=0, vy=0, slot=-1, note=""):
        self.name, self.w, self.h = name, w, h
        self.pixels, self.palette, self._rgba = pixels, palette, rgba
        self.vx, self.vy, self.slot, self.note = vx, vy, slot, note

    def rgba(self):
        if self._rgba is None:
            t = array("I", [r | g << 8 | b << 16 | a << 24 for r, g, b, a in self.palette])
            out = array("I", map(t.__getitem__, self.pixels))
            if sys.byteorder == "big":
                out.byteswap()
            self._rgba = out.tobytes()
        return self._rgba


def parse_tim(b, name="tim"):
    """PS1 style TIM extended by a trailing 32 bit palette (flag bit 3 = has clut, flags & 7 = pixel mode)."""
    flags = u32(b, 4)[0]
    p = 8
    blocks = []
    while p + 12 <= len(b) and len(blocks) < 3:
        z, x, y, w, h = struct.unpack_from("<IHHHH", b, p)
        if z < 12 or p + z > len(b) + 3:
            break
        blocks.append((x, y, w, h, b[p + 12:p + z]))
        p += z
    clut = blocks.pop(0) if flags & 8 else None
    x, y, w, h, px = blocks[0]
    mode = flags & 7
    if mode == 0:
        w *= 4
        px = bytes(v for c in px for v in (c & 15, c >> 4))
    elif mode == 1:
        w *= 2
    if mode > 1:
        out = bytearray()
        for i in range(w * h):
            v = px[2 * i] | px[2 * i + 1] << 8
            out += bytes(((v & 31) * 255 // 31, (v >> 5 & 31) * 255 // 31, (v >> 10 & 31) * 255 // 31, 255))
        return Texture(name, w, h, None, rgba=bytes(out), vx=x, vy=y)
    if len(blocks) > 1 and len(blocks[1][4]) >= 1024:
        pal = _palette_from_gs(blocks[1][4])
        note = "8 bit + RGBA32 palette"
    else:
        c = clut[4]
        pal = []
        for i in range(min(256, len(c) // 2)):
            v = c[2 * i] | c[2 * i + 1] << 8
            pal.append(((v & 31) * 255 // 31, (v >> 5 & 31) * 255 // 31, (v >> 10 & 31) * 255 // 31, 255))
        pal += [(255, 0, 255, 255)] * (256 - len(pal))
        note = "8 bit + RGB555 palette"
    return Texture(name, w, h, px[:w * h], pal, vx=x, vy=y, slot=clut[1], note=note)


def _timpp_size(b, p):
    _, _, mode, flags, x, y, slot, w, h = struct.unpack_from("<9I", b, p)
    return 0x80 + (0x400 if flags & 1 else 0) + (w * h * (4 if mode == 4 else 1) if flags & 2 else 0)


def parse_timpp(b, name="tim++"):
    _, _, mode, flags, x, y, slot, w, h, strip = struct.unpack_from("<10I", b, 0)
    p = 0x80
    pal = None
    if flags & 1:
        pal = _palette_from_gs(b[p:p + 0x400])
        p += 0x400
    bpp = 4 if mode == 4 else 1
    strip = strip or w
    out = bytearray(w * h * bpp)
    if flags & 2:
        sx = 0
        while sx < w:  # image is stored as vertical strips
            sw = min(strip, w - sx)
            for row in range(h):
                d = (row * w + sx) * bpp
                out[d:d + sw * bpp] = b[p:p + sw * bpp]
                p += sw * bpp
            sx += sw
    if len(out) != w * h * bpp:
        raise ValueError("TIM++ is truncated")
    if bpp == 4:
        for i in range(3, len(out), 4):
            out[i] = min(255, out[i] * 255 // 128)
        return Texture(name, w, h, None, rgba=bytes(out), vx=x, vy=y, slot=slot, note="32 bit")
    if pal is None:
        pal = [(i, i, i, 255) for i in range(256)]
    return Texture(name, w, h, bytes(out), pal, vx=x, vy=y, slot=slot, note="8 bit TIM++")


def texture_size(c):
    """Image size from the header only."""
    if c.kind == "TIM++":
        return struct.unpack_from("<2I", c.data, 0x1C)
    flags = u32(c.data, 4)[0]
    w, h = struct.unpack_from("<HH", c.data, (8 + u32(c.data, 8)[0] if flags & 8 else 8) + 8)
    return w * {0: 4, 1: 2}.get(flags & 7, 1), h


def parse_texture(c):
    return parse_tim(c.data, c.name) if c.kind == "TIM" else parse_timpp(c.data, c.name)


def tim_slot(path):
    """Palette slot of a TIM file without reading the image."""
    with open(path, "rb") as f:
        h = f.read(20)
    return struct.unpack_from("<H", h, 14)[0] if h[:4] == TIM_MAGIC and h[4] & 8 else -1


# --- GS texture register ----------------------------------------------------------------

_BLOCK8 = [0, 1, 4, 5, 16, 17, 20, 21, 2, 3, 6, 7, 18, 19, 22, 23,
           8, 9, 12, 13, 24, 25, 28, 29, 10, 11, 14, 15, 26, 27, 30, 31]
_BLOCK8_POS = {b: (i % 8 * 16, i // 8 * 16) for i, b in enumerate(_BLOCK8)}
VRAM_BASE = 0x1A40     # first texture area; areas are 1024x512 texels (0x800 blocks) of PSMT8


def decode_tex0(q):
    """TEX0 -> palette slot and texel rectangle inside its 1024 wide VRAM area."""
    tbp, tbw = q & 0x3FFF, q >> 14 & 63
    tw, th = 1 << (q >> 26 & 15), 1 << (q >> 30 & 15)
    slot = ((q >> 37 & 0x3FFF) - 0x3F80) // 4
    d = tbp - VRAM_BASE
    area = d // 0x800
    if tbw == 8:  # 512 texel wide area (weapons, HUD)
        d = tbp - 0x3A40
        area, cols = 8, 4
    else:
        d -= area * 0x800
        cols = 8
    page, blk = divmod(d, 32)
    bx, by = _BLOCK8_POS[blk]
    return dict(x=page % cols * 128 + bx, y=page // cols * 64 + by, w=tw, h=th, slot=slot,
                tfx=q >> 35 & 3, tcc=q >> 34 & 1, area=area, tbp=tbp)


# --------------------------------------------------------------------------------------
# RSX - display lists
# --------------------------------------------------------------------------------------


def rsx_offsets(b):
    c = u32(b, 0)[0]
    n = c & 0xFFFFFF
    return c >> 24, struct.unpack_from("<%dI" % n, b, 4)


def vif_unpacks(b, p, end):
    """Yield ('U', components, bits, count, address, data) and ('C',) for every VU program call."""
    size = {0: 4, 1: 2, 2: 1}
    while p + 4 <= end:
        code = u32(b, p)[0]
        cmd, num, imm = code >> 24 & 0x7F, code >> 16 & 0xFF, code & 0xFFFF
        p += 4
        if cmd >= 0x60:
            vn, vl = (cmd >> 2 & 3) + 1, cmd & 3
            n = num or 256
            z = size[vl] * vn * n
            yield ("U", vn, 32 >> vl, n, imm & 0x3FF, b[p:p + z])
            p += z + 3 & ~3
        elif cmd == 0x20:
            p += 4
        elif cmd in (0x30, 0x31):
            p += 16
        elif cmd in (0x14, 0x15, 0x17):
            yield ("C",)
        elif cmd in (0, 1, 2, 3, 4, 5, 6, 7, 0x10, 0x11, 0x13):
            pass
        else:
            raise ValueError("unexpected VIF code %#x at %#x" % (cmd, p - 4))


class Mesh:
    """One RSX object. `groups`: {material key: [indices]}; vertices are flat float arrays."""

    def __init__(self):
        self.pos, self.nrm, self.col, self.st = array("f"), array("f"), array("f"), array("f")
        self.groups = {}
        self.strips = 0

    @property
    def count(self):
        return len(self.pos) // 3


DEFAULT_STATE = dict(tex0=0, alpha=0x44, test=0x50000, tex0b=0)


def parse_mesh(b, off, end_hint=None):
    """Decode a DMA/VIF display list to an indexed triangle mesh."""
    m = Mesh()
    tag = u32(b, off)[0]
    if tag >> 28 != 6:
        return m
    state = dict(DEFAULT_STATE)
    batch = []
    for it in vif_unpacks(b, off + 8, min(len(b), off + 16 + (tag & 0xFFFF) * 16)):
        if it[0] == "U":
            batch.append(it)
            continue
        _batch(m, state, batch)
        batch = []
    return m


def _batch(m, state, batch):
    head = base = None
    w32 = flags = None
    for u in batch:
        _, vn, bits, n, addr, data = u
        if vn == 4 and bits == 32 and addr == 0:
            lo, hi = struct.unpack_from("<QQ", data, 0)
            nreg = lo >> 60 or 16
            if hi & (1 << 4 * nreg) - 1 == 0xEEEEEEEEEEEEEEEE & (1 << 4 * nreg) - 1:  # A+D packet: GS registers
                for k in range(min((lo & 0x7FFF) * nreg, n - 1)):
                    v, r = struct.unpack_from("<QQ", data, 16 + 16 * k)
                    if r == 6:
                        state["tex0"] = v
                    elif r == 7:
                        state["tex0b"] = v
                    elif r == 0x42:
                        state["alpha"] = v
                    elif r == 0x47:
                        state["test"] = v
            else:
                head = (lo, hi, n, data)
        elif vn == 3 and bits == 32:
            base = (addr, n, data)
        elif vn == 4 and bits == 32 and addr == 2 and base:
            base = None                              # particle template (CHIP.dat), not a mesh
            return
        elif vn == 1 and bits == 32:
            w32 = (addr, data)
        elif vn == 1 and bits == 8:
            flags = (addr, data)
    if head is None:
        return
    lo, hi, n, data = head
    nv = lo & 0x7FFF
    prim = lo >> 47 & 0x7FF
    regs = [hi >> 4 * i & 15 for i in range((lo >> 60) or 16)]
    if regs and regs[0] == 14 and n > 1:             # extra A+D in front: PRMODE overrides PRIM attributes
        v, r = struct.unpack_from("<QQ", data, 16)
        if r == 0x1B:
            prim = prim & 7 | v & 0x7F8
    if not nv:
        return
    key = (state["tex0"] if prim >> 4 & 1 else 0, prim, state["alpha"], state["test"])
    first = m.count
    if base:
        addr, cnt, vd = base
        stride = cnt // nv
        v = array("f", vd)
        if stride == 4:
            alpha = array("f", w32[1]) if w32 else None
        else:
            # constant colour is the qword in front of the vertices
            const = struct.unpack_from("<4f", data, 16 * (addr - 1))
        step = stride * 3
        for i in range(nv):
            q = v[i * step:(i + 1) * step]
            m.pos.extend(q[0:3])
            m.nrm.extend(q[3:6])
            if stride == 4:
                m.col.extend(q[6:9])
                m.col.append(alpha[i] if alpha else 128.0)
                m.st.extend(q[9:11])
            else:
                m.col.extend(const)
                m.st.extend(q[6:8])
        fl = flags[1] if flags else bytes([1]) + bytes(nv - 1)
    else:
        hdr = n - nv * 3
        if hdr < 1:
            return
        v = array("f", data[:n * 16])
        fl = bytearray()
        for i in range(nv):
            q = (hdr + i * 3) * 4
            m.pos.extend(v[q:q + 3])
            m.nrm.extend((0.0, 0.0, 0.0))            # unlit geometry
            m.col.extend(v[q + 4:q + 8])
            m.st.extend(v[q + 8:q + 10])
            fl.append(data[q * 4 + 44])
    if nv < 3:
        return
    out = m.groups.setdefault(key, array("I"))
    run = 0
    odd = 0
    for i in range(nv):
        if fl[i] & 1:
            run, odd = 0, fl[i] >> 5 & 1
            m.strips += 1
        run += 1
        if run >= 3:
            a, b_, c = first + i - 2, first + i - 1, first + i
            if (run + odd) & 1:                  # counter-clockwise = side the normals point to
                out.extend((b_, a, c))
            else:
                out.extend((a, b_, c))


def parse_jud(b, off):
    """Collision mesh: vertex count, bounding sphere, vertices, then 3 * 9 bit index triangles."""
    n = u32(b, off)[0]
    if n == 0 or n > 512 or off + 32 + n * 16 > len(b):
        return None
    sphere = struct.unpack_from("<4f", b, off + 16)
    pos = array("f")
    for i in range(n):
        pos.extend(struct.unpack_from("<3f", b, off + 32 + i * 16))
    idx = array("I")
    p = off + 32 + n * 16
    while p + 4 <= len(b):
        v = u32(b, p)[0]
        p += 4
        t = (v >> 5 & 511, v >> 14 & 511, v >> 23 & 511)
        if v == 0 or max(t) >= n:
            break
        idx.extend(t)
    return dict(sphere=sphere, pos=pos, idx=idx)


# --------------------------------------------------------------------------------------
# TOX - scene graph, articulation and animation
# --------------------------------------------------------------------------------------

# Numbers are the engine's own (LS2/SWA). Labels marked * come from the original LightWave
# object names kept in Space War Attack; the rest are deduced from position and use.
NODE_TYPES = {
    0: "Part", 1: "Control surface", 2: "Variable wing", 3: "Engine nozzle", 4: "Canopy", 5: "Type 5",
    6: "Gear door", 7: "Missile bay", 8: "Missile bay group", 9: "Landing gear",
    10: "Pylon A", 11: "Pylon B", 12: "Pylon C", 13: "Pylon D", 18: "Moving gate", 19: "Type 19",
    20: "Type 20", 21: "Light anchor", 22: "Weapon / turret", 23: "Gun muzzle", 24: "Type 24",
    25: "Vapour point", 26: "Afterburner", 27: "Texture group", 28: "Type 28", 29: "Lock-on point",
    30: "VTOL nozzle", 31: "Cockpit part", 32: "Cockpit anchor", 33: "Type 33", 34: "Type 34", 35: "Type 35",
    36: "Type 36", 37: "Type 37", 38: "Type 38", 39: "Type 39",
}

# LS1 stores bit flags instead of type numbers; mapping found by matching the aircraft shared with LS2
_LS1_MOUNT = [(0x2, 5), (0x800, 10), (0x1000, 11), (0x2000, 12), (0x4000, 13), (0x8000, 25), (0x10000, 26),
              (0x20000, 27), (0x80000, 28), (0x4000000, 19), (0x08000000, 23)]


def control_name(code):
    """Type 1 nodes: meaning of the control channel bits."""
    side = "right" if code & 16 else "left"
    if code & 128:
        n = [s for b, s in ((1, "pitch"), (2, "yaw"), (4, "roll")) if code & b]
        extra = [s for b, s in ((32, "flap"), (64, "airbrake")) if code & b]
        return "/".join(n + extra) + " " + side
    if code & 64:
        return "airbrake"
    if code & 32:
        return ("slat " if code & 8 else "flap ") + side
    return "control %d" % code


def _ls1_control(f):
    side = 16 if f & 0x40000000 else 0
    if f & 0x1C:
        return 128 | (f >> 3 & 1) | (f >> 1 & 2) | (f >> 2 & 4) | side | (f & 0x60)
    if f & 0x20:
        return 32 | side | (8 if f & 0x20000000 else 0)
    if f & 0x40:
        return 64 | side
    return 0


HIDDEN = 0x3FFF


class Node:
    __slots__ = "i parent model alt pivot ext pos rot type code sub poses neutral name flags tex".split()

    def __init__(self, i):
        self.i = i
        self.parent = self.model = -1
        self.alt = -1         # replacement mesh (destroyed state); HIDDEN = part disappears
        self.pivot = self.ext = None
        self.pos = self.rot = (0.0, 0.0, 0.0)
        self.type = self.code = self.sub = self.flags = 0
        self.poses = []       # absolute [(pos, rot)]
        self.neutral = -1     # index in poses that equals the rest pose, or -1
        self.name = None
        self.tex = 0


class Tox:
    def __init__(self):
        self.version = 0
        self.nodes = []
        self.lights = []
        self.effects = []
        self.anims = []       # [{node: (has_pos, [frames])}] values are absolute


def _model_word(node, w):
    m = w & 0x7FFF
    j = w >> 15 & 0x7FFF
    node.model = -1 if m == 0x7FFF else m
    node.alt = -1 if j == 0x7FFF or node.model < 0 else j
    node.flags = w >> 30


def parse_tox(b):
    ver = b[3] - 48
    t = _tox4(b) if ver == 4 else _tox23(b)
    t.version = ver
    for n in t.nodes:
        for k, (p, r) in enumerate(n.poses):
            if n.neutral < 0 and all(abs(a - c) < 2e-3 for a, c in zip(p + r, n.pos + n.rot)):
                n.neutral = k
    return t


def _tox23(b):
    t = Tox()
    count = b[4]
    offs = struct.unpack_from("<%dI" % count, b, 8)
    nw = len(b) // 4
    W = struct.unpack("<%dI" % nw, b[:nw * 4])
    F = struct.unpack("<%df" % nw, b[:nw * 4])
    nodes = {}
    p = offs[0] // 4
    while p < nw:
        w = W[p]
        op, ix = w >> 24, w & 0xFFFFFF
        p += 1
        if op in (0x80, 0x81):
            break
        if op == 0x2F:
            n = nodes[ix] = Node(ix)
            par, _next, mw, at, ab = W[p:p + 5]
            p += 5
            n.parent = -1 if par == 0xFFFFFFFF else par
            _model_word(n, mw)
            n.type, n.code, n.sub = at >> 5, _s16(ab & 0xFFFF), ab >> 16
            if at & 1:
                n.pivot = F[p:p + 3]
                p += 3
            if at & 2:
                n.ext = F[p:p + 3]
                p += 3
            n.pos, n.rot = F[p:p + 3], F[p + 3:p + 6]
            p += 6
            wide = at & 16
            for _ in range(at >> 2 & 3):
                n.poses.append((F[p:p + 3], F[p + 3:p + 6]) if wide else (n.pos, F[p:p + 3]))
                p += 6 if wide else 3
            if n.type == 27:
                n.tex = n.sub
        elif op <= 0x0B or 0x10 <= op <= 0x1B:
            i = ix // 0xE0
            n = nodes[i] = Node(i)
            par, _next, mw = W[p:p + 3]
            p += 3
            n.parent = -1 if par == 0xFFFFFFFF else par // 0xE0
            _model_word(n, mw)
            if not op & 1:
                n.pivot = F[p:p + 3]
                p += 3
            if op & 0x10:
                n.ext = F[p:p + 3]
                p += 3
            k = (op & 15) >> 1
            if k == 0:
                n.rot, n.pos = F[p:p + 3], F[p + 3:p + 6]
            else:
                n.pos, n.rot = F[p:p + 3], F[p + 3:p + 6]
            p += 6
            if k == 1:                      # one alternative pose
                n.poses.append((n.pos, F[p:p + 3]))
                f = W[p + 3]
                p += 4
            elif k in (2, 4):               # two poses / turret limits
                n.poses += [(n.pos, F[p:p + 3]), (n.pos, F[p + 3:p + 6])]
                f = W[p + 6]
                if k == 4:
                    n.type, n.sub = 22, W[p + 7]
                p += 7 if k == 2 else 8
            elif k == 3:                    # mount point
                f = W[p]
                for bit, ty in _LS1_MOUNT:
                    if f & bit and f != 0xFFFF:
                        n.type = ty
                if f == 0xFFFF:
                    n.type = 29
                n.sub = W[p + 1] & 0xFFFF
                if f & 0x20000 and f != 0xFFFF:
                    n.tex = W[p + 1] & 0xFF
                p += 2
            elif k == 5:                    # one pose with position and rotation
                n.poses.append((F[p:p + 3], F[p + 3:p + 6]))
                f = W[p + 6]
                p += 7
                if f & 0x2000000:
                    n.type = 7
            if k in (1, 2, 5) and n.type == 0:
                for bit, ty in ((1, 4), (0x80, 2), (0x100, 6), (0x200, 9), (0x400, 3)):
                    if f & bit:
                        n.type = ty
                if n.type == 0 and f & 0x7C:
                    n.type, n.code = 1, _ls1_control(f)
                elif n.type in (2, 3):
                    n.code = 16 if f & 0x40000000 else 0
        elif op == 0x40:
            q = struct.unpack_from("<4BiHh3f", b, p * 4 + 4)
            t.lights.append(dict(node=W[p], pos=q[7:10], range=q[4] / 100.0,
                                 color=[q[0], q[1], q[2]], kind=q[5]))
            p += 7
        elif op == 0x41:
            t.effects.append(dict(node=W[p], kind=W[p + 1], arg=W[p + 2], pos=F[p + 3:p + 6], vec=F[p + 6:p + 9]))
            p += 9
        elif op == 0x30:
            p += 6
        else:
            raise ValueError("unknown TOX op %#x" % op)
    t.nodes = [nodes[i] for i in sorted(nodes)]
    for o in offs[1:]:
        tracks = {}
        p = o
        while True:
            ni, frames, has_pos, more = struct.unpack_from("<4I", b, p)
            p += 16
            k = 6 if has_pos else 3
            v = struct.unpack_from("<%df" % (frames * k), b, p)
            p += frames * k * 4
            n = nodes.get(ni)
            if n:                          # stored as offsets from the rest pose
                rest = (n.pos + n.rot) if has_pos else n.rot
                tracks[ni] = (bool(has_pos), [tuple(a + c for a, c in zip(v[j * k:j * k + k], rest))
                                              for j in range(frames)])
            if not more:
                break
        t.anims.append(tracks)
    return t


def _s16(v):
    return v - 65536 if v & 0x8000 else v


def _tox4(b):
    t = Tox()
    _, count, total = struct.unpack_from("<III", b, 4)
    offs = struct.unpack_from("<%dI" % count, b, 16)
    nodes = {}
    p = offs[0]
    while p < len(b):
        op = b[p]
        if op == 0xFF:
            break
        if op == 0:
            n = Node(0)
            n.type = b[p + 1]
            n.code, n.i, n.parent, _next, n.model, n.alt, n.flags = struct.unpack_from("<hhhhhhH", b, p + 2)
            p += 16
            nodes[n.i] = n
            n.sub = n.flags >> 8
            v = struct.unpack_from("<6f", b, p)
            p += 24
            n.pos, n.rot = v[:3], v[3:]
            if n.flags & 2:
                n.pivot = struct.unpack_from("<3f", b, p)
                p += 12
            if n.flags & 4:
                n.ext = struct.unpack_from("<3f", b, p)
                p += 12
            if n.flags & 8:
                cnt = struct.unpack_from("<H", b, p)[0]
                p += 4
                for _ in range(cnt):
                    if n.flags & 16:
                        v = struct.unpack_from("<6f", b, p)
                        n.poses.append((v[:3], v[3:]))
                        p += 24
                    else:
                        n.poses.append((n.pos, struct.unpack_from("<3f", b, p)))
                        p += 12
            if n.type == 27:
                n.tex = n.sub
        elif op == 0xFE:
            i, z = struct.unpack_from("<HH", b, p + 2)
            nodes[i].name = b[p + 6:p + z].split(b"\0")[0].decode("latin1")
            p += z
        elif op == 1:
            kind, ni = struct.unpack_from("<BxI", b, p + 2)
            x, y, z, r = struct.unpack_from("<4f", b, p + 8)
            t.lights.append(dict(node=ni, pos=(x, y, z), range=r, color=list(b[p + 24:p + 27]), kind=kind))
            p += 28
        elif op == 2:
            ni = u32(b, p + 4)[0]
            v = struct.unpack_from("<6f", b, p + 8)
            t.effects.append(dict(node=ni, kind=b[p + 1], arg=0, pos=v[:3], vec=v[3:]))
            p += 32
        else:
            raise ValueError("unknown TOX4 op %#x at %#x" % (op, p))
    t.nodes = [nodes[i] for i in sorted(nodes)]
    if len(t.nodes) != total:
        raise ValueError("TOX4 node count mismatch")
    for o in offs[1:]:
        tracks = {}
        p = o
        while b[p] == 3:
            fl, ni, frames = struct.unpack_from("<BHI", b, p + 1)
            p += 8
            has_pos, has_rot = bool(fl & 16), bool(fl & 8)
            k = 3 * (has_pos + has_rot)
            v = struct.unpack_from("<%df" % (frames * k), b, p)
            p += frames * k * 4
            rot = nodes[ni].rot
            fr = [v[j * k:j * k + k] for j in range(frames)]
            if not has_rot:
                fr = [f + rot for f in fr]
            tracks[ni] = (has_pos, fr)
        t.anims.append(tracks)
    return t


# --------------------------------------------------------------------------------------
# Matrices (column vectors, 4x3 stored as 3 rows of 4)
# --------------------------------------------------------------------------------------


def euler(r):
    """R = Ry * Rx * Rz (LightWave heading * pitch * bank)."""
    sx, cx, sy, cy, sz, cz = (math.sin(r[0]), math.cos(r[0]), math.sin(r[1]), math.cos(r[1]),
                              math.sin(r[2]), math.cos(r[2]))
    return ((cy * cz + sy * sx * sz, -cy * sz + sy * sx * cz, sy * cx),
            (cx * sz, cx * cz, -sx),
            (-sy * cz + cy * sx * sz, sy * sz + cy * sx * cz, cy * cx))


def mat3(a, b):
    return tuple(tuple(sum(a[i][k] * b[k][j] for k in range(3)) for j in range(3)) for i in range(3))


def local_matrix(pos, rot, ext=None):
    """Translation * R(ext) * R(rot): `ext` tilts the hinge axis."""
    r = euler(rot)
    if ext:
        r = mat3(euler(ext), r)
    return r, pos


def quat(m):
    """Rotation matrix -> (x, y, z, w)."""
    t = m[0][0] + m[1][1] + m[2][2]
    if t > 0:
        s = math.sqrt(t + 1) * 2
        q = ((m[2][1] - m[1][2]) / s, (m[0][2] - m[2][0]) / s, (m[1][0] - m[0][1]) / s, s / 4)
    elif m[0][0] > m[1][1] and m[0][0] > m[2][2]:
        s = math.sqrt(1 + m[0][0] - m[1][1] - m[2][2]) * 2
        q = (s / 4, (m[0][1] + m[1][0]) / s, (m[0][2] + m[2][0]) / s, (m[2][1] - m[1][2]) / s)
    elif m[1][1] > m[2][2]:
        s = math.sqrt(1 + m[1][1] - m[0][0] - m[2][2]) * 2
        q = ((m[0][1] + m[1][0]) / s, s / 4, (m[1][2] + m[2][1]) / s, (m[0][2] - m[2][0]) / s)
    else:
        s = math.sqrt(1 + m[2][2] - m[0][0] - m[1][1]) * 2
        q = ((m[0][2] + m[2][0]) / s, (m[1][2] + m[2][1]) / s, s / 4, (m[1][0] - m[0][1]) / s)
    k = math.sqrt(sum(v * v for v in q)) or 1
    return tuple(v / k for v in q)


# --------------------------------------------------------------------------------------
# Terrain
# --------------------------------------------------------------------------------------

TILES = 40            # 40 x 40 tiles of 8 x 8 cells
TILE_SIZE = 512.0


def _sw8(x, y, w):
    """Byte address of texel (x, y) in a PSMT8 image that was uploaded as PSMCT32."""
    block = (y & ~15) * w + (x & ~15) * 2
    swap = ((y + 2 >> 2) & 1) * 4
    pos_y = (((y & ~3) >> 1) + (y & 1)) & 7
    col = pos_y * w * 2 + ((x + swap) & 7) * 4
    byte = ((y >> 1) & 1) + ((x >> 2) & 2)
    return block + col + byte


def terrain_heights(path):
    """1600 * 81 heights (negative = up) from .vty (LS2), .HEI (SWA) or the LS1 .rsx tiles."""
    with open(path, "rb") as f:
        b = f.read()
    ext = path.lower().rsplit(".", 1)[-1]
    v = array("f")
    if ext == "vty":
        v.frombytes(b[:1600 * 81 * 4])
    elif ext == "hei":
        for i in range(1600):
            v.frombytes(b[i * 336:i * 336 + 324])
    else:
        _, offs = rsx_offsets(b)
        if len(offs) != 1600 or offs[1] - offs[0] != 5984:
            raise ValueError("no height data in this map")
        for o in offs:
            q = array("f", b[o + 0x10E8:o + 0x10E8 + 81 * 16])
            v.extend(q[3::4])
    return v


def rsx_tile_size(path):
    with open(path, "rb") as f:
        _, a, b = struct.unpack("<3I", f.read(12))
    return b - a


def ground_mesh(path):
    """Canyon / tunnel maps (M04, M12, M16): each tile lists only the cells it needs.
    Batches hold (u, v, height), RGBA and (index in the 9 x 9 grid, strip start) per vertex.
    Returns positions, texel coordinates, colours, indices and the palette slot."""
    with open(path, "rb") as f:
        b = f.read()
    pos, st, col, idx = array("f"), array("f"), array("f"), array("I")
    slot = -1
    for t, o in enumerate(rsx_offsets(b)[1]):
        tx, tz = t % TILES * TILE_SIZE, t // TILES * TILE_SIZE
        cur, tw, th, clamp = {}, 1024, 512, 0
        for it in vif_unpacks(b, o + 8, o + 16 + (u32(b, o)[0] & 0xFFFF) * 16):
            if it[0] == "U":
                cur[it[1], it[2]] = it[5]
                if it[1] == 4 and it[2] == 32 and it[4] == 0:        # TEX0 and CLAMP
                    for k in range(1, 3):
                        val, reg = struct.unpack_from("<QQ", it[5], 16 * k)
                        if reg == 6:
                            q = decode_tex0(val)
                            slot, tw, th = q["slot"], q["w"], q["h"]
                        elif reg == 8 and val & 15 == 15:
                            clamp = val
                continue
            if (3, 32) in cur and (2, 8) in cur and (4, 8) in cur:
                v, g, c = array("f", cur[3, 32]), cur[2, 8], cur[4, 8]
                first, run = len(pos) // 3, 0
                # REGION_REPEAT: texel = (texel & mask) | base. Triangles are moved whole; the few that
                # stick out of their cell are squeezed into it.
                cell = ((clamp >> 4 & 1023) + 1, (clamp >> 24 & 1023) + 1) if clamp else (0, 0)
                base = (clamp >> 14 & 1023, clamp >> 34 & 1023)
                moved = {}
                for i in range(len(v) // 3):
                    k = g[2 * i] - 60                       # 60 = VU address of grid vertex 0
                    pos.extend((tx + k % 9 * 64, v[3 * i + 2], -(tz + k // 9 * 64)))
                    st.extend((v[3 * i] * tw, v[3 * i + 1] * th))
                    col.extend(c[4 * i:4 * i + 4])
                for i in range(len(v) // 3):
                    run = 1 if g[2 * i + 1] & 1 else run + 1
                    if run >= 3:
                        tri = (first + i - 2, first + i - 1, first + i)
                        if clamp:
                            d = [base[a] - sum(st[2 * j + a] for j in tri) / 3 // cell[a] * cell[a] for a in (0, 1)]
                            for j in tri:
                                key = (j, d[0], d[1])
                                if key not in moved:
                                    moved[key] = len(pos) // 3
                                    pos.extend(pos[3 * j:3 * j + 3])
                                    st.extend(min(max(st[2 * j + a] + d[a], base[a] + .5), base[a] + cell[a] - .5)
                                              for a in (0, 1))
                                    col.extend(col[4 * j:4 * j + 4])
                                idx.append(moved[key])
                        else:
                            idx.extend(tri)
            cur = {}
    return pos, st, col, idx, slot


def terrain_image(path):
    """2560 x 2560 RGBA colour map of the 40 x 40 tiles."""
    with open(path, "rb") as f:
        b = f.read()
    order = [_sw8(x, y, 64) for y in range(64) for x in range(64)]   # tiles are uploaded as PSMCT32
    if path.lower().endswith(".map"):
        pal_raw = b[:1024]
        tiles = [bytes(map(b[1024 + i * 4096:1024 + (i + 1) * 4096].__getitem__, order)) for i in range(1600)]
        pal = _palette_from_gs(pal_raw)
    else:
        _, offs = rsx_offsets(b)
        tiles = []
        for o in offs:
            t = b[o + 0x70:o + 0x70 + 4096]
            tiles.append(bytes(map(t.__getitem__, order)))
        end = offs[-1] + 5984
        pal = _palette_from_gs(b[end:end + 1024])
    size = TILES * 64
    lut = array("I", [c[0] | c[1] << 8 | c[2] << 16 | 0xFF000000 for c in pal])
    out = bytearray(size * size * 4)
    for i, t in enumerate(tiles):
        tx, ty = i % TILES * 64, i // TILES * 64
        for y in range(64):
            row = array("I", map(lut.__getitem__, t[y * 64:y * 64 + 64])).tobytes()
            d = ((ty + y) * size + tx) * 4
            out[d:d + 256] = row
    return size, bytes(out)


# --------------------------------------------------------------------------------------
# Library helpers
# --------------------------------------------------------------------------------------


# models whose sheet has an unrelated name (found by eye)
SHEET_ALIAS = {"barrierl": "mship", "barrierm": "mship", "ssmiss": "ssbatt", "hugeship": "hugeshp"}


def find_textures(path, slots):
    """External .tim files that could fill palette slots a model uses but does not carry itself."""
    here = os.path.dirname(path)
    stem = os.path.splitext(os.path.basename(path))[0].lower()
    stem = SHEET_ALIAS.get(stem, stem)
    dirs = [here, os.path.dirname(here)]
    up = here
    for _ in range(4):                       # shared sheets live next to the aircraft / weapons
        up = os.path.dirname(up)
        for d in ("aircraft", "AIRCRAFT", "others", "OTHERS"):
            q = os.path.join(up, d)
            if os.path.isdir(q) and q.lower() not in [x.lower() for x in dirs]:
                dirs.append(q)
    found = []
    seen = set()
    for rank, d in enumerate(dirs):
        if os.path.normcase(d) in seen:
            continue
        seen.add(os.path.normcase(d))
        try:
            names = sorted(os.listdir(d))
        except OSError:
            continue
        for f in names:
            if not f.lower().endswith(".tim"):
                continue
            q = os.path.join(d, f)
            s = tim_slot(q)
            if s not in slots:
                continue
            k = 0
            fs = os.path.splitext(f)[0].lower()
            for a, c in zip(stem, fs):
                if a != c:
                    break
                k += 1
            found.append((rank if rank < 2 else 2, -k, f.lower(), q, s))
    found.sort()
    return [(q, s) for _, _, _, q, s in found]


def texture_number(name):
    """Sheet number used by 'texture group' nodes: S01_1.tim -> 1, AIRCV2.tim -> 2, M05_4N.TIM -> 4."""
    stem = os.path.splitext(os.path.basename(name))[0].lower()
    m = re.search(r"(\d+)n?$", stem)
    n = int(m.group(1)) if m else 0
    return n + 1 if stem.startswith("hugeshp") else n    # HUGESHP1 / 2 are sheets 2 and 3
