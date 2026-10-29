// AdeptXBBS for Windows - (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software.
// Global configuration. Settings that original AdeptXBBS kept in its PM/binary configuration
// (BBS_Configuration, Line_X_Configuration, internet options) live in AdeptX.ini; everything
// that was already a text control file (System\Message_Areas etc.) is read in its original format.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AdeptX.Ftn;
using AdeptX.Util;

namespace AdeptX.Config
{
    public enum SmtpTlsMode { None, StartTls, Implicit }

    public class AdeptConfig
    {
        public string Root;
        public IniFile Ini;

        // [System]
        public string BbsName = "AdeptXBBS for Windows", SysopName = "Sysop", Location = "", Phone = "-Unpublished-";
        public int Nodes = 4, MinAge, MaxAge = 0, NewUserGroup = 30, MaxNameTries = 3, MaxPasswordTries = 3, IdleMinutes = 5;
        public int LoginMinutes = 10, QuoteOdds = 25, MaxPages = 3;
        public bool AllowNewUsers = true, AskHandle = true, AskPhone = true, AskAddress = true, AskBirthday = true, AskGender = true;
        public bool UseHandles;
        public string DefaultOrigin = "";

        // [Paths]
        public string SystemDir, MenusDir, TextDir, MsgBaseDir, FilesDir, MailerDir, LogDir, TempDir, EventsDir, HelpDir,
            PersonalMailDir, InternetDir, IMailDir, DoorsDir, NodelistDir;

        // [Telnet]
        public bool TelnetEnabled = true, RawEnabled = true;
        public int TelnetPort = 23, RawPort = 6530;
        public string BindAddress = "0.0.0.0";
        public bool BindIPv6 = true;
        public int MaxConnectionsPerIp = 3;

        // [Binkp]
        public bool BinkpEnabled = true;
        public int BinkpPort = 24554;
        public string BinkpBind = "0.0.0.0";
        public string MailerFlags = "CM,IBN,ITN";
        public bool BinkpAllowUnknown = true, BinkpCrypt = true, BinkpGz = true, BinkpNr = true, BinkpNd = true, BinkpMb = true;
        public bool BinkpPlainPasswordFallback = true;
        public int BinkpTimeout = 300, BinkpPollMinutes = 0, BinkpMaxSessions = 8;
        public string SecureInbound, InsecureInbound, Outbound, TempInbound;
        public bool BinkpUseNodelistLookup = true;
        public string BinkpDnsSuffix = "binkp.net";

        // [Internet]
        public string Domain = "localhost";
        public int EmailArea;                 // message area number for internet email (M_EMAIL)
        public bool SmtpEnabled = true, Pop3Enabled = true, SubmissionEnabled = true;
        public int SmtpPort = 25, SubmissionPort = 587, Pop3Port = 110, SmtpsPort = 0, Pop3sPort = 0;
        public string SmartHost = "";
        public int SmartHostPort = 587;
        public SmtpTlsMode SmartHostTls = SmtpTlsMode.StartTls;
        public string SmartHostUser = "", SmartHostPassword = "";
        public bool SmartHostVerifyCert = true;
        public bool DirectMx;
        public string DnsServer = "";
        public int MailRetryMinutes = 15, MailBounceHours = 72, MaxMessageKB = 10240;
        public string TlsCertificate = "", TlsCertificatePassword = "";
        public string PostmasterAlias = "postmaster,abuse,sysop";

        // [Compat]
        public bool PackedStructs;            // false = VisualAge C++ natural alignment (default)

        // Loaded Adept control files
        public List<MessageArea> MsgAreas = new List<MessageArea>();
        public List<FileArea> FileAreas = new List<FileArea>();
        public List<LibraryArea> LibAreas = new List<LibraryArea>();
        public List<UserGroup> Groups = new List<UserGroup>();
        public List<FtnAddress> Addresses = new List<FtnAddress>();
        public List<string> Computers = new List<string>();
        public List<string> Quotes = new List<string>();

        public string P(params string[] parts) => Path.Combine(new[] { Root }.Concat(parts).ToArray());
        string Dir(string key, string def)
        {
            var v = Ini.Get("Paths", key, "");
            if (string.IsNullOrWhiteSpace(v)) v = def;
            return Path.IsPathRooted(v) ? v : Path.GetFullPath(Path.Combine(Root, v));
        }

