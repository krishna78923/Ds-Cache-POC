using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Banking.UserProfiles.Contracts;

/// <summary>Resolves "host:port" strings (docker service names or IPs) for Orleans endpoint configuration.</summary>
public static class EndpointParser
{
    public static IPEndPoint Resolve(string hostPort)
    {
        var i = hostPort.LastIndexOf(':');
        if (i <= 0) throw new FormatException($"Expected host:port but got '{hostPort}'");
        return new IPEndPoint(ResolveHost(hostPort[..i]), int.Parse(hostPort[(i + 1)..]));
    }

    public static IPAddress ResolveHost(string host)
    {
        if (IPAddress.TryParse(host, out var ip)) return ip;
        Exception? last = null;
        for (var attempt = 0; attempt < 15; attempt++) // container DNS can lag startup order
        {
            try
            {
                var found = Dns.GetHostAddresses(host).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
                if (found is not null) return found;
            }
            catch (Exception ex) { last = ex; }
            Thread.Sleep(1000);
        }
        throw new InvalidOperationException($"Cannot resolve host '{host}'", last);
    }

    /// <summary>The address other silos use to reach this one: explicit config, else first non-loopback IPv4, else loopback.</summary>
    public static IPAddress ResolveAdvertised(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured)) return ResolveHost(configured);
        var nic = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address)
            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
        return nic ?? IPAddress.Loopback;
    }
}
