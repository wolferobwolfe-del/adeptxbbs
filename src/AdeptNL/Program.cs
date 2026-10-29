// AdeptNL - AdeptXBBS for Windows nodelist compiler
// (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software. All Rights Reserved.
using System;
using System.IO;
using System.Linq;
using AdeptX.Config;
using AdeptX.Ftn;
using AdeptX.Util;

namespace AdeptX.NodelistTool
{
    public static class Program
    {
        static void Usage()
        {
            Console.WriteLine($"AdeptNL - nodelist compiler for {Version.Product} v{Version.Long}");
            Console.WriteLine(Version.Copyright);
            Console.WriteLine();
            Console.WriteLine("Usage: AdeptNL [/ROOT <adept dir>] <command>");
            Console.WriteLine("  COMPILE                     Apply NODEDIFFs and compile every [Nodelist] ListN= source");
            Console.WriteLine("  COMPILE <file> [domain]     Compile one nodelist/pointlist file (plain or ZIP)");
            Console.WriteLine("  APPLY <nodelist> <nodediff> [out]   Apply a nodediff, verify the CRC, write the new list");
            Console.WriteLine("  FIND <address>              Show a node (and its binkp hosts)");
            Console.WriteLine("  SEARCH <text>               Search system name / sysop / location");
            Console.WriteLine("  BINKP [zone]                List binkp-capable (IBN) nodes and their hosts");
            Console.WriteLine("  STATS                       Summary of the compiled index");
            Console.WriteLine("  EXPORT <file>               Write a binkd-style \"node\" list of IBN systems");
        }

