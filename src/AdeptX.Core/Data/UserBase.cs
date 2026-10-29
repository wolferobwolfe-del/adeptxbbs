// AdeptXBBS for Windows - (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software.
// The "Users" file: an array of AdeptXBBS USER records (layout from Bbs.H, AdeptXBBS 1.09+/1.11).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AdeptX.Util;

namespace AdeptX.Data
{
    [Flags]
    public enum UA : uint
    {
        Ansi = 0x1, Color = 0x2, HighAscii = 0x4, NoMore = 0x8, NoClear = 0x10, Cold = 0x20, NoShowAddress = 0x40,
        NoShowPhone = 0x80, NoShowReal = 0x100, NoKill = 0x200, Deleted = 0x400, Expert = 0x800, Twit = 0x1000,
        NewFiles = 0x2000, NewMsgs = 0x4000, DlNewMsgs = 0x8000, DlNewFileList = 0x10000, SeeNews = 0x20000,
        AskDl = 0x40000, Novice = 0x80000, NoRoll = 0x100000, PointOnly = 0x200000, LockedOut = 0x400000,
        Available = 0x800000, ListProtected = 0x1000000, MiscNewsOk = 0x2000000, LimitFList = 0x4000000,
        Ebcdic = 0x8000000, Verified = 0x10000000, AnsiTe2 = 0x20000000, Rip = 0x40000000, Avatar = 0x80000000
    }
    [Flags]
    public enum UA2 : uint
    {
        Fse = 0x1, OffAfterMail = 0x2, MonitorMail = 0x4, IntNewFiles = 0x8, IncBullets = 0x10, IncWelcome = 0x20,
        DefaultQwk = 0x40, DefaultFido = 0x80, DefaultText = 0x100, DefaultBlue = 0x200, AvtAns = 0x400, EightDotThree = 0x800,
        NoShowBday = 0x1000, AllowNetAttach = 0x2000, AllowLocalAttach = 0x4000, NoAltEd = 0x8000, PopScan = 0x10000,
        KeepSeenBy = 0x20000, AllowKill = 0x40000, PopKeep = 0x80000
    }

    public class UserRecord
    {
        public static StructLayout Layout(bool packed)
        {
            var l = new StructLayout(packed);
            l.Chars("name", 36).Chars("handle", 36).Chars("address", 60).Chars("address1", 60).Chars("address2", 60)
             .Chars("city", 20).Chars("state", 5).Chars("zipcode", 10).Chars("home_phone", 21).Chars("data_phone", 21)
             .Chars("fax_phone", 21).Chars("bus_phone", 21).Chars("interests", 78).Chars("SysOpComment", 78)
             .U16("BankTime").U16("computer_type").U32("userid").U16("pointid")
             .U32("initial_logon").U32("expires").U32("last_logon").U32("logon_today")
             .U16("birthyear").U8("birthmonth").U8("birthday").U8("Gender")
             .U32("credit").U32("minlimit").U32("Group").U32("CurrLastRead").U32("time_today").U32("time_per_day")
             .U32("time_per_call").U32("numcalls").U32("ulnum").U32("dlnum").U32("ulk").U32("dlk").U32("uktoday")
             .U32("dktoday").U32("ukperday").U32("dkperday").U32("numposts").U32("security1").U32("security2")
             .U32("flags1").U32("flags2").U32("attribs").U32("attribs2")
             .U16("length").U16("width").U16("lastmsgarea").U16("lastfilearea").U8("lastprotocol").U8("lastarchiver")
             .U32("forsysop").U8("interface").U8("exp").U16("leech_percent").U16("MaxBankTime").U16("TimeCredit")
             .U16("CallsToday").U32("TotalMinsEver").U32("NetmailDebits").U32("LastPWChange").U32("LastListedNewFiles")
             .U32("FileKCredit").Chars("UnixId", 8).Chars("Country", 24).U16("weight").Chars("height", 5).U8("Pref")
             .Chars("LangIdent", 4).U16("MailDLsToday").U16("UsesOLMail").Chars("POPPassword", 16).Chars("POPLogin", 16)
             .Chars("POPServer", 128).Chars("NoLongerUsed", 22).Chars("_UnUsedOldTags", 256).U32("PasswordCRC")
             .U32("PasswordCRC2").U16("Max_Mail_Pkt").U8("ReAsked").U16("timeout").U16("CurrMsgGroup").U16("CurrFileGroup")
             .Chars("EMail", 37).Chars("FidoMail", 32);
            return l;
        }

