// AdeptXBBS for Windows - (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software.
// GateKpr.Ctl / Area.Control (GateKeeper compatible) and Mailer\Links.Ctl (binkp links).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AdeptX.Ftn;
using AdeptX.Util;

namespace AdeptX.Config
{
    public static class PathFix
    {
        static readonly bool IsWin = Path.DirectorySeparatorChar == '\\';
        /// <summary>Make an Adept-style path ("\ADEPT\MAILER\x") usable on this platform, relative to root.</summary>
        public static string Resolve(string root, string p)
        {
            if (string.IsNullOrWhiteSpace(p)) return p;
            p = p.Trim().Trim('"');
            if (!IsWin)
            {
                p = p.Replace('\\', '/');
                if (p.Length > 1 && p[1] == ':') p = p.Substring(2);
                // "\ADEPT\..." style absolute paths from OS/2: map onto the configured root's parent.
                if (p.StartsWith("/") && !Directory.Exists(Path.GetDirectoryName(p.TrimEnd('/')) ?? "/"))
                {
                    var parts = p.TrimStart('/').Split('/');
                    if (parts.Length > 1) p = Path.Combine(new[] { root }.Concat(parts.Skip(1)).ToArray());
                }
            }
            var full = Path.IsPathRooted(p) ? p : Path.GetFullPath(Path.Combine(root, p));
            if (!IsWin && !File.Exists(full) && !Directory.Exists(full))
            {
                // OS/2 and Windows file names are case-insensitive; match that on case-sensitive file systems.
                try
                {
                    var dir = Path.GetDirectoryName(full); var name = Path.GetFileName(full);
                    var hit = Directory.Exists(dir) ? Directory.GetFileSystemEntries(dir).FirstOrDefault(x => string.Equals(Path.GetFileName(x), name, StringComparison.OrdinalIgnoreCase)) : null;
                    if (hit != null) return hit;
                }
                catch { }
            }
            return full;
        }
    }

    public class RouteRule
    {
        public string Mask;          // 1.343.108.*.FidoNet
        public string Flavor = "Normal";
        public FtnAddress Via;
        public string Archiver = "";
    }

    public class GateKeeperConfig
    {
        public List<string> Inbound = new List<string>();
        public string Outbound, MsgDir, Hold, FlagsPath, LogFile, AreaFile = "Area.Control";
        public int NetArea = 0, MaxDupes = 10240;
        public bool KillBadDates, CheckSeenBys, KeepSeenBys = true, AckRrq, AllowBadAreas = true;
        public List<FtnAddress> Addresses = new List<FtnAddress>();
        public List<RouteRule> Routes = new List<RouteRule>();
        public List<string> AreaFixNames = new List<string> { "AreaFix", "Area Control" };

