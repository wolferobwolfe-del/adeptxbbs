// AdeptXBBS for Windows - (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software.
// Built-in XMODEM (checksum/CRC/1K), YMODEM batch and YMODEM-G file transfer over the caller's connection.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using AdeptX.Util;

namespace AdeptX.Bbs
{
    public class XYModem
    {
        const byte SOH = 1, STX = 2, EOT = 4, ACK = 6, NAK = 0x15, CAN = 0x18, CRC = (byte)'C', G = (byte)'G', SUB = 0x1A;
        readonly Terminal t;
        public string Error = "";
        public XYModem(Terminal term) { t = term; }

        static ushort Crc16(byte[] d, int off, int len)
        {
            ushort crc = 0;
            for (int i = off; i < off + len; i++)
            {
                crc ^= (ushort)(d[i] << 8);
                for (int k = 0; k < 8; k++) crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ 0x1021) : (ushort)(crc << 1);
            }
            return crc;
        }
        void Cancel() { var c = new byte[] { CAN, CAN, CAN, CAN, CAN, 8, 8, 8, 8, 8 }; t.SendBinary(c, 0, c.Length); }
        bool UserCancelled(int b) => b == CAN && t.GetByte(1000) == CAN;

        // ======================================================== SEND
        /// <summary>Wait for receiver's start char: returns 'C', 'G', NAK, or -1.</summary>
        int WaitStart(int seconds)
        {
            var until = DateTime.UtcNow.AddSeconds(seconds);
            while (DateTime.UtcNow < until)
            {
                int b = t.GetByte(1000);
                if (b == CRC || b == NAK || b == G) return b;
                if (b == CAN && UserCancelled(b)) return -2;
            }
            return -1;
        }

        bool SendBlock(byte num, byte[] data, int off, int len, int blockSize, bool crc, bool streaming)
        {
            var pkt = new byte[3 + blockSize + (crc ? 2 : 1)];
            pkt[0] = blockSize == 1024 ? STX : SOH; pkt[1] = num; pkt[2] = (byte)~num;
            for (int i = 0; i < blockSize; i++) pkt[3 + i] = i < len ? data[off + i] : SUB;
            if (crc) { var c = Crc16(pkt, 3, blockSize); pkt[3 + blockSize] = (byte)(c >> 8); pkt[4 + blockSize] = (byte)c; }
            else { byte s = 0; for (int i = 0; i < blockSize; i++) s += pkt[3 + i]; pkt[3 + blockSize] = s; }
            for (int tries = 0; tries < 10; tries++)
            {
                t.SendBinary(pkt, 0, pkt.Length);
                if (streaming) return true;
                int r = t.GetByte(10000);
                if (r == ACK) return true;
                if (r == CAN && UserCancelled(r)) { Error = "cancelled by receiver"; return false; }
                if (r == CRC && num <= 1) continue; // receiver missed block 0/1
            }
            Error = "too many retries";
            return false;
        }

        bool SendEot(bool streaming)
        {
            for (int i = 0; i < 10; i++)
            {
                t.SendBinary(new[] { EOT }, 0, 1);
                int r = t.GetByte(5000);
                if (r == ACK) return true;
                if (r == NAK) continue;
                if (streaming && r < 0) return true;
            }
            return false;
        }

        public bool XSend(string path, bool oneK)
        {
            int start = WaitStart(60);
            if (start < 0) { Error = start == -2 ? "cancelled" : "receiver did not start"; return false; }
            bool crc = start != NAK;
            int bs = oneK && crc ? 1024 : 128;
            var data = File.ReadAllBytes(path);
            byte num = 1;
            for (int off = 0; off < data.Length; off += bs, num++)
                if (!SendBlock(num, data, off, Math.Min(bs, data.Length - off), bs, crc, false)) { Cancel(); return false; }
            return SendEot(false);
        }

