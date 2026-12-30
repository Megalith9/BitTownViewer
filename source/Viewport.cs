// 3D view on plain OpenGL (opengl32.dll), no libraries.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace BitTown
{
    static class GL
    {
        const string L = "opengl32.dll";
        [DllImport(L)] public static extern IntPtr wglCreateContext(IntPtr dc);
        [DllImport(L)] public static extern bool wglMakeCurrent(IntPtr dc, IntPtr rc);
        [DllImport(L)] public static extern bool wglDeleteContext(IntPtr rc);
        [DllImport(L, CharSet = CharSet.Ansi)] static extern IntPtr wglGetProcAddress(string n);
        [DllImport("gdi32.dll")] public static extern int ChoosePixelFormat(IntPtr dc, ref PFD p);
        [DllImport("gdi32.dll")] public static extern bool SetPixelFormat(IntPtr dc, int f, ref PFD p);
        [DllImport("gdi32.dll")] public static extern bool SwapBuffers(IntPtr dc);
        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr h, IntPtr dc);

        [StructLayout(LayoutKind.Sequential)]
        public struct PFD
        {
            public ushort Size, Version; public uint Flags; public byte Type, ColorBits, R, Rs, G, Gs, B, Bs, A, As, Accum, Ar, Ag, Ab, Aa, Depth, Stencil, Aux, Layer, Reserved; public uint LayerMask, VisibleMask, DamageMask;
        }

        [DllImport(L)] public static extern void glViewport(int x, int y, int w, int h);
        [DllImport(L)] public static extern void glClearColor(float r, float g, float b, float a);
        [DllImport(L)] public static extern void glClear(uint m);
        [DllImport(L)] public static extern void glEnable(uint c);
        [DllImport(L)] public static extern void glDisable(uint c);
        [DllImport(L)] public static extern void glDepthMask(bool f);
        [DllImport(L)] public static extern void glBlendFunc(uint s, uint d);
        [DllImport(L)] public static extern void glFrontFace(uint m);
        [DllImport(L)] public static extern void glPolygonMode(uint f, uint m);
        [DllImport(L)] public static extern void glPolygonOffset(float a, float b);
        [DllImport(L)] public static extern void glPointSize(float s);
        [DllImport(L)] public static extern void glDrawElements(uint m, int n, uint t, IntPtr p);
        [DllImport(L)] public static extern void glGenTextures(int n, out uint t);
        [DllImport(L)] public static extern void glDeleteTextures(int n, ref uint t);
        [DllImport(L)] public static extern void glBindTexture(uint t, uint i);
        [DllImport(L)] public static extern void glTexParameteri(uint t, uint p, int v);
        [DllImport(L)] public static extern void glTexImage2D(uint t, int l, int i, int w, int h, int b, uint f, uint ty, byte[] d);
        [DllImport(L)] public static extern void glReadPixels(int x, int y, int w, int h, uint f, uint t, byte[] d);
        [DllImport(L)] public static extern void glPixelStorei(uint p, int v);
        [DllImport(L)] public static extern void glMatrixMode(uint m);
        [DllImport(L)] public static extern void glLoadMatrixd(double[] m);
        [DllImport(L)] public static extern void glBegin(uint m);
        [DllImport(L)] public static extern void glEnd();
        [DllImport(L)] public static extern void glColor4f(float r, float g, float b, float a);
        [DllImport(L)] public static extern void glVertex3d(double x, double y, double z);
        [DllImport(L)] public static extern uint glGetError();
        [DllImport(L)] static extern IntPtr glGetString(uint n);
        public static string Version() => Marshal.PtrToStringAnsi(glGetString(0x1F02));

        public delegate uint DUint(uint a);
        public delegate uint DCreate();
        public delegate void DSource(uint s, int n, string[] src, int[] len);
        public delegate void DVoid(uint a);
        public delegate void DVoid2(uint a, uint b);
        public delegate void DGetiv(uint a, uint p, out int v);
        public delegate void DLog(uint a, int max, out int len, StringBuilder log);
        public delegate void DBindAttrib(uint p, uint i, string n);
        public delegate int DUniformLoc(uint p, string n);
        public delegate void DU1i(int l, int v);
        public delegate void DU1f(int l, float v);
        public delegate void DU4f(int l, float a, float b, float c, float d);
        public delegate void DUM4(int l, int n, bool t, float[] m);
        public delegate void DGen(int n, out uint b);
        public delegate void DDel(int n, ref uint b);
        public delegate void DDataF(uint t, IntPtr n, float[] d, uint u);
        public delegate void DDataI(uint t, IntPtr n, int[] d, uint u);
        public delegate void DAttrib(uint i, int n, uint t, bool norm, int stride, IntPtr p);
        public delegate bool DChoose(IntPtr dc, int[] ia, float[] fa, uint max, out int f, out uint n);

        public static DUint CreateShader;
        public static DCreate CreateProgram;
        public static DSource ShaderSource;
        public static DVoid CompileShader, LinkProgram, UseProgram, EnableAttrib, DisableAttrib, GenerateMipmap;
        public static DVoid2 AttachShader, BindBuffer;
        public static DGetiv GetShader, GetProgram;
        public static DLog ShaderLog, ProgramLog;
        public static DBindAttrib BindAttrib;
        public static DUniformLoc Location;
        public static DU1i U1i;
        public static DU1f U1f;
        public static DU4f U4f;
        public static DUM4 UM4;
        public static DGen GenBuffers;
        public static DDel DeleteBuffers;
        public static DDataF DataF;
        public static DDataI DataI;
        public static DAttrib AttribPointer;

        public static T Proc<T>(string n, bool need = true) where T : class
        {
            long p = wglGetProcAddress(n).ToInt64();
            if (p >= -1 && p <= 3)
            {
                if (need) throw new NotSupportedException($"The graphics driver has no {n}. OpenGL 2.0 or newer is needed for the 3D view.");
                return null;
            }
            return Marshal.GetDelegateForFunctionPointer(new IntPtr(p), typeof(T)) as T;
        }

        public static void Load()
        {
            CreateShader = Proc<DUint>("glCreateShader"); CreateProgram = Proc<DCreate>("glCreateProgram"); ShaderSource = Proc<DSource>("glShaderSource");
            CompileShader = Proc<DVoid>("glCompileShader"); LinkProgram = Proc<DVoid>("glLinkProgram"); UseProgram = Proc<DVoid>("glUseProgram");
            AttachShader = Proc<DVoid2>("glAttachShader"); BindBuffer = Proc<DVoid2>("glBindBuffer");
            GetShader = Proc<DGetiv>("glGetShaderiv"); GetProgram = Proc<DGetiv>("glGetProgramiv"); ShaderLog = Proc<DLog>("glGetShaderInfoLog"); ProgramLog = Proc<DLog>("glGetProgramInfoLog");
            BindAttrib = Proc<DBindAttrib>("glBindAttribLocation"); Location = Proc<DUniformLoc>("glGetUniformLocation");
            U1i = Proc<DU1i>("glUniform1i"); U1f = Proc<DU1f>("glUniform1f"); U4f = Proc<DU4f>("glUniform4f"); UM4 = Proc<DUM4>("glUniformMatrix4fv");
            GenBuffers = Proc<DGen>("glGenBuffers"); DeleteBuffers = Proc<DDel>("glDeleteBuffers"); DataF = Proc<DDataF>("glBufferData"); DataI = Proc<DDataI>("glBufferData");
            AttribPointer = Proc<DAttrib>("glVertexAttribPointer"); EnableAttrib = Proc<DVoid>("glEnableVertexAttribArray"); DisableAttrib = Proc<DVoid>("glDisableVertexAttribArray");
            GenerateMipmap = Proc<DVoid>("glGenerateMipmap", false);
        }
    }

    class ViewOptions
    {
        public bool Textures = true, Lighting = true, VertexColours = true, Wireframe, Cull = true, Grid = true, Flames, Nodes, Lights, Collision;
    }

    class Viewport : Control
    {
        const uint TRI = 4, LINES = 1, POINTS = 0, TEX2D = 0xDE1, CULL = 0xB44, DEPTH = 0xB71, BLEND = 0xBE2, OFFSET = 0x8037, OFFSETLINE = 0x2A02, MULTISAMPLE = 0x809D, ARRAY = 0x8892, ELEMENTS = 0x8893, SMOOTH_POINT = 0xB10;
        public readonly ViewOptions Opt = new ViewOptions();
        public event Action<int> Picked;
        public string Error;
        public int Selected = -1;
        Scene scene;
        IntPtr dc, rc;
        uint prog;
        readonly Dictionary<string, int> loc = new Dictionary<string, int>();
        class Gpu { public uint Vbo, Ibo; public (Group g, int start, int count)[] Parts; }
        readonly List<Mesh> uploaded = new List<Mesh>();
        readonly Dictionary<(Sheet, int, int, int, int), uint> textures = new Dictionary<(Sheet, int, int, int, int), uint>();

        // camera, in display space (Y up)
        public double Yaw = 0.7, Pitch = 0.35, Distance = 20, Extent = 10, Floor;
        public double[] Target = { 0, 0, 0 };
        static readonly double[] Flip = { 1, 0, 0, 0, 0, -1, 0, 0, 0, 0, -1, 0, 0, 0, 0, 1 };
        static readonly Color Back = Color.FromArgb(58, 63, 69);

        public Viewport()
        {
            SetStyle(ControlStyles.Opaque | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
        }
        protected override CreateParams CreateParams { get { var c = base.CreateParams; c.ClassStyle |= 0x20; return c; } }   // CS_OWNDC

        static GL.PFD Format() => new GL.PFD { Size = 40, Version = 1, Flags = 0x25, ColorBits = 32, Depth = 24 };            // window, OpenGL, double buffer

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (DesignMode) return;
            try { Init(); }
            catch (Exception x) when (x is NotSupportedException || x is InvalidOperationException) { Error = x.Message; }
        }

        void Init()
        {
            int format = Multisampled();
            dc = GL.GetDC(Handle);
            var p = Format();
            if (format == 0) format = GL.ChoosePixelFormat(dc, ref p);
            if (!GL.SetPixelFormat(dc, format, ref p) || (rc = GL.wglCreateContext(dc)) == IntPtr.Zero) throw new InvalidOperationException("The 3D view could not be started on this graphics card.");
            GL.wglMakeCurrent(dc, rc);
            GL.Load();
            prog = GL.CreateProgram();
            Shader(0x8B31, @"#version 120
attribute vec3 aPos; attribute vec3 aNrm; attribute vec4 aCol; attribute vec2 aSt;
uniform mat4 uVP, uM; varying vec3 vN; varying vec4 vC; varying vec2 vT;
void main(){ vN = mat3(uM[0].xyz, uM[1].xyz, uM[2].xyz) * aNrm; vC = aCol / 128.0; vT = aSt; gl_Position = uVP * uM * vec4(aPos, 1.0); }");
            Shader(0x8B30, @"#version 120
varying vec3 vN; varying vec4 vC; varying vec2 vT;
uniform sampler2D uTex; uniform int uTextured, uLit, uVcol, uTfx, uBlend, uSel; uniform float uRef, uFix; uniform vec4 uFlat;
void main(){
  if (uFlat.a > 0.0) { gl_FragColor = uFlat; return; }
  vec4 c = uVcol == 1 ? vC : vec4(1.0, 1.0, 1.0, uTfx == 2 ? 0.0 : 1.0);
  vec4 t = uTextured == 1 ? texture2D(uTex, vT) : vec4(0.78, 0.78, 0.78, 1.0);
  float light = 1.0, spec = 0.0;
  if (uLit == 1 && dot(vN, vN) > 1e-6) {
    vec3 n = normalize(vN);
    float d = dot(n, normalize(vec3(0.35, 0.85, 0.45)));
    light = 0.5 + 0.22 * n.y + 0.62 * max(d, 0.0);
    spec = pow(max(d, 0.0), 12.0);
  }
  vec3 rgb = t.rgb * c.rgb * light;
  float a = t.a * (uBlend == 1 ? c.a : 1.0);
  if (uTfx == 2) { rgb += c.a * spec; if (uBlend == 1) a = clamp(t.a + c.a, 0.0, 1.0); }   // GS HIGHLIGHT
  if (uBlend == 1 && a <= uRef) discard;
  if (uFix >= 0.0) a = uFix;
  if (uSel == 1) rgb = mix(rgb, vec3(1.0, 0.62, 0.2), 0.45);
  gl_FragColor = vec4(rgb, a);
}");
            GL.BindAttrib(prog, 0, "aPos"); GL.BindAttrib(prog, 1, "aNrm"); GL.BindAttrib(prog, 2, "aCol"); GL.BindAttrib(prog, 3, "aSt");
            GL.LinkProgram(prog);
            GL.GetProgram(prog, 0x8B82, out int ok);
            if (ok == 0) { var log = new StringBuilder(2048); GL.ProgramLog(prog, 2048, out _, log); throw new InvalidOperationException("The graphics driver rejected the shader. " + log); }
            foreach (var n in new[] { "uVP", "uM", "uTex", "uTextured", "uLit", "uVcol", "uTfx", "uBlend", "uSel", "uRef", "uFix", "uFlat" }) loc[n] = GL.Location(prog, n);
        }

        /// <summary>A dummy window is needed to reach the function that offers antialiased formats.</summary>
        static int Multisampled()
        {
            using (var f = new Form { ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None })
            {
                IntPtr d = GL.GetDC(f.Handle), r = IntPtr.Zero;
                try
                {
                    var p = Format();
                    if (!GL.SetPixelFormat(d, GL.ChoosePixelFormat(d, ref p), ref p) || (r = GL.wglCreateContext(d)) == IntPtr.Zero) return 0;
                    GL.wglMakeCurrent(d, r);
                    var choose = GL.Proc<GL.DChoose>("wglChoosePixelFormatARB", false);
                    if (choose == null) return 0;
                    foreach (int samples in new[] { 8, 4, 2 })
                    {
                        int[] a = { 0x2001, 1, 0x2010, 1, 0x2011, 1, 0x2013, 0x202B, 0x2014, 32, 0x2022, 24, 0x2041, 1, 0x2042, samples, 0 };
                        if (choose(d, a, null, 1, out int fmt, out uint n) && n > 0) return fmt;
                    }
                    return 0;
                }
                finally
                {
                    GL.wglMakeCurrent(IntPtr.Zero, IntPtr.Zero);
                    if (r != IntPtr.Zero) GL.wglDeleteContext(r);
                    GL.ReleaseDC(f.Handle, d);
                }
            }
        }

        void Shader(uint type, string src)
        {
            uint h = GL.CreateShader(type);
            GL.ShaderSource(h, 1, new[] { src }, null);
            GL.CompileShader(h);
            GL.GetShader(h, 0x8B81, out int ok);
            if (ok == 0) { var log = new StringBuilder(2048); GL.ShaderLog(h, 2048, out _, log); throw new InvalidOperationException("The graphics driver rejected the shader. " + log); }
            GL.AttachShader(prog, h);
        }

        // ---- content

        public Scene Scene
        {
            get => scene;
            set
            {
                Free();
                scene = value;
                Selected = -1;
                if (scene != null) { Extent = 0; Frame(); }
                Invalidate();
            }
        }

        void Free()
        {
            if (rc == IntPtr.Zero) return;
            GL.wglMakeCurrent(dc, rc);
            foreach (var m in uploaded) { var g = (Gpu)m.Gpu; GL.DeleteBuffers(1, ref g.Vbo); GL.DeleteBuffers(1, ref g.Ibo); m.Gpu = null; }
            uploaded.Clear();
            foreach (uint t in textures.Values) { uint x = t; if (x != 0) GL.glDeleteTextures(1, ref x); }
            textures.Clear();
        }

        Gpu Upload(Mesh m)
        {
            if (m.Gpu is Gpu g) return g;
            var v = new float[m.Count * 12];
            for (int i = 0; i < m.Count; i++)
            {
                int d = i * 12;
                for (int k = 0; k < 3; k++) { v[d + k] = m.Pos[i * 3 + k]; v[d + 3 + k] = m.Nrm[i * 3 + k]; }
                for (int k = 0; k < 4; k++) v[d + 6 + k] = m.Col[i * 4 + k];
                v[d + 10] = m.St[i * 2]; v[d + 11] = m.St[i * 2 + 1];
            }
            var idx = m.Groups.SelectMany(x => x.Idx).ToArray();
            g = new Gpu { Parts = new (Group, int, int)[m.Groups.Count] };
            for (int i = 0, at = 0; i < m.Groups.Count; i++) { g.Parts[i] = (m.Groups[i], at, m.Groups[i].Idx.Count); at += m.Groups[i].Idx.Count; }
            GL.GenBuffers(1, out g.Vbo); GL.BindBuffer(ARRAY, g.Vbo); GL.DataF(ARRAY, new IntPtr(v.Length * 4L), v, 0x88E4);
            GL.GenBuffers(1, out g.Ibo); GL.BindBuffer(ELEMENTS, g.Ibo); GL.DataI(ELEMENTS, new IntPtr(idx.Length * 4L), idx, 0x88E4);
            m.Gpu = g;
            uploaded.Add(m);
            return g;
        }

        uint TextureOf(Material m, Node n)
        {
            var s = scene.Pick(m, n);
            if (s == null) return 0;
            var key = (s, m.X, m.Y, m.W, m.H);
            if (textures.TryGetValue(key, out uint id)) return id;
            try
            {
                var t = s.Get();
                var (x, y) = m.In(t);
                var px = t.Crop(x, y, m.W, m.H);
                GL.glGenTextures(1, out id);
                GL.glBindTexture(TEX2D, id);
                GL.glPixelStorei(0xCF5, 1);
                GL.glTexParameteri(TEX2D, 0x2801, 0x2703); GL.glTexParameteri(TEX2D, 0x2800, 0x2601);
                if (GL.GenerateMipmap == null) GL.glTexParameteri(TEX2D, 0x8191, 1);
                GL.glTexImage2D(TEX2D, 0, 0x8058, m.W, m.H, 0, 0x1908, 0x1401, px);
                GL.GenerateMipmap?.Invoke(TEX2D);
            }
            catch (Exception e) when (e is System.IO.IOException || e is System.IO.InvalidDataException || e is ArgumentException)
            {
                scene.Warnings.Add($"{s.Label}: {e.Message}");
                id = 0;
            }
            return textures[key] = id;
        }

        bool Shown(Node n) => !scene.Hidden.Contains(n.I) && (n.Type != 26 || Opt.Flames);

        public void Frame()
        {
            if (scene == null) return;
            var one = scene.ById.TryGetValue(Selected, out var sel) && scene.MeshOf(sel) != null ? new List<Node> { sel } : null;
            double[] lo = { 1e30, 1e30, 1e30 }, hi = { -1e30, -1e30, -1e30 };
            foreach (var n in one ?? scene.Nodes)
            {
                var m = scene.MeshOf(n);
                if (m == null || !Shown(n)) continue;
                for (int c = 0; c < 8; c++)
                {
                    var p = Mat.Apply(n.Draw, (c & 1) != 0 ? m.Hi[0] : m.Lo[0], (c & 2) != 0 ? m.Hi[1] : m.Lo[1], (c & 4) != 0 ? m.Hi[2] : m.Lo[2]);
                    p[1] = -p[1]; p[2] = -p[2];
                    for (int a = 0; a < 3; a++) { lo[a] = Math.Min(lo[a], p[a]); hi[a] = Math.Max(hi[a], p[a]); }
                }
            }
            if (lo[0] > hi[0]) return;
            double r = Math.Sqrt(Enumerable.Range(0, 3).Sum(a => (hi[a] - lo[a]) * (hi[a] - lo[a]))) / 2;
            if (r < 1e-6) r = 1;
            for (int a = 0; a < 3; a++) Target[a] = (lo[a] + hi[a]) / 2;
            Distance = r * 2.2 * Math.Max(1, 1.1 * Height / Math.Max(1, Width));
            if (scene.IsTerrain) { Distance = r * 1.6; }
            if (one == null || Extent == 0) { Extent = r; Floor = lo[1]; }
            Invalidate();
        }

        // ---- drawing

        void Axes(out double[] x, out double[] y, out double[] z)
        {
            double cp = Math.Cos(Pitch), sp = Math.Sin(Pitch), cy = Math.Cos(Yaw), sy = Math.Sin(Yaw);
            z = new[] { sy * cp, sp, cy * cp };
            x = new[] { cy, 0, -sy };
            y = new[] { z[1] * x[2] - z[2] * x[1], z[2] * x[0] - z[0] * x[2], z[0] * x[1] - z[1] * x[0] };
        }
        static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];

        double[] ViewProjection(out double[] eye)
        {
            Axes(out var x, out var y, out var z);
            eye = new[] { Target[0] + z[0] * Distance, Target[1] + z[1] * Distance, Target[2] + z[2] * Distance };
            double[] v = { x[0], y[0], z[0], 0, x[1], y[1], z[1], 0, x[2], y[2], z[2], 0, -Dot(x, eye), -Dot(y, eye), -Dot(z, eye), 1 };
            double far = Math.Max(Distance * 4, Extent * 12), near = Math.Max(far / 60000, Distance / 200), t = 1 / Math.Tan(0.375);
            double[] p = { t * Height / Math.Max(1, Width), 0, 0, 0, 0, t, 0, 0, 0, 0, (far + near) / (near - far), -1, 0, 0, 2 * far * near / (near - far), 0 };
            return Mat.Mul(p, v);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (rc == IntPtr.Zero || Error != null)
            {
                e.Graphics.Clear(Back);
                TextRenderer.DrawText(e.Graphics, Error ?? "", Font, ClientRectangle, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                return;
            }
            Render();
            GL.SwapBuffers(dc);
        }

        void Render()
        {
            GL.wglMakeCurrent(dc, rc);
            GL.glViewport(0, 0, Width, Height);
            GL.glDepthMask(true);
            GL.glClearColor(Back.R / 255f, Back.G / 255f, Back.B / 255f, 1);
            GL.glClear(0x4100);
            GL.glEnable(DEPTH);
            GL.glEnable(MULTISAMPLE);
            if (scene == null) return;
            var vp = ViewProjection(out var eye);
            if (Opt.Grid) Grid(vp);
            Parts(vp, eye, null);
            Overlays(vp);
        }

        /// <summary>The current view as a picture.</summary>
        public Bitmap Snapshot()
        {
            if (rc == IntPtr.Zero || Error != null) return null;
            Render();
            var px = new byte[Width * Height * 4];
            GL.glPixelStorei(0xD05, 1);
            GL.glReadPixels(0, 0, Width, Height, 0x1908, 0x1401, px);
            var b = Images.ToBitmap(px, Width, Height, false);
            b.RotateFlip(RotateFlipType.RotateNoneFlipY);
            return b;
        }

        static float[] F(double[] m) { var f = new float[16]; for (int i = 0; i < 16; i++) f[i] = (float)m[i]; return f; }

        void Bind(Gpu g)
        {
            GL.BindBuffer(ARRAY, g.Vbo);
            GL.BindBuffer(ELEMENTS, g.Ibo);
            int[] n = { 3, 3, 4, 2 }, at = { 0, 12, 24, 40 };
            for (uint i = 0; i < 4; i++) { GL.EnableAttrib(i); GL.AttribPointer(i, n[i], 0x1406, false, 48, new IntPtr(at[i])); }
        }

        void Parts(double[] vp, double[] eye, List<int> pick)
        {
            var solid = new List<(Node n, Gpu g, int part, double d)>();
            var clear = new List<(Node n, Gpu g, int part, double d)>();
            foreach (var n in scene.Nodes)
            {
                var m = scene.MeshOf(n);
                if (m == null || !Shown(n)) continue;
                var g = Upload(m);
                var c = Mat.Apply(n.Draw, (m.Lo[0] + m.Hi[0]) / 2, (m.Lo[1] + m.Hi[1]) / 2, (m.Lo[2] + m.Hi[2]) / 2);
                double dx = c[0] - eye[0], dy = -c[1] - eye[1], dz = -c[2] - eye[2];
                for (int i = 0; i < g.Parts.Length; i++)
                    if (g.Parts[i].count > 0) (g.Parts[i].g.Mat.Blend ? clear : solid).Add((n, g, i, dx * dx + dy * dy + dz * dz));
            }
            clear = clear.OrderByDescending(c => c.d).ToList();
            GL.UseProgram(prog);
            GL.UM4(loc["uVP"], 1, false, F(vp));
            GL.U1i(loc["uTex"], 0);
            GL.U1i(loc["uLit"], Opt.Lighting ? 1 : 0);
            GL.U1i(loc["uVcol"], Opt.VertexColours ? 1 : 0);
            GL.U4f(loc["uFlat"], 0, 0, 0, 0);
            GL.glFrontFace(0x901);
            if (Opt.Cull && pick == null) GL.glEnable(CULL); else GL.glDisable(CULL);
            GL.glDisable(BLEND);
            GL.glEnable(OFFSET);
            GL.glPolygonOffset(1, 1);
            void One((Node n, Gpu g, int part, double d) c)
            {
                var (grp, start, count) = c.g.Parts[c.part];
                var m = grp.Mat;
                GL.UM4(loc["uM"], 1, false, F(Mat.Mul(Flip, c.n.Draw)));
                if (pick != null)
                {
                    pick.Add(c.n.I);
                    GL.U4f(loc["uFlat"], (pick.Count & 255) / 255f, (pick.Count >> 8) / 255f, 0, 1);
                }
                else
                {
                    uint tex = Opt.Textures && m.Textured ? TextureOf(m, c.n) : 0;
                    GL.glBindTexture(TEX2D, tex);
                    GL.U1i(loc["uTextured"], tex != 0 ? 1 : 0);
                    GL.U1i(loc["uTfx"], m.Textured ? m.Tfx : 0);
                    GL.U1i(loc["uBlend"], m.Blend ? 1 : 0);
                    GL.U1f(loc["uRef"], m.Atest && m.Atst == 6 ? m.Aref / 128f : 0.004f);
                    GL.U1f(loc["uFix"], m.Blend && m.AlphaMode == 0x64 ? m.Fix / 128f : -1);
                    GL.U1i(loc["uSel"], c.n.I == Selected ? 1 : 0);
                    if (m.Blend)
                    {
                        GL.glBlendFunc(0x302, m.AlphaMode == 0x48 ? 1u : 0x303u);
                        GL.glDepthMask(m.AlphaMode == 0x44 && !(m.Atest && m.Atst == 0));
                    }
                }
                Bind(c.g);
                GL.glDrawElements(TRI, count, 0x1405, new IntPtr(start * 4L));
            }
            solid.ForEach(One);
            if (pick == null) GL.glEnable(BLEND);
            clear.ForEach(One);
            GL.glDepthMask(true);
            GL.glDisable(BLEND);
            GL.glDisable(OFFSET);
            if (Opt.Wireframe && pick == null)
            {
                GL.glPolygonMode(0x408, 0x1B01);
                foreach (var c in solid.Concat(clear))
                {
                    if (c.n.I == Selected) GL.U4f(loc["uFlat"], 1, 0.64f, 0.23f, 1); else GL.U4f(loc["uFlat"], 0.05f, 0.06f, 0.07f, 1);
                    GL.UM4(loc["uM"], 1, false, F(Mat.Mul(Flip, c.n.Draw)));
                    Bind(c.g);
                    GL.glDrawElements(TRI, c.g.Parts[c.part].count, 0x1405, new IntPtr(c.g.Parts[c.part].start * 4L));
                }
                GL.glPolygonMode(0x408, 0x1B02);
            }
            GL.glDisable(CULL);
            for (uint i = 0; i < 4; i++) GL.DisableAttrib(i);
            GL.BindBuffer(ARRAY, 0);
            GL.BindBuffer(ELEMENTS, 0);
            GL.UseProgram(0);
            GL.glBindTexture(TEX2D, 0);
        }

        void Matrices(double[] vp, double[] m)
        {
            GL.glMatrixMode(0x1701); GL.glLoadMatrixd(vp);
            GL.glMatrixMode(0x1700); GL.glLoadMatrixd(m);
        }

        void Grid(double[] vp)
        {
            double step = Math.Pow(10, Math.Round(Math.Log10(Math.Max(Extent, 1e-6) / 4))), e = 20 * step;
            Matrices(vp, Mat.Identity());
            GL.glBegin(LINES);
            for (int i = -20; i <= 20; i++)
            {
                float c = i % 10 != 0 ? 0.31f : 0.42f;
                GL.glColor4f(c, c * 1.05f, c * 1.1f, 1);
                GL.glVertex3d(i * step, Floor, -e); GL.glVertex3d(i * step, Floor, e);
                GL.glVertex3d(-e, Floor, i * step); GL.glVertex3d(e, Floor, i * step);
            }
            GL.glEnd();
        }

        void Overlays(double[] vp)
        {
            if (Opt.Collision)
            {
                GL.glColor4f(0.35f, 0.95f, 0.55f, 1);
                foreach (var n in scene.Nodes)
                {
                    var h = scene.HullOf(n);
                    if (h == null || scene.Hidden.Contains(n.I)) continue;
                    Matrices(vp, Mat.Mul(Flip, n.Draw));
                    GL.glBegin(LINES);
                    for (int i = 0; i < h.Idx.Length; i += 3)
                        for (int k = 0; k < 3; k++)
                            foreach (int v in new[] { h.Idx[i + k], h.Idx[i + (k + 1) % 3] }) GL.glVertex3d(h.Pos[v * 3], h.Pos[v * 3 + 1], h.Pos[v * 3 + 2]);
                    GL.glEnd();
                }
            }
            GL.glDisable(DEPTH);
            GL.glEnable(BLEND);
            GL.glBlendFunc(0x302, 0x303);
            GL.glEnable(SMOOTH_POINT);
            Matrices(vp, Flip);
            if (Opt.Nodes)
            {
                GL.glBegin(LINES);
                GL.glColor4f(0.6f, 0.78f, 0.9f, 0.7f);
                foreach (var n in scene.Nodes)
                    if (scene.ById.TryGetValue(n.Parent, out var p)) { GL.glVertex3d(p.World[12], p.World[13], p.World[14]); GL.glVertex3d(n.World[12], n.World[13], n.World[14]); }
                GL.glEnd();
                GL.glPointSize(6);
                GL.glBegin(POINTS);
                foreach (var n in scene.Nodes)
                {
                    if (n.Channels.Count > 0) GL.glColor4f(0.45f, 0.85f, 1, 1); else GL.glColor4f(0.9f, 0.92f, 0.95f, 1);
                    GL.glVertex3d(n.World[12], n.World[13], n.World[14]);
                }
                GL.glEnd();
            }
            if (Opt.Lights && scene.Tox != null)
                foreach (var (list, size) in new[] { (scene.Tox.Lights, 7f), (scene.Tox.Effects, 11f) })
                {
                    GL.glPointSize(size);
                    GL.glBegin(POINTS);
                    foreach (var l in list)
                    {
                        if (!scene.ById.TryGetValue(l.Node, out var n)) continue;
                        var p = Mat.Apply(scene.PivotInherited ? n.Draw : n.World, l.Pos[0], l.Pos[1], l.Pos[2]);
                        if (l.Color != null) GL.glColor4f(l.Color[0] / 255f, l.Color[1] / 255f, l.Color[2] / 255f, 1); else GL.glColor4f(1, 0.35f, 0.8f, 1);
                        GL.glVertex3d(p[0], p[1], p[2]);
                    }
                    GL.glEnd();
                }
            if (scene.ById.TryGetValue(Selected, out var s))
            {
                double k = Extent * 0.12;
                var w = s.World;
                GL.glBegin(LINES);
                for (int a = 0; a < 3; a++)
                {
                    GL.glColor4f(a == 0 ? 1 : 0.4f, a == 1 ? 0.95f : 0.4f, a == 2 ? 1 : 0.35f, 1);
                    GL.glVertex3d(w[12], w[13], w[14]); GL.glVertex3d(w[12] + w[a * 4] * k, w[13] + w[a * 4 + 1] * k, w[14] + w[a * 4 + 2] * k);
                }
                GL.glEnd();
            }
            GL.glDisable(SMOOTH_POINT);
            GL.glDisable(BLEND);
            GL.glEnable(DEPTH);
        }

        // ---- mouse

        Point last;
        int moved;
        protected override void OnMouseDown(MouseEventArgs e) { Focus(); last = e.Location; moved = 0; base.OnMouseDown(e); }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (e.Button == MouseButtons.None) return;
            int dx = e.X - last.X, dy = e.Y - last.Y;
            if (dx == 0 && dy == 0) return;
            last = e.Location;
            moved += Math.Abs(dx) + Math.Abs(dy);
            if (e.Button == MouseButtons.Left && ModifierKeys != Keys.Shift)
            {
                Yaw -= dx * 0.008;
                Pitch = Math.Max(-1.55, Math.Min(1.55, Pitch + dy * 0.008));
            }
            else
            {
                Axes(out var x, out var y, out _);
                double k = Distance * 0.78 / Math.Max(1, Height);
                for (int i = 0; i < 3; i++) Target[i] += -x[i] * dx * k + y[i] * dy * k;
            }
            Invalidate();
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left && moved < 4 && scene != null) Picked?.Invoke(PickAt(e.X, e.Y));
        }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); Distance *= Math.Exp(-e.Delta * 0.0012); Invalidate(); }

        int PickAt(int x, int y)
        {
            if (rc == IntPtr.Zero || Error != null) return -1;
            GL.wglMakeCurrent(dc, rc);
            GL.glDisable(MULTISAMPLE);
            GL.glViewport(0, 0, Width, Height);
            GL.glClearColor(0, 0, 0, 1);
            GL.glClear(0x4100);
            GL.glEnable(DEPTH);
            var ids = new List<int>();
            Parts(ViewProjection(out var eye), eye, ids);
            var px = new byte[4];
            GL.glReadPixels(x, Height - 1 - y, 1, 1, 0x1908, 0x1401, px);
            int k = px[0] | px[1] << 8;
            Invalidate();
            return k > 0 && k <= ids.Count ? ids[k - 1] : -1;
        }

        protected override void Dispose(bool disposing)
        {
            if (rc != IntPtr.Zero) { Free(); GL.wglMakeCurrent(IntPtr.Zero, IntPtr.Zero); GL.wglDeleteContext(rc); GL.ReleaseDC(Handle, dc); rc = IntPtr.Zero; }
            base.Dispose(disposing);
        }
    }
}