        public static AdeptConfig Load(string root)
        {
            var c = new AdeptConfig { Root = Path.GetFullPath(root) };
            c.Ini = IniFile.Load(Path.Combine(c.Root, "AdeptX.ini"));
            var ini = c.Ini;

            c.BbsName = ini.Get("System", "BbsName", c.BbsName);
            c.SysopName = ini.Get("System", "SysopName", c.SysopName);
            c.Location = ini.Get("System", "Location", c.Location);
            c.Phone = ini.Get("System", "Phone", c.Phone);
            c.Nodes = Math.Max(1, ini.GetInt("System", "Nodes", c.Nodes));
            c.MinAge = ini.GetInt("System", "MinAge", 0);
            c.MaxAge = ini.GetInt("System", "MaxAge", 0);
            c.NewUserGroup = ini.GetInt("System", "NewUserGroup", c.NewUserGroup);
            c.MaxNameTries = ini.GetInt("System", "MaxNameTries", 3);
            c.MaxPasswordTries = ini.GetInt("System", "MaxPasswordTries", 3);
            c.IdleMinutes = ini.GetInt("System", "IdleMinutes", 5);
            c.LoginMinutes = ini.GetInt("System", "LoginMinutes", 10);
            c.QuoteOdds = ini.GetInt("System", "QuoteOdds", 25);
            c.MaxPages = ini.GetInt("System", "MaxPages", 3);
            c.AllowNewUsers = ini.GetBool("System", "AllowNewUsers", true);
            c.AskHandle = ini.GetBool("System", "AskHandle", true);
            c.AskPhone = ini.GetBool("System", "AskPhone", true);
            c.AskAddress = ini.GetBool("System", "AskAddress", true);
            c.AskBirthday = ini.GetBool("System", "AskBirthday", true);
            c.AskGender = ini.GetBool("System", "AskGender", true);
            c.UseHandles = ini.GetBool("System", "UseHandles", false);
            c.DefaultOrigin = ini.Get("System", "Origin", c.BbsName);

            c.SystemDir = c.Dir("System", "System");
            c.MenusDir = c.Dir("Menus", "Menus");
            c.TextDir = c.Dir("Text", "Text");
            c.MsgBaseDir = c.Dir("MessageBases", Environment.GetEnvironmentVariable("XMSG") ?? "Message_Bases");
            c.FilesDir = c.Dir("Files", "Files");
            c.MailerDir = c.Dir("Mailer", "Mailer");
            c.LogDir = c.Dir("LogFiles", "LogFiles");
            c.TempDir = c.Dir("Temp", "Temp_Directories");
            c.EventsDir = c.Dir("Events", "Events");
            c.HelpDir = c.Dir("Help", "Help");
            c.PersonalMailDir = c.Dir("PersonalMail", "Personal_Mail");
            c.InternetDir = c.Dir("Internet", "Internet");
            c.IMailDir = c.Dir("IMail", "IMail");
            c.DoorsDir = c.Dir("Doors", "Doors");
            c.NodelistDir = c.Dir("Nodelist", Environment.GetEnvironmentVariable("XNODELIST") ?? Path.Combine("Mailer", "NodeList"));

            c.TelnetEnabled = ini.GetBool("Telnet", "Enabled", true);
            c.TelnetPort = ini.GetInt("Telnet", "Port", 23);
            c.RawEnabled = ini.GetBool("Telnet", "SocketServer", true);
            c.RawPort = ini.GetInt("Telnet", "SocketPort", 6530);
            c.BindAddress = ini.Get("Telnet", "Bind", "0.0.0.0");
            c.BindIPv6 = ini.GetBool("Telnet", "IPv6", true);
            c.MaxConnectionsPerIp = ini.GetInt("Telnet", "MaxPerIp", 3);

            c.BinkpEnabled = ini.GetBool("Binkp", "Enabled", true);
            c.BinkpPort = ini.GetInt("Binkp", "Port", 24554);
            c.BinkpBind = ini.Get("Binkp", "Bind", "0.0.0.0");
            c.MailerFlags = ini.Get("Binkp", "NodelistFlags", c.MailerFlags);
            c.BinkpAllowUnknown = ini.GetBool("Binkp", "AllowUnknown", true);
            c.BinkpCrypt = ini.GetBool("Binkp", "Crypt", true);
            c.BinkpGz = ini.GetBool("Binkp", "Compression", true);
            c.BinkpNr = ini.GetBool("Binkp", "NR", true);
            c.BinkpNd = ini.GetBool("Binkp", "ND", true);
            c.BinkpMb = ini.GetBool("Binkp", "MB", true);
            c.BinkpPlainPasswordFallback = ini.GetBool("Binkp", "AllowPlainPassword", true);
            c.BinkpTimeout = ini.GetInt("Binkp", "Timeout", 300);
            c.BinkpPollMinutes = ini.GetInt("Binkp", "PollMinutes", 0);
            c.BinkpMaxSessions = ini.GetInt("Binkp", "MaxSessions", 8);
            c.BinkpUseNodelistLookup = ini.GetBool("Binkp", "NodelistLookup", true);
            c.BinkpDnsSuffix = ini.Get("Binkp", "DnsSuffix", "binkp.net");

            // Inbound/outbound: AdeptX.ini wins, then GateKpr.Ctl, then Adept defaults.
            var gk = GateKeeperConfig.Load(c);
            c.SecureInbound = c.Dir("SecureInbound", gk.Inbound.Count > 0 ? gk.Inbound[0] : Path.Combine("Mailer", "Password_Inbound_Mail"));
            c.InsecureInbound = c.Dir("InsecureInbound", gk.Inbound.Count > 1 ? gk.Inbound[1] : Path.Combine("Mailer", "Public_Inbound_Mail"));
            c.Outbound = c.Dir("Outbound", gk.Outbound ?? Environment.GetEnvironmentVariable("XOUTBOUND") ?? Path.Combine("Mailer", "Outbound_Mail"));
            c.TempInbound = c.Dir("TempInbound", Path.Combine("Mailer", "Temp_Inbound"));

            c.Domain = ini.Get("Internet", "Domain", c.Domain);
            c.EmailArea = ini.GetInt("Internet", "EmailArea", 0);
            c.SmtpEnabled = ini.GetBool("Internet", "SmtpServer", true);
            c.SmtpPort = ini.GetInt("Internet", "SmtpPort", 25);
            c.SubmissionEnabled = ini.GetBool("Internet", "Submission", true);
            c.SubmissionPort = ini.GetInt("Internet", "SubmissionPort", 587);
            c.SmtpsPort = ini.GetInt("Internet", "SmtpsPort", 0);
            c.Pop3Enabled = ini.GetBool("Internet", "Pop3Server", true);
            c.Pop3Port = ini.GetInt("Internet", "Pop3Port", 110);
            c.Pop3sPort = ini.GetInt("Internet", "Pop3sPort", 0);
            c.SmartHost = ini.Get("Internet", "SmartHost", "");
            c.SmartHostPort = ini.GetInt("Internet", "SmartHostPort", 587);
            var tls = ini.Get("Internet", "SmartHostTls", "starttls").ToLowerInvariant();
            c.SmartHostTls = tls.StartsWith("none") || tls == "no" ? SmtpTlsMode.None : (tls.StartsWith("ssl") || tls.StartsWith("impl") || tls == "tls" ? SmtpTlsMode.Implicit : SmtpTlsMode.StartTls);
            c.SmartHostUser = ini.Get("Internet", "SmartHostUser", "");
            c.SmartHostPassword = ini.Get("Internet", "SmartHostPassword", "");
            c.SmartHostVerifyCert = ini.GetBool("Internet", "SmartHostVerifyCertificate", true);
            c.DirectMx = ini.GetBool("Internet", "DirectMX", false);
            c.DnsServer = ini.Get("Internet", "DnsServer", "");
            c.MailRetryMinutes = ini.GetInt("Internet", "RetryMinutes", 15);
            c.MailBounceHours = ini.GetInt("Internet", "BounceHours", 72);
            c.MaxMessageKB = ini.GetInt("Internet", "MaxMessageKB", 10240);
            c.TlsCertificate = ini.Get("Internet", "TlsCertificate", "");
            c.TlsCertificatePassword = ini.Get("Internet", "TlsCertificatePassword", "");
            c.PostmasterAlias = ini.Get("Internet", "SysopAliases", c.PostmasterAlias);

            c.PackedStructs = Str.Eq(ini.Get("Compat", "StructPacking", "natural"), "packed");

            c.ReloadAreas();
            return c;
        }

