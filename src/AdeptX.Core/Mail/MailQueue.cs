// AdeptXBBS for Windows - (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software.
// Outbound internet email: spool (Internet\SMTPOut), delivery via smarthost (AUTH + STARTTLS/implicit TLS)
// or directly to MX, retries and bounces. Also the BBS <-> RFC 5322 gateway for the email message area.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using AdeptX.Config;
using AdeptX.Data;
using AdeptX.Util;

namespace AdeptX.Mail
{
    /// <summary>CRLF line protocol over a socket, upgradable to TLS.</summary>
    public class LineConn : IDisposable
    {
        public Socket Sock; public Stream S; public bool Tls;
        readonly byte[] rbuf = new byte[8192]; int rpos, rlen;
        public LineConn(Socket s) { Sock = s; S = new NetworkStream(s, true); }
        public void Write(string line) { var b = Encoding.UTF8.GetBytes(line + "\r\n"); S.Write(b, 0, b.Length); S.Flush(); }
        public void WriteRaw(byte[] b) { S.Write(b, 0, b.Length); S.Flush(); }
        int Fill() { rpos = 0; rlen = S.Read(rbuf, 0, rbuf.Length); return rlen; }
        public string ReadLine(int max = 4096)
        {
            var ms = new MemoryStream();
            while (true)
            {
                if (rpos >= rlen && Fill() <= 0) return ms.Length > 0 ? Encoding.UTF8.GetString(ms.ToArray()) : null;
                byte c = rbuf[rpos++];
                if (c == '\n') break;
                if (ms.Length < max) ms.WriteByte(c);
            }
            var r = Encoding.UTF8.GetString(ms.ToArray());
            return r.EndsWith("\r") ? r.Substring(0, r.Length - 1) : r;
        }
        /// <summary>Raw line bytes (for DATA), including content but without CRLF.</summary>
        public byte[] ReadLineBytes(int max = 1 << 20)
        {
            var ms = new MemoryStream();
            while (true)
            {
                if (rpos >= rlen && Fill() <= 0) return ms.Length > 0 ? ms.ToArray() : null;
                byte c = rbuf[rpos++];
                if (c == '\n') break;
                if (ms.Length < max) ms.WriteByte(c);
            }
            var a = ms.ToArray();
            return a.Length > 0 && a[a.Length - 1] == '\r' ? a.Take(a.Length - 1).ToArray() : a;
        }
        public void StartTlsClient(string host, bool verify)
        {
            var ssl = new SslStream(S, false, (s, c, ch, e) => !verify || e == SslPolicyErrors.None);
            ssl.AuthenticateAsClient(host, null, SslProtocols.Tls12 | (SslProtocols)12288 /*Tls13*/, false);
            S = ssl; Tls = true; rpos = rlen = 0;
        }
        public void StartTlsServer(X509Certificate2 cert)
        {
            var ssl = new SslStream(S, false);
            ssl.AuthenticateAsServer(cert, false, SslProtocols.Tls12 | (SslProtocols)12288, false);
            S = ssl; Tls = true; rpos = rlen = 0;
        }
        public void Dispose() { try { S.Dispose(); } catch { } try { Sock.Close(); } catch { } }

        public static X509Certificate2 LoadCert(AdeptConfig cfg)
        {
            if (string.IsNullOrWhiteSpace(cfg.TlsCertificate)) return null;
            var p = PathFix.Resolve(cfg.Root, cfg.TlsCertificate);
            if (!File.Exists(p)) { Log.Warn("TLS", "Certificate not found: " + p); return null; }
            try { return new X509Certificate2(p, cfg.TlsCertificatePassword, X509KeyStorageFlags.MachineKeySet | X509KeyStorageFlags.Exportable); }
            catch (Exception ex) { Log.Warn("TLS", "Cannot load certificate: " + ex.Message); return null; }
        }
    }

    public class SmtpResult { public bool Ok; public bool Permanent; public string Message = ""; public List<string> Rejected = new List<string>(); }

