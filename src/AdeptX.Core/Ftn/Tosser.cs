// AdeptXBBS for Windows - (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software.
// GateKeeper-compatible tosser/scanner: inbound PKT/bundles -> Adept message bases, Adept bases -> outbound.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using AdeptX.Config;
using AdeptX.Data;
using AdeptX.Util;

namespace AdeptX.Ftn
{
    public class Tosser
    {
        readonly AdeptConfig cfg;
        readonly GateKeeperConfig gk;
        readonly AreaControl ac;
        readonly LinksConfig links;
        readonly Bso bso;
        readonly DupeDb dupes;
        static readonly object TossLock = new object();
        public int Tossed, Dupes, Bad, Forwarded, Exported, NetImported;

        public Tosser(AdeptConfig c)
        {
            cfg = c;
            gk = GateKeeperConfig.Load(c);
            ac = AreaControl.Load(c, gk);
            links = LinksConfig.Load(c, ac);
            bso = new Bso(c.Outbound, c.MainAddress.Zone);
            dupes = new DupeDb(Path.Combine(c.MailerDir, "AdeptX.Dupes"), gk.MaxDupes);
        }

        MessageArea NetArea()
        {
            if (gk.NetArea > 0) { var a = cfg.MsgArea(gk.NetArea); if (a != null) return a; }
            return cfg.MsgAreas.FirstOrDefault(a => a.IsNet);
        }
        MessageArea BadArea() => cfg.MsgAreas.FirstOrDefault(a => Str.Eq(a.Name, "BadMail") || Str.Eq(a.Name, "Bad_Msgs") || Str.Eq(a.Name, "BAD"));