        public void ReloadAreas()
        {
            MsgAreas = AdeptFiles.LoadMessageAreas(Path.Combine(SystemDir, "Message_Areas"));
            FileAreas = AdeptFiles.LoadFileAreas(Path.Combine(SystemDir, "File_Areas"));
            LibAreas = AdeptFiles.LoadLibraryAreas(Path.Combine(SystemDir, "Library_Areas"));
            Groups = AdeptFiles.LoadGroups(Path.Combine(SystemDir, "Groups"));
            Computers = AdeptFiles.LoadLines(Path.Combine(SystemDir, "Computers"));
            Quotes = AdeptFiles.LoadQuotes(Path.Combine(SystemDir, "Quotes"));
            Addresses = new List<FtnAddress>();
            foreach (var l in AdeptFiles.LoadLines(Path.Combine(SystemDir, "Addresses")))
                if (FtnAddress.TryParse(l.Split(' ', '\t')[0], out var a)) Addresses.Add(a);
            if (EmailArea == 0)
            {
                var em = MsgAreas.FirstOrDefault(a => a.Is(MsgAreaFlags.Email));
                if (em != null) EmailArea = em.Number;
            }
        }

        public FtnAddress MainAddress => Addresses.Count > 0 ? Addresses[0] : new FtnAddress(1, 1, 1, 0, "fidonet");