        public readonly Rec R;
        public int RecordNo;     // 0-based position in Users
        public UserRecord(StructLayout l, byte[] b = null) { R = new Rec(l, b); }

        public string Name { get => R.S("name"); set => R.S("name", value); }
        public string Handle { get => R.S("handle"); set => R.S("handle", value); }
        public string Address { get => R.S("address"); set => R.S("address", value); }
        public string Address1 { get => R.S("address1"); set => R.S("address1", value); }
        public string Address2 { get => R.S("address2"); set => R.S("address2", value); }
        public string City { get => R.S("city"); set => R.S("city", value); }
        public string State { get => R.S("state"); set => R.S("state", value); }
        public string Zip { get => R.S("zipcode"); set => R.S("zipcode", value); }
        public string HomePhone { get => R.S("home_phone"); set => R.S("home_phone", value); }
        public string DataPhone { get => R.S("data_phone"); set => R.S("data_phone", value); }
        public string FaxPhone { get => R.S("fax_phone"); set => R.S("fax_phone", value); }
        public string BusPhone { get => R.S("bus_phone"); set => R.S("bus_phone", value); }
        public string Interests { get => R.S("interests"); set => R.S("interests", value); }
        public string SysopComment { get => R.S("SysOpComment"); set => R.S("SysOpComment", value); }
        public string Country { get => R.S("Country"); set => R.S("Country", value); }
        public string EMail { get => R.S("EMail"); set => R.S("EMail", value); }
        public string FidoMail { get => R.S("FidoMail"); set => R.S("FidoMail", value); }
        public string PopLogin { get => R.S("POPLogin"); set => R.S("POPLogin", value); }
        public string PopPassword { get => R.S("POPPassword"); set => R.S("POPPassword", value); }
        public string LangIdent { get => R.S("LangIdent"); set => R.S("LangIdent", value); }

