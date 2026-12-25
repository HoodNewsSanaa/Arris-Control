using Android.Content;
using Android.Net;
using System.Net;

namespace ArrisControl;

internal static class AndroidNetwork
{
    static ConnectivityManager Manager => (ConnectivityManager)Android.App.Application.Context.GetSystemService(Context.ConnectivityService)!;
    static string activeKey = "";

    internal sealed record LocalLink(Network Network, LocalNetworkSnapshot Snapshot, string[] Candidates)
    {
        public string Key => Snapshot.Key;
        public string Transport => Snapshot.Transport;
    }

    static List<LocalLink> BuildLinks()
    {
        var links = new List<LocalLink>();
        foreach (var network in Manager.GetAllNetworks())
        {
            var caps = Manager.GetNetworkCapabilities(network);
            if (caps is null) continue;
            var transport = caps.HasTransport(TransportType.Ethernet) ? "Ethernet"
                : caps.HasTransport(TransportType.Wifi) ? "Wi-Fi" : "";
            if (transport.Length == 0) continue;
            var props = Manager.GetLinkProperties(network);
            if (props is null) continue;
            var addresses = new List<LocalIPv4>();
            foreach (var address in props.LinkAddresses ?? [])
            {
                var host = address.Address?.HostAddress;
                if (host is null || !IPAddress.TryParse(host, out var ip) ||
                    ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork ||
                    address.PrefixLength is < 0 or > 32) continue;
                addresses.Add(new LocalIPv4(host, address.PrefixLength));
            }
            var gateways = (props.Routes ?? [])
                .Select(route => route.Gateway?.HostAddress)
                .Where(gateway => gateway is not null && CredentialStore.IsPrivate(gateway))
                .Select(gateway => gateway!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            // Keep link-local-only or IPv4-less Ethernet/Wi-Fi networks too, so LAN diagnostics
            // can explain that an unconfigured extender LAN port has no router IPv4 address.
            var key = transport + "|" + network + "|" + string.Join(",", addresses.Select(a => a.Text)) + "|" + string.Join(",", gateways);
            var snapshot = new LocalNetworkSnapshot(key, transport, caps.HasCapability(NetCapability.Validated), addresses, gateways);
            links.Add(new LocalLink(network, snapshot, snapshot.Candidates().Take(1024).ToArray()));
        }
        return links;
    }

    internal static IReadOnlyList<LocalLink> LocalLinks() => BuildLinks();

    /// <summary>Changes whenever any Wi-Fi/Ethernet address, transport or network identity changes.</summary>
    public static string NetworkSetKey() => string.Join("||", BuildLinks().Select(l => l.Key).OrderBy(k => k, StringComparer.Ordinal));

    public static string ConnectionKey
    {
        get
        {
            var links = BuildLinks();
            if (links.Count == 0) return "";
            if (activeKey.Length > 0 && links.Any(l => l.Key == activeKey)) return activeKey;
            var picked = LocalNetworkSelection.Pick(links.Select(l => l.Snapshot), null);
            return picked?.Key ?? "";
        }
    }

    static LocalLink? Selected(List<LocalLink> links)
    {
        if (links.Count == 0) return null;
        if (activeKey.Length > 0)
        {
            var active = links.FirstOrDefault(l => l.Key == activeKey);
            if (active is not null) return active;
        }
        var picked = LocalNetworkSelection.Pick(links.Select(l => l.Snapshot), null);
        return picked is null ? null : links.First(l => l.Key == picked.Key);
    }

    public static IEnumerable<string> Gateways() => Selected(BuildLinks())?.Snapshot.Gateways ?? [];

    public static bool IsOnLocalSubnet(string address) => Selected(BuildLinks())?.Snapshot.OnSubnet(address) ?? false;

    /// <summary>
    /// Binds the process to the local Wi-Fi/Ethernet network that should reach the target router
    /// address. Without a target, the best usable local network (validated/default first) is used.
    /// </summary>
    public static void UseLocal(string? targetAddress = null)
    {
        var links = BuildLinks();
        if (links.Count == 0)
            throw new RouterException("Connect this phone to the Arris Wi-Fi or a local Ethernet/LAN network first. If Android says there is no Internet, choose to stay connected. The app cannot repair Wi-Fi authentication or DHCP failures.");
        var picked = LocalNetworkSelection.Pick(links.Select(l => l.Snapshot), targetAddress);
        if (picked is null) throw new RouterException("No local Wi-Fi/Ethernet network is available.");
        if (!picked.HasPrivateIPv4)
            throw new RouterException(picked.HasLinkLocalIPv4
                ? LocalNetworkSelection.LinkLocalOnlyMessage
                : "The connected local network has no IPv4 address. Check Wi-Fi/Ethernet DHCP or connect to the Arris Wi-Fi.");
        Bind(links.First(l => l.Key == picked.Key));
    }

    public static void UseNetwork(string key)
    {
        var link = BuildLinks().FirstOrDefault(l => l.Key == key)
            ?? throw new RouterException("The local network changed. Reconnect to the router's Wi-Fi or Ethernet network and try again.");
        if (!link.Snapshot.HasPrivateIPv4)
            throw new RouterException(link.Snapshot.HasLinkLocalIPv4 ? LocalNetworkSelection.LinkLocalOnlyMessage
                : "The selected local network has no IPv4 address.");
        Bind(link);
    }

    static void Bind(LocalLink link)
    {
        if (!Manager.BindProcessToNetwork(link.Network))
            throw new RouterException("Android could not bind local requests to the " + link.Transport + " network. Reconnect it and try again.");
        activeKey = link.Key;
    }

    public static void UseInternet()
    {
        activeKey = "";
        Manager.BindProcessToNetwork(null);
    }

    public static IPAddress AddressForRouter(IPAddress router)
    {
        var target = router.ToString();
        UseLocal(target);
        var selected = Selected(BuildLinks()) ?? throw new RouterException("The phone needs an IPv4 address on the selected router's local network.");
        var local = selected.Snapshot.Addresses.FirstOrDefault(a => a.IsPrivate && a.IsOnSubnet(target))?.Address;
        if (local is not null) return IPAddress.Parse(local);
        throw new RouterException("The phone needs an IPv4 address on the selected router's local network.");
    }

    public static string Status()
    {
        var links = BuildLinks();
        var active = Selected(links)?.Key ?? activeKey;
        return LocalNetworkSelection.Describe(links.Select(l => l.Snapshot).ToList(), active);
    }

    public static IEnumerable<string> Candidates()
    {
        var selected = Selected(BuildLinks());
        foreach (var candidate in selected?.Candidates ?? []) yield return candidate;
    }
}
