// AdeptXBBS for Windows - (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software.
// Minimal RFC 5322 / MIME parsing and composition for the BBS email gateway.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace AdeptX.Mail
{
    public class MimeMessage
    {
        public List<KeyValuePair<string, string>> Headers = new List<KeyValuePair<string, string>>();
        public string Body = "";            // decoded text (best part)
        public List<string> Attachments = new List<string>();

        public string H(string name) => Headers.FirstOrDefault(h => string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase)).Value;
        public string From => Rfc822.DecodeWords(H("From") ?? "");
        public string Subject => Rfc822.DecodeWords(H("Subject") ?? "");
        public string MessageId => (H("Message-ID") ?? "").Trim();
        public DateTime Date => Rfc822.ParseDate(H("Date"));
    }

    public static class Rfc822
    {
        static readonly Encoding Latin1 = Encoding.GetEncoding(28591);

        public static string ExtractAddress(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            var m = Regex.Match(s, "<([^>]*)>");
            if (m.Success) return m.Groups[1].Value.Trim();
            m = Regex.Match(s, @"[^\s<>""(),;:]+@[^\s<>""(),;:]+");
            return m.Success ? m.Value.Trim() : s.Trim();
        }
        public static string DisplayName(string s)
        {
            s = DecodeWords(s ?? "");
            int lt = s.IndexOf('<');
            if (lt > 0) { var n = s.Substring(0, lt).Trim().Trim('"'); if (n.Length > 0) return n; }
            var m = Regex.Match(s, @"\(([^)]*)\)");
            if (m.Success && m.Groups[1].Value.Trim().Length > 0) return m.Groups[1].Value.Trim();
            return ExtractAddress(s);
        }
        public static List<string> AddressList(string s)
        {
            var r = new List<string>();
            if (string.IsNullOrWhiteSpace(s)) return r;
            foreach (Match m in Regex.Matches(s, @"<([^>]+@[^>]+)>|([^\s<>""(),;:]+@[^\s<>""(),;:]+)"))
                r.Add((m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Trim());
            return r.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static DateTime ParseDate(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return DateTime.Now;
            s = Regex.Replace(s, @"\([^)]*\)", "").Trim();
            s = Regex.Replace(s, @"\s+", " ");
            string[] fmts = { "ddd, d MMM yyyy HH:mm:ss zzz", "d MMM yyyy HH:mm:ss zzz", "ddd, d MMM yyyy HH:mm zzz", "ddd, d MMM yy HH:mm:ss zzz", "ddd, d MMM yyyy HH:mm:ss" };
            var t = Regex.Replace(s, @"([+-]\d\d)(\d\d)$", "$1:$2");
            t = Regex.Replace(t, @" (GMT|UT|UTC)$", " +00:00");
            if (DateTimeOffset.TryParseExact(t, fmts, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var d)) return d.LocalDateTime;
            if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var d2)) return d2;
            return DateTime.Now;
        }
        public static string FormatDate(DateTime d)
        {
            var o = new DateTimeOffset(d);
            return o.ToString("ddd, d MMM yyyy HH:mm:ss ", CultureInfo.InvariantCulture) + o.ToString("zzz").Replace(":", "");
        }

        static Encoding Charset(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return Latin1;
            try { return Encoding.GetEncoding(name.Trim().Trim('"')); } catch { return Latin1; }
        }

        /// <summary>RFC 2047 encoded-words: =?charset?B|Q?text?=</summary>
        public static string DecodeWords(string s)
        {
            if (s == null || s.IndexOf("=?", StringComparison.Ordinal) < 0) return s;
            s = Regex.Replace(s, @"\?=\s+=\?", "?==?");
            return Regex.Replace(s, @"=\?([^?]+)\?([bBqQ])\?([^?]*)\?=", m =>
            {
                var enc = Charset(m.Groups[1].Value.Split('*')[0]);
                try
                {
                    if (m.Groups[2].Value.ToUpperInvariant() == "B") return enc.GetString(Convert.FromBase64String(m.Groups[3].Value));
                    return enc.GetString(QpDecode(m.Groups[3].Value.Replace('_', ' '), false));
                }
                catch { return m.Value; }
            });
        }
        public static string EncodeWord(string s)
        {
            if (s.All(c => c >= 32 && c < 127)) return s;
            return "=?utf-8?B?" + Convert.ToBase64String(Encoding.UTF8.GetBytes(s)) + "?=";
        }

        public static byte[] QpDecode(string s, bool softBreaks = true)
        {
            var ms = new MemoryStream();
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '=')
                {
                    if (i + 1 < s.Length && (s[i + 1] == '\r' || s[i + 1] == '\n'))
                    { i++; if (s[i] == '\r' && i + 1 < s.Length && s[i + 1] == '\n') i++; continue; }
                    if (i + 2 < s.Length && Uri.IsHexDigit(s[i + 1]) && Uri.IsHexDigit(s[i + 2]))
                    { ms.WriteByte(Convert.ToByte(s.Substring(i + 1, 2), 16)); i += 2; continue; }
                }
                ms.WriteByte((byte)(c < 256 ? c : '?'));
            }
            return ms.ToArray();
        }
        public static string QpEncode(string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n").Replace("\n", "\r\n"));
            var sb = new StringBuilder(); int col = 0;
            for (int i = 0; i < bytes.Length; i++)
            {
                byte b = bytes[i];
                if (b == '\r' && i + 1 < bytes.Length && bytes[i + 1] == '\n') { sb.Append("\r\n"); i++; col = 0; continue; }
                string t = (b >= 33 && b <= 126 && b != '=') || (b == ' ' && i + 1 < bytes.Length && bytes[i + 1] != '\r') ? ((char)b).ToString() : "=" + b.ToString("X2");
                if (col + t.Length > 75) { sb.Append("=\r\n"); col = 0; }
                sb.Append(t); col += t.Length;
            }
            return sb.ToString();
        }

        /// <summary>Split raw message text into header list and body.</summary>
        static (List<KeyValuePair<string, string>> headers, string body) SplitHeaders(string raw)
        {
            var hs = new List<KeyValuePair<string, string>>();
            int pos = 0; string cur = null; var val = new StringBuilder();
            while (pos < raw.Length)
            {
                int eol = raw.IndexOf('\n', pos);
                string line = eol < 0 ? raw.Substring(pos) : raw.Substring(pos, eol - pos);
                pos = eol < 0 ? raw.Length : eol + 1;
                line = line.TrimEnd('\r');
                if (line.Length == 0) break;
                if ((line[0] == ' ' || line[0] == '\t') && cur != null) { val.Append(' ').Append(line.Trim()); continue; }
                if (cur != null) hs.Add(new KeyValuePair<string, string>(cur, val.ToString().Trim()));
                int c = line.IndexOf(':');
                if (c <= 0) { cur = null; continue; }
                cur = line.Substring(0, c).Trim(); val.Clear(); val.Append(line.Substring(c + 1));
            }
            if (cur != null) hs.Add(new KeyValuePair<string, string>(cur, val.ToString().Trim()));
            return (hs, pos < raw.Length ? raw.Substring(pos) : "");
        }
        static string Param(string header, string name)
        {
            if (header == null) return null;
            var m = Regex.Match(header, name + @"\s*=\s*(""([^""]*)""|([^;\s]+))", RegexOptions.IgnoreCase);
            return m.Success ? (m.Groups[2].Success && m.Groups[2].Value.Length > 0 ? m.Groups[2].Value : m.Groups[3].Value) : null;
        }

        public static MimeMessage Parse(byte[] raw)
        {
            var text = Latin1.GetString(raw);
            var (hs, body) = SplitHeaders(text);
            var mm = new MimeMessage { Headers = hs };
            string ct = mm.H("Content-Type") ?? "text/plain";
            var parts = new List<(string type, string text, string name)>();
            CollectParts(ct, mm.H("Content-Transfer-Encoding"), mm.H("Content-Disposition"), body, parts, 0);
            var plain = parts.FirstOrDefault(p => p.type == "text/plain" && p.name == null);
            var html = parts.FirstOrDefault(p => p.type == "text/html" && p.name == null);
            mm.Body = plain.text ?? (html.text != null ? StripHtml(html.text) : "");
            mm.Attachments = parts.Where(p => p.name != null).Select(p => p.name).ToList();
            return mm;
        }

        static void CollectParts(string ct, string cte, string disp, string body, List<(string, string, string)> outp, int depth)
        {
            var type = ct.Split(';')[0].Trim().ToLowerInvariant();
            if (type.StartsWith("multipart/") && depth < 8)
            {
                var b = Param(ct, "boundary");
                if (b == null) { outp.Add(("text/plain", body, null)); return; }
                var sep = "--" + b;
                var chunks = body.Split(new[] { sep }, StringSplitOptions.None);
                for (int i = 1; i < chunks.Length; i++)
                {
                    var ch = chunks[i];
                    if (ch.StartsWith("--")) break;
                    if (ch.StartsWith("\r\n")) ch = ch.Substring(2); else if (ch.StartsWith("\n")) ch = ch.Substring(1);
                    var (hs, pb) = SplitHeaders(ch);
                    string H(string n) => hs.FirstOrDefault(h => string.Equals(h.Key, n, StringComparison.OrdinalIgnoreCase)).Value;
                    CollectParts(H("Content-Type") ?? "text/plain", H("Content-Transfer-Encoding"), H("Content-Disposition"), pb, outp, depth + 1);
                }
                return;
            }
            string name = Param(disp, "filename") ?? Param(ct, "name");
            bool attach = (disp ?? "").TrimStart().StartsWith("attachment", StringComparison.OrdinalIgnoreCase) || (name != null && !type.StartsWith("text/"));
            byte[] data;
            var enc = (cte ?? "").Trim().ToLowerInvariant();
            if (enc == "base64") { try { data = Convert.FromBase64String(Regex.Replace(body, @"[^A-Za-z0-9+/=]", "")); } catch { data = Latin1.GetBytes(body); } }
            else if (enc == "quoted-printable") data = QpDecode(body);
            else data = Latin1.GetBytes(body);
            if (attach) { outp.Add((type, null, $"{DecodeWords(name ?? "attachment")} ({data.Length} bytes, {type})")); return; }
            var cs = Charset(Param(ct, "charset") ?? "us-ascii");
            outp.Add((type, cs.GetString(data), null));
        }

        static string StripHtml(string h)
        {
            h = Regex.Replace(h, @"<(script|style)[^>]*>.*?</\1>", "", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            h = Regex.Replace(h, @"<br\s*/?>|</p>|</div>|</tr>|</li>", "\n", RegexOptions.IgnoreCase);
            h = Regex.Replace(h, "<[^>]+>", "");
            h = System.Net.WebUtility.HtmlDecode(h);
            return Regex.Replace(h, @"\n{3,}", "\n\n").Trim();
        }

        /// <summary>Compose a plain-text RFC 5322 message (UTF-8, quoted-printable).</summary>
        public static byte[] Compose(string fromName, string fromAddr, IEnumerable<string> to, string subject, string body,
            string messageId, string inReplyTo = null, DateTime? date = null, string domain = "localhost")
        {
            var sb = new StringBuilder();
            sb.Append("Date: ").Append(FormatDate(date ?? DateTime.Now)).Append("\r\n");
            sb.Append("From: ").Append(string.IsNullOrEmpty(fromName) ? fromAddr : $"\"{EncodeWord(fromName.Replace("\"", "'"))}\" <{fromAddr}>").Append("\r\n");
            sb.Append("To: ").Append(string.Join(", ", to)).Append("\r\n");
            sb.Append("Subject: ").Append(EncodeWord(subject ?? "")).Append("\r\n");
            sb.Append("Message-ID: ").Append(messageId).Append("\r\n");
            if (!string.IsNullOrEmpty(inReplyTo)) sb.Append("In-Reply-To: ").Append(inReplyTo).Append("\r\nReferences: ").Append(inReplyTo).Append("\r\n");
            sb.Append("MIME-Version: 1.0\r\n");
            sb.Append("Content-Type: text/plain; charset=utf-8; format=flowed\r\n");
            sb.Append("Content-Transfer-Encoding: quoted-printable\r\n");
            sb.Append($"X-Mailer: AdeptXBBS/Win {AdeptX.Version.Short}\r\n");
            sb.Append("\r\n");
            sb.Append(QpEncode(body ?? "")).Append("\r\n");
            return Encoding.ASCII.GetBytes(sb.ToString());
        }

        public static string NewMessageId(string domain) => $"<{Guid.NewGuid():N}.adeptx@{domain}>";
    }
}
