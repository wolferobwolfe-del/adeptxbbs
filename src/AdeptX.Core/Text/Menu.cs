// AdeptXBBS for Windows - (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software.
// .Menu parser: AdeptXBBS 1.09+ BEGINMENU/BEGINMENUITEM format and the 1.07 comma format.
using System;
using System.Collections.Generic;
using System.IO;
using AdeptX.Util;

namespace AdeptX.Text
{
    public class MenuItem
    {
        public string Key = "", Display = "", Data = "", Location = "", Gender = "";
        public int Command, Color, MinAge, MaxAge, Group = -1, PortFlags;
        public uint MinSec1, MaxSec1, MinSec2, MaxSec2, Flags1, Flags2;
        public int StartTime = -1, EndTime = -1, MinOnline, MaxOnline, MinCalls, MaxCalls, MinPosts, MaxPosts, MinUploads, MaxUploads, MinDownloads, MaxDownloads;
        public override string ToString() => $"{Key},{Command},{Display},{Data}";
    }

    public class Menu
    {
        public const int F_QuoteEvery = 1, F_QuoteOnce = 2, F_FirstOnEnter = 4, F_BothFileAndItems = 8;
        public string Name = "", Prompt = "", DisplayFile = "", Location = "";
        public int PromptColor, Flags;
        public List<MenuItem> Items = new List<MenuItem>();

        static int Time(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return -1;
            s = s.Trim();
            if (s.Contains(":")) { var p = s.Split(':'); return Str.ToInt(p[0]) * 60 + Str.ToInt(p[1]); }
            int v = Str.ToInt(s, -1);
            return v < 0 ? -1 : (v >= 100 ? (v / 100) * 60 + v % 100 : v * 60);
        }

        public static Menu Load(string path)
        {
            var lines = File.ReadAllLines(path, Cp437.Enc);
            var m = new Menu { Name = Path.GetFileNameWithoutExtension(path) };
            int first = 0;
            while (first < lines.Length && (lines[first].Trim().Length == 0 || lines[first].TrimStart().StartsWith(";"))) first++;
            if (first < lines.Length && Str.Eq(lines[first].Trim(), "BEGINMENU")) ParseNew(m, lines, first + 1);
            else ParseOld(m, lines, first);
            return m;
        }

        static void ParseNew(Menu m, string[] lines, int start)
        {
            MenuItem it = null;
            for (int i = start; i < lines.Length; i++)
            {
                var line = lines[i];
                var t = line.Trim();
                if (t.Length == 0 || t.StartsWith(";")) continue;
                var (k, v) = Str.SplitKey(t);
                switch (k.ToUpperInvariant())
                {
                    case "ENDMENU": return;
                    case "BEGINMENUITEM": it = new MenuItem(); continue;
                    case "ENDMENUITEM": if (it != null) m.Items.Add(it); it = null; continue;
                    case "MENUCOMMENT": continue;
                }
                if (it == null)
                {
                    switch (k.ToUpperInvariant())
                    {
                        case "PROMPT": m.Prompt = RawValue(line, k); break;
                        case "PROMPTCOLOR": m.PromptColor = Str.ToInt(v); break;
                        case "DISPLAYFILE": m.DisplayFile = v; break;
                        case "MENULOCATION": m.Location = v; break;
                        case "MENUFLAGS": m.Flags = Str.ToInt(v); break;
                    }
                    continue;
                }
                switch (k.ToUpperInvariant())
                {
                    case "KEY": it.Key = v; break;
                    case "MENUCOMMAND": it.Command = Str.ToInt(v); break;
                    case "DISPLAYSTRING": it.Display = RawValue(line, k); break;
                    case "DISPLAYCOLOR": it.Color = Str.ToInt(v); break;
                    case "DATAOPTION": it.Data = v; break;
                    case "MINAGE": it.MinAge = Str.ToInt(v); break;
                    case "MAXAGE": it.MaxAge = Str.ToInt(v); break;
                    case "MINSEC1": it.MinSec1 = Str.ToUInt(v); break;
                    case "MAXSEC1": it.MaxSec1 = Str.ToUInt(v); break;
                    case "MINSEC2": it.MinSec2 = Str.ToUInt(v); break;
                    case "MAXSEC2": it.MaxSec2 = Str.ToUInt(v); break;
                    case "FLAGS1": it.Flags1 = Str.ToUInt(v); break;
                    case "FLAGS2": it.Flags2 = Str.ToUInt(v); break;
                    case "STARTTIME": it.StartTime = Time(v); break;
                    case "ENDTIME": it.EndTime = Time(v); break;
                    case "MINONLINETIME": it.MinOnline = Str.ToInt(v); break;
                    case "MAXONLINETIME": it.MaxOnline = Str.ToInt(v); break;
                    case "MINCALLS": it.MinCalls = Str.ToInt(v); break;
                    case "MAXCALLS": it.MaxCalls = Str.ToInt(v); break;
                    case "MINPOSTS": it.MinPosts = Str.ToInt(v); break;
                    case "MAXPOSTS": it.MaxPosts = Str.ToInt(v); break;
                    case "MINUPLOADS": it.MinUploads = Str.ToInt(v); break;
                    case "MAXUPLOADS": it.MaxUploads = Str.ToInt(v); break;
                    case "MINDOWNLOADS": it.MinDownloads = Str.ToInt(v); break;
                    case "MAXDOWNLOADS": it.MaxDownloads = Str.ToInt(v); break;
                    case "GROUP": it.Group = Str.ToInt(v, -1); break;
                    case "PORTFLAGS": it.PortFlags = Str.ToInt(v); break;
                    case "GENDER": it.Gender = v; break;
                    case "LOCATION": it.Location = v; break;
                }
            }
        }

