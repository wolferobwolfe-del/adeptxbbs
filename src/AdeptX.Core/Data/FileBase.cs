// AdeptXBBS for Windows - (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software.
// File system: Files\File.Data (ADPFILESYS records), File.Paths and File.Descriptions string heaps.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AdeptX.Config;
using AdeptX.Util;

namespace AdeptX.Data
{
    public class FileEntry
    {
        public int Index;
        public string Name = "", Uploader = "", Password = "", Dir = "", Description = "";
        public uint Size, SecLevel, Flags;
        public int Area, TimesDl, Group, Age, Cost;
        public DateTime Date;
        public const uint FlagDeleted = 0x1, FlagUnlisted = 0x2, FlagNoDl = 0x4;
        public bool Deleted => (Flags & FlagDeleted) != 0;
        public string FullPath => Path.Combine(Dir ?? "", Name);
    }

    public class FileBase
    {
        readonly AdeptConfig cfg;
        readonly StructLayout L;
        readonly object sync = new object();
        List<FileEntry> cache;
        string DataFile => Path.Combine(cfg.FilesDir, "File.Data");
        string PathsFile => Path.Combine(cfg.FilesDir, "File.Paths");
        string DescFile => Path.Combine(cfg.FilesDir, "File.Descriptions");

        public FileBase(AdeptConfig c)
        {
            cfg = c;
            L = new StructLayout(c.PackedStructs).Chars("Name", 31).U32("Size").Chars("User", 20).Chars("Password", 13)
                .U32("Path").U32("SecLevel").U32("Area").U32("Flags").U32("Desc").U32("TimesDL").U16("Group").U16("Age")
                .U16("Cost").U16("Date");
            Directory.CreateDirectory(c.FilesDir);
        }

        static DateTime FromFDate(ushort d)
        {
            int day = d & 0x1F, mon = (d >> 5) & 0xF, yr = 1980 + (d >> 9);
            try { return new DateTime(yr, Math.Max(1, mon), Math.Max(1, day)); } catch { return DateTime.MinValue; }
        }
        static ushort ToFDate(DateTime t) => t.Year < 1980 ? (ushort)0 : (ushort)(((t.Year - 1980) << 9) | (t.Month << 5) | t.Day);

        static string ReadHeap(FileStream fs, uint off)
        {
            if (fs == null || off >= fs.Length) return "";
            fs.Seek(off, SeekOrigin.Begin);
            var ms = new MemoryStream(); int b;
            while ((b = fs.ReadByte()) > 0) ms.WriteByte((byte)b);
            return Cp437.GetString(ms.ToArray());
        }
        static uint AppendHeap(string file, string s)
        {
            using (var fs = new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                fs.Seek(0, SeekOrigin.End);
                if (fs.Length == 0) fs.WriteByte(0); // offset 0 means "none"
                uint off = (uint)fs.Position;
                var b = Cp437.GetBytes(s ?? ""); fs.Write(b, 0, b.Length); fs.WriteByte(0);
                return off;
            }
        }

        public List<FileEntry> All()
        {
            lock (sync)
            {
                if (cache != null) return cache;
                var list = new List<FileEntry>();
                if (File.Exists(DataFile))
                {
                    var data = File.ReadAllBytes(DataFile);
                    FileStream pf = File.Exists(PathsFile) ? new FileStream(PathsFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite) : null;
                    FileStream df = File.Exists(DescFile) ? new FileStream(DescFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite) : null;
                    try
                    {
                        for (int i = 0; i + L.Size <= data.Length; i += L.Size)
                        {
                            var b = new byte[L.Size]; Buffer.BlockCopy(data, i, b, 0, L.Size);
                            var r = new Rec(L, b);
                            list.Add(new FileEntry
                            {
                                Index = i / L.Size, Name = r.S("Name"), Size = r.U("Size"), Uploader = r.S("User"), Password = r.S("Password"),
                                Dir = r.U("Path") != 0 ? ReadHeap(pf, r.U("Path")) : "", SecLevel = r.U("SecLevel"), Area = (int)r.U("Area"),
                                Flags = r.U("Flags"), Description = r.U("Desc") != 0 ? ReadHeap(df, r.U("Desc")) : "", TimesDl = r.I("TimesDL"),
                                Group = r.I("Group"), Age = r.I("Age"), Cost = r.I("Cost"), Date = FromFDate((ushort)r.U("Date"))
                            });
                        }
                    }
                    finally { pf?.Dispose(); df?.Dispose(); }
                }
                cache = list;
                return list;
            }
        }

