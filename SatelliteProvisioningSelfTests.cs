using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace ArrisControl;

/// <summary>
/// Fixtures for the satellite-provisioning write. No router is contacted: the fake wire answers
/// with the exact statuses the W30 LCA returns, including the firmware's always-FAILURE bug.
/// </summary>
internal static class SatelliteProvisioningSelfTests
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

    static string Pin => Convert.ToBase64String(SHA256.HashData("fictional satellite key"u8.ToArray()));
    static RouterApiEndpoint Endpoint => new("192.168.7.1", "001122334455", "SessionTimeout", Pin);

    sealed class FakeWire : IRouterWire
    {
        public string Status = "SUCCESS";
        public int Writes;
        public string? LastBody;
        public Task<JsonObject> SendAsync(string path, string? body = null, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            // The provisioning session reads the satellite's physical-access hash before the write.
            if (path == WobaProtocol.ReadPath("OB_PHYACCSSHASH_ALL"))
                return Task.FromResult(new JsonObject { ["STATUS"] = "OK", ["OB_PHYACCSSHASH"] = new JsonObject { ["PHYSICAL_ACCESS_HASH"] = "FICTIONALHASH0001" } });
            if (path != WobaProtocol.Set) throw new RouterException("Unexpected path " + path);
            Writes++;
            WobaProtocol.ValidateBody(body!);
            LastBody = body;
            if (Status != "SUCCESS") throw new RouterException("Router status: " + Status, Status);
            return Task.FromResult(new JsonObject { ["STATUS"] = "SUCCESS" });
        }
        public void Dispose() { }
    }

    static SatelliteConfig Config => new(
        BackhaulSsid: "ARRISBH-FICTIONAL0001",
        BackhaulPassword: "FictionalPsk1234",
        LcaUsername: "admin",
        LcaPassword: "FictionalAdmin12345");

    public static Task RunAsync()
    {
        // Exact envelope: one component, nine firmware fields (incl. the physical-access hash), EXTENDER only.
        var body = SatelliteProvisioning.BuildBody(Config with { PhyAccessHash = "FICTIONALHASH0001" });
        var component = (JsonNode.Parse(body) as JsonObject)?["REQUEST"]?[SatelliteProvisioning.Component] as JsonObject;
        Check(component is not null, "The satellite body is missing its component.");
        Check(component!.Count == 9, "The satellite body must carry exactly the nine firmware fields.");
        Check(Catalog.Text(component["DEVICE_MODE"]) == "EXTENDER", "The satellite body must request EXTENDER.");
        Check(Catalog.Text(component["BACKHAUL_SSID"]) == "ARRISBH-FICTIONAL0001", "The backhaul name was not carried.");
        Check(Catalog.Text(component["PHY_ACCESS_HASH"]) == "FICTIONALHASH0001", "The physical-access hash was not carried in the write.");
        Check(Catalog.Text(component["PROFILE_SYNC_TIMEOUT"]) == "0", "The default profile-sync timeout was not carried.");
        SatelliteProvisioning.ValidateBody(body);

        // The hash is mandatory in the built body: a config without it is refused.
        Refuse(() => SatelliteProvisioning.BuildBody(Config), "A body without the physical-access hash was built.");

        // Tampered bodies are refused, so the transport allowlist admits only this shape.
        Refuse(() => SatelliteProvisioning.ValidateBody(body.Replace("\"EXTENDER\"", "\"MAINAP\"")), "A non-EXTENDER role was accepted.");
        Refuse(() => SatelliteProvisioning.ValidateBody(body.Replace("\"admin\"", "\"admin\",\"EXTRA\":\"x\"")), "An extra field was accepted.");
        Refuse(() => SatelliteProvisioning.ValidateBody(body.Replace(",\"PHY_ACCESS_HASH\":\"FICTIONALHASH0001\"", "")), "A body missing the physical-access hash was accepted.");
        Refuse(() => SatelliteProvisioning.ValidateBody("{\"REQUEST\":{\"OPERTYPE\":\"MODIFY\",\"OB_LCAINFO\":{}}}"), "An unrelated body passed satellite validation.");

        // Field validation.
        Refuse(() => SatelliteProvisioning.Validate(Config with { BackhaulSsid = "" }), "An empty backhaul name was accepted.");
        Refuse(() => SatelliteProvisioning.Validate(Config with { BackhaulPassword = "short" }), "A short backhaul password was accepted.");
        Refuse(() => SatelliteProvisioning.Validate(Config with { LcaPassword = "short" }), "A short admin password was accepted.");
        Refuse(() => SatelliteProvisioning.Validate(Config with { BackhaulSsid = new string('a', 33) }), "An over-long backhaul name was accepted.");

        // Passwords never leak through logging.
        var text = Config.ToString();
        Check(!text.Contains("FictionalPsk1234", StringComparison.Ordinal) && !text.Contains("FictionalAdmin12345", StringComparison.Ordinal),
            "The provisioning record leaked a password through ToString().");

        // Firmware status mapping: FAILURE is expected even after success.
        Check(SatelliteProvisioning.Interpret("SUCCESS").State == SatelliteApplyState.Accepted, "SUCCESS was not reported as accepted.");
        var failure = SatelliteProvisioning.Interpret("FAILURE");
        Check(failure.State == SatelliteApplyState.Unverified, "FAILURE must be reported as unverified, not as a definite error.");
        Check(failure.Detail.Contains("re-reading", StringComparison.OrdinalIgnoreCase), "The FAILURE explanation must tell the caller to verify by re-reading.");
        Check(SatelliteProvisioning.Interpret("InvalidDeviceMode").State == SatelliteApplyState.Unverified, "InvalidDeviceMode must stay unverified.");
        Check(SatelliteProvisioning.Interpret("InvalidOption").State == SatelliteApplyState.Unverified, "InvalidOption must stay unverified.");

        return RunSessionAsync();
    }

    static async Task RunSessionAsync()
    {
        // Accepted path.
        var wire = new FakeWire();
        using (var session = new WobaSession(Endpoint, wire))
        {
            var result = await session.ConfigureSatelliteAsync(Config, CancellationToken.None);
            Check(result.State == SatelliteApplyState.Accepted, "A SUCCESS reply was not surfaced as accepted.");
            Check(wire.Writes == 1, "The session did not send exactly one provisioning write.");
            Check(wire.LastBody is not null && wire.LastBody.Contains("OB_SAT_CONFIGURATION", StringComparison.Ordinal), "The write did not carry the provisioning component.");
        }

        // Firmware bug: FAILURE after a real write is unverified, not fatal.
        var failed = new FakeWire { Status = "FAILURE" };
        using (var session = new WobaSession(Endpoint, failed))
        {
            var result = await session.ConfigureSatelliteAsync(Config, CancellationToken.None);
            Check(result.State == SatelliteApplyState.Unverified, "FAILURE was not surfaced as unverified.");
            Check(failed.Writes == 1, "FAILURE still counts as one attempted write.");
        }

        // Refused before writing.
        var refused = new FakeWire { Status = "InvalidDeviceMode" };
        using (var session = new WobaSession(Endpoint, refused))
        {
            var result = await session.ConfigureSatelliteAsync(Config, CancellationToken.None);
            Check(result.State == SatelliteApplyState.Unverified && result.Status == "InvalidDeviceMode",
                "InvalidDeviceMode was not reported with its status.");
        }

        // One attempt per session: a second call must be refused, not silently repeated.
        var once = new FakeWire();
        using (var session = new WobaSession(Endpoint, once))
        {
            await session.ConfigureSatelliteAsync(Config, CancellationToken.None);
            var refusedSecond = false;
            try { await session.ConfigureSatelliteAsync(Config, CancellationToken.None); }
            catch (RouterException) { refusedSecond = true; }
            Check(refusedSecond, "A second provisioning write was allowed on the same session.");
            Check(once.Writes == 1, "The refused second call still reached the wire.");
        }

        Console.WriteLine("PASS: satellite provisioning envelope, field guards, EXTENDER-only role, FAILURE-as-unverified firmware bug, single-shot write. No router requests.");
    }
}
