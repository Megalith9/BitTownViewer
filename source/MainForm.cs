using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BitTown
{
    class Entry
    {
        public string Root, Path, Rel;                  // Rel: path below the opened folder
        public Finder.FileKind Kind;
        public string Name => System.IO.Path.GetFileName(Path);
    }

    class MainForm : Form
    {
        readonly Viewport view = new Viewport { Dock = DockStyle.Fill, AllowDrop = true };
        readonly TreeView files = new TreeView { Dock = DockStyle.Fill, HideSelection = false, BorderStyle = BorderStyle.None, ShowLines = false, FullRowSelect = true };
        readonly TextBox filter = new TextBox { Dock = DockStyle.Fill };
        readonly ComboBox kinds = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        readonly TabControl tabs = new TabControl { Dock = DockStyle.Fill };
        readonly TreeView parts = new TreeView { Dock = DockStyle.Fill, CheckBoxes = true, HideSelection = false, BorderStyle = BorderStyle.None };
        readonly ListView props = new ListView { Dock = DockStyle.Fill, View = View.Details, HeaderStyle = ColumnHeaderStyle.None, FullRowSelect = true, BorderStyle = BorderStyle.None };
        readonly TableLayoutPanel motion = new TableLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, ColumnCount = 3, Padding = new Padding(8) };
        readonly ComboBox slots = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill }, sheets = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        readonly PictureView sheetView = new PictureView { Dock = DockStyle.Fill }, imageView = new PictureView { Dock = DockStyle.Fill };
        readonly Label sheetNote = new Label { AutoSize = true, Margin = new Padding(3, 6, 3, 6) };
        readonly TextBox info = new TextBox { Dock = DockStyle.Fill, TabStop = false, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, BorderStyle = BorderStyle.None, BackColor = SystemColors.Window };
        readonly TextBox script = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Visible = false, BackColor = SystemColors.Window, MaxLength = 0 };
        readonly ListBox images = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, BorderStyle = BorderStyle.None };
        readonly SplitContainer imagePage = new SplitContainer { Dock = DockStyle.Fill, Visible = false, FixedPanel = FixedPanel.Panel1 };
        readonly TableLayoutPanel player = new TableLayoutPanel { Dock = DockStyle.Bottom, ColumnCount = 5, RowCount = 1, AutoSize = true, Visible = false };
        readonly ComboBox clips = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Left }, speed = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Left };
        readonly Button play = new Button { Text = "Pause", Anchor = AnchorStyles.Left, AutoSize = true };
        readonly TrackBar time = new TrackBar { TickStyle = TickStyle.None, Dock = DockStyle.Fill, AutoSize = false };
        readonly Label frameLabel = new Label { AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, Anchor = AnchorStyles.Left };
        readonly ToolStripStatusLabel status = new ToolStripStatusLabel("Open a disc image or a folder, or drop files on this window.") { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
        readonly Label hint = new Label { AutoSize = false, TextAlign = ContentAlignment.MiddleCenter, Dock = DockStyle.Fill };
        readonly Timer timer = new Timer { Interval = 15 };
        readonly Stopwatch clock = new Stopwatch();
        readonly List<Entry> entries = new List<Entry>();
        readonly List<ToolStripItem> needScene = new List<ToolStripItem>();
        ToolStripItem batchButton, batchMenu;
        SplitContainer left, right, partSplit;
        Scene scene;
        List<Chunk> imageChunks;
        Entry current;
        bool playing, filling;
        readonly string[] startFiles;

        public MainForm(string[] open)
        {
            startFiles = open;
            Text = Program.Title;
            Font = SystemFonts.MessageBoxFont;
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(1280, 780);
            MinimumSize = new Size(820, 520);
            StartPosition = FormStartPosition.CenterScreen;
            KeyPreview = true;
            AllowDrop = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception e) when (e is IOException || e is ArgumentException) { }
            Build();
            foreach (var c in new Control[] { this, view, files }) { c.AllowDrop = true; c.DragEnter += (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; }; c.DragDrop += (s, e) => AddPaths((string[])e.Data.GetData(DataFormats.FileDrop)); }
            Enabling();
        }

        // ------------------------------------------------------------------ layout

        ToolStripMenuItem Item(string text, EventHandler click, Keys keys = Keys.None, bool scene = false)
        {
            var i = new ToolStripMenuItem(text, null, click, keys);
            if (scene) needScene.Add(i);
            return i;
        }

        void Build()
        {
            var menu = new MenuStrip();
            var file = new ToolStripMenuItem("&File");
            file.DropDownItems.AddRange(new ToolStripItem[] {
                Item("&Open files...", (s, e) => OpenFiles(), Keys.Control | Keys.O), Item("Open &folder...", (s, e) => OpenFolder(), Keys.Control | Keys.Shift | Keys.O),
                Item("&Clear list", (s, e) => { entries.Clear(); FillFiles(); Show(null); }), new ToolStripSeparator(),
                Item("&Export FBX...", (s, e) => ExportOne(), Keys.Control | Keys.E, true), batchMenu = Item("&Batch export...", (s, e) => ExportMany(), Keys.Control | Keys.B),
                Item("Save &textures as PNG...", (s, e) => SaveTextures(), Keys.Control | Keys.T, true), Item("Save &picture of the view...", (s, e) => SavePicture(), Keys.None, true),
                new ToolStripSeparator(), Item("E&xit", (s, e) => Close()) });
            var viewMenu = new ToolStripMenuItem("&View");
            var bar = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Dock = DockStyle.Top, RenderMode = ToolStripRenderMode.System };
            void Toggle(string text, string tip, Func<bool> get, Action<bool> set)
            {
                var m = new ToolStripMenuItem(text) { CheckOnClick = true, Checked = get(), ToolTipText = tip };
                var b = new ToolStripButton(text) { CheckOnClick = true, Checked = get(), ToolTipText = tip, DisplayStyle = ToolStripItemDisplayStyle.Text };
                m.CheckedChanged += (s, e) => { b.Checked = m.Checked; set(m.Checked); view.Invalidate(); };
                b.CheckedChanged += (s, e) => m.Checked = b.Checked;
                viewMenu.DropDownItems.Add(m);
                bar.Items.Add(b);
            }
            var o = view.Opt;
            Toggle("Textures", "Show textures", () => o.Textures, v => o.Textures = v);
            Toggle("Lighting", "Shade by the stored normals", () => o.Lighting, v => o.Lighting = v);
            Toggle("Vertex colours", "Use the colours stored in the mesh", () => o.VertexColours, v => o.VertexColours = v);
            Toggle("Wireframe", "Draw triangle edges", () => o.Wireframe, v => o.Wireframe = v);
            Toggle("Cull back faces", "Hide surfaces seen from behind", () => o.Cull, v => o.Cull = v);
            Toggle("Grid", "Ground grid", () => o.Grid, v => o.Grid = v);
            Toggle("Flames", "Afterburner flames", () => o.Flames, v => { o.Flames = v; });
            Toggle("Nodes", "Hinges and connections", () => o.Nodes, v => o.Nodes = v);
            Toggle("Lights", "Light and effect points", () => o.Lights, v => o.Lights = v);
            Toggle("Collision", "Collision meshes", () => o.Collision, v => o.Collision = v);
            Toggle("Destroyed", "Meshes that parts switch to when destroyed", () => false, v => { if (scene != null) scene.Destroyed = v; destroyed = v; FillSlots(); });
            viewMenu.DropDownItems.Add(new ToolStripSeparator());
            viewMenu.DropDownItems.Add(Item("&Frame model or part", (s, e) => view.Frame(), Keys.F2));
            var help = new ToolStripMenuItem("&Help");
            help.DropDownItems.Add(Item("&Controls", (s, e) => MessageBox.Show(this, Help, Program.Title, MessageBoxButtons.OK, MessageBoxIcon.Information), Keys.F1));
            menu.Items.AddRange(new ToolStripItem[] { file, viewMenu, help });

            var tools = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, RenderMode = ToolStripRenderMode.System, Padding = new Padding(4, 2, 4, 2) };
            ToolStripButton Tool(string text, string tip, EventHandler click) { var b = new ToolStripButton(text, null, click) { ToolTipText = tip, DisplayStyle = ToolStripItemDisplayStyle.Text, Padding = new Padding(6, 2, 6, 2) }; tools.Items.Add(b); return b; }
            Tool("Open files", "Load PS2 disc images (.iso, .bin/.cue) or model files (Ctrl+O)", (s, e) => OpenFiles());
            Tool("Open folder", "Load every model below a folder (Ctrl+Shift+O)", (s, e) => OpenFolder());
            tools.Items.Add(new ToolStripSeparator());
            needScene.Add(Tool("Export FBX", "Export the open model with its textures (Ctrl+E)", (s, e) => ExportOne()));
            batchButton = Tool("Batch export", "Export many models at once (Ctrl+B)", (s, e) => ExportMany());
            tools.Items.Add(new ToolStripSeparator());
            needScene.Add(Tool("Frame", "Fit the model or the selected part in the view (F2)", (s, e) => view.Frame()));

            // files
            kinds.Items.AddRange(new object[] { "Models", "Terrain", "Images", "Scripts", "Everything" });
            kinds.SelectedIndex = 0;
            kinds.SelectedIndexChanged += (s, e) => FillFiles();
            var delay = new Timer { Interval = 250 };
            delay.Tick += (s, e) => { delay.Stop(); FillFiles(); };
            filter.TextChanged += (s, e) => { delay.Stop(); delay.Start(); };
            var head = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 2, RowCount = 2, AutoSize = true, Padding = new Padding(4) };
            head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            head.Controls.Add(Caption("Show"), 0, 0); head.Controls.Add(kinds, 1, 0);
            head.Controls.Add(Caption("Filter"), 0, 1); head.Controls.Add(filter, 1, 1);
            files.ImageList = Icons();
            files.AfterSelect += (s, e) => { if (!filling && e.Node.Tag is Entry x) Open(x); Enabling(); };
            files.NodeMouseClick += (s, e) => { if (e.Button == MouseButtons.Right) files.SelectedNode = e.Node; };
            var context = new ContextMenuStrip();
            context.Items.Add("Export FBX...", null, (s, e) => { if (files.SelectedNode?.Tag is Entry) ExportOne(); else ExportMany(); });
            context.Items.Add("Show in Explorer", null, (s, e) => { if (files.SelectedNode?.Tag is Entry x) Process.Start("explorer.exe", $"/select,\"{Disc.ImageOf(x.Path) ?? x.Path}\""); });
            context.Opening += (s, e) => { context.Items[0].Enabled = files.SelectedNode != null && Models(files.SelectedNode).Count > 0; context.Items[1].Enabled = files.SelectedNode?.Tag is Entry; };
            files.ContextMenuStrip = context;

            // player
            for (int i = 0; i < 5; i++) player.ColumnStyles.Add(i == 2 ? new ColumnStyle(SizeType.Percent, 100) : new ColumnStyle(SizeType.AutoSize));
            clips.Width = 110; speed.Width = 60; time.Height = 28; frameLabel.Size = new Size(80, 24);
            speed.Items.AddRange(new object[] { "x 0.25", "x 0.5", "x 1", "x 2" });
            speed.SelectedIndex = 2;
            player.Controls.Add(clips, 0, 0); player.Controls.Add(play, 1, 0); player.Controls.Add(time, 2, 0); player.Controls.Add(frameLabel, 3, 0); player.Controls.Add(speed, 4, 0);
            clips.SelectedIndexChanged += (s, e) => { if (!filling) SetClip(clips.SelectedIndex - 1); };
            play.Click += (s, e) => { if (scene.Clip == null) clips.SelectedIndex = 1; else Playing(!playing); };
            time.Scroll += (s, e) => { Playing(false); scene.Frame = time.Value / 10.0; Moved(); };
            timer.Tick += (s, e) => Tick();

            // images
            images.SelectedIndexChanged += (s, e) => ShowImage();
            var imageBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
            imageBar.Controls.Add(Push("Save as PNG...", (s, e) => SaveImages(false)));
            imageBar.Controls.Add(Push("Save all as PNG...", (s, e) => SaveImages(true)));
            imagePage.Panel1.Controls.Add(images);
            imagePage.Panel2.Controls.Add(imageView);
            imagePage.Panel2.Controls.Add(imageBar);

            // parts
            parts.AfterCheck += (s, e) => { if (filling) return; filling = true; Check(e.Node, e.Node.Checked); filling = false; view.Invalidate(); };
            parts.AfterSelect += (s, e) => { if (!filling && e.Node.Tag is Node n) Select(n.I, false); };
            view.Picked += i => Select(i, true);
            props.Columns.Add("", 110); props.Columns.Add("", 220);
            props.Resize += (s, e) => props.Columns[1].Width = Math.Max(60, props.ClientSize.Width - props.Columns[0].Width - 2);
            partSplit = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
            partSplit.Panel1.Controls.Add(parts);
            partSplit.Panel2.Controls.Add(props);

            motion.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); motion.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); motion.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            // textures
            var tex = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 2, AutoSize = true, Padding = new Padding(6) };
            tex.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); tex.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            tex.Controls.Add(Caption("Used for"), 0, 0); tex.Controls.Add(slots, 1, 0);
            tex.Controls.Add(Caption("Image"), 0, 1); tex.Controls.Add(sheets, 1, 1);
            var texButtons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0) };
            texButtons.Controls.Add(Push("Use another file...", (s, e) => OtherSheet()));
            texButtons.Controls.Add(Push("Save as PNG...", (s, e) => SaveSheet()));
            tex.Controls.Add(texButtons, 1, 2);
            tex.Controls.Add(sheetNote, 1, 3);
            slots.SelectedIndexChanged += (s, e) => { if (!filling) FillSheets(); };
            sheets.SelectedIndexChanged += (s, e) =>
            {
                if (filling || !(slots.SelectedItem is SlotItem k) || !(sheets.SelectedItem is Sheet x)) return;
                scene.Choose(k.Slot, k.Number, x);
                ShowSheet();
                view.Invalidate();
            };

            TabPage Page(string name, params Control[] c) { var p = new TabPage(name) { BackColor = SystemColors.Window, Padding = new Padding(0) }; p.Controls.AddRange(c); tabs.TabPages.Add(p); return p; }
            Page("Parts", partSplit); Page("Motion", motion); Page("Textures", sheetView, tex); Page("Info", info);
            info.Font = script.Font = new Font("Consolas", Font.Size);

            var middle = new Panel { Dock = DockStyle.Fill };
            hint.Text = "Open a disc image, a folder or files, or drop them here.\r\n\r\nDisc images: .iso  .bin/.cue        Models: .dat  .pac  .rsx        Terrain: .vty  .hei  .rsx        Images: .tim  .grp";
            hint.BackColor = Color.FromArgb(58, 63, 69);
            hint.ForeColor = Color.Gainsboro;
            middle.Controls.AddRange(new Control[] { hint, view, imagePage, script, player, bar });
            right = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel2 };
            right.Panel1.Controls.Add(middle);
            right.Panel2.Controls.Add(tabs);
            left = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1 };
            left.Panel1.BackColor = SystemColors.Window;
            left.Panel1.Controls.Add(files);
            left.Panel1.Controls.Add(head);
            left.Panel2.Controls.Add(right);
            var bottom = new StatusStrip();
            bottom.Items.Add(status);
            Controls.AddRange(new Control[] { left, tools, menu, bottom });
            MainMenuStrip = menu;
        }

        static Label Caption(string s) => new Label { Text = s, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 0, 6, 0) };
        static Button Push(string s, EventHandler click) { var b = new Button { Text = s, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(4, 1, 4, 1) }; b.Click += click; return b; }
        bool destroyed;

        const string Help =
            "Turn the model: drag\r\nMove: right drag, or Shift and drag\r\nZoom: mouse wheel\r\nSelect a part: click it\r\nFit in the view: F2\r\nPlay or pause a motion: Space\r\n\r\n" +
            "Export FBX writes one .fbx file and a folder with its textures as PNG.\r\nBatch export does the same for a whole folder.\r\n\r\n" +
            "The command line works too:\r\n  BitTownViewer.exe --export model.dat model.fbx\r\n  BitTownViewer.exe --batch folder outputfolder\r\n  BitTownViewer.exe --batch game.iso outputfolder";

        static ImageList Icons()
        {
            var l = new ImageList { ImageSize = new Size(16, 16), ColorDepth = ColorDepth.Depth32Bit };
            void Add(Action<Graphics> draw) { var b = new Bitmap(16, 16); using (var g = Graphics.FromImage(b)) { g.SmoothingMode = SmoothingMode.AntiAlias; draw(g); } l.Images.Add(b); }
            Add(g => { g.FillRectangle(Brushes.Goldenrod, 1, 3, 6, 3); g.FillRectangle(Brushes.Gold, 1, 5, 14, 9); });
            Add(g => { g.FillPolygon(Brushes.SteelBlue, new[] { new Point(8, 1), new Point(15, 13), new Point(8, 10), new Point(1, 13) }); });
            Add(g => { g.FillRectangle(Brushes.SeaGreen, 1, 2, 14, 12); g.FillEllipse(Brushes.White, 3, 4, 4, 4); g.FillPolygon(Brushes.White, new[] { new Point(4, 13), new Point(10, 6), new Point(14, 13) }); });
            Add(g => g.FillPolygon(Brushes.Peru, new[] { new Point(0, 14), new Point(6, 3), new Point(9, 8), new Point(11, 6), new Point(16, 14) }));
            Add(g => { g.DrawRectangle(Pens.Gray, 3, 1, 10, 13); for (int y = 4; y < 13; y += 3) g.DrawLine(Pens.Gray, 5, y, 11, y); });
            return l;
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            int S(int v) => v * DeviceDpi / 96;
            left.Panel1MinSize = S(160); left.SplitterDistance = S(250);
            right.Panel2MinSize = S(240); right.SplitterDistance = Math.Max(S(200), right.Width - S(340));
            partSplit.SplitterDistance = Math.Max(50, partSplit.Height * 6 / 10);
            imagePage.SplitterDistance = S(150);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (startFiles.Length > 0) { AddPaths(startFiles); return; }
            var last = Program.Get("Folder", "").Split('|').Where(GameFile.DirExists).ToArray();
            if (last.Length > 0) { AddPaths(last); return; }
            string d = Path.GetDirectoryName(Application.ExecutablePath);                    // next to the game folders?
            for (int i = 0; i < 2 && d != null; i++, d = Path.GetDirectoryName(d))
                try
                {
                    if (Directory.GetDirectories(d).Any(g => Directory.Exists(Path.Combine(g, "data")))) { AddPaths(new[] { d }); return; }
                }
                catch (Exception x) when (x is IOException || x is UnauthorizedAccessException) { }
        }

        void Enabling()
        {
            foreach (var i in needScene) i.Enabled = scene != null;
            bool any = entries.Any(x => x.Kind == Finder.FileKind.Model || x.Kind == Finder.FileKind.Terrain);
            batchButton.Enabled = batchMenu.Enabled = any;
        }

        void Say(string s) => status.Text = s;
        void Fail(string s, Exception e) { Say(s); MessageBox.Show(this, s + "\r\n\r\n" + e.Message, Program.Title, MessageBoxButtons.OK, MessageBoxIcon.Warning); }

        // ------------------------------------------------------------------ files

        /// <summary>Last opened folder on the drive. The setting holds a folder, or one or more disc images separated by "|".</summary>
        static string LastFolder()
        {
            string p = Program.Get("Folder", "").Split('|')[0];
            return p != "" && Disc.ImageOf(p) is string image ? Path.GetDirectoryName(image) : p;
        }

        void OpenFiles()
        {
            using (var d = new OpenFileDialog { Multiselect = true, Title = "Open disc images or model files", InitialDirectory = LastFolder(),
                Filter = "Disc images and game files|*.iso;*.bin;*.img;*.cue;*.dat;*.pac;*.rsx;*.vty;*.hei;*.tim;*.grp|Disc images|*.iso;*.bin;*.img;*.cue|Game files|*.dat;*.pac;*.rsx;*.vty;*.hei;*.tim;*.grp|All files|*.*" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                var discs = d.FileNames.Select(Disc.FromCue).Where(f => Disc.Open(f) != null).Distinct().ToArray();
                if (discs.Length > 0) Program.Set("Folder", string.Join("|", discs));
                AddPaths(d.FileNames);
            }
        }

        void OpenFolder()
        {
            using (var d = new FolderBrowserDialog { Description = "Choose the folder of a game, or the folder that holds all three games.", SelectedPath = LastFolder(), ShowNewFolderButton = false })
                if (d.ShowDialog(this) == DialogResult.OK) { Program.Set("Folder", d.SelectedPath); AddPaths(new[] { d.SelectedPath }); }
        }

        async void AddPaths(string[] paths)
        {
            paths = paths.Select(Disc.FromCue).ToArray();
            UseWaitCursor = true;
            Say("Looking for models...");
            var known = new HashSet<string>(entries.Select(x => x.Path), StringComparer.OrdinalIgnoreCase);
            var skipped = new List<string>();
            var found = await Task.Run(() =>
            {
                var l = new List<Entry>();
                foreach (var p in paths)
                {
                    if (GameFile.DirExists(p)) Scan(p.TrimEnd('\\'), p.TrimEnd('\\'), l, 0);
                    else if (File.Exists(p))
                    {
                        var e = Look(Path.GetDirectoryName(p), p);
                        if (e != null) l.Add(e); else skipped.Add(Path.GetFileName(p));
                    }
                }
                return l;
            });
            UseWaitCursor = false;
            var fresh = found.Where(x => known.Add(x.Path)).ToList();
            entries.AddRange(fresh);
            var first = found.FirstOrDefault();
            bool single = paths.Length > 0 && GameFile.Exists(paths[0]) && first != null;
            if (single && !Matches(first.Kind)) kinds.SelectedIndex = kinds.Items.Count - 1;
            FillFiles();
            if (skipped.Count > 0) Say($"No models, terrain or images in: {string.Join(", ", skipped)}");
            else Say(found.Count == 0 ? "No game files were found there." : $"{entries.Count(x => x.Kind == Finder.FileKind.Model)} models, {entries.Count(x => x.Kind == Finder.FileKind.Terrain)} terrain maps, {entries.Count(x => x.Kind == Finder.FileKind.Image)} image files");
            if (single) SelectFile(first.Path);
            Enabling();
        }

        static readonly HashSet<string> Skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "module", "sound", "voice", "movie", "mvbf", "theat", "wav" };

        static Entry Look(string root, string p)
        {
            try
            {
                var k = Finder.Sniff(p);
                return k == Finder.FileKind.None ? null : new Entry { Root = root, Path = p, Rel = p.Substring(root.TrimEnd('\\').Length).TrimStart('\\'), Kind = k };
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException) { return null; }
        }

        public static void Scan(string root, string dir, List<Entry> l, int depth)
        {
            try
            {
                foreach (var f in GameFile.Files(dir).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    if (Disc.Open(f)?.IsGame == true) { Scan(f, f, l, 0); continue; }           // other discs in the folder are left alone
                    var e = Look(root, f);
                    if (e != null) l.Add(e);
                }
                if (depth < 12)
                    foreach (var d in GameFile.Dirs(dir).OrderBy(x => x, StringComparer.OrdinalIgnoreCase)) if (!Skip.Contains(Path.GetFileName(d))) Scan(root, d, l, depth + 1);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
        }

        bool Matches(Finder.FileKind k)
        {
            switch (kinds.SelectedIndex)
            {
                case 0: return k == Finder.FileKind.Model;
                case 1: return k == Finder.FileKind.Terrain;
                case 2: return k == Finder.FileKind.Image;
                case 3: return k == Finder.FileKind.Script;
                default: return true;
            }
        }

        List<Entry> Listed()
        {
            string q = filter.Text.Trim();
            return entries.Where(x => Matches(x.Kind) && (q == "" || x.Rel.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
        }

        void FillFiles()
        {
            filling = true;
            files.BeginUpdate();
            var open = new HashSet<string>();
            void Remember(TreeNodeCollection c) { foreach (TreeNode n in c) if (n.IsExpanded) { open.Add(n.FullPath); Remember(n.Nodes); } }
            Remember(files.Nodes);
            files.Nodes.Clear();
            var list = Listed();
            var dirs = new Dictionary<string, TreeNode>(StringComparer.OrdinalIgnoreCase);
            foreach (var x in list)
            {
                TreeNode at = null;
                string key = x.Root;
                if (!dirs.TryGetValue(key, out at)) { dirs[key] = at = new TreeNode(Path.GetFileName(x.Root) is string s && s != "" ? s : x.Root, 0, 0) { ToolTipText = x.Root }; files.Nodes.Add(at); }
                var bits = x.Rel.Split('\\');
                for (int i = 0; i < bits.Length - 1; i++)
                {
                    key += "\\" + bits[i];
                    if (!dirs.TryGetValue(key, out var n)) { dirs[key] = n = new TreeNode(bits[i], 0, 0); at.Nodes.Add(n); }
                    at = n;
                }
                int icon = x.Kind == Finder.FileKind.Model ? 1 : x.Kind == Finder.FileKind.Image ? 2 : x.Kind == Finder.FileKind.Terrain ? 3 : 4;
                at.Nodes.Add(new TreeNode(x.Name, icon, icon) { Tag = x });
            }
            bool all = filter.Text.Trim() != "" || list.Count < 60;
            void Expand(TreeNodeCollection c, int depth) { foreach (TreeNode n in c) if (n.Nodes.Count > 0) { if (all || depth < 1 || open.Contains(n.FullPath) || n.Nodes.Count == 1) n.Expand(); Expand(n.Nodes, depth + 1); } }
            Expand(files.Nodes, 0);
            if (current != null) { var n = Find(files.Nodes, current.Path); if (n != null) files.SelectedNode = n; }
            files.EndUpdate();
            filling = false;
            Enabling();
        }

        static TreeNode Find(TreeNodeCollection c, string path)
        {
            foreach (TreeNode n in c)
            {
                if (n.Tag is Entry e && string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase)) return n;
                var r = Find(n.Nodes, path);
                if (r != null) return r;
            }
            return null;
        }

        void SelectFile(string path)
        {
            var n = Find(files.Nodes, path);
            if (n == null) return;
            if (files.SelectedNode == n) Open((Entry)n.Tag); else files.SelectedNode = n;
            n.EnsureVisible();
        }

        static List<Entry> Models(TreeNode n)
        {
            var l = new List<Entry>();
            void Walk(TreeNode x) { if (x.Tag is Entry e) { if (e.Kind == Finder.FileKind.Model || e.Kind == Finder.FileKind.Terrain) l.Add(e); } foreach (TreeNode k in x.Nodes) Walk(k); }
            Walk(n);
            return l;
        }

        // ------------------------------------------------------------------ showing a file

        void Open(Entry x)
        {
            Cursor = Cursors.WaitCursor;
            try
            {
                current = x;
                if (x.Kind == Finder.FileKind.Model || x.Kind == Finder.FileKind.Terrain) { Show(Scene.Open(x.Path)); return; }
                var c = Chunk.Load(x.Path);
                Show(null);
                hint.Visible = view.Visible = false;
                if (x.Kind == Finder.FileKind.Image)
                {
                    imageChunks = c.Where(k => k.IsImage).ToList();
                    images.BeginUpdate();
                    images.Items.Clear();
                    for (int i = 0; i < imageChunks.Count; i++) { var (w, h) = Texture.SizeOf(imageChunks[i]); images.Items.Add($"{i + 1}:  {w} x {h}"); }
                    images.EndUpdate();
                    imagePage.Visible = true;
                    if (images.Items.Count > 0) images.SelectedIndex = 0;
                    Say($"{x.Name}: {imageChunks.Count} image{(imageChunks.Count == 1 ? "" : "s")}");
                }
                else
                {
                    script.Text = string.Join("\r\n\r\n", c.Where(k => k.Kind == Kind.Text).Select(k => $"===== {k.Name} =====\r\n" + System.Text.Encoding.GetEncoding(932).GetString(k.Data)));
                    script.Visible = true;
                    script.Select(0, 0);
                    Say(x.Name);
                }
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                Show(null);
                Fail($"{x.Name} could not be opened.", e);
            }
            finally { Cursor = Cursors.Default; }
        }

        void Show(Scene s)
        {
            Playing(false);
            scene = s;
            if (s != null) s.Destroyed = destroyed;
            imagePage.Visible = script.Visible = false;
            hint.Visible = s == null;
            view.Visible = s != null;
            view.Scene = s;
            FillParts(); FillMotion(); FillSlots(); FillClips();
            props.Items.Clear();
            info.Text = s?.Describe() ?? "";
            info.Select(0, 0);
            Text = s == null ? Program.Title : $"{s.FileName} - {Program.Title}";
            if (s != null)
            {
                Say($"{s.FileName}: {s.DrawnTriangles:N0} triangles, {s.Nodes.Count} part{(s.Nodes.Count == 1 ? "" : "s")}" + (s.Warnings.Count > 0 ? "   Problem: " + s.Warnings[0] : s.Sets.Count == 0 ? "   This file has no meshes." : ""));
                if (s.Clip != null) Playing(true);
            }
            Enabling();
        }

        void FillParts()
        {
            filling = true;
            parts.BeginUpdate();
            parts.Nodes.Clear();
            if (scene != null)
            {
                TreeNode Make(Node n)
                {
                    var t = new TreeNode(n.Title + (n.Label != "" && !n.Title.StartsWith(n.Label) ? $"  ({n.Label})" : "")) { Tag = n, Checked = true };
                    if (scene.MeshOf(n) == null) t.ForeColor = SystemColors.GrayText;
                    foreach (var k in scene.ChildrenOf(n.I)) t.Nodes.Add(Make(k));
                    return t;
                }
                foreach (var n in scene.ChildrenOf(-1)) parts.Nodes.Add(Make(n));
                parts.ExpandAll();
                if (parts.Nodes.Count > 0) parts.Nodes[0].EnsureVisible();
            }
            parts.EndUpdate();
            filling = false;
        }

        void Check(TreeNode t, bool on)
        {
            t.Checked = on;
            if (on) scene.Hidden.Remove(((Node)t.Tag).I); else scene.Hidden.Add(((Node)t.Tag).I);
            foreach (TreeNode k in t.Nodes) Check(k, on);
        }

        void Select(int i, bool fromView)
        {
            view.Selected = i;
            view.Invalidate();
            props.Items.Clear();
            if (fromView)
            {
                TreeNode Look(TreeNodeCollection c) { foreach (TreeNode t in c) { if (((Node)t.Tag).I == i) return t; var r = Look(t.Nodes); if (r != null) return r; } return null; }
                filling = true;
                parts.SelectedNode = i < 0 ? null : Look(parts.Nodes);
                parts.SelectedNode?.EnsureVisible();
                filling = false;
                if (i >= 0) tabs.SelectedIndex = 0;
            }
            if (scene == null || !scene.ById.TryGetValue(i, out var n)) return;
            void Row(string k, object v) => props.Items.Add(new ListViewItem(new[] { k, v.ToString() }) { ToolTipText = v.ToString() });
            string V(float[] v) => string.Join("  ", v.Select(x => (Math.Abs(x) < 5e-5 ? 0 : x).ToString("0.###")));
            string D(float[] v) => V(v.Select(x => (float)(x * 180 / Math.PI)).ToArray());
            Row("Number", n.I);
            if (n.Name != null) Row("Original name", n.Name);
            if (n.Type != 0) Row("Type", n.TypeName + (n.Type == 1 ? ": " + n.Label : ""));
            Row("Position", V(n.Pos)); Row("Rotation", D(n.Rot) + " deg");
            if (n.Pivot != null) Row("Pivot offset", V(n.Pivot));
            if (n.Ext != null) Row("Hinge frame", D(n.Ext) + " deg");
            foreach (var p in n.Poses) Row("Pose", D(p.R) + " deg" + (p.P.SequenceEqual(n.Pos) ? "" : "  at  " + V(p.P)));
            var m = scene.MeshOf(n);
            if (m != null)
            {
                Row("Mesh", n.Model); Row("Triangles", m.Triangles.ToString("N0")); Row("Vertices", m.Count.ToString("N0"));
                foreach (var g in m.Groups.Where(g => g.Idx.Count > 0)) Row("Material", g.Mat.Textured ? $"{scene.Pick(g.Mat, n)?.Label ?? "no texture found"}  {g.Mat.W} x {g.Mat.H} at {g.Mat.X}, {g.Mat.Y}{(g.Mat.Blend ? "  see-through" : "")}" : "plain colour");
            }
            var h = scene.HullOf(n);
            if (h != null) Row("Collision", $"{h.Idx.Length / 3} triangles");
            if (n.Alt >= 0) Row("When destroyed", n.Alt == Node.Hidden ? "removed" : "mesh " + n.Alt);
        }

        // ------------------------------------------------------------------ motion

        void FillMotion()
        {
            motion.SuspendLayout();
            foreach (Control c in motion.Controls.Cast<Control>().ToList()) c.Dispose();
            motion.Controls.Clear();
            motion.RowStyles.Clear();
            int row = 0;
            var bars = new List<TrackBar>();
            if (scene != null)
                foreach (var (name, both) in scene.Sliders())
                {
                    var t = new TrackBar { Minimum = both ? -100 : 0, Maximum = 100, TickStyle = TickStyle.None, Dock = DockStyle.Fill, AutoSize = false, Height = 28 };
                    var v = new Label { Text = "0", AutoSize = false, Width = 36, Anchor = AnchorStyles.Right, TextAlign = ContentAlignment.MiddleRight };
                    t.ValueChanged += (s, e) => { scene.Pose[name] = t.Value / 100.0; v.Text = t.Value.ToString(); Moved(); };
                    bars.Add(t);
                    motion.Controls.Add(Caption(name), 0, row); motion.Controls.Add(t, 1, row); motion.Controls.Add(v, 2, row++);
                }
            if (bars.Count > 0) motion.Controls.Add(Push("Reset pose", (s, e) => bars.ForEach(b => b.Value = 0)), 1, row++);
            string note = scene == null ? "" : scene.Tox != null && scene.Tox.Clips.Count > 0 ? "Recorded motions play in the bar under the 3D view. The files store no speed; 30 frames per second is used." : bars.Count == 0 ? "Nothing in this model moves." : "";
            if (note != "") { var l = new Label { Text = note, AutoSize = true, MaximumSize = new Size(300 * DeviceDpi / 96, 0), Margin = new Padding(3, 10, 3, 3) }; motion.Controls.Add(l, 0, row); motion.SetColumnSpan(l, 3); }
            motion.ResumeLayout();
        }

        void FillClips()
        {
            filling = true;
            clips.Items.Clear();
            bool any = scene?.Tox != null && scene.Tox.Clips.Count > 0;
            player.Visible = any;
            if (any)
            {
                clips.Items.Add("Rest pose");
                for (int i = 0; i < scene.Tox.Clips.Count; i++) clips.Items.Add($"Motion {i + 1}");
                clips.SelectedIndex = scene.ClipIndex + 1;
                SetClip(scene.ClipIndex);
            }
            filling = false;
        }

        void SetClip(int i)
        {
            scene.ClipIndex = i;
            scene.Frame = 0;
            time.Maximum = Math.Max(1, ((scene.Clip?.Frames ?? 1) - 1) * 10);
            time.Value = 0;
            Moved();
            Playing(i >= 0);
        }

        void Playing(bool on)
        {
            playing = on;
            play.Text = on ? "Pause" : "Play";
            if (on) { clock.Restart(); timer.Start(); } else timer.Stop();
        }

        void Tick()
        {
            if (scene?.Clip == null) { Playing(false); return; }
            double dt = Math.Min(0.1, clock.Elapsed.TotalSeconds), rate = new[] { 0.25, 0.5, 1, 2 }[speed.SelectedIndex];
            clock.Restart();
            scene.Frame = (scene.Frame + dt * 30 * rate) % Math.Max(1, scene.Clip.Frames - 1);
            time.Value = Math.Min(time.Maximum, (int)(scene.Frame * 10));
            Moved();
        }

        void Moved()
        {
            if (scene == null) return;
            scene.Update();
            frameLabel.Text = scene.Clip == null ? "" : $"{(int)scene.Frame + 1} / {scene.Clip.Frames}";
            view.Invalidate();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys k)
        {
            if (k == Keys.Space && !(ActiveControl is TextBox) && player.Visible && scene?.Clip != null) { Playing(!playing); return true; }
            return base.ProcessCmdKey(ref msg, k);
        }

        // ------------------------------------------------------------------ textures

        class SlotItem { public int Slot, Number; public override string ToString() => Slot < 0 ? "Ground" : $"Palette slot {Slot}" + (Number != 0 ? $", sheet {Number}" : ""); }

        void FillSlots()
        {
            filling = true;
            slots.Items.Clear();
            if (scene != null) foreach (var (slot, number) in scene.UsedSlots()) slots.Items.Add(new SlotItem { Slot = slot, Number = number });
            if (slots.Items.Count > 0) slots.SelectedIndex = 0;
            filling = false;
            FillSheets();
        }

        void FillSheets()
        {
            filling = true;
            sheets.Items.Clear();
            if (scene != null && slots.SelectedItem is SlotItem k)
            {
                sheets.Items.AddRange(scene.Candidates(k.Slot).ToArray());
                sheets.SelectedItem = scene.Pick(k.Slot, k.Number);
            }
            filling = false;
            ShowSheet();
        }

        void ShowSheet()
        {
            sheetView.Picture = null;
            sheetNote.Text = scene == null ? "" : slots.Items.Count == 0 ? "The meshes in this file are not textured." : "No matching image file was found next to the model. Use another file to pick one.";
            if (!(slots.SelectedItem is SlotItem k) || !(sheets.SelectedItem is Sheet s)) return;
            try
            {
                var t = s.Get();
                sheetView.Picture = Images.ToBitmap(t.Rgba, t.W, t.H, true);
                sheetView.Marks = scene.Materials.Where(m => m.Textured && m.Slot == k.Slot && (m.W < t.W || m.H < t.H)).Select(m => { var (x, y) = m.In(t); return new Rectangle(x, y, m.W, m.H); }).Distinct().ToArray();
                sheetNote.Text = $"{t.W} x {t.H}, {t.Note}";
            }
            catch (Exception e) when (e is IOException || e is InvalidDataException || e is ArgumentException) { sheetNote.Text = e.Message; }
        }

        void OtherSheet()
        {
            if (!(slots.SelectedItem is SlotItem k)) return;
            string image = Disc.ImageOf(scene.FilePath), file = image != null ? PickOnDisc(image) : null;
            if (image != null && file == null) return;
            if (string.IsNullOrEmpty(file))
                using (var d = new OpenFileDialog { Title = "Use another image", Filter = "Game images|*.tim;*.dat;*.grp|All files|*.*", InitialDirectory = Path.GetDirectoryName(image ?? scene.FilePath) })
                {
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                    file = d.FileName;
                }
            try { scene.Choose(k.Slot, k.Number, scene.AddFile(k.Slot, file)); FillSheets(); view.Invalidate(); }
            catch (Exception e) when (e is IOException || e is InvalidDataException || e is ArgumentException || e is IndexOutOfRangeException) { Fail("That image could not be used.", e); }
        }

        /// <summary>Choose an image file of the disc, those next to the model first. Null = cancelled, "" = look on the drive instead.</summary>
        string PickOnDisc(string image)
        {
            var found = new List<Entry>();
            Scan(image, image, found, 0);
            string here = Path.GetDirectoryName(scene.FilePath);
            var l = found.Where(x => x.Kind == Finder.FileKind.Image).OrderBy(x => Path.GetDirectoryName(x.Path).Equals(here, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ToList();
            using (var f = new Form { Text = "Use another image", Font = Font, ClientSize = new Size(420 * DeviceDpi / 96, 440 * DeviceDpi / 96), StartPosition = FormStartPosition.CenterParent, ShowIcon = false, ShowInTaskbar = false, MinimizeBox = false, MaximizeBox = false })
            {
                var list = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
                list.Items.AddRange(l.Select(x => (object)x.Rel).ToArray());
                if (l.Count > 0) list.SelectedIndex = 0;
                var use = new Button { Text = "Use", DialogResult = DialogResult.OK, AutoSize = true, Enabled = l.Count > 0 };
                var other = new Button { Text = "File on the drive...", DialogResult = DialogResult.Retry, AutoSize = true };
                var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
                var row = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(4) };
                row.Controls.AddRange(new Control[] { cancel, other, use });
                list.DoubleClick += (s, e) => { if (list.SelectedIndex >= 0) f.DialogResult = DialogResult.OK; };
                f.Controls.Add(list);
                f.Controls.Add(row);
                f.AcceptButton = use;
                f.CancelButton = cancel;
                var r = f.ShowDialog(this);
                return r == DialogResult.Retry ? "" : r == DialogResult.OK && list.SelectedIndex >= 0 ? l[list.SelectedIndex].Path : null;
            }
        }

        string AskPng(string name)
        {
            using (var d = new SaveFileDialog { Filter = "PNG image|*.png", FileName = Images.SafeName(name) + ".png", InitialDirectory = Program.Get("ExportFolder", "") })
                return d.ShowDialog(this) == DialogResult.OK ? d.FileName : null;
        }

        void WritePng(string file, Texture t) { File.WriteAllBytes(file, Images.Png(t.Rgba, t.W, t.H, Images.HasAlpha(t.Rgba))); }

        void Try(string what, Action a)
        {
            try { a(); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is InvalidDataException || e is ArgumentException || e is System.Runtime.InteropServices.ExternalException) { Fail(what, e); }
        }

        void SaveSheet()
        {
            if (!(sheets.SelectedItem is Sheet s)) return;
            string f = AskPng(Path.GetFileNameWithoutExtension(s.Label));
            if (f != null) Try("The image could not be saved.", () => { WritePng(f, s.Get()); Say("Saved " + f); });
        }

        void SaveTextures()
        {
            using (var d = new FolderBrowserDialog { Description = $"Save the textures of {scene.FileName} as PNG in:", SelectedPath = Program.Get("ExportFolder", "") })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                Try("The textures could not be saved.", () =>
                {
                    var all = scene.UsedSlots().SelectMany(u => scene.Candidates(u.slot).Where(c => c == scene.Pick(u.slot, u.number) || c.Path == scene.FilePath)).Distinct().ToList();
                    foreach (var s in all) WritePng(Path.Combine(d.SelectedPath, Images.SafeName(s.Label) + ".png"), s.Get());
                    Say($"Saved {all.Count} image{(all.Count == 1 ? "" : "s")} in {d.SelectedPath}");
                });
            }
        }

        void SavePicture()
        {
            string f = AskPng(scene.Stem);
            if (f != null) Try("The picture could not be saved.", () => { using (var b = view.Snapshot()) b?.Save(f, ImageFormat.Png); Say("Saved " + f); });
        }

        void ShowImage()
        {
            int i = images.SelectedIndex;
            if (i < 0) { imageView.Picture = null; return; }
            try { var t = Texture.Parse(imageChunks[i]); imageView.Picture = Images.ToBitmap(t.Rgba, t.W, t.H, true); }
            catch (Exception e) when (e is ArgumentException || e is InvalidDataException || e is IndexOutOfRangeException) { imageView.Picture = null; Say("This image could not be decoded. " + e.Message); }
        }

        void SaveImages(bool all)
        {
            if (images.SelectedIndex < 0) return;
            string stem = Path.GetFileNameWithoutExtension(current.Path);
            if (!all)
            {
                string f = AskPng(imageChunks.Count > 1 ? $"{stem}_{images.SelectedIndex + 1:000}" : stem);
                if (f != null) Try("The image could not be saved.", () => { WritePng(f, Texture.Parse(imageChunks[images.SelectedIndex])); Say("Saved " + f); });
                return;
            }
            using (var d = new FolderBrowserDialog { Description = $"Save {imageChunks.Count} images in:", SelectedPath = Program.Get("ExportFolder", "") })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                Cursor = Cursors.WaitCursor;
                Try("The images could not be saved.", () =>
                {
                    for (int i = 0; i < imageChunks.Count; i++) WritePng(Path.Combine(d.SelectedPath, imageChunks.Count > 1 ? $"{stem}_{i + 1:000}.png" : stem + ".png"), Texture.Parse(imageChunks[i]));
                    Say($"Saved {imageChunks.Count} images in {d.SelectedPath}");
                });
                Cursor = Cursors.Default;
            }
        }

        // ------------------------------------------------------------------ export

        void ExportOne()
        {
            if (scene == null) return;
            using (var d = new ExportDialog(scene)) d.ShowDialog(this);
        }

        void ExportMany()
        {
            var all = entries.Where(x => (x.Kind == Finder.FileKind.Model || x.Kind == Finder.FileKind.Terrain) && (kinds.SelectedIndex > 1 || Matches(x.Kind)))
                .Where(x => x.Rel.IndexOf(filter.Text.Trim(), StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            var n = files.SelectedNode;
            if (n?.Tag is Entry) n = n.Parent;
            using (var d = new ExportDialog(n?.Text ?? "", n == null ? new List<Entry>() : Models(n), all)) d.ShowDialog(this);
        }
    }

    /// <summary>Image shown to fit on a checkerboard, with optional marked rectangles.</summary>
    class PictureView : Control
    {
        Bitmap picture;
        public Rectangle[] Marks = new Rectangle[0];
        static readonly TextureBrush Board = MakeBoard();
        static TextureBrush MakeBoard()
        {
            var b = new Bitmap(16, 16);
            using (var g = Graphics.FromImage(b)) { g.Clear(Color.FromArgb(205, 205, 205)); g.FillRectangle(Brushes.Gainsboro, 0, 0, 8, 8); g.FillRectangle(Brushes.Gainsboro, 8, 8, 8, 8); }
            return new TextureBrush(b);
        }
        public PictureView() { SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); BackColor = SystemColors.Window; }
        public Bitmap Picture { set { picture?.Dispose(); picture = value; Marks = new Rectangle[0]; Invalidate(); } }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            if (picture == null || Width < 10 || Height < 10) return;
            float k = Math.Min((Width - 12f) / picture.Width, (Height - 12f) / picture.Height);
            if (k > 1) k = Math.Min(4, (float)Math.Floor(k));
            var r = new RectangleF(6, 6, picture.Width * k, picture.Height * k);
            g.FillRectangle(Board, r);
            g.InterpolationMode = k >= 1 ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(picture, r);
            using (var p = new Pen(Color.OrangeRed)) foreach (var m in Marks) g.DrawRectangle(p, r.X + m.X * k, r.Y + m.Y * k, m.Width * k, m.Height * k);
        }
        protected override void Dispose(bool d) { if (d) picture?.Dispose(); base.Dispose(d); }
    }

    /// <summary>Export settings, progress and result for one model or a whole list.</summary>
    class ExportDialog : Form
    {
        readonly Scene scene;
        readonly List<Entry> folder, all;
        readonly TextBox target = new TextBox { Dock = DockStyle.Fill };
        readonly RadioButton useFolder = new RadioButton { AutoSize = true }, useAll = new RadioButton { AutoSize = true };
        readonly CheckBox anims = Box("Animations: recorded motions and moving parts", "Anims", true), embed = Box("Also store the textures inside the FBX", "Embed", true),
            flames = Box("Afterburner flames", "Flames", false), collision = Box("Collision meshes", "Collision", false), broken = Box("Destroyed state instead of the intact model", null, false),
            pose = Box("Start from the pose set in the Motion tab", null, false), visible = Box("Only parts that are ticked in the Parts tab", null, false);
        readonly ProgressBar bar = new ProgressBar { Dock = DockStyle.Fill };
        readonly TextBox log = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, BackColor = SystemColors.Window };
        readonly Button go = new Button { Text = "Export", AutoSize = true }, close = new Button { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel }, show = new Button { Text = "Open output folder", AutoSize = true, Enabled = false };
        readonly TableLayoutPanel t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Padding = new Padding(10) };
        volatile bool stop;
        bool busy;
        string output;

        static CheckBox Box(string text, string key, bool on) => new CheckBox { Text = text, AutoSize = true, Tag = key, Checked = key == null ? on : Program.Get(key, on ? "1" : "0") == "1" };

        public ExportDialog(Scene s) : this()
        {
            scene = s;
            Text = "Export FBX";
            broken.Checked = s.Destroyed;
            string dir = Program.Get("ExportFolder", "");
            target.Text = Path.Combine(dir != "" ? dir : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), s.Stem + ".fbx");
            Lay("File");
        }

        public ExportDialog(string name, List<Entry> inFolder, List<Entry> list) : this()
        {
            folder = inFolder; all = list;
            Text = "Batch export";
            useFolder.Text = $"Folder {name} ({folder.Count} files)";
            useAll.Text = $"Everything in the list ({all.Count} files)";
            useFolder.Enabled = folder.Count > 0;
            useFolder.Checked = folder.Count > 0 && folder.Count < all.Count;
            useAll.Checked = !useFolder.Checked;
            string dir = Program.Get("ExportFolder", "");
            target.Text = dir != "" ? dir : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "BitTown export");
            Lay("Output folder");
        }

        ExportDialog()
        {
            Font = SystemFonts.MessageBoxFont;
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(620, 460);
            MinimumSize = new Size(480, 420);
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = MaximizeBox = ShowInTaskbar = false;
            ShowIcon = false;
            AcceptButton = go;
            CancelButton = close;
        }

        void Lay(string caption)
        {
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            int row = 0;
            void Wide(Control c, bool fill = false) { t.RowStyles.Add(fill ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize)); t.Controls.Add(c, 0, row); t.SetColumnSpan(c, 3); row++; }
            if (all != null) { Wide(useFolder); Wide(useAll); }
            var browse = new Button { Text = "Browse...", AutoSize = true };
            browse.Click += (s, e) => Browse();
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.Controls.Add(new Label { Text = caption, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row); t.Controls.Add(target, 1, row); t.Controls.Add(browse, 2, row++);
            target.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            foreach (var c in new[] { anims, embed, flames, collision, broken }) Wide(c);
            if (scene != null) { Wide(pose); Wide(visible); }
            Wide(bar);
            Wide(log, true);
            var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Margin = new Padding(0) };
            buttons.Controls.AddRange(new Control[] { close, go, show });
            Wide(buttons);
            Controls.Add(t);
            go.Click += (s, e) => Run();
            show.Click += (s, e) => Process.Start("explorer.exe", scene != null && File.Exists(output) ? $"/select,\"{output}\"" : $"\"{output}\"");
            log.Text = "Textures are saved as PNG in a folder next to each FBX file.";
        }

        void Browse()
        {
            if (scene != null)
                using (var d = new SaveFileDialog { Filter = "FBX file|*.fbx", FileName = Path.GetFileName(target.Text), InitialDirectory = SafeDir(target.Text), OverwritePrompt = false })
                { if (d.ShowDialog(this) == DialogResult.OK) target.Text = d.FileName; }
            else
                using (var d = new FolderBrowserDialog { Description = "Folder for the exported models", SelectedPath = target.Text })
                    if (d.ShowDialog(this) == DialogResult.OK) target.Text = d.SelectedPath;
        }
        static string SafeDir(string p) { try { return Path.GetDirectoryName(p); } catch (ArgumentException) { return ""; } }

        ExportOptions Options() => new ExportOptions { Animations = anims.Checked, Embed = embed.Checked, Flames = flames.Checked, Collision = collision.Checked, Destroyed = broken.Checked, KeepPose = scene != null && pose.Checked, VisibleOnly = scene != null && visible.Checked };

        async void Run()
        {
            if (busy) { stop = true; go.Enabled = false; return; }
            try { output = Path.GetFullPath(target.Text.Trim()); }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException) { MessageBox.Show(this, "The output path is not valid.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            if (scene != null && !output.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase)) output += ".fbx";
            if (scene != null && File.Exists(output) && MessageBox.Show(this, $"{Path.GetFileName(output)} already exists. Replace it?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            var o = Options();
            foreach (var c in new[] { anims, embed, flames, collision }) Program.Set((string)c.Tag, c.Checked ? "1" : "0");
            Program.Set("ExportFolder", scene != null ? Path.GetDirectoryName(output) : output);
            busy = true; stop = false;
            go.Text = scene != null ? "Export" : "Stop";
            go.Enabled = scene == null;
            close.Enabled = false;
            log.Clear();
            var jobs = scene != null ? null : useFolder.Checked ? folder : all;
            bar.Maximum = jobs?.Count ?? 1;
            bar.Value = 0;
            var say = new Progress<(int done, string text)>(p => { bar.Value = Math.Min(bar.Maximum, p.done); if (p.text != null) log.AppendText(p.text + "\r\n"); });
            await Task.Run(() =>
            {
                var r = (IProgress<(int, string)>)say;
                if (scene != null) { r.Report((1, One(scene, output, o))); return; }
                int good = 0, i = 0;
                var targets = Targets(jobs);
                foreach (var j in jobs)
                {
                    if (stop) { r.Report((i, "Stopped.")); break; }
                    string text = Batch(j, targets[j], output, o, out bool ok);
                    if (ok) good++;
                    r.Report((++i, text));
                }
                r.Report((i, $"Finished: {good} of {jobs.Count} files exported to {output}"));
            });
            busy = false;
            go.Text = "Export";
            go.Enabled = close.Enabled = true;
            show.Enabled = Directory.Exists(scene != null ? Path.GetDirectoryName(output) : output);
        }

        static string One(Scene s, string file, ExportOptions o)
        {
            try
            {
                var r = FbxExporter.Export(s, file, o);
                return $"{Path.GetFileName(file)}: {r.Meshes} part{(r.Meshes == 1 ? "" : "s")}, {r.Triangles:N0} triangles, {r.Images.Count} texture{(r.Images.Count == 1 ? "" : "s")}, {r.Clips} animation{(r.Clips == 1 ? "" : "s")}" + string.Concat(r.Notes.Select(n => "\r\n   Note: " + n));
            }
            catch (Exception e) when (!(e is OutOfMemoryException)) { return $"{Path.GetFileName(file)} was not exported. {e.Message}"; }
        }

        /// <summary>Output names below the target folder. Files that differ only in extension must not overwrite each other.</summary>
        public static Dictionary<Entry, string> Targets(IEnumerable<Entry> jobs)
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var r = new Dictionary<Entry, string>();
            bool several = jobs.Select(x => x.Root).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any();
            foreach (var j in jobs)
            {
                string stem = Path.ChangeExtension(j.Rel, null);
                if (several && j.Root != null && Disc.Open(j.Root) != null)                     // the games share file names: one folder per disc
                    stem = Path.Combine(Path.GetFileNameWithoutExtension(j.Root).TrimEnd('.', ' '), stem);
                string n = stem;
                if (!used.Add(n)) n = stem + "_" + Path.GetExtension(j.Rel).TrimStart('.');
                for (int i = 2; n != stem && !used.Add(n); i++) n = stem + "_" + i;
                r[j] = n + ".fbx";
            }
            return r;
        }

        public static string Batch(Entry j, string target, string root, ExportOptions o, out bool ok)
        {
            ok = false;
            try
            {
                var s = Scene.Open(j.Path);
                if (s.Sets.Count == 0 || s.Nodes.All(n => s.MeshOf(n, o.Destroyed) == null)) return $"{j.Rel}: skipped, no meshes";
                string text = One(s, Path.Combine(root, target), o);
                ok = !text.Contains("was not exported");
                return text;
            }
            catch (Exception e) when (!(e is OutOfMemoryException)) { return $"{j.Rel} could not be opened. {e.Message}"; }
        }

        protected override void OnFormClosing(FormClosingEventArgs e) { if (busy) { e.Cancel = true; stop = true; } base.OnFormClosing(e); }
    }
}
