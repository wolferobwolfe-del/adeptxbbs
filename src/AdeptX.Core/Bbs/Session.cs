// AdeptXBBS for Windows - (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software.
// A caller's session: login, new user, logon sequence, meta variables, text display.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using AdeptX.Config;
using AdeptX.Data;
using AdeptX.Text;
using AdeptX.Util;

namespace AdeptX.Bbs
{
    public partial class Session : ITextContext
    {
        public static readonly Session Placeholder = new Session();
        public BbsSystem Sys;
        public AdeptConfig Cfg => Sys.Cfg;
        public Terminal T;
        public NodeInfo Node;
        public UserRecord U;
        public DateTime LogonTime = DateTime.Now;
        public int TimeLimitMin = 60;
        public MessageArea MsgArea;
        public FileArea FileArea;
        public string LastInput = "";
        public string ConnType = "Telnet";
        public Message CurMsg;
        public HashSet<int> TaggedAreas = new HashSet<int>();
        public List<FileEntry> DownloadBatch = new List<FileEntry>();
        public bool LoggedOn, Hangup;
        uint callNumber;
        int pagesThisCall;
        readonly Random rnd = new Random();

        Session() { }
        public Session(BbsSystem sys, NodeInfo node, Terminal t, string connType)
        {
            Sys = sys; Node = node; T = t; ConnType = connType;
            T.TimeCheck = () => !LoggedOn || MinutesLeft > 0;
            T.IdleSeconds = Math.Max(60, Cfg.IdleMinutes * 60);
        }

        void L(string m) => Log.Info("Node" + Node.Number, m);

        // ------------------------------------------------------------------ ITextContext
        public bool Ansi => U == null ? T.Ansi : U.Has(UA.Ansi) || U.Has(UA.Color);
        public bool Color => U == null ? T.Color : U.Has(UA.Color);
        public bool HighAscii => U == null ? T.HighAscii : U.Has(UA.HighAscii);
        public bool Expert => U != null && U.Has(UA.Expert);
        public bool Twit => U != null && U.Has(UA.Twit);
        public bool Novice => U == null || U.Has(UA.Novice);
        public void LogLine(string text) { if (!string.IsNullOrWhiteSpace(text)) L(text.Trim()); }

        public int MinutesLeft => Math.Max(0, TimeLimitMin - (int)(DateTime.Now - LogonTime).TotalMinutes);
        public int SecondsLeft => Math.Max(0, TimeLimitMin * 60 - (int)(DateTime.Now - LogonTime).TotalSeconds);
        public int MinutesOn => (int)(DateTime.Now - LogonTime).TotalMinutes;

        // ------------------------------------------------------------------ output helpers
        public void W(string s) => T.Write(s);
        public void WL(string s = "") => T.WriteLine(s);
        /// <summary>Show Language.Text prompt #n (or the built-in fallback text, which is also meta/literal expanded).</summary>
        public void P(int n, string fallback, params object[] args) => T.Write(Sys.Lang.Render(n, this, fallback, args));
        public string PS(int n, string fallback, params object[] args) => Sys.Lang.Render(n, this, fallback, args);
        public string C(string ansi) => Color ? ansi : "";
        public string Hi(string s) => Color ? "\x1b[1;37m" + s + "\x1b[0;36m" : s;

        public string Ask(string prompt, int max, InputFlags f = InputFlags.None, string def = "")
        {
            T.ResetMore();
            W(prompt);
            var s = T.GetLine(max, f, def);
            LastInput = s;
            return s;
        }
        public bool YesNo(string prompt, bool def) { T.ResetMore(); return T.YesNo(prompt, def); }

        /// <summary>Find a text file in \Text (or another dir), preferring .RIP/.AVT/.ANS per user settings, then .ASC.</summary>
        public string FindText(string name, string dir = null)
        {
            dir ??= Cfg.TextDir;
            if (string.IsNullOrWhiteSpace(name)) return null;
            if (Path.IsPathRooted(name) && File.Exists(name)) return name;
            var baseName = Path.GetExtension(name).Length > 0 && (Str.Eq(Path.GetExtension(name), ".asc") || Str.Eq(Path.GetExtension(name), ".ans"))
                ? Path.Combine(Path.GetDirectoryName(name) ?? "", Path.GetFileNameWithoutExtension(name)) : name;
            var exts = new List<string>();
            if (U != null && U.Has(UA.Rip)) exts.Add(".RIP");
            if (U != null && U.Has(UA.Avatar)) exts.Add(".AVT");
            if (Ansi) exts.Add(".ANS");
            exts.Add(".ASC");
            foreach (var e in exts)
            {
                var f = FindFileCI(dir, baseName + e);
                if (f != null) return f;
            }
            return FindFileCI(dir, name);
        }
        /// <summary>Case-insensitive file lookup (Adept files came from case-preserving HPFS).</summary>
        public static string FindFileCI(string dir, string name)
        {
            if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(name)) return null;
            var p = Path.Combine(dir, name);
            if (File.Exists(p)) return p;
            try
            {
                var sub = Path.GetDirectoryName(p); var fn = Path.GetFileName(p);
                if (!Directory.Exists(sub)) return null;
                return Directory.GetFiles(sub).FirstOrDefault(f => Str.Eq(Path.GetFileName(f), fn));
            }
            catch { return null; }
        }

