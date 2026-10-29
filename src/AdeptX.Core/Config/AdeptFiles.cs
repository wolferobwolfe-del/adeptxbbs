// AdeptXBBS for Windows - (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software.
// Readers/writers for AdeptXBBS's plain-text control files (\Adept\System\*, Events, Area.Control).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AdeptX.Ftn;
using AdeptX.Util;

namespace AdeptX.Config
{
    /// <summary>A KEYWORD/value block (AREABEGIN..AREAEND etc). Keeps unknown keywords so files round-trip.</summary>
    public class KeywordBlock
    {
        public readonly List<KeyValuePair<string, string>> Items = new List<KeyValuePair<string, string>>();
        public string Get(string k, string def = null)
        {
            foreach (var kv in Items) if (Str.Eq(kv.Key, k)) return kv.Value;
            return def;
        }
        public IEnumerable<string> GetAll(string k) => Items.Where(kv => Str.Eq(kv.Key, k)).Select(kv => kv.Value);
        public void Set(string k, string v)
        {
            for (int i = 0; i < Items.Count; i++)
                if (Str.Eq(Items[i].Key, k)) { if (v == null) Items.RemoveAt(i); else Items[i] = new KeyValuePair<string, string>(Items[i].Key, v); return; }
            if (v != null) Items.Add(new KeyValuePair<string, string>(k.ToUpperInvariant(), v));
        }
        public uint U(string k, uint def = 0) => Str.ToUInt(Get(k), def);
        public int I(string k, int def = 0) => Str.ToInt(Get(k), def);

        public static List<KeywordBlock> ReadBlocks(string path, string begin, string end)
        {
            var list = new List<KeywordBlock>();
            if (!File.Exists(path)) return list;
            KeywordBlock cur = null;
            foreach (var raw in File.ReadAllLines(path, Cp437.Enc))
            {
                var line = raw;
                int sc = line.IndexOf(';');
                if (sc == 0) continue;
                line = line.Trim();
                if (line.Length == 0) continue;
                var (k, v) = Str.SplitKey(line);
                if (Str.Eq(k, begin)) { cur = new KeywordBlock(); continue; }
                if (Str.Eq(k, end)) { if (cur != null) list.Add(cur); cur = null; continue; }
                if (cur == null) continue;
                // strip trailing ; comments (but keep values that legitimately contain ;)
                if (!Str.Eq(k, "COMMAND") && !Str.Eq(k, "DESC") && !Str.Eq(k, "ORIGIN"))
                {
                    int c = v.IndexOf(';'); if (c >= 0) v = v.Substring(0, c).Trim();
                }
                cur.Items.Add(new KeyValuePair<string, string>(k.ToUpperInvariant(), v));
            }
            return list;
        }
        public static void WriteBlocks(string path, string begin, string end, IEnumerable<KeywordBlock> blocks)
        {
            var sb = new StringBuilder();
            foreach (var b in blocks)
            {
                sb.Append(begin).Append("\r\n");
                foreach (var kv in b.Items) sb.Append("  ").Append(kv.Key.PadRight(8)).Append(' ').Append(kv.Value).Append("\r\n");
                sb.Append(end).Append("\r\n");
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, sb.ToString(), Cp437.Enc);
        }
    }

    [Flags]
    public enum MsgAreaFlags : uint
    {
        NoOrigin = 0x1, Ansi = 0x2, ForcePrivate = 0x4, ForcePublic = 0x8, Echo = 0x10, Net = 0x20,
        Mci = 0x40, Anon = 0x80, RealName = 0x100, Assoc = 0x200, Force = 0x400, Compress = 0x800,
        GroupMail = 0x1000, Usenet = 0x2000, Qwk = 0x4000, Squish = 0x8000, Email = 0x10000,
        Fido = 0x100000, Jam = 0x200000
    }

    /// <summary>Common security fields for message/file/library areas.</summary>
    public class AreaSecurity
    {
        public uint RSec1, RSec2, RFlags1, RFlags2, WSec1, WSec2, WFlags1, WFlags2, SSec1, SSec2, SFlags1, SFlags2;
        public int MinAge, MaxAge;
        public string Password = "";