        // ===================================================== TOSS
        public void Toss()
        {
            lock (TossLock)
            {
                Tossed = Dupes = Bad = Forwarded = NetImported = 0;
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (dir, secure) in new[] { (cfg.SecureInbound, true), (cfg.InsecureInbound, false) }.Concat(gk.Inbound.Skip(2).Select(d => (d, false))))
                {
                    if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir) || !seen.Add(Path.GetFullPath(dir))) continue;
                    UnpackBundles(dir);
                    foreach (var pkt in Directory.GetFiles(dir, "*.pkt").OrderBy(File.GetLastWriteTimeUtc))
                    {
                        try { TossPacket(pkt, secure); File.Delete(pkt); }
                        catch (Exception ex)
                        {
                            Log.Error("Toss", $"{Path.GetFileName(pkt)}: {ex.Message}");
                            try { File.Move(pkt, Path.ChangeExtension(pkt, ".bad")); } catch { }
                        }
                    }
                }
                dupes.Save();
                if (Tossed + Dupes + Bad + NetImported > 0)
                    Log.Info("Toss", $"Tossed {Tossed} echo, {NetImported} netmail, forwarded {Forwarded}, {Dupes} dupes, {Bad} bad.");
            }
        }

        static bool IsBundleName(string f)
        {
            var e = Path.GetExtension(f).ToLowerInvariant();
            if (e == ".zip") return true;
            if (e.Length != 4) return false;
            var d = e.Substring(1, 2);
            return new[] { "mo", "tu", "we", "th", "fr", "sa", "su" }.Contains(d) && char.IsLetterOrDigit(e[3]);
        }

        void UnpackBundles(string dir)
        {
            foreach (var f in Directory.GetFiles(dir).Where(IsBundleName).OrderBy(File.GetLastWriteTimeUtc))
            {
                if (new FileInfo(f).Length == 0) { try { File.Delete(f); } catch { } continue; }
                try
                {
                    byte[] sig = new byte[2];
                    using (var fs = File.OpenRead(f)) fs.Read(sig, 0, 2);
                    if (sig[0] != 'P' || sig[1] != 'K') { Log.Warn("Toss", $"{Path.GetFileName(f)} is not a ZIP bundle (unsupported archiver); left in inbound."); continue; }
                    using (var z = ZipFile.OpenRead(f))
                    {
                        foreach (var e in z.Entries)
                        {
                            if (e.Length == 0 && e.Name.Length == 0) continue;
                            var name = Path.GetFileName(e.FullName);
                            var dest = Path.Combine(dir, name);
                            if (File.Exists(dest)) dest = Path.Combine(dir, $"{Guid.NewGuid().ToString("N").Substring(0, 8)}{Path.GetExtension(name)}");
                            e.ExtractToFile(dest);
                        }
                    }
                    File.Delete(f);
                }
                catch (Exception ex)
                {
                    Log.Error("Toss", $"Bundle {Path.GetFileName(f)}: {ex.Message}");
                    try { File.Move(f, f + ".bad"); } catch { }
                }
            }
        }

        void TossPacket(string path, bool secure)
        {
            var (h, msgs) = Pkt.Read(path);
            var link = links.Find(h.Orig);
            bool pwOk = link == null || string.IsNullOrEmpty(link.PacketPassword) || Str.Eq(link.PacketPassword, h.Password);
            if (!pwOk) { Log.Warn("Toss", $"Packet password mismatch from {h.Orig}; packet renamed .bad"); throw new InvalidDataException("packet password"); }
            bool trustedEcho = secure || (link != null && !string.IsNullOrEmpty(link.PacketPassword));
            Log.Debug("Toss", $"{Path.GetFileName(path)} from {h.Orig} ({msgs.Count} msgs, {(secure ? "secure" : "insecure")})");
            var outQueue = new Dictionary<FtnAddress, List<PktMessage>>();
            foreach (var m in msgs)
            {
                try
                {
                    var area = m.Area;
                    if (area == null) TossNetmail(m, h);
                    else if (!trustedEcho && ac.FindTag(area)?.Links.Any(l => l.Equals(h.Orig)) != true)
                    { Bad++; ToBad(m, $"echomail from unsecured/unknown link {h.Orig}"); }
                    else TossEcho(m, h, area, outQueue);
                }
                catch (Exception ex) { Bad++; Log.Error("Toss", "message: " + ex.Message); }
            }
            FlushQueue(outQueue);
        }

        // ---------------- echomail ----------------
        void TossEcho(PktMessage m, PktHeader h, string tag, Dictionary<FtnAddress, List<PktMessage>> outQ)
        {
            var e = ac.FindTag(tag);
            if (e == null)
            {
                if (ac.MakeNewAreas && (ac.NewAreaCreate.Count == 0 || ac.NewAreaCreate.Any(a => a.SameNode(h.Orig))))
                    e = AutoCreate(tag, h.Orig);
                else { Bad++; ToBad(m, "unknown area " + tag); return; }
            }
            var id = m.Kludge("MSGID");
            string key = tag.ToUpperInvariant() + "|" + (id ?? (m.From + m.Subject + m.DateTime + m.Text.Length));
            if (dupes.Check(key)) { Dupes++; return; }

            // parse body: strip AREA, split SEEN-BY/PATH
            var lines = m.Text.Split('\r').ToList();
            if (lines.Count > 0 && lines[0].StartsWith("AREA:")) lines.RemoveAt(0);
            var seen = new List<string>(); var path = new List<string>(); var body = new List<string>(); var kl = new List<string>();
            foreach (var l in lines)
            {
                if (l.StartsWith("SEEN-BY:")) seen.Add(l.Substring(8).Trim());
                else if (l.StartsWith("\x01PATH:")) path.Add(l.Substring(6).Trim());
                else if (l.StartsWith("\x01")) kl.Add(l.Substring(1));
                else body.Add(l);
            }
            while (body.Count > 0 && body[body.Count - 1].Length == 0) body.RemoveAt(body.Count - 1);

            if (!e.Passthru)
            {
                var area = cfg.MsgArea(e.AreaNumber);
                if (area == null) { Bad++; ToBad(m, $"area #{e.AreaNumber} for {tag} is not in Message_Areas"); return; }
                var msg = new Message
                {
                    From = m.From, To = m.To, Subject = m.Subject, Date = m.DateTime, Written = Message.ParseFtnDate(m.DateTime),
                    Orig = OrigFromKludges(m, kl, h), Dest = cfg.AkaFor(h.Orig).Clone(), TimeRecv = 0,
                    Attr = (FidoAttr)(m.Attr & 0x7413) & ~FidoAttr.Local, XAttr = XAttr.Scanned,
                    Body = string.Join("\r", body), Kludges = kl, SeenBy = seen
                };
                foreach (var p in path) msg.Kludges.Add("PATH: " + p);
                new MessageBase(cfg, area).Append(msg);
            }
            Tossed++;

            // forward to other links not already in SEEN-BY
            var seenSet = ParseNet2D(seen, cfg.MainAddress);
            var targets = e.Links.Where(l => !l.SameNode(h.Orig) && !(l.Point == 0 && seenSet.Contains($"{l.Net}/{l.Node}"))).ToList();
            if (targets.Count == 0) return;
            foreach (var t in targets)
            {
                var our = cfg.AkaFor(t);
                var newSeen = new HashSet<string>(seenSet);
                foreach (var l in e.Links.Where(x => x.Point == 0)) newSeen.Add($"{l.Net}/{l.Node}");
                if (our.Point == 0) newSeen.Add($"{our.Net}/{our.Node}");
                var fm = BuildEchoPkt(tag, m.From, m.To, m.Subject, m.DateTime, m.Attr, kl, body, newSeen, path, our, t);
                if (!outQ.TryGetValue(t, out var list)) outQ[t] = list = new List<PktMessage>();
                list.Add(fm);
                Forwarded++;
            }
        }

        static FtnAddress OrigFromKludges(PktMessage m, List<string> kl, PktHeader h)
        {
            var id = kl.FirstOrDefault(k => k.StartsWith("MSGID:"));
            if (id != null && FtnAddress.TryParse(id.Substring(6).Trim().Split(' ')[0], out var a)) return a;
            // origin line " * Origin: text (1:2/3)"
            return h.Orig.Clone();
        }

        static HashSet<string> ParseNet2D(IEnumerable<string> lines, FtnAddress rel)
        {
            var r = new HashSet<string>();
            int net = rel.Net;
            foreach (var l in lines)
                foreach (var tok in l.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (tok.Contains("/")) { var p = tok.Split('/'); net = Str.ToInt(p[0]); r.Add($"{net}/{Str.ToInt(p[1])}"); }
                    else r.Add($"{net}/{Str.ToInt(tok)}");
                }
            return r;
        }

        static string Format2D(IEnumerable<string> nodes, string prefix)
        {
            var sorted = nodes.Select(s => { var p = s.Split('/'); return (net: Str.ToInt(p[0]), node: Str.ToInt(p[1])); })
                .Distinct().OrderBy(x => x.net).ThenBy(x => x.node).ToList();
            var sb = new StringBuilder(); var line = new StringBuilder(prefix); int lastNet = -1;
            foreach (var (net, node) in sorted)
            {
                string tok = net == lastNet ? node.ToString() : $"{net}/{node}";
                if (line.Length + tok.Length + 1 > 79) { sb.Append(line).Append('\r'); line = new StringBuilder(prefix); tok = $"{net}/{node}"; }
                line.Append(' ').Append(tok); lastNet = net;
            }
            if (line.Length > prefix.Length) sb.Append(line).Append('\r');
            return sb.ToString();
        }

        PktMessage BuildEchoPkt(string tag, string from, string to, string subj, string date, ushort attr, List<string> kludges,
            List<string> body, HashSet<string> seen, List<string> path, FtnAddress our, FtnAddress dest)
        {
            var sb = new StringBuilder();
            sb.Append("AREA:").Append(tag.ToUpperInvariant()).Append('\r');
            foreach (var k in kludges.Where(k => !k.StartsWith("PATH:"))) sb.Append('\x01').Append(k).Append('\r');
            foreach (var l in body) sb.Append(l).Append('\r');
            sb.Append(Format2D(seen, "SEEN-BY:"));
            var newPath = new List<string>(path);
            string me = our.Point == 0 ? $"{our.Net}/{our.Node}" : null;
            var pathText = string.Join(" ", newPath);
            if (me != null)
            {
                var p2 = ParseNet2D(newPath, our);
                var lastTok = newPath.Count > 0 ? ParseNet2DOrdered(newPath, our).LastOrDefault() : null;
                if (lastTok != me) pathText = (pathText + " " + me).Trim();
            }
            if (pathText.Length > 0) sb.Append(Format2DOrdered(pathText, "\x01PATH:", our));
            return new PktMessage
            {
                Orig = our.Clone(), Dest = dest.Clone(), Attr = (ushort)(attr & 0x7413), DateTime = date, From = from, To = to, Subject = subj, Text = sb.ToString()
            };
        }
        static List<string> ParseNet2DOrdered(IEnumerable<string> lines, FtnAddress rel)
        {
            var r = new List<string>(); int net = rel.Net;
            foreach (var l in lines)
                foreach (var tok in l.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (tok.Contains("/")) { var p = tok.Split('/'); net = Str.ToInt(p[0]); r.Add($"{net}/{Str.ToInt(p[1])}"); }
                    else r.Add($"{net}/{Str.ToInt(tok)}");
                }
            return r;
        }
        static string Format2DOrdered(string pathText, string prefix, FtnAddress rel)
        {
            var nodes = ParseNet2DOrdered(new[] { pathText }, rel);
            var sb = new StringBuilder(); var line = new StringBuilder(prefix); int lastNet = -1;
            foreach (var n in nodes)
            {
                var p = n.Split('/'); int net = Str.ToInt(p[0]);
                string tok = net == lastNet ? p[1] : n;
                if (line.Length + tok.Length + 1 > 79) { sb.Append(line).Append('\r'); line = new StringBuilder(prefix); tok = n; }
                line.Append(' ').Append(tok); lastNet = net;
            }
            if (line.Length > prefix.Length) sb.Append(line).Append('\r');
            return sb.ToString();
        }

        EchoLink AutoCreate(string tag, FtnAddress from)
        {
            int num = Math.Max(cfg.MsgAreas.Count == 0 ? 0 : cfg.MsgAreas.Max(a => a.Number), 100) + 1;
            var area = new MessageArea
            {
                Name = tag, Number = num, Descr = tag, Flags = MsgAreaFlags.Echo | MsgAreaFlags.ForcePublic | MsgAreaFlags.RealName,
                Address = cfg.AkaFor(from).Clone(), SSec1 = 100, SSec2 = 100
            };
            cfg.MsgAreas.Add(area);
            AdeptFiles.SaveMessageAreas(Path.Combine(cfg.SystemDir, "Message_Areas"), cfg.MsgAreas);
            var e = new EchoLink { Tag = tag, AreaNumber = num, Links = { from.Clone() } };
            ac.AppendEcho(e);
            Log.Info("Toss", $"Auto-created echo area {tag} as #{num} (from {from})");
            return e;
        }

        void ToBad(PktMessage m, string why)
        {
            Log.Warn("Toss", $"Bad message ({why}): \"{m.Subject}\" from {m.From}");
            var bad = BadArea();
            if (bad == null) return;
            new MessageBase(cfg, bad).Append(new Message
            {
                From = m.From, To = m.To, Subject = m.Subject, Date = m.DateTime, Orig = m.Orig, Dest = m.Dest,
                Body = $"[AdeptX: {why}]\r" + m.Text.Replace("\x01", "@")
            });
        }

        // ---------------- netmail ----------------
        void TossNetmail(PktMessage m, PktHeader h)
        {
            var id = m.Kludge("MSGID");
            if (id != null && dupes.Check("NET|" + id)) { Dupes++; return; }
            bool forUs = cfg.Addresses.Any(a => a.Zone == m.Dest.Zone && a.Net == m.Dest.Net && a.Node == m.Dest.Node && a.Point == m.Dest.Point)
                      || (ac.ImportAllNetmail && cfg.Addresses.Any(a => a.SameNode(m.Dest)));
            var (body, kl) = SplitKludges(m.Text);
            if (forUs && gk.AreaFixNames.Any(n => Str.Eq(n, m.To))) { AreaFix(m, body); return; }
            if (forUs)
            {
                var na = NetArea();
                if (na == null) { Bad++; ToBad(m, "no NetMail area configured"); return; }
                new MessageBase(cfg, na).Append(new Message
                {
                    From = m.From, To = m.To, Subject = m.Subject, Date = m.DateTime, Written = Message.ParseFtnDate(m.DateTime),
                    Orig = m.Orig.Clone(), Dest = m.Dest.Clone(), Attr = (FidoAttr)m.Attr & (FidoAttr.Private | FidoAttr.File | FidoAttr.Frq | FidoAttr.Rrq | FidoAttr.Cpt | FidoAttr.Arq),
                    Body = body, Kludges = kl
                });
                NetImported++;
                return;
            }
            // In transit: forward with a Via line.
            var via = $"Via {cfg.AkaFor(m.Dest)} @{DateTime.UtcNow:yyyyMMdd.HHmmss}.UTC AdeptX {Version.Short}";
            m.Text = m.Text.TrimEnd('\r') + "\r\x01" + via + "\r";
            m.Attr &= unchecked((ushort)~(0x0002 | 0x0200 | 0x0100)); // clear crash/hold/local
            RouteNetmail(m);
            Forwarded++;
        }

        static (string body, List<string> kludges) SplitKludges(string text)
        {
            var kl = new List<string>(); var b = new StringBuilder();
            foreach (var l in text.Split('\r'))
            {
                if (l.StartsWith("\x01")) kl.Add(l.Substring(1));
                else b.Append(l).Append('\r');
            }
            return (b.ToString().TrimEnd('\r'), kl);
        }

        /// <summary>Decide next hop and flavor for a netmail destination.</summary>
        public (FtnAddress hop, string flavor) Route(FtnAddress dest, bool crash)
        {
            var link = links.Find(dest) ?? links.Find(dest.Boss);
            if (link != null) return (link.Address, crash ? "crash" : link.Flavor);
            var rr = gk.RouteFor(dest);
            if (rr != null) return (rr.Via, rr.Flavor);
            if (crash) return (dest, "crash");
            var up = links.Links.FirstOrDefault(l => l.Address.Zone == dest.Zone) ?? links.Links.FirstOrDefault();
            return up != null ? (up.Address, up.Flavor) : (dest, "normal");
        }

        void RouteNetmail(PktMessage m)
        {
            var (hop, flavor) = Route(m.Dest, (m.Attr & 0x0002) != 0);
            var link = links.Find(hop);
            bso.AddPacket(hop, flavor, new PktHeader { Orig = cfg.AkaFor(hop), Dest = hop, Password = link?.PacketPassword ?? "" }, new[] { m });
        }

        void FlushQueue(Dictionary<FtnAddress, List<PktMessage>> q)
        {
            foreach (var kv in q)
            {
                if (kv.Value.Count == 0) continue;
                var link = links.Find(kv.Key);
                var flavor = link?.Flavor ?? "normal";
                var hdr = new PktHeader { Orig = cfg.AkaFor(kv.Key), Dest = kv.Key, Password = link?.PacketPassword ?? "" };
                var tmp = Path.Combine(cfg.TempInbound, $"{Guid.NewGuid().ToString("N").Substring(0, 8)}.pkt");
                Directory.CreateDirectory(cfg.TempInbound);
                Pkt.Write(tmp, hdr, kv.Value);
                AddToBundle(kv.Key, flavor, tmp, hdr.Orig);
            }
        }

        /// <summary>Put a packet into the current day's ZIP bundle for a node and reference it in the flow file.</summary>
        void AddToBundle(FtnAddress dest, string flavor, string pktPath, FtnAddress our)
        {
            var nb = bso.NodeBase(dest);
            var dir = Path.GetDirectoryName(nb);
            Directory.CreateDirectory(dir);
            uint hi = (uint)((our.Net - dest.Net) & 0xFFFF), lo = (uint)((our.Node - dest.Node + our.Point - dest.Point) & 0xFFFF);
            string day = new[] { "su", "mo", "tu", "we", "th", "fr", "sa" }[(int)DateTime.Now.DayOfWeek];
            string stem = $"{hi:x4}{lo:x4}.{day}";
            string bundle = null;
            const string seq = "0123456789abcdefghijklmnopqrstuvwxyz";
            foreach (var c in seq)
            {
                var cand = Path.Combine(dir, stem + c);
                if (!File.Exists(cand)) { bundle = cand; break; }
                if (new FileInfo(cand).Length < 512 * 1024) { bundle = cand; break; }   // keep adding to an unsent bundle
            }
            bundle ??= Path.Combine(dir, stem + "z");
            // a 0-byte bundle was already sent and truncated ('#' flow entry): start it afresh
            if (File.Exists(bundle) && new FileInfo(bundle).Length == 0) File.Delete(bundle);
            using (var z = ZipFile.Open(bundle, File.Exists(bundle) ? ZipArchiveMode.Update : ZipArchiveMode.Create))
                z.CreateEntryFromFile(pktPath, Path.GetFileName(pktPath), CompressionLevel.Optimal);
            File.Delete(pktPath);
            bso.AddFile(dest, flavor, bundle, '#');
        }

        // ===================================================== SCAN (export)
        public void Scan()
        {
            lock (TossLock)
            {
                Exported = 0;
                var outQ = new Dictionary<FtnAddress, List<PktMessage>>();
                foreach (var area in cfg.MsgAreas.Where(a => a.IsEcho))
                {
                    var e = ac.FindArea(area.Number);
                    if (e == null || e.Links.Count == 0) continue;
                    var mb = new MessageBase(cfg, area);
                    foreach (var h in mb.Headers().Where(x => (x.XAttr & XAttr.Echo) != 0 && !x.Deleted))
                    {
                        var m = mb.Read(h.Index);
                        var our = area.Address ?? cfg.AkaFor(e.Links[0]);
                        if (m.Kludge("MSGID") == null) m.Kludges.Insert(0, $"MSGID: {our} {MsgIdSerial():x8}");
                        if (!m.Kludges.Any(k => k.StartsWith("PID:") || k.StartsWith("TID:"))) m.Kludges.Add($"TID: AdeptX {Version.Short}");
                        var body = m.Body.TrimEnd('\r').Split('\r').ToList();
                        if (!body.Any(l => l.StartsWith(" * Origin:")))
                        {
                            body.Add("");
                            body.Add($"--- AdeptXBBS/Win {Version.Short}");
                            var origin = string.IsNullOrEmpty(area.Origin) ? cfg.DefaultOrigin : area.Origin;
                            body.Add($" * Origin: {Str.Trunc(origin, 79 - 14 - our.ToString().Length)} ({our.ToString4D()})");
                        }
                        var seen = new HashSet<string>();
                        foreach (var l in e.Links.Where(x => x.Point == 0)) seen.Add($"{l.Net}/{l.Node}");
                        if (our.Point == 0) seen.Add($"{our.Net}/{our.Node}");
                        foreach (var t in e.Links)
                        {
                            var pm = BuildEchoPkt(e.Tag, m.From, m.To, m.Subject, m.Date, 0, m.Kludges, body, seen, new List<string>(), our, t);
                            if (!outQ.TryGetValue(t, out var list)) outQ[t] = list = new List<PktMessage>();
                            list.Add(pm);
                        }
                        dupes.Check(e.Tag.ToUpperInvariant() + "|" + m.Kludge("MSGID"));
                        // persist origin/MSGID? keep stored text untouched; just flag as scanned
                        h.XAttr = (h.XAttr & ~XAttr.Echo) | XAttr.Scanned;
                        h.Attr |= FidoAttr.Sent;
                        mb.UpdateHeader(h);
                        Exported++;
                    }
                }
                FlushQueue(outQ);

                // netmail
                foreach (var area in cfg.MsgAreas.Where(a => a.IsNet))
                {
                    var mb = new MessageBase(cfg, area);
                    foreach (var h in mb.Headers().Where(x => (x.XAttr & XAttr.Net) != 0 && (x.Attr & FidoAttr.Sent) == 0 && !x.Deleted))
                    {
                        var m = mb.Read(h.Index);
                        var our = m.Orig.Zone != 0 ? m.Orig : cfg.AkaFor(m.Dest);
                        var sb = new StringBuilder();
                        sb.Append($"\x01INTL {m.Dest.ToString3D()} {our.ToString3D()}\r");
                        if (our.Point != 0) sb.Append($"\x01FMPT {our.Point}\r");
                        if (m.Dest.Point != 0) sb.Append($"\x01TOPT {m.Dest.Point}\r");
                        if (m.Kludge("MSGID") == null) sb.Append($"\x01MSGID: {our} {MsgIdSerial():x8}\r");
                        foreach (var k in m.Kludges.Where(k => !k.StartsWith("INTL") && !k.StartsWith("FMPT") && !k.StartsWith("TOPT"))) sb.Append('\x01').Append(k).Append('\r');
                        sb.Append($"\x01TID: AdeptX {Version.Short}\r");
                        sb.Append(m.Body.TrimEnd('\r')).Append("\r\r--- AdeptXBBS/Win ").Append(Version.Short).Append('\r');
                        sb.Append($"\x01Via {our} @{DateTime.UtcNow:yyyyMMdd.HHmmss}.UTC AdeptX {Version.Short}\r");
                        var pm = new PktMessage
                        {
                            Orig = our.Clone(), Dest = m.Dest.Clone(), Attr = (ushort)(m.Attr & (FidoAttr.Private | FidoAttr.Crash | FidoAttr.File | FidoAttr.Frq | FidoAttr.Rrq | FidoAttr.Hold)),
                            DateTime = m.Date, From = m.From, To = m.To, Subject = m.Subject, Text = sb.ToString()
                        };
                        bool crash = (m.Attr & FidoAttr.Crash) != 0;
                        var (hop, flavor) = (m.Attr & FidoAttr.Hold) != 0 ? (m.Dest, "hold") : Route(m.Dest, crash);
                        var link = links.Find(hop);
                        bso.AddPacket(hop, flavor, new PktHeader { Orig = cfg.AkaFor(hop), Dest = hop, Password = link?.PacketPassword ?? "" }, new[] { pm });
                        if ((m.Attr & FidoAttr.File) != 0 && File.Exists(m.Subject.Trim()))
                            bso.AddFile(hop, flavor, m.Subject.Trim(), ' ');
                        h.Attr |= FidoAttr.Sent; h.XAttr &= ~XAttr.Net;
                        if ((h.Attr & FidoAttr.Kill) != 0) h.XAttr |= XAttr.Deleted;
                        mb.UpdateHeader(h);
                        Exported++;
                        Log.Info("Scan", $"Netmail to {m.To} at {m.Dest} via {hop} ({flavor})");
                    }
                }
                dupes.Save();
                if (Exported > 0) Log.Info("Scan", $"Exported {Exported} message(s).");
            }
        }

        static uint lastSerial;
        static readonly object SerLock = new object();
        public static uint MsgIdSerial()
        {
            lock (SerLock)
            {
                uint s = UnixTime.Now;
                if (s <= lastSerial) s = lastSerial + 1;
                lastSerial = s; return s;
            }
        }

        // ===================================================== AreaFix
        void AreaFix(PktMessage m, string body)
        {
            var link = links.Find(m.Orig);
            var reply = new StringBuilder();
            var pw = m.Subject.Trim().Split(' ')[0];
            if (link == null || string.IsNullOrEmpty(link.AreafixPassword) || !Str.Eq(pw, link.AreafixPassword))
                reply.Append("Your AreaFix request was refused: unknown link or bad password.\r");
            else
            {
                foreach (var raw in body.Split('\r'))
                {
                    var l = raw.Trim();
                    if (l.Length == 0 || l.StartsWith("---") || l.StartsWith(" * ")) continue;
                    if (l.StartsWith("%LIST", StringComparison.OrdinalIgnoreCase) || l.StartsWith("%QUERY", StringComparison.OrdinalIgnoreCase))
                    {
                        bool q = l.StartsWith("%Q", StringComparison.OrdinalIgnoreCase);
                        reply.Append(q ? "Areas you are linked to:\r" : "Available areas (* = linked):\r");
                        foreach (var e in ac.Echoes.OrderBy(x => x.Tag))
                        {
                            bool linked = e.Links.Any(x => x.Equals(m.Orig));
                            if (q && !linked) continue;
                            reply.Append(linked ? " * " : "   ").Append(e.Tag).Append('\r');
                        }
                        continue;
                    }
                    if (l.StartsWith("%")) { reply.Append(l).Append(": command not supported\r"); continue; }
                    bool remove = l.StartsWith("-");
                    var tag = l.TrimStart('+', '-').Trim();
                    var ec = ac.FindTag(tag);
                    if (ec == null) { reply.Append($"{tag}: no such area\r"); continue; }
                    if (remove) { ec.Links.RemoveAll(x => x.Equals(m.Orig)); reply.Append($"{tag}: unlinked\r"); }
                    else if (!ec.Links.Any(x => x.Equals(m.Orig))) { ec.Links.Add(m.Orig.Clone()); reply.Append($"{tag}: linked\r"); }
                    else reply.Append($"{tag}: already linked\r");
                }
                ac.Save();
            }
            var our = cfg.AkaFor(m.Orig);
            var text = $"\x01INTL {m.Orig.ToString3D()} {our.ToString3D()}\r" + (m.Orig.Point != 0 ? $"\x01TOPT {m.Orig.Point}\r" : "") +
                       $"\x01MSGID: {our} {MsgIdSerial():x8}\r" + (m.Kludge("MSGID") is string rid ? $"\x01REPLY: {rid}\r" : "") +
                       reply + "\r--- AdeptX AreaFix\r";
            var rm = new PktMessage { Orig = our.Clone(), Dest = m.Orig.Clone(), Attr = 0x0001, DateTime = Message.FtnDate(DateTime.Now), From = "AreaFix", To = m.From, Subject = "AreaFix reply", Text = text };
            RouteNetmail(rm);
            Log.Info("AreaFix", $"Processed request from {m.Orig}");
        }
    }

    /// <summary>Ring buffer of message-id hashes for dupe detection.</summary>
    public class DupeDb
    {
        readonly string file; readonly int max;
        readonly LinkedList<uint> order = new LinkedList<uint>();
        readonly HashSet<uint> set = new HashSet<uint>();
        bool dirty;
        public DupeDb(string f, int max)
        {
            file = f; this.max = Math.Max(1000, max);
            try
            {
                if (File.Exists(f))
                {
                    var b = File.ReadAllBytes(f);
                    for (int i = 0; i + 4 <= b.Length; i += 4) { var v = Bin.U32(b, i); if (set.Add(v)) order.AddLast(v); }
                }
            }
            catch { }
        }
        public bool Check(string key)
        {
            if (string.IsNullOrEmpty(key)) return false;
            var h = Crc32.Compute(key.ToUpperInvariant()) ^ (uint)key.Length * 2654435761u;
            if (set.Contains(h)) return true;
            set.Add(h); order.AddLast(h); dirty = true;
            while (order.Count > max) { set.Remove(order.First.Value); order.RemoveFirst(); }
            return false;
        }
        public void Save()
        {
            if (!dirty) return;
            try
            {
                var b = new byte[order.Count * 4]; int i = 0;
                foreach (var v in order) { Bin.W32(b, i, v); i += 4; }
                File.WriteAllBytes(file, b); dirty = false;
            }
            catch (Exception ex) { Log.Warn("Dupes", ex.Message); }
        }
    }
}
