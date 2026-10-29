// AdeptXBBS for Windows - (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software.
using System;
using System.Globalization;

namespace AdeptX.Ftn
{
    /// <summary>A 5D FidoNet-technology address: zone:net/node.point@domain</summary>
    public sealed class FtnAddress : IEquatable<FtnAddress>
    {
        public ushort Zone, Net, Node, Point;
        public string Domain = "";

        public FtnAddress() { }
        public FtnAddress(int z, int n, int f, int p = 0, string d = "")
        { Zone = (ushort)z; Net = (ushort)n; Node = (ushort)f; Point = (ushort)p; Domain = d ?? ""; }

        public FtnAddress Clone() => new FtnAddress(Zone, Net, Node, Point, Domain);
        public FtnAddress Boss => new FtnAddress(Zone, Net, Node, 0, Domain);
        public bool IsPoint => Point != 0;

        /// <summary>Parse "1:261/20", "1:261/20.0@fidonet", "261/20" (with default zone), "20" relative etc.</summary>
        public static bool TryParse(string s, out FtnAddress a, FtnAddress rel = null)
        {
            a = null;
            if (string.IsNullOrWhiteSpace(s)) return false;
            s = s.Trim();
            string dom = "";
            int at = s.IndexOf('@');
            if (at >= 0) { dom = s.Substring(at + 1); s = s.Substring(0, at); }
            int zone = rel?.Zone ?? 0, net = rel?.Net ?? 0, node = rel?.Node ?? 0, point = 0;
            try
            {
                int colon = s.IndexOf(':');
                if (colon >= 0) { zone = int.Parse(s.Substring(0, colon), CultureInfo.InvariantCulture); s = s.Substring(colon + 1); }
                int slash = s.IndexOf('/');
                if (slash >= 0) { net = int.Parse(s.Substring(0, slash), CultureInfo.InvariantCulture); s = s.Substring(slash + 1); }
                else if (colon >= 0) return false;
                int dot = s.IndexOf('.');
                if (dot >= 0) { point = int.Parse(s.Substring(dot + 1), CultureInfo.InvariantCulture); s = s.Substring(0, dot); }
                if (s.Length > 0) node = int.Parse(s, CultureInfo.InvariantCulture);
                else if (slash >= 0) return false;
            }
            catch { return false; }
            if (zone < 0 || net < 0 || node < 0 || point < 0 || zone > 65535 || net > 65535 || node > 65535 || point > 65535) return false;
            a = new FtnAddress(zone, net, node, point, dom.Length > 0 ? dom : (rel?.Domain ?? ""));
            return true;
        }
        public static FtnAddress Parse(string s) => TryParse(s, out var a) ? a : throw new FormatException("Bad FTN address: " + s);

        /// <summary>Parse Adept's dotted route mask "1.343.108.*.FidoNet" — returns pattern parts.</summary>
        public static bool MatchDotted(string mask, FtnAddress a)
        {
            var p = mask.Split('.');
            string[] v = { a.Zone.ToString(), a.Net.ToString(), a.Node.ToString(), a.Point.ToString(), a.Domain ?? "" };
            for (int i = 0; i < p.Length && i < 5; i++)
            {
                if (p[i] == "*" || p[i].Length == 0) continue;
                if (i == 4) { if (!string.Equals(p[i], v[i], StringComparison.OrdinalIgnoreCase) && v[i].Length > 0) return false; continue; }
                if (p[i] != v[i]) return false;
            }
            return true;
        }

        public string ToString4D() => $"{Zone}:{Net}/{Node}" + (Point != 0 ? "." + Point : "");
        public string ToString5D() => $"{Zone}:{Net}/{Node}.{Point}" + (Domain.Length > 0 ? "@" + Domain : "");
        public override string ToString() => ToString4D() + (Domain.Length > 0 ? "@" + Domain : "");
        public string ToString3D() => $"{Zone}:{Net}/{Node}";

        public bool Equals(FtnAddress o) => o != null && Zone == o.Zone && Net == o.Net && Node == o.Node && Point == o.Point;
        public override bool Equals(object obj) => Equals(obj as FtnAddress);
        public override int GetHashCode() => (Zone << 24) ^ (Net << 12) ^ (Node << 4) ^ Point;
        public bool SameNode(FtnAddress o) => o != null && Zone == o.Zone && Net == o.Net && Node == o.Node;
    }
}