        internal void Load(KeywordBlock b)
        {
            RSec1 = b.U("RSEC1", b.U("SEC1")); RSec2 = b.U("RSEC2", b.U("SEC2"));
            RFlags1 = b.U("RFLAGS1", b.U("FLAGS1")); RFlags2 = b.U("RFLAGS2", b.U("FLAGS2"));
            WSec1 = b.U("WSEC1"); WSec2 = b.U("WSEC2"); WFlags1 = b.U("WFLAGS1"); WFlags2 = b.U("WFLAGS2");
            SSec1 = b.U("SSEC1"); SSec2 = b.U("SSEC2"); SFlags1 = b.U("SFLAGS1"); SFlags2 = b.U("SFLAGS2");
            MinAge = b.I("AGE"); MaxAge = b.I("MAXAGE");
            Password = b.Get("PASSWORD", "");
        }
        internal void Save(KeywordBlock b)
        {
            void S(string k, uint v) => b.Set(k, v == 0 ? null : v.ToString());
            b.Set("SEC1", null); b.Set("SEC2", null); b.Set("FLAGS1", null); b.Set("FLAGS2", null);
            S("RSEC1", RSec1); S("RSEC2", RSec2); S("RFLAGS1", RFlags1); S("RFLAGS2", RFlags2);
            S("WSEC1", WSec1); S("WSEC2", WSec2); S("WFLAGS1", WFlags1); S("WFLAGS2", WFlags2);
            S("SSEC1", SSec1); S("SSEC2", SSec2); S("SFLAGS1", SFlags1); S("SFLAGS2", SFlags2);
            b.Set("AGE", MinAge == 0 ? null : MinAge.ToString()); b.Set("MAXAGE", MaxAge == 0 ? null : MaxAge.ToString());
            b.Set("PASSWORD", string.IsNullOrEmpty(Password) ? null : Password);
        }
    }

    public class MessageArea : AreaSecurity
    {
        public string Name = "", Descr = "", ForceTo = "", Origin = "", Path = "", UsenetTag = "";
        public int Number;
        public MsgAreaFlags Flags;
        public FtnAddress Address;
        public List<string> Echo = new List<string>();
        public KeywordBlock Raw = new KeywordBlock();

        public bool Is(MsgAreaFlags f) => (Flags & f) != 0;
        public bool IsEcho => Is(MsgAreaFlags.Echo);
        public bool IsNet => Is(MsgAreaFlags.Net);
        public bool IsEmail => Is(MsgAreaFlags.Email) || Is(MsgAreaFlags.GroupMail);
        public override string ToString() => $"#{Number} {Name}";
    }

    [Flags]
    public enum FileAreaFlags : uint
    {
        Free = 0x1, NoUp = 0x2, NoDown = 0x4, Leech = 0x8, DownBack = 0x10, UpBack = 0x20, Charge = 0x40,
        CantList = 0x80, CantDl = 0x100, NoFilesBbs = 0x200, CommonOnly = 0x400, UpBlind = 0x800,
        CopyFile = 0x1000, NoDir = 0x2000, NoCommon = 0x4000, NoSearch = 0x8000
    }

    public class FileArea : AreaSecurity
    {
        public string Name = "", Descr = "", DlPath = "", UlPath = "", FtpName = "";
        public int Number, CostPerK;
        public FileAreaFlags Flags;
        public KeywordBlock Raw = new KeywordBlock();
        public bool Is(FileAreaFlags f) => (Flags & f) != 0;
        public override string ToString() => $"#{Number} {Name}";
    }

    public class LibraryArea : AreaSecurity
    {
        public string Name = "", Descr = "", Path = "";
        public int Number; public uint Flags;
        public KeywordBlock Raw = new KeywordBlock();
    }

    public class UserGroup
    {
        public string Name = "", Password = "", MainMenu = "", MainMenuUnverified = "";
        public int Number;
        public uint Flags, MinutesPerDay, MinutesPerCall, DaysBeforeExpiration, MaxBankTime, MaxUKPerDay, MaxDKPerDay, Ratio;
        public int ExpireToGroup;
        public uint Sec1, Sec2, Flags1, Flags2;
        public KeywordBlock Raw = new KeywordBlock();
        public override string ToString() => $"{Number} {Name}";
    }

    public class BbsEvent
    {
        public string Name = "", Command = "";
        public int StartMin, EndMin, Length;
        public uint Flags, DayOfWeek;
        public int DayOfMonth, Month, CallTime = 1800, MaxBad = 5, MaxTries = 30, MinCost, MaxCost;
        public KeywordBlock Raw = new KeywordBlock();

        public const uint F_Forced = 1, F_RecvOnly = 2, F_SendOnly = 4, F_NoFreq = 8, F_BbsOk = 16, F_Crash = 32,
            F_Wait = 1024, F_ClearCounters = 2048, F_Reboot = 4096, F_ClosePort = 16384, F_Shutdown = 32768;