    public static class SmtpSender
    {
        static (int code, string text) Resp(LineConn c)
        {
            string line, all = ""; int code = 0;
            do
            {
                line = c.ReadLine();
                if (line == null) throw new IOException("connection closed");
                if (line.Length >= 3) int.TryParse(line.Substring(0, 3), out code);
                all += line + " ";
            } while (line.Length > 3 && line[3] == '-');
            return (code, all.Trim());
        }

        /// <summary>Send one message to one server for a set of recipients.</summary>
        public static SmtpResult Send(string host, int port, SmtpTlsMode tls, bool verifyCert, string user, string pass,
            string heloName, string mailFrom, List<string> rcpts, byte[] data, bool requireTls)
        {
            var res = new SmtpResult();
            using (var c = new LineConn(Net.Connect(host, port, 30000)))
            {
                c.Sock.ReceiveTimeout = 120000; c.Sock.SendTimeout = 120000;
                if (tls == SmtpTlsMode.Implicit) c.StartTlsClient(host, verifyCert);
                var r = Resp(c);
                if (r.code != 220) return new SmtpResult { Permanent = r.code >= 500, Message = r.text };
                c.Write("EHLO " + heloName); r = Resp(c);
                if (r.code != 250) { c.Write("HELO " + heloName); r = Resp(c); if (r.code != 250) return new SmtpResult { Message = r.text }; }
                var caps = r.text.ToUpperInvariant();
                if (tls == SmtpTlsMode.StartTls && !c.Tls)
                {
                    if (caps.Contains("STARTTLS"))
                    {
                        c.Write("STARTTLS"); r = Resp(c);
                        if (r.code == 220) { c.StartTlsClient(host, verifyCert); c.Write("EHLO " + heloName); r = Resp(c); caps = r.text.ToUpperInvariant(); }
                        else if (requireTls) return new SmtpResult { Message = "STARTTLS refused: " + r.text };
                    }
                    else if (requireTls) return new SmtpResult { Message = "server does not offer STARTTLS" };
                }
                if (!string.IsNullOrEmpty(user))
                {
                    if (caps.Contains("PLAIN"))
                    {
                        c.Write("AUTH PLAIN " + Convert.ToBase64String(Encoding.UTF8.GetBytes("\0" + user + "\0" + pass)));
                        r = Resp(c);
                    }
                    else
                    {
                        c.Write("AUTH LOGIN"); r = Resp(c);
                        if (r.code == 334) { c.Write(Convert.ToBase64String(Encoding.UTF8.GetBytes(user))); r = Resp(c); }
                        if (r.code == 334) { c.Write(Convert.ToBase64String(Encoding.UTF8.GetBytes(pass))); r = Resp(c); }
                    }
                    if (r.code != 235) return new SmtpResult { Permanent = false, Message = "authentication failed: " + r.text };
                }
                c.Write($"MAIL FROM:<{mailFrom}>" + (caps.Contains("SIZE") ? $" SIZE={data.Length}" : "")); r = Resp(c);
                if (r.code != 250) return new SmtpResult { Permanent = r.code >= 500, Message = r.text };
                int okCount = 0;
                foreach (var rc in rcpts)
                {
                    c.Write($"RCPT TO:<{rc}>"); r = Resp(c);
                    if (r.code == 250 || r.code == 251) okCount++;
                    else { res.Rejected.Add($"{rc}: {r.text}"); if (r.code < 500) res.Message = r.text; }
                }
                if (okCount == 0) { c.Write("QUIT"); return new SmtpResult { Permanent = res.Rejected.All(x => x.Contains(": 5")), Message = string.Join("; ", res.Rejected), Rejected = res.Rejected }; }
                c.Write("DATA"); r = Resp(c);
                if (r.code != 354) return new SmtpResult { Permanent = r.code >= 500, Message = r.text };
                // dot-stuff
                var ms = new MemoryStream();
                var text = data;
                bool bol = true;
                for (int i = 0; i < text.Length; i++)
                {
                    if (bol && text[i] == '.') ms.WriteByte((byte)'.');
                    ms.WriteByte(text[i]);
                    bol = text[i] == '\n';
                }
                if (!bol) { ms.WriteByte((byte)'\r'); ms.WriteByte((byte)'\n'); }
                ms.Write(Encoding.ASCII.GetBytes(".\r\n"), 0, 3);
                c.WriteRaw(ms.ToArray());
                r = Resp(c);
                try { c.Write("QUIT"); } catch { }
                res.Ok = r.code == 250; res.Permanent = r.code >= 500; res.Message = r.text;
                return res;
            }
        }
    }

