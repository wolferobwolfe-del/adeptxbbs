// AdeptXBBS for Windows - (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software.
// .Menu engine: goto/gosub/return stack, forced-return and auto-execute menus, AdeptXBBS menu command numbers.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AdeptX.Config;
using AdeptX.Data;
using AdeptX.Text;
using AdeptX.Util;

namespace AdeptX.Bbs
{
    public enum MenuAct { None, Goto, Gosub, Return, ClearStack, Logoff, Relogin }

    public partial class Session
    {
        readonly List<string> menuStack = new List<string>();
        readonly Dictionary<string, (DateTime stamp, Menu menu)> menuCache = new Dictionary<string, (DateTime, Menu)>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> quotedMenus = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string pendingMenu;

        public string FindMenu(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            name = name.Trim();
            foreach (var cand in new[] { name, name + ".Menu", name + ".Mnu" })
            {
                var f = FindFileCI(Cfg.MenusDir, cand);
                if (f != null && !f.EndsWith(".Cmd", StringComparison.OrdinalIgnoreCase)) return f;
            }
            return null;
        }
        Menu LoadMenu(string name)
        {
            var f = FindMenu(name);
            if (f == null) return null;
            var stamp = File.GetLastWriteTimeUtc(f);
            if (menuCache.TryGetValue(f, out var c) && c.stamp == stamp) return c.menu;
            try { var m = Menu.Load(f); menuCache[f] = (stamp, m); return m; }
            catch (Exception ex) { Log.Error("Menu", $"{Path.GetFileName(f)}: {ex.Message}"); return null; }
        }

        string MainMenuName()
        {
            var g = Cfg.Group(U.Group);
            if (g != null)
            {
                if (!U.Has(UA.Verified) && g.MainMenuUnverified.Length > 0 && FindMenu(g.MainMenuUnverified) != null) return g.MainMenuUnverified;
                if (g.MainMenu.Length > 0 && FindMenu(g.MainMenu) != null) return g.MainMenu;
            }
            if (FindMenu($"Main{Node.Number}") != null) return $"Main{Node.Number}";
            return "Main";
        }

        void MainLoop()
        {
            menuStack.Clear();
            menuStack.Add(MainMenuName());
            while (!Hangup)
            {
                if (Sys.ShutdownRequested && !IsSysop) { WL("\r\nThe system is going down for maintenance. Please call back later."); return; }
                var cur = menuStack[menuStack.Count - 1];
                var act = RunMenu(cur);
                switch (act)
                {
                    case MenuAct.Logoff: return;
                    case MenuAct.Relogin: return;
                    case MenuAct.Goto: menuStack[menuStack.Count - 1] = pendingMenu; break;
                    case MenuAct.Gosub:
                        if (menuStack.Count >= 10) menuStack[menuStack.Count - 1] = pendingMenu; else menuStack.Add(pendingMenu);
                        break;
                    case MenuAct.Return: if (menuStack.Count > 1) menuStack.RemoveAt(menuStack.Count - 1); break;
                    case MenuAct.ClearStack: menuStack.RemoveRange(1, menuStack.Count - 1); if (pendingMenu != null) menuStack[0] = pendingMenu; break;
                }
            }
        }

        public bool ItemOk(MenuItem it)
        {
            if (U == null) return true;
            if (it.MinSec1 > 0 && U.Sec1 < it.MinSec1) return false;
            if (it.MinSec2 > 0 && U.Sec2 < it.MinSec2) return false;
            if (it.MaxSec1 > 0 && U.Sec1 > it.MaxSec1) return false;
            if (it.MaxSec2 > 0 && U.Sec2 > it.MaxSec2) return false;
            if (!FlagsOk(it.Flags1, it.Flags2)) return false;
            if (!AgeOk(it.MinAge, it.MaxAge)) return false;
            if (it.Group >= 0 && it.Group != 0 && U.Group != it.Group) return false;
            if (it.MinCalls > 0 && U.NumCalls < it.MinCalls || it.MaxCalls > 0 && U.NumCalls > it.MaxCalls) return false;
            if (it.MinPosts > 0 && U.NumPosts < it.MinPosts || it.MaxPosts > 0 && U.NumPosts > it.MaxPosts) return false;
            if (it.MinUploads > 0 && U.UlNum < it.MinUploads || it.MaxUploads > 0 && U.UlNum > it.MaxUploads) return false;
            if (it.MinDownloads > 0 && U.DlNum < it.MinDownloads || it.MaxDownloads > 0 && U.DlNum > it.MaxDownloads) return false;
            if (it.MinOnline > 0 && MinutesOn < it.MinOnline || it.MaxOnline > 0 && MinutesOn > it.MaxOnline) return false;
            if (it.Gender.Length > 0 && it.Gender.IndexOf(U.Gender.ToString(), StringComparison.OrdinalIgnoreCase) < 0) return false;
            if (it.StartTime >= 0 && it.EndTime >= 0)
            {
                int m = DateTime.Now.Hour * 60 + DateTime.Now.Minute;
                bool inside = it.EndTime >= it.StartTime ? m >= it.StartTime && m <= it.EndTime : m >= it.StartTime || m <= it.EndTime;
                if (!inside) return false;
            }
            return true;
        }

