// AdeptXBBS for Windows - (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software.
// Caller terminal over a telnet (RFC 854/855/1073/1091/856) or raw socket connection.
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using AdeptX.Util;

namespace AdeptX.Bbs
{
    public class CarrierLostException : Exception { public CarrierLostException(string m = "carrier lost") : base(m) { } }
    public class TimeExpiredException : Exception { public TimeExpiredException() : base("time limit reached") { } }
    public class IdleTimeoutException : Exception { public IdleTimeoutException() : base("idle timeout") { } }

    [Flags]
    public enum InputFlags { None = 0, Upper = 1, Password = 2, Numeric = 4, NoEdit = 8, Phone = 16, FileName = 32, AllowEmpty = 64 }

    public static class Keys
    {
        public const int Up = 0x10001, Down = 0x10002, Right = 0x10003, Left = 0x10004, Home = 0x10005, End = 0x10006,
            PgUp = 0x10007, PgDn = 0x10008, Ins = 0x10009, Del = 0x1000A, F1 = 0x10011;
    }

    public class Terminal
    {
        const byte IAC = 255, DONT = 254, DO = 253, WONT = 252, WILL = 251, SB = 250, SE = 240, NOP = 241, GA = 249, AYT = 246, IP = 244, BRK = 243;
        const byte OPT_BINARY = 0, OPT_ECHO = 1, OPT_SGA = 3, OPT_TTYPE = 24, OPT_NAWS = 31;

        public readonly Socket Sock;
        public readonly bool Telnet;
        public string TermType = "";
        public int Width = 80, Height = 24;
        public bool HighAscii = true, Ansi = true, Color = true;
        public bool Paused = true;       // More? prompts
        public bool NonStop;
        public bool Aborted;
        public int LinesSinceMore;
        public DateTime LastInput = DateTime.UtcNow;
        public int IdleSeconds = 300;
        public Func<bool> TimeCheck;     // returns false when user is out of time
        public Action<string> OnSpy;     // sysop snoop
        public string RemoteIp;
        public Func<string> MorePrompt = () => "\x1b[0;1;33mMore? \x1b[0;33m[\x1b[1;37mY\x1b[0;33m,\x1b[1;37mn\x1b[0;33m,\x1b[1;37m=\x1b[0;33m]\x1b[0m ";
        public string MorePromptPlain = "More? [Y,n,=] ";
        public Func<int, int> HotKeyFilter;

        readonly byte[] inBuf = new byte[4096]; int inPos, inLen;
        readonly Queue<int> pushback = new Queue<int>();
        readonly object sendLock = new object();
        readonly MemoryStream sbBuf = new MemoryStream();
        bool lastWasCr;
        public long BytesOut;

        public Terminal(Socket s, bool telnet)
        {
            Sock = s; Telnet = telnet;
            RemoteIp = Net.RemoteIp(s).ToString();
            s.NoDelay = true;
            if (telnet)
            {
                SendRaw(new byte[] { IAC, WILL, OPT_ECHO, IAC, WILL, OPT_SGA, IAC, DO, OPT_SGA, IAC, DO, OPT_NAWS, IAC, DO, OPT_TTYPE, IAC, WILL, OPT_BINARY, IAC, DO, OPT_BINARY });
                // give the client a moment to answer NAWS/TTYPE
                var until = DateTime.UtcNow.AddMilliseconds(1200);
                while (DateTime.UtcNow < until)
                {
                    if (Sock.Poll(100000, SelectMode.SelectRead))
                    {
                        if (Sock.Available == 0) break;
                        Fill(); ProcessPending();
                    }
                    if (TermType.Length > 0 && gotNaws) break;
                }
            }
        }
        bool gotNaws;

        // ----------------------------------------------------------------- output
        public void SendRaw(byte[] b, int off = 0, int len = -1)
        {
            if (len < 0) len = b.Length - off;
            lock (sendLock)
            {
                try
                {
                    int sent = 0;
                    while (sent < len) sent += Sock.Send(b, off + sent, len - sent, SocketFlags.None);
                    BytesOut += len;
                }
                catch (SocketException) { throw new CarrierLostException(); }
                catch (ObjectDisposedException) { throw new CarrierLostException(); }
            }
        }