        public FtnAddress AkaFor(FtnAddress dest)
        {
            if (dest == null) return MainAddress;
            var m = Addresses.FirstOrDefault(a => a.Zone == dest.Zone && a.Net == dest.Net && Str.Eq(a.Domain, dest.Domain))
                 ?? Addresses.FirstOrDefault(a => a.Zone == dest.Zone && (string.IsNullOrEmpty(dest.Domain) || Str.Eq(a.Domain, dest.Domain)))
                 ?? Addresses.FirstOrDefault(a => a.Zone == dest.Zone);
            return m ?? MainAddress;
        }
        public bool IsOurAddress(FtnAddress a) => Addresses.Any(x => x.Equals(a));

        public MessageArea MsgArea(int num) => MsgAreas.FirstOrDefault(a => a.Number == num);
        public MessageArea MsgArea(string name) => MsgAreas.FirstOrDefault(a => Str.Eq(a.Name, name)) ?? MsgAreas.FirstOrDefault(a => a.Name.StartsWith(name ?? "\0", StringComparison.OrdinalIgnoreCase));
        public FileArea FileArea(int num) => FileAreas.FirstOrDefault(a => a.Number == num);
        public FileArea FileArea(string name) => FileAreas.FirstOrDefault(a => Str.Eq(a.Name, name)) ?? FileAreas.FirstOrDefault(a => a.Name.StartsWith(name ?? "\0", StringComparison.OrdinalIgnoreCase));
        public UserGroup Group(int num) => Groups.FirstOrDefault(g => g.Number == num);

        public void EnsureDirectories()
        {
            foreach (var d in new[] { SystemDir, MenusDir, TextDir, MsgBaseDir, FilesDir, MailerDir, LogDir, TempDir, EventsDir, HelpDir,
                PersonalMailDir, InternetDir, IMailDir, DoorsDir, NodelistDir, SecureInbound, InsecureInbound, Outbound, TempInbound,
                Path.Combine(InternetDir, "SMTPOut"), Path.Combine(MailerDir, "Flags"), Path.Combine(MailerDir, "Bad"),
                Path.Combine(SystemDir, "SysNews"), Path.Combine(SystemDir, "MiscNews") })
            {
                try { if (!string.IsNullOrEmpty(d)) Directory.CreateDirectory(d); } catch { }
            }
            for (int n = 1; n <= Nodes; n++) { try { Directory.CreateDirectory(Path.Combine(SystemDir, "Line" + n)); } catch { } }
        }
    }
}