        /// <summary>Display a text file. flags per menu type 51: 1 pause, 2 metas+literals, 4 abortable, 16 hit-enter, 32 no literal, 64 no meta, 128 cls.</summary>
        public bool ShowText(string name, int flags = 7, string dir = null)
        {
            var f = FindText(name, dir);
            if (f == null) return false;
            var text = File.ReadAllText(f, Cp437.Enc);
            int eof = text.IndexOf('\x1a'); if (eof >= 0) text = text.Substring(0, eof);
            if ((flags & 128) != 0) T.Cls();
            if ((flags & 2) != 0 || (flags & 96) != 96)
            {
                if ((flags & 32) == 0 && (flags & 2) != 0 && Path.GetExtension(f).ToUpperInvariant() == ".ASC") text = Str.ConvertLiterals(text);
                if ((flags & 64) == 0) text = LanguageText.Metas(text, this);
            }
            bool savedPause = T.Paused;
            T.Paused = (flags & 1) != 0 && !(U?.Has(UA.NoMore) ?? false);
            T.ResetMore();
            W(text.Replace("\r\n", "\n"));
            bool aborted = T.Aborted;
            T.Aborted = false; T.Paused = savedPause;
            if ((flags & 16) != 0) T.Pause();
            return !aborted;
        }

        // ------------------------------------------------------------------ meta variables
        static string Onoff(bool b) => b ? "ON" : "OFF";
        string AnsiFg(int n, bool bright) => Color ? $"\x1b[{(bright ? "1" : "0")};{30 + n}m" : "";
        UserRecord loginCandidate;   // user being logged in (for prompts shown before the password, e.g. #198)
        public string Meta(string code)
        {
            var u = U ?? loginCandidate;
            var mb = MsgArea; var m = CurMsg;
            string P9(object o) => Str.PadL(Convert.ToString(o, CultureInfo.InvariantCulture), 9);
            switch (code)
            {
                // System
                case "S0": return Sys.TotalCalls.ToString();
                case "S1": return Cfg.MinAge.ToString();
                case "S2": return Cfg.MaxAge.ToString();
                case "S3": return Cfg.Nodes.ToString();
                case "S4": return "0";
                case "S5": return Cfg.MaxPages.ToString();
                case "S6": return Cfg.BbsName;
                case "S7": return Cfg.SysopName;
                case "S8": return ConnType == "Telnet" ? "Telnet" : "115200";
                case "SA": return Node.Activity;
                case "SB": return "CONNECT " + ConnType.ToUpperInvariant();
                case "SC": { var t = DateTime.Now - Sys.Started; return $"{t.Days:00}{t.Hours:00}{t.Minutes:00}{t.Seconds:00}"; }
                case "SD": return Sys.Started.ToString("yyMMddHHmmss");
                case "SE": { var t = TimeSpan.FromMilliseconds(Environment.TickCount & int.MaxValue); return $"{t.Days:00}{t.Hours:00}{t.Minutes:00}{t.Seconds:00}"; }
                // Time / date
                case "T0": return MinutesLeft.ToString();
                case "T1": return MinutesOn.ToString();
                case "T2": return SecondsLeft.ToString();
                case "D0": return DateTime.Now.ToString("MMM", CultureInfo.InvariantCulture);
                case "D1": return DateTime.Now.ToString("ddd", CultureInfo.InvariantCulture);
                case "D2": return DateTime.Now.Year.ToString();
                case "D3": return DateTime.Now.Month.ToString();
                case "D4": return DateTime.Now.Day.ToString();
                case "D5": return DateTime.Now.ToString("MMMM", CultureInfo.InvariantCulture);
                case "D6": return DateTime.Now.ToString("dddd", CultureInfo.InvariantCulture);
                case "D7": return DateTime.Now.ToString("HH:mm:ss");
                case "D8": return DateTime.Now.ToString("ddd MMM d HH:mm:ss yyyy", CultureInfo.InvariantCulture);
                case "I0": return LastInput ?? "";
                case "LN": return Node.Number.ToString();
                case "H0": return T.Sock.Handle.ToInt64().ToString();
                case "PB": T.Pause(null, anyKey: true); return "";
                case "PC": T.Pause(Color ? "\x1b[0;1;34mPress \x1b[33m[\x1b[37mEnter\x1b[33m]\x1b[0m " : "Press [Enter] "); return "";
                case "PD": System.Threading.Thread.Sleep(500); return "";
                case "PG": System.Threading.Thread.Sleep(33); return "";
                case "PN": T.NonStop = false; return "";
                case "PO": T.NonStop = true; return "";
                case "PM": return T.More() ? "" : "";
                case "PA": return Color ? $"\x1b[1;{31 + rnd.Next(7)}m" : "";
                case "PH": return "|/-\\"[DateTime.Now.Millisecond / 250 % 4].ToString();
                case "Q5": case "Q6": T.LinesSinceMore++; return "";
                case "CL": return Ansi ? "\x1b[K" : "";
                case "CS": T.Cls(); return "";
                case "QE": return Color ? "\x1b[0m" : "";
            }
            if (code[0] == 'F' && code.Length == 2)
            {
                // F1..FG: black, dk blue, dk green, dk cyan, dk red, dk magenta, brown, lt gray, dk gray, blue, green, cyan, red, magenta, yellow, white
                int[] map = { 0, 4, 2, 6, 1, 5, 3, 7 };
                int idx = "123456789ABCDEFG".IndexOf(code[1]);
                if (idx >= 0) return Color ? $"\x1b[{(idx >= 8 ? "1" : "0")};{30 + map[idx % 8]}m" : "";
            }
            if (code[0] == 'B' && code.Length == 2)
            {
                int[] map = { 0, 4, 2, 6, 1, 5, 3, 7 };
                int idx = "12345678".IndexOf(code[1]);
                if (idx >= 0) return Color ? $"\x1b[{40 + map[idx]}m" : "";
            }
            if (u != null)
            {
                switch (code)
                {
                    case "U0": return u.Name;
                    case "U1": return u.Handle;
                    case "U2": return u.Address;
                    case "U3": return u.HomePhone;
                    case "U4": return u.Interests;
                    case "U5": return u.ComputerType.ToString();
                    case "U6": return u.ComputerType > 0 && u.ComputerType <= Cfg.Computers.Count ? Cfg.Computers[u.ComputerType - 1] : "";
                    case "U7": return u.UserId.ToString();
                    case "U8": return "0";
                    case "U9": return u.BirthYear > 0 ? $"{u.BirthYear % 100:00}/{u.BirthMonth:00}/{u.BirthDay:00}" : "";
                    case "UA": return u.Credit.ToString();
                    case "UB": return TimeLimitMin.ToString();
                    case "UC": return (u.TimeToday / 60).ToString();
                    case "UD": return u.TimePerDay.ToString();
                    case "UE": return u.NumCalls.ToString();
                    case "UF": return u.UlNum.ToString();
                    case "UG": return u.DlNum.ToString();
                    case "UH": return u.UlK.ToString();
                    case "UI": return u.DlK.ToString();
                    case "UJ": return u.UlKToday.ToString();
                    case "UK": return u.DlKToday.ToString();
                    case "UL": return u.UlKPerDay.ToString();
                    case "UM": return u.DlKPerDay.ToString();
                    case "UN": return u.Sec1.ToString();
                    case "UO": return u.Sec2.ToString();
                    case "UP": return u.Flags1.ToString();
                    case "UQ": return u.Flags2.ToString();
                    case "UR": return ((uint)u.Attr).ToString();
                    case "US": return ((uint)u.Attr2).ToString();
                    case "UT": return u.ScreenLength.ToString();
                    case "UU": return u.ScreenWidth.ToString();
                    case "UV": return u.LastMsgArea.ToString();
                    case "UW": return u.LastFileArea.ToString();
                    case "UX": return u.Protocol == 0 ? "" : u.Protocol.ToString();
                    case "UY": return u.Archiver == 0 ? "" : u.Archiver.ToString();
                    case "UZ": return u.TimePerCall.ToString();
                    case "V3": return u.Age.ToString();
                    case "V4": return Color ? "1" : "0";
                    case "V5": return Cfg.Group(u.Group)?.Name ?? u.Group.ToString();
                    case "V6": return u.NumPosts.ToString();
                    case "V7": return P9(u.UlNum); case "V8": return P9(u.DlNum); case "V9": return P9(u.UlK); case "VA": return P9(u.DlK);
                    case "VB": return P9(u.UlKToday); case "VC": return P9(u.DlKToday); case "VD": return P9(u.UlKPerDay); case "VE": return P9(u.DlKPerDay);
                    case "VF": return Str.PadR(u.Name, 36);
                    case "VG": return Str.PadR(u.Handle, 36);
                    case "VH": return u.MaxBankTime.ToString();
                    case "VI": return u.BankTime.ToString();
                    case "VJ": return u.CallsToday.ToString();
                    case "VK": return u.TotalMinsEver.ToString();
                    case "VL": return u.Name.Split(' ')[0];
                    case "VM": return Node.LastUser;
                    case "O7": return u.BankTime.ToString();
                    case "O9": return u.City;
                    case "P1": return u.Address1;
                    case "P2": return u.State;
                    case "P3": return u.Zip;
                    case "P4": return u.DataPhone;
                    case "P5": return u.FaxPhone;
                    case "PF": return "Text";
                    case "PI": return Onoff(u.Has(UA.NewMsgs));
                    case "PJ": return Onoff(u.Has(UA.NewFiles));
                    case "Q9": return ProtocolName(u.Protocol);
                    case "QA": return "ZIP";
                    case "QB": return (u.MaxMailPkt * 1024).ToString();
                    case "O1": return Onoff(u.Has(UA.Ansi));
                    case "O2": return Onoff(u.Has(UA.Color));
                    case "O3": return Onoff(u.Has(UA.HighAscii));
                    case "O4": return Onoff(u.Has(UA.NoMore));
                    case "O5": return Onoff(u.Has(UA.NoClear));
                    case "O6": return Onoff(u.Has(UA.Cold));
                    case "P6": return Onoff(u.Has(UA.Avatar));
                    case "P7": return Onoff(u.Has(UA.AnsiTe2));
                    case "P9": return Onoff(u.Has(UA.Available));
                    case "PE": return Onoff(u.Has(UA2.MonitorMail));
                    case "K0": return (u.UlK * 1024L).ToString(); case "K1": return (u.DlK * 1024L).ToString();
                    case "K2": return (u.UlKToday * 1024L).ToString(); case "K3": return (u.DlKToday * 1024L).ToString();
                    case "K4": return (u.UlKPerDay * 1024L).ToString(); case "K5": return (u.DlKPerDay * 1024L).ToString();
                    case "K6": return (Math.Max(0, (long)u.DlKPerDay - u.DlKToday) * 1024).ToString();
                    case "K7": return Math.Max(0, (long)u.DlKPerDay - u.DlKToday).ToString();
                    case "K9": return (Math.Max(0, (long)u.UlKPerDay - u.UlKToday) * 1024).ToString();
                    case "KA": return Math.Max(0, (long)u.UlKPerDay - u.UlKToday).ToString();
                }
            }
            if (mb != null)
            {
                switch (code)
                {
                    case "M0": case "Q1": return mb.Name;
                    case "M1": case "Q4": return AreaCount(mb).ToString();
                    case "M2": return LastRead(mb).ToString();
                    case "M3": case "Q2": return mb.Number.ToString();
                    case "M4": return (LastRead(mb) + 1).ToString();
                    case "M5": case "Q3": return mb.Descr;
                    case "M6": return Str.PadR(mb.Name, 12);
                    case "M7": return Str.PadL(AreaCount(mb).ToString(), 5);
                    case "M8": return Str.PadL(LastRead(mb).ToString(), 5);
                    case "M9": return Str.PadR(mb.Number.ToString(), 5);
                    case "MA": return Str.PadR((LastRead(mb) + 1).ToString(), 5);
                    case "MB": return Str.PadR(mb.Descr, 48);
                    case "Q7": return LastRead(mb) < HighMsg(mb) ? "*" : " ";
                    case "Q8": return TaggedAreas.Contains(mb.Number) ? "+" : " ";
                }
            }
            if (m != null)
            {
                switch (code)
                {
                    case "MC": return m.MsgNum.ToString();
                    case "MD": return PS(361, "%-30.30s", m.From).TrimEnd();
                    case "ME": return m.Date;
                    case "MF": return PS(363, "%-30.30s", m.To).TrimEnd();
                    case "MG": return m.Private ? PS(352, " [Private]") : "";
                    case "MH": return (m.Attr & FidoAttr.Read) != 0 ? PS(353, " [Received]") : "";
                    case "MI": return m.Deleted ? PS(355, " [Deleted]") : "";
                    case "MJ": return MsgArea?.IsNet == true ? PS(356, " [Netmail]") : "";
                    case "MK": return MsgArea?.IsEcho == true ? PS(357, " [Echomail]") : "";
                    case "ML": return (m.XAttr & XAttr.Keep) != 0 ? PS(358, "+") : "";
                    case "MM": return (m.Attr & FidoAttr.File) != 0 ? PS(370, " [File]") : "";
                    case "MN": return (m.Attr & FidoAttr.Frq) != 0 ? PS(371, " [FReq]") : "";
                    case "MO": return (m.Attr & FidoAttr.Urq) != 0 ? PS(372, " [URq]") : "";
                    case "MP": return (m.Attr & FidoAttr.Kill) != 0 ? PS(373, " [Kill/Sent]") : "";
                    case "MQ": return (m.Attr & FidoAttr.Crash) != 0 ? PS(374, " [Crash]") : "";
                    case "MR": return (m.Attr & FidoAttr.Sent) != 0 ? PS(375, " [Sent]") : "";
                    case "MS": return (m.XAttr & XAttr.Host) != 0 ? PS(376, " [Host]") : "";
                    case "MT": return (m.XAttr & XAttr.Hold) != 0 ? PS(377, " [Hold]") : "";
                    case "MU": return (m.XAttr & XAttr.Anon) != 0 ? PS(378, " [Anonymous]") : "";
                    case "MV": return m.Orig.Zone.ToString(); case "MW": return m.Orig.Net.ToString(); case "MX": return m.Orig.Node.ToString(); case "MY": return m.Orig.Point.ToString();
                    case "A2": return m.Dest.Zone.ToString(); case "A3": return m.Dest.Net.ToString(); case "A4": return m.Dest.Node.ToString(); case "A5": return m.Dest.Point.ToString();
                    case "A6": return "Subj: ";
                    case "A7": return m.Subject;
                    case "A8": return Str.PadR(m.Subject, 20);
                    case "A9": return Str.PadR(m.From, 20);
                    case "AA": return Str.PadR(m.To, 20);
                    case "AB": return Str.PadR(m.MsgNum.ToString(), 5);
                    case "DA": return m.To; case "DB": return m.Subject; case "DC": return MsgArea?.Name ?? ""; case "DD": return m.Dest.ToString(); case "DE": return MsgArea?.Number.ToString() ?? "";
                    case "QC": return m.TimeRecv != 0 ? Str.PadR(UnixTime.FromUnix(m.TimeRecv).ToString("ddd MMM dd HH:mm:ss yyyy", CultureInfo.InvariantCulture), 24) : Str.PadR("", 24);
                    case "QD": return Str.PadL(m.TimesRead.ToString(), 5);
                }
            }
            if (FileArea != null)
            {
                switch (code) { case "A0": return FileArea.Name; case "A1": return FileArea.Number.ToString(); case "R0": return FileArea.Descr; }
            }
            switch (code) { case "L0": return "Library"; case "L1": return "0"; }
            return null;
        }