        static readonly Dictionary<char, char> LowAscii = new Dictionary<char, char>
        {
            ['┌'] = '+', ['┐'] = '+', ['└'] = '+', ['┘'] = '+', ['├'] = '+', ['┤'] = '+', ['┬'] = '+', ['┴'] = '+', ['┼'] = '+',
            ['╔'] = '+', ['╗'] = '+', ['╚'] = '+', ['╝'] = '+', ['╠'] = '+', ['╣'] = '+', ['╦'] = '+', ['╩'] = '+', ['╬'] = '+',
            ['─'] = '-', ['═'] = '=', ['│'] = '|', ['║'] = '|', ['█'] = '#', ['▓'] = '#', ['▒'] = '%', ['░'] = '.', ['■'] = '*',
            ['▄'] = '_', ['▀'] = '"', ['·'] = '.', ['þ'] = '*', ['∙'] = '.'
        };

        /// <summary>Write text. Handles \n -> \r\n, More prompts, CP437 encoding, ANSI stripping for non-ANSI callers.</summary>
        public void Write(string s)
        {
            if (string.IsNullOrEmpty(s)) return;
            if (Aborted) return;
            OnSpy?.Invoke(s);
            var sb = new StringBuilder(s.Length + 16);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\0' && i + 1 < s.Length)
                {
                    char m = s[++i];
                    Flush(sb);
                    if (m == 'P') { Pause(); continue; }
                    if (m == 'C') { Cls(); continue; }
                    continue;
                }
                if (c == '\x1b' && !Ansi)
                {
                    // strip ANSI sequence ESC [ ... letter
                    if (i + 1 < s.Length && s[i + 1] == '[')
                    {
                        int j = i + 2; while (j < s.Length && (char.IsDigit(s[j]) || s[j] == ';' || s[j] == '?')) j++;
                        i = j; continue;
                    }
                    continue;
                }
                if (c == '\n')
                {
                    if (!lastWasCrOut) sb.Append('\r');
                    sb.Append('\n');
                    lastWasCrOut = false;
                    LinesSinceMore++;
                    if (Paused && !NonStop && Height > 2 && LinesSinceMore >= Height - 1)
                    {
                        Flush(sb);
                        if (!More()) { Aborted = true; return; }
                    }
                    continue;
                }
                lastWasCrOut = c == '\r';
                if (c > 127 && !HighAscii) c = LowAscii.TryGetValue(c, out var r) ? r : '?';
                sb.Append(c);
            }
            Flush(sb);
        }
        bool lastWasCrOut;
        void Flush(StringBuilder sb)
        {
            if (sb.Length == 0) return;
            var b = Cp437.GetBytes(sb.ToString());
            if (Telnet)
            {
                int n = 0; foreach (var x in b) if (x == IAC) n++;
                if (n > 0)
                {
                    var e = new byte[b.Length + n]; int k = 0;
                    foreach (var x in b) { e[k++] = x; if (x == IAC) e[k++] = IAC; }
                    b = e;
                }
            }
            SendRaw(b);
            sb.Clear();
        }
        public void WriteLine(string s = "") => Write(s + "\n");
        public void Cls() { if (Ansi) SendRaw(Cp437.GetBytes("\x1b[2J\x1b[H")); else SendRaw(new byte[] { 12 }); LinesSinceMore = 0; }
        public void ResetMore() { LinesSinceMore = 0; Aborted = false; }

        /// <summary>More? [Y,n,=] — returns false to stop.</summary>
        public bool More()
        {
            var p = Ansi ? MorePrompt() : MorePromptPlain;
            SendRaw(Cp437.GetBytes(p));
            int k;
            while (true)
            {
                k = GetKey();
                if (k == '\r' || k == ' ' || k == 'y' || k == 'Y') break;
                if (k == 'n' || k == 'N' || k == 'q' || k == 'Q' || k == 3 || k == 27) break;
                if (k == '=') { NonStop = true; break; }
            }
            int len = (Ansi ? StripAnsi(p) : p).Length;
            SendRaw(Cp437.GetBytes("\r" + new string(' ', len) + "\r"));
            LinesSinceMore = 0;
            return !(k == 'n' || k == 'N' || k == 'q' || k == 'Q' || k == 3 || k == 27);
        }
        public static string StripAnsi(string s) => System.Text.RegularExpressions.Regex.Replace(s, "\x1b\\[[0-9;?]*[A-Za-z]", "");

