// AdeptXBBS for Windows - (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software.
// BinkleyTerm-Style Outbound (FTS-5005): Outbound_Mail[.zzz]\NNNNnnnn.{c,d,f/o,h,i}{ut,lo}, .bsy, .pnt points.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AdeptX.Util;

namespace AdeptX.Ftn
{
    public class OutboundItem
    {
        public string LocalPath;     // file on disk
        public string SendName;      // name to present to the remote
        public char Action;          // '^' delete after send, '#' truncate, ' ' leave, 'P' packet (delete)
        public string FlowFile;      // .?lo it came from (null for .?ut)
        public string FlowLine;      // original line in flow file
        public long Size => File.Exists(LocalPath) ? new FileInfo(LocalPath).Length : -1;
    }

    public class Bso
    {
        public readonly string BaseDir;
        public readonly int DefaultZone;
        static readonly Random Rng = new Random();

        public Bso(string baseDir, int defaultZone) { BaseDir = baseDir.TrimEnd('\\', '/'); DefaultZone = defaultZone; Directory.CreateDirectory(BaseDir); }

        public string ZoneDir(int zone) => zone == DefaultZone || zone == 0 ? BaseDir : $"{BaseDir}.{zone:x3}";
        public string NodeBase(FtnAddress a)
        {
            var d = ZoneDir(a.Zone);
            var nn = $"{a.Net:x4}{a.Node:x4}";
            if (a.Point == 0) return Path.Combine(d, nn);
            return Path.Combine(d, nn + ".pnt", $"{a.Point:x8}");
        }

        public static char FlavorChar(string flavor)
        {
            switch ((flavor ?? "normal").ToLowerInvariant())
            {
                case "crash": case "c": return 'c';
                case "direct": case "d": return 'd';
                case "hold": case "h": return 'h';
                case "immediate": case "i": return 'i';
                default: return 'f';
            }
        }
        static char PktFlavor(char f) => f == 'f' ? 'o' : f;

        public void AddPacket(FtnAddress dest, string flavor, PktHeader h, IEnumerable<PktMessage> msgs)
        {
            var nb = NodeBase(dest);
            Directory.CreateDirectory(Path.GetDirectoryName(nb));
            var path = nb + "." + PktFlavor(FlavorChar(flavor)) + "ut";
            lock (string.Intern(path.ToLowerInvariant())) Pkt.Append(path, h, msgs);
        }

        public void AddFile(FtnAddress dest, string flavor, string file, char action = '^')
        {
            var nb = NodeBase(dest);
            Directory.CreateDirectory(Path.GetDirectoryName(nb));
            var flo = nb + "." + FlavorChar(flavor) + "lo";
            string line = (action == ' ' ? "" : action.ToString()) + Path.GetFullPath(file);
            lock (string.Intern(flo.ToLowerInvariant()))
            {
                if (File.Exists(flo) && File.ReadAllLines(flo).Any(l => l.TrimStart('^', '#', '~', '-', '@').Equals(Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase))) return;
                File.AppendAllText(flo, line + "\r\n");
            }
        }

        /// <summary>Create a "request poll" (empty flow file) so the mailer calls the node.</summary>
        public void Poll(FtnAddress dest, string flavor = "crash")
        {
            var nb = NodeBase(dest);
            Directory.CreateDirectory(Path.GetDirectoryName(nb));
            var flo = nb + "." + FlavorChar(flavor) + "lo";
            if (!File.Exists(flo)) File.WriteAllText(flo, "");
        }

        /// <summary>Pending items for a node, optionally including hold flavors (when they call us).</summary>
        public List<OutboundItem> Pending(FtnAddress a, bool includeHold)
        {
            var r = new List<OutboundItem>();
            var nb = NodeBase(a);
            var dir = Path.GetDirectoryName(nb);
            if (!Directory.Exists(dir)) return r;
            string stem = Path.GetFileName(nb);
            foreach (char f in new[] { 'i', 'c', 'd', 'o', 'f', 'h' })
            {
                if (f == 'h' && !includeHold) continue;
                var ut = Path.Combine(dir, stem + "." + PktFlavor(f) + "ut");
                if (f != 'f' && File.Exists(ut)) r.Add(new OutboundItem { LocalPath = ut, SendName = $"{(uint)Rng.Next():x8}.pkt", Action = 'P' });
                var lo = Path.Combine(dir, stem + "." + (f == 'o' ? 'f' : f) + "lo");
                if (f == 'o') continue;
                if (!File.Exists(lo)) continue;
                foreach (var raw in File.ReadAllLines(lo))
                {
                    var line = raw.Trim();
                    if (line.Length == 0 || line[0] == '~' || line[0] == ';') continue;
                    char act = ' ';
                    var p = line;
                    if (line[0] == '^' || line[0] == '-' || line[0] == '#' || line[0] == '@') { act = line[0] == '-' ? '^' : line[0]; p = line.Substring(1); }
                    if (act == '@') act = ' ';
                    if (!File.Exists(p)) continue;
                    r.Add(new OutboundItem { LocalPath = p, SendName = Path.GetFileName(p), Action = act, FlowFile = lo, FlowLine = raw });
                }
            }
            return r;
        }

