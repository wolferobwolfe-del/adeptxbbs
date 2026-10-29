// AdeptXBBS for Windows - (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software.
// Command-line maintenance: users (uNuke/UserMod style) and message base packing (XMSG style).
using System;
using System.Linq;
using AdeptX.Config;
using AdeptX.Data;
using AdeptX.Util;

namespace AdeptX.Server
{
    public static class Tools
    {
        public static int User(AdeptConfig cfg, string[] a)
        {
            var ub = new UserBase(cfg.Root, cfg.PackedStructs);
            var cmd = a.Length > 0 ? a[0].ToUpperInvariant() : "LIST";
            string Arg(int i) => i < a.Length ? a[i] : null;
            switch (cmd)
            {
                case "LIST":
                    Console.WriteLine($"Users file: {ub.FileName} ({ub.Count} records, {ub.RecordSize} bytes each)");
                    Console.WriteLine(" Rec  ID    Name                           Sec1/Sec2  Grp  Calls  Last call");
                    foreach (var u in ub.All())
                        Console.WriteLine($"{u.RecordNo,4} {u.UserId,5}  {Str.PadR(u.Name, 30)} {u.Sec1,4}/{u.Sec2,-4} {u.Group,4} {u.NumCalls,6}  {UnixTime.FromUnix(u.LastLogon):yyyy-MM-dd}{(u.Deleted ? "  [deleted]" : "")}{(u.Has(UA.LockedOut) ? " [locked]" : "")}");
                    return 0;
                case "ADD":
                    {
                        // USER ADD "Name" password [group]
                        if (Arg(1) == null || Arg(2) == null) { Console.WriteLine("USER ADD \"Full Name\" password [group]"); return 1; }
                        if (ub.Find(Arg(1)) != null) { Console.WriteLine("User exists."); return 1; }
                        var u = ub.Create(Arg(1));
                        u.SetPassword(Arg(2));
                        int g = Str.ToInt(Arg(3), cfg.NewUserGroup);
                        ApplyGroup(cfg, u, g);
                        u.ReAsked = true;
                        ub.Save(u);
                        Console.WriteLine($"Created {u.Name} (record {u.RecordNo}, group {g}, sec {u.Sec1}/{u.Sec2}).");
                        return 0;
                    }
                case "PASSWORD":
                    {
                        var u = ub.Find(Arg(1) ?? "");
                        if (u == null || Arg(2) == null) { Console.WriteLine("USER PASSWORD \"Full Name\" newpassword"); return 1; }
                        u.SetPassword(Arg(2)); ub.Save(u); Console.WriteLine("Password set."); return 0;
                    }
                case "SYSOP":
                    {
                        var u = ub.Find(Arg(1) ?? "");
                        if (u == null) { Console.WriteLine("USER SYSOP \"Full Name\""); return 1; }
                        ApplyGroup(cfg, u, cfg.Groups.Count > 0 ? cfg.Groups.Max(x => x.Number) : 100);
                        u.Sec1 = Math.Max(u.Sec1, 100); u.Sec2 = Math.Max(u.Sec2, 100); u.Flags1 = u.Flags2 = 0xFFFFFFFF;
                        ub.Save(u); Console.WriteLine($"{u.Name} is now a sysop ({u.Sec1}/{u.Sec2})."); return 0;
                    }
                case "GROUP":
                    {
                        var u = ub.Find(Arg(1) ?? "");
                        if (u == null || Arg(2) == null) { Console.WriteLine("USER GROUP \"Full Name\" groupnumber"); return 1; }
                        ApplyGroup(cfg, u, Str.ToInt(Arg(2))); ub.Save(u); Console.WriteLine($"{u.Name}: group {u.Group}, sec {u.Sec1}/{u.Sec2}."); return 0;
                    }
                case "LOCK": case "UNLOCK": case "DELETE": case "UNDELETE":
                    {
                        var u = ub.Find(Arg(1) ?? "") ?? ub.All().FirstOrDefault(x => Str.Eq(x.Name, Arg(1) ?? ""));
                        if (u == null) { Console.WriteLine($"USER {cmd} \"Full Name\""); return 1; }
                        if (cmd == "LOCK") u.Set(UA.LockedOut, true); else if (cmd == "UNLOCK") u.Set(UA.LockedOut, false);
                        else u.Set(UA.Deleted, cmd == "DELETE");
                        ub.Save(u); Console.WriteLine("Done."); return 0;
                    }
                default:
                    Console.WriteLine("USER LIST | ADD \"Name\" pw [group] | PASSWORD \"Name\" pw | SYSOP \"Name\" | GROUP \"Name\" n | LOCK|UNLOCK|DELETE|UNDELETE \"Name\"");
                    return 1;
            }
        }

        static void ApplyGroup(AdeptConfig cfg, UserRecord u, int groupNum)
        {
            var g = cfg.Group(groupNum);
            u.Group = groupNum;
            if (g == null) { u.Sec1 = u.Sec2 = (uint)groupNum; u.TimePerDay = 60; u.DlKPerDay = u.UlKPerDay = 5000; return; }
            u.Sec1 = g.Sec1; u.Sec2 = g.Sec2; u.Flags1 = g.Flags1; u.Flags2 = g.Flags2; u.TimePerDay = g.MinutesPerDay; u.TimePerCall = g.MinutesPerCall;
            u.MaxBankTime = (int)g.MaxBankTime; u.UlKPerDay = g.MaxUKPerDay; u.DlKPerDay = g.MaxDKPerDay;
        }

        /// <summary>PACK [area#|ALL] [keepLast] [maxAgeDays]</summary>
        public static int Pack(AdeptConfig cfg, string[] a)
        {
            var which = a.Length > 0 ? a[0] : "ALL";
            int keep = a.Length > 1 ? Str.ToInt(a[1]) : 0, days = a.Length > 2 ? Str.ToInt(a[2]) : 0;
            var areas = Str.Eq(which, "ALL") ? cfg.MsgAreas : cfg.MsgAreas.Where(x => x.Number == Str.ToInt(which)).ToList();
            int total = 0;
            foreach (var area in areas)
            {
                try
                {
                    int n = new MessageBase(cfg, area).Pack(keep, days);
                    if (n > 0) Log.Info("Pack", $"{area.Name}: removed {n} message(s)");
                    total += n;
                }
                catch (Exception ex) { Log.Error("Pack", $"{area.Name}: {ex.Message}"); }
            }
            Log.Info("Pack", $"Packed {areas.Count} area(s), {total} message(s) removed.");
            return 0;
        }
    }
}