        public uint UserId { get => R.U("userid"); set => R.U("userid", value); }
        public int ComputerType { get => (int)R.U("computer_type"); set => R.U("computer_type", value); }
        public uint InitialLogon { get => R.U("initial_logon"); set => R.U("initial_logon", value); }
        public uint Expires { get => R.U("expires"); set => R.U("expires", value); }
        public uint LastLogon { get => R.U("last_logon"); set => R.U("last_logon", value); }
        public uint LogonToday { get => R.U("logon_today"); set => R.U("logon_today", value); }
        public int BirthYear { get => (int)R.U("birthyear"); set => R.U("birthyear", value); }
        public int BirthMonth { get => (int)R.U("birthmonth"); set => R.U("birthmonth", value); }
        public int BirthDay { get => (int)R.U("birthday"); set => R.U("birthday", value); }
        public char Gender { get => (char)R.U("Gender"); set => R.U("Gender", value); }
        public int Credit { get => R.I("credit"); set => R.U("credit", value); }
        public int Group { get => R.I("Group"); set => R.U("Group", value); }
        public uint TimeToday { get => R.U("time_today"); set => R.U("time_today", value); }      // seconds
        public uint TimePerDay { get => R.U("time_per_day"); set => R.U("time_per_day", value); }  // minutes
        public uint TimePerCall { get => R.U("time_per_call"); set => R.U("time_per_call", value); }
        public uint NumCalls { get => R.U("numcalls"); set => R.U("numcalls", value); }
        public uint UlNum { get => R.U("ulnum"); set => R.U("ulnum", value); }
        public uint DlNum { get => R.U("dlnum"); set => R.U("dlnum", value); }
        public uint UlK { get => R.U("ulk"); set => R.U("ulk", value); }
        public uint DlK { get => R.U("dlk"); set => R.U("dlk", value); }
        public uint UlKToday { get => R.U("uktoday"); set => R.U("uktoday", value); }
        public uint DlKToday { get => R.U("dktoday"); set => R.U("dktoday", value); }
        public uint UlKPerDay { get => R.U("ukperday"); set => R.U("ukperday", value); }
        public uint DlKPerDay { get => R.U("dkperday"); set => R.U("dkperday", value); }
        public uint NumPosts { get => R.U("numposts"); set => R.U("numposts", value); }
        public uint Sec1 { get => R.U("security1"); set => R.U("security1", value); }
        public uint Sec2 { get => R.U("security2"); set => R.U("security2", value); }
        public uint Flags1 { get => R.U("flags1"); set => R.U("flags1", value); }
        public uint Flags2 { get => R.U("flags2"); set => R.U("flags2", value); }
        public UA Attr { get => (UA)R.U("attribs"); set => R.U("attribs", (uint)value); }
        public UA2 Attr2 { get => (UA2)R.U("attribs2"); set => R.U("attribs2", (uint)value); }
        public int ScreenLength { get => (int)R.U("length"); set => R.U("length", value); }
        public int ScreenWidth { get => (int)R.U("width"); set => R.U("width", value); }
        public int LastMsgArea { get => (int)R.U("lastmsgarea"); set => R.U("lastmsgarea", value); }
        public int LastFileArea { get => (int)R.U("lastfilearea"); set => R.U("lastfilearea", value); }
        public char Protocol { get => (char)R.U("lastprotocol"); set => R.U("lastprotocol", value); }
        public char Archiver { get => (char)R.U("lastarchiver"); set => R.U("lastarchiver", value); }
        public int BankTime { get => (int)R.U("BankTime"); set => R.U("BankTime", value); }
        public int MaxBankTime { get => (int)R.U("MaxBankTime"); set => R.U("MaxBankTime", value); }
        public int TimeCredit { get => R.I("TimeCredit"); set => R.U("TimeCredit", value); }
        public int CallsToday { get => R.I("CallsToday"); set => R.U("CallsToday", value); }
        public int TotalMinsEver { get => R.I("TotalMinsEver"); set => R.U("TotalMinsEver", value); }
        public uint LastPwChange { get => R.U("LastPWChange"); set => R.U("LastPWChange", value); }
        public uint LastListedNewFiles { get => R.U("LastListedNewFiles"); set => R.U("LastListedNewFiles", value); }
        public bool ReAsked { get => R.U("ReAsked") != 0; set => R.U("ReAsked", value ? 1 : 0); }
        public int Timeout { get => (int)R.U("timeout"); set => R.U("timeout", value); }
        public int MaxMailPkt { get => (int)R.U("Max_Mail_Pkt"); set => R.U("Max_Mail_Pkt", value); }

        public bool Has(UA a) => (Attr & a) != 0;
        public bool Has(UA2 a) => (Attr2 & a) != 0;
        public void Set(UA a, bool on) => Attr = on ? Attr | a : Attr & ~a;
        public void Set(UA2 a, bool on) => Attr2 = on ? Attr2 | a : Attr2 & ~a;
        public bool Deleted => Has(UA.Deleted);

        public int Age
        {
            get
            {
                if (BirthYear < 1900) return 0;
                var now = DateTime.Today;
                int age = now.Year - BirthYear;
                if (now.Month < BirthMonth || (now.Month == BirthMonth && now.Day < BirthDay)) age--;
                return Math.Max(0, age);
            }
        }

        public void SetPassword(string pw)
        {
            R.U("PasswordCRC", Crc32.Compute(pw.ToUpperInvariant()));
            R.U("PasswordCRC2", Crc32.Compute(pw));
            LastPwChange = UnixTime.Now;
        }
        public bool CheckPassword(string pw)
        {
            uint c1 = R.U("PasswordCRC"), c2 = R.U("PasswordCRC2");
            if (c1 == 0 && c2 == 0) return false;
            // Accept the variants AdeptXBBS-era code commonly used, so migrated user bases keep working.
            foreach (var v in new[] { pw.ToUpperInvariant(), pw, pw.ToLowerInvariant() })
            {
                var b = Cp437.GetBytes(v);
                uint std = Crc32.Compute(b), raw = Crc32.ComputeRaw(b);
                if (std == c1 || raw == c1) return true;
                if (c2 != 0 && (std == c2 || raw == c2) && v == pw) return true;
            }
            return false;
        }
        public bool HasPassword => R.U("PasswordCRC") != 0 || R.U("PasswordCRC2") != 0;

        public UserRecord Clone() { var u = new UserRecord(R.L, (byte[])R.B.Clone()) { RecordNo = RecordNo }; return u; }
    }

