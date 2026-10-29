// AdeptXBBS for Windows
// (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software. All Rights Reserved.
// Clean-room reimplementation; compatible with AdeptXBBS (AdeptSoft / M. Kimes) data formats.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace AdeptX.Util
{
    /// <summary>Code page 437 helpers. BBS data is stored as CP437 bytes on disk.</summary>
    public static class Cp437
    {
        public static readonly Encoding Enc;
        static Cp437()
        {
            Encoding e;
            try { e = Encoding.GetEncoding(437); }
            catch { e = Encoding.GetEncoding(28591); } // Latin-1 fallback (Mono without I18N)
            Enc = e;
        }
        public static byte[] GetBytes(string s) => Enc.GetBytes(s ?? "");
        public static string GetString(byte[] b) => Enc.GetString(b);
        public static string GetString(byte[] b, int off, int len) => Enc.GetString(b, off, len);
    }

    public static class Bin
    {
        public static string ReadZ(byte[] b, int off, int max)
        {
            int n = 0;
            while (n < max && off + n < b.Length && b[off + n] != 0) n++;
            return Cp437.GetString(b, off, n);
        }
        public static void WriteZ(byte[] b, int off, int max, string s)
        {
            Array.Clear(b, off, max);
            var bytes = Cp437.GetBytes(s ?? "");
            int n = Math.Min(bytes.Length, max - 1);
            if (n > 0) Buffer.BlockCopy(bytes, 0, b, off, n);
        }
        public static ushort U16(byte[] b, int o) => (ushort)(b[o] | (b[o + 1] << 8));
        public static short S16(byte[] b, int o) => (short)(b[o] | (b[o + 1] << 8));
        public static uint U32(byte[] b, int o) => (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24));
        public static int S32(byte[] b, int o) => (int)U32(b, o);
        public static void W16(byte[] b, int o, int v) { b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); }
        public static void W32(byte[] b, int o, long v) { b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); b[o + 2] = (byte)(v >> 16); b[o + 3] = (byte)(v >> 24); }
    }

    public static class UnixTime
    {
        static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        public static uint Now => ToUnix(DateTime.UtcNow);
        public static uint ToUnix(DateTime dt)
        {
            if (dt == DateTime.MinValue) return 0;
            var s = (dt.ToUniversalTime() - Epoch).TotalSeconds;
            return s < 0 ? 0u : (uint)s;
        }
        public static DateTime FromUnix(uint t) => t == 0 ? DateTime.MinValue : Epoch.AddSeconds(t).ToLocalTime();
    }

    public static class Crc32
    {
        static readonly uint[] Table = MakeTable();
        static uint[] MakeTable()
        {
            var t = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                t[i] = c;
            }
            return t;
        }
        public static uint Update(uint crc, byte[] data, int off, int len)
        {
            for (int i = 0; i < len; i++) crc = Table[(crc ^ data[off + i]) & 0xFF] ^ (crc >> 8);
            return crc;
        }
        /// <summary>Standard CRC-32 (init/final xor 0xFFFFFFFF).</summary>
        public static uint Compute(byte[] data) => ~Update(0xFFFFFFFFu, data, 0, data.Length);
        /// <summary>FidoNet-style CRC-32 (init 0xFFFFFFFF, no final xor).</summary>
        public static uint ComputeRaw(byte[] data) => Update(0xFFFFFFFFu, data, 0, data.Length);
        public static uint Compute(string s) => Compute(Cp437.GetBytes(s));
    }

    public static class Str
    {
        public static bool Eq(string a, string b) => string.Equals(a ?? "", b ?? "", StringComparison.OrdinalIgnoreCase);
        public static int ToInt(string s, int def = 0)
        {
            if (string.IsNullOrWhiteSpace(s)) return def;
            s = s.Trim();
            if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v)) return v;
            if (long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long l)) return (int)l;
            return def;
        }
        public static uint ToUInt(string s, uint def = 0)
        {
            if (string.IsNullOrWhiteSpace(s)) return def;
            s = s.Trim();
            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && uint.TryParse(s.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint h)) return h;
            if (uint.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint v)) return v;
            if (long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long l)) return (uint)l;
            return def;
        }
        public static bool ToBool(string s, bool def = false)
        {
            if (string.IsNullOrWhiteSpace(s)) return def;
            switch (s.Trim().ToLowerInvariant())
            {
                case "1": case "y": case "yes": case "true": case "on": return true;
                case "0": case "n": case "no": case "false": case "off": return false;
            }
            return def;
        }
        public static string PadR(string s, int n) { s ??= ""; return s.Length >= n ? s.Substring(0, n) : s.PadRight(n); }
        public static string PadL(string s, int n) { s ??= ""; return s.Length >= n ? s.Substring(s.Length - n) : s.PadLeft(n); }
        public static string Trunc(string s, int n) { s ??= ""; return s.Length > n ? s.Substring(0, n) : s; }

        /// <summary>Split "KEYWORD   value with spaces" into keyword and the rest.</summary>
        public static (string key, string val) SplitKey(string line)
        {
            line = line.Trim();
            int i = 0;
            while (i < line.Length && !char.IsWhiteSpace(line[i])) i++;
            return (line.Substring(0, i), i < line.Length ? line.Substring(i).Trim() : "");
        }

        /// <summary>Split by whitespace honoring "double quotes".</summary>
        public static List<string> Tokens(string line)
        {
            var r = new List<string>();
            var sb = new StringBuilder();
            bool q = false, any = false;
            foreach (char c in line)
            {
                if (c == '"') { q = !q; any = true; continue; }
                if (!q && char.IsWhiteSpace(c)) { if (any || sb.Length > 0) { r.Add(sb.ToString()); sb.Clear(); any = false; } continue; }
                sb.Append(c);
            }
            if (any || sb.Length > 0) r.Add(sb.ToString());
            return r;
        }

        /// <summary>Converts C-style literals (\r \n \t \xHH \\ \e) — Adept's [Cvt].</summary>
        public static string ConvertLiterals(string s)
        {
            if (s.IndexOf('\\') < 0) return s;
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c != '\\' || i + 1 >= s.Length) { sb.Append(c); continue; }
                char n = s[++i];
                switch (n)
                {
                    case 'r': sb.Append('\r'); break;
                    case 'n': sb.Append('\n'); break;
                    case 't': sb.Append('\t'); break;
                    case 'a': sb.Append('\a'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'e': sb.Append('\x1b'); break;
                    case '\\': sb.Append('\\'); break;
                    case '"': sb.Append('"'); break;
                    case 'x':
                    case 'X':
                        {
                            int v = 0, k = 0;
                            while (k < 2 && i + 1 < s.Length && Uri.IsHexDigit(s[i + 1])) { v = v * 16 + Convert.ToInt32(s[i + 1].ToString(), 16); i++; k++; }
                            sb.Append((char)v);
                            break;
                        }
                    default:
                        if (n >= '0' && n <= '7')
                        {
                            int v = n - '0', k = 1;
                            while (k < 3 && i + 1 < s.Length && s[i + 1] >= '0' && s[i + 1] <= '7') { v = v * 8 + (s[i + 1] - '0'); i++; k++; }
                            sb.Append((char)v);
                        }
                        else { sb.Append('\\').Append(n); }
                        break;
                }
            }
            return sb.ToString();
        }

        /// <summary>Minimal printf for Language.Text strings (%s %d %u %ld %lu %x %c %-30.30s %5d %%).</summary>
        public static string Printf(string fmt, params object[] args)
        {
            if (args == null || args.Length == 0 || fmt.IndexOf('%') < 0) return fmt;
            var sb = new StringBuilder();
            int ai = 0;
            for (int i = 0; i < fmt.Length; i++)
            {
                char c = fmt[i];
                if (c != '%' || i + 1 >= fmt.Length) { sb.Append(c); continue; }
                if (fmt[i + 1] == '%') { sb.Append('%'); i++; continue; }
                int j = i + 1;
                bool left = false, zero = false;
                while (j < fmt.Length && (fmt[j] == '-' || fmt[j] == '0' || fmt[j] == '+' || fmt[j] == ' ' || fmt[j] == '#'))
                { if (fmt[j] == '-') left = true; if (fmt[j] == '0') zero = true; j++; }
                int width = 0; while (j < fmt.Length && char.IsDigit(fmt[j])) width = width * 10 + (fmt[j++] - '0');
                int prec = -1;
                if (j < fmt.Length && fmt[j] == '.') { j++; prec = 0; while (j < fmt.Length && char.IsDigit(fmt[j])) prec = prec * 10 + (fmt[j++] - '0'); }
                while (j < fmt.Length && (fmt[j] == 'l' || fmt[j] == 'h')) j++;
                if (j >= fmt.Length) { sb.Append(fmt.Substring(i)); break; }
                char conv = fmt[j];
                object a = ai < args.Length ? args[ai++] : "";
                string v;
                switch (conv)
                {
                    case 's': v = a?.ToString() ?? ""; if (prec >= 0 && v.Length > prec) v = v.Substring(0, prec); break;
                    case 'd': case 'i': case 'u': v = Convert.ToInt64(a ?? 0, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture); break;
                    case 'x': v = Convert.ToInt64(a ?? 0, CultureInfo.InvariantCulture).ToString("x"); break;
                    case 'X': v = Convert.ToInt64(a ?? 0, CultureInfo.InvariantCulture).ToString("X"); break;
                    case 'c': v = a is char ch ? ch.ToString() : (a?.ToString() ?? ""); break;
                    default: v = a?.ToString() ?? ""; break;
                }
                if (v.Length < width) v = left ? v.PadRight(width) : v.PadLeft(width, zero && conv != 's' ? '0' : ' ');
                sb.Append(v);
                i = j;
            }
            return sb.ToString();
        }

        public static bool WildMatch(string pattern, string text)
        {
            pattern = pattern.ToUpperInvariant(); text = text.ToUpperInvariant();
            return WM(pattern, 0, text, 0);
        }
        static bool WM(string p, int pi, string t, int ti)
        {
            while (pi < p.Length)
            {
                char c = p[pi];
                if (c == '*')
                {
                    pi++;
                    if (pi == p.Length) return true;
                    for (int k = ti; k <= t.Length; k++) if (WM(p, pi, t, k)) return true;
                    return false;
                }
                if (ti >= t.Length) return false;
                if (c != '?' && c != t[ti]) return false;
                pi++; ti++;
            }
            return ti == t.Length;
        }
    }

    /// <summary>Thread-safe logger writing to console + rolling daily log in LogFiles.</summary>
    public static class Log
    {
        static readonly object Sync = new object();
        public static string LogDir;
        public static bool Verbose;
        public static bool Console_ = true;
        public static event Action<string> OnLine;

        public static void Info(string src, string msg) => Write(' ', src, msg);
        public static void Warn(string src, string msg) => Write('!', src, msg);
        public static void Error(string src, string msg) => Write('X', src, msg);
        public static void Debug(string src, string msg) { if (Verbose) Write('.', src, msg); }
        public static void Error(string src, Exception ex) => Write('X', src, ex.GetType().Name + ": " + ex.Message + (Verbose ? Environment.NewLine + ex.StackTrace : ""));

        static void Write(char lvl, string src, string msg)
        {
            var now = DateTime.Now;
            string line = $"{lvl} {now:HH:mm:ss} {src,-8} {msg}";
            lock (Sync)
            {
                if (Console_) { try { Console.WriteLine(line); } catch { } }
                try
                {
                    if (LogDir != null)
                    {
                        Directory.CreateDirectory(LogDir);
                        File.AppendAllText(Path.Combine(LogDir, $"AdeptX-{now:yyyyMMdd}.log"), $"{now:yyyy-MM-dd} {line}\r\n");
                    }
                }
                catch { }
            }
            try { OnLine?.Invoke(line); } catch { }
        }
    }

    /// <summary>Simple INI file (sections, key=value, ; comments). Case-insensitive.</summary>
    public class IniFile
    {
        readonly Dictionary<string, Dictionary<string, string>> data = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, List<KeyValuePair<string, string>>> ordered = new Dictionary<string, List<KeyValuePair<string, string>>>(StringComparer.OrdinalIgnoreCase);
        public string FileName { get; private set; }

        public static IniFile Load(string path)
        {
            var ini = new IniFile { FileName = path };
            if (!File.Exists(path)) return ini;
            string sect = "";
            foreach (var raw in File.ReadAllLines(path, Cp437.Enc))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] == ';' || line[0] == '#') continue;
                if (line[0] == '[' && line.EndsWith("]")) { sect = line.Substring(1, line.Length - 2).Trim(); continue; }
                int eq = line.IndexOf('=');
                if (eq < 0) continue;
                ini.Set(sect, line.Substring(0, eq).Trim(), line.Substring(eq + 1).Trim());
            }
            return ini;
        }
        public void Set(string sect, string key, string val)
        {
            if (!data.TryGetValue(sect, out var d)) { d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); data[sect] = d; ordered[sect] = new List<KeyValuePair<string, string>>(); }
            d[key] = val;
            ordered[sect].Add(new KeyValuePair<string, string>(key, val));
        }
        public string Get(string sect, string key, string def = "")
            => data.TryGetValue(sect, out var d) && d.TryGetValue(key, out var v) ? v : def;
        public int GetInt(string sect, string key, int def) => Str.ToInt(Get(sect, key, null), def);
        public bool GetBool(string sect, string key, bool def) => Str.ToBool(Get(sect, key, null), def);
        public IEnumerable<KeyValuePair<string, string>> Section(string sect)
            => ordered.TryGetValue(sect, out var l) ? l : new List<KeyValuePair<string, string>>();
        public bool HasSection(string sect) => data.ContainsKey(sect);
    }
}