        // ------------------------------------------------------------------ main entry
        public void Run()
        {
            Node.Session = this;
            Node.Ip = T.RemoteIp; Node.Connection = ConnType; Node.Activity = "Logging in";
            try
            {
                callNumber = Sys.CountCall();
                L($"Connect {ConnType} from {T.RemoteIp} ({T.TermType}, {T.Width}x{T.Height})");
                while (true)
                {
                    if (!Login()) return;
                    LoggedOn = true; Hangup = false;
                    Node.UserName = U.Name;
                    Sys.LogCaller(Node.Number, U.Name, T.RemoteIp);
                    LogonSequence();
                    MainLoop();
                    if (LoggedOn || Hangup) break;          // menu type 1002 clears LoggedOn to re-login
                    U = null; Node.UserName = ""; menuStack.Clear();
                }
            }
            catch (CarrierLostException) { L("Carrier lost"); }
            catch (IdleTimeoutException)
            {
                try { P(1420, "\r\n{FDIdle time limit exceeded - goodbye!{QE\r\n"); } catch { }
                L("Idle timeout");
            }
            catch (TimeExpiredException)
            {
                try { ShowText("NoMoreTime"); P(1450, "\r\n\x1b[0;1;31mYour time is up. Call again soon!\x1b[0m\r\n"); } catch { }
                L("Time limit reached");
            }
            catch (Exception ex) { Log.Error("Node" + Node.Number, ex); try { WL("\r\nSystem error, sorry. Please call back."); } catch { } }
            finally
            {
                try { if (LoggedOn) SaveUserOnLogoff(); } catch (Exception ex) { Log.Error("Node" + Node.Number, ex); }
                try { T.Hangup(); } catch { }
                L("Disconnected" + (U != null ? $" ({U.Name}, {MinutesOn} min)" : ""));
            }
        }

