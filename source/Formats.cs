// File formats of BIT TOWN's PS2 engine: Lethal Skies (LS1), Lethal Skies II (LS2), Space War Attack (SWA).
// Layouts are described in FORMATS.md.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace BitTown
{
    static class Bin
    {
        public static uint U32(byte[] b, int p) => BitConverter.ToUInt32(b, p);
        public static int I32(byte[] b, int p) => BitConverter.ToInt32(b, p);
        public static ushort U16(byte[] b, int p) => BitConverter.ToUInt16(b, p);
        public static short S16(byte[] b, int p) => BitConverter.ToInt16(b, p);
        public static ulong U64(byte[] b, int p) => BitConverter.ToUInt64(b, p);
        public static float F32(byte[] b, int p) => BitConverter.ToSingle(b, p);
        public static float[] Floats(byte[] b, int p, int n)
        {
            var f = new float[n];
            Buffer.BlockCopy(b, p, f, 0, n * 4);
            return f;
        }
        public static byte[] Sub(byte[] b, int p, int n)
        {
            n = Math.Max(0, Math.Min(n, b.Length - p));
            var r = new byte[n];
            Buffer.BlockCopy(b, p, r, 0, n);
            return r;
        }
        public static bool Tag(byte[] b, int p, string s)
        {
            if (p + s.Length > b.Length) return false;
            for (int i = 0; i < s.Length; i++) if (b[p + i] != s[i]) return false;
            return true;
        }
        public static string Text(byte[] b, int p, int max)
        {
            int n = 0;
            while (n < max && p + n < b.Length && b[p + n] != 0) n++;
            return Encoding.GetEncoding(28591).GetString(b, p, n);
        }
    }

    // ------------------------------------------------------------------------------------ compression

    static class Lz
    {
        class Out
        {
            public byte[] A;
            public int N;
            public Out(int size) { A = new byte[Math.Max(size, 256)]; }
            void Room(int k) { if (N + k > A.Length) Array.Resize(ref A, Math.Max(A.Length * 2, N + k)); }
            public void Add(byte v) { Room(1); A[N++] = v; }
            public void Copy(int distance, int length)
            {
                int p = N - distance;
                if (p < 0) throw new InvalidDataException("LZ match before start of data");
                Room(length);
                for (int i = 0; i < length; i++) A[N++] = A[p++];
            }
            public byte[] Done(int limit) { Array.Resize(ref A, Math.Min(N, limit)); return A; }
        }

        /// <summary>DualExpLz8: flag byte MSB first, 1 = literal, 0 = u16 (10 bit distance, 6 bit length).</summary>
        public static byte[] Unpack8(byte[] s, int p, int size, int limit = int.MaxValue)
        {
            var o = new Out(size * 3);
            int end = Math.Min(s.Length, p + size);
            while (p < end && o.N < limit)
            {
                int flags = s[p++];
                for (int bit = 128; bit != 0 && p < end; bit >>= 1)
                {
                    if ((flags & bit) != 0) { o.Add(s[p++]); continue; }
                    if (p + 1 >= end) { if (limit != int.MaxValue) return o.Done(limit); throw new InvalidDataException("truncated LZ8 stream"); }
                    int v = s[p] | s[p + 1] << 8;
                    p += 2;
                    o.Copy(0x400 - (v & 0x3FF), (v >> 10) + 2);
                }
            }
            return o.Done(limit);
        }

        /// <summary>.grp files: LZ8 compressed TIM++ images laid end to end without a table.</summary>
        public static List<byte[]> Streams(byte[] s)
        {
            var list = new List<byte[]>();
            int p = 0;
            while (p + 16 < s.Length && Bin.Tag(s, p + 1, "TM++"))
            {
                var o = new Out(0x10000);
                int need = int.MaxValue;
                while (p < s.Length && o.N < need)
                {
                    int flags = s[p++];
                    for (int bit = 128; bit != 0 && p < s.Length && o.N < need; bit >>= 1)
                    {
                        if ((flags & bit) != 0) { o.Add(s[p++]); continue; }
                        int v = s[p] | s[p + 1] << 8;
                        p += 2;
                        o.Copy(0x400 - (v & 0x3FF), (v >> 10) + 2);
                    }
                    if (need == int.MaxValue && o.N >= 0x80) need = Texture.TimPPSize(o.A);
                }
                list.Add(o.Done(need));
                while (p + 4 <= s.Length && !Bin.Tag(s, p, "TM++")) p++;   // streams may be padded
                if (p + 4 > s.Length) break;
                p--;
            }
            return list;
        }

        /// <summary>expand: top 2 bits of byte 0 select a 10/11/12 bit window, 0xFFFF ends the stream.</summary>
        public static byte[] UnpackX(byte[] s, int p, int size)
        {
            var o = new Out(size * 3);
            int end = Math.Min(s.Length, p + size), flags = s[p++], bits = 10 + (flags >> 6), window = 1 << bits, bit = 0x20;
            while (true)
            {
                for (; bit != 0; bit >>= 1)
                {
                    if ((flags & bit) != 0) { o.Add(s[p++]); continue; }
                    int v = s[p] | s[p + 1] << 8;
                    p += 2;
                    if (v == 0xFFFF) return o.Done(int.MaxValue);
                    o.Copy(window - (v & (window - 1)), (v >> bits) + 2);
                }
                if (p >= end) return o.Done(int.MaxValue);
                flags = s[p++];
                bit = 0x80;
            }
        }
    }

    // ------------------------------------------------------------------------------------ containers

    enum Kind { Empty, Rsx, Jud, Tox, Tim, TimPP, Inf, Text, Raw }

    class Chunk
    {
        public string Name;
        public byte[] Data;
        public Kind Kind;
        public Chunk(string name, byte[] data) { Name = name; Data = data; Kind = Classify(name, data); }
        public bool IsImage => Kind == Kind.Tim || Kind == Kind.TimPP;

        public static bool IsTim(byte[] b) => b.Length >= 4 && b[0] == 0x10 && b[1] == 0 && b[2] == 0 && b[3] == 0x10;

        static Kind Classify(string name, byte[] b)
        {
            if (b.Length == 0) return Kind.Empty;
            if (IsTim(b)) return Kind.Tim;
            if (Bin.Tag(b, 0, "TM++")) return Kind.TimPP;
            if (Bin.Tag(b, 0, "TOX")) return Kind.Tox;
            if (Bin.Tag(b, 0, "INFO")) return Kind.Inf;
            string ext = Path.GetExtension(name).ToLowerInvariant();
            if (ext == ".txt" || ext == ".cnf" || Bin.Tag(b, 0, "MapEditor")) return Kind.Text;
            if (b.Length >= 16)
            {
                uint c = Bin.U32(b, 0), n = c & 0xFFFFFF;
                if (n > 0 && n < 5000 && c >> 24 >= 1 && c >> 24 <= 5 && 4 + 4 * n <= b.Length)
                {
                    uint first = uint.MaxValue;
                    bool ok = true;
                    for (int i = 0; i < n && ok; i++)
                    {
                        uint o = Bin.U32(b, 4 + 4 * i);
                        if (o == uint.MaxValue) continue;
                        if (first == uint.MaxValue) first = o;
                        ok = (long)o + 8 <= b.Length;
                    }
                    if (ok) return first != uint.MaxValue && Bin.U32(b, (int)first) >> 28 == 6 ? Kind.Rsx : Kind.Jud;
                }
            }
            return Kind.Raw;
        }

        public static (int off, int size)[] PackTable(byte[] d, long size)
        {
            if (d.Length < 12) return null;
            uint n = Bin.U32(d, 0);
            if (n == 0 || n >= 512 || 4 + 8 * n > d.Length) return null;
            var t = new (int, int)[n];
            for (int i = 0; i < n; i++)
            {
                uint o = Bin.U32(d, 4 + 8 * i), z = Bin.U32(d, 8 + 8 * i);
                if (o < 4 + 8 * n || (long)o + z > size) return null;
                t[i] = ((int)o, (int)z);
            }
            return t;
        }

        public static List<Chunk> Load(string path) => FromBytes(GameFile.ReadAllBytes(path), Path.GetFileName(path));

        public static List<Chunk> FromBytes(byte[] d, string name)
        {
            var list = new List<Chunk>();
            if (Bin.Tag(d, 0, "BTPK"))
            {
                int n = Bin.I32(d, 4);
                for (int i = 0; i < n; i++)
                {
                    int p = 8 + 16 * i;
                    string nm = Bin.Text(Lz.UnpackX(d, Bin.I32(d, p), Bin.I32(d, p + 4)), 0, 128);
                    list.Add(new Chunk(nm, Lz.UnpackX(d, Bin.I32(d, p + 8), Bin.I32(d, p + 12))));
                }
                return list;
            }
            var whole = new Chunk(name, d);
            if (whole.Kind == Kind.Raw)
            {
                var t = PackTable(d, d.Length);
                if (t != null)
                {
                    string stem = Path.GetFileNameWithoutExtension(name);
                    for (int i = 0; i < t.Length; i++) list.Add(new Chunk($"{stem}[{i}]", Lz.Unpack8(d, t[i].off, t[i].size)));
                    return list;
                }
                if (Bin.Tag(d, 1, "TM++"))
                {
                    int i = 0;
                    foreach (var x in Lz.Streams(d)) list.Add(new Chunk($"{name}[{i++}]", x));
                    return list;
                }
            }
            list.Add(whole);
            return list;
        }
    }

    // ------------------------------------------------------------------------------------ textures

    class Texture
    {
        public string Name, Note;
        public int W, H, Vx, Vy, Slot = -1;
        public byte[] Rgba;

        static uint[] GsPalette(byte[] b, int p)
        {
            var pal = new uint[256];
            for (int i = 0; i < 256; i++)
            {
                int k = p + ((i & ~0x18) | (i & 8) << 1 | (i & 16) >> 1) * 4;          // GS CSM1 order
                pal[i] = (uint)(b[k] | b[k + 1] << 8 | b[k + 2] << 16 | Math.Min(255, b[k + 3] * 255 / 128) << 24);
            }
            return pal;
        }
        public static uint[] PaletteFromGs(byte[] b, int p) => GsPalette(b, p);

        static uint Rgb555(int v) => (uint)((v & 31) * 255 / 31 | (v >> 5 & 31) * 255 / 31 << 8 | (v >> 10 & 31) * 255 / 31 << 16 | 255 << 24);

        static byte[] Expand(byte[] px, int p, int n, uint[] pal)
        {
            var o = new byte[n * 4];
            for (int i = 0; i < n; i++)
            {
                uint c = pal[px[p + i]];
                int k = i * 4;
                o[k] = (byte)c; o[k + 1] = (byte)(c >> 8); o[k + 2] = (byte)(c >> 16); o[k + 3] = (byte)(c >> 24);
            }
            return o;
        }

        public static Texture Parse(Chunk c)
        {
            var t = c.Kind == Kind.Tim ? ParseTim(c.Data) : ParseTimPP(c.Data);
            t.Name = c.Name;
            return t;
        }

        static Texture ParseTim(byte[] b)
        {
            int flags = Bin.I32(b, 4), p = 8;
            var blocks = new List<(int x, int y, int w, int h, int off, int len)>();
            while (p + 12 <= b.Length && blocks.Count < 3)
            {
                int z = Bin.I32(b, p);
                if (z < 12 || p + z > b.Length + 3) break;
                blocks.Add((Bin.U16(b, p + 4), Bin.U16(b, p + 6), Bin.U16(b, p + 8), Bin.U16(b, p + 10), p + 12, Math.Min(z - 12, b.Length - p - 12)));
                p += z;
            }
            bool hasClut = (flags & 8) != 0;
            var clut = blocks[0];
            if (hasClut) blocks.RemoveAt(0);
            var im = blocks[0];
            int mode = flags & 7;
            var t = new Texture { W = im.w, H = im.h, Vx = im.x, Vy = im.y };
            if (mode > 1)
            {
                t.Rgba = new byte[t.W * t.H * 4];
                for (int i = 0; i < t.W * t.H; i++) BitConverter.GetBytes(Rgb555(Bin.U16(b, im.off + 2 * i))).CopyTo(t.Rgba, i * 4);
                t.Note = "16 bit";
                return t;
            }
            t.Slot = clut.y;
            uint[] pal;
            if (blocks.Count > 1 && blocks[1].len >= 1024) { pal = GsPalette(b, blocks[1].off); t.Note = "8 bit, RGBA palette"; }
            else
            {
                pal = new uint[256];
                for (int i = 0; i < 256; i++) pal[i] = i < clut.len / 2 ? Rgb555(Bin.U16(b, clut.off + 2 * i)) : 0xFFFF00FF;
                t.Note = "8 bit, RGB555 palette";
            }
            if (mode == 0)
            {
                t.W *= 4;
                var px = new byte[t.W * t.H];
                for (int i = 0; i < px.Length; i++) px[i] = (byte)(b[im.off + i / 2] >> (i & 1) * 4 & 15);
                t.Rgba = Expand(px, 0, px.Length, pal);
            }
            else
            {
                t.W *= 2;
                t.Rgba = Expand(b, im.off, t.W * t.H, pal);
            }
            return t;
        }

        public static int TimPPSize(byte[] b)
        {
            int mode = Bin.I32(b, 8), flags = Bin.I32(b, 12), w = Bin.I32(b, 28), h = Bin.I32(b, 32);
            return 0x80 + ((flags & 1) != 0 ? 0x400 : 0) + ((flags & 2) != 0 ? w * h * (mode == 4 ? 4 : 1) : 0);
        }

        static Texture ParseTimPP(byte[] b)
        {
            int mode = Bin.I32(b, 8), flags = Bin.I32(b, 12), strip = Bin.I32(b, 36), p = 0x80, bpp = mode == 4 ? 4 : 1;
            var t = new Texture { Vx = Bin.I32(b, 16), Vy = Bin.I32(b, 20), Slot = Bin.I32(b, 24), W = Bin.I32(b, 28), H = Bin.I32(b, 32) };
            uint[] pal = null;
            if ((flags & 1) != 0) { pal = GsPalette(b, p); p += 0x400; }
            if (strip == 0) strip = t.W;
            var px = new byte[t.W * t.H * bpp];
            if ((flags & 2) != 0)
                for (int sx = 0; sx < t.W; sx += strip)                         // stored as vertical strips
                {
                    int sw = Math.Min(strip, t.W - sx) * bpp;
                    for (int y = 0; y < t.H; y++, p += sw) Buffer.BlockCopy(b, p, px, (y * t.W + sx) * bpp, sw);
                }
            if (bpp == 4)
            {
                for (int i = 3; i < px.Length; i += 4) px[i] = (byte)Math.Min(255, px[i] * 255 / 128);
                t.Rgba = px;
                t.Note = "32 bit";
                return t;
            }
            if (pal == null) { pal = new uint[256]; for (uint i = 0; i < 256; i++) pal[i] = i * 0x10101 | 0xFF000000; }
            t.Rgba = Expand(px, 0, px.Length, pal);
            t.Note = "8 bit";
            return t;
        }

        /// <summary>Image size from the header only.</summary>
        public static (int w, int h) SizeOf(Chunk c)
        {
            var b = c.Data;
            if (c.Kind == Kind.TimPP) return (Bin.I32(b, 28), Bin.I32(b, 32));
            int flags = Bin.I32(b, 4), p = (flags & 8) != 0 ? 8 + Bin.I32(b, 8) : 8;
            return (Bin.U16(b, p + 8) * ((flags & 7) == 0 ? 4 : (flags & 7) == 1 ? 2 : 1), Bin.U16(b, p + 10));
        }

        /// <summary>Palette slot of a TIM file without reading the image.</summary>
        public static int SlotOf(string path)
        {
            var h = new byte[20];
            try { using (var f = GameFile.OpenRead(path)) if (f.Read(h, 0, 20) < 20) return -1; }
            catch (IOException) { return -1; }
            catch (UnauthorizedAccessException) { return -1; }
            return Chunk.IsTim(h) && (h[4] & 8) != 0 ? Bin.U16(h, 14) : -1;
        }

        /// <summary>Rectangle of the sheet; parts outside stay transparent.</summary>
        public byte[] Crop(int x, int y, int w, int h)
        {
            if (x == 0 && y == 0 && w == W && h == H) return Rgba;
            var o = new byte[w * h * 4];
            int x0 = Math.Max(0, x), x1 = Math.Min(W, x + w);
            if (x1 > x0)
                for (int j = 0; j < h; j++)
                    if (y + j >= 0 && y + j < H)
                        Buffer.BlockCopy(Rgba, ((y + j) * W + x0) * 4, o, (j * w + x0 - x) * 4, (x1 - x0) * 4);
            return o;
        }
    }

    // ------------------------------------------------------------------------------------ meshes

    struct MatKey : IEquatable<MatKey>
    {
        public ulong Tex0, Alpha, Test;
        public int Prim;
        public bool Equals(MatKey o) => Tex0 == o.Tex0 && Alpha == o.Alpha && Test == o.Test && Prim == o.Prim;
        public override bool Equals(object o) => o is MatKey k && Equals(k);
        public override int GetHashCode() => (Tex0.GetHashCode() * 31 + Alpha.GetHashCode()) * 31 + Test.GetHashCode() * 7 + Prim;
    }

    /// <summary>A decoded GS material: which rectangle of which palette slot, and how it is blended.</summary>
    class Material
    {
        public int Index, X, Y, W, H, Slot, Tfx, Prim, AlphaMode, Fix, Aref, Atst;
        public bool Textured, Blend, Atest;

        static readonly int[] Block8 = { 0, 1, 4, 5, 16, 17, 20, 21, 2, 3, 6, 7, 18, 19, 22, 23, 8, 9, 12, 13, 24, 25, 28, 29, 10, 11, 14, 15, 26, 27, 30, 31 };

        public Material(MatKey k)
        {
            Prim = k.Prim;
            Blend = (k.Prim & 64) != 0;
            AlphaMode = (int)(k.Alpha & 0xFF);
            Fix = (int)(k.Alpha >> 32 & 0xFF);
            Atest = (k.Test & 1) != 0;
            Atst = (int)(k.Test >> 1 & 7);
            Aref = (int)(k.Test >> 4 & 255);
            Textured = k.Tex0 != 0;
            if (Textured) SetTex0(k.Tex0);
        }
        public Material(ulong tex0) { Textured = true; SetTex0(tex0); }

        /// <summary>TEX0: palette slot, and texel rectangle inside its 1024 x 512 area of video memory.</summary>
        void SetTex0(ulong q)
        {
            int tbp = (int)(q & 0x3FFF), tbw = (int)(q >> 14 & 63);
            W = 1 << (int)(q >> 26 & 15);
            H = 1 << (int)(q >> 30 & 15);
            Slot = ((int)(q >> 37 & 0x3FFF) - 0x3F80) >> 2;
            Tfx = (int)(q >> 35 & 3);
            int cols = 8, d = tbp - 0x1A40;
            if (tbw == 8) { d = tbp - 0x3A40; cols = 4; }                       // 512 texel wide area (weapons, HUD)
            else d -= (d >> 11) * 0x800;
            int page = d >> 5, at = Array.IndexOf(Block8, d & 31);
            X = Mod(page, cols) * 128 + at % 8 * 16;
            Y = (page - Mod(page, cols)) / cols * 64 + at / 8 * 16;
        }
        static int Mod(int a, int b) => (a % b + b) % b;

        /// <summary>Position inside a sheet. Some sheets (BALLOON) ignore their stored video memory position.</summary>
        public (int x, int y) In(Texture t)
        {
            int x = X - t.Vx, y = Y - t.Vy % 512;
            return (x >= 0 && x < t.W ? x : Mod(X, t.W), y >= 0 && y < t.H ? y : Mod(Y, t.H));
        }
    }

    class Group
    {
        public MatKey Key;
        public Material Mat;
        public readonly List<int> Idx = new List<int>();
    }

    struct Vif { public bool Call; public int Vn, Bits, N, Addr, Off, Len; }

    class Mesh
    {
        public readonly List<float> Pos = new List<float>(), Nrm = new List<float>(), Col = new List<float>(), St = new List<float>();
        public readonly List<Group> Groups = new List<Group>();
        public int Strips;
        public int Count => Pos.Count / 3;
        public int Triangles => Groups.Sum(g => g.Idx.Count) / 3;
        public float[] Lo = { 0, 0, 0 }, Hi = { 0, 0, 0 };
        public object Gpu;

        public static (int version, uint[] offs) Offsets(byte[] b)
        {
            uint c = Bin.U32(b, 0);
            var o = new uint[c & 0xFFFFFF];
            for (int i = 0; i < o.Length; i++) o[i] = Bin.U32(b, 4 + 4 * i);
            return ((int)(c >> 24), o);
        }

        public static IEnumerable<Vif> Unpacks(byte[] b, int p, int end)
        {
            while (p + 4 <= end)
            {
                uint code = Bin.U32(b, p);
                int cmd = (int)(code >> 24 & 0x7F), num = (int)(code >> 16 & 0xFF), imm = (int)(code & 0xFFFF);
                p += 4;
                if (cmd >= 0x60)
                {
                    int vn = (cmd >> 2 & 3) + 1, vl = cmd & 3, n = num == 0 ? 256 : num, z = (4 >> vl) * vn * n;
                    if (p + z > b.Length) throw new InvalidDataException("mesh data is truncated");
                    yield return new Vif { Vn = vn, Bits = 32 >> vl, N = n, Addr = imm & 0x3FF, Off = p, Len = z };
                    p += z + 3 & ~3;
                }
                else if (cmd == 0x20) p += 4;
                else if (cmd == 0x30 || cmd == 0x31) p += 16;
                else if (cmd == 0x14 || cmd == 0x15 || cmd == 0x17) yield return new Vif { Call = true };
                else if (cmd > 7 && cmd != 0x10 && cmd != 0x11 && cmd != 0x13)
                    throw new InvalidDataException($"unexpected VIF code {cmd:x} at {p - 4:x}");
            }
        }

        public static Mesh Parse(byte[] b, int off)
        {
            var m = new Mesh();
            uint tag = Bin.U32(b, off);
            if (tag >> 28 != 6) return m;
            var state = new MatKey { Alpha = 0x44, Test = 0x50000 };
            var batch = new List<Vif>();
            foreach (var v in Unpacks(b, off + 8, Math.Min(b.Length, off + 16 + (int)(tag & 0xFFFF) * 16)))
            {
                if (!v.Call) { batch.Add(v); continue; }
                m.Batch(b, ref state, batch);
                batch.Clear();
            }
            if (m.Count > 0)
                for (int a = 0; a < 3; a++)
                {
                    m.Lo[a] = float.MaxValue; m.Hi[a] = float.MinValue;
                    for (int i = a; i < m.Pos.Count; i += 3) { m.Lo[a] = Math.Min(m.Lo[a], m.Pos[i]); m.Hi[a] = Math.Max(m.Hi[a], m.Pos[i]); }
                }
            return m;
        }

        void Add(List<float> l, byte[] b, int p, int n) { for (int i = 0; i < n; i++) l.Add(Bin.F32(b, p + 4 * i)); }

        void Batch(byte[] b, ref MatKey state, List<Vif> batch)
        {
            Vif? head = null, vtx = null, w32 = null, flags = null;
            foreach (var u in batch)
            {
                if (u.Vn == 4 && u.Bits == 32 && u.Addr == 0)
                {
                    ulong l = Bin.U64(b, u.Off), r = Bin.U64(b, u.Off + 8);
                    int nreg = (int)(l >> 60);
                    if (nreg == 0) nreg = 16;
                    ulong mask = nreg == 16 ? ulong.MaxValue : (1UL << 4 * nreg) - 1;
                    if ((r & mask) == (0xEEEEEEEEEEEEEEEE & mask))               // A+D packet: GS registers
                        for (int k = 0; k < Math.Min((int)(l & 0x7FFF) * nreg, u.N - 1); k++)
                        {
                            ulong v = Bin.U64(b, u.Off + 16 + 16 * k), reg = Bin.U64(b, u.Off + 24 + 16 * k);
                            if (reg == 6) state.Tex0 = v;
                            else if (reg == 0x42) state.Alpha = v;
                            else if (reg == 0x47) state.Test = v;
                        }
                    else head = u;
                }
                else if (u.Vn == 3 && u.Bits == 32) vtx = u;
                else if (u.Vn == 4 && u.Bits == 32 && u.Addr == 2 && vtx != null) return;   // particle template (CHIP.dat)
                else if (u.Vn == 1 && u.Bits == 32) w32 = u;
                else if (u.Vn == 1 && u.Bits == 8) flags = u;
            }
            if (head == null) return;
            int h = head.Value.Off, n = head.Value.N;
            ulong lo = Bin.U64(b, h), hi = Bin.U64(b, h + 8);
            int nv = (int)(lo & 0x7FFF), prim = (int)(lo >> 47 & 0x7FF), first = Count;
            if ((hi & 15) == 14 && n > 1 && Bin.U64(b, h + 24) == 0x1B)                      // PRMODE overrides PRIM attributes
                prim = prim & 7 | (int)Bin.U64(b, h + 16) & 0x7F8;
            if (nv == 0) return;
            var fl = new byte[nv];
            if (vtx != null)
            {
                var x = vtx.Value;
                int stride = x.N / nv;
                for (int i = 0; i < nv; i++)
                {
                    int p = x.Off + i * stride * 12;
                    Add(Pos, b, p, 3);
                    Add(Nrm, b, p + 12, 3);
                    if (stride == 4)
                    {
                        Add(Col, b, p + 24, 3);
                        Col.Add(w32 != null ? Bin.F32(b, w32.Value.Off + 4 * i) : 128f);
                        Add(St, b, p + 36, 2);
                    }
                    else
                    {
                        Add(Col, b, h + 16 * (x.Addr - 1), 4);                             // constant colour in front of the vertices
                        Add(St, b, p + 24, 2);
                    }
                    fl[i] = flags != null ? b[flags.Value.Off + i] : (byte)(i == 0 ? 1 : 0);
                }
            }
            else
            {
                int hdr = n - nv * 3;
                if (hdr < 1) return;
                for (int i = 0; i < nv; i++)
                {
                    int p = h + (hdr + i * 3) * 16;
                    Add(Pos, b, p, 3);
                    Nrm.Add(0); Nrm.Add(0); Nrm.Add(0);                                   // unlit geometry
                    Add(Col, b, p + 16, 4);
                    Add(St, b, p + 32, 2);
                    fl[i] = b[p + 44];
                }
            }
            if (nv < 3) return;
            var key = state;
            key.Prim = prim;
            if ((prim >> 4 & 1) == 0) key.Tex0 = 0;
            var g = Groups.Find(q => q.Key.Equals(key));
            if (g == null) Groups.Add(g = new Group { Key = key });
            int run = 0, odd = 0;
            for (int i = 0; i < nv; i++)
            {
                if ((fl[i] & 1) != 0) { run = 0; odd = fl[i] >> 5 & 1; Strips++; }
                if (++run < 3) continue;
                int a = first + i - 2, c = first + i - 1;
                if ((run + odd & 1) != 0) { g.Idx.Add(c); g.Idx.Add(a); }                 // counter-clockwise = side the normals point to
                else { g.Idx.Add(a); g.Idx.Add(c); }
                g.Idx.Add(first + i);
            }
        }
    }

    /// <summary>Collision mesh: bounding sphere, vertices and triangles.</summary>
    class Hull
    {
        public float[] Sphere, Pos;
        public int[] Idx;

        public static Hull Parse(byte[] b, uint offset)
        {
            if (offset == uint.MaxValue) return null;
            int off = (int)offset, n = Bin.I32(b, off);
            if (n <= 0 || n > 512 || off + 32 + n * 16 > b.Length) return null;
            var h = new Hull { Sphere = Bin.Floats(b, off + 16, 4), Pos = new float[n * 3] };
            for (int i = 0; i < n; i++) Buffer.BlockCopy(b, off + 32 + i * 16, h.Pos, i * 12, 12);
            var idx = new List<int>();
            for (int p = off + 32 + n * 16; p + 4 <= b.Length; p += 4)
            {
                uint v = Bin.U32(b, p);
                int x = (int)(v >> 5 & 511), y = (int)(v >> 14 & 511), z = (int)(v >> 23 & 511);
                if (v == 0 || x >= n || y >= n || z >= n) break;
                idx.Add(x); idx.Add(y); idx.Add(z);
            }
            h.Idx = idx.ToArray();
            return h;
        }
    }

    // ------------------------------------------------------------------------------------ node trees

    class Pose
    {
        public float[] P, R;
        public Pose(float[] p, float[] r) { P = p; R = r; }
        public bool Near(Pose o)
        {
            for (int i = 0; i < 3; i++) if (Math.Abs(P[i] - o.P[i]) >= 2e-3 || Math.Abs(R[i] - o.R[i]) >= 2e-3) return false;
            return true;
        }
    }

    class Node
    {
        public const int Hidden = 0x3FFF;
        public int I, Parent = -1, Model = -1, Alt = -1, Type, Code, Sub, Flags, Tex, Neutral = -1;
        public float[] Pivot, Ext, Pos = new float[3], Rot = new float[3];
        public readonly List<Pose> Poses = new List<Pose>();
        public string Name;
        public int Sheet;                       // texture sheet number inherited from 'texture group' nodes
        public List<(string group, int weight, bool both)> Channels = new List<(string, int, bool)>();
        public List<Pose> Neg = new List<Pose>(), Path = new List<Pose>();
        public double[] World, Draw;            // filled by Scene.Update

        static readonly Dictionary<int, string> Types = new Dictionary<int, string> {
            { 0, "Part" }, { 1, "Control surface" }, { 2, "Variable wing" }, { 3, "Engine nozzle" }, { 4, "Canopy" }, { 6, "Gear door" },
            { 7, "Missile bay" }, { 8, "Missile bay group" }, { 9, "Landing gear" }, { 10, "Pylon A" }, { 11, "Pylon B" }, { 12, "Pylon C" },
            { 13, "Pylon D" }, { 18, "Moving gate" }, { 21, "Light anchor" }, { 22, "Turret" }, { 23, "Gun muzzle" },
            { 25, "Vapour point" }, { 26, "Afterburner" }, { 27, "Texture group" }, { 29, "Lock-on point" }, { 30, "VTOL nozzle" },
            { 31, "Cockpit part" }, { 32, "Cockpit anchor" } };
        public string TypeName => Types.TryGetValue(Type, out var s) ? s : "Type " + Type;
        public string Label => Type == 1 ? Control(Code) : Type == 0 ? "" : TypeName;
        public string Title => !string.IsNullOrEmpty(Name) ? Name : (Type != 0 ? TypeName : Model >= 0 ? "Part" : "Node") + " " + I.ToString("000");

        static string Control(int c)
        {
            string side = (c & 16) != 0 ? " right" : " left";
            if ((c & 128) != 0)
            {
                var n = new List<string>();
                foreach (var (b, s) in new[] { (1, "Pitch"), (2, "Yaw"), (4, "Roll"), (32, "Flap"), (64, "Airbrake") }) if ((c & b) != 0) n.Add(s);
                return string.Join("/", n) + side;
            }
            if ((c & 64) != 0) return "Airbrake";
            if ((c & 32) != 0) return ((c & 8) != 0 ? "Slat" : "Flap") + side;
            return "Control " + c;
        }

        static readonly Dictionary<int, string> Moving = new Dictionary<int, string> {
            { 2, "Wing sweep" }, { 3, "Nozzles" }, { 4, "Canopy" }, { 6, "Gear doors" }, { 7, "Missile bays" }, { 9, "Landing gear" },
            { 18, "Moving gates" }, { 22, "Turrets" }, { 30, "VTOL nozzles" }, { 36, "Type 36 parts" }, { 37, "Type 37 parts" } };

        public void Finish()
        {
            var rest = new Pose(Pos, Rot);
            for (int k = 0; k < Poses.Count && Neutral < 0; k++) if (Poses[k].Near(rest)) Neutral = k;
            if (Poses.Count == 0) return;
            if (Type == 1)
            {
                if ((Code & 128) != 0)
                {
                    if ((Code & 1) != 0) Channels.Add(("Pitch", 1, true));
                    if ((Code & 2) != 0) Channels.Add(("Yaw", 1, true));
                    if ((Code & 4) != 0) Channels.Add(("Roll", (Code & 16) != 0 ? -1 : 1, true));
                }
                else if ((Code & 64) != 0) Channels.Add(("Airbrake", 1, false));
                else if ((Code & 32) != 0) Channels.Add(((Code & 8) != 0 ? "Slats" : "Flaps", 1, false));
            }
            else if (Moving.TryGetValue(Type, out var g)) Channels.Add((g, 1, Type == 3 || Type == 22));
            if (Poses.Count == 3 && Neutral == 1) { Neg.Add(Poses[0]); Path.Add(Poses[2]); }
            else if (Poses.Count == 2 && Neutral < 0) { Neg.Add(Poses[0]); Path.Add(Poses[1]); }
            else
                for (int k = 0; k < Poses.Count; k++)                           // drop repeats (rest, open, open)
                    if (k != Neutral && (Path.Count == 0 || !Same(Poses[k], Path[Path.Count - 1]))) Path.Add(Poses[k]);
        }
        static bool Same(Pose a, Pose b) => a.P.SequenceEqual(b.P) && a.R.SequenceEqual(b.R);

        /// <summary>Position and rotation with a moving part driven to v (-1..1).</summary>
        public Pose At(double v)
        {
            v = Math.Max(-1, Math.Min(1, v));
            var rest = new Pose(Pos, Rot);
            var list = v < 0 ? Neg : Path;
            if (v == 0 || list.Count == 0) return rest;
            double t = Math.Abs(v) * list.Count;
            int k = Math.Min(list.Count - 1, (int)t);
            Pose a = k == 0 ? rest : list[k - 1], b = list[k];
            t -= k;
            var p = new float[3];
            var r = new float[3];
            for (int i = 0; i < 3; i++) { p[i] = (float)(a.P[i] + (b.P[i] - a.P[i]) * t); r[i] = (float)(a.R[i] + (b.R[i] - a.R[i]) * t); }
            return new Pose(p, r);
        }
    }

    class Track
    {
        public bool HasPos;
        public Pose[] Frames;                   // absolute values
    }

    class Clip
    {
        public readonly SortedDictionary<int, Track> Tracks = new SortedDictionary<int, Track>();
        public int Frames => Tracks.Count == 0 ? 0 : Tracks.Values.Max(t => t.Frames.Length);
    }

    class Marker { public int Node, Kind; public float[] Pos; public byte[] Color; }

    class Tox
    {
        public int Version;
        public List<Node> Nodes;
        public readonly List<Marker> Lights = new List<Marker>(), Effects = new List<Marker>();
        public readonly List<Clip> Clips = new List<Clip>();

        public static Tox Parse(byte[] b)
        {
            var t = new Tox { Version = b[3] - '0' };
            var nodes = new SortedDictionary<int, Node>();
            if (t.Version == 4) t.Read4(b, nodes); else t.Read23(b, nodes);
            t.Nodes = nodes.Values.ToList();
            foreach (var n in t.Nodes) n.Finish();
            foreach (var n in t.Nodes)
            {
                Node k = n;
                for (int guard = 0; k != null && guard < 256; guard++)
                {
                    if (k.Tex != 0) { n.Sheet = k.Tex; break; }
                    nodes.TryGetValue(k.Parent, out k);
                }
            }
            return t;
        }

        static void ModelWord(Node n, uint w)
        {
            int m = (int)(w & 0x7FFF), j = (int)(w >> 15 & 0x7FFF);
            n.Model = m == 0x7FFF ? -1 : m;
            n.Alt = j == 0x7FFF || n.Model < 0 ? -1 : j;                        // mesh for the destroyed state
            n.Flags = (int)(w >> 30);
        }

        // LS1 has bit flags instead of type numbers; the mapping was found by matching aircraft shared with LS2
        static readonly (uint bit, int type)[] Mounts = { (0x2, 5), (0x800, 10), (0x1000, 11), (0x2000, 12), (0x4000, 13), (0x8000, 25), (0x10000, 26), (0x20000, 27), (0x80000, 28), (0x4000000, 19), (0x8000000, 23) };
        static readonly (uint bit, int type)[] Movers = { (1, 4), (0x80, 2), (0x100, 6), (0x200, 9), (0x400, 3) };

        static int Ls1Control(uint f)
        {
            int side = (f & 0x40000000) != 0 ? 16 : 0;
            if ((f & 0x1C) != 0) return 128 | (int)(f >> 3 & 1 | f >> 1 & 2 | f >> 2 & 4 | f & 0x60) | side;
            if ((f & 0x20) != 0) return 32 | side | ((f & 0x20000000) != 0 ? 8 : 0);
            return (f & 0x40) != 0 ? 64 | side : 0;
        }

        void Read23(byte[] b, SortedDictionary<int, Node> nodes)
        {
            int count = b[4], p = Bin.I32(b, 8);
            uint U() { uint v = Bin.U32(b, p); p += 4; return v; }
            float[] V() { var v = Bin.Floats(b, p, 3); p += 12; return v; }
            while (p + 4 <= b.Length)
            {
                uint w = U();
                int op = (int)(w >> 24), ix = (int)(w & 0xFFFFFF);
                if (op == 0x80 || op == 0x81) break;
                if (op == 0x2F)
                {
                    var n = nodes[ix] = new Node { I = ix, Parent = (int)U() };
                    U();
                    ModelWord(n, U());
                    uint at = U(), ab = U();
                    n.Type = (int)(at >> 5); n.Code = (short)(ab & 0xFFFF); n.Sub = (int)(ab >> 16);
                    if ((at & 1) != 0) n.Pivot = V();
                    if ((at & 2) != 0) n.Ext = V();
                    n.Pos = V(); n.Rot = V();
                    for (uint k = at >> 2 & 3; k > 0; k--) n.Poses.Add((at & 16) != 0 ? new Pose(V(), V()) : new Pose(n.Pos, V()));
                    if (n.Type == 27) n.Tex = n.Sub;
                }
                else if (op <= 0x0B || op >= 0x10 && op <= 0x1B)
                {
                    int i = ix / 0xE0;
                    var n = nodes[i] = new Node { I = i };
                    uint par = U(), f = 0;
                    U();
                    n.Parent = par == uint.MaxValue ? -1 : (int)par / 0xE0;
                    ModelWord(n, U());
                    if ((op & 1) == 0) n.Pivot = V();
                    if ((op & 0x10) != 0) n.Ext = V();
                    int k = (op & 15) >> 1;
                    if (k == 0) { n.Rot = V(); n.Pos = V(); continue; }
                    n.Pos = V(); n.Rot = V();
                    if (k == 1) { n.Poses.Add(new Pose(n.Pos, V())); f = U(); }
                    else if (k == 2 || k == 4)
                    {
                        n.Poses.Add(new Pose(n.Pos, V())); n.Poses.Add(new Pose(n.Pos, V()));
                        f = U();
                        if (k == 4) { n.Type = 22; n.Sub = (int)U(); }
                    }
                    else if (k == 3)
                    {
                        f = U();
                        uint v = U();
                        if (f == 0xFFFF) n.Type = 29;
                        else
                        {
                            foreach (var (bit, type) in Mounts) if ((f & bit) != 0) n.Type = type;
                            if ((f & 0x20000) != 0) n.Tex = (int)(v & 0xFF);
                        }
                        n.Sub = (int)(v & 0xFFFF);
                    }
                    else if (k == 5) { n.Poses.Add(new Pose(V(), V())); f = U(); if ((f & 0x2000000) != 0) n.Type = 7; }
                    if (k != 3 && n.Type == 0)
                    {
                        foreach (var (bit, type) in Movers) if ((f & bit) != 0) n.Type = type;
                        if (n.Type == 0 && (f & 0x7C) != 0) { n.Type = 1; n.Code = Ls1Control(f); }
                        else if (n.Type == 2 || n.Type == 3) n.Code = (f & 0x40000000) != 0 ? 16 : 0;
                    }
                }
                else if (op == 0x40)
                {
                    Lights.Add(new Marker { Node = Bin.I32(b, p), Color = Bin.Sub(b, p + 4, 3), Kind = Bin.U16(b, p + 12), Pos = Bin.Floats(b, p + 16, 3) });
                    p += 28;
                }
                else if (op == 0x41)
                {
                    Effects.Add(new Marker { Node = Bin.I32(b, p), Kind = Bin.I32(b, p + 4), Pos = Bin.Floats(b, p + 12, 3) });
                    p += 36;
                }
                else if (op == 0x30) p += 24;
                else throw new InvalidDataException($"unknown node command {op:x}");
            }
            for (int s = 1; s < count; s++)
            {
                var clip = new Clip();
                p = Bin.I32(b, 8 + 4 * s);
                for (bool more = true; more;)
                {
                    int ni = (int)U(), frames = (int)U();
                    bool hasPos = U() != 0;
                    more = U() != 0;
                    nodes.TryGetValue(ni, out var n);
                    var tr = new Track { HasPos = hasPos, Frames = new Pose[frames] };
                    for (int i = 0; i < frames; i++)                              // stored as offsets from the rest pose
                    {
                        float[] dp = hasPos ? V() : null, dr = V();
                        if (n == null) continue;
                        tr.Frames[i] = new Pose(hasPos ? Sum(n.Pos, dp) : n.Pos, Sum(n.Rot, dr));
                    }
                    if (n != null) clip.Tracks[ni] = tr;
                }
                Clips.Add(clip);
            }
        }
        static float[] Sum(float[] a, float[] b) => new[] { (float)((double)a[0] + b[0]), (float)((double)a[1] + b[1]), (float)((double)a[2] + b[2]) };

        void Read4(byte[] b, SortedDictionary<int, Node> nodes)
        {
            int count = Bin.I32(b, 8), total = Bin.I32(b, 12), p = Bin.I32(b, 16);
            float[] V() { var v = Bin.Floats(b, p, 3); p += 12; return v; }
            while (p < b.Length && b[p] != 0xFF)
            {
                int op = b[p];
                if (op == 0)
                {
                    var n = new Node {
                        Type = b[p + 1], Code = Bin.S16(b, p + 2), I = Bin.S16(b, p + 4), Parent = Bin.S16(b, p + 6), Model = Bin.S16(b, p + 10),
                        Alt = Bin.S16(b, p + 12), Flags = Bin.U16(b, p + 14) };
                    p += 16;
                    nodes[n.I] = n;
                    n.Sub = n.Flags >> 8;
                    n.Pos = V(); n.Rot = V();
                    if ((n.Flags & 2) != 0) n.Pivot = V();
                    if ((n.Flags & 4) != 0) n.Ext = V();
                    if ((n.Flags & 8) != 0)
                    {
                        int k = Bin.U16(b, p);
                        p += 4;
                        for (; k > 0; k--) n.Poses.Add((n.Flags & 16) != 0 ? new Pose(V(), V()) : new Pose(n.Pos, V()));
                    }
                    if (n.Type == 27) n.Tex = n.Sub;
                }
                else if (op == 0xFE)
                {
                    int i = Bin.U16(b, p + 2), z = Bin.U16(b, p + 4);
                    nodes[i].Name = Bin.Text(b, p + 6, z - 6);
                    p += z;
                }
                else if (op == 1)
                {
                    Lights.Add(new Marker { Kind = b[p + 2], Node = Bin.I32(b, p + 4), Pos = Bin.Floats(b, p + 8, 3), Color = Bin.Sub(b, p + 24, 3) });
                    p += 28;
                }
                else if (op == 2)
                {
                    Effects.Add(new Marker { Kind = b[p + 1], Node = Bin.I32(b, p + 4), Pos = Bin.Floats(b, p + 8, 3) });
                    p += 32;
                }
                else throw new InvalidDataException($"unknown node command {op:x} at {p:x}");
            }
            if (nodes.Count != total) throw new InvalidDataException("node count mismatch");
            for (int s = 1; s < count; s++)
            {
                var clip = new Clip();
                p = Bin.I32(b, 16 + 4 * s);
                while (b[p] == 3)
                {
                    int fl = b[p + 1], ni = Bin.U16(b, p + 2), frames = Bin.I32(b, p + 4);
                    p += 8;
                    var n = nodes[ni];
                    var tr = new Track { HasPos = (fl & 16) != 0, Frames = new Pose[frames] };
                    for (int i = 0; i < frames; i++) tr.Frames[i] = new Pose(tr.HasPos ? V() : n.Pos, (fl & 8) != 0 ? V() : n.Rot);
                    clip.Tracks[ni] = tr;
                }
                Clips.Add(clip);
            }
        }
    }

    // ------------------------------------------------------------------------------------ terrain

    /// <summary>40 x 40 tiles of 512 units with 8 x 8 cells each.</summary>
    static class Terrain
    {
        public const int Tiles = 40, TileSize = 512;

        /// <summary>Byte address of a texel in a PSMT8 image that was uploaded as PSMCT32.</summary>
        static int Swizzle(int x, int y, int w)
        {
            int swap = ((y + 2 >> 2) & 1) * 4, py = ((y & ~3) >> 1) + (y & 1) & 7;
            return (y & ~15) * w + (x & ~15) * 2 + py * w * 2 + ((x + swap) & 7) * 4 + (y >> 1 & 1) + (x >> 2 & 2);
        }

        public static bool IsTiled(string rsx)
        {
            var h = new byte[12];
            using (var f = GameFile.OpenRead(rsx)) f.Read(h, 0, 12);
            return Bin.U32(h, 8) - Bin.U32(h, 4) == 5984;
        }

        public static float[] Heights(string path)
        {
            var b = GameFile.ReadAllBytes(path);
            var v = new float[1600 * 81];
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".vty") Buffer.BlockCopy(b, 0, v, 0, v.Length * 4);
            else if (ext == ".hei") for (int i = 0; i < 1600; i++) Buffer.BlockCopy(b, i * 336, v, i * 324, 324);
            else
            {
                var offs = Mesh.Offsets(b).offs;
                for (int i = 0; i < 1600; i++) for (int k = 0; k < 81; k++) v[i * 81 + k] = Bin.F32(b, (int)offs[i] + 0x10E8 + k * 16 + 12);
            }
            return v;
        }

        public static List<string> ColourFiles(string path)
        {
            if (Path.GetExtension(path).ToLowerInvariant() == ".rsx") return new List<string> { path };
            return GameFile.Files(Path.GetDirectoryName(path)).Where(f => f.ToLowerInvariant().EndsWith(".map")).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static Texture Colours(string path)
        {
            var b = GameFile.ReadAllBytes(path);
            bool map = path.ToLowerInvariant().EndsWith(".map");
            uint[] offs = map ? null : Mesh.Offsets(b).offs;
            var pal = Texture.PaletteFromGs(b, map ? 0 : (int)offs[1599] + 5984);
            var order = new int[4096];
            for (int i = 0; i < 4096; i++) order[i] = Swizzle(i % 64, i / 64, 64);
            int size = Tiles * 64;
            var o = new byte[size * size * 4];
            for (int t = 0; t < 1600; t++)
            {
                int src = map ? 1024 + t * 4096 : (int)offs[t] + 0x70;
                for (int i = 0; i < 4096; i++)
                {
                    uint c = pal[b[src + order[i]]];
                    int d = ((t / Tiles * 64 + i / 64) * size + t % Tiles * 64 + i % 64) * 4;
                    o[d] = (byte)c; o[d + 1] = (byte)(c >> 8); o[d + 2] = (byte)(c >> 16); o[d + 3] = 255;
                }
            }
            return new Texture { Name = Path.GetFileNameWithoutExtension(path), W = size, H = size, Rgba = o, Note = "terrain colour map" };
        }

        /// <summary>One mesh from the height grid.</summary>
        public static Mesh Grid(string path)
        {
            var h = Heights(path);
            const int V = Tiles * 8 + 1, S = TileSize / 8;
            float At(int x, int z)
            {
                x = Math.Max(0, Math.Min(V - 1, x)); z = Math.Max(0, Math.Min(V - 1, z));
                int tx = Math.Min(Tiles - 1, x >> 3), tz = Math.Min(Tiles - 1, z >> 3);
                return h[(tz * Tiles + tx) * 81 + (z - tz * 8) * 9 + x - tx * 8];
            }
            var m = new Mesh();
            for (int z = 0; z < V; z++)
                for (int x = 0; x < V; x++)
                {
                    m.Pos.Add((x - V / 2) * S); m.Pos.Add(At(x, z)); m.Pos.Add(-(z - V / 2) * S);
                    double dx = (At(x + 1, z) - At(x - 1, z)) / (2.0 * S), dz = -(At(x, z + 1) - At(x, z - 1)) / (2.0 * S), l = Math.Sqrt(dx * dx + dz * dz + 1);
                    m.Nrm.Add((float)(dx / l)); m.Nrm.Add((float)(-1 / l)); m.Nrm.Add((float)(dz / l));
                    m.St.Add(x / (float)(V - 1)); m.St.Add(z / (float)(V - 1));
                    for (int k = 0; k < 4; k++) m.Col.Add(128);
                }
            var g = new Group();
            for (int z = 0; z < V - 1; z++)
                for (int x = 0; x < V - 1; x++)
                {
                    int a = z * V + x;
                    g.Idx.AddRange(new[] { a, a + 1, a + V, a + 1, a + V + 1, a + V });
                }
            m.Groups.Add(g);
            Orient(m);
            return m;
        }

        /// <summary>Canyon maps (M04, M12, M16): (u, v, height), RGBA and (grid index, strip flag) per vertex.</summary>
        public static Mesh Canyon(string path, out int slot)
        {
            var b = GameFile.ReadAllBytes(path);
            var m = new Mesh();
            var g = new Group();
            slot = -1;
            var offs = Mesh.Offsets(b).offs;
            float half = Tiles * TileSize / 2;
            for (int t = 0; t < offs.Length; t++)
            {
                int o = (int)offs[t], tw = 1024, th = 512;
                float tx = t % Tiles * TileSize - half, tz = t / Tiles * TileSize - half;
                ulong clamp = 0;
                Vif? vv = null, cc = null, gg = null;
                foreach (var u in Mesh.Unpacks(b, o + 8, o + 16 + (int)(Bin.U32(b, o) & 0xFFFF) * 16))
                {
                    if (!u.Call)
                    {
                        if (u.Vn == 3 && u.Bits == 32) vv = u;
                        else if (u.Vn == 4 && u.Bits == 8) cc = u;
                        else if (u.Vn == 2 && u.Bits == 8) gg = u;
                        else if (u.Vn == 4 && u.Bits == 32 && u.Addr == 0)
                            for (int k = 1; k < 3; k++)
                            {
                                ulong val = Bin.U64(b, u.Off + 16 * k), reg = Bin.U64(b, u.Off + 16 * k + 8);
                                if (reg == 6) { var q = new Material(val); slot = q.Slot; tw = q.W; th = q.H; }
                                else if (reg == 8 && (val & 15) == 15) clamp = val;
                            }
                        continue;
                    }
                    if (vv != null && cc != null && gg != null)
                    {
                        // region repeat: texel = (texel & mask) | base. Triangles are moved whole into their cell.
                        double[] cell = { (clamp >> 4 & 1023) + 1, (clamp >> 24 & 1023) + 1 }, bas = { clamp >> 14 & 1023, clamp >> 34 & 1023 };
                        int run = 0, n = vv.Value.N;
                        for (int i = 0; i < n; i++)
                        {
                            run = (b[gg.Value.Off + 2 * i + 1] & 1) != 0 ? 1 : run + 1;
                            if (run < 3) continue;
                            var d = new double[2];
                            for (int a = 0; a < 2 && clamp != 0; a++)
                            {
                                double c = 0;
                                for (int j = i - 2; j <= i; j++) c += Bin.F32(b, vv.Value.Off + 12 * j + 4 * a) * (a == 0 ? tw : th);
                                d[a] = bas[a] - Math.Floor(c / 3 / cell[a]) * cell[a];
                            }
                            for (int j = i - 2; j <= i; j++)
                            {
                                int k = b[gg.Value.Off + 2 * j] - 60, v = vv.Value.Off + 12 * j;       // 60 = VU address of grid vertex 0
                                g.Idx.Add(m.Count);
                                m.Pos.Add(tx + k % 9 * 64); m.Pos.Add(Bin.F32(b, v + 8)); m.Pos.Add(-(tz + k / 9 * 64));
                                for (int a = 0; a < 2; a++)
                                {
                                    double s = Bin.F32(b, v + 4 * a) * (double)(a == 0 ? tw : th) + d[a];
                                    if (clamp != 0) s = Math.Min(Math.Max(s, bas[a] + .5), bas[a] + cell[a] - .5);
                                    m.St.Add((float)s);
                                }
                                for (int a = 0; a < 4; a++) m.Col.Add(b[cc.Value.Off + 4 * j + a]);
                            }
                        }
                    }
                    vv = cc = gg = null;
                }
            }
            m.Groups.Add(g);
            Orient(m);
            // smooth normals from the shared grid positions
            var sum = new Dictionary<(float, float, float), double[]>();
            for (int i = 0; i < g.Idx.Count; i += 3)
            {
                var n = Normal(m, g.Idx[i], g.Idx[i + 1], g.Idx[i + 2]);
                for (int k = 0; k < 3; k++)
                {
                    int v = g.Idx[i + k] * 3;
                    var key = (m.Pos[v], m.Pos[v + 1], m.Pos[v + 2]);
                    if (!sum.TryGetValue(key, out var q)) sum[key] = q = new double[3];
                    for (int a = 0; a < 3; a++) q[a] += n[a];
                }
            }
            for (int v = 0; v < m.Pos.Count; v += 3)
            {
                var q = sum[(m.Pos[v], m.Pos[v + 1], m.Pos[v + 2])];
                double l = Math.Sqrt(q[0] * q[0] + q[1] * q[1] + q[2] * q[2]);
                for (int a = 0; a < 3; a++) m.Nrm.Add((float)(l > 0 ? q[a] / l : a == 1 ? -1 : 0));
            }
            return m;
        }

        static double[] Normal(Mesh m, int a, int b, int c)
        {
            var p = m.Pos;
            double ux = p[b * 3] - p[a * 3], uy = p[b * 3 + 1] - p[a * 3 + 1], uz = p[b * 3 + 2] - p[a * 3 + 2];
            double vx = p[c * 3] - p[a * 3], vy = p[c * 3 + 1] - p[a * 3 + 1], vz = p[c * 3 + 2] - p[a * 3 + 2];
            return new[] { uy * vz - uz * vy, uz * vx - ux * vz, ux * vy - uy * vx };
        }

        /// <summary>Make every triangle face up (-Y) and fill in the bounds.</summary>
        static void Orient(Mesh m)
        {
            var x = m.Groups[0].Idx;
            for (int i = 0; i < x.Count; i += 3)
                if (Normal(m, x[i], x[i + 1], x[i + 2])[1] > 0) { int t = x[i]; x[i] = x[i + 1]; x[i + 1] = t; }
            for (int a = 0; a < 3; a++)
            {
                m.Lo[a] = float.MaxValue; m.Hi[a] = float.MinValue;
                for (int i = a; i < m.Pos.Count; i += 3) { m.Lo[a] = Math.Min(m.Lo[a], m.Pos[i]); m.Hi[a] = Math.Max(m.Hi[a], m.Pos[i]); }
            }
        }
    }

    // ------------------------------------------------------------------------------------ finding files

    static class Finder
    {
        // models whose sheet has an unrelated name (found by eye)
        static readonly Dictionary<string, string> Alias = new Dictionary<string, string> { { "barrierl", "mship" }, { "barrierm", "mship" }, { "ssmiss", "ssbatt" }, { "hugeship", "hugeshp" } };

        /// <summary>Start of the names of a model's own sheets.</summary>
        public static string SheetStem(string path)
        {
            string stem = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
            return Alias.TryGetValue(stem, out var a) ? a : stem;
        }

        /// <summary>Neighbouring .tim files that could fill palette slots a model does not carry itself, best match first.</summary>
        public static List<(string path, int slot)> Textures(string path, HashSet<int> slots)
        {
            string here = Path.GetDirectoryName(Path.GetFullPath(path)), stem = SheetStem(path);
            var dirs = new List<string> { here };
            string up = Path.GetDirectoryName(here);
            if (up != null) dirs.Add(up);
            for (int i = 0; i < 4 && up != null; i++, up = Path.GetDirectoryName(up))
                foreach (var d in new[] { "aircraft", "others" })
                {
                    string q = Path.Combine(up, d);
                    if (GameFile.DirExists(q) && !dirs.Contains(q, StringComparer.OrdinalIgnoreCase)) dirs.Add(q);
                }
            var found = new List<(int rank, int common, string name, string path, int slot)>();
            for (int r = 0; r < dirs.Count; r++)
            {
                string[] files;
                try { files = GameFile.Files(dirs[r]); }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }
                foreach (var f in files)
                {
                    if (!f.ToLowerInvariant().EndsWith(".tim")) continue;
                    int s = Texture.SlotOf(f);
                    if (!slots.Contains(s)) continue;
                    string fs = Path.GetFileNameWithoutExtension(f).ToLowerInvariant();
                    int k = 0;
                    while (k < fs.Length && k < stem.Length && fs[k] == stem[k]) k++;
                    found.Add((Math.Min(r, 2), -k, Path.GetFileName(f).ToLowerInvariant(), f, s));
                }
            }
            return found.OrderBy(x => x.rank).ThenBy(x => x.common).ThenBy(x => x.name, StringComparer.Ordinal).Select(x => (x.path, x.slot)).ToList();
        }

        /// <summary>Sheet number used by 'texture group' nodes: S01_1.tim = 1, AIRCV2.tim = 2, M05_4N.TIM = 4.</summary>
        public static int SheetNumber(string path)
        {
            string stem = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
            var m = Regex.Match(stem, @"(\d+)n?$");
            int n = m.Success && m.Groups[1].Length < 9 ? int.Parse(m.Groups[1].Value) : 0;
            return stem.StartsWith("hugeshp") ? n + 1 : n;                          // HUGESHP1 / 2 are sheets 2 and 3
        }

        public enum FileKind { None, Model, Image, Terrain, Script }

        /// <summary>What a file holds, from its header only.</summary>
        public static FileKind Sniff(string p)
        {
            string ext = Path.GetExtension(p).ToLowerInvariant();
            if (ext == ".tim") return FileKind.Image;
            if (ext == ".hei") return FileKind.Terrain;
            if (ext == ".vty")                                                      // canyon maps have the same ground, textured, in the .rsx
                return !GameFile.Exists(Path.ChangeExtension(p, ".map")) && GameFile.Exists(Path.ChangeExtension(p, ".rsx")) ? FileKind.None : FileKind.Terrain;
            if (ext != ".rsx" && ext != ".dat" && ext != ".pac" && ext != ".grp") return FileKind.None;
            using (var f = GameFile.OpenRead(p))
            {
                var h = new byte[4096];
                int got = f.Read(h, 0, h.Length);
                if (got < 16) return FileKind.None;
                if (got < h.Length) Array.Resize(ref h, got);
                if (ext == ".rsx")
                {
                    if ((Bin.U32(h, 0) & 0xFFFFFF) != 1600) return FileKind.Model;
                    string stem = p.Substring(0, p.Length - 3);
                    return GameFile.Exists(stem + "vty") && GameFile.Exists(stem + "map") ? FileKind.None : FileKind.Terrain;
                }
                if (Chunk.IsTim(h)) return FileKind.Image;
                if (Bin.Tag(h, 0, "BTPK")) return Path.GetFileName(p).ToLowerInvariant().StartsWith("mission") ? FileKind.Script : FileKind.Model;
                if (Bin.Tag(h, 0, "MapEditor")) return FileKind.Script;
                var t = Chunk.PackTable(h, f.Length);
                if (t == null) return Bin.Tag(h, 1, "TM++") ? FileKind.Image : FileKind.None;
                bool image = false, text = false;
                foreach (var (off, size) in t.Take(12))
                {
                    if (size < 4) continue;
                    var s = new byte[Math.Min(size, 24)];
                    f.Position = off;
                    f.Read(s, 0, s.Length);
                    byte[] u;
                    try { u = Lz.Unpack8(s, 0, s.Length, 8); }
                    catch (InvalidDataException) { continue; }
                    if (u.Length < 4) continue;
                    uint c = Bin.U32(u, 0);
                    if (Bin.Tag(u, 0, "TOX") || (c & 0xFFFFFF) > 0 && (c & 0xFFFFFF) < 5000 && c >> 24 >= 1 && c >> 24 <= 5) return FileKind.Model;
                    if (Chunk.IsTim(u) || Bin.Tag(u, 0, "TM++")) image = true;
                    else if (Bin.Tag(u, 0, "Map")) text = true;
                }
                return image ? FileKind.Image : text ? FileKind.Script : FileKind.None;
            }
        }
    }
}