    public class QueuedMail
    {
        public string Id, File;
        public string From = "";
        public List<string> To = new List<string>();
        public DateTime Created = DateTime.Now, NextTry = DateTime.Now;
        public int Attempts;
        public string LastError = "";
        public int BounceUserRec = -1;     // BBS user to notify on failure
    }

    public class MailQueue
    {
        readonly AdeptConfig cfg;
        static readonly object Sync = new object();
        public string Dir => Path.Combine(cfg.InternetDir, "SMTPOut");
        public MailQueue(AdeptConfig c) { cfg = c; Directory.CreateDirectory(Dir); }

        public string Enqueue(string mailFrom, IEnumerable<string> rcpts, byte[] data, int bounceUser = -1)
        {
            var q = new QueuedMail { Id = DateTime.UtcNow.ToString("yyyyMMddHHmmss") + "." + Guid.NewGuid().ToString("N").Substring(0, 8), From = mailFrom, To = rcpts.ToList(), BounceUserRec = bounceUser };
            File.WriteAllBytes(Path.Combine(Dir, q.Id + ".eml"), data);
            SaveEnv(q);
            Log.Info("SMTPq", $"Queued {q.Id} from <{mailFrom}> to {string.Join(", ", q.To)} ({data.Length} bytes)");
            return q.Id;
        }
        void SaveEnv(QueuedMail q)
        {
            var sb = new StringBuilder();
            sb.Append("FROM ").Append(q.From).Append("\r\n");
            foreach (var t in q.To) sb.Append("TO ").Append(t).Append("\r\n");
            sb.Append("CREATED ").Append(q.Created.ToString("o")).Append("\r\n");
            sb.Append("NEXT ").Append(q.NextTry.ToString("o")).Append("\r\n");
            sb.Append("ATTEMPTS ").Append(q.Attempts).Append("\r\n");
            sb.Append("BOUNCEUSER ").Append(q.BounceUserRec).Append("\r\n");
            sb.Append("ERROR ").Append(q.LastError.Replace("\r", " ").Replace("\n", " ")).Append("\r\n");
            File.WriteAllText(Path.Combine(Dir, q.Id + ".env"), sb.ToString());
        }
        QueuedMail LoadEnv(string envFile)
        {
            var q = new QueuedMail { Id = Path.GetFileNameWithoutExtension(envFile), File = Path.ChangeExtension(envFile, ".eml") };
            foreach (var l in File.ReadAllLines(envFile))
            {
                var (k, v) = Str.SplitKey(l);
                switch (k)
                {
                    case "FROM": q.From = v; break;
                    case "TO": q.To.Add(v); break;
                    case "CREATED": DateTime.TryParse(v, null, System.Globalization.DateTimeStyles.RoundtripKind, out q.Created); break;
                    case "NEXT": DateTime.TryParse(v, null, System.Globalization.DateTimeStyles.RoundtripKind, out q.NextTry); break;
                    case "ATTEMPTS": q.Attempts = Str.ToInt(v); break;
                    case "BOUNCEUSER": q.BounceUserRec = Str.ToInt(v, -1); break;
                    case "ERROR": q.LastError = v; break;
                }
            }
            return q;
        }

        public int Count => Directory.GetFiles(Dir, "*.env").Length;

