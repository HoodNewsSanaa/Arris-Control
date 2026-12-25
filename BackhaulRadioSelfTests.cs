using System.Text.Json.Nodes;

namespace ArrisControl;

/// <summary>
/// Fixtures for the read-only controller backhaul radio compatibility check. No router is contacted.
/// </summary>
internal static class BackhaulRadioSelfTests
{
    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    static BackhaulRadioRead Radio(string channel, string runtime, string width, string auto,
        string band = "5GHz", string status = "Up", string acs = "2") =>
        BackhaulRadioRead.Parse(new JsonObject
        {
            ["BAND"] = band,
            ["CHANNEL"] = channel,
            ["WLCHANNEL"] = runtime,
            ["BANDWIDTH"] = width,
            ["AUTOCHANNEL"] = auto,
            ["STATUS"] = status,
            ["WLACSDFS"] = acs,
        });

    public static Task RunAsync()
    {
        // The known-good controller response: hidden backhaul on manual 149 / 80 MHz.
        var good = Radio("149", "149", "20/40/80 MHz", "0");
        var goodCheck = BackhaulRadioGuard.Assess(good);
        Check(goodCheck.Known && !goodCheck.Risky, "Manual 149 / 20/40/80 MHz was not accepted as known-compatible.");
        Check(goodCheck.Summary.Contains("149", StringComparison.Ordinal) && goodCheck.Summary.Contains("auto-channel off", StringComparison.Ordinal),
            "Compatible radio summary omitted the channel or auto-channel state.");
        Check(goodCheck.Advice.Contains("compatible", StringComparison.OrdinalIgnoreCase), "Compatible radio advice was not reported.");
        Check(goodCheck.WarningNote.Length == 0, "Compatible radio should not add a pairing warning.");

        // Automatic channel selection can later move the backhaul to DFS or 160 MHz.
        var auto = BackhaulRadioGuard.Assess(Radio("48", "0", "20/40/80/160 MHz", "1", acs: "0"));
        Check(auto.Risky && auto.Issues.Any(i => i.Contains("automatic", StringComparison.OrdinalIgnoreCase)),
            "Automatic backhaul channel selection was not flagged.");
        Check(auto.Issues.Any(i => i.Contains("160", StringComparison.OrdinalIgnoreCase)),
            "A 160 MHz-capable backhaul radio was not flagged.");
        Check(auto.WarningNote.Length > 0, "A risky radio should add a pairing warning.");

        // DFS channels are unsafe for the 2018 W31 even with automatic selection off.
        var dfs = BackhaulRadioGuard.Assess(Radio("128", "128", "20/40/80 MHz", "0"));
        Check(dfs.Risky && dfs.Issues.Any(i => i.Contains("DFS", StringComparison.Ordinal)),
            "A DFS backhaul channel was not flagged.");

        // Runtime channel differs from the configured value and is DFS.
        var runtime = BackhaulRadioGuard.Assess(Radio("149", "128", "20/40/80 MHz", "0"));
        Check(runtime.Risky && runtime.Issues.Any(i => i.Contains("128", StringComparison.Ordinal)),
            "A DFS runtime channel was not flagged.");

        // Missing fields are unknown, never silently treated as compatible.
        var empty = BackhaulRadioGuard.Assess(BackhaulRadioRead.Empty);
        Check(!empty.Known && !empty.Risky, "Empty radio data should be unknown, not compatible.");
        Check(empty.Advice.Contains("Confirm", StringComparison.OrdinalIgnoreCase), "Unknown radio data did not ask for confirmation.");
        Check(empty.WarningNote.Length > 0, "Unknown radio data should add a pairing warning.");

        var noWidth = BackhaulRadioGuard.Assess(Radio("149", "149", "", "0"));
        Check(!noWidth.Known, "A response without supported widths was treated as known-compatible.");

        var noAuto = BackhaulRadioRead.Parse(new JsonObject
        {
            ["CHANNEL"] = "149",
            ["WLCHANNEL"] = "149",
            ["BANDWIDTH"] = "20/40/80 MHz",
        });
        Check(noAuto.AutoChannel is null && !BackhaulRadioGuard.Assess(noAuto).Known,
            "A missing AUTOCHANNEL field was treated as auto-channel off.");

        // WIFI_BH_ALL parsing carries the radio fields without exposing credentials in ToString.
        var parsed = BackhaulCredentials.Parse(JsonNode.Parse("""
            {"STATUS":"OK","WIFI_BH":[{"CONTAINER":"WIFI_BH","IDX":"18","ENABLE":"1","SSIDNAME":"ARRISBH-TEST",
            "PASSPHRASE":"FictionalPsk123","CHANNEL":"149","POWER":"High","BANDWIDTH":"20/40/80 MHz",
            "STATUS":"Up","WLCHANNEL":"149","BAND":"5GHz","AUTOCHANNEL":"0","WLACSDFS":"2"}]}
            """)!.AsObject());
        Check(parsed.Radio.Channel == "149" && parsed.Radio.RuntimeChannel == "149" &&
              parsed.Radio.Width == "20/40/80 MHz" && parsed.Radio.AutoChannel == false,
            "WIFI_BH_ALL radio fields were not parsed.");
        Check(BackhaulRadioGuard.Assess(parsed.Radio).Known, "Parsed WIFI_BH_ALL radio data was not known-compatible.");
        Check(!parsed.ToString().Contains("FictionalPsk123", StringComparison.Ordinal),
            "BackhaulRead.ToString revealed the passphrase while including radio state.");

        Console.WriteLine("PASS: controller backhaul radio guard ? manual 149 / 80 MHz accepted, auto/DFS/160 MHz flagged, missing fields unknown. No router requests.");
        return Task.CompletedTask;
    }
}
