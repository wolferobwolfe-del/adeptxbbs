// AdeptXBBS for Windows - (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software.
// Server host: telnet/socket BBS servers, binkp mailer, SMTP/POP3, event scheduler, periodic mail processing.
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using AdeptX.Bbs;
using AdeptX.Config;
using AdeptX.Ftn;
using AdeptX.Mail;
using AdeptX.Util;

namespace AdeptX.Server
{
    public class Host
    {
        public readonly AdeptConfig Cfg;
        public BbsSystem Sys;
        BinkpMailer mailer;
        MailQueue mailQueue;
        readonly CancellationTokenSource cts = new CancellationTokenSource();
        readonly AutoResetEvent mailKick = new AutoResetEvent(false);
        readonly ConcurrentDictionary<string, int> perIp = new ConcurrentDictionary<string, int>();
        readonly ConcurrentDictionary<string, DateTime> eventsRun = new ConcurrentDictionary<string, DateTime>();
        public bool Running => !cts.IsCancellationRequested;
        public event Action Stopped;

        public Host(AdeptConfig cfg) { Cfg = cfg; }

        public void Start()
        {
            Log.Info("AdeptX", Version.Banner);
            Log.Info("AdeptX", $"Root {Cfg.Root}; {Cfg.Nodes} node(s); {Cfg.MsgAreas.Count} message areas, {Cfg.FileAreas.Count} file areas; FTN {string.Join(" ", Cfg.Addresses)}");
            Sys = new BbsSystem(Cfg);
            Sys.RequestMailScan = () => mailKick.Set();
            mailQueue = new MailQueue(Cfg);

            if (Cfg.TelnetEnabled) StartListener(Cfg.TelnetPort, true, "Telnet");
            if (Cfg.RawEnabled && Cfg.RawPort > 0) StartListener(Cfg.RawPort, false, "Socket");

            if (Cfg.BinkpEnabled)
            {
                try
                {
                    mailer = new BinkpMailer(Cfg);
                    mailer.AfterSession += () => mailKick.Set();
                    mailer.Start(cts.Token);
                }
                catch (Exception ex) { Log.Error("Binkp", "Cannot start binkp listener: " + ex.Message); mailer = new BinkpMailer(Cfg); }
            }
            else mailer = new BinkpMailer(Cfg);

            try { if (Cfg.SmtpEnabled || Cfg.SubmissionEnabled) new SmtpServer(Cfg, Sys.Users, mailQueue).Start(cts.Token); }
            catch (Exception ex) { Log.Error("SMTP", "Cannot start SMTP server: " + ex.Message); }
            try { if (Cfg.Pop3Enabled) new Pop3Server(Cfg, Sys.Users).Start(cts.Token); }
            catch (Exception ex) { Log.Error("POP3", "Cannot start POP3 server: " + ex.Message); }

            new Thread(MailLoop) { IsBackground = true, Name = "mail-loop" }.Start();
            new Thread(EventLoop) { IsBackground = true, Name = "events" }.Start();
            if (Cfg.EmailArea == 0) Log.Warn("Mail", "No internet email area: set [Internet] EmailArea= or flag a message area as Internet E-Mail (FLAGS 65536).");
            if (string.IsNullOrWhiteSpace(Cfg.SmartHost) && !Cfg.DirectMx) Log.Warn("Mail", "No [Internet] SmartHost set and DirectMX=no: outbound internet email will stay queued.");
        }

        public void Stop()
        {
            if (cts.IsCancellationRequested) return;
            Log.Info("AdeptX", "Shutting down...");
            cts.Cancel();
            foreach (var n in Sys?.Nodes ?? new NodeInfo[0])
            {
                try { if (n.Session?.T != null) { n.Session.T.Write("\r\n\r\n*** The BBS is shutting down. Please call back later. ***\r\n"); n.Session.T.Hangup(); } } catch { }
            }
            mailKick.Set();
            Stopped?.Invoke();
        }

        void StartListener(int port, bool telnet, string name)
        {
            try
            {
                var ls = Net.Listen(Cfg.BindAddress, port, Cfg.BindIPv6);
                Net.AcceptLoop(ls, s => OnCaller(s, telnet), cts.Token, name);
            }
            catch (Exception ex) { Log.Error(name, $"Cannot listen on port {port}: {ex.Message}"); }
        }

