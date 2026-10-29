// AdeptXBBS for Windows - (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software.
// binkp/1.1 mailer (FTS-1026) with extensions: CRAM-MD5/CRAM-SHA1 (FTS-1027), NR, ND/NDA, MB (multiple batches),
// CRYPT (binkd stream encryption), EXTCMD + GZ compression, file requests via Adept *.OK lists. IPv4 + IPv6.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using AdeptX.Config;
using AdeptX.Util;

namespace AdeptX.Ftn
{
    public enum BinkpCmd : byte { M_NUL = 0, M_ADR = 1, M_PWD = 2, M_FILE = 3, M_OK = 4, M_EOB = 5, M_GOT = 6, M_ERR = 7, M_BSY = 8, M_GET = 9, M_SKIP = 10 }

    /// <summary>binkd-compatible "CRYPT" stream cipher (PKZIP traditional encryption key schedule).</summary>
    public sealed class BinkpCrypt
    {
        static readonly uint[] T = MakeTable();
        static uint[] MakeTable()
        {
            var t = new uint[256];
            for (uint i = 0; i < 256; i++) { uint c = i; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1; t[i] = c; }
            return t;
        }
        uint k0 = 305419896, k1 = 591751049, k2 = 878082192;
        static uint Crc(uint c, byte b) => T[(c ^ b) & 0xFF] ^ (c >> 8);
        void Update(byte c)
        {
            k0 = Crc(k0, c);
            k1 += k0 & 0xFF;
            k1 = k1 * 134775813 + 1;
            k2 = Crc(k2, (byte)(k1 >> 24));
        }
        byte KeyByte() { uint t = (k2 | 2) & 0xFFFF; return (byte)((t * (t ^ 1)) >> 8); }
        public BinkpCrypt(string pw, bool dashPrefix)
        {
            if (dashPrefix) Update((byte)'-');
            foreach (var b in Encoding.ASCII.GetBytes(pw ?? "")) Update(b);
        }
        public void Encrypt(byte[] buf, int off, int len) { for (int i = off; i < off + len; i++) { byte c = buf[i]; byte t = KeyByte(); Update(c); buf[i] = (byte)(c ^ t); } }
        public void Decrypt(byte[] buf, int off, int len) { for (int i = off; i < off + len; i++) { byte c = (byte)(buf[i] ^ KeyByte()); Update(c); buf[i] = c; } }
    }

