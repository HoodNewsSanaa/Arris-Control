using System.Net.Http;
using System.Text.Json.Nodes;

namespace ArrisControl;

/// <summary>
/// Fixtures for the reviewed backhaul credential write (controller side). No router is contacted.
/// </summary>
internal static class BackhaulSelfTests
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

    sealed class Fake : IRouterWire
    {
        public JsonObject State = new()
        {
            ["STATUS"] = "OK",
            ["WIFI_BH"] = new JsonObject { ["SSIDNAME"] = "ARRISBH-OLD", ["PASSPHRASE"] = "********" },
        };
        public int Writes, Reads;
        public bool LoseReply, IgnoreWrite;

        public Task<JsonObject> SendAsync(string path, string? body = null, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            if (path == "/setData")
            {
                Writes++;
                if (LoseReply) throw new HttpRequestException("simulated lost reply");
                Settings.ValidateEnvelope(body!);
                if (!IgnoreWrite)
                {
                    var sent = JsonNode.Parse(body!)!["REQUEST"]!["WIFI_BH"]!;
                    State["WIFI_BH"]!["SSIDNAME"] = sent["SSIDNAME"]!.DeepClone();
                }
                return Task.FromResult(new JsonObject { ["STATUS"] = "OK" });
            }
            Reads++;
            if (path.EndsWith("WIFI_BH_ALL", StringComparison.Ordinal)) return Task.FromResult((JsonObject)State.DeepClone());
            if (path.EndsWith("DEVICE_INFO_ALL", StringComparison.Ordinal))
                return Task.FromResult(JsonNode.Parse("""{"STATUS":"OK","DEVICE_INFO":{"SERIAL_KEY":"TESTSERIAL123"}}""")!.AsObject());
            throw new InvalidOperationException("Unexpected fake read " + path);
        }

        public void Dispose() { }
    }

    static RouterClient Client(IRouterWire wire) =>
        new(new CredentialRecord("unused", "TESTSERIAL123", "001122334455", "192.168.7.1"), wire);

    public static async Task RunAsync()
    {
        // Field validation.
        Refuse(() => BackhaulCredentials.Validate("x", "short"), "A short backhaul password was accepted.");
        Refuse(() => BackhaulCredentials.Validate(new string('s', 33), "longenough1"), "An over-long backhaul name was accepted.");
        Refuse(() => BackhaulCredentials.Validate("ok-name", "tab\tinside"), "A control character was accepted in the password.");
        BackhaulCredentials.Validate("ShalomMesh", "FictionalPsk123");

        // Exactly two fields leave the app; anything else is refused before the transport.
        var body = BackhaulCredentials.Build("ShalomMesh", "FictionalPsk123");
        Check(body.Count == 2 && Catalog.Text(body["SSIDNAME"]) == "ShalomMesh", "The backhaul body is not exactly name + password.");
        Refuse(() => BackhaulCredentials.ValidateBody(new JsonObject { ["SSIDNAME"] = "ShalomMesh", ["PASSPHRASE"] = "FictionalPsk123", ["CHANNEL"] = "149" }),
            "An extra backhaul field was accepted.");
        Refuse(() => BackhaulCredentials.ValidateBody(new JsonObject { ["SSIDNAME"] = "ShalomMesh" }),
            "A backhaul body without a password was accepted.");
        Refuse(() => Settings.ValidateEnvelope(BackhaulCredentials.BuildBody("ShalomMesh", "short")),
            "The settings envelope accepted a short backhaul password.");
        Settings.ValidateEnvelope(BackhaulCredentials.BuildBody("ShalomMesh", "FictionalPsk123"));

        // One write, then a name read-back.
        var wire = new Fake();
        using (var client = Client(wire))
        {
            var result = await client.SetBackhaulCredentialsAsync("ShalomMesh", "FictionalPsk123");
            Check(wire.Writes == 1, "The backhaul change was not sent exactly once.");
            Check(result.Contains("verified", StringComparison.OrdinalIgnoreCase), "A verified name change was not reported as verified.");
            Check(result.Contains("masked", StringComparison.OrdinalIgnoreCase), "The result does not say the passphrase cannot be verified.");
        }

        // Lost reply: unknown result, never retried.
        var lost = new Fake { LoseReply = true };
        using (var client = Client(lost))
        {
            var threw = false;
            try { await client.SetBackhaulCredentialsAsync("ShalomMesh", "FictionalPsk123"); }
            catch (RouterException ex)
            {
                threw = ex.Message.Contains("not retried", StringComparison.OrdinalIgnoreCase);
            }
            Check(threw, "A lost backhaul reply was not reported as unknown and unretried.");
            Check(lost.Writes == 1, "A lost reply caused a retry.");
        }

        // Read-back disagreement is reported honestly.
        var ignored = new Fake { IgnoreWrite = true };
        using (var client = Client(ignored))
        {
            var result = await client.SetBackhaulCredentialsAsync("ShalomMesh", "FictionalPsk123");
            Check(result.Contains("did not read back", StringComparison.OrdinalIgnoreCase),
                "A read-back mismatch was not surfaced.");
        }

        Console.WriteLine("PASS: backhaul credential write — two-field envelope, field guards, single write, read-back verification and no retry after a lost reply. No router requests.");
    }
}
