namespace ArrisControl;

/// <summary>
/// Portable tests for local Wi-Fi/Ethernet selection, link-local diagnostics, candidate
/// generation and status text. No Android APIs, sockets or router requests are used.
/// </summary>
internal static class LocalNetworkSelectionSelfTests
{
    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    static LocalNetworkSnapshot Net(string key, string transport, bool validated, params string[] addresses)
    {
        var parsed = addresses.Select(a =>
        {
            var parts = a.Split('/');
            return new LocalIPv4(parts[0], int.Parse(parts[1]));
        }).ToArray();
        var gateways = parsed.Where(a => a.IsPrivate)
            .Select(a =>
            {
                var bytes = System.Net.IPAddress.Parse(a.Address).GetAddressBytes();
                bytes[3] = (byte)(bytes[3] == 1 ? 2 : 1);
                return new System.Net.IPAddress(bytes).ToString();
            }).Take(1).ToArray();
        return new LocalNetworkSnapshot(key, transport, validated, parsed, gateways);
    }

    public static Task RunAsync()
    {
        // Phone has validated Wi-Fi on another subnet and Ethernet/LAN on the router subnet.
        // Explicitly targeting 192.168.7.1 must choose Ethernet, not the default Wi-Fi.
        var wifi = Net("wifi", "Wi-Fi", true, "192.168.12.20/24");
        var ethernet = Net("eth", "Ethernet", false, "192.168.7.159/24");
        var pick = LocalNetworkSelection.Pick([wifi, ethernet], "192.168.7.1");
        Check(pick is not null && pick.Key == "eth", "Router subnet did not prefer the Ethernet LAN interface.");
        var wifiPick = LocalNetworkSelection.Pick([wifi, ethernet], "192.168.12.1");
        Check(wifiPick is not null && wifiPick.Key == "wifi", "Router subnet did not prefer the Wi-Fi interface when it matched.");
        var generic = LocalNetworkSelection.Pick([ethernet, wifi], null);
        Check(generic is not null && generic.Key == "wifi", "Generic selection did not prefer the validated network.");

        // An Android phone with USB-C Ethernet to a router LAN and Wi-Fi to an Internet router:
        // status must name Ethernet correctly and must not hardcode WI-FI.
        var status = LocalNetworkSelection.Describe([wifi, ethernet], "eth");
        Check(status.StartsWith("ETHERNET / 192.168.7.159/24", StringComparison.Ordinal),
            "Ethernet status was not labelled as Ethernet.");
        Check(status.Contains("No validated Internet", StringComparison.Ordinal) &&
              status.Contains("local control available", StringComparison.Ordinal),
            "Local-only Ethernet status did not explain that local control still works.");
        Check(status.Contains("2 local networks", StringComparison.Ordinal), "Multiple local networks were not reported.");
        var validatedStatus = LocalNetworkSelection.Describe([wifi], "wifi");
        Check(validatedStatus.StartsWith("WI-FI / 192.168.12.20/24", StringComparison.Ordinal) &&
              validatedStatus.Contains("Internet available", StringComparison.Ordinal),
            "Validated Wi-Fi status was not rendered.");

        // A link-local-only LAN port is exactly what an unconfigured extender exposes.
        var linkLocal = new LocalNetworkSnapshot("ll", "Ethernet", false,
            [new LocalIPv4("169.254.82.10", 16)], []);
        Check(!linkLocal.HasPrivateIPv4 && linkLocal.HasLinkLocalIPv4, "Link-local address classification failed.");
        Check(LocalNetworkSelection.Pick([linkLocal], "192.168.7.1")?.Key == "ll",
            "Link-local-only network should be returned for a clear diagnostic.");
        var linkStatus = LocalNetworkSelection.Describe([linkLocal], "ll");
        Check(linkStatus.Contains("link-local", StringComparison.OrdinalIgnoreCase) &&
              linkStatus.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase) &&
              LocalNetworkSelection.LinkLocalOnlyMessage.Contains("169.254", StringComparison.Ordinal),
            "Link-local-only status did not explain the LAN limitation and Bluetooth pairing path.");
        Check(LocalNetworkSelection.Describe([], null).Contains("No Wi-Fi or Ethernet", StringComparison.Ordinal),
            "Missing local network status was not explained.");

        // Candidate generation keeps the LAN gateway and this subnet, excludes own/link-local,
        // and bounds a large private network to the host's /24 just like RouterDiscovery.
        var candidates = ethernet.Candidates();
        Check(candidates.Contains("192.168.7.1") && candidates.Contains("192.168.7.253") &&
              !candidates.Contains("192.168.7.159") && candidates.Count == 253,
            "Ethernet /24 candidate generation differs from the reviewed scan bounds.");
        var wide = Net("wide", "Ethernet", false, "10.20.30.40/16").Candidates();
        Check(wide.Count > 0 && wide.All(c => c.StartsWith("10.20.30.", StringComparison.Ordinal)) &&
              wide.Count <= 1024, "A large Ethernet subnet was not bounded to the host's /24.");
        Check(linkLocal.Candidates().Count == 0, "Link-local-only network should not generate scan candidates.");

        Console.WriteLine("PASS: local network selection - Ethernet/LAN preferred for matching router subnet, local-only status, link-local extender diagnostics and bounded candidates. No sockets.");
        return Task.CompletedTask;
    }
}