        // ------------------------------------------------------------------ login
        bool Login()
        {
            T.Cls();
            W(C("\x1b[0;1;36m") + $"{Version.Product} v{Version.Long}" + C("\x1b[0;36m") + $" - Node {Node.Number}\r\n" + C("\x1b[0m"));
            if (FindText($"Login{Node.Number}") != null) ShowText($"Login{Node.Number}", 1); else ShowText("Login", 1);
            AnsiDetect();
            int tries = 0;
            while (tries++ < Math.Max(1, Cfg.MaxNameTries))
            {
                W(PS(12, "\r\n{FFFirst {FGand {FFLast Name{FG: "));
                var name = T.GetLine(35).Trim();
                name = System.Text.RegularExpressions.Regex.Replace(name, @"\s+", " ");
                if (name.Length == 0) { tries--; continue; }
                if (Str.Eq(name, "NEW")) return NewUser(null);
                name = Pretty(name);
                var u = Sys.Users.Find(name);
                if (u == null)
                {
                    if (!Cfg.UseHandles && !name.Contains(" "))
                    {
                        P(7, "\r\nPlease enter your first AND last name.\r\n");
                        continue;
                    }
                    P(197, "");
                    P(147, "\r\nName entered: \"%s\"", name);
                    if (YesNo(PS(1400, "\r\nCan't find that name. Are you a new user? [y/N] "), false)) return NewUser(name);
                    continue;
                }
                if (u.Has(UA.LockedOut)) { ShowText("LockedOut"); P(191, "\r\nThat account is locked out.\r\n"); return false; }
                if (Sys.IsOnline(u.Name, Node.Number)) { P(6, "\r\nYou are already logged on another node.\r\n"); return false; }
                loginCandidate = u;
                ShowText("GetPassword");
                P(198, "");
                for (int pt = 0; pt < Math.Max(1, Cfg.MaxPasswordTries); pt++)
                {
                    W(PS(1401, "\r\n{FFPassword{FG: "));
                    var pw = T.GetLine(30, InputFlags.Password);
                    if (u.CheckPassword(pw)) { U = u; return true; }
                    ShowText("BadPassword");
                    P(1402, "\r\nIncorrect password.\r\n");
                    L($"Bad password for {u.Name}");
                }
                ShowText("BadPass");
                RunAutoMenu("BadPass");
                return false;
            }
            ShowText("DumbUser");
            P(5, "\r\nBye.\r\n");
            RunAutoMenu("DumbUser");
            return false;
        }