        public bool AppliesToday(DateTime d)
        {
            if (Month != 0 && d.Month != Month) return false;
            if (DayOfMonth != 0 && d.Day != DayOfMonth) return false;
            if (DayOfWeek == 0 || (DayOfWeek & 1024) != 0) return true;
            int dow = (int)d.DayOfWeek; // Sunday = 0
            if ((DayOfWeek & (1u << dow)) != 0) return true;
            if ((DayOfWeek & 256) != 0 && dow >= 1 && dow <= 5) return true;
            if ((DayOfWeek & 512) != 0 && (dow == 0 || dow == 6)) return true;
            return false;
        }
        public bool Covers(DateTime d)
        {
            int m = d.Hour * 60 + d.Minute;
            if (!AppliesToday(d)) return false;
            return EndMin >= StartMin ? m >= StartMin && m <= EndMin : m >= StartMin || m <= EndMin;
        }
    }

    public static class AdeptFiles
    {
        static int HhMm(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return 0;
            var p = s.Split(':');
            return Str.ToInt(p[0]) * 60 + (p.Length > 1 ? Str.ToInt(p[1]) : 0);
        }

        public static List<MessageArea> LoadMessageAreas(string path)
        {
            var r = new List<MessageArea>();
            foreach (var b in KeywordBlock.ReadBlocks(path, "AREABEGIN", "AREAEND"))
            {
                var a = new MessageArea { Raw = b };
                a.Name = b.Get("NAME", ""); a.Number = b.I("NUMBER"); a.Descr = b.Get("DESC", "");
                a.Flags = (MsgAreaFlags)b.U("FLAGS"); a.ForceTo = b.Get("FORCETO", ""); a.Origin = b.Get("ORIGIN", "");
                a.Path = b.Get("PATH", ""); a.UsenetTag = b.Get("USENET", "");
                if (FtnAddress.TryParse(b.Get("ADDRESS", ""), out var ad)) a.Address = ad;
                a.Echo.AddRange(b.GetAll("ECHO"));
                a.Load(b);
                if (a.Name.Length > 0) r.Add(a);
            }
            return r.OrderBy(x => x.Number).ToList();
        }
        public static void SaveMessageAreas(string path, IEnumerable<MessageArea> areas)
        {
            var blocks = new List<KeywordBlock>();
            foreach (var a in areas)
            {
                var b = a.Raw ?? new KeywordBlock();
                b.Set("NAME", a.Name); b.Set("NUMBER", a.Number.ToString()); b.Set("DESC", a.Descr);
                a.Save(b);
                b.Set("FLAGS", ((uint)a.Flags).ToString());
                b.Set("ADDRESS", a.Address?.ToString5D());
                b.Set("FORCETO", string.IsNullOrEmpty(a.ForceTo) ? null : a.ForceTo);
                b.Set("ORIGIN", string.IsNullOrEmpty(a.Origin) ? null : a.Origin);
                b.Set("PATH", string.IsNullOrEmpty(a.Path) ? null : a.Path);
                b.Set("USENET", string.IsNullOrEmpty(a.UsenetTag) ? null : a.UsenetTag);
                a.Raw = b; blocks.Add(b);
            }
            KeywordBlock.WriteBlocks(path, "AREABEGIN", "AREAEND", blocks);
        }

        public static List<FileArea> LoadFileAreas(string path)
        {
            var r = new List<FileArea>();
            foreach (var b in KeywordBlock.ReadBlocks(path, "AREABEGIN", "AREAEND"))
            {
                var a = new FileArea { Raw = b };
                a.Name = b.Get("NAME", ""); a.Number = b.I("NUMBER"); a.Descr = b.Get("DESC", "");
                a.Flags = (FileAreaFlags)b.U("FLAGS"); a.DlPath = b.Get("DLPATH", ""); a.UlPath = b.Get("ULPATH", a.DlPath);
                a.CostPerK = b.I("COSTPERK"); a.FtpName = b.Get("FTPNAME", "");
                a.Load(b);
                if (a.Name.Length > 0) r.Add(a);
            }
            return r.OrderBy(x => x.Number).ToList();
        }
        public static void SaveFileAreas(string path, IEnumerable<FileArea> areas)
        {
            var blocks = new List<KeywordBlock>();
            foreach (var a in areas)
            {
                var b = a.Raw ?? new KeywordBlock();
                b.Set("NAME", a.Name); b.Set("NUMBER", a.Number.ToString()); b.Set("DESC", a.Descr);
                b.Set("DLPATH", a.DlPath); b.Set("ULPATH", a.UlPath);
                a.Save(b); b.Set("FLAGS", ((uint)a.Flags).ToString());
                a.Raw = b; blocks.Add(b);
            }
            KeywordBlock.WriteBlocks(path, "AREABEGIN", "AREAEND", blocks);
        }

        public static List<LibraryArea> LoadLibraryAreas(string path)
        {
            var r = new List<LibraryArea>();
            foreach (var b in KeywordBlock.ReadBlocks(path, "AREABEGIN", "AREAEND"))
            {
                var a = new LibraryArea { Raw = b, Name = b.Get("NAME", ""), Number = b.I("NUMBER"), Descr = b.Get("DESC", ""), Path = b.Get("PATH", ""), Flags = b.U("FLAGS") };
                a.Load(b); r.Add(a);
            }
            return r;
        }

