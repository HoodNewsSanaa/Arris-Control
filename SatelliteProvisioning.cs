using System.Text.Json.Nodes;

namespace ArrisControl;

/// <summary>
/// Satellite provisioning over the satellite's local WOBA API.
///
/// Firmware contract (extracted from the W30 LCA source, <c>MobAppOperation.php</c> case
/// <c>OB_SAT_CONFIGURATION</c>, ~line 5471, and <c>FrontendJsonHandler.php</c>
/// <c>normalizeToWobaSatConfigurationSetQuery</c>, ~line 2543):
///
///  * accepted only while the satellite reports device mode ONBOARDING or EXTENDER
///    (<c>gLCAUtilsIsDeviceModeONBOARDING() || gLCAUtilsIsDeviceModeEXTENDER()</c>), otherwise
///    the router answers <c>InvalidDeviceMode</c> and writes nothing;
///  * writes LCA_USERNAME / LCA_PASSWORD through <c>ArrisUtilsSetWOBAInfoString</c>;
///  * when the unit is not already an extender it also writes STOMP_URL, ENDPOINT_ID
///    (<c>AD.RATINFO.ENDPOINT.ID</c>), PROFILE_SYNC_TIMEOUT (<c>AD.Update.ProfileSyncTimeout</c>),
///    BACKHAUL_SSID, BACKHAUL_PASSWORD and then calls <c>gLCAUtilsSetDeviceModeEXTENDER()</c>;
///  * DEVICE_MODE must be exactly "EXTENDER" or the write fails.
///
/// Firmware defect we must tolerate: the final success test reads an unassigned
/// <c>$ratSetResult</c> (only ever used, never set, in this case), so the handler returns
/// <c>FAILURE</c> even when every write succeeded. The reply therefore cannot be used as
/// proof of success; the caller must re-read the satellite's device mode and/or verify the
/// join from the controller.
/// </summary>
internal sealed record SatelliteConfig(
    string BackhaulSsid,
    string BackhaulPassword,
    string LcaUsername,
    string LcaPassword,
    string StompUrl = "",
    string EndpointId = "",
    string ProfileSyncTimeout = "0",
    // Read from the satellite (OB_PHYACCSSHASH_ALL) and echoed back; the firmware checks it. Filled in
    // by the provisioning session, not by the user, so Validate() does not require it.
    string PhyAccessHash = "")
{
    public override string ToString() => "Satellite configuration (passwords withheld)";
}

internal enum SatelliteApplyState
{
    /// <summary>The router answered SUCCESS.</summary>
    Accepted,
    /// <summary>The router answered FAILURE, which this firmware does even after successful writes. Verify separately.</summary>
    Unverified,
}

internal sealed record SatelliteApplyResult(SatelliteApplyState State, string Status, string Detail);

internal static class SatelliteProvisioning
{
    public const string Component = "OB_SAT_CONFIGURATION";
    public const string DeviceModeExtender = "EXTENDER";

    /// <summary>SSID bounds follow the 802.11 rule the firmware enforces implicitly (1–32 octets).</summary>
    static void ValidateBackhaul(SatelliteConfig config)
    {
        if (config.BackhaulSsid.Length is < 1 or > 32 || config.BackhaulSsid.Any(c => c < 32 || c == 127))
            throw new RouterException("Use 1–32 printable characters for the backhaul network name.");
        if (config.BackhaulPassword.Length is < 8 or > 63)
            throw new RouterException("The backhaul password must be 8–63 characters (WPA2-PSK).");
        if (config.BackhaulPassword.Any(c => c < 32 || c > 126))
            throw new RouterException("The backhaul password must be printable ASCII.");
    }

    static void ValidateAdmin(SatelliteConfig config)
    {
        if (config.LcaUsername.Length is < 1 or > 64)
            throw new RouterException("Use 1–64 printable characters for the satellite admin user name.");
        if (config.LcaPassword.Length is < 12 or > 64)
            throw new RouterException("Use 12–64 printable characters for the satellite admin password.");
        if ((config.LcaUsername + config.LcaPassword).Any(c => c < 32 || c > 126))
            throw new RouterException("The satellite admin credentials must be printable ASCII.");
    }

    static void ValidateOptional(SatelliteConfig config)
    {
        foreach (var (value, name, max) in new[]
                 {
                     (config.StompUrl, "STOMP_URL", 512),
                     (config.EndpointId, "ENDPOINT_ID", 128),
                     (config.ProfileSyncTimeout, "PROFILE_SYNC_TIMEOUT", 16),
                 })
        {
            if (value.Length > max) throw new RouterException(name + " is too long.");
            if (value.Any(c => c < 32 || c > 126)) throw new RouterException(name + " must be printable ASCII.");
        }
    }

