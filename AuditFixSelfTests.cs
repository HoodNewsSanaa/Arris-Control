using System.IO;
using System.Text.Json.Nodes;

namespace ArrisControl;

/// <summary>
/// Regression fixtures for defects found in the 2026-12 audit. Offline only: no router, phone or
/// network is contacted.
/// </summary>
internal static class AuditFixSelfTests
{
    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    static void Refuse(Action action, string message)
    {
        try { action(); }
        catch (RouterException) { return; }
        throw new InvalidOperationException(message);
    }

    public static Task RunAsync()
    {
        // Router-controlled status text must not be able to forge lines in the shared report.
        Check(Catalog.SafeStatus("SessionTimeout") == "SessionTimeout", "A legitimate status was rejected.");
        Check(Catalog.SafeStatus("OK\n[OK] REMOTE_CONFIG_ALL") == "unrecognized", "A status containing CR/LF reached the report.");
        Check(Catalog.SafeStatus(new string('x', 200)).Length <= 80, "An over-long status was not clamped.");
        Check(Catalog.SafeStatus("<script>") == "unrecognized", "A status with markup was accepted.");

        // Secret detection must stay correct for ordinary names and must not throw on adversarial ones.
        Check(Catalog.IsSecret("WIFI_PASSWORD") && Catalog.IsSecret("PRE_SHARED_KEY") && !Catalog.IsSecret("SSIDNAME"),
            "Secret-name classification changed.");
        var pathological = string.Concat(Enumerable.Repeat("wpa", 2000));
        try { Catalog.IsSecret(pathological); }
        catch (Exception ex) { throw new InvalidOperationException("Secret classification threw: " + ex.GetType().Name); }

        // A dotted-quad firmware version must stay readable in the report.
        var value = typeof(Diagnostics).GetMethod("Value", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        Check((string)value.Invoke(null, ["VERSION", "1.2.3.4"])! == "1.2.3.4", "A dotted-quad firmware version was redacted as an address.");
        Check((string)value.Invoke(null, ["IPV4ADDRESS", "1.2.3.4"])! == "<ipv4>", "An address is no longer redacted.");
        Check((string)value.Invoke(null, ["SSIDNAME", "MyHome"])! == "<text, 6 chars>", "An identifying name leaked.");

        // Wi-Fi passphrases are limited in UTF-8 bytes, not UTF-16 code units.
        var wifi = Settings.Definitions.SelectMany(d => d.Fields.Select(f => (d, f))).First(p => p.f.Kind == "password");
        var emoji = string.Concat(Enumerable.Repeat("😀", 40));
        Refuse(() => Settings.Validate(wifi.f, emoji), "A 40-emoji passphrase (160 UTF-8 bytes) was accepted.");
        Settings.Validate(wifi.f, "abcdefgh");

        // Editing DNS servers while the family is Automatic switches it to Manual in the same
        // reviewed write, instead of being silently dropped or refused.
        var dns = Settings.Definitions.Single(d => d.Container == "NETWORKDNS");
        var automatic = new JsonObject { ["DYNAMICV4"] = "1", ["DNSIPV4SERVERS"] = "0.0.0.0,0.0.0.0", ["DYNAMICV6"] = "1", ["DNSIPV6SERVERS"] = "::,::" };
        var dnsPlan = Settings.Prepare(dns, "NETWORKDNS", automatic, new() { ["DNSIPV4SERVERS"] = "9.9.9.9" });
        var dnsBody = JsonNode.Parse(dnsPlan.Body)!["REQUEST"]!["NETWORKDNS"]!.AsObject();
        Check(Catalog.Text(dnsBody["DYNAMICV4"]) == "0", "Entering DNS servers did not switch that family to Manual.");
        Check(Catalog.Text(dnsBody["IPV4ADDRESS"]) == "9.9.9.9", "The reviewed DNS servers were not written.");
        Check(Catalog.Text(dnsBody["IPV6ADDRESS"]) == "::,::", "Unedited IPv6 DNS settings changed.");
        Check(dnsPlan.Preview.Contains("IPv4 DNS mode: Automatic → Manual", StringComparison.Ordinal), "The review did not show the Automatic → Manual change.");
        Check(Catalog.Text(dnsPlan.Expected["DNSIPV4SERVERS"]) == "9.9.9.9", "The read-back expectation does not include the new DNS servers.");
        Refuse(() => Settings.Prepare(dns, "NETWORKDNS", automatic, new() { ["DNSIPV4SERVERS"] = "" }),
            "Clearing the DNS servers while Automatic was accepted.");
        Refuse(() => Settings.Prepare(dns, "NETWORKDNS", automatic, new() { ["DYNAMICV4"] = "0" }),
            "Switching to Manual without servers was accepted.");
        Refuse(() => Settings.Prepare(dns, "NETWORKDNS", automatic, new() { ["DNSIPV4SERVERS"] = "bad.address" }),
            "An invalid DNS address was accepted.");
        var manual = automatic.DeepClone().AsObject();
        manual["DYNAMICV4"] = "0";
        manual["DNSIPV4SERVERS"] = "9.9.9.9,1.1.1.1";
        var manualPlan = Settings.Prepare(dns, "NETWORKDNS", manual, new() { ["DNSIPV4SERVERS"] = "8.8.8.8, 8.8.4.4" });
        var manualBody = JsonNode.Parse(manualPlan.Body)!["REQUEST"]!["NETWORKDNS"]!.AsObject();
        Check(Catalog.Text(manualBody["IPV4ADDRESS"]) == "8.8.8.8,8.8.4.4", "Manual DNS servers were not normalised for the write.");
        Check(!manualPlan.Preview.Contains("DNS mode: Automatic", StringComparison.Ordinal), "A mode change was shown for an already-Manual family.");

        // A malformed pending record must be reported as unreadable, not throw an unhandled type error.
        var folder = Path.Combine(Path.GetTempPath(), "arris-audit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var bad = Path.Combine(folder, "pending-bad.json");
            File.WriteAllText(bad, """{"Format":123,"Version":1,"Ciphertext":"AAAA"}""");
            Refuse(() => OfflineSetupStore.Load(bad), "A record with a mistyped member was not reported as unreadable.");
            var listed = OfflineSetupStore.Find(folder);
            Check(listed.Count == 0, "A malformed record appeared in the pending list.");
        }
        finally { Directory.Delete(folder, true); }

        Console.WriteLine("PASS: audit regressions — status sanitising, bounded secret regex, version redaction, UTF-8 password length, Automatic-DNS refusal, malformed record tolerance. No network.");
        return Task.CompletedTask;
    }
}