        static string Pretty(string n) => string.Join(" ", n.Split(' ').Select(w => w.Length == 0 ? w : char.ToUpperInvariant(w[0]) + (w.Length > 1 && w.Substring(1).All(char.IsUpper) ? w.Substring(1).ToLowerInvariant() : w.Substring(1))));

        void AnsiDetect()
        {
            // Ask the terminal for a cursor position report; any answer means ANSI.
            T.SendRaw(Cp437.GetBytes("\x1b[6n"));
            int k = T.GetByte(1500);
            bool ansi = false;
            if (k == 27)
            {
                ansi = true;
                var until = DateTime.UtcNow.AddMilliseconds(300);
                while (DateTime.UtcNow < until) { int x = T.GetByte(100); if (x == 'R' || x < 0) break; }
            }
            else if (k >= 0) { /* user typed something */ }
            var tt = T.TermType.ToLowerInvariant();
            if (tt.Contains("ansi") || tt.Contains("xterm") || tt.Contains("vt1") || tt.Contains("syncterm") || tt.Contains("linux") || tt.Contains("screen")) ansi = true;
            T.Ansi = T.Color = ansi;
            if (tt.Contains("utf") && !tt.Contains("cp437")) T.HighAscii = false;
        }

        bool NewUser(string name)
        {
            if (!Cfg.AllowNewUsers) { ShowText("NoNewUsers"); ShowText("Preregister"); P(2, "\r\nSorry, preregistered users only.\r\n"); return false; }
            ShowText("NewUser");
            P(194, "");
            ShowText("BeforeNew");
            P(21, "\r\n{FFNew user signup.{FG\r\n");
            while (true)
            {
                if (string.IsNullOrEmpty(name))
                {
                    name = Pretty(Ask(PS(1403, "\r\nYour real name (first and last): "), 35).Trim());
                    if (name.Length == 0) return false;
                }
                if (AdeptFiles.InTrashcan(Path.Combine(Cfg.SystemDir, "Trashcan"), name)) { ShowText("Trashcan"); P(192, "\r\nThat name is not allowed here.\r\n"); L($"Trashcan name {name}"); return false; }
                if (Sys.Users.Find(name) != null) { WL("\r\nThat name is already in use."); name = null; continue; }
                if (YesNo($"\r\nIs \"{name}\" correct? [Y/n] ", true)) break;
                name = null;
            }
            var u = new UserRecord(Sys.Users.Layout) { Name = name };
            if (Cfg.AskHandle)
            {
                while (true)
                {
                    var h = Ask(PS(1404, "\r\nHandle/alias (Enter for none): "), 35).Trim();
                    if (h.Length > 0 && Sys.Users.Find(h) != null) { WL("That handle is in use."); continue; }
                    u.Handle = h; break;
                }
            }
            string pw;
            while (true)
            {
                pw = Ask(PS(1405, "\r\nChoose a password (4+ characters): "), 30, InputFlags.Password);
                if (pw.Length < 4) { WL("Too short."); continue; }
                if (Ask(PS(1406, "Enter it again to verify: "), 30, InputFlags.Password) != pw) { WL("Passwords don't match."); continue; }
                break;
            }
            if (Cfg.AskPhone)
            {
                u.HomePhone = Ask(PS(1407, "\r\nVoice phone number: "), 20, InputFlags.Phone);
                if (u.HomePhone.Length > 0 && AdeptFiles.InPhonecan(Path.Combine(Cfg.SystemDir, "Phonecan"), u.HomePhone)) { ShowText("PhoneCan"); P(193, "\r\nThat phone number is not accepted.\r\n"); return false; }
            }
            if (Cfg.AskAddress)
            {
                u.Address = Ask(PS(1408, "Street address: "), 59);
                u.City = Ask(PS(1409, "City: "), 19);
                u.State = Ask(PS(1410, "State/Province: "), 4, InputFlags.Upper);
                u.Zip = Ask(PS(1411, "ZIP/Postal code: "), 9, InputFlags.Upper);
                u.Country = Ask(PS(1412, "Country: "), 23);
            }
            if (Cfg.AskBirthday) AskBirthday(u);
            if (Cfg.MinAge > 0 && u.BirthYear > 0 && u.Age < Cfg.MinAge || Cfg.MaxAge > 0 && u.Age > Cfg.MaxAge) { ShowText("BadAge"); P(26, "\r\nBye.\r\n"); return false; }
            if (Cfg.AskGender)
            {
                var g = Sys.Lang.Keys(505, "MF");
                var gs = Ask(PS(1413, $"Gender ({string.Join("/", g.Select(c => c.ToString()))}): "), 1, InputFlags.Upper);
                u.Gender = gs.Length > 0 && g.Contains(gs[0]) ? gs[0] : 'O';
            }
            if (Cfg.Computers.Count > 0)
            {
                WL("\r\nComputer types:");
                for (int i = 0; i < Cfg.Computers.Count; i++) WL($" {i + 1,2}) {Cfg.Computers[i]}");
                u.ComputerType = Math.Max(0, Math.Min(Cfg.Computers.Count, Str.ToInt(Ask("Your computer: ", 2, InputFlags.Numeric))));
            }
            bool ansi = YesNo(PS(1414, "\r\nDo you want ANSI color? [Y/n] "), T.Ansi);
            // create
            var created = Sys.Users.Create(name);
            created.Handle = u.Handle; created.HomePhone = u.HomePhone; created.Address = u.Address; created.City = u.City; created.State = u.State;
            created.Zip = u.Zip; created.Country = u.Country; created.BirthYear = u.BirthYear; created.BirthMonth = u.BirthMonth; created.BirthDay = u.BirthDay;
            created.Gender = u.Gender; created.ComputerType = u.ComputerType;
            created.SetPassword(pw);
            created.Set(UA.Ansi, ansi); created.Set(UA.Color, ansi);
            created.ScreenWidth = T.Width; created.ScreenLength = T.Height;
            ApplyGroup(created, Cfg.NewUserGroup, true);
            created.ReAsked = true;
            // the first user on a fresh system becomes the sysop
            if (created.RecordNo == 0 || Str.Eq(created.Name, Cfg.SysopName)) { ApplyGroup(created, Cfg.Groups.Count > 0 ? Cfg.Groups.Max(g => g.Number) : 100, true); created.Sec1 = Math.Max(created.Sec1, 100); created.Sec2 = Math.Max(created.Sec2, 100); created.Flags1 = created.Flags2 = 0xFFFFFFFF; }
            Sys.Users.Save(created);
            U = created;
            L($"New user {created.Name} created (record {created.RecordNo})");
            RunAutoMenu("NewUser");
            if (FindMenu("EditYou") != null) { ShowText("FixUser"); RunMenu("EditYou"); }
            Sys.Users.Save(U);
            return true;
        }