        public void Pause(string prompt = null, bool anyKey = false)
        {
            prompt ??= anyKey ? (Ansi ? "\x1b[0;1;34mPress any key to continue\x1b[0m " : "Press any key to continue ")
                              : (Ansi ? "\x1b[0;1;34mPress \x1b[33m[\x1b[37mEnter\x1b[33m]\x1b[0m " : "Press [Enter] ");
            SendRaw(Cp437.GetBytes(prompt));
            while (true) { int k = GetKey(); if (anyKey || k == '\r' || k == ' ' || k == 27 || k == 3) break; }
            SendRaw(Cp437.GetBytes("\r" + new string(' ', StripAnsi(prompt).Length) + "\r"));
            LinesSinceMore = 0;
        }

        // ----------------------------------------------------------------- input
        int Fill()
        {
            try
            {
                inPos = 0;
                inLen = Sock.Receive(inBuf, 0, inBuf.Length, SocketFlags.None);
                if (inLen <= 0) throw new CarrierLostException();
                return inLen;
            }
            catch (SocketException) { throw new CarrierLostException(); }
            catch (ObjectDisposedException) { throw new CarrierLostException(); }
        }

        enum TS { Data, Iac, Opt, Sb, SbIac }
        TS ts = TS.Data; byte tsCmd;
        readonly HashSet<byte> answered = new HashSet<byte>();

        /// <summary>Process buffered bytes through the telnet state machine into pushback.</summary>
        void ProcessPending()
        {
            while (inPos < inLen)
            {
                byte b = inBuf[inPos++];
                if (!Telnet) { Emit(b); continue; }
                switch (ts)
                {
                    case TS.Data:
                        if (b == IAC) ts = TS.Iac; else Emit(b);
                        break;
                    case TS.Iac:
                        if (b == IAC) { Emit(255); ts = TS.Data; }
                        else if (b == WILL || b == WONT || b == DO || b == DONT) { tsCmd = b; ts = TS.Opt; }
                        else if (b == SB) { sbBuf.SetLength(0); ts = TS.Sb; }
                        else if (b == AYT) { SendRaw(Encoding.ASCII.GetBytes("\r\n[AdeptXBBS: yes]\r\n")); ts = TS.Data; }
                        else if (b == IP || b == BRK) { pushback.Enqueue(3); ts = TS.Data; }
                        else ts = TS.Data;
                        break;
                    case TS.Opt:
                        Negotiate(tsCmd, b); ts = TS.Data;
                        break;
                    case TS.Sb:
                        if (b == IAC) ts = TS.SbIac; else if (sbBuf.Length < 512) sbBuf.WriteByte(b);
                        break;
                    case TS.SbIac:
                        if (b == SE) { Subneg(sbBuf.ToArray()); ts = TS.Data; }
                        else { if (b == IAC) sbBuf.WriteByte(IAC); ts = TS.Sb; }
                        break;
                }
            }
        }

        void Emit(byte b)
        {
            // CR LF / CR NUL -> CR ; lone LF -> CR
            if (lastWasCr && (b == 10 || b == 0)) { lastWasCr = false; return; }
            lastWasCr = b == 13;
            if (b == 10) b = 13;
            pushback.Enqueue(b);
        }

        void Negotiate(byte cmd, byte opt)
        {
            if (cmd == WILL)
            {
                if (opt == OPT_TTYPE) { SendRaw(new byte[] { IAC, SB, OPT_TTYPE, 1, IAC, SE }); return; }
                if (opt == OPT_NAWS || opt == OPT_BINARY || opt == OPT_SGA) return;
                if (answered.Add(opt)) SendRaw(new byte[] { IAC, DONT, opt });
            }
            else if (cmd == DO)
            {
                if (opt == OPT_ECHO || opt == OPT_SGA || opt == OPT_BINARY) return;
                if (answered.Add((byte)(opt ^ 0x80))) SendRaw(new byte[] { IAC, WONT, opt });
            }
        }
        void Subneg(byte[] d)
        {
            if (d.Length == 0) return;
            if (d[0] == OPT_NAWS && d.Length >= 5)
            {
                int w = (d[1] << 8) | d[2], h = (d[3] << 8) | d[4];
                if (w >= 20 && w <= 512) Width = w;
                if (h >= 5 && h <= 255) Height = h;
                gotNaws = true;
            }
            else if (d[0] == OPT_TTYPE && d.Length > 1 && d[1] == 0)
                TermType = Encoding.ASCII.GetString(d, 2, d.Length - 2);
        }

