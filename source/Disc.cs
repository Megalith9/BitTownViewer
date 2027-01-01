// Disc images: .iso, and the raw .bin / .img of a CD. They are read in place, nothing is unpacked to the drive.
// A file on a disc has a path like "D:\Games\Lethal Skies II.iso\DATA\BIT\AIRCRAFT\F16C.DAT": the image acts as a folder.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace BitTown
{
    /// <summary>The file table (ISO 9660) of one image.</summary>
    class Disc
    {
        const int Sector = 2048;

        class Item
        {
            public string Name;
            public bool Dir;
            public long Start, Size;                    // first sector, bytes
            public readonly List<Item> Kids = new List<Item>();
        }

        public readonly string Image;
        int raw, head;                                  // bytes per stored sector, bytes before its data
        readonly Dictionary<string, Item> items = new Dictionary<string, Item>(StringComparer.OrdinalIgnoreCase);

        Disc(string image) { Image = image; }

        // ---- finding images

        static readonly Dictionary<string, (long size, DateTime time, Disc disc)> known = new Dictionary<string, (long, DateTime, Disc)>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The disc in an image file, or null when the file is something else or cannot be read.</summary>
        public static Disc Open(string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext != ".iso" && ext != ".bin" && ext != ".img") return null;
            try
            {
                var f = new FileInfo(path);
                if (!f.Exists) return null;
                lock (known)
                {
                    if (known.TryGetValue(path, out var k) && k.size == f.Length && k.time == f.LastWriteTimeUtc) return k.disc;
                    var d = new Disc(path);
                    if (!d.Read()) d = null;
                    known[path] = (f.Length, f.LastWriteTimeUtc, d);
                    return d;
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is NotSupportedException) { return null; }
        }

        /// <summary>Splits a path into the disc and the path on it. False for ordinary files and folders.</summary>
        public static bool Split(string path, out Disc disc, out string inner)
        {
            disc = null;
            inner = "";
            for (int i = path.IndexOf('\\'); ; i = path.IndexOf('\\', i + 1))
            {
                disc = Open(i < 0 ? path : path.Substring(0, i));
                if (disc != null) { inner = i < 0 ? "" : path.Substring(i).Trim('\\'); return true; }
                if (i < 0) return false;
            }
        }

        /// <summary>The image file that a path points into, or null.</summary>
        public static string ImageOf(string path) => Split(path, out var d, out _) ? d.Image : null;

        /// <summary>A .cue sheet stands for the .bin next to it.</summary>
        public static string FromCue(string path)
        {
            if (Path.GetExtension(path).ToLowerInvariant() != ".cue" || !File.Exists(path)) return path;
            try
            {
                var m = Regex.Match(File.ReadAllText(path), "^\\s*FILE\\s+\"?(.+?)\"?\\s+BINARY", RegexOptions.IgnoreCase | RegexOptions.Multiline);
                if (!m.Success) return path;
                string bin = Path.Combine(Path.GetDirectoryName(path), Path.GetFileName(m.Groups[1].Value));
                return File.Exists(bin) ? bin : path;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException) { return path; }
        }

        /// <summary>A disc of one of the three games: they all keep AIRCRAFT and MAPDATA side by side.</summary>
        public bool IsGame => items.Values.Any(x => x.Dir && new[] { "AIRCRAFT", "MAPDATA" }.All(n => x.Kids.Any(k => k.Dir && k.Name.Equals(n, StringComparison.OrdinalIgnoreCase))));

        // ---- reading the table

        FileStream Raw() => new FileStream(Image, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536);

        bool Read()
        {
            using (var f = Raw())
            {
                var b = new byte[Sector];
                foreach (var (r, h) in new[] { (2048, 0), (2352, 24), (2352, 16) })         // plain, raw mode 2, raw mode 1
                {
                    if (f.Length < 17L * r) continue;
                    f.Position = 16L * r + h;
                    if (f.Read(b, 0, Sector) < Sector || b[0] != 1 || !Bin.Tag(b, 1, "CD001")) continue;
                    raw = r; head = h;
                    var root = new Item { Name = "", Dir = true, Start = Bin.U32(b, 156 + 2), Size = Bin.U32(b, 156 + 10) };
                    items[""] = root;
                    Walk(f, root, "", 0, new HashSet<long>());
                    return true;
                }
            }
            return false;
        }

        void Walk(FileStream f, Item dir, string path, int depth, HashSet<long> seen)
        {
            if (depth > 16 || dir.Size > 1 << 24 || !seen.Add(dir.Start)) return;
            var b = new byte[dir.Size];
            using (var s = new Extent(f, this, dir.Start, dir.Size)) s.Read(b, 0, b.Length);
            for (int p = 0; p + 34 <= b.Length;)
            {
                int n = b[p], len = b[p + 32];
                if (n == 0) { p = (p / Sector + 1) * Sector; continue; }                    // records do not cross sectors
                if (n < 34 || p + n > b.Length || 33 + len > n) break;
                string name = Encoding.GetEncoding(28591).GetString(b, p + 33, len);
                var x = new Item { Dir = (b[p + 25] & 2) != 0, Start = Bin.U32(b, p + 2), Size = Bin.U32(b, p + 10) };
                p += n;
                int version = name.IndexOf(';');
                x.Name = name = (version < 0 ? name : name.Substring(0, version)).TrimEnd('.', ' ');
                if (name == "" || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) continue;     // also the entries for "." and ".."
                string full = path == "" ? name : path + "\\" + name;
                if (items.ContainsKey(full)) continue;
                items[full] = x;
                dir.Kids.Add(x);
                if (x.Dir) Walk(f, x, full, depth + 1, seen);
            }
        }

        // ---- files

        public bool Has(string inner, bool dir) => items.TryGetValue(inner, out var x) && x.Dir == dir;

        public string[] List(string inner, bool dirs)
        {
            if (!items.TryGetValue(inner, out var x) || !x.Dir) throw new DirectoryNotFoundException($"{inner} is not on the disc.");
            return x.Kids.Where(k => k.Dir == dirs).Select(k => Path.Combine(Image, inner, k.Name)).ToArray();
        }

        public Stream OpenRead(string inner)
        {
            if (!items.TryGetValue(inner, out var x) || x.Dir) throw new FileNotFoundException($"{inner} is not on the disc.");
            return new Extent(Raw(), this, x.Start, x.Size) { Owns = true };
        }

        /// <summary>One file of the disc as a stream.</summary>
        class Extent : Stream
        {
            readonly FileStream f;
            readonly Disc d;
            readonly long start, size;
            long at;
            public bool Owns;
            public Extent(FileStream f, Disc d, long start, long size) { this.f = f; this.d = d; this.start = start; this.size = size; }

            public override int Read(byte[] b, int off, int n)
            {
                int done = 0;
                n = (int)Math.Max(0, Math.Min(n, size - at));
                while (done < n)
                {
                    int skip = (int)(at % Sector), take = d.raw == Sector ? n - done : Math.Min(n - done, Sector - skip);
                    f.Position = (start + at / Sector) * d.raw + d.head + skip;
                    int got = f.Read(b, off + done, take);
                    if (got == 0) throw new EndOfStreamException("The disc image is incomplete.");
                    done += got; at += got;
                }
                return done;
            }
            public override bool CanRead => true;
            public override bool CanSeek => true;
            public override bool CanWrite => false;
            public override long Length => size;
            public override long Position { get => at; set => at = value; }
            public override long Seek(long o, SeekOrigin from) => at = o + (from == SeekOrigin.Begin ? 0 : from == SeekOrigin.Current ? at : size);
            public override void Flush() { }
            public override void SetLength(long v) => throw new NotSupportedException();
            public override void Write(byte[] b, int off, int n) => throw new NotSupportedException();
            protected override void Dispose(bool all) { if (all && Owns) f.Dispose(); base.Dispose(all); }
        }
    }

    /// <summary>Game files, in a folder or on a disc image.</summary>
    static class GameFile
    {
        public static bool Exists(string p) => Disc.Split(p, out var d, out var s) ? d.Has(s, false) : File.Exists(p);
        public static bool DirExists(string p) => Disc.Split(p, out var d, out var s) ? d.Has(s, true) : Directory.Exists(p);
        public static string[] Files(string p) => Disc.Split(p, out var d, out var s) ? d.List(s, false) : Directory.GetFiles(p);
        public static string[] Dirs(string p) => Disc.Split(p, out var d, out var s) ? d.List(s, true) : Directory.GetDirectories(p);
        public static Stream OpenRead(string p) => Disc.Split(p, out var d, out var s) ? d.OpenRead(s) : File.OpenRead(p);
        public static byte[] ReadAllBytes(string p)
        {
            if (!Disc.Split(p, out var d, out var s)) return File.ReadAllBytes(p);
            using (var f = d.OpenRead(s))
            {
                if (f.Length > new FileInfo(d.Image).Length) throw new EndOfStreamException("The disc image is incomplete.");
                var b = new byte[f.Length];
                f.Read(b, 0, b.Length);
                return b;
            }
        }
    }
}
