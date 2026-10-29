// AdeptXBBS for Windows - (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software.
// FidoNet Type-2+ (FSC-0039/FSC-0048) packets, with stone-age Type-2 (FTS-0001) read compatibility.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AdeptX.Util;

namespace AdeptX.Ftn
{
    public class PktMessage
    {
        public FtnAddress Orig = new FtnAddress(), Dest = new FtnAddress();
        public ushort Attr, Cost;
        public string DateTime = "", To = "", From = "", Subject = "";
        public string Text = "";   // raw text incl. AREA:, kludges, SEEN-BY, CR line ends

        // Parsed helpers
        public string Area
        {
            get
            {
                if (Text.StartsWith("AREA:")) { int e = Text.IndexOf('\r'); return (e < 0 ? Text.Substring(5) : Text.Substring(5, e - 5)).Trim(); }
                return null;
            }
        }
        public IEnumerable<string> Lines => Text.Split('\r');
        public string Kludge(string name)
        {
            foreach (var l in Lines)
                if (l.StartsWith("\x01" + name, StringComparison.OrdinalIgnoreCase))
                {
                    var r = l.Substring(1 + name.Length);
                    return r.TrimStart(':').Trim();
                }
            return null;
        }
    }

    public class PktHeader
    {
        public FtnAddress Orig = new FtnAddress(), Dest = new FtnAddress();
        public string Password = "";
        public DateTime Created = DateTime.Now;
        public int ProductCode = 0xFE;   // 0xFE = "unregistered/other" per FTSC product list
        public bool Is2Plus;
    }

    public static class Pkt
    {
        public const int HeaderSize = 58;

        public static byte[] BuildHeader(PktHeader h)
        {
            var b = new byte[HeaderSize];
            var d = h.Created;
            Bin.W16(b, 0, h.Orig.Node); Bin.W16(b, 2, h.Dest.Node);
            Bin.W16(b, 4, d.Year); Bin.W16(b, 6, d.Month - 1); Bin.W16(b, 8, d.Day);
            Bin.W16(b, 10, d.Hour); Bin.W16(b, 12, d.Minute); Bin.W16(b, 14, d.Second);
            Bin.W16(b, 16, 0); Bin.W16(b, 18, 2);
            Bin.W16(b, 20, h.Orig.Point != 0 ? 0xFFFF : h.Orig.Net); Bin.W16(b, 22, h.Dest.Net);
            b[24] = (byte)(h.ProductCode & 0xFF); b[25] = 1;
            var pw = Cp437.GetBytes((h.Password ?? "").ToUpperInvariant());
            Buffer.BlockCopy(pw, 0, b, 26, Math.Min(8, pw.Length));
            Bin.W16(b, 34, h.Orig.Zone); Bin.W16(b, 36, h.Dest.Zone);
            Bin.W16(b, 38, h.Orig.Point != 0 ? h.Orig.Net : 0);   // auxNet (FSC-0048)
            b[40] = 0x00; b[41] = 0x01;                            // CapValid (byte-swapped)
            b[42] = (byte)(h.ProductCode >> 8); b[43] = 20;        // revision minor
            Bin.W16(b, 44, 0x0001);                                // CapWord: Type 2+
            Bin.W16(b, 46, h.Orig.Zone); Bin.W16(b, 48, h.Dest.Zone);
            Bin.W16(b, 50, h.Orig.Point); Bin.W16(b, 52, h.Dest.Point);
            Encoding.ASCII.GetBytes("ADXW").CopyTo(b, 54);
            return b;
        }

        public static PktHeader ParseHeader(byte[] b)
        {
            if (b.Length < HeaderSize) throw new InvalidDataException("short packet header");
            if (Bin.U16(b, 18) != 2) throw new InvalidDataException("not a type 2 packet");
            var h = new PktHeader();
            h.Orig.Node = Bin.U16(b, 0); h.Dest.Node = Bin.U16(b, 2);
            h.Orig.Net = Bin.U16(b, 20); h.Dest.Net = Bin.U16(b, 22);
            h.Password = Encoding.ASCII.GetString(b, 26, 8).TrimEnd('\0', ' ');
            try { h.Created = new DateTime(Bin.U16(b, 4), Bin.U16(b, 6) + 1, Bin.U16(b, 8), Bin.U16(b, 10), Bin.U16(b, 12), Bin.U16(b, 14)); } catch { }
            ushort cw = Bin.U16(b, 44), cwv = (ushort)((b[40] << 8) | b[41]);
            h.Is2Plus = cw == cwv && (cw & 1) != 0;
            if (h.Is2Plus)
            {
                h.Orig.Zone = Bin.U16(b, 46); h.Dest.Zone = Bin.U16(b, 48);
                h.Orig.Point = Bin.U16(b, 50); h.Dest.Point = Bin.U16(b, 52);
                if (h.Orig.Net == 0xFFFF && h.Orig.Point != 0) h.Orig.Net = Bin.U16(b, 38);
            }
            else
            {
                h.Orig.Zone = Bin.U16(b, 34); h.Dest.Zone = Bin.U16(b, 36);
            }
            if (h.Orig.Zone == 0) h.Orig.Zone = Bin.U16(b, 34);
            if (h.Dest.Zone == 0) h.Dest.Zone = Bin.U16(b, 36);
            return h;
        }

