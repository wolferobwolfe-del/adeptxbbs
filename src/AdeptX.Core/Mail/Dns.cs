// AdeptXBBS for Windows - (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software.
// Tiny DNS client for MX lookups (used only for direct-to-MX delivery when no smarthost is set).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using AdeptX.Util;

namespace AdeptX.Mail
{
    public static class MxResolver
    {
        public static List<IPAddress> SystemDnsServers()
        {
            var r = new List<IPAddress>();
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up))
                    foreach (var d in ni.GetIPProperties().DnsAddresses)
                        if (!r.Contains(d) && !(d.AddressFamily == AddressFamily.InterNetworkV6 && d.IsIPv6SiteLocal)) r.Add(d);
            }
            catch { }
            if (r.Count == 0)
            {
                try
                {
                    foreach (var l in System.IO.File.ReadAllLines("/etc/resolv.conf"))
                        if (l.StartsWith("nameserver") && IPAddress.TryParse(l.Substring(10).Trim(), out var ip)) r.Add(ip);
                }
                catch { }
            }
            return r;
        }

        /// <summary>Returns MX host names ordered by preference; falls back to the domain itself (implicit MX).</summary>
        public static List<string> Lookup(string domain, string dnsServer = null)
        {
            var servers = new List<IPAddress>();
            if (!string.IsNullOrWhiteSpace(dnsServer) && IPAddress.TryParse(dnsServer, out var ds)) servers.Add(ds);
            servers.AddRange(SystemDnsServers());
            foreach (var srv in servers)
            {
                try
                {
                    var res = Query(srv, domain, 15);
                    if (res != null) return res.Count > 0 ? res.OrderBy(x => x.pref).Select(x => x.host).ToList() : new List<string> { domain };
                }
                catch (Exception ex) { Log.Debug("DNS", $"{srv}: {ex.Message}"); }
            }
            return new List<string> { domain };
        }

        static List<(int pref, string host)> Query(IPAddress server, string name, ushort qtype)
        {
            var id = (ushort)new Random().Next(1, 65535);
            var q = new List<byte> { (byte)(id >> 8), (byte)id, 0x01, 0x00, 0, 1, 0, 0, 0, 0, 0, 0 };
            foreach (var label in name.TrimEnd('.').Split('.')) { var b = Encoding.ASCII.GetBytes(label); q.Add((byte)b.Length); q.AddRange(b); }
            q.Add(0); q.Add(0); q.Add((byte)qtype); q.Add(0); q.Add(1);
            using (var u = new UdpClient(server.AddressFamily))
            {
                u.Client.ReceiveTimeout = 4000;
                u.Send(q.ToArray(), q.Count, new IPEndPoint(server, 53));
                var ep = new IPEndPoint(IPAddress.Any, 0);
                var resp = u.Receive(ref ep);
                if (resp.Length < 12 || resp[0] != (byte)(id >> 8) || resp[1] != (byte)id) throw new Exception("bad DNS response id");
                int rcode = resp[3] & 0x0F;
                if (rcode == 3) return new List<(int, string)>();   // NXDOMAIN -> no MX
                if (rcode != 0) throw new Exception("DNS rcode " + rcode);
                int qd = (resp[4] << 8) | resp[5], an = (resp[6] << 8) | resp[7];
                int pos = 12;
                for (int i = 0; i < qd; i++) { ReadName(resp, ref pos); pos += 4; }
                var r = new List<(int, string)>();
                for (int i = 0; i < an; i++)
                {
                    ReadName(resp, ref pos);
                    int type = (resp[pos] << 8) | resp[pos + 1]; int rdlen = (resp[pos + 8] << 8) | resp[pos + 9]; pos += 10;
                    if (type == 15) { int pref = (resp[pos] << 8) | resp[pos + 1]; int p2 = pos + 2; r.Add((pref, ReadName(resp, ref p2))); }
                    pos += rdlen;
                }
                return r;
            }
        }
        static string ReadName(byte[] b, ref int pos)
        {
            var parts = new List<string>(); int jumps = 0; int p = pos; bool jumped = false;
            while (true)
            {
                int len = b[p];
                if (len == 0) { p++; break; }
                if ((len & 0xC0) == 0xC0)
                {
                    int ptr = ((len & 0x3F) << 8) | b[p + 1];
                    if (!jumped) pos = p + 2;
                    jumped = true; p = ptr; if (++jumps > 20) break; continue;
                }
                parts.Add(Encoding.ASCII.GetString(b, p + 1, len)); p += len + 1;
            }
            if (!jumped) pos = p;
            return string.Join(".", parts);
        }
    }
}