        string Expand(string s) => LanguageText.Metas(Str.ConvertLiterals(s ?? ""), this);

        static readonly string[] ColorCodes = { "\x1b[0;1;37m", "\x1b[0;30m", "\x1b[0;34m", "\x1b[0;32m", "\x1b[0;1;34m", "\x1b[0;31m", "\x1b[0;35m", "\x1b[0;33m", "\x1b[0;37m", "\x1b[0;1;30m", "\x1b[0;1;34m", "\x1b[0;1;32m", "\x1b[0;36m", "\x1b[0;1;31m", "\x1b[0;1;35m", "\x1b[0;1;33m" };
        string ColorOf(int n) => Color && n >= 0 && n < 16 ? ColorCodes[n] : "";

        void DisplayMenu(Menu m, bool force)
        {
            if ((m.Flags & (Menu.F_QuoteEvery | Menu.F_QuoteOnce)) != 0 && Cfg.Quotes.Count > 0 && rnd.Next(100) < Cfg.QuoteOdds
                && ((m.Flags & Menu.F_QuoteEvery) != 0 || quotedMenus.Add(m.Name)))
                WL("\r\n" + Cfg.Quotes[rnd.Next(Cfg.Quotes.Count)] + "\r\n");
            if (Expert && !force) return;
            bool shown = false;
            if (!string.IsNullOrEmpty(m.DisplayFile))
            {
                var df = m.DisplayFile;
                if (FindText(df) != null) { if (!U.Has(UA.NoClear) && ConnType != "Raw") T.Cls(); ShowText(df, 7); shown = true; }
            }
            if (!shown || (m.Flags & Menu.F_BothFileAndItems) != 0)
            {
                WL();
                foreach (var it in m.Items.Where(i => !string.IsNullOrEmpty(i.Display) && ItemOk(i)))
                    W(ColorOf(it.Color) + Expand(it.Display).TrimEnd() + (it.Display.Contains("\\r\\n") ? "" : "\r\n"));
                W(C("\x1b[0m"));
            }
        }

