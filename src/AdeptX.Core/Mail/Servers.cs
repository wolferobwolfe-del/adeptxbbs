// AdeptXBBS for Windows - (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software.
// SMTP (inbound MX + authenticated submission) and POP3 servers for BBS users. IPv4 + IPv6.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using AdeptX.Config;
using AdeptX.Data;
using AdeptX.Util;

namespace AdeptX.Mail
{
    public static class MailAuth
    {
        /// <summary>Authenticate a BBS user by name, handle, email local part or POP login; BBS password or POP password.</summary>
        public static UserRecord Check(UserBase users, AdeptConfig cfg, string login, string pass)
        {
            if (string.IsNullOrEmpty(login) || pass == null) return null;
            var local = login.Contains("@") ? login.Substring(0, login.LastIndexOf('@')) : login;
            var u = users.Find(login) ?? users.FindByEmailLocal(local);
            if (u == null || u.Has(UA.LockedOut) || u.Deleted) return null;
            if (u.CheckPassword(pass)) return u;
            if (u.PopPassword.Length > 0 && u.PopPassword == pass) return u;
            return null;
        }
    }

    public class SmtpServer
    {
        readonly AdeptConfig cfg; readonly UserBase users; readonly MailQueue queue; readonly X509Certificate2 cert;
        public SmtpServer(AdeptConfig c, UserBase u, MailQueue q) { cfg = c; users = u; queue = q; cert = LineConn.LoadCert(c); }

        public void Start(CancellationToken ct)
        {
            if (cfg.SmtpEnabled) Net.AcceptLoop(Net.Listen(cfg.BindAddress, cfg.SmtpPort, cfg.BindIPv6), s => Session(s, false, false), ct, "SMTP");
            if (cfg.SubmissionEnabled && cfg.SubmissionPort > 0) Net.AcceptLoop(Net.Listen(cfg.BindAddress, cfg.SubmissionPort, cfg.BindIPv6), s => Session(s, true, false), ct, "SMTPsub");
            if (cfg.SmtpsPort > 0 && cert != null) Net.AcceptLoop(Net.Listen(cfg.BindAddress, cfg.SmtpsPort, cfg.BindIPv6), s => Session(s, true, true), ct, "SMTPS");
        }