        /// <summary>Raw byte (for file transfer). -1 on timeout.</summary>
        public int GetByte(int timeoutMs)
        {
            if (pushback.Count > 0) return pushback.Dequeue();
            if (inPos < inLen) { ProcessRawForTransfer(); if (pushback.Count > 0) return pushback.Dequeue(); }
            if (!Sock.Poll(timeoutMs * 1000, SelectMode.SelectRead)) return -1;
            Fill(); ProcessRawForTransfer();
            return pushback.Count > 0 ? pushback.Dequeue() : -1;
        }
        // During binary transfers only IAC IAC un-escaping is done (BINARY mode negotiated), no CR mangling.
        void ProcessRawForTransfer()
        {
            while (inPos < inLen)
            {
                byte b = inBuf[inPos++];
                if (!Telnet) { pushback.Enqueue(b); continue; }
                if (ts == TS.Data) { if (b == IAC) ts = TS.Iac; else pushback.Enqueue(b); continue; }
                if (ts == TS.Iac)
                {
                    if (b == IAC) { pushback.Enqueue(255); ts = TS.Data; }
                    else if (b == WILL || b == WONT || b == DO || b == DONT) { tsCmd = b; ts = TS.Opt; }
                    else if (b == SB) { sbBuf.SetLength(0); ts = TS.Sb; }
                    else ts = TS.Data;
                    continue;
                }
                if (ts == TS.Opt) { Negotiate(tsCmd, b); ts = TS.Data; continue; }
                if (ts == TS.Sb) { if (b == IAC) ts = TS.SbIac; continue; }
                if (ts == TS.SbIac) { ts = b == SE ? TS.Data : TS.Sb; continue; }
            }
        }
        /// <summary>Send binary data (telnet IAC escaped).</summary>
        public void SendBinary(byte[] b, int off, int len)
        {
            if (!Telnet) { SendRaw(b, off, len); return; }
            var ms = new MemoryStream(len + 16);
            for (int i = off; i < off + len; i++) { ms.WriteByte(b[i]); if (b[i] == IAC) ms.WriteByte(IAC); }
            SendRaw(ms.GetBuffer(), 0, (int)ms.Length);
        }
        public void PurgeInput()
        {
            pushback.Clear(); inPos = inLen = 0;
            try { while (Sock.Available > 0) { Fill(); inPos = inLen; } } catch { }
        }

        int NextByte(int timeoutMs)
        {
            var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (pushback.Count == 0)
            {
                if (inPos < inLen) { ProcessPending(); continue; }
                int wait = (int)Math.Max(0, (until - DateTime.UtcNow).TotalMilliseconds);
                if (wait == 0 && timeoutMs >= 0) return -1;
                if (!Sock.Poll(Math.Min(wait, 1000) * 1000, SelectMode.SelectRead))
                {
                    if (TimeCheck != null && !TimeCheck()) throw new TimeExpiredException();
                    if (timeoutMs >= 0 && DateTime.UtcNow >= until) return -1;
                    continue;
                }
                Fill(); ProcessPending();
            }
            return pushback.Dequeue();
        }

