// AdeptXBBS for Windows - (C)opyright 2026 by Robert Wolfe & Lone Wolfe Software.
// Dual-stack (IPv4 + IPv6) networking helpers shared by every server and client in AdeptX.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace AdeptX.Util
{
    public static class Net
    {
        public static bool OsSupportsIPv6 => Socket.OSSupportsIPv6;
        public static bool OsSupportsIPv4 => Socket.OSSupportsIPv4;

        /// <summary>
        /// Parse "host", "host:port", "1.2.3.4:port", "[2001:db8::1]:port", "2001:db8::1" (bare v6, no port).
        /// </summary>
        public static (string host, int port) SplitHostPort(string s, int defPort)
        {
            s = (s ?? "").Trim();
            if (s.StartsWith("["))
            {
                int close = s.IndexOf(']');
                if (close > 0)
                {
                    var h = s.Substring(1, close - 1);
                    var rest = s.Substring(close + 1);
                    if (rest.StartsWith(":") && int.TryParse(rest.Substring(1), out int p)) return (h, p);
                    return (h, defPort);
                }
            }
            int colons = s.Count(c => c == ':');
            if (colons == 1)
            {
                int i = s.LastIndexOf(':');
                if (int.TryParse(s.Substring(i + 1), out int p)) return (s.Substring(0, i), p);
                return (s.Substring(0, i), defPort);
            }
            return (s, defPort);   // hostname, IPv4, or bare IPv6 literal
        }

        /// <summary>host:port with IPv6 literals bracketed.</summary>
        public static string HostPort(string host, int port) => host.Contains(":") && !host.StartsWith("[") ? $"[{host}]:{port}" : $"{host}:{port}";

        public static string FormatEndpoint(EndPoint ep)
        {
            if (ep is IPEndPoint ip)
            {
                var a = ip.Address;
                if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
                return a.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{a}]:{ip.Port}" : $"{a}:{ip.Port}";
            }
            return ep?.ToString() ?? "?";
        }
        public static IPAddress RemoteIp(Socket s)
        {
            try
            {
                var a = ((IPEndPoint)s.RemoteEndPoint).Address;
                return a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a;
            }
            catch { return IPAddress.None; }
        }

        /// <summary>
        /// Creates listening sockets for a bind spec. Bind may be:
        ///   "*" / "" / "0.0.0.0" / "::"  -> all interfaces, IPv4 and IPv6 (dual-mode IPv6 socket,
        ///                                   or separate v4+v6 sockets if dual-mode isn't available)
        ///   comma-separated list of addresses ("192.168.1.5, 2001:db8::5")
        /// </summary>
        public static List<Socket> Listen(string bind, int port, bool allowV6 = true, int backlog = 64)
        {
            var result = new List<Socket>();
            var specs = (bind ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim().Trim('[', ']')).ToList();
            bool any = specs.Count == 0 || specs.Any(x => x == "*" || x == "0.0.0.0" || x == "::" || Str.Eq(x, "any"));
            if (any)
            {
                bool v6Only = specs.Count > 0 && specs.All(x => x == "::");
                bool v4Only = specs.Count > 0 && specs.All(x => x == "0.0.0.0");
                if (v4Only && allowV6) { v4Only = false; }   // 0.0.0.0 default + IPv6=yes => dual stack
                if (allowV6 && OsSupportsIPv6 && !v4Only)
                {
                    try
                    {
                        var s6 = new Socket(AddressFamily.InterNetworkV6, SocketType.Stream, ProtocolType.Tcp);
                        try { s6.DualMode = !v6Only; } catch { }
                        s6.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, false);
                        s6.Bind(new IPEndPoint(IPAddress.IPv6Any, port));
                        s6.Listen(backlog);
                        result.Add(s6);
                        bool dual = false; try { dual = s6.DualMode; } catch { }
                        if (dual || v6Only) return result;
                    }
                    catch (Exception ex) { Log.Warn("Net", $"IPv6 listen on port {port} failed ({ex.Message}); using IPv4 only."); }
                }
                if (OsSupportsIPv4)
                {
                    try
                    {
                        var s4 = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                        s4.Bind(new IPEndPoint(IPAddress.Any, port));
                        s4.Listen(backlog);
                        result.Add(s4);
                    }
                    catch (Exception ex) { if (result.Count == 0) throw; Log.Debug("Net", "IPv4 extra listen: " + ex.Message); }
                }
                return result;
            }
            foreach (var spec in specs)
            {
                if (!IPAddress.TryParse(spec, out var ip)) { Log.Warn("Net", "Bad bind address " + spec); continue; }
                if (ip.AddressFamily == AddressFamily.InterNetworkV6 && !allowV6) continue;
                var s = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                if (ip.AddressFamily == AddressFamily.InterNetworkV6) { try { s.DualMode = false; } catch { } }
                s.Bind(new IPEndPoint(ip, port));
                s.Listen(backlog);
                result.Add(s);
            }
            return result;
        }

        /// <summary>Accept loop over one or more listening sockets; runs on background threads.</summary>
        public static void AcceptLoop(List<Socket> listeners, Action<Socket> onClient, CancellationToken ct, string name)
        {
            foreach (var l in listeners)
            {
                var ls = l;
                var t = new Thread(() =>
                {
                    while (!ct.IsCancellationRequested)
                    {
                        Socket c;
                        try { c = ls.Accept(); }
                        catch (ObjectDisposedException) { break; }
                        catch (SocketException) { if (ct.IsCancellationRequested) break; Thread.Sleep(100); continue; }
                        try { c.NoDelay = true; } catch { }
                        ThreadPool.QueueUserWorkItem(_ =>
                        {
                            try { onClient(c); }
                            catch (Exception ex) { Log.Error(name, ex); try { c.Close(); } catch { } }
                        });
                    }
                }) { IsBackground = true, Name = name + " accept " + FormatEndpoint(ls.LocalEndPoint) };
                t.Start();
                ct.Register(() => { try { ls.Close(); } catch { } });
                Log.Info(name, "Listening on " + FormatEndpoint(ls.LocalEndPoint) + (ls.AddressFamily == AddressFamily.InterNetworkV6 && SafeDual(ls) ? " (IPv4+IPv6)" : ""));
            }
        }
        static bool SafeDual(Socket s) { try { return s.DualMode; } catch { return false; } }

        /// <summary>
        /// Resolve host to all A/AAAA records and try each (IPv6 first, interleaved with IPv4,
        /// RFC 8305-style) until one connects. Returns a connected socket.
        /// </summary>
        public static Socket Connect(string host, int port, int timeoutMs = 30000, bool preferV6 = true)
        {
            IPAddress[] addrs;
            if (IPAddress.TryParse(host.Trim('[', ']'), out var lit)) addrs = new[] { lit };
            else addrs = Dns.GetHostAddresses(host);
            if (addrs.Length == 0) throw new SocketException((int)SocketError.HostNotFound);
            var v6 = addrs.Where(a => a.AddressFamily == AddressFamily.InterNetworkV6 && OsSupportsIPv6).ToList();
            var v4 = addrs.Where(a => a.AddressFamily == AddressFamily.InterNetwork && OsSupportsIPv4).ToList();
            var order = new List<IPAddress>();
            var first = preferV6 ? v6 : v4; var second = preferV6 ? v4 : v6;
            for (int i = 0; i < Math.Max(first.Count, second.Count); i++)
            {
                if (i < first.Count) order.Add(first[i]);
                if (i < second.Count) order.Add(second[i]);
            }
            Exception last = null;
            int perTry = Math.Max(3000, timeoutMs / Math.Max(1, order.Count));
            foreach (var ip in order)
            {
                var s = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    var ar = s.BeginConnect(new IPEndPoint(ip, port), null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(perTry)) { s.Close(); last = new TimeoutException($"connect {ip} timed out"); continue; }
                    s.EndConnect(ar);
                    s.NoDelay = true;
                    return s;
                }
                catch (Exception ex) { last = ex; try { s.Close(); } catch { } }
            }
            throw last ?? new SocketException((int)SocketError.HostUnreachable);
        }
    }
}
