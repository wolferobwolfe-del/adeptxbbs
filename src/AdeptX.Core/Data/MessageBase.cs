// AdeptXBBS for Windows - (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software.
// AdeptXBBS message base: <Area>.Data (XMSG headers), <Area>.Text (text), <Area>.Index, <Area>.LMR (lastread).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using AdeptX.Config;
using AdeptX.Ftn;
using AdeptX.Util;

namespace AdeptX.Data
{
    [Flags]
    public enum FidoAttr : ushort
    {
        Private = 0x1, Crash = 0x2, Read = 0x4, Sent = 0x8, File = 0x10, Fwd = 0x20, Orphan = 0x40, Kill = 0x80,
        Local = 0x100, Hold = 0x200, Xx2 = 0x400, Frq = 0x800, Rrq = 0x1000, Cpt = 0x2000, Arq = 0x4000, Urq = 0x8000
    }
    [Flags]
    public enum XAttr : ushort
    {
        Deleted = 0x1, Anon = 0x2, Echo = 0x4, Net = 0x8, Hold = 0x10, Host = 0x20, Scanned = 0x40, Keep = 0x80,
        Treated = 0x100, Packed = 0x200, GScan = 0x400, RScan = 0x800, Archived = 0x4000, Tagged = 0x8000
    }

    public class Message
    {
        public int Index = -1;          // record index in .Data
        public uint MsgNum;
        public string From = "", To = "", Subject = "", Date = "";
        public uint TimeRecv, TimesRead;
        public DateTime Written = DateTime.Now;
        public FtnAddress Orig = new FtnAddress(), Dest = new FtnAddress();
        public FidoAttr Attr;
        public XAttr XAttr;
        public ushort Cost;
        public uint BFlags, CFlags;
        public uint OrigMsg;
        public string Body = "";        // lines separated by \r (FTN style)
        public List<string> Kludges = new List<string>();   // without leading ^A ("MSGID: ...", "INTL ...")
        public List<string> SeenBy = new List<string>();    // "SEEN-BY: ..." lines (without prefix)
        internal long TextStart, MiscStart; internal uint TextLen, MiscLen;

        public bool Deleted => (XAttr & XAttr.Deleted) != 0;
        public bool Private => (Attr & FidoAttr.Private) != 0;
        public string Kludge(string name)
        {
            foreach (var k in Kludges)
                if (k.StartsWith(name, StringComparison.OrdinalIgnoreCase) && (k.Length == name.Length || k[name.Length] == ':' || k[name.Length] == ' '))
                    return k.Substring(name.Length).TrimStart(':').Trim();
            return null;
        }
        public void SetKludge(string name, string value)
        {
            Kludges.RemoveAll(k => k.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase) || k.StartsWith(name + " ", StringComparison.OrdinalIgnoreCase));
            if (value != null) Kludges.Add(name.EndsWith(":") ? name + " " + value : (IsColonKludge(name) ? name + ": " + value : name + " " + value));
        }
        static bool IsColonKludge(string n) => !(Str.Eq(n, "INTL") || Str.Eq(n, "FMPT") || Str.Eq(n, "TOPT"));