        void AskBirthday(UserRecord u)
        {
            ShowText("NewBirthday");
            P(195, "");
            for (int attempt = 0; attempt < 3; attempt++)
            {
                var y = Str.ToInt(Ask(PS(1415, "\r\nYear you were born (4 digits): "), 4, InputFlags.Numeric));
                if (y < 100) y += 1900;
                var mo = Str.ToInt(Ask(PS(23, "Month (1-12): "), 2, InputFlags.Numeric));
                var d = Str.ToInt(Ask(PS(24, "Day (1-31): "), 2, InputFlags.Numeric));
                if (y < 1900 || y > DateTime.Now.Year || mo < 1 || mo > 12 || d < 1 || d > DateTime.DaysInMonth(y, mo)) { WL("That isn't a valid date."); continue; }
                u.BirthYear = y; u.BirthMonth = mo; u.BirthDay = d;
                if (YesNo(PS(1416, $"\r\nBorn {new DateTime(y, mo, d):MMMM d, yyyy}. Correct? [Y/n] "), true)) return;
            }
        }

        /// <summary>Apply a Groups entry's limits to a user (respecting G_SECOVERWRITE / G_FLAGSOVERWRITE / G_TIMEOVERWRITE).</summary>
        public void ApplyGroup(UserRecord u, int groupNum, bool force)
        {
            var g = Cfg.Group(groupNum);
            u.Group = groupNum;
            if (g == null)
            {
                u.Sec1 = u.Sec2 = (uint)groupNum; u.TimePerDay = 60; u.TimePerCall = 0; u.DlKPerDay = 5000; u.UlKPerDay = 5000;
                return;
            }
            if (force || (g.Flags & 2) != 0) { u.Sec1 = g.Sec1; u.Sec2 = g.Sec2; }
            if (force || (g.Flags & 1) != 0) { u.Flags1 = g.Flags1; u.Flags2 = g.Flags2; } else { u.Flags1 |= g.Flags1; u.Flags2 |= g.Flags2; }
            if (force || (g.Flags & 8) != 0) { u.TimePerDay = g.MinutesPerDay; u.TimePerCall = g.MinutesPerCall; }
            u.MaxBankTime = (int)g.MaxBankTime; u.UlKPerDay = g.MaxUKPerDay; u.DlKPerDay = g.MaxDKPerDay;
        }

