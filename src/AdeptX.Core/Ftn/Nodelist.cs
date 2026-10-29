// AdeptXBBS for Windows - (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software.
// Built-in nodelist compiler (FTS-5000 nodelist + FTS-5000 nodediff, FTS-5001 flags incl. IBN/INA/IP).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using AdeptX.Util;

namespace AdeptX.Ftn
{
    public enum NodeStatus : byte { Normal = 0, Zone, Region, Host, Hub, Pvt, Hold, Down, Point }

    public class NodeEntry
    {
        public FtnAddress Address;
        public NodeStatus Status;
        public string Name = "", Location = "", Sysop = "", Phone = "", Flags = "";
        public int Baud;
        public ushort Region, Hub;
        public string Domain = "";

        public IEnumerable<string> FlagList => Flags.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
        public string Flag(string name)
        {
            foreach (var f in FlagList)
            {
                if (Str.Eq(f, name)) return "";
                if (f.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase)) return f.Substring(name.Length + 1);
            }
            return null;
        }
        public bool HasFlag(string name) => Flag(name) != null;
        public bool IsBinkp => HasFlag("IBN");

        /// <summary>Candidate binkp endpoints (host, port) derived from IBN/INA/IP flags and the system name.</summary>
        public List<(string host, int port)> BinkpHosts(string dnsSuffix = null)
        {
            var r = new List<(string, int)>();
            int defPort = 24554;
            var hosts = new List<string>();
            foreach (var f in FlagList)
            {
                if (f.StartsWith("INA:", StringComparison.OrdinalIgnoreCase)) hosts.Add(f.Substring(4));
                else if (f.StartsWith("IP:", StringComparison.OrdinalIgnoreCase)) hosts.Add(f.Substring(3));
                else if (f.StartsWith("IPV6:", StringComparison.OrdinalIgnoreCase) || f.StartsWith("INA6:", StringComparison.OrdinalIgnoreCase)) hosts.Add("[" + f.Substring(f.IndexOf(':') + 1) + "]");
            }
            if (hosts.Count == 0 && Name.Contains(".") && !Name.Contains(" ")) hosts.Add(Name);
            foreach (var f in FlagList)
            {
                if (!f.StartsWith("IBN", StringComparison.OrdinalIgnoreCase)) continue;
                if (f.Length == 3) { foreach (var h in hosts) r.Add(SplitInaHost(h, defPort)); continue; }
                var v = f.Substring(4);
                if (int.TryParse(v, out int p)) { foreach (var h in hosts) r.Add((SplitInaHost(h, p).Item1, p)); }
                else r.Add(Net.SplitHostPort(v, defPort));
            }
            if (r.Count == 0 && IsBinkp && hosts.Count == 0 && !string.IsNullOrEmpty(dnsSuffix) && Address != null)
                r.Add(($"f{Address.Node}.n{Address.Net}.z{Address.Zone}.{dnsSuffix}", defPort));
            return r.Distinct().ToList();
        }
        static (string, int) SplitInaHost(string h, int port) => Net.SplitHostPort(h, port);