        public static List<UserGroup> LoadGroups(string path)
        {
            var r = new List<UserGroup>();
            foreach (var b in KeywordBlock.ReadBlocks(path, "GROUPBEGIN", "GROUPEND"))
            {
                var g = new UserGroup
                {
                    Raw = b, Name = b.Get("NAME", ""), Number = b.I("NUMBER"), Flags = b.U("FLAGS"), Password = b.Get("PASSWORD", ""),
                    MinutesPerDay = b.U("TIMEDAY", 60), MinutesPerCall = b.U("TIMECALL"), MaxBankTime = b.U("MAXBANK"),
                    MaxUKPerDay = b.U("MAXULK"), MaxDKPerDay = b.U("MAXDLK"), Sec1 = b.U("SEC1"), Sec2 = b.U("SEC2"),
                    Flags1 = b.U("FLAGS1"), Flags2 = b.U("FLAGS2"), DaysBeforeExpiration = b.U("EXPIREDAYS"),
                    ExpireToGroup = b.I("EXPIRETO"), Ratio = b.U("RATIO"), MainMenu = b.Get("MAINMENU", ""), MainMenuUnverified = b.Get("MAINMENUUNVERIFIED", "")
                };
                r.Add(g);
            }
            return r.OrderBy(g => g.Number).ToList();
        }

        public static List<BbsEvent> LoadEvents(string path)
        {
            var r = new List<BbsEvent>();
            foreach (var b in KeywordBlock.ReadBlocks(path, "EVENTBEGIN", "EVENTEND"))
            {
                var e = new BbsEvent
                {
                    Raw = b, Name = b.Get("NAME", ""), Command = b.Get("COMMAND", ""), StartMin = HhMm(b.Get("START")),
                    Length = b.I("LENGTH"), Flags = b.U("FLAGS"), DayOfWeek = b.U("DAYOFWK", 1024), DayOfMonth = b.I("DAYOFMONTH"),
                    Month = b.I("MONTH"), CallTime = b.I("CALLTIME", 1800), MaxBad = b.I("MAXBAD", 5), MaxTries = b.I("MAXTRIES", 30),
                    MinCost = b.I("MINCOST"), MaxCost = b.I("MAXCOST")
                };
                var end = b.Get("END");
                e.EndMin = end != null ? HhMm(end) : (e.StartMin + Math.Max(e.Length, 1)) % 1440;
                r.Add(e);
            }
            return r;
        }

        /// <summary>Plain line lists (Computers, Addresses). Blank and ; lines skipped.</summary>
        public static List<string> LoadLines(string path)
        {
            var r = new List<string>();
            if (!File.Exists(path)) return r;
            foreach (var l in File.ReadAllLines(path, Cp437.Enc))
            {
                var t = l.TrimEnd();
                if (t.Trim().Length == 0 || t.TrimStart().StartsWith(";")) continue;
                r.Add(t.Trim());
            }
            return r;
        }

        /// <summary>Quotes file: entries separated by %% lines.</summary>
        public static List<string> LoadQuotes(string path)
        {
            var r = new List<string>();
            if (!File.Exists(path)) return r;
            var sb = new StringBuilder();
            foreach (var l in File.ReadAllLines(path, Cp437.Enc))
            {
                if (l.Trim() == "%%") { if (sb.Length > 0) r.Add(sb.ToString().TrimEnd()); sb.Clear(); continue; }
                sb.Append(l).Append("\r\n");
            }
            if (sb.ToString().Trim().Length > 0) r.Add(sb.ToString().TrimEnd());
            return r;
        }

        /// <summary>Trashcan semantics: ;comment  :lastname  !substring  exact</summary>
        public static bool InTrashcan(string path, string name)
        {
            foreach (var e in LoadLines(path))
            {
                if (e.StartsWith(":")) { var last = name.Trim().Split(' ').Last(); if (Str.Eq(last, e.Substring(1).Trim())) return true; }
                else if (e.StartsWith("!")) { if (name.IndexOf(e.Substring(1).Trim(), StringComparison.OrdinalIgnoreCase) >= 0) return true; }
                else if (Str.Eq(e, name.Trim())) return true;
            }
            return false;
        }
        public static bool InPhonecan(string path, string phone)
        {
            foreach (var e in LoadLines(path))
            {
                if (e.StartsWith("!")) { if (phone.IndexOf(e.Substring(1).Trim(), StringComparison.OrdinalIgnoreCase) >= 0) return true; }
                else if (Str.Eq(e, phone.Trim())) return true;
            }
            return false;
        }
    }
}
