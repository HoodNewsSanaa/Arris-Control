using System.Text;
using System.Text.Json.Nodes;

namespace ArrisControl;

/// <summary>
/// Sets the controller's mesh backhaul name/passphrase to the owner's own Wi-Fi credentials.
///
/// This mirrors the firmware's own <c>setPrimaryBHSSIDs()</c> operation (<c>Device.WiFi</c> →
/// <c>WIFI_BH</c> set) over the normal authenticated local API on port 50011. It uses no ARRIS
/// server, no cloud account, no root shell and no Bluetooth.
///
/// Only the two credential fields are ever sent, so the radio settings the firmware derived
/// (index, channel, width, hidden SSID) are left alone. The router masks the passphrase on
/// read-back, so the name is verified and the password is not — a client joining is the proof.
/// </summary>
internal static class BackhaulCredentials
{
    public const string Container = "WIFI_BH";
    public const string NameField = "SSIDNAME";
    public const string PasswordField = "PASSPHRASE";

    public static void ValidateName(string ssid)
    {
        if (Encoding.UTF8.GetByteCount(ssid) is < 1 or > 32 || ssid.Any(c => c < 32 || c == 127))
            throw new RouterException("Use 1–32 printable bytes for the backhaul network name.");
    }

    public static void ValidatePassword(string password)
    {
        if (!(Encoding.UTF8.GetByteCount(password) is >= 8 and <= 63 || System.Text.RegularExpressions.Regex.IsMatch(password, "^[A-Fa-f0-9]{64}$")))
            throw new RouterException("Use 8–63 bytes (UTF-8) for the backhaul password, or a 64-digit hexadecimal key.");
        if (password.Any(c => c < 32 || c > 126))
            throw new RouterException("The backhaul password must be printable ASCII.");
    }

    public static void Validate(string ssid, string password)
    {
        ValidateName(ssid);
        ValidatePassword(password);
    }

    /// <summary>The exact payload values sent to WIFI_BH.</summary>
    public static JsonObject Build(string ssid, string password)
    {
        Validate(ssid, password);
        return new JsonObject { [NameField] = ssid, [PasswordField] = password };
    }

    /// <summary>The full reviewed MODIFY envelope, checked by Settings.ValidateEnvelope before it leaves.</summary>
    public static string BuildBody(string ssid, string password) => new JsonObject
    {
        ["REQUEST"] = new JsonObject
        {
            ["OPERTYPE"] = "MODIFY",
            [Container] = Build(ssid, password),
        },
    }.ToJsonString();

    /// <summary>Re-checks a WIFI_BH body on the way out: exactly the two credential fields, both strings.</summary>
    public static void ValidateBody(JsonObject fields)
    {
        if (fields.Count != 2
            || fields[NameField] is not JsonValue name || !name.TryGetValue<string>(out var ssid)
            || fields[PasswordField] is not JsonValue pass || !pass.TryGetValue<string>(out var password))
            throw new RouterException("Only the reviewed backhaul name and password may be written here.");
        Validate(ssid, password);
    }

    /// <summary>Reads the SSID out of a WIFI_BH_ALL response (object or single-element array).</summary>
    public static string ReadName(JsonObject response)
    {
        JsonNode? node = response[Container];
        if (node is JsonArray array) node = array.OfType<JsonObject>().FirstOrDefault();
        return Catalog.Text(node?[NameField]);
    }
}