        /// <summary>Value after the keyword, keeping significant leading/trailing spaces minus the separator run.</summary>
        static string RawValue(string line, string key)
        {
            int i = line.IndexOf(key, StringComparison.OrdinalIgnoreCase);
            var rest = line.Substring(i + key.Length);
            int j = 0; while (j < rest.Length && (rest[j] == ' ' || rest[j] == '\t')) j++;
            return rest.Substring(j).TrimEnd('\r', '\n');
        }

        static void ParseOld(Menu m, string[] lines, int start)
        {
            if (start >= lines.Length) return;
            // header: PromptText,Color,MenuFilename,MenuLocation,Flags
            var h = lines[start].Split(',');
            m.Prompt = h.Length > 0 ? h[0] : "";
            m.PromptColor = h.Length > 1 ? Str.ToInt(h[1]) : 0;
            m.DisplayFile = h.Length > 2 ? h[2].Trim() : "";
            m.Location = h.Length > 3 ? h[3].Trim() : "";
            m.Flags = h.Length > 4 ? Str.ToInt(h[4]) : 0;
            for (int i = start + 1; i < lines.Length; i++)
            {
                var t = lines[i].TrimEnd();
                if (t.Trim().Length == 0 || t.TrimStart().StartsWith(";")) continue;
                var f = t.Split(',');
                string F(int n) => n < f.Length ? f[n] : "";
                var it = new MenuItem
                {
                    Key = F(0).Trim(), Command = Str.ToInt(F(1)), Display = F(2).TrimEnd(), Data = F(3).Trim(), Color = Str.ToInt(F(4)),
                    MinAge = Str.ToInt(F(5)), MaxAge = Str.ToInt(F(6)), MinSec1 = Str.ToUInt(F(7)), MinSec2 = Str.ToUInt(F(8)),
                    Flags1 = Str.ToUInt(F(9)), Flags2 = Str.ToUInt(F(10)), StartTime = Time(F(11)), EndTime = Time(F(12)), Gender = F(13).Trim(),
                    MinOnline = Str.ToInt(F(16)), MaxOnline = Str.ToInt(F(17)), MinCalls = Str.ToInt(F(18)), MaxCalls = Str.ToInt(F(19)),
                    MinPosts = Str.ToInt(F(20)), MaxPosts = Str.ToInt(F(21)), MinUploads = Str.ToInt(F(22)), MaxUploads = Str.ToInt(F(23)),
                    MinDownloads = Str.ToInt(F(24)), MaxDownloads = Str.ToInt(F(25)), Group = F(26).Trim().Length > 0 ? Str.ToInt(F(26), -1) : -1,
                    PortFlags = Str.ToInt(F(27))
                };
                if (it.Key.Length == 0 && F(0).Length > 0) it.Key = " ";
                m.Items.Add(it);
            }
        }
    }
}