        public static string FtnDate(DateTime d) =>
            d.ToString("dd MMM yy  HH:mm:ss", CultureInfo.InvariantCulture);
        public static DateTime ParseFtnDate(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return DateTime.MinValue;
            s = s.Trim();
            string[] fmts = { "dd MMM yy  HH:mm:ss", "d MMM yy  HH:mm:ss", "dd MMM yy HH:mm:ss", "ddd dd MMM yy HH:mm", "ddd d MMM yy HH:mm", "dd MMM yyyy HH:mm:ss", "ddd, dd MMM yyyy HH:mm:ss" };
            if (DateTime.TryParseExact(s, fmts, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var d)) return d;
            if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out d)) return d;
            return DateTime.MinValue;
        }
        /// <summary>Body text with CRLF line breaks, without kludges.</summary>
        public string BodyCrLf => Body.Replace("\r\n", "\r").Replace("\n", "\r").Replace("\r", "\r\n");
    }

    public class MessageBase
    {
        static readonly Dictionary<string, object> Locks = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        static object LockFor(string p) { lock (Locks) { if (!Locks.TryGetValue(p, out var o)) Locks[p] = o = new object(); return o; } }

        public readonly MessageArea Area;
        public readonly string BasePath;   // dir\Name (no extension)
        readonly StructLayout L, IL;
        readonly object sync;

        public MessageBase(AdeptConfig cfg, MessageArea area)
        {
            Area = area;
            var dir = string.IsNullOrWhiteSpace(area.Path) ? cfg.MsgBaseDir : PathFix.Resolve(cfg.Root, area.Path);
            Directory.CreateDirectory(dir);
            BasePath = Path.Combine(dir, SafeName(area.Name));
            L = HeaderLayout(cfg.PackedStructs);
            IL = IndexLayout(cfg.PackedStructs);
            sync = LockFor(BasePath);
        }
        static string SafeName(string n)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) n = n.Replace(c, '_');
            return n;
        }
        string DataFile => BasePath + ".Data";
        string TextFile => BasePath + ".Text";
        string IndexFile => BasePath + ".Index";
        string LmrFile => BasePath + ".LMR";

        public static StructLayout HeaderLayout(bool packed) => new StructLayout(packed)
            .U8("MajorVersion").U8("MinorVersion").U16("StructLen").Chars("from", 60).Chars("to", 60).Chars("subj", 70)
            .Chars("date", 35).Chars("indate", 4).U32("msgnum").U32("timesread").U32("timerecv").U32("length").U32("start")
            .U32("OrigMsg").U32("miscdatlen").U32("miscdatstart").U16("o_zone").U16("o_net").U16("o_node").U16("o_point")
            .U16("d_zone").U16("d_net").U16("d_node").U16("d_point").U16("cost").U16("fflags").U16("xflags")
            .U32("bflags").U32("cflags");
        public static StructLayout IndexLayout(bool packed) => new StructLayout(packed)
            .U16("to").U16("from").U16("subj").U32("msgidcrc").U32("msgidserialno").U32("replycrc").U32("replyserialno");

        public int RecordSize => L.Size;

        public int Count { get { lock (sync) return File.Exists(DataFile) ? (int)(new FileInfo(DataFile).Length / L.Size) : 0; } }

        Message FromRec(Rec r, int idx)
        {
            var m = new Message
            {
                Index = idx, MsgNum = r.U("msgnum"), From = r.S("from"), To = r.S("to"), Subject = r.S("subj"), Date = r.S("date"),
                TimesRead = r.U("timesread"), TimeRecv = r.U("timerecv"), OrigMsg = r.U("OrigMsg"),
                Orig = new FtnAddress((int)r.U("o_zone"), (int)r.U("o_net"), (int)r.U("o_node"), (int)r.U("o_point")),
                Dest = new FtnAddress((int)r.U("d_zone"), (int)r.U("d_net"), (int)r.U("d_node"), (int)r.U("d_point")),
                Cost = (ushort)r.U("cost"), Attr = (FidoAttr)r.U("fflags"), XAttr = (XAttr)r.U("xflags"), BFlags = r.U("bflags"), CFlags = r.U("cflags"),
                TextStart = r.I("start"), TextLen = r.U("length"), MiscStart = r.U("miscdatstart"), MiscLen = r.U("miscdatlen")
            };
            m.Written = Message.ParseFtnDate(m.Date);
            return m;
        }
        void ToRec(Message m, Rec r)
        {
            r.U("MajorVersion", 1); r.U("MinorVersion", 0); r.U("StructLen", L.Size);
            r.S("from", m.From); r.S("to", m.To); r.S("subj", m.Subject); r.S("date", m.Date);
            var now = DateTime.Now;
            r.B[L.Off("indate")] = (byte)(now.Year - 1900 > 255 ? now.Year % 100 : now.Year - 1900);
            r.B[L.Off("indate") + 1] = (byte)now.Month; r.B[L.Off("indate") + 2] = (byte)now.Day; r.B[L.Off("indate") + 3] = 0;
            r.U("msgnum", m.MsgNum); r.U("timesread", m.TimesRead); r.U("timerecv", m.TimeRecv);
            r.U("length", m.TextLen); r.U("start", m.TextStart); r.U("OrigMsg", m.OrigMsg);
            r.U("miscdatlen", m.MiscLen); r.U("miscdatstart", m.MiscStart);
            r.U("o_zone", m.Orig.Zone); r.U("o_net", m.Orig.Net); r.U("o_node", m.Orig.Node); r.U("o_point", m.Orig.Point);
            r.U("d_zone", m.Dest.Zone); r.U("d_net", m.Dest.Net); r.U("d_node", m.Dest.Node); r.U("d_point", m.Dest.Point);
            r.U("cost", m.Cost); r.U("fflags", (ushort)m.Attr); r.U("xflags", (ushort)m.XAttr); r.U("bflags", m.BFlags); r.U("cflags", m.CFlags);
        }

        /// <summary>All headers (no text). Fast scans for lists/new mail counts.</summary>
        public List<Message> Headers()
        {
            lock (sync)
            {
                var r = new List<Message>();
                if (!File.Exists(DataFile)) return r;
                var data = ReadAllShared(DataFile);
                for (int i = 0; i + L.Size <= data.Length; i += L.Size)
                {
                    var b = new byte[L.Size]; Buffer.BlockCopy(data, i, b, 0, L.Size);
                    r.Add(FromRec(new Rec(L, b), i / L.Size));
                }
                return r;
            }
        }
        static byte[] ReadAllShared(string f)
        {
            using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var b = new byte[fs.Length]; int n = 0;
                while (n < b.Length) { int k = fs.Read(b, n, b.Length - n); if (k <= 0) break; n += k; }
                return b;
            }
        }

        public Message ReadHeader(int idx)
        {
            lock (sync)
            {
                if (!File.Exists(DataFile)) return null;
                using (var fs = new FileStream(DataFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if ((long)(idx + 1) * L.Size > fs.Length || idx < 0) return null;
                    var b = new byte[L.Size]; fs.Seek((long)idx * L.Size, SeekOrigin.Begin); fs.Read(b, 0, b.Length);
                    return FromRec(new Rec(L, b), idx);
                }
            }
        }

        public Message Read(int idx)
        {
            var m = ReadHeader(idx);
            if (m != null) LoadText(m);
            return m;
        }
        public Message ReadByNum(uint num)
        {
            var h = Headers().FirstOrDefault(x => x.MsgNum == num);
            return h == null ? null : Read(h.Index);
        }

        public void LoadText(Message m)
        {
            lock (sync)
            {
                if (!File.Exists(TextFile)) return;
                using (var fs = new FileStream(TextFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    string Get(long start, uint len)
                    {
                        if (len == 0 || start < 0 || start >= fs.Length) return "";
                        len = (uint)Math.Min(len, fs.Length - start);
                        var b = new byte[len]; fs.Seek(start, SeekOrigin.Begin); fs.Read(b, 0, b.Length);
                        int z = Array.IndexOf(b, (byte)0); if (z >= 0) Array.Resize(ref b, z);
                        return Cp437.GetString(b);
                    }
                    if ((m.XAttr & XAttr.Packed) != 0)
                    {
                        m.Body = "[This message was LZSS-compressed by OS/2 AdeptXBBS and cannot be displayed. Run XMSG with the U option on OS/2 to uncompress it.]";
                    }
                    else
                    {
                        var body = Get(m.TextStart, m.TextLen);
                        SplitControl(body, m, true);
                    }
                    var misc = Get(m.MiscStart, m.MiscLen);
                    if (misc.Length > 0) SplitControl(misc, m, false);
                }
            }
        }

        /// <summary>Separates ^A kludges and SEEN-BY lines from text.</summary>
        static void SplitControl(string text, Message m, bool isBody)
        {
            var sb = new StringBuilder();
            foreach (var raw in text.Replace("\r\n", "\r").Replace('\n', '\r').Split('\r'))
            {
                if (raw.StartsWith("\x01")) { m.Kludges.Add(raw.Substring(1)); continue; }
                if (raw.StartsWith("SEEN-BY:")) { m.SeenBy.Add(raw.Substring(8).Trim()); continue; }
                if (isBody) sb.Append(raw).Append('\r');
            }
            if (isBody)
            {
                var b = sb.ToString();
                while (b.EndsWith("\r\r")) b = b.Substring(0, b.Length - 1);
                m.Body = b;
            }
        }

        static ushort Checksum(string s) { int sum = 0; foreach (var c in (s ?? "").ToUpperInvariant()) sum += c; return (ushort)sum; }

        /// <summary>Append a new message. Assigns MsgNum. Returns the message number.</summary>
        public uint Append(Message m)
        {
            lock (sync)
            {
                var heads = Headers();
                m.MsgNum = heads.Count == 0 ? 1 : heads.Max(h => h.MsgNum) + 1;
                if (string.IsNullOrEmpty(m.Date)) m.Date = Message.FtnDate(m.Written == DateTime.MinValue ? DateTime.Now : m.Written);
                var body = (m.Body ?? "").Replace("\r\n", "\r").Replace('\n', '\r');
                if (!body.EndsWith("\r")) body += "\r";
                var misc = new StringBuilder();
                foreach (var k in m.Kludges) misc.Append('\x01').Append(k).Append('\r');
                foreach (var s in m.SeenBy) misc.Append("SEEN-BY: ").Append(s).Append('\r');
                using (var fs = new FileStream(TextFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite))
                {
                    fs.Seek(0, SeekOrigin.End);
                    var bb = Cp437.GetBytes(body);
                    m.TextStart = fs.Position; m.TextLen = (uint)bb.Length;
                    fs.Write(bb, 0, bb.Length);
                    if (misc.Length > 0)
                    {
                        var mb = Cp437.GetBytes(misc.ToString());
                        m.MiscStart = fs.Position; m.MiscLen = (uint)mb.Length;
                        fs.Write(mb, 0, mb.Length);
                    }
                    else { m.MiscStart = 0; m.MiscLen = 0; }
                }
                var r = new Rec(L); ToRec(m, r);
                using (var fs = new FileStream(DataFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite))
                {
                    long n = fs.Length / L.Size;
                    fs.Seek(n * L.Size, SeekOrigin.Begin);
                    fs.Write(r.B, 0, r.B.Length);
                    m.Index = (int)n;
                }
                WriteIndex(m);
                return m.MsgNum;
            }
        }

        void WriteIndex(Message m)
        {
            var ir = new Rec(IL);
            ir.U("to", Checksum(m.To)); ir.U("from", Checksum(m.From)); ir.U("subj", Checksum(m.Subject));
            var msgid = m.Kludge("MSGID"); var reply = m.Kludge("REPLY");
            (uint crc, uint serial) Split(string id)
            {
                if (string.IsNullOrEmpty(id)) return (0, 0);
                var p = id.Trim().Split(' ');
                uint ser = p.Length > 1 ? Str.ToUInt("0x" + p[p.Length - 1]) : 0;
                return (Crc32.Compute(p[0]), ser);
            }
            var a = Split(msgid); var b = Split(reply);
            ir.U("msgidcrc", a.crc); ir.U("msgidserialno", a.serial); ir.U("replycrc", b.crc); ir.U("replyserialno", b.serial);
            using (var fs = new FileStream(IndexFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                fs.Seek((long)m.Index * IL.Size, SeekOrigin.Begin);
                fs.Write(ir.B, 0, ir.B.Length);
            }
        }

        /// <summary>Rewrites a header in place (flags, times read, etc).</summary>
        public void UpdateHeader(Message m)
        {
            lock (sync)
            {
                if (m.Index < 0) return;
                var r = new Rec(L); ToRec(m, r);
                using (var fs = new FileStream(DataFile, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
                {
                    fs.Seek((long)m.Index * L.Size, SeekOrigin.Begin);
                    fs.Write(r.B, 0, r.B.Length);
                }
            }
        }

        public void Delete(Message m) { m.XAttr |= XAttr.Deleted; UpdateHeader(m); }

        // ---- lastread (.LMR): one 32-bit message number per user record ----
        public uint GetLastRead(int userRec)
        {
            lock (sync)
            {
                if (!File.Exists(LmrFile) || userRec < 0) return 0;
                using (var fs = new FileStream(LmrFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if ((userRec + 1) * 4L > fs.Length) return 0;
                    var b = new byte[4]; fs.Seek(userRec * 4L, SeekOrigin.Begin); fs.Read(b, 0, 4);
                    return Bin.U32(b, 0);
                }
            }
        }
        public void SetLastRead(int userRec, uint num)
        {
            if (userRec < 0) return;
            lock (sync)
            {
                using (var fs = new FileStream(LmrFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite))
                {
                    if (fs.Length < userRec * 4L) fs.SetLength(userRec * 4L);
                    var b = new byte[4]; Bin.W32(b, 0, num);
                    fs.Seek(userRec * 4L, SeekOrigin.Begin); fs.Write(b, 0, 4);
                }
            }
        }

        public uint HighMsgNum() { var h = Headers(); return h.Count == 0 ? 0 : h.Max(x => x.MsgNum); }

        /// <summary>Removes deleted messages, renumbers nothing (msg numbers are kept), rebuilds .Text and .Index.</summary>
        public int Pack(int keepLast = 0, int maxAgeDays = 0)
        {
            lock (sync)
            {
                var all = Headers();
                foreach (var m in all) LoadText(m);
                var keep = all.Where(m => !m.Deleted).ToList();
                if (maxAgeDays > 0)
                    keep = keep.Where(m => (m.XAttr & XAttr.Keep) != 0 || m.Written == DateTime.MinValue || (DateTime.Now - m.Written).TotalDays <= maxAgeDays).ToList();
                if (keepLast > 0 && keep.Count > keepLast)
                    keep = keep.Skip(keep.Count - keepLast).ToList();
                int removed = all.Count - keep.Count;
                if (removed == 0) return 0;
                foreach (var f in new[] { DataFile, TextFile, IndexFile }) { if (File.Exists(f)) File.Copy(f, f + ".Bak", true); File.Delete(f); }
                foreach (var m in keep)
                {
                    var num = m.MsgNum;
                    // Append() assigns numbers sequentially; preserve the original number instead.
                    AppendRaw(m, num);
                }
                return removed;
            }
        }
        void AppendRaw(Message m, uint num)
        {
            var body = (m.Body ?? "").Replace("\r\n", "\r");
            var misc = new StringBuilder();
            foreach (var k in m.Kludges) misc.Append('\x01').Append(k).Append('\r');
            foreach (var s in m.SeenBy) misc.Append("SEEN-BY: ").Append(s).Append('\r');
            using (var fs = new FileStream(TextFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                fs.Seek(0, SeekOrigin.End);
                var bb = Cp437.GetBytes(body); m.TextStart = fs.Position; m.TextLen = (uint)bb.Length; fs.Write(bb, 0, bb.Length);
                if (misc.Length > 0) { var mb = Cp437.GetBytes(misc.ToString()); m.MiscStart = fs.Position; m.MiscLen = (uint)mb.Length; fs.Write(mb, 0, mb.Length); }
                else { m.MiscStart = 0; m.MiscLen = 0; }
            }
            m.MsgNum = num;
            var r = new Rec(L); ToRec(m, r);
            using (var fs = new FileStream(DataFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                long n = fs.Length / L.Size; fs.Seek(n * L.Size, SeekOrigin.Begin); fs.Write(r.B, 0, r.B.Length); m.Index = (int)n;
            }
            WriteIndex(m);
        }
    }
}