        public bool YSend(IList<string> files, Action<string, bool> onFile)
        {
            foreach (var f in files)
            {
                int start = WaitStart(60);
                if (start < 0) { Error = "receiver did not start"; return false; }
                bool g = start == G;
                var fi = new FileInfo(f);
                var hdr = Encoding.ASCII.GetBytes($"{fi.Name.ToLowerInvariant()}\0{fi.Length} {Convert.ToString((long)UnixTime.ToUnix(fi.LastWriteTimeUtc), 8)} 100644\0");
                var b0 = new byte[hdr.Length > 128 ? 1024 : 128];
                Buffer.BlockCopy(hdr, 0, b0, 0, Math.Min(hdr.Length, b0.Length));
                if (!SendBlock(0, b0, 0, b0.Length, b0.Length, true, false) && !g) { Cancel(); onFile?.Invoke(f, false); return false; }
                int s2 = WaitStart(30);
                if (s2 < 0) { Error = "receiver did not start data"; onFile?.Invoke(f, false); return false; }
                var data = File.ReadAllBytes(f);
                byte num = 1;
                bool ok = true;
                for (int off = 0; off < data.Length; off += 1024, num++)
                {
                    int len = Math.Min(1024, data.Length - off);
                    int bs = len <= 128 ? 128 : 1024;
                    if (!SendBlock(num, data, off, len, bs, true, g)) { ok = false; break; }
                }
                if (!ok) { Cancel(); onFile?.Invoke(f, false); return false; }
                ok = SendEot(g);
                onFile?.Invoke(f, ok);
                if (!ok) return false;
            }
            // end of batch: empty block 0
            if (WaitStart(30) >= 0) SendBlock(0, new byte[128], 0, 128, 128, true, false);
            return true;
        }

        // ======================================================== RECEIVE
        /// <summary>Receive one block; returns (num, data) or null. ret code: 1 ok, 0 EOT, -1 error, -2 cancel.</summary>
        int RecvBlock(bool crc, out byte num, out byte[] data, int timeoutMs)
        {
            num = 0; data = null;
            int h = t.GetByte(timeoutMs);
            if (h < 0) return -1;
            if (h == EOT) return 0;
            if (h == CAN) return UserCancelled(h) ? -2 : -1;
            int size = h == STX ? 1024 : h == SOH ? 128 : 0;
            if (size == 0) return -1;
            int n1 = t.GetByte(2000), n2 = t.GetByte(2000);
            if (n1 < 0 || n2 < 0 || (byte)n1 != (byte)~n2) { Drain(); return -1; }
            var buf = new byte[size + (crc ? 2 : 1)];
            for (int i = 0; i < buf.Length; i++) { int b = t.GetByte(3000); if (b < 0) return -1; buf[i] = (byte)b; }
            if (crc) { if (Crc16(buf, 0, size) != (ushort)((buf[size] << 8) | buf[size + 1])) return -1; }
            else { byte s = 0; for (int i = 0; i < size; i++) s += buf[i]; if (s != buf[size]) return -1; }
            num = (byte)n1; data = new byte[size]; Buffer.BlockCopy(buf, 0, data, 0, size);
            return 1;
        }
        void Drain() { while (t.GetByte(300) >= 0) { } }

        public bool XReceive(string path)
        {
            using (var fs = File.Create(path))
            {
                byte expect = 1; int errors = 0; bool crc = true; bool started = false;
                for (int i = 0; i < 20 && !started; i++)
                {
                    t.SendBinary(new[] { crc ? CRC : NAK }, 0, 1);
                    int r = RecvBlock(crc, out var num, out var data, 3000);
                    if (r == -2) { Error = "cancelled"; return false; }
                    if (r == 1) { started = true; if (num == expect) { fs.Write(data, 0, data.Length); expect++; } t.SendBinary(new[] { ACK }, 0, 1); }
                    if (i == 8) crc = false;
                }
                if (!started) { Error = "sender did not start"; return false; }
                while (true)
                {
                    int r = RecvBlock(crc, out var num, out var data, 10000);
                    if (r == 0) { t.SendBinary(new[] { ACK }, 0, 1); break; }
                    if (r == -2) { Error = "cancelled"; return false; }
                    if (r < 0) { if (++errors > 10) { Cancel(); Error = "too many errors"; return false; } t.SendBinary(new[] { NAK }, 0, 1); continue; }
                    if (num == expect) { fs.Write(data, 0, data.Length); expect++; errors = 0; }
                    t.SendBinary(new[] { ACK }, 0, 1);
                }
                // strip trailing SUB padding
                long len = fs.Length;
                fs.Flush();
                fs.Seek(Math.Max(0, len - 1024), SeekOrigin.Begin);
                var tail = new byte[len - fs.Position]; fs.Read(tail, 0, tail.Length);
                int cut = tail.Length; while (cut > 0 && tail[cut - 1] == SUB) cut--;
                fs.SetLength(len - (tail.Length - cut));
            }
            return true;
        }