        void OnCaller(Socket s, bool telnet)
        {
            var ip = Net.RemoteIp(s).ToString();
            int count = perIp.AddOrUpdate(ip, 1, (k, v) => v + 1);
            try
            {
                if (count > Cfg.MaxConnectionsPerIp && !ip.StartsWith("127.") && ip != "::1")
                {
                    s.Send(Encoding.ASCII.GetBytes("\r\nToo many connections from your address.\r\n"));
                    Thread.Sleep(500); s.Close(); return;
                }
                if (Sys.ShutdownRequested)
                {
                    s.Send(Encoding.ASCII.GetBytes("\r\nThe BBS is down for maintenance. Please call back later.\r\n"));
                    Thread.Sleep(500); s.Close(); return;
                }
                var node = Sys.AllocateNode();
                if (node == null)
                {
                    s.Send(Encoding.ASCII.GetBytes($"\r\n{Cfg.BbsName}: all {Cfg.Nodes} nodes are busy. Please try again in a few minutes.\r\n"));
                    Thread.Sleep(1000); s.Close(); return;
                }
                // Each caller gets a dedicated thread (sessions are long-lived and blocking).
                var th = new Thread(() =>
                {
                    try
                    {
                        var term = new Terminal(s, telnet);
                        new Session(Sys, node, term, telnet ? "Telnet" : "Raw").Run();
                    }
                    catch (Exception ex) { Log.Error("Node" + node.Number, ex); }
                    finally
                    {
                        Sys.ReleaseNode(node);
                        perIp.AddOrUpdate(ip, 0, (k, v) => Math.Max(0, v - 1));
                        try { s.Close(); } catch { }
                        if (Sys.ShutdownRequested && Sys.Nodes.All(n => !n.InUse)) Stop();
                    }
                }) { IsBackground = true, Name = "node" + node.Number };
                th.Start();
                count = -1; // ownership passed
            }
            finally { if (count != -1) perIp.AddOrUpdate(ip, 0, (k, v) => Math.Max(0, v - 1)); }
        }

        // ------------------------------------------------------------------ mail processing
        DateTime lastPoll = DateTime.MinValue, lastQueue = DateTime.MinValue;
        void MailLoop()
        {
            while (!cts.IsCancellationRequested)
            {
                mailKick.WaitOne(60000);
                if (cts.IsCancellationRequested) break;
                try
                {
                    var gw = new MailGateway(Cfg, Sys.Users);
                    int imp = gw.ImportIMail();
                    if (imp > 0) Log.Info("IMail", $"Imported {imp} message(s) from {Cfg.IMailDir}");
                    int exp = gw.ExportOutbound(mailQueue);
                    if (exp > 0) Log.Info("Mail", $"Exported {exp} internet message(s) from the email area");
                    if (exp > 0 || DateTime.Now - lastQueue > TimeSpan.FromMinutes(1)) { mailQueue.ProcessQueue(false, Sys.Users); lastQueue = DateTime.Now; }
                }
                catch (Exception ex) { Log.Error("Mail", ex); }
                try
                {
                    var t = new Tosser(Cfg);
                    t.Toss();
                    t.Scan();
                }
                catch (Exception ex) { Log.Error("Toss", ex); }
                try
                {
                    // crash/immediate/direct mail goes out right away; normal mail on the poll interval (or events)
                    bool normal = Cfg.BinkpPollMinutes > 0 && DateTime.Now - lastPoll > TimeSpan.FromMinutes(Cfg.BinkpPollMinutes);
                    if (normal) lastPoll = DateTime.Now;
                    if (mailer != null && Cfg.Addresses.Count > 0) mailer.PollPending(normal);
                }
                catch (Exception ex) { Log.Error("Poll", ex); }
            }
        }

