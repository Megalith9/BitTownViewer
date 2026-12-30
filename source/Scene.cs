// A model or terrain file with everything it needs: meshes, node tree, textures, pose and motion state.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace BitTown
{
    /// <summary>4x4 matrices, column major, column vectors.</summary>
    static class Mat
    {
        public static double[] Identity() => new double[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };
        public static double[] Mul(double[] a, double[] b)
        {
            var o = new double[16];
            for (int c = 0; c < 4; c++)
                for (int r = 0; r < 4; r++)
                    o[c * 4 + r] = a[r] * b[c * 4] + a[4 + r] * b[c * 4 + 1] + a[8 + r] * b[c * 4 + 2] + a[12 + r] * b[c * 4 + 3];
            return o;
        }
        /// <summary>Ry * Rx * Rz: LightWave heading, pitch, bank.</summary>
        public static double[] Euler(float[] e)
        {
            double sx = Math.Sin(e[0]), cx = Math.Cos(e[0]), sy = Math.Sin(e[1]), cy = Math.Cos(e[1]), sz = Math.Sin(e[2]), cz = Math.Cos(e[2]);
            return new[] { cy * cz + sy * sx * sz, cx * sz, -sy * cz + cy * sx * sz, 0, -cy * sz + sy * sx * cz, cx * cz, sy * sz + cy * sx * cz, 0, sy * cx, -sx, cy * cx, 0, 0, 0, 0, 1 };
        }
        public static double[] Move(double[] m, double x, double y, double z)
        {
            var o = (double[])m.Clone();
            for (int r = 0; r < 3; r++) o[12 + r] = m[r] * x + m[4 + r] * y + m[8 + r] * z + m[12 + r];
            return o;
        }
        public static double[] Apply(double[] m, double x, double y, double z) =>
            new[] { m[0] * x + m[4] * y + m[8] * z + m[12], m[1] * x + m[5] * y + m[9] * z + m[13], m[2] * x + m[6] * y + m[10] * z + m[14] };
    }

    /// <summary>One image that can fill a palette slot. Loaded on first use.</summary>
    class Sheet
    {
        public string Label, Path;
        public int Number;
        Func<Texture> load;
        Texture tex;
        public Sheet(string label, string path, int number, Func<Texture> load) { Label = label; Path = path; Number = number; this.load = load; }
        public Texture Get()
        {
            if (tex == null) { tex = load(); load = null; }
            return tex;
        }
        public override string ToString() => Label;
    }

    class MeshSet
    {
        public string Name;
        public int Version;
        public Mesh[] Meshes;
    }

    class Scene
    {
        public readonly string FilePath;
        public string FileName => Path.GetFileName(FilePath);
        public string Stem => Path.GetFileNameWithoutExtension(FilePath);
        public readonly List<Chunk> Chunks = new List<Chunk>();
        public readonly List<MeshSet> Sets = new List<MeshSet>();
        public readonly List<(string name, Hull[] items)> Hulls = new List<(string, Hull[])>();
        public readonly List<Material> Materials = new List<Material>();
        public readonly List<string> Warnings = new List<string>();
        public Tox Tox;
        public List<Node> Nodes = new List<Node>();
        public Dictionary<int, Node> ById = new Dictionary<int, Node>();
        public Dictionary<int, List<Node>> Kids = new Dictionary<int, List<Node>>();
        public bool IsTerrain;

        // view and pose state
        public int Set, ClipIndex = -1;
        public double Frame;
        public bool Destroyed;
        public readonly Dictionary<string, double> Pose = new Dictionary<string, double>();
        public readonly HashSet<int> Hidden = new HashSet<int>();
        readonly Dictionary<int, List<Sheet>> sheets = new Dictionary<int, List<Sheet>>();
        readonly Dictionary<(int slot, int number), Sheet> chosen = new Dictionary<(int, int), Sheet>();
        readonly Dictionary<MatKey, Material> materials = new Dictionary<MatKey, Material>();
        const int GroundSlot = -1000;

        public Clip Clip => Tox != null && ClipIndex >= 0 && ClipIndex < Tox.Clips.Count ? Tox.Clips[ClipIndex] : null;

        public static Scene Open(string path) => Finder.Sniff(path) == Finder.FileKind.Terrain ? OpenTerrain(path) : new Scene(path, Chunk.Load(path));

        Scene(string path) { FilePath = Path.GetFullPath(path); }

        Scene(string path, List<Chunk> chunks) : this(path)
        {
            Chunks = chunks;
            for (int i = 0; i < chunks.Count; i++)
            {
                var c = chunks[i];
                try
                {
                    if (c.Kind == Kind.Rsx) AddMeshes(c);
                    else if (c.Kind == Kind.Jud) Hulls.Add((c.Name, Mesh.Offsets(c.Data).offs.Select(o => Hull.Parse(c.Data, o)).ToArray()));
                    else if (c.Kind == Kind.Tox && Tox == null) Tox = Tox.Parse(c.Data);
                    else if (c.IsImage)
                    {
                        var t = Texture.Parse(c);
                        AddSheet(t.Slot, new Sheet(c.Name, FilePath, 1, () => t));
                    }
                }
                catch (Exception e) when (e is InvalidDataException || e is ArgumentException || e is IndexOutOfRangeException || e is KeyNotFoundException)
                {
                    Warnings.Add($"{c.Name}: {e.Message}");
                }
            }
            FindSheets();
            if (Tox != null) Nodes = Tox.Nodes;
            else
            {
                for (int i = 1; i < Sets.Count; i++) if (Weight(Sets[i]) > Weight(Sets[Set])) Set = i;       // effect libraries: start with the fullest set
                LayOut();
            }
            Index();
            if (Tox != null && Tox.Clips.Count > 0) ClipIndex = 0;
            Update();
        }
        static int Weight(MeshSet s) => s.Meshes.Sum(m => m == null ? 0 : m.Triangles);

        void AddMeshes(Chunk c)
        {
            var (version, offs) = Mesh.Offsets(c.Data);
            var set = new MeshSet { Name = c.Name, Version = version, Meshes = new Mesh[offs.Length] };
            for (int i = 0; i < offs.Length; i++)
            {
                if (offs[i] == uint.MaxValue || offs[i] + 16 > c.Data.Length) continue;
                var m = Mesh.Parse(c.Data, (int)offs[i]);
                foreach (var g in m.Groups)
                {
                    if (!materials.TryGetValue(g.Key, out g.Mat))
                    {
                        materials[g.Key] = g.Mat = new Material(g.Key) { Index = Materials.Count };
                        Materials.Add(g.Mat);
                    }
                }
                if (m.Triangles > 0 && !m.Lo.SequenceEqual(m.Hi)) set.Meshes[i] = m;      // LINE04.dat holds only zeros
            }
            Sets.Add(set);
        }

        void AddSheet(int slot, Sheet s)
        {
            if (!sheets.TryGetValue(slot, out var l)) sheets[slot] = l = new List<Sheet>();
            l.Add(s);
        }

        void FindSheets()
        {
            var need = new HashSet<int>(Materials.Where(m => m.Textured).Select(m => m.Slot));
            var missing = new HashSet<int>(need.Where(s => !sheets.ContainsKey(s)));
            var have = new HashSet<int>(need.Where(s => sheets.ContainsKey(s)));
            string stem = Stem.ToLowerInvariant();
            var ext = new List<(string path, int slot)>();
            if (missing.Count > 0) ext.AddRange(Finder.Textures(FilePath, missing));
            if (have.Count > 0)                                                     // AIRCV.dat carries sheet 1 and uses AIRCV2.tim and AIRCV3.tim too
                ext.AddRange(Finder.Textures(FilePath, have).Where(x => Path.GetFileName(x.path).ToLowerInvariant().StartsWith(stem)));
            foreach (var (path, slot) in ext) AddSheet(slot, FileSheet(path));
        }
        static Sheet FileSheet(string path) => new Sheet(Path.GetFileName(path), path, Finder.SheetNumber(path), () => Texture.Parse(Chunk.Load(path)[0]));

        // ---- terrain

        static Scene OpenTerrain(string path)
        {
            var s = new Scene(path) { IsTerrain = true };
            Mesh m;
            var mat = new Material(0UL) { X = 0, Y = 0, Slot = GroundSlot };
            bool canyon = Path.GetExtension(path).ToLowerInvariant() == ".rsx" && !Terrain.IsTiled(path);
            if (canyon)
            {
                m = Terrain.Canyon(path, out int slot);
                foreach (var (p, _) in Finder.Textures(path, new HashSet<int> { slot })) s.AddSheet(GroundSlot, FileSheet(p));
                var t = s.Pick(GroundSlot, 0)?.Get();
                if (t != null) { t.Vx = t.Vy = 0; for (int i = 0; i < m.St.Count; i++) m.St[i] /= i % 2 == 0 ? t.W : t.H; }
            }
            else
            {
                m = Terrain.Grid(path);
                foreach (var f in Terrain.ColourFiles(path)) s.AddSheet(GroundSlot, new Sheet(Path.GetFileName(f), f, 0, () => Terrain.Colours(f)));
            }
            var first = s.Pick(GroundSlot, 0)?.Get();
            mat.W = first?.W ?? 1; mat.H = first?.H ?? 1;
            m.Groups[0].Mat = mat;
            s.Materials.Add(mat);
            s.Sets.Add(new MeshSet { Name = s.FileName, Meshes = new[] { m } });
            s.Nodes.Add(new Node { I = 0, Model = 0, Name = s.Stem + " terrain" });
            s.Index();
            s.Update();
            return s;
        }

        // ---- textures

        public List<Sheet> Candidates(int slot) => sheets.TryGetValue(slot, out var l) ? l : new List<Sheet>();

        public Sheet Pick(int slot, int number)
        {
            if (chosen.TryGetValue((slot, number), out var c)) return c;
            var l = Candidates(slot);
            // WTANKV2.tim is not "sheet 2": numbers only count among the model's own sheets when it has any
            string stem = Finder.SheetStem(FilePath);
            var own = l.Where(x => x.Path == FilePath || Path.GetFileName(x.Path).StartsWith(stem, StringComparison.OrdinalIgnoreCase)).ToList();
            if (own.Count > 0) l = own;
            return (number != 0 ? l.Find(x => x.Number == number) : null) ?? l.FirstOrDefault();
        }
        public Sheet Pick(Material m, Node n) => m.Textured ? Pick(m.Slot, n.Sheet) : null;
        public void Choose(int slot, int number, Sheet s) => chosen[(slot, number)] = s;

        /// <summary>Use an image file picked by the user for a palette slot.</summary>
        public Sheet AddFile(int slot, string path)
        {
            var c = Chunk.Load(path).FirstOrDefault(x => x.IsImage);
            if (c == null) throw new InvalidDataException("The file holds no TIM image.");
            var t = Texture.Parse(c);
            var s = new Sheet(Path.GetFileName(path), path, 0, () => t);
            AddSheet(slot, s);
            return s;
        }

        /// <summary>(slot, sheet number) pairs that the drawn parts use, most used first.</summary>
        public List<(int slot, int number)> UsedSlots()
        {
            var u = new Dictionary<(int, int), int>();
            foreach (var n in Nodes)
            {
                var m = MeshOf(n);
                if (m == null) continue;
                foreach (var g in m.Groups.Where(g => g.Mat.Textured)) { u.TryGetValue((g.Mat.Slot, n.Sheet), out int k); u[(g.Mat.Slot, n.Sheet)] = k + g.Idx.Count; }
            }
            return u.OrderByDescending(x => x.Value).Select(x => x.Key).ToList();
        }

        // ---- node tree

        /// <summary>Files without a node tree hold loose objects; put them in a row.</summary>
        public void LayOut()
        {
            Nodes = new List<Node>();
            if (Sets.Count == 0) return;
            float x = 0;
            var ms = Sets[Set].Meshes;
            for (int i = 0; i < ms.Length; i++)
            {
                if (ms[i] == null) continue;
                Nodes.Add(new Node { I = i, Model = i, Name = $"Object {i:000}", Pos = new[] { x - ms[i].Lo[0], 0, 0 } });
                x += (ms[i].Hi[0] - ms[i].Lo[0]) * 1.15f + 1e-3f;
            }
        }

        public void Index()
        {
            ById = Nodes.ToDictionary(n => n.I);
            Kids = Nodes.GroupBy(n => ById.ContainsKey(n.Parent) ? n.Parent : -1).ToDictionary(g => g.Key, g => g.ToList());
        }

        public List<Node> ChildrenOf(int i) => Kids.TryGetValue(i, out var l) ? l : new List<Node>();

        public Mesh MeshOf(Node n) => MeshOf(n, Destroyed);
        public Mesh MeshOf(Node n, bool destroyed)
        {
            int k = destroyed && n.Alt >= 0 ? n.Alt : n.Model;                       // Node.Hidden (16383) is past the end: the part is gone
            var ms = Set < Sets.Count ? Sets[Set].Meshes : null;
            return ms != null && k >= 0 && k < ms.Length ? ms[k] : null;
        }
        public Hull HullOf(Node n) => n.Model >= 0 && Hulls.Count > 0 && n.Model < Hulls[0].items.Length ? Hulls[0].items[n.Model] : null;

        /// <summary>In Space War Attack the children inherit the pivot offset.</summary>
        public bool PivotInherited => Tox != null && Tox.Version == 4;

        /// <summary>Position and rotation of a node for a set of slider values, a motion and a frame.</summary>
        public Pose Local(Node n, IDictionary<string, double> pose, Clip clip, double frame)
        {
            if (clip != null && clip.Tracks.TryGetValue(n.I, out var t) && t.Frames.Length > 0)
            {
                double f = Math.Max(0, Math.Min(frame, t.Frames.Length - 1));
                int a = (int)f, b = Math.Min(a + 1, t.Frames.Length - 1);
                double w = f - a;
                Pose x = t.Frames[a], y = t.Frames[b];
                if (w == 0) return x;
                var p = new float[3];
                var r = new float[3];
                for (int i = 0; i < 3; i++)
                {
                    p[i] = (float)(x.P[i] + (y.P[i] - x.P[i]) * w);
                    r[i] = Math.Abs(y.R[i] - x.R[i]) > 3 ? x.R[i] : (float)(x.R[i] + (y.R[i] - x.R[i]) * w);   // no blending across +-180 degrees
                }
                return new Pose(p, r);
            }
            double v = 0;
            foreach (var (g, weight, _) in n.Channels) if (pose != null && pose.TryGetValue(g, out var s)) v += s * weight;
            return n.At(v);
        }

        public static double[] Matrix(Node n, Pose p)
        {
            var m = Mat.Euler(p.R);
            if (n.Ext != null) m = Mat.Mul(Mat.Euler(n.Ext), m);                      // the hinge axis is tilted by Ext
            m[12] = p.P[0]; m[13] = p.P[1]; m[14] = p.P[2];
            return m;
        }

        public void Update()
        {
            void Visit(Node n, double[] parent)
            {
                n.World = Mat.Mul(parent, Matrix(n, Local(n, Pose, Clip, Frame)));
                n.Draw = n.Pivot != null ? Mat.Move(n.World, n.Pivot[0], n.Pivot[1], n.Pivot[2]) : n.World;
                foreach (var k in ChildrenOf(n.I)) Visit(k, PivotInherited ? n.Draw : n.World);
            }
            foreach (var n in ChildrenOf(-1)) Visit(n, Mat.Identity());
        }

        /// <summary>Slider groups: name and whether the range is -1..1 instead of 0..1.</summary>
        public List<(string name, bool both)> Sliders()
        {
            string[] order = { "Pitch", "Roll", "Yaw", "Flaps", "Slats", "Airbrake", "Wing sweep", "Nozzles", "Landing gear", "Gear doors", "Missile bays", "Canopy", "VTOL nozzles", "Turrets" };
            return Nodes.SelectMany(n => n.Channels).GroupBy(c => c.group).Select(g => (g.Key, g.Any(c => c.both)))
                .OrderBy(g => { int k = Array.IndexOf(order, g.Key); return k < 0 ? 99 : k; }).ThenBy(g => g.Key).ToList();
        }

        public int DrawnTriangles => Nodes.Sum(n => MeshOf(n)?.Triangles ?? 0);

        public string Describe()
        {
            var s = new StringBuilder();
            s.AppendLine(FilePath).AppendLine();
            foreach (var w in Warnings) s.AppendLine("Problem: " + w);
            if (IsTerrain) s.AppendLine($"Terrain of {Terrain.Tiles} x {Terrain.Tiles} tiles, {Terrain.TileSize} units each");
            foreach (var x in Sets) s.AppendLine($"{x.Name}: {x.Meshes.Count(m => m != null)} mesh{(x.Meshes.Count(m => m != null) == 1 ? "" : "es")}, {Weight(x):N0} triangles");
            if (Tox != null) s.AppendLine($"Nodes: {Nodes.Count}   Motions: {Tox.Clips.Count}   Lights: {Tox.Lights.Count}   Effect points: {Tox.Effects.Count}");
            var types = Nodes.Where(n => n.Type != 0).GroupBy(n => n.TypeName).OrderByDescending(g => g.Count()).ToList();
            if (types.Count > 0)
            {
                s.AppendLine().AppendLine("Part types");
                foreach (var g in types) s.AppendLine($"  {g.Count(),4}  {g.Key}");
            }
            if (Chunks.Count > 0)
            {
                s.AppendLine().AppendLine("File contents");
                foreach (var c in Chunks) s.AppendLine($"  {KindName(c.Kind),-10} {c.Data.Length,9:N0} bytes  {c.Name}");
            }
            foreach (var c in Chunks.Where(c => c.Kind == Kind.Inf))
                s.AppendLine().AppendLine(c.Name).AppendLine($"  box {string.Join(" ", Bin.Floats(c.Data, 0x10, 3))}  to  {string.Join(" ", Bin.Floats(c.Data, 0x20, 3))}");
            return s.ToString();
        }
        static string KindName(Kind k) => k == Kind.Rsx ? "Meshes" : k == Kind.Jud ? "Collision" : k == Kind.Tox ? "Nodes" : k == Kind.Tim || k == Kind.TimPP ? "Texture" : k == Kind.Inf ? "Settings" : k.ToString();
    }
}
