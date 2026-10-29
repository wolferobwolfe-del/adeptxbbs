// AdeptXBBS for Windows - (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software.
// User settings, stats, who's online, chat, paging, doors (DOOR.SYS / DORINFO1.DEF), REXX, help.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using AdeptX.Config;
using AdeptX.Data;
using AdeptX.Util;

namespace AdeptX.Bbs
{
    public partial class Session
    {
        // ------------------------------------------------------------------ user record commands (100-193, 601-632)
        static readonly Dictionary<int, UA> ToggleMap = new Dictionary<int, UA>
        {
            [601] = UA.Color, [602] = UA.HighAscii, [603] = UA.NoMore, [604] = UA.NoClear, [605] = UA.Cold, [606] = UA.NoShowAddress,
            [607] = UA.NoShowPhone, [608] = UA.NoShowReal, [609] = UA.NoKill, [610] = UA.Deleted, [611] = UA.Expert, [612] = UA.Twit,
            [613] = UA.NewFiles, [614] = UA.NewMsgs, [615] = UA.DlNewMsgs, [616] = UA.DlNewFileList, [617] = UA.SeeNews, [618] = UA.AskDl,
            [619] = UA.Novice, [620] = UA.PointOnly, [622] = UA.LockedOut, [623] = UA.Available, [624] = UA.ListProtected, [625] = UA.MiscNewsOk,
            [626] = UA.LimitFList, [628] = UA.Verified, [629] = UA.AnsiTe2, [630] = UA.Rip, [631] = UA.Avatar,
            [131] = UA.Color, [132] = UA.HighAscii, [133] = UA.Cold, [135] = UA.NoMore, [142] = UA.Expert, [144] = UA.Ansi,
            [147] = UA.NewMsgs, [148] = UA.NewFiles, [149] = UA.LimitFList, [150] = UA.MiscNewsOk, [151] = UA.AskDl, [152] = UA.Available,
            [157] = UA.NoClear, [161] = UA.Avatar, [162] = UA.AnsiTe2
        };
        static readonly HashSet<int> SysopOnlyToggles = new HashSet<int> { 610, 612, 620, 622, 628 };