        public void ProcessQueue(bool force = false, UserBase users = null)
        {
            if (!System.Threading.Monitor.TryEnter(Sync)) return;
            try
            {
                foreach (var env in Directory.GetFiles(Dir, "*.env").OrderBy(f => f))
                {
                    QueuedMail q;
                    try { q = LoadEnv(env); } catch { continue; }
                    if (!force && q.NextTry > DateTime.Now) continue;
                    if (!File.Exists(q.File)) { File.Delete(env); continue; }
                    var data = File.ReadAllBytes(q.File);
                    var failed = new List<string>(); var remaining = new List<string>(); bool permanent = false; string err = "";
                    if (!string.IsNullOrWhiteSpace(cfg.SmartHost))
                    {
                        try
                        {
                            var (host, port) = Net.SplitHostPort(cfg.SmartHost, cfg.SmartHostPort);
                            var r = SmtpSender.Send(host, port, cfg.SmartHostTls, cfg.SmartHostVerifyCert, cfg.SmartHostUser, cfg.SmartHostPassword,
                                cfg.Domain, q.From, q.To, data, requireTls: cfg.SmartHostTls != SmtpTlsMode.None && !string.IsNullOrEmpty(cfg.SmartHostUser));
                            if (r.Ok) { foreach (var rej in r.Rejected) failed.Add(rej); }
                            else { err = r.Message; if (r.Permanent) { permanent = true; failed.AddRange(q.To.Select(t => $"{t}: {r.Message}")); } else remaining.AddRange(q.To); }
                        }
                        catch (Exception ex) { err = ex.Message; remaining.AddRange(q.To); }
                    }
                    else if (cfg.DirectMx)
                    {
                        foreach (var grp in q.To.GroupBy(t => t.Substring(t.LastIndexOf('@') + 1).ToLowerInvariant()))
                        {
                            bool done = false; string gerr = "";
                            foreach (var mx in MxResolver.Lookup(grp.Key, cfg.DnsServer))
                            {
                                try
                                {
                                    var r = SmtpSender.Send(mx, 25, SmtpTlsMode.StartTls, false, null, null, cfg.Domain, q.From, grp.ToList(), data, false);
                                    if (r.Ok) { failed.AddRange(r.Rejected); done = true; break; }
                                    gerr = r.Message;
                                    if (r.Permanent) { failed.AddRange(grp.Select(t => $"{t}: {r.Message}")); done = true; break; }
                                }
                                catch (Exception ex) { gerr = $"{mx}: {ex.Message}"; }
                            }
                            if (!done) { remaining.AddRange(grp); err = gerr; }
                        }
                    }
                    else { err = "no SmartHost configured and DirectMX=no"; remaining.AddRange(q.To); }

                    q.Attempts++;
                    bool expired = (DateTime.Now - q.Created).TotalHours > cfg.MailBounceHours;
                    if (remaining.Count > 0 && expired) { failed.AddRange(remaining.Select(t => $"{t}: {err} (gave up after {cfg.MailBounceHours} hours)")); remaining.Clear(); }
                    if (failed.Count > 0) Bounce(q, data, failed, users);
                    if (remaining.Count == 0)
                    {
                        File.Delete(q.File); File.Delete(env);
                        Log.Info("SMTPq", $"{q.Id}: delivered" + (failed.Count > 0 ? $" ({failed.Count} failed)" : ""));
                    }
                    else
                    {
                        q.To = remaining; q.LastError = err;
                        q.NextTry = DateTime.Now.AddMinutes(Math.Min(240, cfg.MailRetryMinutes * Math.Max(1, q.Attempts)));
                        SaveEnv(q);
                        Log.Warn("SMTPq", $"{q.Id}: deferred ({err}); next try {q.NextTry:HH:mm}");
                    }
                }
            }
            finally { System.Threading.Monitor.Exit(Sync); }
        }