        public static int Main(string[] args)
        {
            string root = AppDomain.CurrentDomain.BaseDirectory;
            var env = Environment.GetEnvironmentVariable("ADEPT");
            if (!string.IsNullOrEmpty(env) && Directory.Exists(env)) root = env;
            var a = args.ToList();
            int ri = a.FindIndex(x => Str.Eq(x.TrimStart('/', '-'), "ROOT"));
            if (ri >= 0 && ri + 1 < a.Count) { root = a[ri + 1]; a.RemoveRange(ri, 2); }
            if (a.Count == 0) { Usage(); return 1; }
            var cfg = AdeptConfig.Load(root);
            Log.LogDir = cfg.LogDir;
            Directory.CreateDirectory(cfg.NodelistDir);
            var idx = Nodelist.IndexPath(cfg.NodelistDir);
            try
            {
                switch (a[0].ToUpperInvariant())
                {
                    case "COMPILE":
                        if (a.Count > 1)
                        {
                            var nl = new Nodelist();
                            var lines = File.ReadAllLines(a[1], Cp437.Enc).ToList();
                            if (!Nodelist.VerifyCrc(lines, out int e, out int c)) Console.WriteLine($"Warning: CRC mismatch (header {e}, computed {c})");
                            int n = Nodelist.Parse(lines, nl, a.Count > 2 ? a[2] : "fidonet", cfg.MainAddress.Zone);
                            nl.SourceFiles.Add(Path.GetFileName(a[1]));
                            nl.Save(idx);
                            Console.WriteLine($"{n} entries compiled to {idx}");
                        }
                        else Nodelist.Compile(cfg.NodelistDir, Nodelist.SourcesFromIni(cfg.Ini), Console.WriteLine);
                        return 0;
                    case "APPLY":
                        {
                            if (a.Count < 3) { Usage(); return 1; }
                            var oldL = File.ReadAllLines(a[1], Cp437.Enc).ToList();
                            var diff = File.ReadAllLines(a[2], Cp437.Enc).ToList();
                            var outL = Nodelist.ApplyDiff(oldL, diff);
                            bool ok = Nodelist.VerifyCrc(outL, out int e, out int c);
                            var dest = a.Count > 3 ? a[3] : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(a[1])), "NODELIST" + Path.GetExtension(a[2]));
                            File.WriteAllLines(dest, outL, Cp437.Enc);
                            Console.WriteLine($"Wrote {dest} ({outL.Count} lines). CRC {(ok ? "OK" : $"MISMATCH (header {e}, computed {c})")}");
                            return ok ? 0 : 2;
                        }
                    case "FIND":
                        {
                            var nl = Nodelist.LoadIndex(idx);
                            if (a.Count < 2 || !FtnAddress.TryParse(a[1], out var ad, cfg.MainAddress)) { Console.WriteLine("FIND <zone:net/node>"); return 1; }
                            var ne = nl.Find(ad);
                            if (ne == null) { Console.WriteLine($"{ad} is not in the nodelist."); return 2; }
                            Console.WriteLine($"{ne.Address}  [{ne.Status}]  region {ne.Region} hub {ne.Hub}");
                            Console.WriteLine($"  System : {ne.Name}\n  Where  : {ne.Location}\n  Sysop  : {ne.Sysop}\n  Phone  : {ne.Phone}  ({ne.Baud})\n  Flags  : {ne.Flags}");
                            foreach (var (h, p) in ne.BinkpHosts(cfg.BinkpDnsSuffix)) Console.WriteLine($"  binkp  : {Net.HostPort(h, p)}");
                            return 0;
                        }
                    case "SEARCH":
                        {
                            var nl = Nodelist.LoadIndex(idx);
                            var q = string.Join(" ", a.Skip(1));
                            foreach (var ne in nl.Search(q).Take(200)) Console.WriteLine($"{ne.Address,-18} {Str.PadR(ne.Name, 30)} {Str.PadR(ne.Sysop, 22)} {ne.Location}");
                            return 0;
                        }
                    case "BINKP":
                    case "EXPORT":
                        {
                            var nl = Nodelist.LoadIndex(idx);
                            int zone = a[0].ToUpperInvariant() == "BINKP" && a.Count > 1 ? Str.ToInt(a[1]) : 0;
                            var lines = nl.Nodes.Values.Where(x => x.IsBinkp && (zone == 0 || x.Address.Zone == zone) && x.Status != NodeStatus.Down && x.Status != NodeStatus.Hold)
                                .OrderBy(x => x.Address.Zone).ThenBy(x => x.Address.Net).ThenBy(x => x.Address.Node)
                                .Select(x => (x, hosts: x.BinkpHosts(cfg.BinkpDnsSuffix)))
                                .Select(t => a[0].ToUpperInvariant() == "EXPORT"
                                    ? $"node {t.x.Address.ToString4D()}@{(t.x.Domain.Length > 0 ? t.x.Domain : "fidonet")} {string.Join(";", t.hosts.Select(h => h.port == 24554 ? (h.host.Contains(":") ? "[" + h.host + "]" : h.host) : Net.HostPort(h.host, h.port)))} -"
                                    : $"{t.x.Address,-18} {Str.PadR(t.x.Name, 30)} {string.Join(", ", t.hosts.Select(h => Net.HostPort(h.host, h.port)))}").ToList();
                            if (a[0].ToUpperInvariant() == "EXPORT") { File.WriteAllLines(a.Count > 1 ? a[1] : "binkp-nodes.inc", lines); Console.WriteLine($"{lines.Count} nodes written."); }
                            else lines.ForEach(Console.WriteLine);
                            return 0;
                        }
                    case "STATS":
                        {
                            var nl = Nodelist.LoadIndex(idx);
                            Console.WriteLine($"Index    : {idx}\nCompiled : {nl.Compiled.ToLocalTime():yyyy-MM-dd HH:mm}\nSources  : {string.Join(", ", nl.SourceFiles)}");
                            Console.WriteLine($"Entries  : {nl.Nodes.Count}");
                            foreach (var g in nl.Nodes.Values.GroupBy(x => x.Status).OrderBy(g => g.Key)) Console.WriteLine($"  {g.Key,-8} {g.Count()}");
                            Console.WriteLine($"Zones    : {string.Join(", ", nl.Nodes.Values.Select(x => x.Address.Zone).Distinct().OrderBy(x => x))}");
                            Console.WriteLine($"binkp    : {nl.Nodes.Values.Count(x => x.IsBinkp)} IBN nodes, {nl.Nodes.Values.Count(x => x.HasFlag("ITN"))} ITN nodes");
                            return 0;
                        }
                    default: Usage(); return 1;
                }
            }
            catch (Exception ex) { Console.WriteLine("Error: " + ex.Message); return 3; }
        }
    }
}
