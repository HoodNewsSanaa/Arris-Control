using System.Text.Json.Nodes;

namespace ArrisControl;

/// <summary>
/// Fixtures for the root-shell payloads. No router is contacted: these checks only assert that
/// the fixed envelopes cannot drift and that the shell is daemonized.
/// </summary>
internal static class RootAccessSelfTests
{
    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    static void Refuse(string body, string message)
    {
        try { RootAccess.ValidateRootBody(body); }
        catch (RouterException) { return; }
        throw new InvalidOperationException(message);
    }

    public static Task RunAsync()
    {
        Check(RootAccess.EnablePayload.Contains("utelnetd -d", StringComparison.Ordinal),
            "The enable payload must daemonize utelnetd; without -d the LCA exec() blocks and the shell dies with it.");
        Check(RootAccess.EnablePayload.Contains("--dport 2323", StringComparison.Ordinal),
            "The enable payload must open port 2323.");
        Check(RootAccess.DisablePayload.Contains("pkill -f utelnetd", StringComparison.Ordinal),
            "The disable payload must stop the shell server.");

        var enable = RootAccess.BuildBody(RootAccess.EnablePayload);
        var disable = RootAccess.BuildBody(RootAccess.DisablePayload);
        var channel = (JsonNode.Parse(enable) as JsonObject)?["REQUEST"]?["WIFI_BH"]?["CHANNEL"]?.GetValue<string>() ?? "";
        Check(channel.StartsWith("100;", StringComparison.Ordinal), "The injection channel prefix changed.");
        Check(channel.EndsWith(";wl -i wl0 dfs_ap_move 100/160 #", StringComparison.Ordinal), "The restore tail changed.");
        Check((JsonNode.Parse(enable) as JsonObject)?["REQUEST"]?["WIFI_BH"]?["WLSET"]?.GetValue<string>() == "DRIVER",
            "The injection no longer selects the DRIVER path.");

        RootAccess.ValidateRootBody(enable);
        RootAccess.ValidateRootBody(disable);
        Refuse(enable.Replace("utelnetd -d", "utelnetd"), "A non-daemonizing payload was accepted.");
        Refuse(enable.Replace("2323", "2324"), "A payload with a different port was accepted.");
        Refuse(enable.Replace("iptables -I", "iptables -A"), "A modified firewall command was accepted.");
        Refuse("{\"REQUEST\":{\"OPERTYPE\":\"MODIFY\",\"WIFI_BH\":{\"WLSET\":\"DRIVER\"}}}", "A hand-written body was accepted.");

        Console.WriteLine("PASS: root-shell payload daemonization, exact envelope and restore tail, tamper refusal. No sockets.");
        return Task.CompletedTask;
    }
}