        public List<FileEntry> InArea(FileArea a)
        {
            var list = All().Where(f => f.Area == a.Number && !f.Deleted).ToList();
            // Files present on disk (DLPATH) but not in File.Data are listed too, using FILES.BBS descriptions.
            if (!string.IsNullOrEmpty(a.DlPath))
            {
                var dir = PathFix.Resolve(cfg.Root, a.DlPath);
                if (Directory.Exists(dir))
                {
                    var known = new HashSet<string>(list.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
                    var descs = a.Is(FileAreaFlags.NoFilesBbs) ? new Dictionary<string, string>() : ReadFilesBbs(dir);
                    foreach (var f in Directory.GetFiles(dir))
                    {
                        var n = Path.GetFileName(f);
                        if (known.Contains(n) || Str.Eq(n, "FILES.BBS") || Str.Eq(n, "FILES.BAK") || n.StartsWith(".")) continue;
                        var fi = new FileInfo(f);
                        list.Add(new FileEntry { Index = -1, Name = n, Dir = dir, Size = (uint)Math.Min(uint.MaxValue, fi.Length), Area = a.Number, Date = fi.LastWriteTime, Description = descs.TryGetValue(n, out var d) ? d : "" });
                    }
                }
            }
            return list;
        }

        public static Dictionary<string, string> ReadFilesBbs(string dir)
        {
            var r = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var fb = Path.Combine(dir, "FILES.BBS");
            if (!File.Exists(fb)) fb = Directory.GetFiles(dir, "*", SearchOption.TopDirectoryOnly).FirstOrDefault(f => Str.Eq(Path.GetFileName(f), "files.bbs"));
            if (fb == null || !File.Exists(fb)) return r;
            string last = null;
            foreach (var line in File.ReadAllLines(fb, Cp437.Enc))
            {
                if (line.Length == 0) continue;
                if (char.IsWhiteSpace(line[0]) || line[0] == '|' || line[0] == '+')
                {
                    if (last != null) r[last] += "\r\n" + line.Trim().TrimStart('|', '+').Trim();
                    continue;
                }
                var t = line.Trim();
                int sp = t.IndexOfAny(new[] { ' ', '\t' });
                var name = sp < 0 ? t : t.Substring(0, sp);
                var desc = sp < 0 ? "" : t.Substring(sp).Trim();
                r[name] = desc; last = name;
            }
            return r;
        }

        public FileEntry Add(FileArea a, string fullPath, string uploader, string description)
        {
            lock (sync)
            {
                var fi = new FileInfo(fullPath);
                var e = new FileEntry
                {
                    Name = fi.Name, Size = (uint)Math.Min(uint.MaxValue, fi.Length), Uploader = uploader ?? "", Dir = fi.DirectoryName,
                    Area = a.Number, Description = description ?? "", Date = fi.LastWriteTime
                };
                var r = new Rec(L);
                r.S("Name", e.Name); r.U("Size", e.Size); r.S("User", e.Uploader); r.S("Password", "");
                r.U("Path", AppendHeap(PathsFile, e.Dir)); r.U("Area", e.Area); r.U("Desc", AppendHeap(DescFile, e.Description));
                r.U("Date", ToFDate(e.Date));
                using (var fs = new FileStream(DataFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite))
                {
                    long n = fs.Length / L.Size; e.Index = (int)n;
                    fs.Seek(n * L.Size, SeekOrigin.Begin); fs.Write(r.B, 0, r.B.Length);
                }
                cache = null;
                // keep FILES.BBS in sync for other tools
                try { if (!a.Is(FileAreaFlags.NoFilesBbs)) File.AppendAllText(Path.Combine(e.Dir, "FILES.BBS"), $"{e.Name,-12} {e.Description.Replace("\r\n", " ")}\r\n", Cp437.Enc); } catch { }
                return e;
            }
        }

        public void CountDownload(FileEntry e)
        {
            if (e.Index < 0) return;
            lock (sync)
            {
                using (var fs = new FileStream(DataFile, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
                {
                    var b = new byte[L.Size]; fs.Seek((long)e.Index * L.Size, SeekOrigin.Begin); fs.Read(b, 0, b.Length);
                    var r = new Rec(L, b); r.U("TimesDL", r.I("TimesDL") + 1);
                    fs.Seek((long)e.Index * L.Size, SeekOrigin.Begin); fs.Write(b, 0, b.Length);
                }
                cache = null;
            }
        }

        /// <summary>BFSMake equivalent: import FILES.BBS + disk files of each area into File.Data.</summary>
        public int ImportAreas(IEnumerable<FileArea> areas)
        {
            int n = 0;
            foreach (var a in areas)
            {
                var dir = PathFix.Resolve(cfg.Root, a.DlPath);
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
                var known = new HashSet<string>(All().Where(f => f.Area == a.Number).Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
                var descs = ReadFilesBbs(dir);
                foreach (var f in Directory.GetFiles(dir))
                {
                    var name = Path.GetFileName(f);
                    if (known.Contains(name) || Str.Eq(name, "FILES.BBS") || Str.Eq(name, "FILES.BAK")) continue;
                    lock (sync)
                    {
                        var fi = new FileInfo(f);
                        var r = new Rec(L);
                        r.S("Name", name); r.U("Size", (uint)Math.Min(uint.MaxValue, fi.Length)); r.S("User", "Sysop");
                        r.U("Path", AppendHeap(PathsFile, fi.DirectoryName)); r.U("Area", a.Number);
                        r.U("Desc", AppendHeap(DescFile, descs.TryGetValue(name, out var d) ? d : "")); r.U("Date", ToFDate(fi.LastWriteTime));
                        using (var fs = new FileStream(DataFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite))
                        { fs.Seek(0, SeekOrigin.End); fs.Write(r.B, 0, r.B.Length); }
                        cache = null;
                    }
                    n++;
                }
            }
            return n;
        }
    }
}
