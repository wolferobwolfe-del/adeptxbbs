// AdeptXBBS for Windows - (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software.
// File areas: listing, searching, new files, archive view, download batch, upload, protocols.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using AdeptX.Config;
using AdeptX.Data;
using AdeptX.Util;

namespace AdeptX.Bbs
{
    public partial class Session
    {
        bool SwitchFileArea(string data, bool announce)
        {
            var a = int.TryParse(data, out int num) ? Cfg.FileArea(num) : Cfg.FileArea(data);
            if (a == null || !CanRead(a)) { WL($"\r\nFile area \"{data}\" is not available."); return false; }
            if (!CheckAreaPassword(a)) return false;
            FileArea = a;
            if (announce) WL($"\r\nNow in file area {a.Number}: {a.Name}");
            return true;
        }
        void SelectFileArea()
        {
            var list = Cfg.FileAreas.Where(CanRead).ToList();
            if (list.Count == 0) { WL("\r\nNo file areas available."); return; }
            ShowText($"FileAreas{U.Sec1}");
            if (!ShowText("FileAreas"))
            {
                T.ResetMore();
                WL(C("\x1b[0;1;36m") + "\r\n  #    Area                      Files  Description" + C("\x1b[0m"));
                foreach (var a in list)
                {
                    int cnt = 0; try { cnt = Sys.Files.InArea(a).Count; } catch { }
                    WL($"{(a == FileArea ? C("\x1b[1;33m") + ">" : " ")}{C("\x1b[1;37m")}{a.Number,4} {C("\x1b[0;33m")}{Str.PadR(a.Name, 25)} {C("\x1b[0;37m")}{cnt,5}  {C("\x1b[0;36m")}{Str.Trunc(a.Descr, 38)}{C("\x1b[0m")}");
                    if (T.Aborted) break;
                }
                T.ResetMore();
            }
            var s = Ask(PS(1440, "\r\nFile area number or name (Enter=current): "), 30);
            if (s.Length > 0) SwitchFileArea(s, true);
        }
        void StepFileArea(int dir)
        {
            var list = Cfg.FileAreas.Where(CanRead).ToList();
            if (list.Count == 0) return;
            int i = FileArea == null ? 0 : list.IndexOf(FileArea);
            i = ((i + (dir < 0 ? -1 : 1)) % list.Count + list.Count) % list.Count;
            FileArea = list[i];
            WL($"\r\nNow in file area {FileArea.Number}: {FileArea.Name}");
        }

        /// <summary>List files. mode 77 = newest first, 78 = A-Z. Returns false if user aborted.</summary>
        bool ListFiles(FileArea a, string search, DateTime since, int mode)
        {
            if (a == null) { SelectFileArea(); a = FileArea; if (a == null) return false; }
            if (!CanRead(a)) return true;
            var files = Sys.Files.InArea(a).Where(f => !a.Is(FileAreaFlags.CantList) || f.Uploader.Length == 0).ToList();
            if (!string.IsNullOrEmpty(search))
                files = files.Where(f => f.Name.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0 || f.Description.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0 || (search.Contains("*") || search.Contains("?")) && Str.WildMatch(search, f.Name)).ToList();
            if (since > DateTime.MinValue) files = files.Where(f => f.Date >= since.Date).ToList();
            files = mode == 77 ? files.OrderByDescending(f => f.Date).ToList() : mode == 78 ? files.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList() : files;
            if (files.Count == 0) { if (string.IsNullOrEmpty(search) && since == DateTime.MinValue) WL($"\r\nNo files in {a.Name}."); return true; }
            T.ResetMore();
            WL($"\r\n{C("\x1b[0;44;1;37m")} {Str.PadR(a.Name, 50)} {files.Count} file(s) {C("\x1b[K\x1b[0m")}");
            foreach (var f in files)
            {
                var desc = (f.Description ?? "").Replace("\r\n", "\n").Split('\n');
                WL($"{C("\x1b[1;33m")}{Str.PadR(f.Name, 16)} {C("\x1b[0;32m")}{SizeStr(f.Size),7} {C("\x1b[0;36m")}{f.Date:MM/dd/yy} {C("\x1b[0;37m")}{Str.Trunc(desc[0], Math.Max(10, T.Width - 36))}");
                foreach (var d in desc.Skip(1)) WL($"{new string(' ', 34)}{C("\x1b[0;37m")}{Str.Trunc(d, Math.Max(10, T.Width - 36))}");
                if (T.Aborted) { T.ResetMore(); return false; }
            }
            W(C("\x1b[0m"));
            T.ResetMore();
            if (since > DateTime.MinValue) { U.LastListedNewFiles = UnixTime.Now; }
            var s = Ask("\r\nFile(s) to tag for download (Enter=none): ", 70).Trim();
            if (s.Length > 0) TagFiles(s, a);
            return true;
        }
        static string SizeStr(long b) => b < 1024 ? b + "b" : b < 1024 * 1024 ? (b / 1024) + "k" : (b / 1048576.0).ToString("0.0") + "M";

        void NewFilesAll(DateTime since)
        {
            int total = 0;
            foreach (var a in Cfg.FileAreas.Where(x => CanRead(x) && !x.Is(FileAreaFlags.NoSearch)))
            {
                var n = Sys.Files.InArea(a).Count(f => f.Date >= since.Date);
                if (n == 0) continue;
                total += n;
                if (!ListFiles(a, null, since, 77)) break;
            }
            if (total == 0) WL($"\r\nNo new files since {since:MM/dd/yyyy}.");
            U.LastListedNewFiles = UnixTime.Now;
        }

        IEnumerable<(FileArea a, FileEntry f)> FindFiles(string spec, FileArea prefer)
        {
            var areas = new List<FileArea>();
            if (prefer != null) areas.Add(prefer);
            areas.AddRange(Cfg.FileAreas.Where(x => x != prefer && CanRead(x) && !x.Is(FileAreaFlags.NoSearch)));
            foreach (var a in areas.Where(CanRead))
                foreach (var f in Sys.Files.InArea(a))
                    if (Str.WildMatch(spec, f.Name)) yield return (a, f);
        }

        void TagFiles(string specs, FileArea prefer)
        {
            foreach (var spec in specs.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var found = FindFiles(spec, prefer).Take(50).ToList();
                if (found.Count == 0) { WL($"  {spec}: not found"); continue; }
                foreach (var (a, f) in found)
                {
                    if (a.Is(FileAreaFlags.NoDown) || (a.Is(FileAreaFlags.CantDl) && f.Uploader.Length > 0 && !AreaSysop(a))) { WL($"  {f.Name}: not downloadable"); continue; }
                    if (DownloadBatch.Any(x => Str.Eq(x.FullPath, f.FullPath))) continue;
                    if (!File.Exists(f.FullPath)) { WL($"  {f.Name}: file is offline"); continue; }
                    DownloadBatch.Add(f);
                    WL($"  {f.Name} ({SizeStr(f.Size)}) tagged");
                }
            }
        }

        void EditBatch()
        {
            while (true)
            {
                WL($"\r\nDownload batch: {DownloadBatch.Count} file(s), {SizeStr(DownloadBatch.Sum(f => (long)f.Size))}");
                for (int i = 0; i < DownloadBatch.Count; i++) WL($" {i + 1,2}. {DownloadBatch[i].Name} ({SizeStr(DownloadBatch[i].Size)})");
                var s = Ask("[A]dd [R]emove [C]lear [D]ownload, Enter=done: ", 1, InputFlags.Upper);
                if (s == "A") { var t = Ask("Filename(s): ", 70); if (t.Length > 0) TagFiles(t, FileArea); }
                else if (s == "R") { int n = Str.ToInt(Ask("Remove #: ", 3, InputFlags.Numeric)) - 1; if (n >= 0 && n < DownloadBatch.Count) DownloadBatch.RemoveAt(n); }
                else if (s == "C") DownloadBatch.Clear();
                else if (s == "D") { Download(""); return; }
                else return;
            }
        }

        char ChooseProtocol(bool upload)
        {
            var ext = Cfg.Ini.Section("Protocols").Where(kv => kv.Key.Length == 1).ToList();
            char cur = U.Protocol == 0 ? 'Y' : char.ToUpperInvariant(U.Protocol);
            WL($"\r\n{C("\x1b[1;36m")}Protocols:{C("\x1b[0m")}  [X] XModem-CRC  [1] XModem-1K  [Y] YModem batch  [G] YModem-G" + string.Concat(ext.Select(e => $"  [{e.Key.ToUpperInvariant()}] {e.Value.Split('|')[0].Trim()}")));
            var s = Ask($"Protocol [{cur}] (Q=quit): ", 1, InputFlags.Upper);
            if (s == "Q") return '\0';
            var p = s.Length == 0 ? cur : s[0];
            if ("X1YG".IndexOf(p) < 0 && !ext.Any(e => Str.Eq(e.Key, p.ToString()))) { WL("Unknown protocol."); return '\0'; }
            return p;
        }

        void Download(string spec)
        {
            Node.Activity = "Downloading";
            if (spec == null) { var s = Ask(PS(1441, "\r\nFile(s) to download (wildcards ok): "), 70).Trim(); if (s.Length > 0) TagFiles(s, FileArea); }
            else if (spec.Length > 0)
            {
                var abs = PathFix.Resolve(Cfg.Root, spec);
                if (File.Exists(abs)) DownloadBatch.Add(new FileEntry { Index = -1, Name = Path.GetFileName(abs), Dir = Path.GetDirectoryName(abs), Size = (uint)new FileInfo(abs).Length });
                else TagFiles(spec, FileArea);
            }
            if (DownloadBatch.Count == 0) return;
            long bytes = DownloadBatch.Sum(f => (long)f.Size);
            long leftK = U.DlKPerDay == 0 ? long.MaxValue : (long)U.DlKPerDay - U.DlKToday;
            if (!IsSysop && bytes / 1024 > leftK) { WL($"\r\nThat exceeds your daily download limit ({leftK}k left)."); return; }
            int estMin = (int)(bytes / (100 * 1024 * 60)) + 1;
            WL($"\r\n{DownloadBatch.Count} file(s), {SizeStr(bytes)}.");
            ShowText("Download");
            var p = ChooseProtocol(false);
            if (p == '\0') return;
            if ((p == 'X' || p == '1') && DownloadBatch.Count > 1) { WL("XModem sends one file at a time; only the first file will be sent."); }
            U.Protocol = p;
            WL($"Start your {ProtocolName(p)} download now. Press Ctrl-X a few times to cancel.");
            System.Threading.Thread.Sleep(500);
            var sent = new List<FileEntry>();
            bool ok;
            var xy = new XYModem(T);
            var savedIdle = T.IdleSeconds;
            try
            {
                switch (p)
                {
                    case 'X': case '1':
                        ok = xy.XSend(DownloadBatch[0].FullPath, p == '1'); if (ok) sent.Add(DownloadBatch[0]); break;
                    case 'Y': case 'G':
                        ok = xy.YSend(DownloadBatch.Select(f => f.FullPath).ToList(), (f, good) => { if (good) sent.Add(DownloadBatch.First(x => x.FullPath == f)); }); break;
                    default:
                        ok = ExternalProtocol(p, false, DownloadBatch.Select(f => f.FullPath).ToList(), null);
                        if (ok) sent.AddRange(DownloadBatch);
                        break;
                }
            }
            finally { T.IdleSeconds = savedIdle; T.PurgeInput(); }
            foreach (var f in sent)
            {
                U.DlNum++; U.DlK += f.Size / 1024; U.DlKToday += f.Size / 1024;
                Sys.Files.CountDownload(f);
                DownloadBatch.Remove(f);
            }
            Sys.Users.Save(U);
            WL(ok ? $"\r\n{C("\x1b[1;32m")}Transfer complete: {sent.Count} file(s).{C("\x1b[0m")}" : $"\r\n{C("\x1b[1;31m")}Transfer failed: {xy.Error}{C("\x1b[0m")} ({sent.Count} file(s) sent)");
            L($"Download {(ok ? "OK" : "failed")}: {string.Join(", ", sent.Select(f => f.Name))}");
        }

        void Upload(string fixedName)
        {
            Node.Activity = "Uploading";
            var a = FileArea;
            if (a == null || !CanUpload(a)) { var ul = Cfg.FileAreas.FirstOrDefault(CanUpload); if (ul == null) { WL("\r\nUploads are not accepted here."); return; } a = ul; }
            var dir = PathFix.Resolve(Cfg.Root, string.IsNullOrEmpty(a.UlPath) ? a.DlPath : a.UlPath);
            if (string.IsNullOrEmpty(dir)) { WL("This area has no upload directory."); return; }
            Directory.CreateDirectory(dir);
            ShowText("Upload");
            WL($"\r\nUploading to {a.Name}.");
            var p = ChooseProtocol(true);
            if (p == '\0') return;
            var tmp = Path.Combine(Cfg.TempDir, $"UL{Node.Number}_{DateTime.Now.Ticks}");
            Directory.CreateDirectory(tmp);
            var got = new List<string>();
            var xy = new XYModem(T);
            try
            {
                if (p == 'X' || p == '1')
                {
                    var name = fixedName ?? Ask("Filename: ", 64, InputFlags.FileName).Trim();
                    if (name.Length == 0) return;
                    WL("Start your XModem upload now.");
                    var path = Path.Combine(tmp, Path.GetFileName(name));
                    if (xy.XReceive(path)) got.Add(path);
                }
                else if (p == 'Y' || p == 'G')
                {
                    WL("Start your YModem upload now.");
                    got.AddRange(xy.YReceive(tmp, p == 'G', 0));
                }
                else ExternalProtocol(p, true, null, tmp);
                if (Directory.Exists(tmp)) foreach (var f in Directory.GetFiles(tmp)) if (!got.Contains(f)) got.Add(f);
            }
            finally { T.PurgeInput(); }
            if (got.Count == 0) { WL($"\r\nNothing received. {xy.Error}"); try { Directory.Delete(tmp, true); } catch { } return; }
            foreach (var f in got)
            {
                var name = Path.GetFileName(f);
                var dest = Path.Combine(dir, name);
                if (File.Exists(dest)) { WL($"{name} already exists here - discarded."); File.Delete(f); continue; }
                File.Move(f, dest);
                WL($"\r\nReceived {name} ({SizeStr(new FileInfo(dest).Length)}).");
                string desc = "";
                try
                {
                    if (dest.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                        using (var z = ZipFile.OpenRead(dest))
                        {
                            var diz = z.Entries.FirstOrDefault(e => Str.Eq(e.Name, "FILE_ID.DIZ"));
                            if (diz != null) using (var r = new StreamReader(diz.Open(), Cp437.Enc)) desc = r.ReadToEnd().Trim();
                        }
                }
                catch (InvalidDataException) { WL("Warning: that ZIP file appears to be damaged."); }
                if (desc.Length == 0) desc = Ask("Description: ", 60);
                else WL("Using the FILE_ID.DIZ description.");
                Sys.Files.Add(a, dest, U.Name, desc);
                U.UlNum++; U.UlK += (uint)(new FileInfo(dest).Length / 1024); U.UlKToday += (uint)(new FileInfo(dest).Length / 1024);
                L($"Upload {name} to {a.Name}");
            }
            Sys.Users.Save(U);
            try { Directory.Delete(tmp, true); } catch { }
            WL($"{C("\x1b[1;32m")}Thanks for the upload!{C("\x1b[0m")}");
        }

        /// <summary>[Protocols] Z=Name|send command|receive command, using {H0} socket handle, {FILES}, {DIR}, {LN}.</summary>
        bool ExternalProtocol(char key, bool receive, List<string> files, string dir)
        {
            var def = Cfg.Ini.Get("Protocols", key.ToString(), "");
            var p = def.Split('|');
            if (p.Length < 3) { WL("That protocol is not configured."); return false; }
            var cmd = (receive ? p[2] : p[1]).Trim()
                .Replace("{FILES}", files == null ? "" : string.Join(" ", files.Select(f => "\"" + f + "\"")))
                .Replace("{DIR}", dir ?? "").Replace("{LN}", Node.Number.ToString()).Replace("{H0}", T.Sock.Handle.ToInt64().ToString());
            return RunExternal(cmd, dir ?? Cfg.Root, inheritSocket: true) == 0;
        }

        void ViewArchive()
        {
            var name = Ask("\r\nArchive to view: ", 64).Trim();
            if (name.Length == 0) return;
            var f = FindFiles(name, FileArea).FirstOrDefault();
            if (f.f == null) { WL("Not found."); return; }
            try
            {
                using (var z = ZipFile.OpenRead(f.f.FullPath))
                {
                    T.ResetMore();
                    WL($"\r\n{f.f.Name}:\r\n     Size  Date        Name");
                    foreach (var e in z.Entries) { WL($"{e.Length,9}  {e.LastWriteTime:MM/dd/yyyy}  {e.FullName}"); if (T.Aborted) break; }
                    T.ResetMore();
                }
            }
            catch { WL("Only ZIP archives can be viewed."); }
        }
    }
}