        void Session(Socket s, bool submission, bool implicitTls)
        {
            var peer = Net.FormatEndpoint(s.RemoteEndPoint);
            var gw = new MailGateway(cfg, users);
            using (var c = new LineConn(s))
            {
                s.ReceiveTimeout = 300000; s.SendTimeout = 120000;
                try
                {
                    if (implicitTls) c.StartTlsServer(cert);
                    c.Write($"220 {cfg.Domain} ESMTP AdeptXBBS/Win {Version.Short} ready");
                    string helo = null, mailFrom = null; var rcpts = new List<string>(); var localRcpts = new List<UserRecord>();
                    UserRecord authed = null; int badCmds = 0;
                    while (true)
                    {
                        var line = c.ReadLine();
                        if (line == null) break;
                        var (verb, arg) = Str.SplitKey(line);
                        verb = verb.ToUpperInvariant();
                        switch (verb)
                        {
                            case "EHLO":
                            case "HELO":
                                helo = arg; mailFrom = null; rcpts.Clear(); localRcpts.Clear();
                                if (verb == "HELO") { c.Write($"250 {cfg.Domain}"); break; }
                                c.Write($"250-{cfg.Domain} Hello {arg} [{Net.RemoteIp(s)}]");
                                c.Write($"250-SIZE {cfg.MaxMessageKB * 1024}");
                                c.Write("250-8BITMIME");
                                c.Write("250-PIPELINING");
                                if (cert != null && !c.Tls) c.Write("250-STARTTLS");
                                if (c.Tls || cert == null) c.Write("250-AUTH PLAIN LOGIN");
                                c.Write("250 HELP");
                                break;
                            case "STARTTLS":
                                if (cert == null || c.Tls) { c.Write("502 5.5.1 TLS not available"); break; }
                                c.Write("220 2.0.0 Ready to start TLS");
                                c.StartTlsServer(cert); helo = null; mailFrom = null; rcpts.Clear(); localRcpts.Clear();
                                break;
                            case "AUTH":
                                {
                                    if (authed != null) { c.Write("503 5.5.1 Already authenticated"); break; }
                                    if (cert != null && !c.Tls) { c.Write("538 5.7.11 Encryption required for requested authentication mechanism"); break; }
                                    var p = arg.Split(' ');
                                    string user = null, pass = null;
                                    try
                                    {
                                        if (Str.Eq(p[0], "PLAIN"))
                                        {
                                            var b64 = p.Length > 1 ? p[1] : null;
                                            if (b64 == null) { c.Write("334 "); b64 = c.ReadLine(); }
                                            var parts = Encoding.UTF8.GetString(Convert.FromBase64String(b64)).Split('\0');
                                            user = parts.Length > 1 ? parts[1] : ""; pass = parts.Length > 2 ? parts[2] : "";
                                        }
                                        else if (Str.Eq(p[0], "LOGIN"))
                                        {
                                            if (p.Length > 1) user = Encoding.UTF8.GetString(Convert.FromBase64String(p[1]));
                                            else { c.Write("334 VXNlcm5hbWU6"); user = Encoding.UTF8.GetString(Convert.FromBase64String(c.ReadLine())); }
                                            c.Write("334 UGFzc3dvcmQ6"); pass = Encoding.UTF8.GetString(Convert.FromBase64String(c.ReadLine()));
                                        }
                                        else { c.Write("504 5.5.4 Unrecognized authentication type"); break; }
                                    }
                                    catch { c.Write("501 5.5.2 Cannot decode response"); break; }
                                    authed = MailAuth.Check(users, cfg, user, pass);
                                    if (authed != null) { c.Write("235 2.7.0 Authentication successful"); Log.Info("SMTP", $"{peer} authenticated as {authed.Name}"); }
                                    else { c.Write("535 5.7.8 Authentication credentials invalid"); Thread.Sleep(2000); Log.Warn("SMTP", $"{peer} failed AUTH as {user}"); }
                                    break;
                                }
                            case "MAIL":
                                {
                                    if (helo == null) { c.Write("503 5.5.1 Send EHLO/HELO first"); break; }
                                    if (submission && authed == null) { c.Write("530 5.7.0 Authentication required"); break; }
                                    if (!arg.StartsWith("FROM:", StringComparison.OrdinalIgnoreCase)) { c.Write("501 5.5.4 Syntax: MAIL FROM:<address>"); break; }
                                    var sz = System.Text.RegularExpressions.Regex.Match(arg, @"SIZE=(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                                    if (sz.Success && long.Parse(sz.Groups[1].Value) > cfg.MaxMessageKB * 1024L) { c.Write("552 5.3.4 Message size exceeds limit"); break; }
                                    mailFrom = Rfc822.ExtractAddress(arg.Substring(5).Split(' ')[0].Trim());
                                    if (arg.Substring(5).Trim().StartsWith("<>")) mailFrom = "";
                                    rcpts.Clear(); localRcpts.Clear();
                                    c.Write("250 2.1.0 OK");
                                    break;
                                }
                            case "RCPT":
                                {
                                    if (mailFrom == null) { c.Write("503 5.5.1 Need MAIL first"); break; }
                                    if (!arg.StartsWith("TO:", StringComparison.OrdinalIgnoreCase)) { c.Write("501 5.5.4 Syntax: RCPT TO:<address>"); break; }
                                    var to = Rfc822.ExtractAddress(arg.Substring(3).Trim().Split(' ')[0]);
                                    if (rcpts.Count >= 100) { c.Write("452 4.5.3 Too many recipients"); break; }
                                    var lu = gw.LocalRecipient(to);
                                    if (lu != null)
                                    {
                                        if (gw.EmailArea == null) { c.Write("451 4.3.0 Mailbox store not configured"); break; }
                                        localRcpts.Add(lu); rcpts.Add(to); c.Write("250 2.1.5 OK");
                                    }
                                    else if (gw.IsLocalDomain(to)) { c.Write("550 5.1.1 No such user here"); if (++badCmds > 10) goto quit; }
                                    else if (authed != null) { rcpts.Add(to); c.Write("250 2.1.5 OK (relay)"); }
                                    else { c.Write("554 5.7.1 Relay access denied"); if (++badCmds > 10) goto quit; }
                                    break;
                                }
                            case "DATA":
                                {
                                    if (rcpts.Count == 0) { c.Write("503 5.5.1 Need RCPT first"); break; }
                                    c.Write("354 End data with <CR><LF>.<CR><LF>");
                                    var ms = new MemoryStream(); bool tooBig = false;
                                    var recv = Encoding.ASCII.GetBytes($"Received: from {helo} ([{Net.RemoteIp(s)}]) by {cfg.Domain} (AdeptXBBS/Win {Version.Short}) with {(authed != null ? "ESMTPA" : "ESMTP")}{(c.Tls ? "S" : "")}; {Rfc822.FormatDate(DateTime.Now)}\r\n");
                                    ms.Write(recv, 0, recv.Length);
                                    while (true)
                                    {
                                        var lb = c.ReadLineBytes();
                                        if (lb == null) goto quit;
                                        if (lb.Length == 1 && lb[0] == '.') break;
                                        int off = lb.Length > 0 && lb[0] == '.' ? 1 : 0;
                                        if (ms.Length + lb.Length > cfg.MaxMessageKB * 1024L) tooBig = true;
                                        if (!tooBig) { ms.Write(lb, off, lb.Length - off); ms.WriteByte(13); ms.WriteByte(10); }
                                    }
                                    if (tooBig) { c.Write("552 5.3.4 Message too big"); mailFrom = null; rcpts.Clear(); localRcpts.Clear(); break; }
                                    var data = ms.ToArray();
                                    int local = localRcpts.Count > 0 ? gw.DeliverInbound(data, localRcpts.GroupBy(u => u.RecordNo).Select(g => g.First())) : 0;
                                    var remote = rcpts.Where(r => gw.LocalRecipient(r) == null).ToList();
                                    string qid = remote.Count > 0 ? queue.Enqueue(string.IsNullOrEmpty(mailFrom) ? (authed != null ? gw.AddressOf(authed) : "") : mailFrom, remote, data, authed?.RecordNo ?? -1) : null;
                                    Log.Info("SMTP", $"{peer} <{mailFrom}> -> {string.Join(", ", rcpts)} ({data.Length} bytes; {local} local{(qid != null ? ", queued " + qid : "")})");
                                    c.Write("250 2.0.0 OK: message accepted");
                                    mailFrom = null; rcpts.Clear(); localRcpts.Clear();
                                    if (qid != null) ThreadPool.QueueUserWorkItem(_ => { try { queue.ProcessQueue(false, users); } catch (Exception ex) { Log.Error("SMTPq", ex); } });
                                    break;
                                }
                            case "RSET": mailFrom = null; rcpts.Clear(); localRcpts.Clear(); c.Write("250 2.0.0 OK"); break;
                            case "NOOP": c.Write("250 2.0.0 OK"); break;
                            case "VRFY": c.Write("252 2.5.2 Cannot VRFY user, but will accept message"); break;
                            case "HELP": c.Write("214 2.0.0 Commands: EHLO HELO STARTTLS AUTH MAIL RCPT DATA RSET NOOP QUIT"); break;
                            case "QUIT": c.Write($"221 2.0.0 {cfg.Domain} closing connection"); goto quit;
                            default:
                                c.Write("502 5.5.2 Command not recognized");
                                if (++badCmds > 10) goto quit;
                                break;
                        }
                    }
                quit:;
                }
                catch (IOException) { }
                catch (Exception ex) { Log.Warn("SMTP", $"{peer}: {ex.Message}"); }
            }
        }
    }