    public static void Validate(SatelliteConfig config)
    {
        ValidateBackhaul(config);
        ValidateAdmin(config);
        ValidateOptional(config);
    }

    /// <summary>The physical-access hash the satellite reported; the firmware rejects the write without it.</summary>
    static void ValidatePhyAccessHash(string hash)
    {
        if (hash.Length is < 1 or > 512 || hash.Any(c => c < 32 || c > 126))
            throw new RouterException("The satellite's physical access hash is missing or malformed; it cannot be provisioned without it.");
    }

    /// <summary>Exact MODIFY/OB_SAT_CONFIGURATION envelope the firmware parses.</summary>
    public static string BuildBody(SatelliteConfig config)
    {
        Validate(config);
        ValidatePhyAccessHash(config.PhyAccessHash);
        return new JsonObject
        {
            ["REQUEST"] = new JsonObject
            {
                ["OPERTYPE"] = "MODIFY",
                [Component] = new JsonObject
                {
                    ["LCA_USERNAME"] = config.LcaUsername,
                    ["LCA_PASSWORD"] = config.LcaPassword,
                    ["STOMP_URL"] = config.StompUrl,
                    ["ENDPOINT_ID"] = config.EndpointId,
                    ["PROFILE_SYNC_TIMEOUT"] = config.ProfileSyncTimeout,
                    ["BACKHAUL_SSID"] = config.BackhaulSsid,
                    ["BACKHAUL_PASSWORD"] = config.BackhaulPassword,
                    ["PHY_ACCESS_HASH"] = config.PhyAccessHash,
                    ["DEVICE_MODE"] = DeviceModeExtender,
                },
            },
        }.ToJsonString();
    }

    /// <summary>
    /// Re-checks a body on the way out: exactly one component, exactly the nine firmware fields,
    /// no extra keys, and a mode that can only be EXTENDER.
    /// </summary>
    public static void ValidateBody(string body)
    {
        var root = JsonNode.Parse(body) as JsonObject;
        var request = root?["REQUEST"] as JsonObject;
        var values = request?[Component] as JsonObject;
        if (root?.Count != 1 || request?.Count != 2 || values?.Count != 9)
            throw new RouterException("Only the reviewed satellite configuration request is permitted here.");
        if (Catalog.Text(request?["OPERTYPE"]) != "MODIFY")
            throw new RouterException("Only the reviewed satellite configuration request is permitted here.");
        if (Catalog.Text(values?["DEVICE_MODE"]) != DeviceModeExtender)
            throw new RouterException("Satellite provisioning may only request the EXTENDER role.");

        string Required(string name)
        {
            if (values![name] is not JsonValue value || !value.TryGetValue<string>(out var text))
                throw new RouterException("Satellite configuration field " + name + " must be a string.");
            return text;
        }

        Validate(new SatelliteConfig(
            Required("BACKHAUL_SSID"),
            Required("BACKHAUL_PASSWORD"),
            Required("LCA_USERNAME"),
            Required("LCA_PASSWORD"),
            Required("STOMP_URL"),
            Required("ENDPOINT_ID"),
            Required("PROFILE_SYNC_TIMEOUT")));
        ValidatePhyAccessHash(Required("PHY_ACCESS_HASH"));
    }

    /// <summary>
    /// Maps the router's status to a provisioning outcome. <c>FAILURE</c> is expected on this
    /// firmware because the handler's own success test is broken, so it is reported as
    /// unverified rather than as a definite error.
    /// </summary>
    public static SatelliteApplyResult Interpret(string status)
        => status switch
        {
            "SUCCESS" => new(SatelliteApplyState.Accepted, status,
                "The satellite accepted the configuration."),
            "FAILURE" => new(SatelliteApplyState.Unverified, status,
                "The satellite answered FAILURE. This firmware returns FAILURE even after applying the configuration (an unassigned success flag in the handler), so the result must be verified by re-reading the satellite's device mode and checking the controller's mesh view."),
            "InvalidDeviceMode" => new(SatelliteApplyState.Unverified, status,
                "The satellite is not in ONBOARDING or EXTENDER mode, so the firmware refused the write. Put the unit into onboarding/extender mode first."),
            "InvalidOption" => new(SatelliteApplyState.Unverified, status,
                "This firmware does not expose OB_SAT_CONFIGURATION. The satellite was not configured."),
            _ => new(SatelliteApplyState.Unverified, status,
                "Unrecognized status from the satellite; treat the satellite as unconfigured and verify."),
        };
}