        static string ReadZ(Stream s, int max)
        {
            var ms = new MemoryStream();
            int c;
            while ((c = s.ReadByte()) > 0) { if (ms.Length < max) ms.WriteByte((byte)c); }
            return Cp437.GetString(ms.ToArray());
        }

        /// <summary>Read all messages in a packet file.</summary>
        public static (PktHeader header, List<PktMessage> msgs) Read(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                return Read(fs);
        }
        public static (PktHeader header, List<PktMessage> msgs) Read(Stream s)
        {
            var hb = new byte[HeaderSize];
            if (s.Read(hb, 0, HeaderSize) != HeaderSize) throw new InvalidDataException("truncated packet");
            var h = ParseHeader(hb);
            var list = new List<PktMessage>();
            var mh = new byte[14];
            while (true)
            {
                int n = s.Read(mh, 0, 2);
                if (n < 2) break;
                ushort type = Bin.U16(mh, 0);
                if (type == 0) break;
                if (type != 2) throw new InvalidDataException($"bad packed message type {type} at {s.Position - 2}");
                if (s.Read(mh, 2, 12) != 12) break;
                var m = new PktMessage();
                m.Orig.Node = Bin.U16(mh, 2); m.Dest.Node = Bin.U16(mh, 4);
                m.Orig.Net = Bin.U16(mh, 6); m.Dest.Net = Bin.U16(mh, 8);
                m.Attr = Bin.U16(mh, 10); m.Cost = Bin.U16(mh, 12);
                m.Orig.Zone = h.Orig.Zone; m.Dest.Zone = h.Dest.Zone;
                m.DateTime = ReadZ(s, 20); m.To = ReadZ(s, 36); m.From = ReadZ(s, 36); m.Subject = ReadZ(s, 72);
                m.Text = ReadZ(s, 4 * 1024 * 1024).Replace("\n", "");
                ApplyIntl(m);
                list.Add(m);
            }
            return (h, list);
        }

        /// <summary>Apply INTL / FMPT / TOPT kludges (netmail) to the message addresses.</summary>
        public static void ApplyIntl(PktMessage m)
        {
            var intl = m.Kludge("INTL");
            if (intl != null)
            {
                var p = intl.Split(' ');
                if (p.Length >= 2 && FtnAddress.TryParse(p[0], out var d) && FtnAddress.TryParse(p[1], out var o))
                { m.Dest.Zone = d.Zone; m.Dest.Net = d.Net; m.Dest.Node = d.Node; m.Orig.Zone = o.Zone; m.Orig.Net = o.Net; m.Orig.Node = o.Node; }
            }
            var fmpt = m.Kludge("FMPT"); if (fmpt != null) m.Orig.Point = (ushort)Str.ToInt(fmpt);
            var topt = m.Kludge("TOPT"); if (topt != null) m.Dest.Point = (ushort)Str.ToInt(topt);
        }

        public static byte[] PackMessage(PktMessage m)
        {
            var ms = new MemoryStream();
            var b = new byte[14];
            Bin.W16(b, 0, 2); Bin.W16(b, 2, m.Orig.Node); Bin.W16(b, 4, m.Dest.Node);
            Bin.W16(b, 6, m.Orig.Net); Bin.W16(b, 8, m.Dest.Net); Bin.W16(b, 10, m.Attr); Bin.W16(b, 12, m.Cost);
            ms.Write(b, 0, 14);
            void Z(string s, int max) { var x = Cp437.GetBytes(Str.Trunc(s ?? "", max - 1)); ms.Write(x, 0, x.Length); ms.WriteByte(0); }
            Z(m.DateTime, 20); Z(m.To, 36); Z(m.From, 36); Z(m.Subject, 72);
            var t = Cp437.GetBytes((m.Text ?? "").Replace("\r\n", "\r").Replace('\n', '\r').Replace("\0", ""));
            ms.Write(t, 0, t.Length); ms.WriteByte(0);
            return ms.ToArray();
        }

        public static void Write(string path, PktHeader h, IEnumerable<PktMessage> msgs)
        {
            using (var fs = File.Create(path))
            {
                var hb = BuildHeader(h); fs.Write(hb, 0, hb.Length);
                foreach (var m in msgs) { var mb = PackMessage(m); fs.Write(mb, 0, mb.Length); }
                fs.WriteByte(0); fs.WriteByte(0);
            }
        }

        /// <summary>Append messages to an existing packet (or create it). Used for BSO .?ut netmail packets.</summary>
        public static void Append(string path, PktHeader h, IEnumerable<PktMessage> msgs)
        {
            if (!File.Exists(path) || new FileInfo(path).Length < HeaderSize + 2) { Write(path, h, msgs); return; }
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite))
            {
                fs.Seek(-2, SeekOrigin.End);
                if (fs.ReadByte() == 0 && fs.ReadByte() == 0) fs.Seek(-2, SeekOrigin.End); else fs.Seek(0, SeekOrigin.End);
                foreach (var m in msgs) { var mb = PackMessage(m); fs.Write(mb, 0, mb.Length); }
                fs.WriteByte(0); fs.WriteByte(0);
                fs.SetLength(fs.Position);
            }
        }
    }
}