    public class Pop3Server
    {
        readonly AdeptConfig cfg; readonly UserBase users; readonly X509Certificate2 cert;
        public Pop3Server(AdeptConfig c, UserBase u) { cfg = c; users = u; cert = LineConn.LoadCert(c); }

        public void Start(CancellationToken ct)
        {
            if (cfg.Pop3Enabled) Net.AcceptLoop(Net.Listen(cfg.BindAddress, cfg.Pop3Port, cfg.BindIPv6), s => Session(s, false), ct, "POP3");
            if (cfg.Pop3sPort > 0 && cert != null) Net.AcceptLoop(Net.Listen(cfg.BindAddress, cfg.Pop3sPort, cfg.BindIPv6), s => Session(s, true), ct, "POP3S");
        }

        /// <summary>Mailbox: undeleted messages in the email area addressed to the user's name or handle.</summary>
        List<Message> Mailbox(MessageBase mb, UserRecord u) =>
            mb.Headers().Where(h => !h.Deleted && (Str.Eq(h.To, u.Name) || (u.Handle.Length > 0 && Str.Eq(h.To, u.Handle)))).ToList();

        byte[] Render(MessageBase mb, Message h, UserRecord u, MailGateway gw)
        {
            var m = mb.Read(h.Index);
            var from = m.Kludge("REPLYADDR") ?? (users.Find(m.From) is UserRecord fu ? gw.AddressOf(fu) : m.From.Replace(' ', '.') + "@" + cfg.Domain);
            var fromName = m.From.Contains("<") ? Rfc822.DisplayName(m.From) : m.From;
            var body = Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(m.Body.Replace("\r", "\r\n")));
            return Rfc822.Compose(fromName, Rfc822.ExtractAddress(from), new[] { gw.AddressOf(u) }, m.Subject, body,
                m.Kludge("RFC-Message-ID") ?? $"<{h.MsgNum}.{u.UserId}.bbs@{cfg.Domain}>", null, m.Written == DateTime.MinValue ? DateTime.Now : m.Written, cfg.Domain);
        }