        bool UserCommand(int n, string data)
        {
            if (ToggleMap.TryGetValue(n, out var flag))
            {
                if (SysopOnlyToggles.Contains(n) && !IsSysop) return true;
                bool on = !U.Has(flag);
                U.Set(flag, on);
                if (flag == UA.Color && on) U.Set(UA.Ansi, true);
                SyncTerminal();
                WL($"\r\n{flag} is now {(on ? "ON" : "OFF")}.");
                Sys.Users.Save(U); return true;
            }
            uint v = Str.ToUInt(data);
            switch (n)
            {
                case 100: U.Attr |= (UA)v; break;
                case 101: U.Attr &= (UA)v; break;
                case 102: U.Attr2 |= (UA2)v; break;
                case 103: U.Attr2 &= (UA2)v; break;
                case 104: if (!IsSysop) return true; U.Flags1 |= v; break;
                case 105: if (!IsSysop) return true; U.Flags1 &= v; break;
                case 106: if (!IsSysop) return true; U.Flags2 |= v; break;
                case 107: if (!IsSysop) return true; U.Flags2 &= v; break;
                case 190: case 191: case 192: case 193:
                    {
                        int bit = Str.ToInt(data) - 1; if (bit < 0 || bit > 31) return true;
                        uint m = 1u << bit;
                        if (n == 190) U.Attr ^= (UA)m; else if (n == 191) U.Attr2 ^= (UA2)m;
                        else if (!IsSysop) return true; else if (n == 192) U.Flags1 ^= m; else U.Flags2 ^= m;
                        break;
                    }
                case 110: if (data.Length > 0) U.Protocol = char.ToUpperInvariant(data[0]); break;
                case 111: U.ComputerType = Str.ToInt(data); break;
                case 130: U.Address = Ask("\r\nAddress: ", 59, InputFlags.None, U.Address); U.City = Ask("City: ", 19, InputFlags.None, U.City); U.State = Ask("State: ", 4, InputFlags.Upper, U.State); U.Zip = Ask("ZIP: ", 9, InputFlags.Upper, U.Zip); break;
                case 134: U.ScreenLength = Math.Max(10, Math.Min(99, Str.ToInt(Ask($"\r\nScreen length [{U.ScreenLength}]: ", 2, InputFlags.Numeric), U.ScreenLength))); break;
                case 138: U.ScreenWidth = Math.Max(40, Math.Min(255, Str.ToInt(Ask($"\r\nScreen width [{U.ScreenWidth}]: ", 3, InputFlags.Numeric), U.ScreenWidth))); break;
                case 136:
                    {
                        var h = Ask("\r\nNew handle: ", 35, InputFlags.None, U.Handle).Trim();
                        var other = Sys.Users.Find(h);
                        if (h.Length > 0 && other != null && other.RecordNo != U.RecordNo) WL("That handle is taken.");
                        else U.Handle = h;
                        break;
                    }
                case 137: ChangePassword(); break;
                case 139: U.HomePhone = Ask("\r\nVoice phone: ", 20, InputFlags.Phone, U.HomePhone); U.DataPhone = Ask("Data phone: ", 20, InputFlags.Phone, U.DataPhone); break;
                case 140: U.Interests = Ask("\r\nYour interests: ", 77, InputFlags.None, U.Interests); break;
                case 141: U.Set(UA.NoShowAddress, !YesNo("\r\nShow your address to other users? [y/N] ", !U.Has(UA.NoShowAddress))); U.Set(UA.NoShowPhone, !YesNo("Show your phone number? [y/N] ", !U.Has(UA.NoShowPhone))); break;
                case 145: case 146: case 655: case 166: { var p = ChooseProtocol(false); if (p != '\0') U.Protocol = p; break; }
                case 154: U.Set(UA2.Fse, !U.Has(UA2.Fse)); WL($"\r\nFull screen editor {(U.Has(UA2.Fse) ? "ON" : "OFF")} (AdeptX uses its line editor for all callers in this version)."); break;
                case 156: AskBirthday(U); break;
                case 158:
                    for (int i = 0; i < Cfg.Computers.Count; i++) WL($" {i + 1,2}) {Cfg.Computers[i]}");
                    U.ComputerType = Math.Max(0, Math.Min(Cfg.Computers.Count, Str.ToInt(Ask("Computer: ", 2, InputFlags.Numeric), U.ComputerType)));
                    break;
                case 159: { var g = Sys.Lang.Keys(505, "MF"); var s = Ask($"\r\nGender ({string.Join("/", g.ToCharArray())}): ", 1, InputFlags.Upper); if (s.Length > 0) U.Gender = s[0]; break; }
                case 163: U.Set(UA2.EightDotThree, !U.Has(UA2.EightDotThree)); break;
                case 164: U.Set(UA2.AvtAns, !U.Has(UA2.AvtAns)); break;
                case 632: U.Set(UA2.MonitorMail, !U.Has(UA2.MonitorMail)); break;
                default: return false;
            }
            SyncTerminal();
            Sys.Users.Save(U);
            return true;
        }

        void SyncTerminal()
        {
            T.Ansi = U.Has(UA.Ansi) || U.Has(UA.Color); T.Color = U.Has(UA.Color); T.HighAscii = U.Has(UA.HighAscii); T.Paused = !U.Has(UA.NoMore);
            if (U.ScreenLength >= 10) T.Height = U.ScreenLength;
        }

        void ChangePassword()
        {
            var old = Ask("\r\nCurrent password: ", 30, InputFlags.Password);
            if (!U.CheckPassword(old)) { WL("Incorrect."); return; }
            var p1 = Ask("New password: ", 30, InputFlags.Password);
            if (p1.Length < 4) { WL("Too short."); return; }
            if (Ask("Again: ", 30, InputFlags.Password) != p1) { WL("They don't match."); return; }
            U.SetPassword(p1); Sys.Users.Save(U); WL("Password changed.");
        }