        void Bounce(QueuedMail q, byte[] data, List<string> failed, UserBase users)
        {
            Log.Warn("SMTPq", $"{q.Id}: bouncing {failed.Count} recipient(s): {string.Join("; ", failed)}");
            var mm = Rfc822.Parse(data);
            var text = $"This is the AdeptXBBS mail system at {cfg.Domain}.\r\n\r\nYour message could not be delivered to:\r\n\r\n  " +
                       string.Join("\r\n  ", failed) + $"\r\n\r\nOriginal subject: {mm.Subject}\r\nOriginal date: {mm.H("Date")}\r\n";
            try
            {
                var gw = new MailGateway(cfg, users);
                var local = gw.LocalRecipient(q.From);
                if (local != null) gw.PostLocal("MAILER-DAEMON@" + cfg.Domain, "Mail System", local.Name, "Undeliverable: " + mm.Subject, text, null);
            }
            catch (Exception ex) { Log.Error("SMTPq", ex); }
        }
    }

    /// <summary>Glue between the Adept internet-email message area and RFC 5322 mail.</summary>
    public class MailGateway
    {
        readonly AdeptConfig cfg;
        readonly UserBase users;
        public MailGateway(AdeptConfig c, UserBase u) { cfg = c; users = u; }

        public MessageArea EmailArea => cfg.EmailArea > 0 ? cfg.MsgArea(cfg.EmailArea) : null;
        public string AddressOf(UserRecord u) => (cfg.UseHandles && u.Handle.Length > 0 ? u.Handle : u.Name).Trim().Replace(' ', '.') + "@" + cfg.Domain;

        /// <summary>Map an envelope/header address to a local BBS user, or null.</summary>
        public UserRecord LocalRecipient(string addr)
        {
            if (users == null || string.IsNullOrEmpty(addr)) return null;
            addr = Rfc822.ExtractAddress(addr);
            int at = addr.LastIndexOf('@');
            if (at < 0) return users.Find(addr);
            var local = addr.Substring(0, at); var dom = addr.Substring(at + 1);
            if (!Str.Eq(dom, cfg.Domain) && !Str.Eq(dom, "localhost")) return null;
            if (cfg.PostmasterAlias.Split(',').Any(a => Str.Eq(a.Trim(), local))) return users.Find(cfg.SysopName) ?? users.Get(0);
            return users.FindByEmailLocal(local);
        }
        public bool IsLocalDomain(string addr) { int at = addr.LastIndexOf('@'); return at > 0 && (Str.Eq(addr.Substring(at + 1), cfg.Domain) || Str.Eq(addr.Substring(at + 1), "localhost")); }

        public void PostLocal(string fromAddr, string fromName, string toName, string subject, string body, string msgId, string attachNote = null)
        {
            var area = EmailArea;
            if (area == null) { Log.Warn("Mail", "No internet email area (set [Internet] EmailArea or flag an area M_EMAIL)."); return; }
            var from = string.IsNullOrEmpty(fromName) || fromName == fromAddr ? fromAddr : $"{fromName} <{fromAddr}>";
            var m = new Message
            {
                From = Str.Trunc(from, 59), To = Str.Trunc(toName, 59), Subject = Str.Trunc(subject ?? "", 69), Written = DateTime.Now,
                Attr = FidoAttr.Private, Body = (body ?? "").Replace("\r\n", "\r").Replace('\n', '\r') + (attachNote ?? "")
            };
            m.Kludges.Add("REPLYADDR " + fromAddr);
            m.Kludges.Add("REPLYTO " + fromAddr);
            if (!string.IsNullOrEmpty(msgId)) m.Kludges.Add("RFC-Message-ID: " + msgId);
            m.Kludges.Add("CHRS: CP437 2");
            new MessageBase(cfg, area).Append(m);
        }

        /// <summary>Deliver an RFC 5322 message to local users (from SMTP or the IMail drop directory).</summary>
        public int DeliverInbound(byte[] raw, IEnumerable<UserRecord> rcpts)
        {
            var mm = Rfc822.Parse(raw);
            var fromAddr = Rfc822.ExtractAddress(mm.H("From") ?? mm.H("Return-Path") ?? "unknown");
            var fromName = Rfc822.DisplayName(mm.H("From") ?? fromAddr);
            var att = mm.Attachments.Count > 0 ? "\r\r[Attachments not stored on the BBS: " + string.Join(", ", mm.Attachments) + "]\r" : null;
            var body = ToCp437Safe(mm.Body);
            int n = 0;
            foreach (var u in rcpts)
            {
                PostLocal(fromAddr, ToCp437Safe(fromName), u.Name, ToCp437Safe(mm.Subject), body, mm.MessageId, att);
                n++;
            }
            return n;
        }

