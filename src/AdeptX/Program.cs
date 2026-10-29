// AdeptXBBS for Windows - (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software.
using System;
using System.IO;
using System.Linq;
using System.ServiceProcess;
using System.Threading;
using AdeptX.Config;
using AdeptX.Ftn;
using AdeptX.Util;

namespace AdeptX.Server
{
    public static class Program
    {
        public static string Root;

        static void Usage()
        {
            Console.WriteLine(Version.Banner);
            Console.WriteLine(Version.Copyright);
            Console.WriteLine();
            Console.WriteLine("Usage: AdeptX [/ROOT <dir>] [/NODES n] [/VERBOSE] [command]");
            Console.WriteLine();
            Console.WriteLine("  (no command)        Run the BBS: telnet + socket servers, binkp mailer, SMTP/POP3, events");
            Console.WriteLine("  /SETUP              Create the default directory tree, config and menus (won't overwrite)");
            Console.WriteLine("  /INSTALL            Install as a Windows service (AdeptXBBS)   /UNINSTALL removes it");
            Console.WriteLine("  POLL <addr>         Call a FidoNet node with binkp now");
            Console.WriteLine("  POLLALL             Call every node with crash/direct/normal mail waiting");
            Console.WriteLine("  TOSS                Toss inbound mail into the message bases");
            Console.WriteLine("  SCAN                Export new echomail/netmail to the outbound");
            Console.WriteLine("  MAIL                TOSS + SCAN");
            Console.WriteLine("  NODELIST            Compile the nodelist(s) (same as AdeptNL COMPILE)");
            Console.WriteLine("  SENDMAIL            Deliver the queued internet email now (smarthost/MX)");
            Console.WriteLine("  USER LIST|ADD|PASSWORD|SYSOP ...   User base maintenance");
            Console.WriteLine("  PACK [area#|ALL] [keep] [days]     Pack message bases (XMSG -P/-T/-D)");
            Console.WriteLine("  FILEIMPORT          Import FILES.BBS/disk files into Files\\File.Data (BFSMake)");
            Console.WriteLine("  VERSION             Show version information");
        }

        public static int Main(string[] args)
        {
            Root = AppDomain.CurrentDomain.BaseDirectory;
            var envRoot = Environment.GetEnvironmentVariable("ADEPT");
            if (!string.IsNullOrEmpty(envRoot) && Directory.Exists(envRoot)) Root = envRoot;
            int nodes = -1; bool service = false;
            var rest = new System.Collections.Generic.List<string>();
            for (int i = 0; i < args.Length; i++)
            {
                var a = args[i];
                var u = a.TrimStart('/', '-').ToUpperInvariant();
                if ((a.StartsWith("/") || a.StartsWith("-")) && rest.Count == 0)
                {
                    switch (u)
                    {
                        case "ROOT": Root = args[++i]; continue;
                        case "NODES": nodes = Str.ToInt(args[++i], -1); continue;
                        case "VERBOSE": Log.Verbose = true; continue;
                        case "SERVICE": service = true; continue;
                        case "NOINIT": case "DONTSLAM": case "DONTSTARTCHAT": case "NOCHAT": case "NOHELP": case "NOSTAT": case "SLOW": case "EXCEPT": case "NOEXCEPT": case "REXXCHAT": case "SYSLOG": case "SHOWEMSI": case "FTP": case "NNTP":
                            if (u == "NOINIT" && i + 1 < args.Length && char.IsDigit(args[i + 1][0])) i++;
                            continue; // OS/2 Adept switches accepted for compatibility
                        case "NOSYSLOG": Log.LogDir = null; continue;
                        case "HELP": case "H": case "?": Usage(); return 0;
                        case "VERSION": rest.Add("VERSION"); continue;
                        case "SETUP": rest.Add("SETUP"); continue;
                        case "INSTALL": rest.Add("INSTALL"); continue;
                        case "UNINSTALL": rest.Add("UNINSTALL"); continue;
                    }
                }
                rest.Add(a);
            }
            Root = Path.GetFullPath(Root);
            if (!Directory.Exists(Root))
            {
                if (rest.Count > 0 && Str.Eq(rest[0], "SETUP")) Directory.CreateDirectory(Root);
                else { Console.WriteLine($"BBS directory {Root} does not exist. Create it with: AdeptX /ROOT \"{Root}\" /SETUP"); return 1; }
            }
            Directory.SetCurrentDirectory(Root);
            if (service) { ServiceBase.Run(new AdeptService(Root, nodes)); return 0; }

            var cmd = rest.Count > 0 ? rest[0].ToUpperInvariant() : "";
            try
            {
                switch (cmd)
                {
                    case "VERSION":
                        Console.WriteLine(Version.Banner); Console.WriteLine(Version.Copyright); Console.WriteLine(Version.Credits); Console.WriteLine(Version.Support); Console.WriteLine(Version.Heritage);
                        return 0;
                    case "SETUP": Setup.Run(Root, nodes); return 0;
                    case "INSTALL": return ServiceInstaller2.Install(Root, nodes);
                    case "UNINSTALL": return ServiceInstaller2.Uninstall();
                }
                var cfg = AdeptConfig.Load(Root);
                if (nodes > 0) cfg.Nodes = nodes;
                Log.LogDir = cfg.LogDir;
                cfg.EnsureDirectories();
                switch (cmd)
                {
                    case "": return Host.RunConsole(cfg);
                    case "POLL":
                        {
                            if (rest.Count < 2 || !FtnAddress.TryParse(rest[1], out var a)) { Console.WriteLine("POLL <zone:net/node[.point]>"); return 1; }
                            new Tosser(cfg).Scan();
                            var r = new BinkpMailer(cfg).Poll(a);
                            new Tosser(cfg).Toss();
                            return r.Ok ? 0 : 2;
                        }
                    case "POLLALL": new Tosser(cfg).Scan(); new BinkpMailer(cfg).PollPending(true); new Tosser(cfg).Toss(); return 0;
                    case "TOSS": new Tosser(cfg).Toss(); return 0;
                    case "SCAN": new Tosser(cfg).Scan(); return 0;
                    case "MAIL": { var t = new Tosser(cfg); t.Toss(); t.Scan(); return 0; }
                    case "NODELIST":
                        Nodelist.Compile(cfg.NodelistDir, Nodelist.SourcesFromIni(cfg.Ini), m => Log.Info("NL", m));
                        return 0;
                    case "SENDMAIL": new Mail.MailQueue(cfg).ProcessQueue(force: true); return 0;
                    case "USER": return Tools.User(cfg, rest.Skip(1).ToArray());
                    case "PACK": return Tools.Pack(cfg, rest.Skip(1).ToArray());
                    case "FILEIMPORT": Console.WriteLine($"Imported {new Data.FileBase(cfg).ImportAreas(cfg.FileAreas)} file(s)."); return 0;
                    default: Usage(); return 1;
                }
            }
            catch (Exception ex)
            {
                Log.Error("Main", ex);
                return 3;
            }
        }
    }
}