        public static GateKeeperConfig Load(AdeptConfig cfg)
        {
            var g = new GateKeeperConfig();
            var path = Path.Combine(cfg.Root, "GateKpr.Ctl");
            if (!File.Exists(path)) return g;
            foreach (var raw in File.ReadAllLines(path, Cp437.Enc))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith(";")) continue;
                var t = Str.Tokens(line);
                if (t.Count == 0) continue;
                string k = t[0].ToUpperInvariant();
                string a1 = t.Count > 1 ? t[1] : "";
                switch (k)
                {
                    case "INBOUND": g.Inbound.Add(PathFix.Resolve(cfg.Root, a1)); break;
                    case "OUTBOUND": g.Outbound = PathFix.Resolve(cfg.Root, a1); break;
                    case "MSGDIR": case "MESSAGES": g.MsgDir = PathFix.Resolve(cfg.Root, a1); break;
                    case "HOLD": g.Hold = PathFix.Resolve(cfg.Root, a1); break;
                    case "FLAGSPATH": g.FlagsPath = PathFix.Resolve(cfg.Root, a1); break;
                    case "LOGFILE": g.LogFile = PathFix.Resolve(cfg.Root, a1); break;
                    case "AREAFILE": g.AreaFile = a1; break;
                    case "NETAREA": g.NetArea = Str.ToInt(a1); break;
                    case "MAXDUPES": g.MaxDupes = Str.ToInt(a1, 10240); break;
                    case "KILLBADDATES": g.KillBadDates = true; break;
                    case "CHECKSEENBYS": g.CheckSeenBys = true; break;
                    case "KEEPSEENBYS": g.KeepSeenBys = true; break;
                    case "ACKNOWLEDGERRQ": g.AckRrq = true; break;
                    case "ALLOWBADAREAS": g.AllowBadAreas = true; break;
                    case "TONAME": if (t.Count > 1) g.AreaFixNames.Add(a1); break;
                    case "ADDRESS":
                        foreach (var s in t.Skip(1)) if (FtnAddress.TryParse(s, out var ad)) g.Addresses.Add(ad);
                        break;
                    case "ROUTE":
                        if (t.Count >= 4 && FtnAddress.TryParse(t[3], out var via))
                            g.Routes.Add(new RouteRule { Mask = t[1], Flavor = t[2], Via = via, Archiver = string.Join(" ", t.Skip(4)) });
                        break;
                }
            }
            return g;
        }

        public RouteRule RouteFor(FtnAddress dest) => Routes.FirstOrDefault(r => FtnAddress.MatchDotted(r.Mask, dest));
    }

    public class EchoLink
    {
        public string Tag;
        public int AreaNumber;
        public List<FtnAddress> Links = new List<FtnAddress>();
        public bool Passthru => AreaNumber <= 0;
    }

    public class AddrControl
    {
        public FtnAddress Address;
        public string Password = "";
        public string Options = "";
    }

    /// <summary>GateKeeper Area.Control: ECHO tag areanum links..., ADDRCONTROL, NEWAREACREATE.</summary>
    public class AreaControl
    {
        public string FileName;
        public List<EchoLink> Echoes = new List<EchoLink>();
        public List<AddrControl> AddrControls = new List<AddrControl>();
        public List<FtnAddress> NewAreaCreate = new List<FtnAddress>();
        public bool MakeNewAreas, ImportAllNetmail;
        public string FileCollision = "RENAMENEW";
        readonly List<string> rawLines = new List<string>();

        public static AreaControl Load(AdeptConfig cfg, GateKeeperConfig gk)
        {
            var ac = new AreaControl();
            var path = PathFix.Resolve(cfg.Root, gk?.AreaFile ?? "Area.Control");
            ac.FileName = path;
            if (!File.Exists(path)) return ac;
            foreach (var raw in File.ReadAllLines(path, Cp437.Enc))
            {
                ac.rawLines.Add(raw);
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith(";")) continue;
                var t = Str.Tokens(line);
                switch (t[0].ToUpperInvariant())
                {
                    case "ECHO":
                        if (t.Count >= 2)
                        {
                            var e = new EchoLink { Tag = t[1], AreaNumber = t.Count > 2 ? Str.ToInt(t[2]) : 0 };
                            FtnAddress last = null;
                            foreach (var s in t.Skip(3))
                                if (FtnAddress.TryParse(s, out var a, last)) { e.Links.Add(a); last = a; }
                            ac.Echoes.Add(e);
                        }
                        break;
                    case "ADDRCONTROL":
                        if (t.Count >= 2 && FtnAddress.TryParse(t[1], out var aa))
                            ac.AddrControls.Add(new AddrControl { Address = aa, Password = t.Count > 2 && t[2] != "." ? t[2] : "", Options = string.Join(" ", t.Skip(3)) });
                        break;
                    case "NEWAREACREATE":
                        foreach (var s in t.Skip(1)) if (FtnAddress.TryParse(s, out var na)) ac.NewAreaCreate.Add(na);
                        break;
                    case "MAKENEWAREAS": ac.MakeNewAreas = true; break;
                    case "IMPORTALLNETMAIL": ac.ImportAllNetmail = true; break;
                    case "FILECOLLISION": ac.FileCollision = t.Count > 1 ? t[1] : ac.FileCollision; break;
                }
            }
            return ac;
        }

        public EchoLink FindTag(string tag) => Echoes.FirstOrDefault(e => Str.Eq(e.Tag, tag));
        public EchoLink FindArea(int num) => Echoes.FirstOrDefault(e => e.AreaNumber == num);

        public void AppendEcho(EchoLink e)
        {
            Echoes.Add(e);
            try
            {
                File.AppendAllText(FileName, $"ECHO\t{e.Tag}\t\t{e.AreaNumber}\t{string.Join(" ", e.Links.Select(l => l.ToString()))}\r\n", Cp437.Enc);
            }
            catch (Exception ex) { Log.Error("AreaCtl", ex); }
        }

        public void Save()
        {
            // Rewrite ECHO lines in place, keep everything else verbatim.
            var outL = new List<string>();
            var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in rawLines)
            {
                var t = Str.Tokens(raw.Trim());
                if (t.Count > 1 && Str.Eq(t[0], "ECHO"))
                {
                    var e = FindTag(t[1]);
                    if (e == null) continue;
                    outL.Add($"ECHO\t{e.Tag}\t\t{e.AreaNumber}\t{string.Join(" ", e.Links.Select(l => l.ToString()))}");
                    written.Add(e.Tag);
                }
                else outL.Add(raw);
            }
            foreach (var e in Echoes.Where(x => !written.Contains(x.Tag)))
                outL.Add($"ECHO\t{e.Tag}\t\t{e.AreaNumber}\t{string.Join(" ", e.Links.Select(l => l.ToString()))}");
            File.WriteAllLines(FileName, outL, Cp437.Enc);
            rawLines.Clear(); rawLines.AddRange(outL);
        }
    }

    /// <summary>One binkp link from Mailer\Links.Ctl.</summary>
    public class FtnLink
    {
        public FtnAddress Address;
        public string Password = "";
        public string Host = "";       // host[:port]; empty = nodelist lookup
        public string Flavor = "normal";
        public string PacketPassword = "";
        public string AreafixPassword = "";
        public bool NoCrypt, NoCompression, PlainPassword, Poll;
    }

    public class LinksConfig
    {
        public List<FtnLink> Links = new List<FtnLink>();
        public static LinksConfig Load(AdeptConfig cfg, AreaControl ac = null)
        {
            var lc = new LinksConfig();
            var path = Path.Combine(cfg.MailerDir, "Links.Ctl");
            if (File.Exists(path))
            {
                foreach (var raw in File.ReadAllLines(path, Cp437.Enc))
                {
                    var line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith(";")) continue;
                    var t = Str.Tokens(line);
                    if (!Str.Eq(t[0], "LINK") || t.Count < 2) continue;
                    if (!FtnAddress.TryParse(t[1], out var a)) continue;
                    var l = new FtnLink { Address = a };
                    if (t.Count > 2 && t[2] != "-" && t[2] != ".") l.Password = t[2];
                    if (t.Count > 3 && t[3] != "-" && t[3] != ".") l.Host = t[3];
                    foreach (var o in t.Skip(4))
                    {
                        var ol = o.ToLowerInvariant();
                        if (ol == "crash" || ol == "hold" || ol == "direct" || ol == "normal" || ol == "immediate") l.Flavor = ol;
                        else if (ol == "nocrypt") l.NoCrypt = true;
                        else if (ol == "nogz" || ol == "nocompress") l.NoCompression = true;
                        else if (ol == "plain") l.PlainPassword = true;
                        else if (ol == "poll") l.Poll = true;
                        else if (ol.StartsWith("pktpw=")) l.PacketPassword = o.Substring(6);
                        else if (ol.StartsWith("areafixpw=")) l.AreafixPassword = o.Substring(10);
                    }
                    lc.Links.Add(l);
                }
            }
            // ADDRCONTROL passwords from Area.Control act as packet passwords when Links.Ctl doesn't set one.
            if (ac != null)
                foreach (var c in ac.AddrControls)
                {
                    var l = lc.Find(c.Address);
                    if (l == null) lc.Links.Add(l = new FtnLink { Address = c.Address });
                    if (string.IsNullOrEmpty(l.PacketPassword)) l.PacketPassword = c.Password;
                }
            return lc;
        }
        public FtnLink Find(FtnAddress a) => Links.FirstOrDefault(l => l.Address.Equals(a));
    }
}
