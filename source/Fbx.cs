// Binary FBX 7.4 writer and the scene exporter. Textures are written as PNG next to the FBX and can be embedded too.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace BitTown
{
    /// <summary>One element of an FBX file: name, typed properties and children.</summary>
    class FbxNode
    {
        public readonly string Name;
        public readonly List<object> Props = new List<object>();
        public readonly List<FbxNode> Kids = new List<FbxNode>();
        public FbxNode(string name, params object[] props) { Name = name; Props.AddRange(props); }
        public FbxNode Add(string name, params object[] props) { var n = new FbxNode(name, props); Kids.Add(n); return n; }
        public FbxNode P70() => Kids.Find(k => k.Name == "Properties70") ?? Add("Properties70");
        public FbxNode P(string name, string type, string sub, string flags, params object[] values)
        {
            P70().Kids.Add(new FbxNode("P", new object[] { name, type, sub, flags }.Concat(values).ToArray()));
            return this;
        }

        public void Write(BinaryWriter w, bool last)
        {
            long start = w.BaseStream.Position;
            w.Write(0); w.Write(Props.Count); w.Write(0);
            var nm = Encoding.ASCII.GetBytes(Name);
            w.Write((byte)nm.Length); w.Write(nm);
            long p0 = w.BaseStream.Position;
            foreach (var p in Props) Prop(w, p);
            long p1 = w.BaseStream.Position;
            for (int i = 0; i < Kids.Count; i++) Kids[i].Write(w, i == Kids.Count - 1);
            if (Kids.Count > 0 || Props.Count == 0 && !last || Name == "AnimationStack" || Name == "AnimationLayer") w.Write(new byte[13]);
            long end = w.BaseStream.Position;
            if (end > uint.MaxValue) throw new IOException("The FBX file would be larger than 4 GB.");
            w.BaseStream.Position = start;
            w.Write((uint)end);
            w.BaseStream.Position = start + 8;
            w.Write((uint)(p1 - p0));
            w.BaseStream.Position = end;
        }

        static void Prop(BinaryWriter w, object o)
        {
            switch (o)
            {
                case bool v: w.Write((byte)'C'); w.Write(v); break;
                case short v: w.Write((byte)'Y'); w.Write(v); break;
                case int v: w.Write((byte)'I'); w.Write(v); break;
                case long v: w.Write((byte)'L'); w.Write(v); break;
                case float v: w.Write((byte)'F'); w.Write(v); break;
                case double v: w.Write((byte)'D'); w.Write(v); break;
                case string v: { var b = Encoding.UTF8.GetBytes(v); w.Write((byte)'S'); w.Write(b.Length); w.Write(b); break; }
                case byte[] v: w.Write((byte)'R'); w.Write(v.Length); w.Write(v); break;
                case int[] v: Array(w, 'i', v, 4); break;
                case long[] v: Array(w, 'l', v, 8); break;
                case float[] v: Array(w, 'f', v, 4); break;
                case double[] v: Array(w, 'd', v, 8); break;
                default: throw new InvalidOperationException("no FBX type for " + o.GetType());
            }
        }

        static void Array(BinaryWriter w, char type, Array a, int size)
        {
            var raw = new byte[a.Length * size];
            Buffer.BlockCopy(a, 0, raw, 0, raw.Length);
            w.Write((byte)type);
            w.Write(a.Length);
            bool pack = raw.Length > 1024;
            var data = pack ? Zlib(raw) : raw;
            w.Write(pack ? 1 : 0);
            w.Write(data.Length);
            w.Write(data);
        }

        static byte[] Zlib(byte[] raw)
        {
            using (var m = new MemoryStream())
            {
                m.WriteByte(0x78); m.WriteByte(0x9C);
                using (var d = new DeflateStream(m, CompressionLevel.Optimal, true)) d.Write(raw, 0, raw.Length);
                uint a = 1, b = 0;
                foreach (byte x in raw) { a = (a + x) % 65521; b = (b + a) % 65521; }
                m.WriteByte((byte)(b >> 8)); m.WriteByte((byte)b); m.WriteByte((byte)(a >> 8)); m.WriteByte((byte)a);
                return m.ToArray();
            }
        }

        // These three belong together: the footer code is only valid for this file id and creation time.
        public const string Time = "1970-01-01 10:00:00:000";
        public static readonly byte[] FileId = { 0x28, 0xb3, 0x2a, 0xeb, 0xb6, 0x24, 0xcc, 0xc2, 0xbf, 0xc8, 0xb0, 0x2a, 0xa9, 0x2b, 0xfc, 0xf1 };
        static readonly byte[] Foot = { 0xfa, 0xbc, 0xab, 0x09, 0xd0, 0xc8, 0xd4, 0x66, 0xb1, 0x76, 0xfb, 0x83, 0x1c, 0xf7, 0x26, 0x7e };
        static readonly byte[] End = { 0xf8, 0x5a, 0x8c, 0x6a, 0xde, 0xf5, 0xd9, 0x7e, 0xec, 0xe9, 0x0c, 0xe3, 0x75, 0x8f, 0x29, 0x0b };

        public static void Save(string path, List<FbxNode> top)
        {
            using (var f = File.Create(path))
            using (var w = new BinaryWriter(f))
            {
                w.Write(Encoding.ASCII.GetBytes("Kaydara FBX Binary  \0\x1a\0"));
                w.Write(7400);
                foreach (var n in top) n.Write(w, false);
                w.Write(new byte[13]);
                w.Write(Foot);
                w.Write(0);
                w.Write(new byte[16 - (int)(f.Position % 16)]);
                w.Write(7400);
                w.Write(new byte[120]);
                w.Write(End);
            }
        }
    }

    class ExportOptions
    {
        public bool Animations = true, Embed = true, Flames, Collision, Destroyed, KeepPose, VisibleOnly;
    }

    class ExportResult
    {
        public string Fbx;
        public readonly List<string> Images = new List<string>();
        public int Meshes, Triangles, Clips;
        public readonly List<string> Notes = new List<string>();
    }

    static class Images
    {
        /// <summary>RGBA bytes to a bitmap; without alpha the result is 24 bit.</summary>
        public static Bitmap ToBitmap(byte[] rgba, int w, int h, bool alpha)
        {
            var bmp = new Bitmap(w, h, alpha ? PixelFormat.Format32bppArgb : PixelFormat.Format24bppRgb);
            var d = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, bmp.PixelFormat);
            int px = alpha ? 4 : 3;
            var row = new byte[w * px];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0, s = y * w * 4, t = 0; x < w; x++, s += 4, t += px)
                {
                    row[t] = rgba[s + 2]; row[t + 1] = rgba[s + 1]; row[t + 2] = rgba[s];
                    if (alpha) row[t + 3] = rgba[s + 3];
                }
                Marshal.Copy(row, 0, d.Scan0 + y * d.Stride, row.Length);
            }
            bmp.UnlockBits(d);
            return bmp;
        }
        public static byte[] Png(byte[] rgba, int w, int h, bool alpha)
        {
            using (var b = ToBitmap(rgba, w, h, alpha))
            using (var m = new MemoryStream()) { b.Save(m, ImageFormat.Png); return m.ToArray(); }
        }
        public static bool HasAlpha(byte[] rgba)
        {
            for (int i = 3; i < rgba.Length; i += 4) if (rgba[i] != 255) return true;
            return false;
        }
        public static string SafeName(string s)
        {
            var b = new StringBuilder();
            foreach (char c in s) b.Append(char.IsLetterOrDigit(c) && c < 128 || c == '-' || c == '.' ? c : '_');
            return b.ToString().Trim('_', '.');
        }
    }

    /// <summary>
    /// Writes a scene as FBX: one object per part with its origin on the hinge, materials, textures, vertex colours,
    /// recorded motions and one animation per group of moving parts.
    /// </summary>
    class FbxExporter
    {
        const long Second = 46186158000;
        const int Fps = 30;

        class Mat3d { public long Id; public string Name; public bool Plain; }
        class Geo { public long Id; public List<Mat3d> Materials = new List<Mat3d>(); }

        readonly Scene s;
        readonly ExportOptions o;
        readonly ExportResult res = new ExportResult();
        readonly FbxNode objects = new FbxNode("Objects"), links = new FbxNode("Connections");
        readonly Dictionary<(Mesh, int, Node), Geo> geos = new Dictionary<(Mesh, int, Node), Geo>();
        readonly Dictionary<(Material, Sheet, bool), Mat3d> mats = new Dictionary<(Material, Sheet, bool), Mat3d>();
        readonly Dictionary<string, Mat3d> plain = new Dictionary<string, Mat3d>();
        readonly Dictionary<(Sheet, int, int, int, int, bool), long> texes = new Dictionary<(Sheet, int, int, int, int, bool), long>();
        readonly HashSet<string> imageNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase), objectNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly string dir, imageDir;
        long nextId = 1000000;

        FbxExporter(Scene scene, string path, ExportOptions options)
        {
            s = scene; o = options;
            res.Fbx = Path.GetFullPath(path);
            dir = Path.GetDirectoryName(res.Fbx);
            imageDir = Path.GetFileNameWithoutExtension(path) + "_textures";
        }

        public static ExportResult Export(Scene scene, string path, ExportOptions options)
        {
            var x = new FbxExporter(scene, path, options);
            x.Run();
            return x.res;
        }

        // Game space is +X right, +Y down, +Z forward. Half a turn about Z gives +Y up with the nose along +Z.
        static double[] Turn(double[] m)
        {
            var r = (double[])m.Clone();
            for (int c = 0; c < 4; c++) for (int k = 0; k < 3; k++) if ((c < 2) != (k < 2)) r[c * 4 + k] = -r[c * 4 + k];
            return r;
        }

        /// <summary>XYZ Euler angles in degrees, on the branch closest to the previous key.</summary>
        static double[] Angles(double[] m, double[] prev)
        {
            double sy = -m[2], cy = Math.Sqrt(m[0] * m[0] + m[1] * m[1]), x, y = Math.Atan2(sy, cy), z;
            if (cy > 1e-6) { x = Math.Atan2(m[6], m[10]); z = Math.Atan2(m[1], m[0]); }
            else { x = Math.Atan2(-m[9], m[5]); z = 0; }
            double k = 180 / Math.PI;
            var a = new[] { x * k, y * k, z * k };
            if (prev == null) return a;
            var b = new[] { a[0] + 180, 180 - a[1], a[2] + 180 };
            double da = 0, db = 0;
            for (int i = 0; i < 3; i++)
            {
                a[i] += Math.Round((prev[i] - a[i]) / 360) * 360;
                b[i] += Math.Round((prev[i] - b[i]) / 360) * 360;
                da += Math.Abs(a[i] - prev[i]); db += Math.Abs(b[i] - prev[i]);
            }
            return da <= db + 1e-6 ? a : b;
        }

        long NewId() => nextId++;
        static string Named(string name, string cls) => name + "\0\x01" + cls;
        void Link(long child, long parent) => links.Add("C", "OO", child, parent);
        void Link(long child, long parent, string prop) => links.Add("C", "OP", child, parent, prop);
        string Unique(HashSet<string> set, string name)
        {
            string n = name;
            for (int i = 2; !set.Add(n); i++) n = name + "_" + i;
            return n;
        }

        void Run()
        {
            if (s.Sets.Count == 0) throw new InvalidDataException("The file holds no meshes.");
            Directory.CreateDirectory(dir);
            var ids = new Dictionary<int, long>();
            var rest = o.KeepPose ? s.Pose : null;
            var order = new List<Node>();
            void Walk(int i) { foreach (var n in s.ChildrenOf(i)) { order.Add(n); Walk(n.I); } }
            Walk(-1);
            foreach (var n in order)
            {
                long id = ids[n.I] = NewId();
                var mesh = Exported(n) ? s.MeshOf(n, o.Destroyed) : null;
                string name = Unique(objectNames, n.Title);
                var model = Model(id, name, mesh != null ? "Mesh" : "Null", Place(n, s.Local(n, rest, null, 0)), null);
                if (!string.IsNullOrEmpty(n.Label)) model.P("BitTownType", "KString", "", "U", n.Label);
                Link(id, s.ById.ContainsKey(n.Parent) ? ids[n.Parent] : 0);
                if (mesh != null)
                {
                    var g = Geometry(mesh, n, name);
                    Link(g.Id, id);
                    foreach (var m in g.Materials) Link(m.Id, id);
                    res.Meshes++;
                    res.Triangles += mesh.Triangles;
                }
                else NullAttribute(id, name);
                if (o.Collision && s.HullOf(n) is Hull h && h.Idx.Length > 0) Collision(h, n, id, name);
            }
            if (o.Animations) Clips(order, ids);
            FbxNode.Save(res.Fbx, Header());
        }

        bool Exported(Node n) => (n.Type != 26 || o.Flames) && !(o.VisibleOnly && s.Hidden.Contains(n.I));

        double[] Place(Node n, Pose p)
        {
            var m = Scene.Matrix(n, p);
            if (s.PivotInherited && s.ById.TryGetValue(n.Parent, out var up) && up.Pivot != null)
                for (int i = 0; i < 3; i++) m[12 + i] += up.Pivot[i];
            return Turn(m);
        }

        FbxNode Model(long id, string name, string kind, double[] m, double[] angles)
        {
            var a = angles ?? Angles(m, null);
            var n = objects.Add("Model", id, Named(name, "Model"), kind);
            n.Add("Version", 232);
            n.P("InheritType", "enum", "", "", 1).P("DefaultAttributeIndex", "int", "Integer", "", 0);
            n.P("Lcl Translation", "Lcl Translation", "", "A", m[12], m[13], m[14]);
            n.P("Lcl Rotation", "Lcl Rotation", "", "A", a[0], a[1], a[2]);
            n.P("Lcl Scaling", "Lcl Scaling", "", "A", 1.0, 1.0, 1.0);
            n.Add("Shading", true);
            n.Add("Culling", "CullingOff");
            return n;
        }

        void NullAttribute(long model, string name)
        {
            long id = NewId();
            var a = objects.Add("NodeAttribute", id, Named(name, "NodeAttribute"), "Null");
            a.P("Size", "double", "Number", "", 1.0);
            a.Add("TypeFlags", "Null");
            Link(id, model);
        }

        // ---- geometry

        Geo Geometry(Mesh m, Node n, string name)
        {
            Node pivotOwner = n.Pivot != null && n.Pivot.Any(v => v != 0) ? n : null;
            if (pivotOwner != null)                                                    // parts repeated with the same offset share one mesh
                pivotOwner = geos.Keys.Where(k => k.Item1 == m && k.Item2 == n.Sheet && k.Item3 != null).Select(k => k.Item3).FirstOrDefault(k => k.Pivot.SequenceEqual(n.Pivot)) ?? n;
            var key = (m, n.Sheet, pivotOwner);
            if (geos.TryGetValue(key, out var g)) return g;
            geos[key] = g = new Geo { Id = NewId() };
            float[] piv = pivotOwner?.Pivot ?? new float[3];

            var points = new List<double>();
            var weld = new Dictionary<(float, float, float), int>();
            var faces = new HashSet<(int, int, int)>();
            var poly = new List<int>();
            var slot = new List<int>();
            var nrm = new List<double>();
            var uv = new List<double>();
            var uvIndex = new List<int>();
            var uvMap = new Dictionary<(float, float), int>();
            var col = new List<double>();
            bool coloured = false;

            int Point(int v, bool fresh)
            {
                var k = (m.Pos[v * 3], m.Pos[v * 3 + 1], m.Pos[v * 3 + 2]);
                if (!fresh && weld.TryGetValue(k, out int i)) return i;
                i = points.Count / 3;
                points.Add(-(k.Item1 + (double)piv[0])); points.Add(-(k.Item2 + (double)piv[1])); points.Add(k.Item3 + (double)piv[2]);
                if (!fresh) weld[k] = i;
                return i;
            }

            foreach (var grp in m.Groups)
            {
                if (grp.Idx.Count == 0) continue;
                var mat = MaterialFor(grp, m, n, out double ox, out double oy, out double sx, out double sy);
                int mi = g.Materials.IndexOf(mat);
                if (mi < 0) { mi = g.Materials.Count; g.Materials.Add(mat); }
                bool blend = grp.Mat.Blend;
                // one colour for the whole group is already in the material
                bool single = mat.Plain && grp.Idx.All(v => Enumerable.Range(0, 3).All(q => Math.Abs(m.Col[v * 4 + q] - m.Col[grp.Idx[0] * 4 + q]) < 1));
                for (int i = 0; i < grp.Idx.Count; i += 3)
                {
                    int[] v = { grp.Idx[i], grp.Idx[i + 1], grp.Idx[i + 2] };
                    int a = Point(v[0], false), b = Point(v[1], false), c = Point(v[2], false);
                    if (a == b || b == c || a == c) continue;                             // strip filler
                    var t = new[] { a, b, c };
                    Array.Sort(t);
                    if (!faces.Add((t[0], t[1], t[2]))) { a = Point(v[0], true); b = Point(v[1], true); c = Point(v[2], true); }   // two-sided surface
                    poly.Add(a); poly.Add(b); poly.Add(~c);
                    slot.Add(mi);
                    double[] flat = null;
                    foreach (int k in v)
                    {
                        double x = -m.Nrm[k * 3], y = -m.Nrm[k * 3 + 1], z = m.Nrm[k * 3 + 2], l = Math.Sqrt(x * x + y * y + z * z);
                        if (l < 1e-6 || double.IsNaN(l))
                        {
                            flat = flat ?? FaceNormal(points, a, b, c);
                            nrm.AddRange(flat);
                        }
                        else { nrm.Add(x / l); nrm.Add(y / l); nrm.Add(z / l); }
                        var tc = ((float)(ox + m.St[k * 2] * sx), (float)(1 - (oy + m.St[k * 2 + 1] * sy)));
                        if (!uvMap.TryGetValue(tc, out int u)) { uvMap[tc] = u = uv.Count / 2; uv.Add(tc.Item1); uv.Add(tc.Item2); }
                        uvIndex.Add(u);
                        for (int q = 0; q < 4; q++)
                        {
                            double f = q == 3 && !blend || q < 3 && single ? 1 : Math.Max(0, Math.Min(1, m.Col[k * 4 + q] / 128.0));
                            if (f < 0.995) coloured = true;
                            col.Add(f);
                        }
                    }
                }
            }

            var e = objects.Add("Geometry", g.Id, Named(name, "Geometry"), "Mesh");
            e.Add("Properties70");
            e.Add("GeometryVersion", 124);
            e.Add("Vertices", points.ToArray());
            e.Add("PolygonVertexIndex", poly.ToArray());
            var ln = Layer(e, "LayerElementNormal", 0, "", "ByPolygonVertex", "Direct");
            ln.Add("Normals", nrm.ToArray());
            var lu = Layer(e, "LayerElementUV", 0, "UVMap", "ByPolygonVertex", "IndexToDirect");
            lu.Add("UV", uv.ToArray());
            lu.Add("UVIndex", uvIndex.ToArray());
            if (coloured)
            {
                var lc = Layer(e, "LayerElementColor", 0, "Color", "ByPolygonVertex", "IndexToDirect");
                lc.Add("Colors", col.ToArray());
                lc.Add("ColorIndex", Enumerable.Range(0, col.Count / 4).ToArray());
            }
            var lm = Layer(e, "LayerElementMaterial", 0, "", g.Materials.Count == 1 ? "AllSame" : "ByPolygon", "IndexToDirect");
            lm.Add("Materials", g.Materials.Count == 1 ? new[] { 0 } : slot.ToArray());
            var layer = e.Add("Layer", 0);
            layer.Add("Version", 100);
            foreach (var type in new[] { "LayerElementNormal", "LayerElementUV", coloured ? "LayerElementColor" : null, "LayerElementMaterial" })
            {
                if (type == null) continue;
                var le = layer.Add("LayerElement");
                le.Add("Type", type);
                le.Add("TypedIndex", 0);
            }
            return g;
        }

        static FbxNode Layer(FbxNode geo, string type, int index, string name, string mapping, string reference)
        {
            var l = geo.Add(type, index);
            l.Add("Version", 101);
            l.Add("Name", name);
            l.Add("MappingInformationType", mapping);
            l.Add("ReferenceInformationType", reference);
            return l;
        }

        static double[] FaceNormal(List<double> p, int a, int b, int c)
        {
            double ux = p[b * 3] - p[a * 3], uy = p[b * 3 + 1] - p[a * 3 + 1], uz = p[b * 3 + 2] - p[a * 3 + 2];
            double vx = p[c * 3] - p[a * 3], vy = p[c * 3 + 1] - p[a * 3 + 1], vz = p[c * 3 + 2] - p[a * 3 + 2];
            double x = uy * vz - uz * vy, y = uz * vx - ux * vz, z = ux * vy - uy * vx, l = Math.Sqrt(x * x + y * y + z * z);
            return l > 0 ? new[] { x / l, y / l, z / l } : new[] { 0.0, 1.0, 0.0 };
        }

        void Collision(Hull h, Node n, long parent, string name)
        {
            float[] piv = n.Pivot ?? new float[3];
            var pts = new double[h.Pos.Length];
            for (int i = 0; i < pts.Length; i += 3) { pts[i] = -(h.Pos[i] + piv[0]); pts[i + 1] = -(h.Pos[i + 1] + piv[1]); pts[i + 2] = h.Pos[i + 2] + piv[2]; }
            var poly = (int[])h.Idx.Clone();
            for (int i = 2; i < poly.Length; i += 3) poly[i] = ~poly[i];
            long geo = NewId(), model = NewId();
            string nm = Unique(objectNames, "COL_" + name);
            var e = objects.Add("Geometry", geo, Named(nm, "Geometry"), "Mesh");
            e.Add("Properties70");
            e.Add("GeometryVersion", 124);
            e.Add("Vertices", pts);
            e.Add("PolygonVertexIndex", poly);
            Model(model, nm, "Mesh", Mat.Identity(), null);
            Link(geo, model);
            Link(model, parent);
        }

        // ---- materials and textures

        /// <summary>
        /// Material for one group. When the texture coordinates stay inside the sampled rectangle they are mapped to the
        /// whole sheet, otherwise (tiling) the rectangle becomes a texture of its own.
        /// </summary>
        Mat3d MaterialFor(Group grp, Mesh m, Node n, out double ox, out double oy, out double sx, out double sy)
        {
            ox = oy = 0; sx = sy = 1;
            var gm = grp.Mat;
            Sheet sheet = s.Pick(gm, n);
            Texture t = null;
            if (sheet != null)
            {
                try { t = sheet.Get(); }
                catch (Exception e) when (e is IOException || e is InvalidDataException || e is ArgumentException) { res.Notes.Add($"{sheet.Label}: {e.Message}"); }
            }
            else if (gm.Textured) { string w = $"no texture file found for palette slot {gm.Slot}"; if (!res.Notes.Contains(w)) res.Notes.Add(w); }
            bool crop = false;
            int rx = 0, ry = 0;
            if (t != null)
            {
                (rx, ry) = gm.In(t);
                if (rx != 0 || ry != 0 || gm.W != t.W || gm.H != t.H)
                {
                    float u0 = float.MaxValue, u1 = float.MinValue, v0 = float.MaxValue, v1 = float.MinValue;
                    foreach (int i in grp.Idx)
                    {
                        u0 = Math.Min(u0, m.St[i * 2]); u1 = Math.Max(u1, m.St[i * 2]);
                        v0 = Math.Min(v0, m.St[i * 2 + 1]); v1 = Math.Max(v1, m.St[i * 2 + 1]);
                    }
                    const float eps = 0.004f;
                    crop = rx + gm.W > t.W || ry + gm.H > t.H || u0 < -eps || v0 < -eps || u1 > 1 + eps || v1 > 1 + eps;
                    if (!crop) { ox = rx / (double)t.W; oy = ry / (double)t.H; sx = gm.W / (double)t.W; sy = gm.H / (double)t.H; }
                }
            }
            bool alpha = gm.Blend;
            // groups that differ only in GS state look the same in FBX: share the material
            var key = mats.Keys.FirstOrDefault(k => k.Item2 == (t == null ? null : sheet) && k.Item3 == crop && k.Item1.Blend == gm.Blend &&
                k.Item1.AlphaMode == gm.AlphaMode && k.Item1.Fix == gm.Fix && t != null && (!crop || k.Item1.X == gm.X && k.Item1.Y == gm.Y && k.Item1.W == gm.W && k.Item1.H == gm.H));
            if (key.Item1 != null) return mats[key];
            double opacity = gm.Blend && gm.AlphaMode == 0x64 ? Math.Min(1, gm.Fix / 128.0) : 1;
            double[] c = { 1, 1, 1 };
            string colour = null;
            if (t == null)                                                             // plain colour: average of the vertex colours
            {
                c = new double[3];
                foreach (int i in grp.Idx) for (int k = 0; k < 3; k++) c[k] += Math.Min(1, m.Col[i * 4 + k] / 128.0) / grp.Idx.Count;
                colour = "Color_" + string.Concat(c.Select(v => ((int)Math.Round(v * 255)).ToString("X2")));
                if (gm.Blend) colour += "_blend" + (opacity < 1 ? ((int)Math.Round(opacity * 100)).ToString() : "");
                if (plain.TryGetValue(colour, out var same)) return same;
            }

            string baseName = t == null ? colour : Images.SafeName(Path.GetFileNameWithoutExtension(sheet.Label.EndsWith("]") ? sheet.Label + ".x" : sheet.Label));
            var r = new Mat3d { Id = NewId(), Name = baseName + (crop ? $"_{rx}_{ry}" : "") + (alpha && t != null ? "_blend" : ""), Plain = t == null };
            if (t == null) plain[colour] = r; else mats[(gm, sheet, crop)] = r;

            var x = objects.Add("Material", r.Id, Named(r.Name, "Material"), "");
            x.Add("Version", 102);
            x.Add("ShadingModel", "phong");
            x.Add("MultiLayer", 0);
            x.P("DiffuseColor", "Color", "", "A", c[0], c[1], c[2]).P("DiffuseFactor", "Number", "", "A", 1.0);
            x.P("AmbientColor", "Color", "", "A", c[0], c[1], c[2]).P("AmbientFactor", "Number", "", "A", 0.0);
            x.P("SpecularColor", "Color", "", "A", 0.2, 0.2, 0.2).P("SpecularFactor", "Number", "", "A", 0.25);
            x.P("ShininessExponent", "Number", "", "A", 20.0).P("ReflectionFactor", "Number", "", "A", 0.0);
            x.P("TransparentColor", "Color", "", "A", 1.0, 1.0, 1.0).P("TransparencyFactor", "Number", "", "A", 1 - opacity);
            x.P("Opacity", "double", "Number", "", opacity);

            if (t != null)
            {
                bool useAlpha = alpha && gm.AlphaMode != 0x64;
                long tex = crop ? TextureFor(sheet, t, rx, ry, gm.W, gm.H, useAlpha, r.Name) : TextureFor(sheet, t, 0, 0, t.W, t.H, useAlpha, baseName);
                Link(tex, r.Id, "DiffuseColor");
                if (useAlpha) Link(tex, r.Id, "TransparentColor");
            }
            return r;
        }

        long TextureFor(Sheet sheet, Texture t, int x, int y, int w, int h, bool alpha, string name)
        {
            var data = t.Crop(x, y, w, h);
            alpha = alpha && Images.HasAlpha(data);
            if (texes.TryGetValue((sheet, x, y, w, h, alpha), out long id)) return id;
            if (alpha && !name.EndsWith("_blend")) name += "_alpha";
            name = Unique(imageNames, name);
            Directory.CreateDirectory(Path.Combine(dir, imageDir));
            string rel = imageDir + "\\" + name + ".png", full = Path.Combine(dir, rel);
            var png = Images.Png(data, w, h, alpha);
            File.WriteAllBytes(full, png);
            res.Images.Add(full);

            long video = NewId();
            id = texes[(sheet, x, y, w, h, alpha)] = NewId();
            var v = objects.Add("Video", video, Named(name, "Video"), "Clip");
            v.Add("Type", "Clip");
            v.P("Path", "KString", "XRefUrl", "", full);
            v.Add("UseMipMap", 0);
            v.Add("Filename", full);
            v.Add("RelativeFilename", rel);
            if (o.Embed) v.Add("Content", png);
            var e = objects.Add("Texture", id, Named(name, "Texture"), "");
            e.Add("Type", "TextureVideoClip");
            e.Add("Version", 202);
            e.Add("TextureName", Named(name, "Texture"));
            e.P("UVSet", "KString", "", "", "UVMap").P("UseMaterial", "bool", "", "", 1);
            e.P("WrapModeU", "enum", "", "", 0).P("WrapModeV", "enum", "", "", 0);
            e.Add("Media", Named(name, "Video"));
            e.Add("FileName", full);
            e.Add("RelativeFilename", rel);
            e.Add("ModelUVTranslation", 0.0, 0.0);
            e.Add("ModelUVScaling", 1.0, 1.0);
            e.Add("Texture_Alpha_Source", alpha ? "Alpha_Black" : "None");
            e.Add("Cropping", 0, 0, 0, 0);
            Link(video, id);
            return id;
        }

        // ---- animation

        void Clips(List<Node> order, Dictionary<int, long> ids)
        {
            if (s.Tox != null)
                for (int i = 0; i < s.Tox.Clips.Count; i++)
                {
                    var c = s.Tox.Clips[i];
                    Stack($"Motion {i + 1}", c.Frames, order.Where(n => c.Tracks.ContainsKey(n.I)), ids, (n, f) => s.Local(n, null, c, f));
                }
            foreach (var (name, both) in s.Sliders())
            {
                var v = new Dictionary<string, double>();
                Stack(name, both ? 121 : 31, order.Where(n => n.Channels.Any(c => c.group == name)), ids, (n, f) =>
                {
                    double t = f / 30.0;                                                 // rest, +1, rest, -1, rest or rest, open
                    v[name] = !both ? t : t <= 1 ? t : t <= 3 ? 2 - t : t - 4;
                    return s.Local(n, v, null, 0);
                });
            }
        }

        void Stack(string name, int frames, IEnumerable<Node> nodes, Dictionary<int, long> ids, Func<Node, int, Pose> pose)
        {
            var list = nodes.ToList();
            if (frames < 2 || list.Count == 0) return;
            long stop = (long)(frames - 1) * Second / Fps, stack = NewId(), layer = NewId();
            var st = objects.Add("AnimationStack", stack, Named(name, "AnimStack"), "");
            st.P("LocalStart", "KTime", "Time", "", 0L).P("LocalStop", "KTime", "Time", "", stop);
            st.P("ReferenceStart", "KTime", "Time", "", 0L).P("ReferenceStop", "KTime", "Time", "", stop);
            objects.Add("AnimationLayer", layer, Named("BaseLayer", "AnimLayer"), "");
            Link(layer, stack);
            var times = new long[frames];
            for (int i = 0; i < frames; i++) times[i] = (long)i * Second / Fps;
            foreach (var n in list)
            {
                var tr = new double[3][];
                var ro = new double[3][];
                for (int k = 0; k < 3; k++) { tr[k] = new double[frames]; ro[k] = new double[frames]; }
                double[] prev = null;
                for (int f = 0; f < frames; f++)
                {
                    var m = Place(n, pose(n, f));
                    prev = Angles(m, prev);
                    for (int k = 0; k < 3; k++) { tr[k][f] = m[12 + k]; ro[k][f] = prev[k]; }
                }
                if (tr.Any(c => c.Max() - c.Min() > 1e-6)) Curves(layer, ids[n.I], "T", "Lcl Translation", tr, times);
                Curves(layer, ids[n.I], "R", "Lcl Rotation", ro, times);
            }
            res.Clips++;
        }

        void Curves(long layer, long model, string shortName, string prop, double[][] v, long[] times)
        {
            long node = NewId();
            var e = objects.Add("AnimationCurveNode", node, Named(shortName, "AnimCurveNode"), "");
            string[] axis = { "d|X", "d|Y", "d|Z" };
            for (int k = 0; k < 3; k++) e.P(axis[k], "Number", "", "A", v[k][0]);
            Link(node, layer);
            Link(node, model, prop);
            for (int k = 0; k < 3; k++)
            {
                bool flat = v[k].Max() - v[k].Min() < 1e-9;
                var t = flat ? new[] { times[0], times[times.Length - 1] } : times;
                var y = flat ? new[] { (float)v[k][0], (float)v[k][0] } : v[k].Select(x => (float)x).ToArray();
                long id = NewId();
                var c = objects.Add("AnimationCurve", id, Named("", "AnimCurve"), "");
                c.Add("Default", v[k][0]);
                c.Add("KeyVer", 4008);
                c.Add("KeyTime", t);
                c.Add("KeyValueFloat", y);
                c.Add("KeyAttrFlags", new[] { 24836 });                                  // linear
                c.Add("KeyAttrDataFloat", new[] { 0f, 0f, 9.419963346924634e-30f, 0f });
                c.Add("KeyAttrRefCount", new[] { t.Length });
                Link(id, node, axis[k]);
            }
        }

        // ---- the rest of the file

        List<FbxNode> Header()
        {
            var h = new FbxNode("FBXHeaderExtension");
            h.Add("FBXHeaderVersion", 1003);
            h.Add("FBXVersion", 7400);
            h.Add("EncryptionType", 0);
            var ts = h.Add("CreationTimeStamp");
            var now = DateTime.Now;
            ts.Add("Version", 1000);
            ts.Add("Year", now.Year); ts.Add("Month", now.Month); ts.Add("Day", now.Day);
            ts.Add("Hour", now.Hour); ts.Add("Minute", now.Minute); ts.Add("Second", now.Second); ts.Add("Millisecond", 0);
            h.Add("Creator", Program.Title);
            var info = h.Add("SceneInfo", Named("GlobalInfo", "SceneInfo"), "UserData");
            info.Add("Type", "UserData");
            info.Add("Version", 100);
            var meta = info.Add("MetaData");
            meta.Add("Version", 100);
            meta.Add("Title", s.FileName); meta.Add("Subject", ""); meta.Add("Author", ""); meta.Add("Keywords", ""); meta.Add("Revision", ""); meta.Add("Comment", "");

            var g = new FbxNode("GlobalSettings");
            g.Add("Version", 1000);
            g.P("UpAxis", "int", "Integer", "", 1).P("UpAxisSign", "int", "Integer", "", 1);
            g.P("FrontAxis", "int", "Integer", "", 2).P("FrontAxisSign", "int", "Integer", "", 1);
            g.P("CoordAxis", "int", "Integer", "", 0).P("CoordAxisSign", "int", "Integer", "", 1);
            g.P("OriginalUpAxis", "int", "Integer", "", -1).P("OriginalUpAxisSign", "int", "Integer", "", 1);
            g.P("UnitScaleFactor", "double", "Number", "", 100.0).P("OriginalUnitScaleFactor", "double", "Number", "", 100.0);   // 1 unit = 1 metre
            g.P("AmbientColor", "ColorRGB", "Color", "", 0.0, 0.0, 0.0).P("DefaultCamera", "KString", "", "", "Producer Perspective");
            g.P("TimeMode", "enum", "", "", 6).P("TimeSpanStart", "KTime", "Time", "", 0L).P("TimeSpanStop", "KTime", "Time", "", Second);
            g.P("CustomFrameRate", "double", "Number", "", -1.0);

            var docs = new FbxNode("Documents");
            docs.Add("Count", 1);
            var d = docs.Add("Document", 999999L, "Scene", "Scene");
            d.P("SourceObject", "object", "", "").P("ActiveAnimStackName", "KString", "", "", "");
            d.Add("RootNode", 0L);

            var defs = new FbxNode("Definitions");
            var types = objects.Kids.GroupBy(k => k.Name).ToList();
            defs.Add("Version", 100);
            defs.Add("Count", objects.Kids.Count + 1);
            defs.Add("ObjectType", "GlobalSettings").Add("Count", 1);
            foreach (var t in types) defs.Add("ObjectType", t.Key).Add("Count", t.Count());

            return new List<FbxNode> {
                h, new FbxNode("FileId", FbxNode.FileId), new FbxNode("CreationTime", FbxNode.Time), new FbxNode("Creator", Program.Title),
                g, docs, new FbxNode("References"), defs, objects, links };
        }
    }
}