        public void EditUser()
        {
            while (true)
            {
                T.ResetMore();
                WL($"\r\n{C("\x1b[1;36m")}User Setup for {U.Name}{C("\x1b[0m")}");
                WL($" [A] ANSI color ......... {Onoff(U.Has(UA.Color))}     [H] Handle ............ {U.Handle}");
                WL($" [8] High ASCII ......... {Onoff(U.Has(UA.HighAscii))}     [P] Password");
                WL($" [M] More prompts ....... {Onoff(!U.Has(UA.NoMore))}     [L] Screen length ..... {U.ScreenLength}");
                WL($" [K] Hot keys ........... {Onoff(!U.Has(UA.Cold))}     [W] Screen width ...... {U.ScreenWidth}");
                WL($" [X] Expert mode ........ {Onoff(U.Has(UA.Expert))}     [T] Protocol .......... {ProtocolName(U.Protocol)}");
                WL($" [N] New mail at logon .. {Onoff(U.Has(UA.NewMsgs))}     [F] New files at logon  {Onoff(U.Has(UA.NewFiles))}");
                WL($" [C] Available for chat . {Onoff(U.Has(UA.Available))}     [I] Interests");
                WL($" [S] Clear screens ...... {Onoff(!U.Has(UA.NoClear))}     [D] Address / phone");
                var s = Ask("\r\nChange which (Enter=done): ", 1, InputFlags.Upper);
                switch (s)
                {
                    case "A": UserCommand(601, ""); break; case "8": UserCommand(602, ""); break; case "M": UserCommand(603, ""); break;
                    case "K": UserCommand(605, ""); break; case "X": UserCommand(611, ""); break; case "N": UserCommand(614, ""); break;
                    case "F": UserCommand(613, ""); break; case "C": UserCommand(623, ""); break; case "S": UserCommand(604, ""); break;
                    case "H": UserCommand(136, ""); break; case "P": UserCommand(137, ""); break; case "L": UserCommand(134, ""); break;
                    case "W": UserCommand(138, ""); break; case "T": UserCommand(146, ""); break; case "I": UserCommand(140, ""); break;
                    case "D": UserCommand(130, ""); UserCommand(139, ""); break;
                    default: return;
                }
            }
        }

        void UserStats()
        {
            T.ResetMore();
            WL($"\r\n{C("\x1b[1;36m")}Statistics for {U.Name}{C("\x1b[0m")}");
            WL($"  Calls ............ {U.NumCalls} (today {U.CallsToday})");
            WL($"  First call ....... {UnixTime.FromUnix(U.InitialLogon):yyyy-MM-dd}");
            WL($"  Security ......... {U.Sec1}/{U.Sec2}  Group: {Cfg.Group(U.Group)?.Name ?? U.Group.ToString()}");
            WL($"  Time left ........ {MinutesLeft} minutes this call, {U.TimePerDay} per day, bank {U.BankTime}");
            WL($"  Messages posted .. {U.NumPosts}");
            WL($"  Uploads .......... {U.UlNum} files, {U.UlK}k");
            WL($"  Downloads ........ {U.DlNum} files, {U.DlK}k (today {U.DlKToday}k of {U.DlKPerDay}k)");
            WL($"  Total minutes .... {U.TotalMinsEver}");
        }

        public void WhoIsOnline()
        {
            T.ResetMore();
            WL($"\r\n{C("\x1b[1;36m")}Node  User                           Activity                 Since{C("\x1b[0m")}");
            foreach (var n in Sys.Nodes)
            {
                var name = n.InUse ? (n.UserName.Length > 0 ? (n.Session?.U != null && n.Session.U.Has(UA.ListProtected) && !IsSysop ? "(private)" : n.UserName) : "(logging in)") : "-";
                WL($" {n.Number,3}  {Str.PadR(name, 30)} {Str.PadR(n.InUse ? n.Activity : "Waiting for call", 24)} {(n.InUse ? n.Since.ToString("HH:mm") : "")}");
            }
        }

        void UserList()
        {
            var s = Ask("\r\nSearch for (Enter=all): ", 30).Trim();
            T.ResetMore();
            WL($"{C("\x1b[1;36m")}Name                           Location                  Last call{C("\x1b[0m")}");
            foreach (var u in Sys.Users.All().Where(x => !x.Deleted && !x.Has(UA.ListProtected)).OrderBy(x => x.Name))
            {
                if (s.Length > 0 && u.Name.IndexOf(s, StringComparison.OrdinalIgnoreCase) < 0 && u.Handle.IndexOf(s, StringComparison.OrdinalIgnoreCase) < 0) continue;
                WL($"{Str.PadR(u.Name, 30)} {Str.PadR(u.Has(UA.NoShowAddress) ? "" : (u.City + (u.State.Length > 0 ? ", " + u.State : "")), 25)} {UnixTime.FromUnix(u.LastLogon):yyyy-MM-dd}");
                if (T.Aborted) break;
            }
            T.ResetMore();
        }

        void PageSysop()
        {
            if (pagesThisCall >= Cfg.MaxPages && Cfg.MaxPages > 0) { if (!ShowText("TooManyPages")) WL("\r\nYou've paged the sysop enough for one call."); return; }
            var reason = Ask(PS(1442, "\r\nReason for chat: "), 60);
            if (reason.Length == 0) return;
            pagesThisCall++;
            ShowText("PageSysop");
            Sys.PageSysop(Node.Number, $"{U.Name}: {reason}");
            // If the sysop is on line, deliver the page to their node.
            foreach (var n in Sys.Nodes.Where(x => x.InUse && x.Session?.U != null && x.Session.IsSysop && x.Number != Node.Number))
                Sys.SendToNode(n.Number, $"*** PAGE from {U.Name} on node {Node.Number}: {reason}  (use the chat menu to join channel Node{Node.Number})");
            W("Paging the sysop");
            for (int i = 0; i < 6; i++) { W("."); T.SendRaw(new byte[] { 7 }); Thread.Sleep(700); }
            WL("\r\nThe sysop has been notified. You can leave a message if no one answers.");
        }

        void Help(string topic)
        {
            var f = Path.Combine(Cfg.HelpDir, "Adept.Help");
            if (!File.Exists(f)) { if (!ShowText("Help")) WL("\r\nNo help is available."); return; }
            if (string.IsNullOrWhiteSpace(topic)) topic = Ask("\r\nHelp on what topic? ", 30);
            if (topic.Length == 0) return;
            // Adept.Help: topics introduced by lines like "~Topic" or "[Topic]"
            var lines = File.ReadAllLines(f, Cp437.Enc);
            bool on = false; int shown = 0; T.ResetMore();
            foreach (var l in lines)
            {
                var t = l.Trim();
                bool header = t.StartsWith("~") || (t.StartsWith("[") && t.EndsWith("]"));
                if (header) { on = t.Trim('~', '[', ']').Trim().StartsWith(topic, StringComparison.OrdinalIgnoreCase); continue; }
                if (on) { WL(l); shown++; if (T.Aborted) break; }
            }
            T.ResetMore();
            if (shown == 0) WL($"No help found for \"{topic}\".");
        }

        void BankTime(bool deposit)
        {
            if (deposit)
            {
                int max = Math.Min(MinutesLeft - 1, (U.MaxBankTime > 0 ? U.MaxBankTime : 60) - U.BankTime);
                if (max <= 0) { WL("\r\nYou can't deposit any time right now."); return; }
                int n = Math.Min(max, Str.ToInt(Ask($"\r\nDeposit how many minutes (max {max}): ", 4, InputFlags.Numeric)));
                if (n <= 0) return;
                U.BankTime += n; TimeLimitMin -= n;
            }
            else
            {
                if (U.BankTime <= 0) { WL("\r\nYour time bank is empty."); return; }
                int n = Math.Min(U.BankTime, Str.ToInt(Ask($"\r\nWithdraw how many minutes (max {U.BankTime}): ", 4, InputFlags.Numeric)));
                if (n <= 0) return;
                U.BankTime -= n; TimeLimitMin += n;
            }
            Sys.Users.Save(U);
            WL($"Bank: {U.BankTime} min. Time left: {MinutesLeft} min.");
        }

        // ------------------------------------------------------------------ chat (internode, replaces CServer)
        void ChatChannels()
        {
            var ch = Sys.Channels().ToList();
            WL(ch.Count == 0 ? "\r\nNo chat channels are active." : "\r\nActive channels: " + string.Join(", ", ch));
        }
        void ChatChannelUsers()
        {
            foreach (var g in Sys.Nodes.Where(n => n.InUse && n.ChatChannel != null).GroupBy(n => n.ChatChannel))
                WL($"\r\n{g.Key}: {string.Join(", ", g.Select(n => $"{n.UserName} (node {n.Number})"))}");
        }
        public void Chat(string channel)
        {
            Node.ChatChannel = channel; Node.Activity = "Chatting in " + channel;
            WL($"\r\n{C("\x1b[1;36m")}Chat channel \"{channel}\". Type /Q to quit, /W who, /P <node> <msg> private.{C("\x1b[0m")}");
            Sys.Broadcast(channel, Node.Number, $"*** {U.Name} has joined {channel}");
            var sb = new StringBuilder();
            try
            {
                while (true)
                {
                    while (Node.Inbox.TryDequeue(out var msg))
                    {
                        if (sb.Length > 0) W("\r" + new string(' ', sb.Length + 2) + "\r");
                        WL(C("\x1b[1;33m") + msg + C("\x1b[0m"));
                        if (sb.Length > 0) W("> " + sb);
                    }
                    if (sb.Length == 0 && T.LinesSinceMore >= 0) { }
                    int k = T.GetKey(250);
                    if (k < 0) continue;
                    if (k == '\r')
                    {
                        var line = sb.ToString().Trim(); sb.Clear(); WL();
                        if (line.Length == 0) continue;
                        if (Str.Eq(line, "/Q")) break;
                        if (Str.Eq(line, "/W")) { ChatChannelUsers(); continue; }
                        if (line.StartsWith("/P ", StringComparison.OrdinalIgnoreCase))
                        {
                            var p = line.Split(new[] { ' ' }, 3);
                            if (p.Length == 3 && int.TryParse(p[1], out int nn)) Sys.SendToNode(nn, $"[{U.Name} privately] {p[2]}");
                            continue;
                        }
                        Sys.Broadcast(channel, Node.Number, $"<{U.Name}> {line}");
                        continue;
                    }
                    if (k == 8) { if (sb.Length > 0) { sb.Length--; T.SendRaw(new byte[] { 8, 32, 8 }); } continue; }
                    if (k < 32 || k > 0xFFFF || sb.Length > 200) continue;
                    if (sb.Length == 0) W("> ");
                    sb.Append((char)k); W(((char)k).ToString());
                }
            }
            finally
            {
                Sys.Broadcast(channel, Node.Number, $"*** {U.Name} has left {channel}");
                Node.ChatChannel = null;
            }
        }

        // ------------------------------------------------------------------ doors
        void WriteDropFiles(string dir)
        {
            Directory.CreateDirectory(dir);
            var first = U.Name.Split(' ')[0]; var last = U.Name.Contains(" ") ? U.Name.Substring(U.Name.IndexOf(' ') + 1) : "";
            var sock = T.Sock.Handle.ToInt64();
            var doorSys = new[]
            {
                "COM0:", "115200", "8", Node.Number.ToString(), "115200", "Y", "Y", "Y", "Y", U.Name, U.City, U.HomePhone, U.DataPhone, "",
                U.Sec1.ToString(), U.NumCalls.ToString(), UnixTime.FromUnix(U.LastLogon).ToString("MM/dd/yy"), (MinutesLeft * 60).ToString(),
                MinutesLeft.ToString(), Color ? "GR" : "NG", (U.ScreenLength > 0 ? U.ScreenLength : 24).ToString(), U.Has(UA.Expert) ? "Y" : "N",
                "", "", U.Expires != 0 ? UnixTime.FromUnix(U.Expires).ToString("MM/dd/yy") : "01/01/99", U.RecordNo.ToString(), U.Protocol.ToString(), U.UlNum.ToString(),
                U.DlNum.ToString(), U.DlKToday.ToString(), U.DlKPerDay.ToString(), U.BirthYear > 0 ? $"{U.BirthMonth:00}/{U.BirthDay:00}/{U.BirthYear % 100:00}" : "01/01/00",
                Cfg.MsgBaseDir, Cfg.MsgBaseDir, Cfg.SysopName, U.Handle.Length > 0 ? U.Handle : U.Name, "00:00", "Y", "N", "Y", "7", "0",
                "01/01/99", "00:00", "00:00", "32767", U.DlNum.ToString(), U.UlK.ToString(), U.DlK.ToString(), U.Interests, "0", U.NumPosts.ToString()
            };
            File.WriteAllLines(Path.Combine(dir, "DOOR.SYS"), doorSys, Cp437.Enc);
            var dorinfo = new[]
            {
                Cfg.BbsName, Cfg.SysopName.Split(' ')[0], Cfg.SysopName.Contains(" ") ? Cfg.SysopName.Substring(Cfg.SysopName.IndexOf(' ') + 1) : "",
                "COM0", "115200 BAUD,N,8,1", "0", first.ToUpperInvariant(), last.ToUpperInvariant(), U.City, Color ? "1" : "0", U.Sec1.ToString(), MinutesLeft.ToString(), "-1"
            };
            File.WriteAllLines(Path.Combine(dir, "DORINFO1.DEF"), dorinfo, Cp437.Enc);
            File.WriteAllLines(Path.Combine(dir, $"DORINFO{Node.Number}.DEF"), dorinfo, Cp437.Enc);
            // DOOR32.SYS (Mystic/EleBBS standard for Win32 socket doors)
            File.WriteAllLines(Path.Combine(dir, "DOOR32.SYS"), new[]
            {
                "2", sock.ToString(), "115200", $"{Version.Product} {Version.Short}", U.RecordNo.ToString(), U.Name, U.Handle.Length > 0 ? U.Handle : U.Name,
                U.Sec1.ToString(), MinutesLeft.ToString(), Color ? "1" : "0", Node.Number.ToString()
            }, Cp437.Enc);
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetHandleInformation(IntPtr hObject, uint dwMask, uint dwFlags);
        static bool IsWindows => Environment.OSVersion.Platform == PlatformID.Win32NT;

        MenuAct RunDoor(string cmdline, bool stdio)
        {
            if (string.IsNullOrWhiteSpace(cmdline)) return MenuAct.None;
            var dir = Path.Combine(Cfg.SystemDir, "Line" + Node.Number);
            WriteDropFiles(dir);
            Node.Activity = "In a door";
            L($"Door: {cmdline}");
            SaveUserOnLogoffPartial();
            int rc = RunExternal(cmdline, Cfg.Root, inheritSocket: !stdio, stdio: stdio, dropDir: dir);
            T.PurgeInput();
            if (!T.Connected) throw new CarrierLostException();
            return MenuAct.None;
        }
        void SaveUserOnLogoffPartial() { try { Sys.Users.Save(U); } catch { } }

        MenuAct RunRexx(string script)
        {
            var interp = Cfg.Ini.Get("Rexx", "Interpreter", "");
            if (string.IsNullOrWhiteSpace(interp))
            {
                WL("\r\nREXX scripts need a REXX interpreter (Regina or ooRexx). Set [Rexx] Interpreter= in AdeptX.ini.");
                return MenuAct.None;
            }
            var path = FindFileCI(Cfg.MenusDir, script) ?? PathFix.Resolve(Cfg.Root, script);
            int rc = RunExternal($"{interp} \"{path}\" {Node.Number}", Cfg.Root, inheritSocket: false, stdio: true, dropDir: Path.Combine(Cfg.SystemDir, "Line" + Node.Number));
            return rc == -1 || rc == 255 ? MenuAct.Logoff : MenuAct.None;
        }

        /// <summary>
        /// Run an external program. inheritSocket: the caller's socket handle is made inheritable and passed as {H0}
        /// (DOOR32.SYS style). stdio: the program's stdin/stdout are piped to the caller (OS/2 type 800/802 doors).
        /// </summary>
        int RunExternal(string cmdline, string workDir, bool inheritSocket, bool stdio = false, string dropDir = null)
        {
            cmdline = cmdline.Replace("{LN", Node.Number.ToString()).Replace("{H0", T.Sock.Handle.ToInt64().ToString());
            cmdline = Text.LanguageText.Metas(cmdline, this);
            var psi = new ProcessStartInfo
            {
                FileName = IsWindows ? "cmd.exe" : "/bin/sh",
                Arguments = IsWindows ? "/c " + cmdline : "-c \"" + cmdline.Replace("\"", "\\\"") + "\"",
                WorkingDirectory = Directory.Exists(workDir) ? workDir : Cfg.Root,
                UseShellExecute = false,
                CreateNoWindow = !Str.ToBool(Cfg.Ini.Get("Doors", "ShowWindow", "no")),
                RedirectStandardInput = stdio, RedirectStandardOutput = stdio, RedirectStandardError = false
            };
            psi.EnvironmentVariables["ADEPT"] = Cfg.Root;
            psi.EnvironmentVariables["ADEPTLINE"] = Node.Number.ToString();
            psi.EnvironmentVariables["ADEPTDROP"] = dropDir ?? "";
            psi.EnvironmentVariables["ADEPTSOCKET"] = T.Sock.Handle.ToInt64().ToString();
            if (inheritSocket && IsWindows) { try { SetHandleInformation(T.Sock.Handle, 1 /*HANDLE_FLAG_INHERIT*/, 1); } catch { } }
            Process p;
            try { p = Process.Start(psi); }
            catch (Exception ex) { WL($"\r\nCan't run {cmdline}: {ex.Message}"); return -2; }
            try
            {
                var limit = DateTime.Now.AddMinutes(Math.Max(1, MinutesLeft));
                if (stdio)
                {
                    var outStream = p.StandardOutput.BaseStream;
                    var pump = new Thread(() =>
                    {
                        var buf = new byte[4096]; int n;
                        try { while ((n = outStream.Read(buf, 0, buf.Length)) > 0) { var s = Cp437.GetString(buf, 0, n).Replace("\r\n", "\n").Replace("\n", "\r\n"); T.SendRaw(Cp437.GetBytes(s)); } }
                        catch { }
                    }) { IsBackground = true };
                    pump.Start();
                    while (!p.HasExited)
                    {
                        int b = T.GetByte(200);
                        if (b >= 0) { try { p.StandardInput.BaseStream.WriteByte((byte)(b == 13 ? 10 : b)); p.StandardInput.BaseStream.Flush(); if (b == 13) { } } catch { } }
                        if (!T.Connected || DateTime.Now > limit) { try { p.Kill(); } catch { } break; }
                    }
                    pump.Join(2000);
                }
                else
                {
                    while (!p.WaitForExit(1000))
                        if (DateTime.Now > limit.AddMinutes(1)) { try { p.Kill(); } catch { } WL("\r\nTime limit reached in door."); break; }
                }
                return p.HasExited ? p.ExitCode : -3;
            }
            finally
            {
                if (inheritSocket && IsWindows) { try { SetHandleInformation(T.Sock.Handle, 1, 0); } catch { } }
                p.Dispose();
            }
        }
    }
}