        /// <summary>Wait for a key. Translates ANSI cursor/function sequences. Enforces idle timeout & time limit.</summary>
        public int GetKey(int timeoutMs = -1)
        {
            var idleLimit = DateTime.UtcNow.AddSeconds(IdleSeconds);
            while (true)
            {
                int wait = timeoutMs >= 0 ? timeoutMs : (int)Math.Max(1000, (idleLimit - DateTime.UtcNow).TotalMilliseconds);
                int b = NextByte(Math.Min(wait, 60000));
                if (b < 0)
                {
                    if (timeoutMs >= 0) return -1;
                    if (DateTime.UtcNow >= idleLimit) throw new IdleTimeoutException();
                    continue;
                }
                LastInput = DateTime.UtcNow;
                if (b == 27)
                {
                    int b2 = NextByte(150);
                    if (b2 < 0) return 27;
                    if (b2 == '[' || b2 == 'O')
                    {
                        var seq = new StringBuilder();
                        int b3;
                        while ((b3 = NextByte(150)) >= 0) { seq.Append((char)b3); if (b3 >= 'A' && b3 <= 'Z' || b3 >= 'a' && b3 <= 'z' || b3 == '~') break; }
                        switch (seq.ToString())
                        {
                            case "A": return Keys.Up; case "B": return Keys.Down; case "C": return Keys.Right; case "D": return Keys.Left;
                            case "H": case "1~": return Keys.Home; case "F": case "K": case "4~": return Keys.End;
                            case "5~": return Keys.PgUp; case "6~": return Keys.PgDn; case "2~": return Keys.Ins; case "3~": return Keys.Del;
                            case "P": case "11~": return Keys.F1;
                        }
                        continue;
                    }
                    pushback.Enqueue(b2);
                    return 27;
                }
                if (b == 127) return 8;
                return b > 127 ? Cp437.GetString(new[] { (byte)b })[0] : b;
            }
        }

        /// <summary>Line input with editing. Returns null on ESC if allowEsc.</summary>
        public string GetLine(int max, InputFlags flags = InputFlags.None, string def = "", bool allowEsc = false)
        {
            var sb = new StringBuilder(def ?? "");
            if (sb.Length > 0 && (flags & InputFlags.NoEdit) == 0) Write((flags & InputFlags.Password) != 0 ? new string('*', sb.Length) : sb.ToString());
            else sb.Clear();
            while (true)
            {
                int k = GetKey();
                if (k == '\r') { Write("\r\n"); LinesSinceMore = 0; return sb.ToString(); }
                if (k == 27 && allowEsc) { Write("\r\n"); return null; }
                if (k == 8)
                {
                    if (sb.Length > 0) { sb.Length--; SendRaw(new byte[] { 8, 32, 8 }); }
                    continue;
                }
                if (k == 21 || k == 24) { while (sb.Length > 0) { sb.Length--; SendRaw(new byte[] { 8, 32, 8 }); } continue; } // ^U ^X
                if (k == 23)  // ^W delete word
                {
                    while (sb.Length > 0 && sb[sb.Length - 1] == ' ') { sb.Length--; SendRaw(new byte[] { 8, 32, 8 }); }
                    while (sb.Length > 0 && sb[sb.Length - 1] != ' ') { sb.Length--; SendRaw(new byte[] { 8, 32, 8 }); }
                    continue;
                }
                if (k < 32 || k > 0xFFFF) continue;
                char c = (char)k;
                if ((flags & InputFlags.Numeric) != 0 && !char.IsDigit(c) && !(c == '-' && sb.Length == 0)) continue;
                if ((flags & InputFlags.Phone) != 0 && !(char.IsDigit(c) || c == '-' || c == '(' || c == ')' || c == ' ' || c == '+' || c == '.')) continue;
                if ((flags & InputFlags.FileName) != 0 && (c == '\\' || c == '/' || c == ':' || c == '"' || c == '<' || c == '>' || c == '|')) continue;
                if ((flags & InputFlags.Upper) != 0) c = char.ToUpperInvariant(c);
                if (sb.Length >= max) continue;
                sb.Append(c);
                Write((flags & InputFlags.Password) != 0 ? "*" : c.ToString());
            }
        }

        public bool YesNo(string prompt, bool def)
        {
            Write(prompt);
            while (true)
            {
                int k = GetKey();
                if (k == '\r') { WriteLine(def ? "Yes" : "No"); return def; }
                if (k == 'y' || k == 'Y') { WriteLine("Yes"); return true; }
                if (k == 'n' || k == 'N') { WriteLine("No"); return false; }
            }
        }

        public void Hangup()
        {
            try { Sock.Shutdown(SocketShutdown.Both); } catch { }
            try { Sock.Close(); } catch { }
        }
        public bool Connected { get { try { return !(Sock.Poll(0, SelectMode.SelectRead) && Sock.Available == 0); } catch { return false; } } }
    }
}
