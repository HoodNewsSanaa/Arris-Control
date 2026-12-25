using System.Net;
using System.Net.Sockets;

namespace ArrisControl;

/// <summary>One IPv4 address attached to a local Wi-Fi or Ethernet network.</summary>
internal sealed record LocalIPv4(string Address, int PrefixLength)
{
    public string Text => Address + "/" + PrefixLength;

    public bool IsPrivate => CredentialStore.IsPrivate(Address) && PrefixLength is >= 1 and <= 30;

    public bool IsLinkLocal
    {
        get
        {
            if (PrefixLength is < 16 or > 32 || !IPAddress.TryParse(Address, out var ip) ||
                ip.AddressFamily != AddressFamily.InterNetwork) return false;
            var bytes = ip.GetAddressBytes();
            return bytes[0] == 169 && bytes[1] == 254;
        }
    }

    public bool IsOnSubnet(string address)
    {
        if (!IsPrivate || !CredentialStore.IsPrivate(address) ||
            string.Equals(Address, address, StringComparison.OrdinalIgnoreCase)) return false;
        var local = IPAddress.Parse(Address).GetAddressBytes();
        var target = IPAddress.Parse(address).GetAddressBytes();
        return Enumerable.Range(0, PrefixLength).All(i =>
            (local[i / 8] & (128 >> (i % 8))) == (target[i / 8] & (128 >> (i % 8))));
    }
}

/// <summary>
/// Portable description of one active local network. AndroidNetwork fills it from
/// ConnectivityManager; tests exercise selection and display without any Android or router access.
/// </summary>
internal sealed record LocalNetworkSnapshot(
    string Key,
    string Transport,
    bool Validated,
    IReadOnlyList<LocalIPv4> Addresses,
    IReadOnlyList<string> Gateways)
{
    public bool HasPrivateIPv4 => Addresses.Any(a => a.IsPrivate);
    public bool HasLinkLocalIPv4 => Addresses.Any(a => a.IsLinkLocal);
    public LocalIPv4? Primary => Addresses.FirstOrDefault(a => a.IsPrivate) ?? Addresses.FirstOrDefault();
    public string PrimaryAddress => Primary?.Text ?? "no IPv4 address";

    public bool OnSubnet(string address) => Addresses.Any(a => a.IsPrivate && a.IsOnSubnet(address));

    public IReadOnlyList<string> Candidates()
    {
        var candidates = new List<string>();
        foreach (var gateway in Gateways.Where(CredentialStore.IsPrivate)) candidates.Add(gateway);
        foreach (var address in Addresses.Where(a => a.IsPrivate))
        {
            var mask = PrefixToMask(address.PrefixLength);
            foreach (var candidate in RouterDiscovery.SubnetCandidates(address.Address, mask)) candidates.Add(candidate);
        }
        return candidates.Where(CredentialStore.IsPrivate).Distinct(StringComparer.Ordinal).Take(1024).ToArray();
    }

    static string PrefixToMask(int prefix)
    {
        var mask = prefix == 0 ? 0u : uint.MaxValue << (32 - prefix);
        return new IPAddress(new byte[] { (byte)(mask >> 24), (byte)(mask >> 16), (byte)(mask >> 8), (byte)mask }).ToString();
    }
}

internal static class LocalNetworkSelection
{
    public const string LinkLocalOnlyMessage =
        "Only a link-local IPv4 address (169.254.x.x) or no IPv4 address was assigned on this local network. " +
        "An unconfigured extender LAN port behaves this way; use direct Bluetooth pairing for a new satellite. " +
        "LAN/WOBA needs a router-assigned IPv4 address through DHCP.";

    /// <summary>
    /// Picks a network with a private IPv4 address. When a target router address is supplied,
    /// a network on that router's subnet wins even if another interface has the default route.
    /// Networks with only link-local IPv4 are returned only when nothing usable exists so callers
    /// can explain the problem.
    /// </summary>
    public static LocalNetworkSnapshot? Pick(IEnumerable<LocalNetworkSnapshot> networks, string? targetAddress = null)
    {
        var list = networks.ToList();
        if (list.Count == 0) return null;
        var usable = list.Where(n => n.HasPrivateIPv4).ToList();
        return (usable.Count > 0 ? usable : list).OrderByDescending(n => Score(n, targetAddress)).First();
    }

    static int Score(LocalNetworkSnapshot network, string? targetAddress)
    {
        var score = network.HasPrivateIPv4 ? 1000 : 0;
        if (!string.IsNullOrWhiteSpace(targetAddress) && network.OnSubnet(targetAddress.Trim())) score += 50000;
        if (network.Validated) score += 100;
        // Ethernet only breaks ties; a subnet match or validated network outranks transport.
        if (string.Equals(network.Transport, "Ethernet", StringComparison.OrdinalIgnoreCase)) score += 10;
        if (network.HasPrivateIPv4) score += Math.Max(0, 30 - network.Primary!.PrefixLength);
        return score;
    }

    public static string Describe(IReadOnlyList<LocalNetworkSnapshot> networks, string? activeKey = null)
    {
        if (networks.Count == 0)
            return "No Wi-Fi or Ethernet local network.\nConnect to the Arris Wi-Fi or an Ethernet/LAN adapter.";
        var usable = networks.Where(n => n.HasPrivateIPv4).ToList();
        if (usable.Count == 0)
        {
            return networks.Any(n => n.HasLinkLocalIPv4)
                ? "Local network has only a link-local IPv4 address (169.254.x.x).\nDirect Bluetooth pairing works; LAN/WOBA needs a router DHCP address."
                : "Local network has no IPv4 address.\nCheck the Wi-Fi/Ethernet connection and DHCP.";
        }
        var active = usable.FirstOrDefault(n => n.Key == activeKey) ?? Pick(usable, null)!;
        var status = active.Transport.ToUpperInvariant() + " / " + active.PrimaryAddress + "\n" +
            (active.Validated ? "Internet available · local control ready" : "No validated Internet · local control available");
        if (usable.Count > 1) status += " · " + usable.Count + " local networks";
        return status;
    }
}
