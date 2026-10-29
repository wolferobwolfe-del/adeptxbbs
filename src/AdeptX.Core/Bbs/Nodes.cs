// AdeptXBBS for Windows - (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software.
// Node table, who's online, internode messages and chat channels (replaces OS/2 CServer.exe).
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AdeptX.Config;
using AdeptX.Data;
using AdeptX.Text;
using AdeptX.Util;

namespace AdeptX.Bbs
{
    public class NodeInfo
    {
        public int Number;
        public Session Session;
        public string UserName = "", Location = "", Activity = "Waiting for call", Ip = "", Connection = "";
        public DateTime Since = DateTime.Now;
        public bool Available = true;
        public bool InUse => Session != null;
        public string ChatChannel;
        public readonly ConcurrentQueue<string> Inbox = new ConcurrentQueue<string>();
        public string LastUser = "";
    }

    /// <summary>Shared state for the whole BBS (one per server process).</summary>
    public class BbsSystem
    {
        public readonly AdeptConfig Cfg;
        public readonly UserBase Users;
        public readonly FileBase Files;
        public LanguageText Lang;
        public readonly NodeInfo[] Nodes;
        public readonly object CallLock = new object();
        public uint TotalCalls;
        public DateTime Started = DateTime.Now;
        public volatile bool ShutdownRequested;
        public event Action<int, string> SysopPage;       // node, reason
        public Action RequestMailScan;                    // set by the host: export new echo/net/email soon
        public readonly ConcurrentDictionary<string, DateTime> RecentCallers = new ConcurrentDictionary<string, DateTime>();
        readonly string callersFile;

        public BbsSystem(AdeptConfig cfg)
        {
            Cfg = cfg;
            Users = new UserBase(cfg.Root, cfg.PackedStructs);
            Files = new FileBase(cfg);
            ReloadLanguage();
            Nodes = Enumerable.Range(1, cfg.Nodes).Select(n => new NodeInfo { Number = n }).ToArray();
            callersFile = Path.Combine(cfg.SystemDir, "AdeptX.Calls");
            try { if (File.Exists(callersFile)) TotalCalls = uint.Parse(File.ReadAllText(callersFile).Trim()); } catch { }
        }

        public void ReloadLanguage()
        {
            Lang = LanguageText.Load(Path.Combine(Cfg.SystemDir, "Language.Text"));
            if (Lang.Count > 0) Log.Info("BBS", $"Language.Text: {Lang.Count} prompts loaded");
        }

        public NodeInfo AllocateNode()
        {
            lock (CallLock)
            {
                var n = Nodes.FirstOrDefault(x => !x.InUse);
                if (n != null) { n.Session = Session.Placeholder; n.Since = DateTime.Now; }
                return n;
            }
        }
        public void ReleaseNode(NodeInfo n)
        {
            lock (CallLock)
            {
                if (n.UserName.Length > 0) n.LastUser = n.UserName;
                n.Session = null; n.UserName = ""; n.Activity = "Waiting for call"; n.Ip = ""; n.ChatChannel = null; n.Since = DateTime.Now;
                while (n.Inbox.TryDequeue(out _)) { }
            }
        }
        public uint CountCall()
        {
            lock (CallLock)
            {
                TotalCalls++;
                try { File.WriteAllText(callersFile, TotalCalls.ToString()); } catch { }
                return TotalCalls;
            }
        }
        public bool IsOnline(string name, int exceptNode = 0) => Nodes.Any(n => n.Number != exceptNode && n.InUse && Str.Eq(n.UserName, name));

        public void SendToNode(int node, string text)
        {
            var n = Nodes.FirstOrDefault(x => x.Number == node);
            n?.Inbox.Enqueue(text);
        }
        public void Broadcast(string channel, int fromNode, string text)
        {
            foreach (var n in Nodes.Where(x => x.InUse && x.Number != fromNode && Str.Eq(x.ChatChannel, channel)))
                n.Inbox.Enqueue(text);
        }
        public IEnumerable<string> Channels() => Nodes.Where(n => n.InUse && n.ChatChannel != null).Select(n => n.ChatChannel).Distinct(StringComparer.OrdinalIgnoreCase);
        public void PageSysop(int node, string reason) { Log.Info("Page", $"Node {node} pages the sysop: {reason}"); SysopPage?.Invoke(node, reason); }

        /// <summary>Append to LogFiles\Callers.Log (Adept-style daily callers list).</summary>
        public void LogCaller(int node, string name, string ip)
        {
            try { File.AppendAllText(Path.Combine(Cfg.LogDir, "Callers.Log"), $"{DateTime.Now:yyyy-MM-dd HH:mm} Node {node,-2} {name,-30} {ip}\r\n"); } catch { }
            RecentCallers[name] = DateTime.Now;
        }
    }
}