        public override string ToString() => $"{Address} {Status} {Name}, {Location} ({Sysop}) {Flags}";
    }

    public class Nodelist
    {
        public readonly Dictionary<FtnAddress, NodeEntry> Nodes = new Dictionary<FtnAddress, NodeEntry>();
        public List<string> SourceFiles = new List<string>();
        public DateTime Compiled;

        // ---------- parsing ----------
        public static int Parse(IEnumerable<string> lines, Nodelist into, string domain, int defaultZone = 0)
        {
            int zone = defaultZone, net = 0, region = 0, hub = 0, n = 0;
            ushort bossNode = 0; bool pointList = false;
            foreach (var raw in lines)
            {
                if (raw.Length == 0 || raw[0] == ';' || raw[0] == '\x1a') continue;
                var f = raw.TrimEnd().Split(',');
                if (f.Length < 7) continue;
                string kw = f[0].Trim();
                int num = Str.ToInt(f[1], -1);
                if (num < 0) continue;
                var e = new NodeEntry
                {
                    Name = f[2].Replace('_', ' '), Location = f[3].Replace('_', ' '), Sysop = f[4].Replace('_', ' '),
                    Phone = f[5], Baud = Str.ToInt(f[6]), Flags = f.Length > 7 ? string.Join(",", f.Skip(7)) : "", Domain = domain
                };
                switch (kw.ToUpperInvariant())
                {
                    case "ZONE": zone = num; net = num; region = 0; hub = 0; e.Status = NodeStatus.Zone; e.Address = new FtnAddress(zone, net, 0, 0, domain); pointList = false; break;
                    case "REGION": region = num; net = num; hub = 0; e.Status = NodeStatus.Region; e.Address = new FtnAddress(zone, net, 0, 0, domain); pointList = false; break;
                    case "HOST": net = num; hub = 0; e.Status = NodeStatus.Host; e.Address = new FtnAddress(zone, net, 0, 0, domain); pointList = false; break;
                    case "BOSS":
                        // Point list (FTS-5002 "Boss,1:2/3"): following Point lines belong to that node.
                        if (FtnAddress.TryParse(f[1], out var b)) { zone = b.Zone; net = b.Net; bossNode = b.Node; pointList = true; }
                        continue;
                    case "POINT":
                        e.Status = NodeStatus.Point; e.Address = new FtnAddress(zone, net, pointList ? bossNode : 0, num, domain); break;
                    case "HUB": hub = num; e.Status = NodeStatus.Hub; e.Address = new FtnAddress(zone, net, num, 0, domain); bossNode = (ushort)num; break;
                    case "PVT": e.Status = NodeStatus.Pvt; e.Address = new FtnAddress(zone, net, num, 0, domain); bossNode = (ushort)num; break;
                    case "HOLD": e.Status = NodeStatus.Hold; e.Address = new FtnAddress(zone, net, num, 0, domain); bossNode = (ushort)num; break;
                    case "DOWN": e.Status = NodeStatus.Down; e.Address = new FtnAddress(zone, net, num, 0, domain); bossNode = (ushort)num; break;
                    case "":
                        e.Status = NodeStatus.Normal; e.Address = new FtnAddress(zone, net, num, 0, domain); bossNode = (ushort)num; break;
                    default: continue;
                }
                if (zone == 0) continue;
                e.Region = (ushort)region; e.Hub = (ushort)hub;
                into.Nodes[e.Address] = e; n++;
            }
            return n;
        }

        /// <summary>Apply an FTS-5000 nodediff to the previous nodelist lines.</summary>
        public static List<string> ApplyDiff(IList<string> oldLines, IList<string> diff)
        {
            if (diff.Count == 0) throw new InvalidDataException("empty nodediff");
            if (oldLines.Count == 0 || oldLines[0].TrimEnd() != diff[0].TrimEnd())
                throw new InvalidDataException("nodediff first line does not match nodelist");
            var r = new List<string>();
            int pos = 0;
            for (int i = 1; i < diff.Count; i++)
            {
                var cmd = diff[i];
                if (cmd.Length == 0) continue;
                char c = cmd[0];
                int cnt = Str.ToInt(cmd.Substring(1));
                switch (c)
                {
                    case 'A': for (int k = 0; k < cnt && i + 1 < diff.Count; k++) r.Add(diff[++i]); break;
                    case 'C': for (int k = 0; k < cnt && pos < oldLines.Count; k++) r.Add(oldLines[pos++]); break;
                    case 'D': pos += cnt; break;
                    default: break;
                }
            }
            return r;
        }

        /// <summary>FTS-5000 CRC-16 check of a nodelist (first line ": nnnnn").</summary>
        public static bool VerifyCrc(IList<string> lines, out int expected, out int actual)
        {
            expected = -1; actual = 0;
            if (lines.Count == 0) return false;
            var first = lines[0];
            int c = first.LastIndexOf(':');
            if (c >= 0) expected = Str.ToInt(first.Substring(c + 1).Trim(), -1);
            ushort crc = 0;
            for (int i = 1; i < lines.Count; i++)
            {
                var l = lines[i];
                if (l.Length > 0 && l[0] == '\x1a') break;
                foreach (var b in Cp437.GetBytes(l + "\r\n")) crc = Crc16(crc, b);
            }
            actual = crc;
            return expected < 0 || expected == actual;
        }
        static ushort Crc16(ushort crc, byte b)
        {
            crc ^= (ushort)(b << 8);
            for (int i = 0; i < 8; i++) crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ 0x1021) : (ushort)(crc << 1);
            return crc;
        }

        // ---------- source discovery ----------
        static int DayExt(string f)
        {
            var ext = Path.GetExtension(f).TrimStart('.');
            if (ext.Length == 3 && char.IsDigit(ext[0])) return Str.ToInt(ext, -1);
            if (ext.Length == 3 && char.IsLetter(ext[0]) && char.IsDigit(ext[1])) return Str.ToInt(ext.Substring(1), -1); // Z## A## etc
            return -1;
        }
        static List<string> ReadMaybeArchive(string path)
        {
            var ext = Path.GetExtension(path).ToUpperInvariant();
            byte[] head = new byte[4];
            using (var fs = File.OpenRead(path)) fs.Read(head, 0, 4);
            if (head[0] == 'P' && head[1] == 'K')
            {
                using (var z = ZipFile.OpenRead(path))
                {
                    var ent = z.Entries.OrderByDescending(e => e.Length).First();
                    using (var s = ent.Open()) using (var rd = new StreamReader(s, Cp437.Enc)) return Lines(rd.ReadToEnd());
                }
            }
            if (head[0] == 0x1A) throw new NotSupportedException($"{Path.GetFileName(path)} is an ARC archive; unpack it with an external archiver first.");
            if (head[0] == 0x60 && head[1] == 0xEA) throw new NotSupportedException($"{Path.GetFileName(path)} is an ARJ archive; unpack it first.");
            return Lines(File.ReadAllText(path, Cp437.Enc));
        }
        static List<string> Lines(string s) => s.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').ToList();

        /// <summary>
        /// Find the newest list with a given base name (e.g. NODELIST) in a directory, applying any newer
        /// NODEDIFF.### files, writing the updated NODELIST.### back. Returns the final lines.
        /// </summary>
        public static List<string> LoadNewest(string dir, string baseName, string diffName, Action<string> log)
        {
            var lists = Directory.GetFiles(dir, baseName + ".*").Where(f => DayExt(f) >= 0).OrderByDescending(File.GetLastWriteTimeUtc).ToList();
            if (lists.Count == 0)
            {
                var plain = Path.Combine(dir, baseName);
                if (File.Exists(plain)) return ReadMaybeArchive(plain);
                plain = Directory.GetFiles(dir).FirstOrDefault(f => Str.Eq(Path.GetFileName(f), baseName + ".txt"));
                if (plain != null) return ReadMaybeArchive(plain);
                return null;
            }
            var src = lists[0];
            var lines = ReadMaybeArchive(src);
            int day = DayExt(src);
            log?.Invoke($"Base list: {Path.GetFileName(src)} ({lines.Count} lines)");
            if (!string.IsNullOrEmpty(diffName))
            {
                for (int guard = 0; guard < 60; guard++)
                {
                    int next = (day + 7) % 367; if (next == 0) next = 7;
                    var diffs = Directory.GetFiles(dir, diffName + ".*").Where(f => DayExt(f) >= 0).ToList();
                    string df = diffs.FirstOrDefault(f => DayExt(f) == next) ?? diffs.Where(f => DayExt(f) > day && DayExt(f) <= day + 14).OrderBy(DayExt).FirstOrDefault();
                    if (df == null) break;
                    try
                    {
                        var d = ReadMaybeArchive(df);
                        var nl = ApplyDiff(lines, d);
                        lines = nl; day = DayExt(df);
                        var outName = Path.Combine(dir, $"{baseName}.{day:000}");
                        File.WriteAllLines(outName, lines, Cp437.Enc);
                        log?.Invoke($"Applied {Path.GetFileName(df)} -> {Path.GetFileName(outName)}");
                    }
                    catch (Exception ex) { log?.Invoke($"Cannot apply {Path.GetFileName(df)}: {ex.Message}"); break; }
                }
            }
            return lines;
        }

        // ---------- compiled index (AdeptX.Nodelist.Idx) ----------
        const string Magic = "ADXNL01";
        public static string IndexPath(string nlDir) => Path.Combine(nlDir, "AdeptX.Nodelist.Idx");

        public void Save(string path)
        {
            using (var fs = File.Create(path))
            using (var w = new BinaryWriter(fs, Encoding.UTF8))
            {
                w.Write(Magic); w.Write(DateTime.UtcNow.Ticks); w.Write(SourceFiles.Count);
                foreach (var s in SourceFiles) w.Write(s);
                var list = Nodes.Values.OrderBy(n => n.Address.Zone).ThenBy(n => n.Address.Net).ThenBy(n => n.Address.Node).ThenBy(n => n.Address.Point).ToList();
                w.Write(list.Count);
                foreach (var n in list)
                {
                    w.Write(n.Address.Zone); w.Write(n.Address.Net); w.Write(n.Address.Node); w.Write(n.Address.Point);
                    w.Write((byte)n.Status); w.Write(n.Region); w.Write(n.Hub); w.Write(n.Baud);
                    w.Write(n.Domain ?? ""); w.Write(n.Name); w.Write(n.Location); w.Write(n.Sysop); w.Write(n.Phone); w.Write(n.Flags);
                }
            }
        }
        public static Nodelist LoadIndex(string path)
        {
            var nl = new Nodelist();
            if (!File.Exists(path)) return nl;
            using (var fs = File.OpenRead(path))
            using (var r = new BinaryReader(fs, Encoding.UTF8))
            {
                if (r.ReadString() != Magic) throw new InvalidDataException("not an AdeptX nodelist index");
                nl.Compiled = new DateTime(r.ReadInt64(), DateTimeKind.Utc);
                int sc = r.ReadInt32(); for (int i = 0; i < sc; i++) nl.SourceFiles.Add(r.ReadString());
                int n = r.ReadInt32();
                for (int i = 0; i < n; i++)
                {
                    var a = new FtnAddress(r.ReadUInt16(), r.ReadUInt16(), r.ReadUInt16(), r.ReadUInt16());
                    var e = new NodeEntry { Address = a, Status = (NodeStatus)r.ReadByte(), Region = r.ReadUInt16(), Hub = r.ReadUInt16(), Baud = r.ReadInt32() };
                    e.Domain = r.ReadString(); a.Domain = e.Domain;
                    e.Name = r.ReadString(); e.Location = r.ReadString(); e.Sysop = r.ReadString(); e.Phone = r.ReadString(); e.Flags = r.ReadString();
                    nl.Nodes[a] = e;
                }
            }
            return nl;
        }

        public NodeEntry Find(FtnAddress a)
        {
            if (a == null) return null;
            return Nodes.TryGetValue(new FtnAddress(a.Zone, a.Net, a.Node, a.Point), out var e) ? e : null;
        }
        public IEnumerable<NodeEntry> Search(string text) =>
            Nodes.Values.Where(n => n.Name.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 || n.Sysop.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 || n.Location.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0);

        // ---------- compile driver ----------
        public class Source { public string BaseName = "NODELIST"; public string DiffName = "NODEDIFF"; public string Domain = "fidonet"; public int DefaultZone; }

        /// <summary>Compile all configured lists in nlDir into the AdeptX index. Returns node count.</summary>
        public static Nodelist Compile(string nlDir, IEnumerable<Source> sources, Action<string> log)
        {
            var nl = new Nodelist();
            Directory.CreateDirectory(nlDir);
            foreach (var s in sources)
            {
                List<string> lines;
                try { lines = LoadNewest(nlDir, s.BaseName, s.DiffName, log); }
                catch (Exception ex) { log?.Invoke($"{s.BaseName}: {ex.Message}"); continue; }
                if (lines == null) { log?.Invoke($"{s.BaseName}: no list found in {nlDir}"); continue; }
                if (!VerifyCrc(lines, out int exp, out int act)) log?.Invoke($"{s.BaseName}: CRC mismatch (header {exp}, computed {act}) - compiling anyway");
                int n = Parse(lines, nl, s.Domain, s.DefaultZone);
                nl.SourceFiles.Add(s.BaseName + "@" + s.Domain);
                log?.Invoke($"{s.BaseName}: {n} entries ({s.Domain})");
            }
            nl.Compiled = DateTime.UtcNow;
            nl.Save(IndexPath(nlDir));
            log?.Invoke($"Compiled {nl.Nodes.Count} entries, {nl.Nodes.Values.Count(x => x.IsBinkp)} binkp-capable, to {IndexPath(nlDir)}");
            return nl;
        }

        /// <summary>Read [Nodelist] sources from AdeptX.ini: List1=NODELIST,NODEDIFF,fidonet[,zone]</summary>
        public static List<Source> SourcesFromIni(IniFile ini)
        {
            var r = new List<Source>();
            foreach (var kv in ini.Section("Nodelist"))
            {
                if (!kv.Key.StartsWith("List", StringComparison.OrdinalIgnoreCase)) continue;
                var p = kv.Value.Split(',').Select(x => x.Trim()).ToArray();
                if (p.Length == 0 || p[0].Length == 0) continue;
                r.Add(new Source { BaseName = p[0], DiffName = p.Length > 1 ? p[1] : "", Domain = p.Length > 2 ? p[2] : "fidonet", DefaultZone = p.Length > 3 ? Str.ToInt(p[3]) : 0 });
            }
            if (r.Count == 0) r.Add(new Source());
            return r;
        }
    }
}
