using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace LanMessenger.Core.Networking;

public static class NetworkAddresses
{
    public static IReadOnlyList<string> LocalIPv4()
    {
        var result = new List<string>();
        try
        {
            foreach (var nic in UsableInterfaces())
            {
                foreach (var addr in nic.GetIPProperties().UnicastAddresses)
                {
                    if (IsLanAddress(addr.Address))
                        result.Add(addr.Address.ToString());
                }
            }
        }
        catch (NetworkInformationException)
        {
            // Interface enumeration can fail in restricted environments; loopback still works.
        }

        if (result.Count == 0)
            result.Add(IPAddress.Loopback.ToString());
        return result.Distinct().ToList();
    }

    public static IReadOnlyList<IPAddress> BroadcastAddresses()
    {
        var result = new List<IPAddress> { IPAddress.Broadcast };
        try
        {
            foreach (var nic in UsableInterfaces())
            {
                foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    if (!IsLanAddress(unicast.Address) || unicast.IPv4Mask is null)
                        continue;
                    var ip = unicast.Address.GetAddressBytes();
                    var mask = unicast.IPv4Mask.GetAddressBytes();
                    var broadcast = new byte[4];
                    for (var i = 0; i < 4; i++)
                        broadcast[i] = (byte)(ip[i] | (mask[i] ^ 0xFF));
                    result.Add(new IPAddress(broadcast));
                }
            }
        }
        catch (NetworkInformationException)
        {
        }
        return result.Distinct().ToList();
    }

    /// <summary>Our own LAN subnets, so a peer address that is directly routable can be preferred.</summary>
    public static IReadOnlyList<IPNetwork> LocalNetworks()
    {
        var result = new List<IPNetwork>();
        try
        {
            foreach (var nic in UsableInterfaces())
            {
                foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    if (!IsLanAddress(unicast.Address) || unicast.IPv4Mask is null)
                        continue;
                    if (IPNetwork.TryParse($"{unicast.Address}/{unicast.IPv4Mask}", out var network))
                        result.Add(network);
                }
            }
        }
        catch (NetworkInformationException)
        {
        }
        return result;
    }

    /// <summary>
    /// Address to connect to for a discovered peer. Link-local (169.254/16) and loopback entries are
    /// ignored unless nothing else is left, and an address inside one of our own subnets wins: a peer
    /// advertises every interface it has, including ones this machine cannot reach.
    /// </summary>
    public static string? BestPeerAddress(IEnumerable<string>? addresses, IReadOnlyList<IPNetwork>? localNetworks = null)
    {
        var candidates = (addresses ?? [])
            .Select(a => IPAddress.TryParse(a, out var ip) ? ip : null)
            .Where(ip => ip is not null && ip.AddressFamily == AddressFamily.InterNetwork)
            .Cast<IPAddress>()
            .ToList();
        if (candidates.Count == 0)
            return null;

        var usable = candidates.Where(IsLanAddress).ToList();
        if (usable.Count == 0)
            return candidates[0].ToString();

        var networks = localNetworks ?? LocalNetworks();
        var sameSubnet = usable.FirstOrDefault(ip => networks.Any(n => n.Contains(ip)));
        return (sameSubnet ?? usable[0]).ToString();
    }

    /// <summary>A routable LAN address: IPv4, not loopback and not link-local.</summary>
    public static bool IsLanAddress(IPAddress address) =>
        address.AddressFamily == AddressFamily.InterNetwork &&
        !IPAddress.IsLoopback(address) &&
        !IsLinkLocal(address);

    /// <summary>169.254.0.0/16 - IPv4 auto-configuration, also what a sleeping adapter keeps.</summary>
    public static bool IsLinkLocal(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return bytes.Length == 4 && bytes[0] == 169 && bytes[1] == 254;
    }

    /// <summary>
    /// Up, non-loopback interfaces only, and no tunnels: a disconnected or half-configured virtual
    /// adapter (Tailscale utun, VPN) reports itself up while it cannot carry LAN traffic.
    /// </summary>
    private static IEnumerable<NetworkInterface> UsableInterfaces() =>
        NetworkInterface.GetAllNetworkInterfaces().Where(nic =>
            nic.OperationalStatus == OperationalStatus.Up &&
            nic.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
            nic.NetworkInterfaceType != NetworkInterfaceType.Tunnel);
}