    /// <summary>In-memory cached Users file with record-level writes.</summary>
    public class UserBase
    {
        public readonly string FileName;
        public readonly StructLayout Layout;
        readonly List<UserRecord> users = new List<UserRecord>();
        readonly object sync = new object();

        public UserBase(string root, bool packed)
        {
            FileName = Path.Combine(root, "Users");
            Layout = UserRecord.Layout(packed);
            Load();
        }

        public int RecordSize => Layout.Size;
        public int Count { get { lock (sync) return users.Count; } }

        void Load()
        {
            users.Clear();
            if (!File.Exists(FileName)) return;
            var data = File.ReadAllBytes(FileName);
            int n = data.Length / Layout.Size;
            if (data.Length % Layout.Size != 0)
                Log.Warn("Users", $"Users file size {data.Length} is not a multiple of record size {Layout.Size}; check [Compat] StructPacking.");
            for (int i = 0; i < n; i++)
            {
                var b = new byte[Layout.Size];
                Buffer.BlockCopy(data, i * Layout.Size, b, 0, Layout.Size);
                users.Add(new UserRecord(Layout, b) { RecordNo = i });
            }
            Log.Info("Users", $"Loaded {n} user records ({Layout.Size} bytes each).");
        }

        public List<UserRecord> All() { lock (sync) return users.Select(u => u.Clone()).ToList(); }

        public UserRecord Find(string nameOrHandle)
        {
            if (string.IsNullOrWhiteSpace(nameOrHandle)) return null;
            var n = nameOrHandle.Trim();
            lock (sync)
            {
                var u = users.FirstOrDefault(x => !x.Deleted && Str.Eq(x.Name, n))
                     ?? users.FirstOrDefault(x => !x.Deleted && x.Handle.Length > 0 && Str.Eq(x.Handle, n));
                return u?.Clone();
            }
        }
        public UserRecord FindByEmailLocal(string local)
        {
            // "Julie.Strietelmeier" -> "Julie Strietelmeier" (Adept SMTP convention), also handle, POPLogin
            var spaced = local.Replace('.', ' ').Replace('_', ' ').Trim();
            lock (sync)
            {
                var u = users.FirstOrDefault(x => !x.Deleted && (Str.Eq(x.Name, spaced) || Str.Eq(x.Handle, spaced) || Str.Eq(x.Name.Replace(' ', '.'), local)
                    || Str.Eq(x.Handle.Replace(' ', '.'), local) || (x.PopLogin.Length > 0 && Str.Eq(x.PopLogin, local))));
                return u?.Clone();
            }
        }
        public UserRecord Get(int recNo) { lock (sync) return recNo >= 0 && recNo < users.Count ? users[recNo].Clone() : null; }
        public UserRecord ById(uint id) { lock (sync) return users.FirstOrDefault(u => u.UserId == id)?.Clone(); }

        public void Save(UserRecord u)
        {
            lock (sync)
            {
                if (u.RecordNo < 0 || u.RecordNo >= users.Count) throw new InvalidOperationException("bad record");
                users[u.RecordNo] = u.Clone();
                using (var fs = new FileStream(FileName, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite))
                {
                    fs.Seek((long)u.RecordNo * Layout.Size, SeekOrigin.Begin);
                    fs.Write(u.R.B, 0, Layout.Size);
                }
            }
        }

        public UserRecord Create(string name)
        {
            lock (sync)
            {
                var u = new UserRecord(Layout) { Name = name };
                u.RecordNo = users.Count;
                u.UserId = users.Count == 0 ? 1 : users.Max(x => x.UserId) + 1;
                u.InitialLogon = UnixTime.Now;
                u.ScreenLength = 24; u.ScreenWidth = 80;
                u.Attr = UA.Ansi | UA.Color | UA.HighAscii | UA.NewMsgs | UA.NewFiles | UA.SeeNews | UA.Available | UA.Novice;
                u.Protocol = 'X';
                users.Add(u.Clone());
                Directory.CreateDirectory(Path.GetDirectoryName(FileName));
                using (var fs = new FileStream(FileName, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite))
                {
                    fs.Seek((long)u.RecordNo * Layout.Size, SeekOrigin.Begin);
                    fs.Write(u.R.B, 0, Layout.Size);
                }
                return u;
            }
        }
    }
}
