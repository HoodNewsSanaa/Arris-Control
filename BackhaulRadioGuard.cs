using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ArrisControl;

/// <summary>
/// Read-only 5 GHz backhaul radio fields from the controller's WIFI_BH_ALL response.
/// These are separate from the main 5 GHz radio (WIFI_5G_ALL): on a W31 the hidden
/// backhaul runs on Radio.1 / wl0, while WIFI_5G_ALL describes the main 5 GHz radio.
/// </summary>
internal sealed record BackhaulRadioRead(
    string Band,
    string Channel,
    string RuntimeChannel,
    string Width,
    bool? AutoChannel,
    string Status,
    string RuntimeAcsDfs)
{
    public static readonly BackhaulRadioRead Empty = new("", "", "", "", null, "", "");

    public static BackhaulRadioRead Parse(JsonObject? backhaul)
    {
        if (backhaul is null) return Empty;
        var autoText = Catalog.Text(backhaul["AUTOCHANNEL"]).Trim();
        bool? auto = Settings.TryToggle(autoText, out var parsed) ? parsed : null;
        return new(
            Catalog.Text(backhaul["BAND"]).Trim(),
            Catalog.Text(backhaul["CHANNEL"]).Trim(),
            Catalog.Text(backhaul["WLCHANNEL"]).Trim(),
            Catalog.Text(backhaul["BANDWIDTH"]).Trim(),
            auto,
            Catalog.Text(backhaul["STATUS"]).Trim(),
            Catalog.Text(backhaul["WLACSDFS"]).Trim());
    }
}

internal sealed record BackhaulRadioAssessment(bool Known, bool Risky, string Summary, string Advice, string[] Issues)
{
    public string Message => Summary + (Advice.Length > 0 ? " " + Advice : "");

    /// <summary>Extra sentence for the pairing confirmation; empty for a known-compatible radio.</summary>
    public string WarningNote => Risky || !Known
        ? "Legacy W31 satellites can deauthenticate when the controller backhaul uses automatic channel selection, DFS, or 160 MHz. Pin it to manual channel 149 / 80 MHz with auto-channel off before pairing if possible."
        : "";
}

/// <summary>
/// Pure compatibility check for the controller's 5 GHz backhaul radio. It never writes
/// settings and never inspects credentials. The reference safe configuration for the
/// 2018 W31 is manual channel 149 at 80 MHz with automatic channel selection off.
/// </summary>
internal static class BackhaulRadioGuard
{
    static bool TryChannel(string text, out int channel) =>
        int.TryParse(text.Trim(), out channel) && channel is >= 1 and <= 233;

    static int MaxWidthMhz(string width)
    {
        var maximum = 0;
        foreach (Match match in Regex.Matches(width, @"\d+"))
            if (int.TryParse(match.Value, out var value) && value > maximum) maximum = value;
        return maximum;
    }

    public static BackhaulRadioAssessment Assess(BackhaulRadioRead radio)
    {
        var hasChannel = TryChannel(radio.Channel, out var channel);
        var hasRuntime = TryChannel(radio.RuntimeChannel, out var runtimeChannel);
        var maxWidth = MaxWidthMhz(radio.Width);
        var auto = radio.AutoChannel;
        var issues = new List<string>();
        var risky = false;

        if (auto == true)
        {
            risky = true;
            issues.Add("automatic channel selection is on");
        }
        foreach (var candidate in new[] { hasChannel ? channel : 0, hasRuntime ? runtimeChannel : 0 }
                     .Where(c => c > 0).Distinct())
        {
            if (Settings.Dfs5g.Contains(candidate.ToString()))
            {
                risky = true;
                issues.Add("channel " + candidate + " is a DFS channel");
            }
        }
        if (maxWidth > 80)
        {
            risky = true;
            issues.Add("the radio advertises 160 MHz mode");
        }

        // Missing fields are never treated as compatible. Without a channel, the
        // auto-channel flag, and the supported widths we cannot rule out DFS/160 MHz.
        var known = hasChannel && auto.HasValue && maxWidth > 0;
        var channelText = hasChannel ? "channel " + channel
            : hasRuntime ? "runtime channel " + runtimeChannel
            : "channel not reported";
        var widthText = radio.Width.Length > 0 ? radio.Width : "width not reported";
        var autoText = auto == true ? "auto-channel on"
            : auto == false ? "auto-channel off"
            : "auto-channel not reported";
        var summary = channelText + ", " + widthText + ", " + autoText + ".";

        if (risky)
            return new(false, true, summary,
                "Pin the controller backhaul to manual channel 149 / 80 MHz with auto-channel off before pairing a legacy W31 satellite.",
                issues.ToArray());
        if (!known)
            return new(false, false, summary,
                "Confirm the controller backhaul is pinned to manual channel 149 / 80 MHz with auto-channel off before pairing a legacy W31 satellite.",
                issues.ToArray());
        return new(true, false, summary,
            "Non-DFS and 80 MHz-compatible for legacy W31 satellites.",
            issues.ToArray());
    }
}
