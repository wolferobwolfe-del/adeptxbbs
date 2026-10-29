// AdeptXBBS for Windows - (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software.
// Language.Text prompt engine: "#nnn" entries with [Str][Log][Loc][Ans][Asc][Cvt][Mta][Clr][8bt]... line codes.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AdeptX.Util;

namespace AdeptX.Text
{
    public interface ITextContext
    {
        bool Ansi { get; }
        bool Color { get; }
        bool HighAscii { get; }
        bool Expert { get; }
        bool Twit { get; }
        bool Novice { get; }
        /// <summary>Returns the expansion for meta code "xx" (without the brace), or null if unknown.</summary>
        string Meta(string code);
        void LogLine(string text);
    }

    public class LanguageText
    {
        readonly Dictionary<int, List<string>> entries = new Dictionary<int, List<string>>();
        public string FileName { get; private set; }

        public static LanguageText Load(params string[] files)
        {
            var lt = new LanguageText();
            foreach (var f in files)
            {
                if (f == null || !File.Exists(f)) continue;
                lt.FileName ??= f;
                lt.Merge(File.ReadAllLines(f, Cp437.Enc), overwrite: false);
            }
            return lt;
        }
        /// <summary>Add entries; earlier files win unless overwrite (so the sysop's Language.Text overrides built-in defaults).</summary>
        public void Merge(IEnumerable<string> lines, bool overwrite)
        {
            int cur = -1; List<string> body = null;
            void Flush() { if (cur >= 0 && (overwrite || !entries.ContainsKey(cur))) entries[cur] = body; }
            foreach (var raw in lines)
            {
                var l = raw.TrimEnd('\r', '\n');
                if (l.StartsWith("#") && l.Length > 1 && char.IsDigit(l[1]))
                {
                    Flush();
                    int i = 1; while (i < l.Length && char.IsDigit(l[i])) i++;
                    cur = int.Parse(l.Substring(1, i - 1)); body = new List<string>();
                    continue;
                }
                if (cur >= 0) body.Add(l);
            }
            Flush();
        }
        public bool Has(int n) => entries.ContainsKey(n);
        public int Count => entries.Count;

        /// <summary>Raw (untranslated) lines of an entry — used for option lists like #20, #505, #900.</summary>
        public List<string> RawLines(int n) => entries.TryGetValue(n, out var l) ? l : new List<string>();

        /// <summary>Hot-key letter string from entries like #900 "[Str]YN^[PQTVCE".</summary>
        public string Keys(int n, string def)
        {
            foreach (var l in RawLines(n))
            {
                var s = StripTags(l, out _);
                if (s.Length > 0) return Str.ConvertLiterals(s.TrimEnd(';'));
            }
            return def;
        }

        static readonly string[] Known = { "Str", "Log", "Loc", "Ans", "Asc", "Run", "Fil", "Cmd", "Clr", "Pse", "8bt", "Cls", "Exp", "Twt", "Nov", "Hlp", "Mnu", "Mta", "Cvt", "Rem", "Slg", "Sts", "Wav" };
        static string StripTags(string line, out HashSet<string> tags)
        {
            tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int i = 0;
            while (i + 4 < line.Length + 1 && i < line.Length && line[i] == '[' && i + 4 < line.Length && line[i + 4] == ']')
            {
                var t = line.Substring(i + 1, 3);
                if (!Known.Any(k => Str.Eq(k, t))) break;
                tags.Add(t); i += 5;
            }
            return line.Substring(i);
        }

        /// <summary>
        /// Render entry n for this user. Returns the text to send (may be empty). [Pse] produces "\x00P", [Cls] "\x00C"
        /// markers the terminal layer interprets.
        /// </summary>
        public string Render(int n, ITextContext ctx, string fallback, params object[] args)
        {
            if (!entries.TryGetValue(n, out var lines) || lines.Count == 0)
                return fallback == null ? "" : Expand(fallback, ctx, true, true, args);
            var sb = new StringBuilder();
            bool any = false;
            foreach (var line in lines)
            {
                var text = StripTags(line, out var tags);
                if (tags.Count == 0 && text.Length == 0) continue;
                if (tags.Contains("Ans") && !(ctx?.Ansi ?? false)) continue;
                if (tags.Contains("Asc") && (ctx?.Ansi ?? false)) continue;
                if (tags.Contains("Clr") && !(ctx?.Color ?? false)) continue;
                if (tags.Contains("8bt") && !(ctx?.HighAscii ?? false)) continue;
                if (tags.Contains("Exp") && !(ctx?.Expert ?? false)) continue;
                if (tags.Contains("Twt") && !(ctx?.Twit ?? false)) continue;
                if (tags.Contains("Nov") && !(ctx?.Novice ?? false)) continue;
                if (tags.Contains("Loc") || tags.Contains("Wav") || tags.Contains("Run") || tags.Contains("Cmd") || tags.Contains("Hlp") || tags.Contains("Mnu") || tags.Contains("Fil")) continue;
                if (tags.Contains("Log") || tags.Contains("Slg") || tags.Contains("Sts"))
                {
                    ctx?.LogLine(Expand(text, ctx, tags.Contains("Cvt"), tags.Contains("Mta"), args));
                    continue;
                }
                if (tags.Contains("Pse")) { sb.Append("\x00P"); any = true; continue; }
                if (tags.Contains("Cls")) { sb.Append("\x00C"); any = true; continue; }
                if (tags.Count == 0 && !line.StartsWith("[")) { /* untagged line: option text (#20) or literal */ }
                sb.Append(Expand(text, ctx, tags.Contains("Cvt") || tags.Contains("Mta"), tags.Contains("Mta"), args));
                any = true;
            }
            if (!any && fallback != null) return Expand(fallback, ctx, true, true, args);
            return sb.ToString();
        }

        static string Expand(string text, ITextContext ctx, bool cvt, bool mta, object[] args)
        {
            if (text.EndsWith(";")) text = text.Substring(0, text.Length - 1);
            if (cvt) text = Str.ConvertLiterals(text);
            if (args != null && args.Length > 0) text = Str.Printf(text, args);
            if (mta && ctx != null) text = Metas(text, ctx);
            return text;
        }

        /// <summary>Expand {xx meta variables.</summary>
        public static string Metas(string text, ITextContext ctx)
        {
            if (text.IndexOf('{') < 0 || ctx == null) return text;
            var sb = new StringBuilder(text.Length + 32);
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '{' && i + 3 <= text.Length)
                {
                    var v = ctx.Meta(text.Substring(i + 1, 2));
                    if (v != null) { sb.Append(v); i += 2; continue; }
                }
                sb.Append(text[i]);
            }
            return sb.ToString();
        }
    }
}