        // ------------------------------------------------------------------ after login
        void LogonSequence()
        {
            var now = DateTime.Now;
            var last = UnixTime.FromUnix(U.LastLogon);
            if (last.Date != now.Date) { U.TimeToday = 0; U.CallsToday = 0; U.UlKToday = 0; U.DlKToday = 0; }
            U.CallsToday++; U.NumCalls++;
            // group expiration
            var g = Cfg.Group(U.Group);
            if (g != null && g.DaysBeforeExpiration > 0 && U.Expires == 0) U.Expires = UnixTime.ToUnix(now.AddDays(g.DaysBeforeExpiration));
            if (U.Expires != 0 && UnixTime.FromUnix(U.Expires) < now && g != null && g.ExpireToGroup > 0)
            { ApplyGroup(U, g.ExpireToGroup, true); U.Expires = 0; L($"Group expired -> {g.ExpireToGroup}"); }
            int perDay = (int)(U.TimePerDay == 0 ? 60 : U.TimePerDay);
            int usedToday = (int)(U.TimeToday / 60);
            int left = Math.Max(0, perDay - usedToday) + Math.Max(0, U.TimeCredit);
            if (U.TimePerCall > 0) left = Math.Min(left, (int)U.TimePerCall);
            // events: shorten the call before a forced event
            var ev = EventsLimit();
            if (ev.HasValue && ev.Value < left) { left = Math.Max(1, ev.Value); ShowText("timeadjusted"); }
            TimeLimitMin = left;
            LogonTime = now;
            if (left <= 0) { ShowText("NoMoreTime"); P(1417, "\r\nYou have used all of your time for today.\r\n"); throw new TimeExpiredException(); }
            T.Paused = !U.Has(UA.NoMore);
            T.Ansi = U.Has(UA.Ansi) || U.Has(UA.Color); T.Color = U.Has(UA.Color); T.HighAscii = U.Has(UA.HighAscii);
            if (U.ScreenLength >= 10) T.Height = U.ScreenLength;
            MsgArea = Cfg.MsgArea(U.LastMsgArea) ?? Cfg.MsgAreas.FirstOrDefault(a => CanRead(a));
            FileArea = Cfg.FileArea(U.LastFileArea) ?? Cfg.FileAreas.FirstOrDefault(a => CanRead(a));
            LoadTags();
            if (U.LastLogon != 0) U.SysopComment = U.SysopComment; // no-op; keeps record shape
            var prevLogon = last;
            U.LastLogon = UnixTime.ToUnix(now);
            U.LogonToday = UnixTime.ToUnix(now);
            Sys.Users.Save(U);
            L($"{U.Name} logged on (call #{callNumber}, {TimeLimitMin} min)");

            if (FindText($"Welcome{Node.Number}") != null) ShowText($"Welcome{Node.Number}", 1); else if (!ShowText("Welcome", 1)) P(200, "\r\nWelcome to {S6}, {VL}!\r\n");
            ShowText($"Level{U.Sec1}");
            if (g != null) ShowText(g.Name);
            if (U.BirthMonth == now.Month && U.BirthDay == now.Day) { if (!ShowText("HappyBirthday", 1)) P(199, "\r\nHappy birthday!\r\n"); }
            ShowNews(prevLogon);
            ShowText("Bullet");
            RunAutoMenu("AtLogin");
            if (!U.ReAsked && FindMenu("ReAsk") != null) { ShowText("ReAsk"); RunAutoMenu("ReAsk"); U.ReAsked = true; Sys.Users.Save(U); }
            if (U.Has(UA.NewMsgs)) PersonalMailCheck(true);
            if (U.Has(UA.NewFiles) && prevLogon > DateTime.MinValue && YesNo(PS(1418, "\r\nScan for new files since your last call? [y/N] "), false))
                NewFilesAll(prevLogon);
        }

