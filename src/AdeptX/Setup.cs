// AdeptXBBS for Windows - (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software.
// /SETUP: create the AdeptXBBS directory tree and default control files (never overwrites).
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using AdeptX.Config;
using AdeptX.Util;

namespace AdeptX.Server
{
    public static class Setup
    {
        public static void Run(string root, int nodes)
        {
            Directory.CreateDirectory(root);
            var asm = Assembly.GetExecutingAssembly();
            int created = 0, kept = 0;
            foreach (var res in asm.GetManifestResourceNames().Where(r => r.StartsWith("defaults/")))
            {
                var rel = res.Substring("defaults/".Length).Replace('\\', '/');
                var dest = Path.Combine(new[] { root }.Concat(rel.Split('/')).ToArray());
                if (File.Exists(dest)) { kept++; continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                using (var s = asm.GetManifestResourceStream(res))
                using (var f = File.Create(dest)) s.CopyTo(f);
                created++;
            }
            var cfg = AdeptConfig.Load(root);
            if (nodes > 0) cfg.Nodes = nodes;
            cfg.EnsureDirectories();
            foreach (var a in cfg.FileAreas)
            {
                try { var d = PathFix.Resolve(root, a.DlPath); if (!string.IsNullOrEmpty(d)) Directory.CreateDirectory(d); } catch { }
                try { var d = PathFix.Resolve(root, a.UlPath); if (!string.IsNullOrEmpty(d)) Directory.CreateDirectory(d); } catch { }
            }
            Console.WriteLine(Version.Banner);
            Console.WriteLine($"Setup complete in {root}: {created} file(s) created, {kept} existing file(s) left untouched.");
            Console.WriteLine();
            Console.WriteLine("Next steps:");
            Console.WriteLine("  1. Edit AdeptX.ini (BBS name, sysop name, internet domain, smarthost).");
            Console.WriteLine("  2. Put your FidoNet address(es) in System\\Addresses and links in Mailer\\Links.Ctl.");
            Console.WriteLine("  3. Start AdeptX and telnet to it; the first user to sign up becomes the sysop");
            Console.WriteLine("     (or: AdeptX USER ADD \"Your Name\" password 100).");
        }
    }
}