        // ------------------------------------------------------------------ events (Events\Events.Text[.n])
        void EventLoop()
        {
            while (!cts.IsCancellationRequested)
            {
                try { CheckEvents(); } catch (Exception ex) { Log.Error("Event", ex); }
                for (int i = 0; i < 30 && !cts.IsCancellationRequested; i++) Thread.Sleep(1000);
            }
        }
        void CheckEvents()
        {
            var file = Path.Combine(Cfg.EventsDir, "Events.Text");
            if (!File.Exists(file)) file = Path.Combine(Cfg.EventsDir, "Events.Text.1");
            if (!File.Exists(file)) return;
            var now = DateTime.Now; int m = now.Hour * 60 + now.Minute;
            foreach (var e in AdeptFiles.LoadEvents(file))
            {
                if (string.IsNullOrWhiteSpace(e.Command) && (e.Flags & BbsEvent.F_Shutdown) == 0) continue;
                if (!e.AppliesToday(now) || e.StartMin != m) continue;
                var key = e.Name + "|" + e.StartMin;
                if (eventsRun.TryGetValue(key, out var last) && last.Date == now.Date) continue;
                eventsRun[key] = now;
                Log.Info("Event", $"Starting event \"{e.Name}\" ({e.Command})");
                if (!string.IsNullOrWhiteSpace(e.Command)) RunEventCommand(e);
                if ((e.Flags & BbsEvent.F_Shutdown) != 0) { Log.Info("Event", "Event requests shutdown"); Sys.ShutdownRequested = true; if (Sys.Nodes.All(n => !n.InUse)) Stop(); }
            }
        }
        public void RunEventCommand(BbsEvent e) => RunCommand(e.Command, (e.Flags & BbsEvent.F_Wait) != 0);

        /// <summary>Internal commands start with '@' (also usable from the console): @POLL addr, @POLLALL, @TOSS, @SCAN, @MAIL, @NODELIST, @SENDMAIL, @PACK, @SHUTDOWN, @RELOAD.</summary>
        public void RunCommand(string cmd, bool wait)
        {
            cmd = cmd.Trim();
            if (cmd.StartsWith("@"))
            {
                var p = cmd.Substring(1).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                switch (p[0].ToUpperInvariant())
                {
                    case "POLL": if (p.Length > 1 && FtnAddress.TryParse(p[1], out var a)) { new Tosser(Cfg).Scan(); mailer.Poll(a); mailKick.Set(); } break;
                    case "POLLALL": new Tosser(Cfg).Scan(); mailer.PollPending(true); mailKick.Set(); break;
                    case "TOSS": new Tosser(Cfg).Toss(); break;
                    case "SCAN": new Tosser(Cfg).Scan(); break;
                    case "MAIL": { var t = new Tosser(Cfg); t.Toss(); t.Scan(); break; }
                    case "NODELIST": Nodelist.Compile(Cfg.NodelistDir, Nodelist.SourcesFromIni(Cfg.Ini), s => Log.Info("NL", s)); break;
                    case "SENDMAIL": mailQueue.ProcessQueue(true, Sys.Users); break;
                    case "PACK": Tools.Pack(Cfg, p.Skip(1).ToArray()); break;
                    case "RELOAD": Cfg.ReloadAreas(); Sys.ReloadLanguage(); Log.Info("AdeptX", "Areas, groups and Language.Text reloaded"); break;
                    case "SHUTDOWN": Sys.ShutdownRequested = true; if (Sys.Nodes.All(n => !n.InUse)) Stop(); break;
                    default: Log.Warn("Event", "Unknown internal command " + cmd); break;
                }
                return;
            }
            try
            {
                bool win = Environment.OSVersion.Platform == PlatformID.Win32NT;
                var psi = new ProcessStartInfo(win ? "cmd.exe" : "/bin/sh", win ? "/c " + cmd : "-c \"" + cmd.Replace("\"", "\\\"") + "\"")
                { WorkingDirectory = Cfg.Root, UseShellExecute = false, CreateNoWindow = true };
                psi.EnvironmentVariables["ADEPT"] = Cfg.Root;
                var pr = Process.Start(psi);
                if (wait) { pr.WaitForExit(); Log.Info("Event", $"\"{cmd}\" exited with {pr.ExitCode}"); }
            }
            catch (Exception ex) { Log.Error("Event", $"{cmd}: {ex.Message}"); }
        }

        // ------------------------------------------------------------------ console mode
        public static int RunConsole(AdeptConfig cfg)
        {
            var h = new Host(cfg);
            var done = new ManualResetEvent(false);
            h.Stopped += () => done.Set();
            Console.CancelKeyPress += (s, e) => { e.Cancel = true; h.Stop(); };
            h.Start();
            h.Sys.SysopPage += (node, reason) => { try { Console.Beep(); } catch { } };
            bool interactive = !Console.IsInputRedirected;
            if (interactive)
            {
                Console.WriteLine("Type HELP for console commands. Ctrl+C or QUIT shuts down.");
                new Thread(() =>
                {
                    while (!done.WaitOne(0))
                    {
                        string line;
                        try { line = Console.ReadLine(); } catch { break; }
                        if (line == null) break;
                        h.ConsoleCommand(line.Trim());
                    }
                }) { IsBackground = true }.Start();
            }
            done.WaitOne();
            Thread.Sleep(500);
            return 0;
        }

