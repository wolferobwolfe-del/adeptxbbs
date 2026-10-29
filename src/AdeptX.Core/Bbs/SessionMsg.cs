// AdeptXBBS for Windows - (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software.
// Message areas: select, read, scan, search, global new scan, personal mail, message editor, posting
// (local, echomail, netmail and internet email).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AdeptX.Config;
using AdeptX.Data;
using AdeptX.Ftn;
using AdeptX.Text;
using AdeptX.Util;

namespace AdeptX.Bbs
{
    public partial class Session
    {
        // ------------------------------------------------------------------ area helpers
        public bool Visible(Message h, MessageArea a)
        {
            if (h.Deleted) return false;
            if (!h.Private && !a.IsEmail) return true;
            if (AreaSysop(a)) return true;
            return Str.Eq(h.To, U.Name) || Str.Eq(h.From, U.Name) || (U.Handle.Length > 0 && (Str.Eq(h.To, U.Handle) || Str.Eq(h.From, U.Handle)));
        }
        List<Message> VisibleHeaders(MessageArea a) => new MessageBase(Cfg, a).Headers().Where(h => Visible(h, a)).ToList();
        int AreaCount(MessageArea a) { try { return VisibleHeaders(a).Count; } catch { return 0; } }
        uint LastRead(MessageArea a) { try { return new MessageBase(Cfg, a).GetLastRead(U.RecordNo); } catch { return 0; } }
        uint HighMsg(MessageArea a) { try { var h = VisibleHeaders(a); return h.Count == 0 ? 0 : h.Max(x => x.MsgNum); } catch { return 0; } }
        void SetLastRead(MessageArea a, uint n) { var mb = new MessageBase(Cfg, a); if (n > mb.GetLastRead(U.RecordNo)) mb.SetLastRead(U.RecordNo, n); }

        bool SwitchMsgArea(string data, bool announce = false)
        {
            if (string.IsNullOrWhiteSpace(data)) { if (MsgArea == null) { SelectMsgArea(); } return MsgArea != null; }
            var a = int.TryParse(data, out int num) ? Cfg.MsgArea(num) : Cfg.MsgArea(data);
            if (a == null || !CanRead(a)) { WL($"\r\nMessage area \"{data}\" is not available."); return false; }
            if (!CheckAreaPassword(a)) return false;
            MsgArea = a;
            if (announce) WL($"\r\nNow in message area {a.Number}: {a.Name}");
            return true;
        }