        static string ToCp437Safe(string s)
        {
            if (s == null) return "";
            var sb = new StringBuilder(s.Length);
            foreach (var c in s.Normalize(NormalizationForm.FormC))
            {
                switch (c)
                {
                    case '‘': case '’': sb.Append('\''); break;
                    case '“': case '”': sb.Append('"'); break;
                    case '–': case '—': sb.Append('-'); break;
                    case '…': sb.Append("..."); break;
                    case ' ': sb.Append(' '); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }

        /// <summary>Scan the email area for new locally written messages addressed to the internet and queue them.</summary>
        public int ExportOutbound(MailQueue queue)
        {
            var area = EmailArea;
            if (area == null) return 0;
            var mb = new MessageBase(cfg, area);
            int n = 0;
            foreach (var h in mb.Headers().Where(x => (x.XAttr & XAttr.RScan) == 0 && (x.Attr & FidoAttr.Local) != 0 && !x.Deleted))
            {
                var m = mb.Read(h.Index);
                var to = m.Kludge("INETTO") ?? m.To;
                to = Rfc822.ExtractAddress(to);
                h.XAttr |= XAttr.RScan;
                if (to.IndexOf('@') <= 0)
                {
                    mb.UpdateHeader(h);   // local message in the email area, nothing to send
                    continue;
                }
                var sender = users?.Find(m.From);
                var fromAddr = sender != null ? AddressOf(sender) : m.From.Replace(' ', '.') + "@" + cfg.Domain;
                if (IsLocalDomain(to))
                {
                    var lu = LocalRecipient(to);
                    if (lu != null) PostLocal(fromAddr, m.From, lu.Name, m.Subject, m.Body, null);
                }
                else
                {
                    var body = m.Body.Replace("\r", "\r\n");
                    var data = Rfc822.Compose(m.From, fromAddr, new[] { to }, m.Subject, body, Rfc822.NewMessageId(cfg.Domain), m.Kludge("RFC-Message-ID"), m.Written == DateTime.MinValue ? DateTime.Now : m.Written, cfg.Domain);
                    queue.Enqueue(fromAddr, new[] { to }, data, sender?.RecordNo ?? -1);
                }
                h.Attr |= FidoAttr.Sent;
                mb.UpdateHeader(h);
                n++;
            }
            return n;
        }

        /// <summary>Import RFC 822 files dropped into \Adept\IMail (SMTP2Adept / external MTA compatibility).</summary>
        public int ImportIMail()
        {
            int n = 0;
            if (!Directory.Exists(cfg.IMailDir)) return 0;
            foreach (var f in Directory.GetFiles(cfg.IMailDir).Where(x => !x.EndsWith(".bad", StringComparison.OrdinalIgnoreCase) && !x.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    var raw = File.ReadAllBytes(f);
                    var mm = Rfc822.Parse(raw);
                    var rc = Rfc822.AddressList((mm.H("Delivered-To") ?? "") + "," + (mm.H("X-Original-To") ?? "") + "," + mm.H("To") + "," + mm.H("Cc"))
                        .Select(LocalRecipient).Where(u => u != null).GroupBy(u => u.RecordNo).Select(g => g.First()).ToList();
                    if (rc.Count == 0) { File.Move(f, f + ".bad"); Log.Warn("IMail", $"{Path.GetFileName(f)}: no local recipient"); continue; }
                    n += DeliverInbound(raw, rc);
                    File.Delete(f);
                }
                catch (Exception ex) { Log.Error("IMail", $"{Path.GetFileName(f)}: {ex.Message}"); }
            }
            return n;
        }
    }
}