        /// <summary>Run a menu until it transfers control. mode: 0 normal, 6 forced-return, 7 auto-execute.</summary>
        public MenuAct RunMenu(string name, int mode = 0)
        {
            var m = LoadMenu(name);
            if (m == null)
            {
                L($"Menu {name} not found");
                WL($"\r\nMenu \"{name}\" is not available.");
                if (Str.Eq(name, "Main") || Str.Eq(name, MainMenuName())) { BuiltInMainMenu(); return MenuAct.Logoff; }
                return MenuAct.Return;
            }
            Node.Activity = string.IsNullOrEmpty(m.Location) ? m.Name : m.Location;
            if (mode == 7) return RunAuto(m);
            bool show = true;
            while (true)
            {
                CheckInbox();
                T.ResetMore();
                if (show) DisplayMenu(m, false);
                show = !Expert;
                T.ResetMore();
                W(ColorOf(m.PromptColor) + (string.IsNullOrEmpty(m.Prompt) ? $"\r\n{m.Location} ({MinutesLeft} min): " : Expand(m.Prompt)) + C("\x1b[0m"));
                string key;
                bool multi = m.Items.Any(i => i.Key.Length > 1);
                if (U.Has(UA.Cold) || multi)
                {
                    key = T.GetLine(20, InputFlags.Upper).Trim();
                    if (key.Length == 0 && (m.Flags & Menu.F_FirstOnEnter) != 0) key = m.Items.FirstOrDefault(i => ItemOk(i))?.Key ?? "";
                    if (key.Length == 0) { show = false; continue; }
                }
                else
                {
                    int k;
                    while (true)
                    {
                        k = T.GetKey();
                        if (k == '\r' && (m.Flags & Menu.F_FirstOnEnter) != 0) break;
                        if (k >= 32 && k < 0x10000) break;
                        if (k == '\r') break;
                    }
                    if (k == '\r')
                    {
                        if ((m.Flags & Menu.F_FirstOnEnter) == 0) { WL(); show = false; continue; }
                        var first = m.Items.FirstOrDefault(i => ItemOk(i));
                        key = first?.Key ?? "";
                        WL();
                    }
                    else { key = ((char)k).ToString().ToUpperInvariant(); WL(key); }
                }
                LastInput = key;
                var items = m.Items.Where(i => Str.Eq(i.Key, key)).ToList();
                if (items.Count == 0)
                {
                    if (key == "?") { DisplayMenu(m, true); show = false; continue; }
                    show = false; continue;
                }
                var allowed = items.Where(ItemOk).ToList();
                if (allowed.Count == 0) { if (!ShowText("TooLow")) P(1421, "\r\nYou don't have access to that command.\r\n"); show = false; continue; }
                foreach (var it in allowed)
                {
                    if (!string.IsNullOrEmpty(it.Location)) Node.Activity = it.Location;
                    var act = Exec(it);
                    if (act != MenuAct.None) return mode == 6 && act == MenuAct.None ? MenuAct.Return : act;
                }
                Node.Activity = string.IsNullOrEmpty(m.Location) ? m.Name : m.Location;
                if (mode == 6) return MenuAct.Return;
            }
        }

        MenuAct RunAuto(Menu m)
        {
            foreach (var it in m.Items.Where(ItemOk).ToList())
            {
                var act = Exec(it);
                if (act == MenuAct.Logoff || act == MenuAct.Relogin) return act;
                if (act == MenuAct.Return) break;
            }
            return MenuAct.None;
        }
        public void RunAutoMenu(string name)
        {
            var m = LoadMenu(name);
            if (m == null || U == null && !Str.Eq(name, "DumbUser") && !Str.Eq(name, "BadPass")) return;
            if (U == null) return;
            RunAuto(m);
        }