        void SelectMsgArea()
        {
            var list = Cfg.MsgAreas.Where(CanRead).ToList();
            if (list.Count == 0) { WL("\r\nNo message areas available."); return; }
            ShowText($"MsgAreas{U.Sec1}");
            if (!ShowText("MsgAreas"))
            {
                T.ResetMore();
                WL(C("\x1b[0;1;36m") + "\r\n  #    Area                      Msgs  New  Description" + C("\x1b[0;36m"));
                WL("  ---- ------------------------- ----- ---- ---------------------------------" + C("\x1b[0m"));
                foreach (var a in list)
                {
                    var h = VisibleHeaders(a); var lr = LastRead(a);
                    int nw = h.Count(x => x.MsgNum > lr);
                    WL($"{(a == MsgArea ? C("\x1b[1;33m") + ">" : " ")}{C("\x1b[1;37m")}{a.Number,4} {C("\x1b[0;33m")}{Str.PadR(a.Name, 25)} {C("\x1b[0;37m")}{h.Count,5} {(nw > 0 ? C("\x1b[1;32m") : "")}{nw,4}{C("\x1b[0;36m")} {Str.Trunc(a.Descr, 33)}{C("\x1b[0m")}");
                    if (T.Aborted) break;
                }
                T.ResetMore();
            }
            var s = Ask(PS(1430, "\r\nArea number or name (Enter=current): "), 30);
            if (s.Length == 0) return;
            SwitchMsgArea(s, true);
        }
        void StepMsgArea(int dir)
        {
            var list = Cfg.MsgAreas.Where(CanRead).ToList();
            if (list.Count == 0) return;
            int i = MsgArea == null ? 0 : list.IndexOf(MsgArea);
            i = ((i + (dir < 0 ? -1 : 1)) % list.Count + list.Count) % list.Count;
            MsgArea = list[i];
            WL($"\r\nNow in message area {MsgArea.Number}: {MsgArea.Name}");
        }

        // ------------------------------------------------------------------ display
        void ShowMessage(MessageBase mb, Message m)
        {
            CurMsg = m;
            T.ResetMore();
            if (!U.Has(UA.NoClear) && Ansi) T.Cls();
            if (Sys.Lang.Has(364))
            {
                P(364, ""); P(365, ""); P(366, ""); P(367, ""); P(368, "");
            }
            else
            {
                var fromAddr = MsgArea.IsNet || MsgArea.IsEcho ? $" ({m.Orig})" : "";
                var toAddr = MsgArea.IsNet ? $" ({m.Dest})" : "";
                WL($"{C("\x1b[0;44;1;37m")} {Str.PadR(MsgArea.Name, 40)} Msg {m.MsgNum} of {HighMsg(MsgArea)} {C("\x1b[K\x1b[0m")}");
                WL($"{C("\x1b[1;33m")}Date: {C("\x1b[0;37m")}{m.Date}{Meta("MG")}{Meta("MH")}{Meta("MU")}");
                WL($"{C("\x1b[1;33m")}From: {C("\x1b[1;32m")}{m.From}{C("\x1b[0;32m")}{fromAddr}");
                WL($"{C("\x1b[1;33m")}To  : {C("\x1b[1;32m")}{m.To}{C("\x1b[0;32m")}{toAddr}");
                WL($"{C("\x1b[1;33m")}Subj: {C("\x1b[1;37m")}{m.Subject}");
                WL(C("\x1b[0;34m") + new string('─', Math.Min(79, T.Width - 1)) + C("\x1b[0m"));
            }
            var body = m.Body;
            if (!MsgArea.Is(MsgAreaFlags.Mci)) body = body.Replace("{", "{​").Replace("​", "");
            foreach (var line in body.TrimEnd('\r').Split('\r'))
            {
                if (T.Aborted) break;
                string col = "\x1b[0;37m";
                var t = line.TrimStart();
                if (t.Length > 0 && t.IndexOf('>') >= 0 && t.IndexOf('>') < 6) col = "\x1b[0;36m";
                else if (line.StartsWith("---") || line.StartsWith(" * Origin")) col = "\x1b[0;1;30m";
                var outLine = MsgArea.Is(MsgAreaFlags.Mci) ? LanguageText.Metas(line, this) : line;
                WL(C(col) + outLine);
            }
            if (IsSysop && U.Has(UA2.KeepSeenBy) && m.SeenBy.Count > 0) foreach (var s in m.SeenBy) WL(C("\x1b[1;30m") + "SEEN-BY: " + s);
            W(C("\x1b[0m"));
            if ((Str.Eq(m.To, U.Name) || Str.Eq(m.To, U.Handle)) && (m.Attr & FidoAttr.Read) == 0)
            {
                m.Attr |= FidoAttr.Read; m.TimeRecv = UnixTime.Now;
            }
            m.TimesRead++;
            mb.UpdateHeader(m);
        }

        // ------------------------------------------------------------------ reading
        /// <summary>Read messages in the current area. prompting=true (cmd 20) asks for start; false (cmd 15) starts after lastread.</summary>
        public void ReadMessages(bool prompting, uint startAt = 0)
        {
            if (MsgArea == null) { SelectMsgArea(); if (MsgArea == null) return; }
            if (!CanRead(MsgArea)) { WL("\r\nYou can't read this area."); return; }
            ShowText(MsgArea.Name + ".Desc", 7, Cfg.MsgBaseDir);
            var mb = new MessageBase(Cfg, MsgArea);
            var list = VisibleHeaders(MsgArea);
            if (list.Count == 0) { WL($"\r\nNo messages in {MsgArea.Name}."); return; }
            var lr = LastRead(MsgArea);
            int idx;
            if (startAt > 0) idx = Math.Max(0, list.FindIndex(h => h.MsgNum >= startAt));
            else if (prompting)
            {
                var hi = list.Max(h => h.MsgNum);
                var s = Ask(PS(1431, $"\r\n{MsgArea.Name}: {list.Count} msgs, last read {lr}, high {hi}.\r\nStart at msg # [Enter={(lr < hi ? lr + 1 : 1)}]: "), 8, InputFlags.Numeric);
                uint start = s.Length == 0 ? (lr < hi ? lr + 1 : 1) : (uint)Str.ToInt(s, 1);
                idx = list.FindIndex(h => h.MsgNum >= start);
                if (idx < 0) { WL("No messages from there."); return; }
            }
            else
            {
                idx = list.FindIndex(h => h.MsgNum > lr);
                if (idx < 0) { WL($"\r\nNo new messages in {MsgArea.Name}."); return; }
            }
            ReaderLoop(mb, list, idx);
        }

        /// <summary>Message reader. Returns false if the user quit (for global scans).</summary>
        bool ReaderLoop(MessageBase mb, List<Message> list, int idx, bool global = false)
        {
            bool forward = true;
            while (idx >= 0 && idx < list.Count)
            {
                var m = mb.Read(list[idx].Index);
                if (m == null) { idx += forward ? 1 : -1; continue; }
                ShowMessage(mb, m);
                SetLastRead(MsgArea, m.MsgNum);
                T.ResetMore();
                bool sysop = AreaSysop(MsgArea);
                W($"\r\n{C("\x1b[0;36m")}[{C("\x1b[1;37m")}N{C("\x1b[0;36m")}]ext [{C("\x1b[1;37m")}P{C("\x1b[0;36m")}]rev [{C("\x1b[1;37m")}R{C("\x1b[0;36m")}]eply [{C("\x1b[1;37m")}A{C("\x1b[0;36m")}]gain " +
                  (MsgArea.IsNet ? "" : $"[{C("\x1b[1;37m")}*{C("\x1b[0;36m")}]Netmail ") + (Cfg.EmailArea > 0 && !MsgArea.IsEmail ? $"[{C("\x1b[1;37m")}~{C("\x1b[0;36m")}]Email " : "") +
                  ((sysop || Str.Eq(m.To, U.Name) || Str.Eq(m.From, U.Name)) ? $"[{C("\x1b[1;37m")}D{C("\x1b[0;36m")}]elete " : "") +
                  $"[{C("\x1b[1;37m")}#{C("\x1b[0;36m")}] [{C("\x1b[1;37m")}U{C("\x1b[0;36m")}]Rules " + (global ? $"[{C("\x1b[1;37m")}S{C("\x1b[0;36m")}]kip area " : "") + $"[{C("\x1b[1;37m")}Q{C("\x1b[0;36m")}]uit{C("\x1b[0m")} ({m.MsgNum}/{list.Last().MsgNum}): ");
                int k = char.ToUpperInvariant((char)T.GetKey());
                WL(k == '\r' ? "" : ((char)k).ToString());
                switch (k)
                {
                    case '\r': case 'N': case ' ': case '+': forward = true; idx++; break;
                    case 'P': case '-': forward = false; idx--; if (idx < 0) idx = 0; break;
                    case 'A': break;
                    case 'R': Reply(m, MsgArea); break;
                    case '*': { var na = Cfg.MsgAreas.FirstOrDefault(a => a.IsNet && CanWrite(a)); if (na == null) WL("No netmail area available."); else Reply(m, na); break; }
                    case '~': { var ea = Cfg.MsgArea(Cfg.EmailArea); if (ea == null || !CanWrite(ea)) WL("No email area available."); else Reply(m, ea); break; }
                    case 'D':
                        if (sysop || Str.Eq(m.To, U.Name) || Str.Eq(m.From, U.Name))
                        {
                            if (YesNo("Delete this message? [y/N] ", false)) { mb.Delete(m); list.RemoveAt(idx); WL("Deleted."); }
                        }
                        break;
                    case 'U': ShowText(MsgArea.Name + ".Rules", 7, Cfg.MsgBaseDir); break;
                    case '#':
                        {
                            var s = Ask("Message number: ", 8, InputFlags.Numeric);
                            var j = list.FindIndex(h => h.MsgNum >= (uint)Str.ToInt(s));
                            if (j >= 0) idx = j;
                            break;
                        }
                    case 'S': if (global) return true; break;
                    case 'Q': case 27: return false;
                    case 'K': if (sysop && YesNo("Toggle KEEP flag? [y/N] ", false)) { m.XAttr ^= XAttr.Keep; mb.UpdateHeader(m); } break;
                }
            }
            WL($"\r\nEnd of messages in {MsgArea.Name}.");
            return true;
        }

        public bool QuickScan(MessageArea a, bool full)
        {
            if (a == null) return true;
            var list = VisibleHeaders(a);
            var lr = LastRead(a);
            T.ResetMore();
            WL($"\r\n{C("\x1b[1;36m")}{a.Name}{C("\x1b[0;36m")} ({list.Count} messages){C("\x1b[0m")}");
            if (!full) WL(C("\x1b[0;36m") + "  Msg#  From                  To                    Subject" + C("\x1b[0m"));
            foreach (var h in list)
            {
                if (full)
                {
                    WL($"{C("\x1b[1;37m")}#{h.MsgNum}{(h.MsgNum > lr ? C("\x1b[1;32m") + " *new*" : "")}{C("\x1b[0;37m")}  {h.Date}");
                    WL($"  From: {h.From}\r\n  To  : {h.To}\r\n  Subj: {h.Subject}\r\n");
                }
                else
                    WL($"{(h.MsgNum > lr ? C("\x1b[1;32m") + "*" : " ")}{C("\x1b[1;37m")}{h.MsgNum,5} {C("\x1b[0;33m")}{Str.PadR(h.From, 21)} {C("\x1b[0;32m")}{Str.PadR(h.To, 21)} {C("\x1b[0;37m")}{Str.Trunc(h.Subject, Math.Max(10, T.Width - 52))}{C("\x1b[0m")}");
                if (T.Aborted) { T.ResetMore(); return false; }
            }
            T.ResetMore();
            var s = Ask("\r\nRead which message (Enter=none): ", 8, InputFlags.Numeric);
            if (s.Length > 0) { var sv = MsgArea; MsgArea = a; ReadMessages(false, (uint)Str.ToInt(s)); MsgArea = sv; }
            return true;
        }

        void SearchMessages()
        {
            var s = Ask(PS(1432, "\r\nSearch to/from/subject/text for: "), 40);
            if (s.Length == 0) return;
            var mb = new MessageBase(Cfg, MsgArea);
            var hits = new List<Message>();
            W("Searching...");
            foreach (var h in VisibleHeaders(MsgArea))
            {
                if (h.From.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0 || h.To.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0 || h.Subject.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0)
                { hits.Add(h); continue; }
                var m = mb.Read(h.Index);
                if (m.Body.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0) hits.Add(h);
            }
            WL($" {hits.Count} found.");
            if (hits.Count > 0) ReaderLoop(mb, hits, 0);
        }

        /// <summary>Global new-message read (cmd 25/26, 119/120 for tagged areas only).</summary>
        void GlobalNew(bool stopEach, bool taggedOnly)
        {
            var save = MsgArea;
            foreach (var a in Cfg.MsgAreas.Where(x => CanRead(x) && (!taggedOnly || TaggedAreas.Contains(x.Number))))
            {
                var list = VisibleHeaders(a); var lr = LastRead(a);
                int idx = list.FindIndex(h => h.MsgNum > lr);
                if (idx < 0) continue;
                MsgArea = a;
                WL($"\r\n{C("\x1b[1;33m")}{a.Name}: {list.Count - idx} new message(s).{C("\x1b[0m")}");
                if (stopEach && !YesNo("Read them now? [Y/n] ", true)) continue;
                if (!ReaderLoop(new MessageBase(Cfg, a), list, idx, true)) break;
            }
            MsgArea = save;
            WL("\r\nGlobal scan complete.");
        }

        /// <summary>Scan all areas for unread mail addressed to the user (cmd 900 and logon).</summary>
        public void PersonalMailCheck(bool atLogon)
        {
            P(10, "\r\nScanning for personal mail...");
            var found = new List<(MessageArea a, Message h)>();
            foreach (var a in Cfg.MsgAreas.Where(CanRead))
            {
                try
                {
                    foreach (var h in new MessageBase(Cfg, a).Headers())
                        if (!h.Deleted && (h.Attr & FidoAttr.Read) == 0 && (Str.Eq(h.To, U.Name) || (U.Handle.Length > 0 && Str.Eq(h.To, U.Handle))))
                            found.Add((a, h));
                }
                catch { }
            }
            WL();
            if (found.Count == 0) { P(11, "You have no new personal mail.\r\n"); return; }
            WL($"{C("\x1b[1;32m")}You have {found.Count} new personal message(s):{C("\x1b[0m")}");
            foreach (var g in found.GroupBy(f => f.a))
                WL($"  {g.Key.Name}: {g.Count()}");
            if (!YesNo(PS(203, "\r\nDo you want to read new mail now? [Y/n] "), true)) return;
            var save = MsgArea;
            foreach (var g in found.GroupBy(f => f.a))
            {
                MsgArea = g.Key;
                if (!ReaderLoop(new MessageBase(Cfg, g.Key), g.Select(x => x.h).ToList(), 0, true)) break;
            }
            MsgArea = save;
        }

        void EditLastRead()
        {
            if (MsgArea == null) return;
            var hi = HighMsg(MsgArea);
            var s = Ask($"\r\nLast read in {MsgArea.Name} is {LastRead(MsgArea)} (high {hi}). New value: ", 8, InputFlags.Numeric);
            if (s.Length > 0) new MessageBase(Cfg, MsgArea).SetLastRead(U.RecordNo, (uint)Math.Min(hi, (uint)Str.ToInt(s)));
        }

        void TagAreas()
        {
            while (true)
            {
                T.ResetMore();
                WL("\r\nTagged areas are used by tagged reading commands. + = tagged");
                foreach (var a in Cfg.MsgAreas.Where(CanRead)) { WL($" {(TaggedAreas.Contains(a.Number) ? "+" : " ")} {a.Number,4} {a.Name}"); if (T.Aborted) break; }
                T.ResetMore();
                var s = Ask("\r\nToggle area # (A=all, N=none, Enter=done): ", 6, InputFlags.Upper);
                if (s.Length == 0) break;
                if (s == "A") foreach (var a in Cfg.MsgAreas.Where(CanRead)) TaggedAreas.Add(a.Number);
                else if (s == "N") TaggedAreas.Clear();
                else { int n = Str.ToInt(s, -1); if (Cfg.MsgArea(n) != null) { if (!TaggedAreas.Remove(n)) TaggedAreas.Add(n); } }
            }
            SaveTags();
        }

        // ------------------------------------------------------------------ writing
        /// <summary>Menu types 200/201: 'To';'Subject';'AreaNum';'1|0';'Node'</summary>
        void WriteFromMenu(string data, bool forcePrivate)
        {
            var p = (data ?? "").Split(';');
            string F(int i) => i < p.Length ? p[i].Trim() : "";
            var save = MsgArea;
            if (F(2).Length > 0)
            {
                var a = Cfg.MsgArea(Str.ToInt(F(2)));
                if (a == null || !CanWrite(a)) { WL("\r\nThat message area isn't available."); return; }
                MsgArea = a;
            }
            string to = F(0);
            if (to.Length == 0 && (forcePrivate || p.Length > 1)) to = !string.IsNullOrEmpty(MsgArea?.ForceTo) ? MsgArea.ForceTo : (forcePrivate ? Cfg.SysopName : "");
            FtnAddress dest = null;
            if (F(4).Length > 0) FtnAddress.TryParse(F(4), out dest);
            WriteMessage(null, to.Length > 0 ? to : null, F(1).Length > 0 ? F(1) : null, forcePrivate, dest);
            if (F(3) != "0") MsgArea = save;
        }

        void Reply(Message orig, MessageArea area)
        {
            var save = MsgArea; MsgArea = area;
            string to = orig.From;
            FtnAddress dest = null;
            if (area.IsNet) dest = orig.Orig;
            if (area.IsEmail)
            {
                var ra = orig.Kludge("REPLYADDR") ?? orig.Kludge("REPLYTO");
                to = ra != null ? AdeptX.Mail.Rfc822.ExtractAddress(ra) : Ask("\r\nInternet address to reply to: ", 60);
                if (to.Length == 0) { MsgArea = save; return; }
            }
            var subj = orig.Subject.StartsWith("Re:", StringComparison.OrdinalIgnoreCase) ? orig.Subject : "Re: " + orig.Subject;
            WriteMessage(orig, to, subj, orig.Private || area.Is(MsgAreaFlags.ForcePrivate), dest);
            MsgArea = save;
        }

        static string Initials(string name)
        {
            var parts = (name ?? "").Split(new[] { ' ', '.', '@' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return "";
            return parts.Length == 1 ? parts[0].Substring(0, Math.Min(2, parts[0].Length)) : $"{parts[0][0]}{parts[parts.Length - 1][0]}";
        }

        public void WriteMessage(Message replyTo, string to = null, string subj = null, bool priv = false, FtnAddress dest = null)
        {
            if (MsgArea == null) { SelectMsgArea(); if (MsgArea == null) return; }
            var a = MsgArea;
            if (!CanWrite(a)) { WL("\r\nYou can't post in this area."); return; }
            Node.Activity = "Writing a message";
            WL($"\r\n{C("\x1b[1;36m")}Posting in: {a.Name}{C("\x1b[0m")}");
            // To
            if (!string.IsNullOrEmpty(a.ForceTo) && a.Is(MsgAreaFlags.Force)) to = a.ForceTo;
            if (string.IsNullOrEmpty(to))
            {
                var def = a.IsEmail ? "" : (a.IsNet ? "" : "All");
                to = Ask(PS(180, a.IsEmail ? "\r\nTo (internet address): " : $"\r\nTo [{def}]: "), a.IsEmail ? 120 : 35).Trim();
                if (to.Length == 0) to = def;
                if (to.Length == 0) return;
            }
            else WL($"To: {to}");
            string inetTo = null;
            if (a.IsEmail)
            {
                if (to.Contains("@")) inetTo = AdeptX.Mail.Rfc822.ExtractAddress(to);
                else
                {
                    var lu = Sys.Users.Find(to);
                    if (lu == null) { WL("That's not a BBS user or an internet address (user@domain)."); return; }
                    to = lu.Name;
                }
            }
            else if (!a.IsNet && !a.IsEcho && !Str.Eq(to, "All") && Sys.Users.Find(to) == null)
            {
                if (!YesNo($"\"{to}\" is not a user here. Send anyway? [y/N] ", false)) return;
            }
            // Netmail destination
            if (a.IsNet)
            {
                while (dest == null)
                {
                    var s = Ask(PS(1433, "Destination address (zone:net/node[.point]): "), 30);
                    if (s.Length == 0) return;
                    if (!FtnAddress.TryParse(s, out dest, Cfg.MainAddress)) { WL("Invalid address."); dest = null; continue; }
                    var ne = TryNodelist(dest);
                    if (ne != null) WL($"  {ne.Name}, {ne.Location} ({ne.Sysop})");
                    else if (!YesNo("Not in the nodelist. Send anyway? [y/N] ", false)) { dest = null; return; }
                }
            }
            // Subject
            if (string.IsNullOrEmpty(subj)) subj = Ask(PS(182, "Subject: "), 69).Trim();
            else { var s2 = Ask($"Subject [{subj}]: ", 69).Trim(); if (s2.Length > 0) subj = s2; }
            if (subj.Length == 0) { WL("Aborted."); return; }
            // privacy
            bool fp = a.Is(MsgAreaFlags.ForcePrivate), fpub = a.Is(MsgAreaFlags.ForcePublic);
            if (a.IsEmail || (fp && !fpub)) priv = true;
            else if (fpub && !fp) priv = false;
            else if (!a.IsEcho) priv = YesNo(PS(1434, $"Private? [{(priv ? "Y/n" : "y/N")}] "), priv);
            bool anon = a.Is(MsgAreaFlags.Anon) && YesNo("Post anonymously? [y/N] ", false);
            // body
            var quote = new List<string>();
            if (replyTo != null && YesNo(PS(1435, "Quote the original message? [Y/n] "), true))
            {
                var ini = Initials(replyTo.From);
                foreach (var l in replyTo.Body.TrimEnd('\r').Split('\r'))
                {
                    if (l.StartsWith("---") || l.StartsWith(" * Origin")) continue;
                    var t = l.TrimStart();
                    int gt = t.IndexOf('>');
                    quote.Add(gt >= 0 && gt < 5 ? " " + t : $" {ini}> {l}");
                }
                while (quote.Count > 0 && quote[quote.Count - 1].Trim().EndsWith(">")) quote.RemoveAt(quote.Count - 1);
            }
            var body = LineEditor(quote);
            if (body == null) { WL("Message aborted."); return; }

            var m = new Message
            {
                From = anon ? "Anonymous" : ((a.Is(MsgAreaFlags.RealName) || string.IsNullOrEmpty(U.Handle) || !Cfg.UseHandles) ? U.Name : U.Handle),
                To = Str.Trunc(to, 59), Subject = subj, Written = DateTime.Now, Attr = FidoAttr.Local | (priv ? FidoAttr.Private : 0),
                Body = string.Join("\r", body)
            };
            if (anon) m.XAttr |= XAttr.Anon;
            if (inetTo != null) m.Kludges.Add("INETTO " + inetTo);
            var our = a.Address ?? (dest != null ? Cfg.AkaFor(dest) : Cfg.MainAddress);
            m.Orig = our.Clone();
            if (replyTo != null)
            {
                var rid = replyTo.Kludge("MSGID"); if (rid != null) m.Kludges.Add("REPLY: " + rid);
                var rfc = replyTo.Kludge("RFC-Message-ID"); if (rfc != null && a.IsEmail) m.Kludges.Add("RFC-Message-ID: " + rfc);
            }
            if (a.IsEcho)
            {
                m.XAttr |= XAttr.Echo;
                m.Kludges.Insert(0, $"MSGID: {our} {Tosser.MsgIdSerial():x8}");
                m.Kludges.Add("CHRS: CP437 2");
            }
            if (a.IsNet)
            {
                m.XAttr |= XAttr.Net; m.Dest = dest; m.Attr |= FidoAttr.Private;
                m.Kludges.Insert(0, $"MSGID: {our} {Tosser.MsgIdSerial():x8}");
                if (IsSysop && YesNo("Crash (send directly now)? [y/N] ", false)) m.Attr |= FidoAttr.Crash;
                if (YesNo("Kill/sent (delete after sending)? [Y/n] ", true)) m.Attr |= FidoAttr.Kill;
            }
            var mb = new MessageBase(Cfg, a);
            var num = mb.Append(m);
            U.NumPosts++;
            Sys.Users.Save(U);
            L($"Posted msg #{num} in {a.Name} to {to}");
            WL($"\r\n{C("\x1b[1;32m")}Message #{num} saved.{C("\x1b[0m")}");
            // notify an online recipient (MsgToUserOn)
            foreach (var n in Sys.Nodes.Where(x => x.InUse && x.Session?.U != null && Str.Eq(x.UserName, to)))
                Sys.SendToNode(n.Number, $"*** {U.Name} just left you a message in {a.Name}.");
            if (a.IsEmail || a.IsEcho || a.IsNet) Sys.RequestMailScan?.Invoke();
        }

        NodeEntry TryNodelist(FtnAddress a)
        {
            try { return Nodelist.LoadIndex(Nodelist.IndexPath(Cfg.NodelistDir)).Find(a); } catch { return null; }
        }

        /// <summary>Line editor (word-wrapping). Returns null if aborted.</summary>
        List<string> LineEditor(List<string> quote)
        {
            var lines = new List<string>();
            int width = Math.Min(79, Math.Max(40, T.Width - 2));
            WL($"\r\n{C("\x1b[0;36m")}Enter your message. {C("\x1b[1;37m")}/S{C("\x1b[0;36m")} save, {C("\x1b[1;37m")}/A{C("\x1b[0;36m")} abort, {C("\x1b[1;37m")}/Q{C("\x1b[0;36m")} quote, {C("\x1b[1;37m")}/?{C("\x1b[0;36m")} help, or a blank line for the menu.{C("\x1b[0m")}");
            WL(C("\x1b[0;34m") + "[" + new string('-', width - 2) + "]" + C("\x1b[0m"));
            if (quote.Count > 0 && quote.Count <= 20) { foreach (var q in quote) { WL(q); lines.Add(q); } quote = new List<string>(); }
            string carry = "";
            while (true)
            {
                if (lines.Count >= 500) { WL("Message buffer full."); }
                W($"{C("\x1b[0;33m")}{lines.Count + 1,3}:{C("\x1b[0;37m")} ");
                var line = EditorLine(width - 5, ref carry);
                if (line == null) continue;
                var cmd = line.Trim().ToUpperInvariant();
                if (cmd == "/S") break;
                if (cmd == "/A") { if (YesNo(PS(172, "Abort this message? [y/N] "), false)) return null; continue; }
                if (cmd == "/Q") { foreach (var q in quote) { WL(q); lines.Add(q); } quote.Clear(); continue; }
                if (cmd == "/L") { for (int i = 0; i < lines.Count; i++) WL($"{i + 1,3}: {lines[i]}"); continue; }
                if (cmd == "/?" || cmd == "/H") { WL("/S save  /A abort  /L list  /Q quote original  /E edit line  /D delete line  /I insert before line"); continue; }
                if (cmd == "/E" || cmd == "/D" || cmd == "/I") { LineEditCmd(cmd[1], lines, width); continue; }
                if (line.Length == 0 && carry.Length == 0)
                {
                    W($"\r\n{C("\x1b[0;36m")}[S]ave [C]ontinue [L]ist [E]dit [D]elete [I]nsert [Q]uote [A]bort: {C("\x1b[0m")}");
                    int k = char.ToUpperInvariant((char)T.GetKey()); WL(((char)k).ToString());
                    switch (k)
                    {
                        case 'S': goto done;
                        case 'A': if (YesNo("Abort this message? [y/N] ", false)) return null; break;
                        case 'L': for (int i = 0; i < lines.Count; i++) WL($"{i + 1,3}: {lines[i]}"); break;
                        case 'Q': foreach (var q in quote) { WL(q); lines.Add(q); } quote.Clear(); break;
                        case 'E': case 'D': case 'I': LineEditCmd((char)k, lines, width); break;
                    }
                    continue;
                }
                lines.Add(line);
            }
        done:
            while (lines.Count > 0 && lines[lines.Count - 1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
            return lines.Count == 0 ? null : lines;
        }

        /// <summary>Reads one editor line with word-wrap; overflow word is carried to the next line.</summary>
        string EditorLine(int max, ref string carry)
        {
            var sb = new StringBuilder(carry);
            if (carry.Length > 0) W(carry);
            carry = "";
            while (true)
            {
                int k = T.GetKey();
                if (k == '\r') { WL(); return sb.ToString(); }
                if (k == 8) { if (sb.Length > 0) { sb.Length--; T.SendRaw(new byte[] { 8, 32, 8 }); } continue; }
                if (k == 9) { k = ' '; }
                if (k < 32 || k > 0xFFFF) continue;
                sb.Append((char)k); W(((char)k).ToString());
                if (sb.Length >= max)
                {
                    var s = sb.ToString();
                    int sp = s.LastIndexOf(' ');
                    if (sp > max / 3)
                    {
                        carry = s.Substring(sp + 1);
                        for (int i = 0; i < carry.Length; i++) T.SendRaw(new byte[] { 8, 32, 8 });
                        WL();
                        return s.Substring(0, sp);
                    }
                    WL(); return s;
                }
            }
        }

        void LineEditCmd(char c, List<string> lines, int width)
        {
            var s = Ask(c == 'I' ? "Insert before line #: " : c == 'D' ? "Delete line #: " : "Edit line #: ", 4, InputFlags.Numeric);
            int n = Str.ToInt(s) - 1;
            if (n < 0 || n >= lines.Count + (c == 'I' ? 1 : 0)) { WL("No such line."); return; }
            switch (c)
            {
                case 'D': lines.RemoveAt(n); break;
                case 'E': WL(lines[n]); var nl = Ask("New: ", width, InputFlags.None, lines[n]); lines[n] = nl; break;
                case 'I': var il = Ask("Text: ", width); lines.Insert(n, il); break;
            }
        }
    }
}