        /// <summary>After a successful send: delete/truncate per action and mark the flow line done.</summary>
        public void Complete(OutboundItem it)
        {
            try
            {
                if (it.Action == 'P' || it.Action == '^') File.Delete(it.LocalPath);
                else if (it.Action == '#') using (File.Open(it.LocalPath, FileMode.Truncate)) { }
                if (it.FlowFile != null && File.Exists(it.FlowFile))
                {
                    lock (string.Intern(it.FlowFile.ToLowerInvariant()))
                    {
                        var lines = File.ReadAllLines(it.FlowFile).ToList();
                        int i = lines.FindIndex(l => l == it.FlowLine);
                        if (i >= 0) lines[i] = "~" + lines[i];
                        File.WriteAllLines(it.FlowFile, lines);
                    }
                }
            }
            catch (Exception ex) { Log.Warn("BSO", "Complete: " + ex.Message); }
        }

        /// <summary>Remove flow files that only contain sent (~) lines; empty poll flow files are removed after a session.</summary>
        public void Cleanup(FtnAddress a)
        {
            var nb = NodeBase(a);
            var dir = Path.GetDirectoryName(nb);
            if (!Directory.Exists(dir)) return;
            foreach (var f in Directory.GetFiles(dir, Path.GetFileName(nb) + ".?lo"))
            {
                try
                {
                    var lines = File.ReadAllLines(f);
                    if (lines.All(l => l.Trim().Length == 0 || l.StartsWith("~"))) File.Delete(f);
                }
                catch { }
            }
        }

        public bool TryLock(FtnAddress a, out string bsy)
        {
            bsy = NodeBase(a) + ".bsy";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(bsy));
                if (File.Exists(bsy) && (DateTime.Now - File.GetLastWriteTime(bsy)).TotalHours > 2) File.Delete(bsy);
                using (new FileStream(bsy, FileMode.CreateNew, FileAccess.Write)) { }
                File.WriteAllText(bsy, System.Diagnostics.Process.GetCurrentProcess().Id.ToString());
                return true;
            }
            catch { return false; }
        }
        public void Unlock(string bsy) { try { File.Delete(bsy); } catch { } }

        /// <summary>Nodes that have mail waiting with a callable flavor (crash/immediate/direct, plus normal if requested).</summary>
        public List<(FtnAddress addr, char flavor)> Scan(bool includeNormal)
        {
            var r = new List<(FtnAddress, char)>();
            var parent = Path.GetDirectoryName(BaseDir) ?? ".";
            var stem = Path.GetFileName(BaseDir);
            if (!Directory.Exists(parent)) return r;
            foreach (var zd in Directory.GetDirectories(parent).Where(d => Str.Eq(Path.GetFileName(d), stem) || Path.GetFileName(d).StartsWith(stem + ".", StringComparison.OrdinalIgnoreCase)))
            {
                int zone = DefaultZone;
                var ext = Path.GetFileName(zd).Substring(stem.Length);
                if (ext.Length == 4) { try { zone = Convert.ToInt32(ext.Substring(1), 16); } catch { continue; } }
                void Check(string file, int net, int node, int point)
                {
                    var e = Path.GetExtension(file).ToLowerInvariant();
                    if (e.Length != 4) return;
                    char f = e[1]; string kind = e.Substring(2);
                    if (kind != "ut" && kind != "lo") return;
                    if (f == 'o') f = 'f';
                    if (f == 'h') return;
                    if (f == 'f' && !includeNormal) return;
                    var a = new FtnAddress(zone, net, node, point);
                    if (!r.Any(x => x.Item1.Equals(a))) r.Add((a, f));
                }
                foreach (var f in Directory.GetFiles(zd))
                {
                    var n = Path.GetFileNameWithoutExtension(f);
                    if (n.Length != 8) continue;
                    try { Check(f, Convert.ToInt32(n.Substring(0, 4), 16), Convert.ToInt32(n.Substring(4), 16), 0); } catch { }
                }
                foreach (var pd in Directory.GetDirectories(zd, "*.pnt"))
                {
                    var n = Path.GetFileNameWithoutExtension(pd);
                    if (n.Length != 8) continue;
                    int net, node;
                    try { net = Convert.ToInt32(n.Substring(0, 4), 16); node = Convert.ToInt32(n.Substring(4), 16); } catch { continue; }
                    foreach (var f in Directory.GetFiles(pd))
                    {
                        var pn = Path.GetFileNameWithoutExtension(f);
                        try { Check(f, net, node, Convert.ToInt32(pn, 16)); } catch { }
                    }
                }
            }
            return r;
        }
    }
}