        void ConsoleCommand(string line)
        {
            if (line.Length == 0) return;
            var (k, v) = Str.SplitKey(line);
            switch (k.ToUpperInvariant())
            {
                case "HELP": case "?":
                    Console.WriteLine("WHO | STATUS | SEND <node> <text> | KICK <node> | POLL <addr> | POLLALL | TOSS | SCAN | NODELIST | SENDMAIL | RELOAD | QUIT");
                    break;
                case "WHO":
                    foreach (var n in Sys.Nodes) Console.WriteLine($"  Node {n.Number,2}: {(n.InUse ? $"{(n.UserName.Length > 0 ? n.UserName : "(login)"),-28} {n.Activity,-24} {n.Ip}" : "waiting")}");
                    break;
                case "STATUS":
                    Console.WriteLine($"  Up since {Sys.Started:yyyy-MM-dd HH:mm}; calls {Sys.TotalCalls}; users {Sys.Users.Count}; mail queue {mailQueue.Count}; nodes in use {Sys.Nodes.Count(n => n.InUse)}/{Sys.Nodes.Length}");
                    break;
                case "SEND":
                    { var (nn, txt) = Str.SplitKey(v); Sys.SendToNode(Str.ToInt(nn), $"*** Message from the sysop: {txt}"); break; }
                case "KICK":
                    { var n = Sys.Nodes.FirstOrDefault(x => x.Number == Str.ToInt(v)); try { n?.Session?.T?.Hangup(); } catch { } break; }
                case "QUIT": case "EXIT": case "SHUTDOWN": Stop(); break;
                default: ThreadPool.QueueUserWorkItem(_ => RunCommand("@" + line, true)); break;
            }
        }
    }

    public class AdeptService : ServiceBase
    {
        readonly string root; readonly int nodes; Host host;
        public AdeptService(string root, int nodes) { this.root = root; this.nodes = nodes; ServiceName = "AdeptXBBS"; CanStop = true; CanShutdown = true; }
        protected override void OnStart(string[] args)
        {
            var cfg = AdeptConfig.Load(root);
            if (nodes > 0) cfg.Nodes = nodes;
            Log.LogDir = cfg.LogDir; Log.Console_ = false;
            cfg.EnsureDirectories();
            host = new Host(cfg);
            host.Stopped += () => { if (host.Sys.ShutdownRequested) { ExitCode = 1; ThreadPool.QueueUserWorkItem(_ => Stop()); } };
            host.Start();
        }
        protected override void OnStop() { host?.Stop(); }
        protected override void OnShutdown() { host?.Stop(); }
    }

    public static class ServiceInstaller2
    {
        static int Sc(string args)
        {
            var p = Process.Start(new ProcessStartInfo("sc.exe", args) { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true });
            Console.WriteLine(p.StandardOutput.ReadToEnd().Trim());
            p.WaitForExit();
            return p.ExitCode;
        }
        public static int Install(string root, int nodes)
        {
            var exe = System.Reflection.Assembly.GetEntryAssembly().Location;
            var bin = $"\\\"{exe}\\\" /SERVICE /ROOT \\\"{root.TrimEnd('\\')}\\\"" + (nodes > 0 ? $" /NODES {nodes}" : "");
            int rc = Sc($"create AdeptXBBS binPath= \"{bin}\" start= auto DisplayName= \"AdeptXBBS for Windows\"");
            if (rc == 0)
            {
                Sc("description AdeptXBBS \"AdeptXBBS for Windows - BBS, telnet, binkp mailer, SMTP/POP3 (Lone Wolfe Software)\"");
                Sc("failure AdeptXBBS reset= 86400 actions= restart/5000/restart/30000/restart/60000");
                Sc("failureflag AdeptXBBS 1");   // restart after an event-driven shutdown (non-zero exit) too
                Console.WriteLine("Service installed. Start it with:  net start AdeptXBBS");
            }
            return rc;
        }
        public static int Uninstall() { Sc("stop AdeptXBBS"); return Sc("delete AdeptXBBS"); }
    }
}