        void Session(Socket s, bool implicitTls)
        {
            var peer = Net.FormatEndpoint(s.RemoteEndPoint);
            var gw = new MailGateway(cfg, users);
            using (var c = new LineConn(s))
            {
                s.ReceiveTimeout = 600000;
                try
                {
                    if (implicitTls) c.StartTlsServer(cert);
                    c.Write($"+OK AdeptXBBS/Win POP3 server ready <{Guid.NewGuid():N}@{cfg.Domain}>");
                    string user = null; UserRecord u = null; MessageBase mb = null; List<Message> box = null; var del = new HashSet<int>();
                    while (true)
                    {
                        var line = c.ReadLine(); if (line == null) break;
                        var (verb, arg) = Str.SplitKey(line); verb = verb.ToUpperInvariant();
                        if (u == null)
                        {
                            switch (verb)
                            {
                                case "CAPA": c.Write("+OK Capability list follows"); c.Write("USER"); c.Write("UIDL"); c.Write("TOP"); if (cert != null && !c.Tls) c.Write("STLS"); c.Write("IMPLEMENTATION AdeptXBBS"); c.Write("."); break;
                                case "STLS": if (cert == null || c.Tls) c.Write("-ERR TLS not available"); else { c.Write("+OK Begin TLS"); c.StartTlsServer(cert); } break;
                                case "USER": user = arg; c.Write("+OK"); break;
                                case "PASS":
                                    if (cert != null && !c.Tls) { c.Write("-ERR use STLS first"); break; }
                                    u = MailAuth.Check(users, cfg, user, arg);
                                    if (u == null) { Thread.Sleep(2000); c.Write("-ERR [AUTH] invalid login"); Log.Warn("POP3", $"{peer} failed login as {user}"); break; }
                                    if (gw.EmailArea == null) { c.Write("-ERR [SYS/PERM] no mailbox area configured"); u = null; break; }
                                    mb = new MessageBase(cfg, gw.EmailArea); box = Mailbox(mb, u);
                                    c.Write($"+OK {u.Name} has {box.Count} message(s)");
                                    Log.Info("POP3", $"{peer} logged in as {u.Name} ({box.Count} msgs)");
                                    break;
                                case "QUIT": c.Write("+OK bye"); return;
                                default: c.Write("-ERR authenticate first"); break;
                            }
                            continue;
                        }
                        int N(string a) => Str.ToInt(a.Split(' ')[0]) - 1;
                        bool Valid(int i) => i >= 0 && i < box.Count && !del.Contains(i);
                        switch (verb)
                        {
                            case "STAT":
                                c.Write($"+OK {box.Count - del.Count} {box.Where((m, i) => !del.Contains(i)).Sum(m => (long)m.TextLen + 400)}"); break;
                            case "LIST":
                                if (arg.Length > 0) { int i = N(arg); if (Valid(i)) c.Write($"+OK {i + 1} {box[i].TextLen + 400}"); else c.Write("-ERR no such message"); break; }
                                c.Write("+OK"); for (int i = 0; i < box.Count; i++) if (!del.Contains(i)) c.Write($"{i + 1} {box[i].TextLen + 400}"); c.Write("."); break;
                            case "UIDL":
                                if (arg.Length > 0) { int i = N(arg); if (Valid(i)) c.Write($"+OK {i + 1} {box[i].MsgNum}"); else c.Write("-ERR no such message"); break; }
                                c.Write("+OK"); for (int i = 0; i < box.Count; i++) if (!del.Contains(i)) c.Write($"{i + 1} {box[i].MsgNum}"); c.Write("."); break;
                            case "RETR":
                            case "TOP":
                                {
                                    int i = N(arg); if (!Valid(i)) { c.Write("-ERR no such message"); break; }
                                    var data = Render(mb, box[i], u, gw);
                                    var text = Encoding.ASCII.GetString(data);
                                    if (verb == "TOP")
                                    {
                                        int lines = Str.ToInt(arg.Split(' ').Skip(1).FirstOrDefault(), 0);
                                        int hb = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                                        var bodyLines = text.Substring(hb + 4).Split(new[] { "\r\n" }, StringSplitOptions.None).Take(lines);
                                        text = text.Substring(0, hb + 4) + string.Join("\r\n", bodyLines) + "\r\n";
                                    }
                                    c.Write("+OK");
                                    var sb = new StringBuilder();
                                    foreach (var l in text.Split(new[] { "\r\n" }, StringSplitOptions.None)) sb.Append(l.StartsWith(".") ? "." + l : l).Append("\r\n");
                                    var o = sb.ToString(); if (o.EndsWith("\r\n\r\n")) o = o.Substring(0, o.Length - 2);
                                    c.WriteRaw(Encoding.ASCII.GetBytes(o + ".\r\n"));
                                    if (verb == "RETR") { var h = box[i]; h.Attr |= FidoAttr.Read; h.TimesRead++; mb.UpdateHeader(h); }
                                    break;
                                }
                            case "DELE": { int i = N(arg); if (!Valid(i)) c.Write("-ERR no such message"); else { del.Add(i); c.Write("+OK deleted"); } break; }
                            case "RSET": del.Clear(); c.Write("+OK"); break;
                            case "NOOP": c.Write("+OK"); break;
                            case "CAPA": c.Write("+OK"); c.Write("USER"); c.Write("UIDL"); c.Write("TOP"); c.Write("."); break;
                            case "QUIT":
                                foreach (var i in del) { var h = box[i]; if (!u.Has(UA2.PopKeep)) mb.Delete(h); }
                                c.Write($"+OK bye ({del.Count} deleted)");
                                return;
                            default: c.Write("-ERR unknown command"); break;
                        }
                    }
                }
                catch (IOException) { }
                catch (Exception ex) { Log.Warn("POP3", $"{peer}: {ex.Message}"); }
            }
        }
    }
}