    /// <summary>Blocking byte pipe used to feed incoming GZ data frames to an inflater thread.</summary>
    sealed class FramePipe : Stream
    {
        readonly Queue<byte[]> q = new Queue<byte[]>(); byte[] cur; int curPos; bool closed;
        readonly object o = new object();
        public void Feed(byte[] b) { lock (o) { q.Enqueue(b); Monitor.PulseAll(o); } }
        public void Finish() { lock (o) { closed = true; Monitor.PulseAll(o); } }
        public bool Drained { get { lock (o) return q.Count == 0 && (cur == null || curPos >= cur.Length); } }
        public override int Read(byte[] buffer, int offset, int count)
        {
            lock (o)
            {
                while (cur == null || curPos >= cur.Length)
                {
                    if (q.Count > 0) { cur = q.Dequeue(); curPos = 0; continue; }
                    Monitor.PulseAll(o);
                    if (closed) return 0;
                    Monitor.Wait(o, 1000);
                }
                int n = Math.Min(count, cur.Length - curPos);
                Buffer.BlockCopy(cur, curPos, buffer, offset, n); curPos += n;
                return n;
            }
        }
        public void WaitDrained(int ms) { lock (o) { var until = DateTime.UtcNow.AddMilliseconds(ms); while (!(q.Count == 0 && (cur == null || curPos >= cur.Length)) && !closed && DateTime.UtcNow < until) Monitor.Wait(o, 50); } }
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get => 0; set { } }
        public override void Flush() { }
        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException();
        public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    }

    public class BinkpResult
    {
        public bool Ok;
        public string Error = "";
        public List<FtnAddress> RemoteAddresses = new List<FtnAddress>();
        public bool Secure;
        public int FilesSent, FilesReceived;
        public long BytesSent, BytesReceived;
        public string RemoteSystem = "", RemoteMailer = "";
    }

    public class BinkpSession
    {
        readonly AdeptConfig cfg;
        readonly LinksConfig links;
        readonly Bso bso;
        readonly Socket sock;
        readonly bool originator;
        readonly FtnAddress target;          // when originating
        readonly string peer;
        public readonly BinkpResult Result = new BinkpResult();

        // negotiated state
        string password = "";                // session password ("" = none)
        string challenge;                    // our CRAM challenge (answerer)
        string remoteChallenge, remoteChallengeAlg;
        readonly HashSet<string> remoteOpts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> ourOpts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool optNR, optND, optMB, optCrypt, optGZ;
        BinkpCrypt cryptIn, cryptOut;
        bool binkp11;

        // transfer state
        readonly List<OutboundItem> sendQueue = new List<OutboundItem>();
        readonly List<(OutboundItem item, string name, long size, long time)> awaitingGot = new List<(OutboundItem, string, long, long)>();
        OutboundItem sending; Stream sendStream; long sendSize, sendTime, sendPos; string sendName; bool sendWaitGet; bool sendGz;
        FileStream recvFile; string recvName, recvTemp; long recvSize, recvTime, recvPos; bool recvGz;
        FramePipe gzPipe; Thread gzThread; long gzOut; Exception gzErr;
        bool weSentEob, batchSent, batchRecv; int theyEobs;
        bool theyEob => theyEobs > 0;
        readonly List<string> receivedFiles = new List<string>();
        readonly List<string> pendingReqs = new List<string>();
        DateTime lastActivity = DateTime.UtcNow;
        readonly byte[] hdr = new byte[2];

        public BinkpSession(AdeptConfig c, LinksConfig l, Bso b, Socket s, bool orig, FtnAddress tgt = null)
        {
            cfg = c; links = l; bso = b; sock = s; originator = orig; target = tgt;
            peer = Net.FormatEndpoint(s.RemoteEndPoint);
            s.ReceiveTimeout = cfg.BinkpTimeout * 1000; s.SendTimeout = cfg.BinkpTimeout * 1000;
        }

        void L(string m) => Log.Info("Binkp", $"[{peer}] {m}");

        // ------------------------------------------------------------ framing
        void SendRaw(byte[] b, int len)
        {
            if (cryptOut != null) cryptOut.Encrypt(b, 0, len);
            int off = 0;
            while (off < len) off += sock.Send(b, off, len - off, SocketFlags.None);
            lastActivity = DateTime.UtcNow;
        }
        void SendCmd(BinkpCmd cmd, string arg)
        {
            var a = Encoding.UTF8.GetBytes(arg ?? "");
            var b = new byte[3 + a.Length];
            int len = a.Length + 1;
            b[0] = (byte)(0x80 | (len >> 8)); b[1] = (byte)len; b[2] = (byte)cmd;
            Buffer.BlockCopy(a, 0, b, 3, a.Length);
            SendRaw(b, b.Length);
            Log.Debug("Binkp", $"[{peer}] > {cmd} {arg}");
        }
        void SendData(byte[] data, int off, int len)
        {
            var b = new byte[2 + len];
            b[0] = (byte)(len >> 8 & 0x7F); b[1] = (byte)len;
            Buffer.BlockCopy(data, off, b, 2, len);
            SendRaw(b, b.Length);
        }
        void ReadExact(byte[] b, int len)
        {
            int off = 0;
            while (off < len)
            {
                int n = sock.Receive(b, off, len - off, SocketFlags.None);
                if (n <= 0) throw new IOException("connection closed by remote");
                off += n;
            }
            if (cryptIn != null) cryptIn.Decrypt(b, 0, len);
            lastActivity = DateTime.UtcNow;
        }
        /// <summary>Reads one frame. Returns (isCommand, cmd, data).</summary>
        (bool isCmd, BinkpCmd cmd, byte[] data) ReadFrame()
        {
            ReadExact(hdr, 2);
            bool isCmd = (hdr[0] & 0x80) != 0;
            int len = ((hdr[0] & 0x7F) << 8) | hdr[1];
            var data = new byte[len];
            if (len > 0) ReadExact(data, len);
            if (!isCmd) return (false, 0, data);
            if (len == 0) return (true, BinkpCmd.M_NUL, new byte[0]);
            var cmd = (BinkpCmd)data[0];
            var arg = new byte[len - 1]; Buffer.BlockCopy(data, 1, arg, 0, len - 1);
            return (true, cmd, arg);
        }
        static string Arg(byte[] a)
        {
            int n = a.Length; while (n > 0 && a[n - 1] == 0) n--;
            return Encoding.UTF8.GetString(a, 0, n);
        }

        // ------------------------------------------------------------ handshake
        void SendBanner()
        {
            var opts = new List<string>();
            if (cfg.BinkpNr) opts.Add("NR");
            if (cfg.BinkpNd) { opts.Add("ND"); opts.Add("NDA"); }
            if (cfg.BinkpMb) opts.Add("MB");
            if (cfg.BinkpCrypt) opts.Add("CRYPT");
            if (cfg.BinkpGz) { opts.Add("EXTCMD"); opts.Add("GZ"); }
            foreach (var o in opts) ourOpts.Add(o);
            if (!originator)
            {
                var rnd = new byte[16]; using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(rnd);
                challenge = BitConverter.ToString(rnd).Replace("-", "").ToLowerInvariant();
                SendCmd(BinkpCmd.M_NUL, "OPT " + string.Join(" ", opts.Concat(new[] { "CRAM-MD5-" + challenge })));
            }
            else if (opts.Count > 0) SendCmd(BinkpCmd.M_NUL, "OPT " + string.Join(" ", opts));
            SendCmd(BinkpCmd.M_NUL, "SYS " + cfg.BbsName);
            SendCmd(BinkpCmd.M_NUL, "ZYZ " + cfg.SysopName);
            SendCmd(BinkpCmd.M_NUL, "LOC " + (string.IsNullOrEmpty(cfg.Location) ? "Unknown" : cfg.Location));
            SendCmd(BinkpCmd.M_NUL, "NDL " + cfg.MailerFlags);
            SendCmd(BinkpCmd.M_NUL, "TIME " + DateTime.Now.ToString("ddd, d MMM yyyy HH:mm:ss ", CultureInfo.InvariantCulture) + DateTimeOffset.Now.ToString("zzz").Replace(":", ""));
            SendCmd(BinkpCmd.M_NUL, $"VER AdeptX/{Version.Short}/{Version.Platform} binkp/1.1");
            var addrs = cfg.Addresses.Count > 0 ? cfg.Addresses : new List<FtnAddress> { cfg.MainAddress };
            SendCmd(BinkpCmd.M_ADR, string.Join(" ", addrs.Select(a => a.ToString5D().Replace(".0@", "@").Replace(".0", ""))));
        }

        void HandleNul(string s)
        {
            if (s.StartsWith("OPT ", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var o in s.Substring(4).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (o.StartsWith("CRAM-", StringComparison.OrdinalIgnoreCase))
                    {
                        var p = o.Split('-');
                        if (p.Length >= 3) { var alg = p[1].ToUpperInvariant(); if (remoteChallenge == null || alg == "SHA1") { remoteChallengeAlg = alg; remoteChallenge = p[2]; } }
                    }
                    else remoteOpts.Add(o);
                }
            }
            else if (s.StartsWith("SYS ")) Result.RemoteSystem = s.Substring(4);
            else if (s.StartsWith("VER "))
            {
                Result.RemoteMailer = s.Substring(4);
                binkp11 = s.IndexOf("binkp/1.1", StringComparison.OrdinalIgnoreCase) >= 0 || s.IndexOf("binkp/1.2", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            Log.Debug("Binkp", $"[{peer}] < M_NUL {s}");
        }

        static byte[] Unhex(string h)
        {
            var b = new byte[h.Length / 2];
            for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(h.Substring(i * 2, 2), 16);
            return b;
        }
        static string CramDigest(string alg, string pw, string chal)
        {
            byte[] key = Encoding.ASCII.GetBytes(pw), msg = Unhex(chal);
            HMAC h = alg == "SHA1" ? (HMAC)new HMACSHA1(key) : new HMACMD5(key);
            using (h) return BitConverter.ToString(h.ComputeHash(msg)).Replace("-", "").ToLowerInvariant();
        }

        void Negotiate()
        {
            optNR = ourOpts.Contains("NR") && remoteOpts.Contains("NR");
            optND = ourOpts.Contains("ND") && (remoteOpts.Contains("ND") || remoteOpts.Contains("NDA"));
            optMB = ourOpts.Contains("MB") && (remoteOpts.Contains("MB") || binkp11);
            optGZ = ourOpts.Contains("GZ") && remoteOpts.Contains("GZ") && remoteOpts.Contains("EXTCMD");
            optCrypt = ourOpts.Contains("CRYPT") && remoteOpts.Contains("CRYPT") && !string.IsNullOrEmpty(password);
        }

        FtnLink LinkFor(IEnumerable<FtnAddress> addrs)
        {
            foreach (var a in addrs) { var l = links.Find(a); if (l != null && !string.IsNullOrEmpty(l.Password)) return l; }
            foreach (var a in addrs) { var l = links.Find(a); if (l != null) return l; }
            return null;
        }

        /// <summary>Run the full session. Returns result; never throws.</summary>
        public BinkpResult Run()
        {
            var bsyFiles = new List<string>();
            try
            {
                SendBanner();
                bool gotAdr = false, gotPwd = false, gotOk = false;
                FtnLink link = null;
                if (originator && target != null) { link = links.Find(target); password = link?.Password ?? ""; if (link?.NoCrypt == true) ourOpts.Remove("CRYPT"); if (link?.NoCompression == true) { ourOpts.Remove("GZ"); } }
                var deadline = DateTime.UtcNow.AddSeconds(cfg.BinkpTimeout);
                // ---- authentication phase
                while (!(originator ? gotOk : gotPwd))
                {
                    if (DateTime.UtcNow > deadline) throw new TimeoutException("handshake timeout");
                    var (isCmd, cmd, data) = ReadFrame();
                    if (!isCmd) continue;
                    var a = Arg(data);
                    switch (cmd)
                    {
                        case BinkpCmd.M_NUL: HandleNul(a); break;
                        case BinkpCmd.M_ADR:
                            foreach (var t in a.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                                if (FtnAddress.TryParse(t, out var ad)) Result.RemoteAddresses.Add(ad);
                            gotAdr = true;
                            L($"Remote: {string.Join(" ", Result.RemoteAddresses)} \"{Result.RemoteSystem}\" {Result.RemoteMailer}");
                            if (originator)
                            {
                                if (target != null && !Result.RemoteAddresses.Any(x => x.SameNode(target) && x.Point == target.Point))
                                { SendCmd(BinkpCmd.M_ERR, $"Sorry, you are not {target}"); throw new IOException($"called {target} but remote presented {a}"); }
                                if (link == null) link = LinkFor(Result.RemoteAddresses);
                                password = link?.Password ?? "";
                                // send password
                                string pwArg;
                                if (string.IsNullOrEmpty(password)) pwArg = "-";
                                else if (remoteChallenge != null && !(link?.PlainPassword ?? false)) pwArg = $"CRAM-{remoteChallengeAlg}-{CramDigest(remoteChallengeAlg, password, remoteChallenge)}";
                                else pwArg = password;
                                SendCmd(BinkpCmd.M_PWD, pwArg);
                            }
                            else
                            {
                                foreach (var ra in Result.RemoteAddresses)
                                    if (!bso.TryLock(ra, out var bf)) { SendCmd(BinkpCmd.M_BSY, $"Address {ra} busy"); throw new IOException($"{ra} busy"); }
                                    else bsyFiles.Add(bf);
                            }
                            break;
                        case BinkpCmd.M_PWD:
                            if (originator) break;
                            if (!gotAdr) { SendCmd(BinkpCmd.M_ERR, "M_ADR expected before M_PWD"); throw new IOException("protocol error"); }
                            link = LinkFor(Result.RemoteAddresses);
                            var expected = link?.Password ?? "";
                            if (string.IsNullOrEmpty(expected))
                            {
                                if (!cfg.BinkpAllowUnknown && link == null) { SendCmd(BinkpCmd.M_ERR, "Unlisted/unknown systems are not accepted"); throw new IOException("unknown system rejected"); }
                                password = "";
                            }
                            else
                            {
                                bool ok;
                                if (a.StartsWith("CRAM-", StringComparison.OrdinalIgnoreCase))
                                {
                                    var p = a.Split('-');
                                    var alg = p.Length > 1 ? p[1].ToUpperInvariant() : "MD5";
                                    ok = p.Length > 2 && (alg == "MD5" || alg == "SHA1") && Str.Eq(p[2], CramDigest(alg, expected, challenge));
                                }
                                else ok = cfg.BinkpPlainPasswordFallback && a == expected;
                                if (!ok) { SendCmd(BinkpCmd.M_ERR, "Incorrect password"); throw new IOException("bad password from " + string.Join(" ", Result.RemoteAddresses)); }
                                password = expected;
                            }
                            Negotiate();
                            var okOpts = new List<string>();
                            if (optNR) okOpts.Add("NR"); if (optND) okOpts.Add("ND"); if (optMB) okOpts.Add("MB");
                            if (optCrypt) okOpts.Add("CRYPT"); if (optGZ) { okOpts.Add("EXTCMD"); okOpts.Add("GZ"); }
                            if (okOpts.Count > 0) SendCmd(BinkpCmd.M_NUL, "OPT " + string.Join(" ", okOpts));
                            SendCmd(BinkpCmd.M_OK, string.IsNullOrEmpty(password) ? "non-secure" : "secure");
                            if (optCrypt) { cryptOut = new BinkpCrypt(password, true); cryptIn = new BinkpCrypt(password, false); }
                            gotPwd = true;
                            break;
                        case BinkpCmd.M_OK:
                            if (!originator) break;
                            Negotiate();
                            if (optCrypt) { cryptOut = new BinkpCrypt(password, false); cryptIn = new BinkpCrypt(password, true); }
                            gotOk = true;
                            break;
                        case BinkpCmd.M_ERR: throw new IOException("remote error: " + a);
                        case BinkpCmd.M_BSY: throw new IOException("remote busy: " + a);
                    }
                }
                Result.Secure = !string.IsNullOrEmpty(password);
                if (originator) foreach (var ra in Result.RemoteAddresses) if (bso.TryLock(ra, out var bf)) bsyFiles.Add(bf);
                L($"Session {(Result.Secure ? "secure" : "non-secure")}; options:{(optNR ? " NR" : "")}{(optND ? " ND" : "")}{(optMB ? " MB" : "")}{(optCrypt ? " CRYPT" : "")}{(optGZ ? " GZ" : "")}");

                // ---- transfer phase
                LoadOutbound();
                try { Transfer(); }
                catch (IOException ioe) when (ioe.Message.StartsWith("connection closed") && weSentEob && theyEob && sending == null && awaitingGot.Count == 0 && recvFile == null && sendQueue.Count == 0)
                { Log.Debug("Binkp", $"[{peer}] remote closed after final M_EOB"); }
                Result.Ok = true;
            }
            catch (Exception ex)
            {
                Result.Error = ex.Message;
                Log.Warn("Binkp", $"[{peer}] {ex.Message}");
                try { if (ex is IOException == false && sock.Connected) SendCmd(BinkpCmd.M_ERR, ex.Message); } catch { }
            }
            finally
            {
                try { recvFile?.Dispose(); } catch { }
                try { sendStream?.Dispose(); } catch { }
                try { gzPipe?.Finish(); } catch { }
                foreach (var b in bsyFiles) bso.Unlock(b);
                foreach (var a in Result.RemoteAddresses) bso.Cleanup(a);
                try { sock.Shutdown(SocketShutdown.Both); } catch { }
                try { sock.Close(); } catch { }
                L($"Done: {(Result.Ok ? "OK" : "FAILED " + Result.Error)}; sent {Result.FilesSent} file(s) {Result.BytesSent} bytes, received {Result.FilesReceived} file(s) {Result.BytesReceived} bytes");
            }
            return Result;
        }

        void LoadOutbound()
        {
            var have = new HashSet<string>(sendQueue.Select(q => q.LocalPath), StringComparer.OrdinalIgnoreCase);
            foreach (var a in Result.RemoteAddresses)
            {
                bool ourLink = links.Find(a) != null;
                if (!Result.Secure && ourLink && !string.IsNullOrEmpty(links.Find(a).Password)) continue; // don't send secure mail on non-secure session
                foreach (var it in bso.Pending(a, includeHold: true))
                    if (have.Add(it.LocalPath)) sendQueue.Add(it);
            }
        }

        // ------------------------------------------------------------ transfer loop
        void Transfer()
        {
            weSentEob = false; theyEobs = 0; batchSent = batchRecv = false;
            int batch = 1;
            while (true)
            {
                if (DateTime.UtcNow - lastActivity > TimeSpan.FromSeconds(cfg.BinkpTimeout)) throw new TimeoutException("transfer timeout");

                // receive everything available
                bool didSomething = false;
                while (sock.Available > 0 || (sending == null && sendQueue.Count == 0 && awaitingGot.Count == 0 && weSentEob && !theyEob && sock.Poll(200000, SelectMode.SelectRead)))
                {
                    var (isCmd, cmd, data) = ReadFrame();
                    didSomething = true;
                    if (isCmd) HandleCommand(cmd, Arg(data)); else HandleData(data);
                    if (sock.Available == 0) break;
                }

                // GZ receive may complete on the inflater thread after the last frame arrived
                if (recvFile != null && recvGz && gzPipe != null)
                {
                    long outN; lock (gzPipe) outN = gzOut;
                    if (gzErr != null) throw new IOException("GZ decompression failed: " + gzErr.Message);
                    if (recvPos + outN >= recvSize || (gzThread != null && !gzThread.IsAlive && outN > 0)) { FinishReceive(recvPos + outN >= recvSize); didSomething = true; }
                }

                // send
                if (sending == null && sendQueue.Count > 0 && !(optND && awaitingGot.Count > 0)) StartNextFile();
                if (sending != null && !sendWaitGet) { SendChunk(); didSomething = true; }
                if (sending == null && sendQueue.Count == 0 && awaitingGot.Count == 0 && !weSentEob && recvFile == null)
                {
                    SendCmd(BinkpCmd.M_EOB, ""); weSentEob = true; didSomething = true;
                }

                // batch completion
                if (weSentEob && theyEob && awaitingGot.Count == 0 && sending == null && recvFile == null)
                {
                    ProcessRequests();
                    if (optMB && (batchSent || batchRecv) && batch < 20)
                    {
                        batch++;
                        weSentEob = false; theyEobs--; batchSent = batchRecv = false;
                        LoadOutbound();
                        Log.Debug("Binkp", $"[{peer}] starting batch {batch}");
                        continue;
                    }
                    // drain a moment for a trailing frame (binkd sends nothing more), then end
                    return;
                }
                if (!didSomething) sock.Poll(100000, SelectMode.SelectRead);
            }
        }

        static readonly string[] NoGzExt = { ".zip", ".gz", ".7z", ".rar", ".arj", ".lzh", ".jpg", ".png", ".mp3", ".tgz", ".bz2", ".xz" };
        void StartNextFile()
        {
            var it = sendQueue[0]; sendQueue.RemoveAt(0);
            if (!File.Exists(it.LocalPath)) { bso.Complete(it); return; }
            var fi = new FileInfo(it.LocalPath);
            sending = it; sendName = EscapeName(it.SendName); sendSize = fi.Length; sendTime = UnixTime.ToUnix(fi.LastWriteTimeUtc); sendPos = 0;
            sendGz = optGZ && sendSize > 512 && !NoGzExt.Contains(Path.GetExtension(it.SendName).ToLowerInvariant());
            if (optNR)
            {
                SendCmd(BinkpCmd.M_FILE, $"{sendName} {sendSize} {sendTime} -1" + (sendGz ? " GZ" : ""));
                sendWaitGet = true;
            }
            else OpenSendStream(0);
            batchSent = true;
        }
        void OpenSendStream(long offset)
        {
            sendStream?.Dispose();
            var fs = new FileStream(sending.LocalPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            fs.Seek(offset, SeekOrigin.Begin);
            if (sendGz)
            {
                // zlib stream: header + raw deflate + adler32 trailer
                var ms = new MemoryStream();
                ms.WriteByte(0x78); ms.WriteByte(0x9C);
                uint a1 = 1, a2 = 0;
                var buf = new byte[65536];
                using (var d = new DeflateStream(ms, CompressionLevel.Optimal, true))
                {
                    int n;
                    while ((n = fs.Read(buf, 0, buf.Length)) > 0)
                    {
                        for (int i = 0; i < n; i++) { a1 = (a1 + buf[i]) % 65521; a2 = (a2 + a1) % 65521; }
                        d.Write(buf, 0, n);
                    }
                }
                uint ad = (a2 << 16) | a1;
                ms.WriteByte((byte)(ad >> 24)); ms.WriteByte((byte)(ad >> 16)); ms.WriteByte((byte)(ad >> 8)); ms.WriteByte((byte)ad);
                fs.Dispose();
                ms.Position = 0;
                sendStream = ms;
            }
            else sendStream = fs;
            sendPos = offset;
            SendCmd(BinkpCmd.M_FILE, $"{sendName} {sendSize} {sendTime} {offset}" + (sendGz ? " GZ" : ""));
            sendWaitGet = false;
            L($"Sending {sendName} ({sendSize} bytes{(offset > 0 ? $", from {offset}" : "")}{(sendGz ? ", GZ" : "")})");
        }
        readonly byte[] chunk = new byte[16384];
        void SendChunk()
        {
            int n = sendStream.Read(chunk, 0, chunk.Length);
            if (n > 0) { SendData(chunk, 0, n); Result.BytesSent += n; if (!sendGz) sendPos += n; }
            if (n <= 0 || (!sendGz && sendPos >= sendSize))
            {
                sendStream.Dispose(); sendStream = null;
                awaitingGot.Add((sending, sendName, sendSize, sendTime));
                sending = null;
            }
        }

        static string EscapeName(string n)
        {
            var sb = new StringBuilder();
            foreach (var b in Encoding.UTF8.GetBytes(n))
            {
                if (b <= 32 || b >= 127 || b == (byte)'\\') sb.Append("\\x").Append(b.ToString("x2"));
                else sb.Append((char)b);
            }
            return sb.ToString();
        }
        static string UnescapeName(string n)
        {
            var bytes = new List<byte>();
            for (int i = 0; i < n.Length; i++)
            {
                if (n[i] == '\\' && i + 3 < n.Length && (n[i + 1] == 'x' || n[i + 1] == 'X')) { bytes.Add(Convert.ToByte(n.Substring(i + 2, 2), 16)); i += 3; }
                else bytes.Add((byte)n[i]);
            }
            var s = Encoding.UTF8.GetString(bytes.ToArray());
            foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            return s.Replace("..", "_");
        }

        void HandleCommand(BinkpCmd cmd, string a)
        {
            Log.Debug("Binkp", $"[{peer}] < {cmd} {a}");
            var p = a.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            switch (cmd)
            {
                case BinkpCmd.M_NUL: HandleNul(a); break;
                case BinkpCmd.M_ERR: throw new IOException("remote error: " + a);
                case BinkpCmd.M_BSY: throw new IOException("remote busy: " + a);
                case BinkpCmd.M_EOB:
                    theyEobs++;
                    break;
                case BinkpCmd.M_FILE: BeginReceive(p); break;
                case BinkpCmd.M_GOT:
                case BinkpCmd.M_SKIP:
                    {
                        if (p.Length < 1) break;
                        int idx = awaitingGot.FindIndex(x => x.name == p[0]);
                        if (idx >= 0)
                        {
                            var w = awaitingGot[idx]; awaitingGot.RemoveAt(idx);
                            if (cmd == BinkpCmd.M_GOT) { bso.Complete(w.item); Result.FilesSent++; L($"Sent {w.name} OK"); }
                            else L($"Remote skipped {w.name} (will retry later)");
                        }
                        else if (sending != null && sendName == p[0])
                        {
                            // remote already has it (or refuses) while we're sending
                            sendStream?.Dispose(); sendStream = null;
                            if (cmd == BinkpCmd.M_GOT) { bso.Complete(sending); Result.FilesSent++; L($"Remote already has {sendName}"); }
                            sending = null; sendWaitGet = false;
                        }
                        break;
                    }
                case BinkpCmd.M_GET:
                    {
                        if (p.Length < 4) break;
                        long off = long.Parse(p[3], CultureInfo.InvariantCulture);
                        if (sending != null && sendName == p[0]) { OpenSendStream(off); }
                        else
                        {
                            int idx = awaitingGot.FindIndex(x => x.name == p[0]);
                            if (idx >= 0)
                            {
                                var w = awaitingGot[idx]; awaitingGot.RemoveAt(idx);
                                sending = w.item; sendName = w.name; sendSize = w.size; sendTime = w.time;
                                OpenSendStream(off);
                            }
                        }
                        break;
                    }
            }
        }

        string TempPath(string name, long size, long time) => Path.Combine(cfg.TempInbound, $"{name}.{size:x}.{time:x}.part");

        void BeginReceive(string[] p)
        {
            if (p.Length < 4) throw new IOException("bad M_FILE");
            if (recvFile != null) { FinishReceive(false); }
            recvName = UnescapeName(p[0]);
            recvSize = long.Parse(p[1], CultureInfo.InvariantCulture);
            recvTime = long.Parse(p[2], CultureInfo.InvariantCulture);
            long off = long.Parse(p[3], CultureInfo.InvariantCulture);
            recvGz = p.Length > 4 && p.Skip(4).Any(x => Str.Eq(x, "GZ"));
            Directory.CreateDirectory(cfg.TempInbound);
            recvTemp = TempPath(recvName, recvSize, recvTime);
            batchRecv = true;

            // Already have identical file in inbound? (dupe from a previous interrupted session)
            var inb = Result.Secure ? cfg.SecureInbound : cfg.InsecureInbound;
            var existing = Path.Combine(inb, recvName);
            if (File.Exists(existing) && new FileInfo(existing).Length == recvSize && UnixTime.ToUnix(File.GetLastWriteTimeUtc(existing)) == recvTime
                && !recvName.EndsWith(".pkt", StringComparison.OrdinalIgnoreCase))
            {
                SendCmd(BinkpCmd.M_GOT, $"{p[0]} {recvSize} {recvTime}");
                recvName = null; return;
            }
            if (off == -1)
            {
                long have = File.Exists(recvTemp) && !recvGz ? new FileInfo(recvTemp).Length : 0;
                if (have > recvSize) have = 0;
                SendCmd(BinkpCmd.M_GET, $"{p[0]} {recvSize} {recvTime} {have}");
                recvName = null;      // wait for the M_FILE that follows with real offset
                return;
            }
            recvFile = new FileStream(recvTemp, off > 0 ? FileMode.OpenOrCreate : FileMode.Create, FileAccess.Write, FileShare.Read);
            if (off > 0)
            {
                if (recvFile.Length < off) { recvFile.Dispose(); recvFile = null; SendCmd(BinkpCmd.M_GET, $"{p[0]} {recvSize} {recvTime} 0"); return; }
                recvFile.SetLength(off); recvFile.Seek(off, SeekOrigin.Begin);
            }
            recvPos = off;
            L($"Receiving {recvName} ({recvSize} bytes{(off > 0 ? $", from {off}" : "")}{(recvGz ? ", GZ" : "")})");
            if (recvGz) StartInflater();
            if (recvSize == 0 || (!recvGz && recvPos >= recvSize)) FinishReceive(true);
        }

        void StartInflater()
        {
            gzPipe = new FramePipe(); gzOut = 0; gzErr = null;
            var pipe = gzPipe; var file = recvFile;
            gzThread = new Thread(() =>
            {
                try
                {
                    var hdr2 = new byte[2]; int got = 0;
                    while (got < 2) { int n = pipe.Read(hdr2, got, 2 - got); if (n <= 0) return; got += n; }
                    Stream src = pipe;
                    bool zlib = (hdr2[0] & 0x0F) == 8 && ((hdr2[0] << 8) | hdr2[1]) % 31 == 0;
                    if (!zlib) src = new PrefixStream(hdr2, pipe);
                    using (var d = new DeflateStream(src, CompressionMode.Decompress, true))
                    {
                        var buf = new byte[65536]; int n;
                        while ((n = d.Read(buf, 0, buf.Length)) > 0)
                        {
                            lock (pipe) { file.Write(buf, 0, n); gzOut += n; }
                        }
                    }
                }
                catch (Exception ex) { gzErr = ex; }
            }) { IsBackground = true, Name = "binkp-gz" };
            gzThread.Start();
        }

        sealed class PrefixStream : Stream
        {
            readonly byte[] pre; int pos; readonly Stream inner;
            public PrefixStream(byte[] p, Stream s) { pre = p; inner = s; }
            public override int Read(byte[] b, int o, int c) { if (pos < pre.Length) { int n = Math.Min(c, pre.Length - pos); Buffer.BlockCopy(pre, pos, b, o, n); pos += n; return n; } return inner.Read(b, o, c); }
            public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException(); public override long Position { get => 0; set { } }
            public override void Flush() { }
            public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
            public override void SetLength(long v) => throw new NotSupportedException();
            public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
        }

        void HandleData(byte[] d)
        {
            if (recvFile == null) return;   // data for a skipped file / gz trailer after completion
            Result.BytesReceived += d.Length;
            if (recvGz)
            {
                gzPipe.Feed(d);
                gzPipe.WaitDrained(5000);
                Thread.Sleep(0);
                long outN; lock (gzPipe) outN = gzOut;
                if (gzErr != null) throw new IOException("GZ decompression failed: " + gzErr.Message);
                if (recvPos + outN >= recvSize) FinishReceive(true);
                return;
            }
            recvFile.Write(d, 0, d.Length);
            recvPos += d.Length;
            if (recvPos >= recvSize) FinishReceive(true);
        }

        void FinishReceive(bool complete)
        {
            if (recvGz && gzPipe != null) { gzPipe.Finish(); gzThread?.Join(complete ? 10000 : 1000); gzPipe = null; }
            var f = recvFile; recvFile = null;
            f?.Flush(); f?.Dispose();
            if (!complete) { L($"Incomplete {recvName}, kept partial for resume"); return; }
            var inb = Result.Secure ? cfg.SecureInbound : cfg.InsecureInbound;
            Directory.CreateDirectory(inb);
            var dest = Path.Combine(inb, recvName);
            if (File.Exists(dest))
            {
                var stem = Path.GetFileNameWithoutExtension(recvName); var ext = Path.GetExtension(recvName);
                for (int i = 1; File.Exists(dest); i++)
                    dest = recvName.EndsWith(".pkt", StringComparison.OrdinalIgnoreCase)
                        ? Path.Combine(inb, $"{Guid.NewGuid().ToString("N").Substring(0, 8)}.pkt")
                        : Path.Combine(inb, $"{stem}.{i:000}{ext}");
            }
            File.Move(recvTemp, dest);
            try { File.SetLastWriteTimeUtc(dest, new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(recvTime)); } catch { }
            SendCmd(BinkpCmd.M_GOT, $"{EscapeName(recvName)} {recvSize} {recvTime}");
            Result.FilesReceived++;
            L($"Received {recvName} -> {Path.GetFileName(dest)}");
            receivedFiles.Add(dest);
            if (recvName.EndsWith(".req", StringComparison.OrdinalIgnoreCase)) pendingReqs.Add(dest);
        }

        // ------------------------------------------------------------ file requests (Adept PASSWORD.OK / PUBLIC.OK)
        void ProcessRequests()
        {
            foreach (var req in pendingReqs.ToList())
            {
                pendingReqs.Remove(req);
                try
                {
                    var okFile = Path.Combine(cfg.MailerDir, Result.Secure ? "PASSWORD.OK" : (Result.RemoteAddresses.Any(a => links.Find(a) != null) ? "PUBLIC.OK" : "UNLISTED.OK"));
                    if (!File.Exists(okFile)) okFile = Path.Combine(cfg.MailerDir, "PUBLIC.OK");
                    var entries = File.Exists(okFile) ? File.ReadAllLines(okFile, Cp437.Enc).Select(x => x.Trim()).Where(x => x.Length > 0 && !x.StartsWith(";")).ToList() : new List<string>();
                    int n = 0;
                    foreach (var line in File.ReadAllLines(req, Cp437.Enc))
                    {
                        var want = line.Trim().Split(' ')[0];
                        if (want.Length == 0) continue;
                        foreach (var e in entries)
                        {
                            if (e.StartsWith("@"))
                            {
                                var t = e.Substring(1).Split(new[] { ' ', '\t' }, 2, StringSplitOptions.RemoveEmptyEntries);
                                if (t.Length == 2 && Str.Eq(t[0], want)) { var fp = PathFix.Resolve(cfg.Root, t[1]); if (File.Exists(fp)) { Queue(fp); n++; } }
                                continue;
                            }
                            var dir = Path.GetDirectoryName(PathFix.Resolve(cfg.Root, e));
                            if (dir == null || !Directory.Exists(dir) || want.Contains("..") || want.Contains("\\") || want.Contains("/")) continue;
                            foreach (var f in Directory.GetFiles(dir).Where(f => Str.WildMatch(want, Path.GetFileName(f))).Take(20)) { Queue(f); n++; }
                        }
                    }
                    L($"File request {Path.GetFileName(req)}: {n} file(s) queued");
                    File.Delete(req);
                }
                catch (Exception ex) { Log.Warn("Binkp", "FREQ: " + ex.Message); }
            }
            void Queue(string f) { if (!sendQueue.Any(q => Str.Eq(q.LocalPath, f))) sendQueue.Add(new OutboundItem { LocalPath = f, SendName = Path.GetFileName(f), Action = ' ' }); }
        }
    }

    /// <summary>binkp listener + outbound poller.</summary>
    public class BinkpMailer
    {
        readonly AdeptConfig cfg;
        int active;
        public event Action AfterSession;
        public BinkpMailer(AdeptConfig c) { cfg = c; }

        LinksConfig Links() => LinksConfig.Load(cfg, AreaControl.Load(cfg, GateKeeperConfig.Load(cfg)));
        Bso Out() => new Bso(cfg.Outbound, cfg.MainAddress.Zone);

        public void Start(CancellationToken ct)
        {
            var ls = Net.Listen(cfg.BinkpBind, cfg.BinkpPort, cfg.BindIPv6);
            Net.AcceptLoop(ls, s =>
            {
                if (Interlocked.Increment(ref active) > cfg.BinkpMaxSessions)
                {
                    Interlocked.Decrement(ref active);
                    try
                    {
                        var msg = Encoding.ASCII.GetBytes("Too many sessions, try again later");
                        var b = new byte[3 + msg.Length]; b[0] = (byte)(0x80 | ((msg.Length + 1) >> 8)); b[1] = (byte)(msg.Length + 1); b[2] = (byte)BinkpCmd.M_BSY;
                        Buffer.BlockCopy(msg, 0, b, 3, msg.Length); s.Send(b);
                    }
                    catch { }
                    try { s.Close(); } catch { }
                    return;
                }
                try
                {
                    Log.Info("Binkp", "Incoming call from " + Net.FormatEndpoint(s.RemoteEndPoint));
                    new BinkpSession(cfg, Links(), Out(), s, false).Run();
                }
                finally { Interlocked.Decrement(ref active); try { AfterSession?.Invoke(); } catch (Exception ex) { Log.Error("Binkp", ex); } }
            }, ct, "Binkp");
        }

        /// <summary>Call a node now. Host resolution: Links.Ctl host, nodelist IBN/INA/IP, then f.n.z.binkp.net DNS.</summary>
        public BinkpResult Poll(FtnAddress addr)
        {
            var links = Links();
            var link = links.Find(addr);
            var hosts = new List<(string host, int port)>();
            if (!string.IsNullOrEmpty(link?.Host)) hosts.Add(Net.SplitHostPort(link.Host, 24554));
            if (hosts.Count == 0 && cfg.BinkpUseNodelistLookup)
            {
                try
                {
                    var nl = Nodelist.LoadIndex(Nodelist.IndexPath(cfg.NodelistDir));
                    var ne = nl.Find(addr);
                    if (ne != null) hosts.AddRange(ne.BinkpHosts(cfg.BinkpDnsSuffix));
                }
                catch (Exception ex) { Log.Warn("Binkp", "Nodelist lookup: " + ex.Message); }
            }
            if (hosts.Count == 0 && addr.Point == 0 && !string.IsNullOrEmpty(cfg.BinkpDnsSuffix))
                hosts.Add(($"f{addr.Node}.n{addr.Net}.z{addr.Zone}.{cfg.BinkpDnsSuffix}", 24554));
            if (hosts.Count == 0) return new BinkpResult { Error = $"no binkp host known for {addr}" };
            var bso = Out();
            if (!bso.TryLock(addr, out var bsy)) return new BinkpResult { Error = $"{addr} is busy" };
            bso.Unlock(bsy);
            BinkpResult last = null;
            foreach (var (host, port) in hosts)
            {
                Socket s;
                try
                {
                    Log.Info("Binkp", $"Calling {addr} at {Net.HostPort(host, port)}");
                    s = Net.Connect(host, port, 30000);
                }
                catch (Exception ex) { last = new BinkpResult { Error = $"connect {Net.HostPort(host, port)}: {ex.Message}" }; Log.Warn("Binkp", last.Error); continue; }
                Interlocked.Increment(ref active);
                try { last = new BinkpSession(cfg, links, bso, s, true, addr).Run(); }
                finally { Interlocked.Decrement(ref active); try { AfterSession?.Invoke(); } catch (Exception ex) { Log.Error("Binkp", ex); } }
                if (last.Ok) break;
            }
            return last;
        }

        /// <summary>Call every node with crash/immediate/direct mail (and normal mail if requested) plus "poll" links.</summary>
        public void PollPending(bool includeNormal)
        {
            var bso = Out();
            var todo = bso.Scan(includeNormal).Select(x => x.addr).ToList();
            foreach (var l in Links().Links.Where(l => l.Poll)) if (!todo.Any(t => t.Equals(l.Address))) todo.Add(l.Address);
            foreach (var a in todo)
            {
                try { Poll(a); } catch (Exception ex) { Log.Error("Binkp", ex); }
            }
        }
    }
}