        /// <summary>YMODEM batch receive into dir. Returns list of received file paths.</summary>
        public List<string> YReceive(string dir, bool g, long maxBytes)
        {
            var got = new List<string>();
            while (true)
            {
                byte[] hdr = null; byte num = 0;
                for (int i = 0; i < 20; i++)
                {
                    t.SendBinary(new[] { g ? G : CRC }, 0, 1);
                    int r = RecvBlock(true, out num, out hdr, 3000);
                    if (r == 1 && num == 0) break;
                    if (r == -2) { Error = "cancelled"; return got; }
                    if (r == 0) { t.SendBinary(new[] { ACK }, 0, 1); }
                    hdr = null;
                }
                if (hdr == null) { if (got.Count == 0) Error = "sender did not start"; return got; }
                t.SendBinary(new[] { ACK }, 0, 1);
                int z = Array.IndexOf(hdr, (byte)0);
                if (z <= 0) return got;  // end of batch
                var name = Path.GetFileName(Encoding.ASCII.GetString(hdr, 0, z).Replace('/', Path.DirectorySeparatorChar));
                foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
                var info = Encoding.ASCII.GetString(hdr, z + 1, Math.Max(0, Array.IndexOf(hdr, (byte)0, z + 1) - z - 1)).Split(' ');
                long size = info.Length > 0 && long.TryParse(info[0], out var sz) ? sz : -1;
                if (size > maxBytes && maxBytes > 0) { Cancel(); Error = $"{name} is larger than allowed"; return got; }
                var path = Path.Combine(dir, name);
                if (File.Exists(path)) path = Path.Combine(dir, Path.GetFileNameWithoutExtension(name) + "." + DateTime.Now.Ticks % 1000 + Path.GetExtension(name));
                long written = 0; byte expect = 1; int errors = 0;
                using (var fs = File.Create(path))
                {
                    t.SendBinary(new[] { g ? G : CRC }, 0, 1);
                    while (true)
                    {
                        int r = RecvBlock(true, out num, out var data, 10000);
                        if (r == 0)
                        {
                            t.SendBinary(new[] { g ? ACK : NAK }, 0, 1);
                            if (!g) { int r2 = t.GetByte(5000); }
                            t.SendBinary(new[] { ACK }, 0, 1);
                            break;
                        }
                        if (r == -2) { Error = "cancelled"; fs.Dispose(); File.Delete(path); return got; }
                        if (r < 0)
                        {
                            if (g) { Cancel(); Error = "error in YMODEM-G stream"; fs.Dispose(); File.Delete(path); return got; }
                            if (++errors > 10) { Cancel(); Error = "too many errors"; fs.Dispose(); File.Delete(path); return got; }
                            t.SendBinary(new[] { NAK }, 0, 1); continue;
                        }
                        if (num == expect)
                        {
                            int len = size >= 0 ? (int)Math.Min(data.Length, Math.Max(0, size - written)) : data.Length;
                            fs.Write(data, 0, len); written += len; expect++; errors = 0;
                        }
                        if (!g) t.SendBinary(new[] { ACK }, 0, 1);
                    }
                }
                got.Add(path);
            }
        }
    }
}