        void BuiltInMainMenu()
        {
            // Safety net when no Main.Menu exists: a minimal working menu so the sysop can still get in.
            while (true)
            {
                W($"\r\n{C("\x1b[1;36m")}[R]ead  [P]ost  [A]rea  [F]iles  [W]ho  [S]etup  [G]oodbye{C("\x1b[0m")} ({MinutesLeft} min): ");
                int k = char.ToUpperInvariant((char)T.GetKey()); WL(((char)k).ToString());
                switch (k)
                {
                    case 'R': ReadMessages(true); break;
                    case 'P': WriteMessage(null); break;
                    case 'A': SelectMsgArea(); break;
                    case 'F': ListFiles(FileArea, null, DateTime.MinValue, 0); break;
                    case 'W': WhoIsOnline(); break;
                    case 'S': EditUser(); break;
                    case 'G': Logoff(true); return;
                }
            }
        }

        /// <summary>Execute one menu item. Returns a control action for the menu loop.</summary>
        public MenuAct Exec(MenuItem it)
        {
            var data = Expand(it.Data ?? "");
            int n = it.Command;
            switch (n)
            {
                // --- navigation
                case 0: if (FindMenu(data) == null) { WL($"Menu {data} not found."); return MenuAct.None; } pendingMenu = data; return MenuAct.Goto;
                case 1: if (FindMenu(data) == null) { WL($"Menu {data} not found."); return MenuAct.None; } pendingMenu = data; return MenuAct.Gosub;
                case 2: return MenuAct.Return;
                case 3: pendingMenu = string.IsNullOrWhiteSpace(data) ? null : data; return MenuAct.ClearStack;
                case 4:
                case 5:
                    {
                        var p = data.Split(';');
                        var pw = Ask(PS(1422, "\r\nMenu password: "), 20, InputFlags.Password);
                        if (p.Length < 2 || !Str.Eq(pw, p[1])) { WL("Incorrect."); return MenuAct.None; }
                        pendingMenu = p[0]; return n == 4 ? MenuAct.Goto : MenuAct.Gosub;
                    }
                case 6: { var a = RunMenu(data, 6); return a == MenuAct.Logoff ? a : MenuAct.None; }
                case 7: { var a = RunMenu(data, 7); return a == MenuAct.Logoff ? a : MenuAct.None; }
                case 10: case 11: return RunRexx(data);
                // --- messages
                case 15: if (SwitchMsgArea(data)) ReadMessages(false); return MenuAct.None;
                case 16: if (SwitchMsgArea(data)) QuickScan(MsgArea, false); return MenuAct.None;
                case 17: if (SwitchMsgArea(data)) QuickScan(MsgArea, true); return MenuAct.None;
                case 20: if (SwitchMsgArea(data)) ReadMessages(true); return MenuAct.None;
                case 25: GlobalNew(false, false); return MenuAct.None;
                case 26: GlobalNew(true, false); return MenuAct.None;
                case 28: if (SwitchMsgArea(data)) SearchMessages(); return MenuAct.None;
                case 119: GlobalNew(false, true); return MenuAct.None;
                case 120: GlobalNew(true, true); return MenuAct.None;
                case 121: foreach (var a in Cfg.MsgAreas.Where(x => TaggedAreas.Contains(x.Number) && CanRead(x))) { MsgArea = a; if (!QuickScan(a, false)) break; } return MenuAct.None;
                case 122: foreach (var a in Cfg.MsgAreas.Where(x => TaggedAreas.Contains(x.Number) && CanRead(x))) { MsgArea = a; if (!QuickScan(a, true)) break; } return MenuAct.None;
                case 200: case 201: WriteFromMenu(data, n == 201); return MenuAct.None;
                case 900: PersonalMailCheck(false); return MenuAct.None;
                case 704: EditLastRead(); return MenuAct.None;
                case 50: case 702: TagAreas(); return MenuAct.None;
                case 700: foreach (var a in Cfg.MsgAreas.Where(CanRead)) TaggedAreas.Add(a.Number); WL("\r\nAll areas tagged."); return MenuAct.None;
                case 701: TaggedAreas.Clear(); WL("\r\nAll areas untagged."); return MenuAct.None;
                case 60: SelectMsgArea(); return MenuAct.None;
                case 62: SwitchMsgArea(data, true); return MenuAct.None;
                case 64: StepMsgArea(Str.ToInt(data, 1)); return MenuAct.None;
                case 31: case 32: case 33: case 34: case 35: case 36: case 640: case 703: case 155: case 165:
                    P(1423, "\r\nOffline mail packets (QWK/Bluewave) are not available in this version yet.\r\n"); return MenuAct.None;
                // --- files
                case 61: SelectFileArea(); return MenuAct.None;
                case 63: SwitchFileArea(data, true); return MenuAct.None;
                case 65: StepFileArea(Str.ToInt(data, 1)); return MenuAct.None;
                case 70: case 77: case 78: ListFiles(FileArea, null, DateTime.MinValue, n); return MenuAct.None;
                case 71: { var s = Ask(PS(1424, "\r\nSearch for: "), 40); if (s.Length > 0) ListFiles(FileArea, s, DateTime.MinValue, 70); return MenuAct.None; }
                case 72: { var s = Ask(PS(1424, "\r\nSearch for: "), 40); var d = AskDate(); ListFiles(FileArea, s, d, 70); return MenuAct.None; }
                case 73: ListFiles(FileArea, null, AskDate(), 77); return MenuAct.None;
                case 74: NewFilesAll(AskDate()); return MenuAct.None;
                case 75: foreach (var a in Cfg.FileAreas.Where(CanRead)) if (!ListFiles(a, null, DateTime.MinValue, 78)) break; return MenuAct.None;
                case 76: { var s = string.IsNullOrEmpty(data) ? Ask(PS(1424, "\r\nSearch for: "), 40) : data; if (s.Length > 0) foreach (var a in Cfg.FileAreas.Where(x => CanRead(x) && !x.Is(FileAreaFlags.NoSearch))) if (!ListFiles(a, s, DateTime.MinValue, 70)) break; return MenuAct.None; }
                case 84: ViewArchive(); return MenuAct.None;
                case 85: Download(null); return MenuAct.None;
                case 86: Download(data); return MenuAct.None;
                case 90: case 91: Upload(n == 91 ? data : null); return MenuAct.None;
                case 656: EditBatch(); return MenuAct.None;
                // --- user / info
                case 41: UserStats(); return MenuAct.None;
                case 42: case 55: WhoIsOnline(); return MenuAct.None;
                case 43: UserList(); return MenuAct.None;
                case 45: EditUser(); return MenuAct.None;
                case 46: case 47: P(1425, "\r\nAll areas you have access to are available.\r\n"); return MenuAct.None;
                case 48: PageSysop(); return MenuAct.None;
                case 49: Help(data); return MenuAct.None;
                case 51:
                    {
                        var p = data.Split(';'); int fl = p.Length > 1 ? Str.ToInt(p[1], 7) : 7;
                        var name = p[0];
                        if (!ShowText(name, fl) && FindText(name) == null)
                        {
                            var abs = PathFix.Resolve(Cfg.Root, name);
                            if (File.Exists(abs)) ShowText(abs, fl); else WL($"\r\n{name} not found.");
                        }
                        return MenuAct.None;
                    }
                case 52: ChatChannels(); return MenuAct.None;
                case 53: ChatChannelUsers(); return MenuAct.None;
                case 400: Chat(string.IsNullOrWhiteSpace(data) ? "Main" : data); return MenuAct.None;
                case 300: LastInput = Ask("\r\n" + data + " ", 78); return MenuAct.None;
                case 303: LastInput = data; return MenuAct.None;
                case 167: BankTime(true); return MenuAct.None;
                case 168: BankTime(false); return MenuAct.None;
                // --- doors
                case 800: case 802: case 803: return RunDoor(data, stdio: true);
                case 801: case 810: case 811: case 815: return RunDoor(data, stdio: false);
                // --- system
                case 950:
                    if (IsSysop && YesNo("\r\nShut the BBS down after all callers log off? [y/N] ", false)) { Sys.ShutdownRequested = true; L("Shutdown requested by " + U.Name); }
                    return MenuAct.None;
                case 999: { var area = Cfg.MsgArea(Str.ToInt(data)); if (area != null && YesNo(PS(1426, "\r\nLeave a message for the sysop? [y/N] "), false)) { var sv = MsgArea; MsgArea = area; WriteMessage(null, Cfg.SysopName, "Logoff comment", true); MsgArea = sv; } Logoff(true); return MenuAct.Logoff; }
                case 1000: Logoff(true); return MenuAct.Logoff;
                case 1001: Logoff(false); return MenuAct.Logoff;
                case 1002: WL("\r\nLogging you off. Please log in again."); SaveUserOnLogoff(); LoggedOn = false; return MenuAct.Relogin;
            }
            // user record editing commands
            if (UserCommand(n, data)) return MenuAct.None;
            L($"Menu command {n} is not implemented");
            WL($"\r\n(Menu function {n} is not available on this system.)");
            return MenuAct.None;
        }

        DateTime AskDate()
        {
            var last = UnixTime.FromUnix(U.LastListedNewFiles != 0 ? U.LastListedNewFiles : U.LastLogon);
            if (last == DateTime.MinValue) last = DateTime.Now.AddDays(-30);
            var s = Ask(PS(1427, $"\r\nShow files newer than (MM/DD/YYYY) [{last:MM/dd/yyyy}]: "), 10);
            if (s.Length == 0) return last;
            return DateTime.TryParse(s, System.Globalization.CultureInfo.GetCultureInfo("en-US"), System.Globalization.DateTimeStyles.None, out var d) ? d : last;
        }

        void Logoff(bool showGoodbye)
        {
            if (showGoodbye)
            {
                if (Cfg.Quotes.Count > 0 && rnd.Next(100) < Cfg.QuoteOdds) WL("\r\n" + Cfg.Quotes[rnd.Next(Cfg.Quotes.Count)]);
                if (!ShowText("GoodBye", 1)) P(202, "\r\n{FFThanks for calling {S6}, {VL}!{QE\r\n");
            }
            Hangup = true;
            L($"{U.Name} logged off");
        }

        void CheckInbox()
        {
            while (Node.Inbox.TryDequeue(out var msg))
            {
                W("\r\n" + C("\x1b[0;1;35m") + msg + C("\x1b[0m") + "\r\n");
            }
        }
    }
}
