using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("BIT TOWN Model Viewer")]
[assembly: AssemblyDescription("Models, textures and motion of Lethal Skies, Lethal Skies II and Space War Attack")]
[assembly: AssemblyVersion("2.1.0.0")]
[assembly: AssemblyFileVersion("2.1.0.0")]

namespace BitTown
{
    static class Program
    {
        public const string Title = "BIT TOWN Model Viewer";
        const string Key = @"Software\BitTownViewer";

        public static string Get(string name, string or)
        {
            try { using (var k = Registry.CurrentUser.OpenSubKey(Key)) return k?.GetValue(name) as string ?? or; }
            catch (Exception e) when (e is System.Security.SecurityException || e is IOException || e is UnauthorizedAccessException) { return or; }
        }
        public static void Set(string name, string value)
        {
            try { using (var k = Registry.CurrentUser.CreateSubKey(Key)) k.SetValue(name, value); }
            catch (Exception e) when (e is System.Security.SecurityException || e is IOException || e is UnauthorizedAccessException) { }
        }

        [DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);

        [STAThread]
        static int Main(string[] a)
        {
            CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            if (a.Length > 0 && a[0].StartsWith("--")) return CommandLine(a);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => MessageBox.Show(e.Exception.Message + "\r\n\r\n" + e.Exception.StackTrace, Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            Application.Run(new MainForm(a));
            return 0;
        }

        static int CommandLine(string[] a)
        {
            AttachConsole(-1);
            var jobs = new List<Entry>();
            string root = null;
            if (a.Length == 3 && a[0] == "--export" && GameFile.Exists(Path.GetFullPath(a[1])))
            {
                string p = Path.GetFullPath(a[1]), o = Path.GetFullPath(a[2]);
                root = Path.GetDirectoryName(o);
                jobs.Add(new Entry { Path = p, Rel = Path.GetFileName(o) });
            }
            else if (a.Length == 3 && a[0] == "--batch" && GameFile.DirExists(Disc.FromCue(Path.GetFullPath(a[1]))))
            {
                string d = Disc.FromCue(Path.GetFullPath(a[1])).TrimEnd('\\');
                root = Path.GetFullPath(a[2]);
                MainForm.Scan(d, d, jobs, 0);
                jobs.RemoveAll(j => j.Kind != Finder.FileKind.Model && j.Kind != Finder.FileKind.Terrain);
            }
            else
            {
                Console.WriteLine("\r\nBitTownViewer.exe --export <model file> <output.fbx>\r\nBitTownViewer.exe --batch <folder or disc image> <output folder>\r\n\r\nA file on a disc image: \"game.iso\\DATA\\model.dat\"");
                return 2;
            }
            int bad = 0;
            var targets = ExportDialog.Targets(jobs);
            foreach (var j in jobs)
            {
                Console.WriteLine(ExportDialog.Batch(j, targets[j], root, new ExportOptions(), out bool ok));
                if (!ok) bad++;
            }
            return bad == 0 ? 0 : 1;
        }
    }
}