        int? EventsLimit()
        {
            try
            {
                var evs = AdeptFiles.LoadEvents(Path.Combine(Cfg.EventsDir, $"Events.Text.{Node.Number}"));
                if (evs.Count == 0) evs = AdeptFiles.LoadEvents(Path.Combine(Cfg.EventsDir, "Events.Text"));
                var now = DateTime.Now; int nowMin = now.Hour * 60 + now.Minute;
                int? best = null;
                foreach (var e in evs.Where(e => (e.Flags & BbsEvent.F_Forced) != 0 && (e.Flags & BbsEvent.F_BbsOk) == 0 && e.AppliesToday(now)))
                {
                    int until = (e.StartMin - nowMin + 1440) % 1440;
                    if (until > 0 && (best == null || until < best)) best = until;
                }
                return best;
            }
            catch { return null; }
        }

        void ShowNews(DateTime since)
        {
            if (U.Has(UA.SeeNews))
                foreach (var dir in new[] { Path.Combine(Cfg.SystemDir, "SysNews"), U.Has(UA.MiscNewsOk) ? Path.Combine(Cfg.SystemDir, "MiscNews") : null })
                {
                    if (dir == null || !Directory.Exists(dir)) continue;
                    foreach (var f in Directory.GetFiles(dir).Where(f => f.EndsWith(".news.asc", StringComparison.OrdinalIgnoreCase)).OrderBy(File.GetLastWriteTime))
                    {
                        if (File.GetLastWriteTime(f) <= since) continue;
                        P(8, "");
                        ShowText(f.Substring(0, f.Length - 4), 7, dir);
                    }
                }
            if (Directory.Exists(Cfg.TextDir))
                foreach (var f in Directory.GetFiles(Cfg.TextDir).Where(f => f.EndsWith(".news.asc", StringComparison.OrdinalIgnoreCase)))
                    ShowText(Path.GetFileName(f).Substring(0, Path.GetFileName(f).Length - 4));
        }

        void SaveUserOnLogoff()
        {
            int mins = MinutesOn;
            U.TimeToday += (uint)(mins * 60);
            U.TotalMinsEver += mins;
            U.LastMsgArea = MsgArea?.Number ?? 0;
            U.LastFileArea = FileArea?.Number ?? 0;
            Sys.Users.Save(U);
            SaveTags();
        }

        // ------------------------------------------------------------------ access checks
        public bool FlagsOk(uint need1, uint need2) => (U.Flags1 & need1) == need1 && (U.Flags2 & need2) == need2;
        public bool AgeOk(int min, int max) => (min == 0 || U.Age >= min || U.BirthYear == 0) && (max == 0 || U.Age <= max);
        public bool IsSysop => U != null && U.Sec1 >= 100 && U.Sec2 >= 100;
        public bool CanRead(MessageArea a) => a != null && U.Sec1 >= a.RSec1 && U.Sec2 >= a.RSec2 && FlagsOk(a.RFlags1, a.RFlags2) && AgeOk(a.MinAge, a.MaxAge)
            && (!a.Is(MsgAreaFlags.Ansi) || Color);
        public bool CanWrite(MessageArea a) => CanRead(a) && U.Sec1 >= a.WSec1 && U.Sec2 >= a.WSec2 && FlagsOk(a.WFlags1, a.WFlags2);
        public bool AreaSysop(MessageArea a) => a != null && U.Sec1 >= a.SSec1 && U.Sec2 >= a.SSec2 && FlagsOk(a.SFlags1, a.SFlags2) && (a.SSec1 > 0 || a.SSec2 > 0 || IsSysop);
        public bool CanRead(FileArea a) => a != null && U.Sec1 >= a.RSec1 && U.Sec2 >= a.RSec2 && FlagsOk(a.RFlags1, a.RFlags2) && AgeOk(a.MinAge, a.MaxAge);
        public bool CanUpload(FileArea a) => CanRead(a) && !a.Is(FileAreaFlags.NoUp) && U.Sec1 >= a.WSec1 && U.Sec2 >= a.WSec2 && FlagsOk(a.WFlags1, a.WFlags2);
        public bool AreaSysop(FileArea a) => a != null && U.Sec1 >= a.SSec1 && U.Sec2 >= a.SSec2 && FlagsOk(a.SFlags1, a.SFlags2) && (a.SSec1 > 0 || IsSysop);

        public bool CheckAreaPassword(AreaSecurity a)
        {
            if (string.IsNullOrEmpty(a.Password)) return true;
            var pw = Ask(PS(1419, "\r\nArea password: "), 20, InputFlags.Password);
            return Str.Eq(pw, a.Password);
        }

        // ------------------------------------------------------------------ tags (offline/tagged area set)
        string TagFile => Path.Combine(Cfg.PersonalMailDir, $"U{U.UserId}.Tags");
        void LoadTags()
        {
            TaggedAreas.Clear();
            try { if (File.Exists(TagFile)) foreach (var l in File.ReadAllLines(TagFile)) if (int.TryParse(l.Trim(), out int n)) TaggedAreas.Add(n); } catch { }
            if (TaggedAreas.Count == 0) foreach (var a in Cfg.MsgAreas) TaggedAreas.Add(a.Number);
        }
        void SaveTags() { try { Directory.CreateDirectory(Cfg.PersonalMailDir); File.WriteAllLines(TagFile, TaggedAreas.Select(x => x.ToString())); } catch { } }

        static string ProtocolName(char p)
        {
            switch (char.ToUpperInvariant(p)) { case 'X': return "XModem-CRC"; case '1': return "XModem-1K"; case 'Y': return "YModem batch"; case 'G': return "YModem-G"; case 'Z': return "ZModem (external)"; default: return "None"; }
        }
    }
}
