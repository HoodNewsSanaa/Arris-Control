using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ArrisControl;

/// <summary>
/// Client for the W30/W31 CFW Web GUI JSON API (plain HTTP, default port 8080).
/// The CFW administrator credential is separate from the stock ARRIS LCA login.
/// Sessions are server-side cookies; every state-changing POST carries the
/// per-session CSRF token issued by session/setup/login.
/// </summary>
internal sealed class CfwClient : IDisposable
{
    readonly HttpClient http;
    readonly Uri origin;
    readonly bool testMode;
    string? cookie;
    public string Address { get; }
    public int Port { get; }
    public string User { get; private set; } = "";
    public string Csrf { get; private set; } = "";
    public bool Authenticated => Csrf.Length > 0;
    public bool HasSessionCookie => cookie is not null;
    public Action<string>? Progress { get; set; }

    public CfwClient(string address, int port = 8080, HttpMessageHandler? handler = null)
    {
        if (!CfwProtocol.ValidAddress(address)) throw new RouterException("Enter the router's private IPv4 address.");
        if (port < 1 || port > 65535) throw new RouterException("Enter a valid CFW Web GUI port (default 8080).");
        Address = address.Trim();
        Port = port;
        testMode = handler is not null;
#if ANDROID
        if (handler is null) AndroidNetwork.UseLocal();
#endif
        origin = new Uri($"http://{Address}:{Port}/api.php");
        http = new HttpClient(handler ?? new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
        })
        { Timeout = TimeSpan.FromSeconds(20) };
    }

    public async Task<JsonObject> SessionAsync(CancellationToken token = default)
        => await GetAsync("session", null, token);

    public async Task<JsonObject> SetupAsync(string username, string password, string password2, CancellationToken token = default)
    {
        var response = await PostAsync("setup", new JsonObject
        {
            ["username"] = username,
            ["password"] = password,
            ["password2"] = password2,
        }, noCsrf: true, token);
        AdoptSession(response);
        return response;
    }

    public async Task<JsonObject> LoginAsync(string username, string password, CancellationToken token = default)
    {
        var response = await PostAsync("login", new JsonObject
        {
            ["username"] = username,
            ["password"] = password,
        }, noCsrf: true, token);
        AdoptSession(response);
        return response;
    }

    public async Task LogoutAsync(CancellationToken token = default)
    {
        try { await PostAsync("logout", new JsonObject(), noCsrf: false, token); }
        finally { cookie = null; Csrf = ""; User = ""; }
    }

    void AdoptSession(JsonObject response)
    {
        var csrf = Catalog.Text(response["csrf"]);
        var user = Catalog.Text(response["user"]);
        if (csrf.Length == 0) throw new RouterException("The CFW Web GUI did not issue a session token.");
        Csrf = csrf;
        User = user;
    }

    public async Task<JsonObject> OverviewAsync(CancellationToken token = default) => await GetAsync("overview", null, token);
    public async Task<JsonObject> NetworkAsync(CancellationToken token = default) => await GetAsync("network", null, token);
    public async Task<JsonObject> FirmwareAsync(CancellationToken token = default) => await GetAsync("firmware", null, token);
    public async Task<JsonObject> FirmwareCheckAsync(CancellationToken token = default) => await GetAsync("firmware_check", null, token);
    public async Task<JsonObject> StockStatusAsync(CancellationToken token = default) => await GetAsync("stock_status", null, token);
    public async Task<JsonObject> StockSchemaAsync(CancellationToken token = default) => await GetAsync("stock_schema", null, token);
    public async Task<JsonObject> StockLoginAsync(string username, string password, CancellationToken token = default)
        => await PostAsync("stock_login", new JsonObject { ["username"] = username, ["password"] = password }, false, token);
    public async Task<JsonObject> StockLogoutAsync(CancellationToken token = default)
        => await PostAsync("stock_logout", new JsonObject(), false, token);
    public async Task<JsonObject> StockGetAsync(string key, CancellationToken token = default)
        => await GetAsync("stock_get", new() { ["key"] = key }, token);
    public async Task<JsonObject> StockSetAsync(string container, string operation, JsonObject fields, string identity = "", CancellationToken token = default)
    {
        var body = new JsonObject
        {
            ["container"] = container,
            ["operation"] = operation,
            ["fields"] = fields.DeepClone(),
        };
        if (identity.Length > 0) body["identity"] = identity;
        return await PostAsync("stock_set", body, false, token);
    }
    public async Task<JsonObject> AddonsAsync(CancellationToken token = default) => await GetAsync("addons", null, token);
    public async Task<JsonObject> MeshAsync(CancellationToken token = default) => await GetAsync("mesh", null, token);
    public async Task<JsonObject> MonitoringAsync(CancellationToken token = default) => await GetAsync("monitoring", null, token);
    public async Task<JsonObject> BackupConfigAsync(bool includeSecrets, CancellationToken token = default)
        => await PostAsync("backup_config", new JsonObject { ["include_secrets"] = includeSecrets ? "1" : "0" }, false, token);
    public async Task<JsonObject> RestoreConfigAsync(JsonObject backup, CancellationToken token = default)
    {
        var files = backup["files"] as JsonObject ?? throw new RouterException("The selected backup has no files object.");
        var payload = new JsonObject
        {
            ["format"] = Catalog.Text(backup["format"]),
            ["files"] = files.DeepClone(),
        };
        return await PostAsync("restore_config", payload, false, token);
    }
    public async Task<JsonObject> WgKeypairAsync(CancellationToken token = default)
        => await PostAsync("wg_keypair", new JsonObject(), false, token);
    public async Task<JsonObject> TestNotifyAsync(CancellationToken token = default)
        => await PostAsync("test_notify", new JsonObject(), false, token);
    public async Task<JsonObject> RestoreStatusAsync(CancellationToken token = default) => await GetAsync("restore_status", null, token);
    public async Task<JsonObject> LogsAsync(CancellationToken token = default) => await GetAsync("logs", null, token);
    public async Task<JsonObject> LogReadAsync(string id, CancellationToken token = default) => await GetAsync("log_read", new() { ["id"] = id }, token);
    public async Task<JsonObject> ToolsAsync(CancellationToken token = default) => await GetAsync("tools", null, token);
    public async Task<JsonObject> RunToolAsync(string id, CancellationToken token = default)
        => await GetAsync("tools", new() { ["tool"] = id }, token);

    public async Task<JsonObject> FeatureConfigAsync(string feature, CancellationToken token = default)
        => await GetAsync("feature_config", new() { ["feature"] = feature }, token);

    public async Task<JsonObject> SaveFeatureConfigAsync(string feature, JsonObject fields, bool enabled, JsonObject? extras, CancellationToken token = default)
    {
        var body = new JsonObject
        {
            ["feature"] = feature,
            ["enabled"] = enabled ? "1" : "0",
            ["fields"] = fields.DeepClone(),
        };
        if (extras is not null) body["extras"] = extras.DeepClone();
        return await PostAsync("save_feature_config", body, false, token);
    }

    public async Task<JsonObject> FeatureActionAsync(string feature, string operation, CancellationToken token = default)
        => await PostAsync("feature_action", new JsonObject { ["feature"] = feature, ["op"] = operation }, false, token);

    public async Task<JsonObject> RestoreCheckAsync(CancellationToken token = default)
        => await PostAsync("restore_check", new JsonObject(), false, token);

    public async Task<JsonObject> SaveGuiConfigAsync(JsonObject gui, CancellationToken token = default)
        => await PostAsync("save_gui_config", new JsonObject { ["gui"] = gui.DeepClone() }, false, token);

    public async Task<JsonObject> ChangePasswordAsync(string current, string password, string password2, CancellationToken token = default)
        => await PostAsync("change_password", new JsonObject
        {
            ["current"] = current,
            ["password"] = password,
            ["password2"] = password2,
        }, false, token);

    public async Task<JsonObject> RebootAsync(string confirm, CancellationToken token = default)
        => await PostAsync("reboot", new JsonObject { ["confirm"] = confirm }, false, token);

    public async Task<JsonObject> GetAsync(string action, Dictionary<string, string>? query = null, CancellationToken token = default)
        => await SendAsync(HttpMethod.Get, action, query, null, token);

    public async Task<JsonObject> PostAsync(string action, JsonObject body, bool noCsrf, CancellationToken token = default)
    {
        if (!testMode && !noCsrf && Csrf.Length == 0)
            throw new RouterException("Sign in to the CFW Web GUI before changing settings.");
        if (!noCsrf)
        {
            if (Csrf.Length == 0) throw new RouterException("The CFW Web GUI session has no CSRF token. Sign in again.");
            body["csrf"] = Csrf;
        }
        return await SendAsync(HttpMethod.Post, action, null, body, token);
    }

    async Task<JsonObject> SendAsync(HttpMethod method, string action, Dictionary<string, string>? query, JsonObject? body, CancellationToken token)
    {
        var url = $"{origin}?action={Uri.EscapeDataString(action)}";
        if (query is not null)
            foreach (var pair in query) url += "&" + Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value);
        using var request = new HttpRequestMessage(method, new Uri(url));
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        if (cookie is not null) request.Headers.TryAddWithoutValidation("Cookie", cookie);
        if (method == HttpMethod.Post)
            request.Content = new StringContent(body?.ToJsonString() ?? "{}", Encoding.UTF8, "application/json");
        using var reply = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (method == HttpMethod.Post && reply.Headers.TryGetValues("Set-Cookie", out var cookies))
            foreach (var value in cookies)
            {
                var match = Regex.Match(value, @"(?:^|,\s*)cfw_gui_sid=([^;\r\n]*)");
                if (!match.Success) continue;
                var tokenValue = Uri.UnescapeDataString(match.Groups[1].Value);
                if (tokenValue.Length == 0) cookie = null;
                else if (Regex.IsMatch(tokenValue, @"^[a-f0-9]{32,96}$")) cookie = "cfw_gui_sid=" + tokenValue;
            }
        await using var input = await reply.Content.ReadAsStreamAsync(token);
        using var memory = new MemoryStream();
        var buffer = new byte[65536];
        int count;
        while ((count = await input.ReadAsync(buffer, token)) > 0)
        {
            if (memory.Length + count > 4 * 1024 * 1024) throw new RouterException("CFW Web GUI response exceeded the display limit.");
            await memory.WriteAsync(buffer.AsMemory(0, count), token);
        }
        JsonObject? parsed;
        try { parsed = JsonNode.Parse(memory.ToArray()) as JsonObject; }
        catch (JsonException) { throw new RouterException(reply.IsSuccessStatusCode ? "The CFW Web GUI returned an unexpected response." : "The CFW Web GUI is not answering at this address. Check the address and port 8080."); }
        if (parsed is null) throw new RouterException("The CFW Web GUI returned an unexpected response.");
        if (!reply.IsSuccessStatusCode || parsed["ok"]?.GetValue<bool>() == false)
        {
            var message = Catalog.Text(parsed["error"]);
            if (message.Length == 0) message = $"CFW Web GUI returned HTTP {(int)reply.StatusCode}.";
            var authRequired = parsed["auth_required"]?.GetValue<bool>() == true;
            // The stock bridge reuses auth_required=true when its optional stock LCA
            // session is missing. That is not an expired CFW Web GUI session.
            var stockBridgeAction = action is "firmware_check" or "stock_get" or "stock_set" or "stock_login" or "stock_status" or "stock_schema" or "stock_logout";
            if (authRequired && stockBridgeAction && message.Contains("stock LCA", StringComparison.OrdinalIgnoreCase))
                throw new RouterException(message + " Sign in on Stock LCA Settings, then retry.", "CFW_STOCK_AUTH");
            if (reply.StatusCode == HttpStatusCode.Unauthorized || authRequired)
                throw new RouterException("The CFW Web GUI session expired. Sign in again. (" + message + ")", "CFW_AUTH");
            if (parsed["setup_required"]?.GetValue<bool>() == true)
                throw new RouterException("The CFW Web GUI needs first-time administrator setup at http://" + Address + ":" + Port + "/.", "CFW_SETUP");
            throw new RouterException(message, "CFW_" + (int)reply.StatusCode);
        }
        return parsed;
    }

    public void ClearSession() { cookie = null; Csrf = ""; User = ""; }
    public void Dispose() => http.Dispose();
}

internal static class CfwProtocol
{
    public static bool ValidAddress(string? address)
        => !string.IsNullOrWhiteSpace(address) && CredentialStore.IsPrivate(address.Trim());

    public static string BaseUrl(string address, int port = 8080) => $"http://{address.Trim()}:{port}/";

    /// <summary>Password rules mirrored from the CFW PHP backend, for immediate feedback.</summary>
    public static string PasswordProblem(string password, string? confirm = null)
    {
        if (password.Length < 8) return "Password must be at least 8 characters.";
        if (Encoding.UTF8.GetByteCount(password) > 128) return "Password is too long (max 128 bytes).";
        if (confirm is not null && password != confirm) return "Passwords do not match.";
        if (password.Any(c => c < 0x20 || c == 0x7f)) return "Password contains control characters.";
        return "";
    }

    public static string FieldOrderFeature(string pageId) => pageId == "vpn" ? "wireguard" : pageId;

    public static string HumanBytes(long bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        double value = bytes;
        var index = 0;
        while (value >= 1024 && index < units.Length - 1) { value /= 1024; index++; }
        return index == 0 ? $"{bytes} B" : value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " " + units[index];
    }
}

internal sealed record CfwCredential(string UserName, string Password)
{
    public override string ToString() => "CFW credential (values withheld)";
}

/// <summary>Encrypted-at-rest CFW administrator credential, separate from the stock LCA store.</summary>
internal static class CfwCredentialStore
{
    public static string DefaultDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ArrisControl", "CfwCredentials");

    static string PathFor(string directory, string address, int port)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(address.Trim().ToLowerInvariant() + ":" + port))).ToLowerInvariant();
        return Path.Combine(directory, "cfw-" + key + ".json");
    }

    public static string Save(string address, int port, string userName, string password, string? directory = null)
    {
        if (!CfwProtocol.ValidAddress(address)) throw new RouterException("A private router IPv4 address is required.");
        if (string.IsNullOrWhiteSpace(userName) || password.Length == 0) throw new RouterException("Enter the CFW administrator username and password.");
        directory ??= DefaultDirectory;
        Directory.CreateDirectory(directory);
        var target = PathFor(directory, address, port);
        var plain = JsonSerializer.SerializeToUtf8Bytes(new CfwCredential(userName.Trim(), password));
        var entropy = Encoding.UTF8.GetBytes($"ArrisCfwCredential.v1|{address.Trim()}|{port}");
        string? temporary = target + ".tmp";
        byte[]? check = null;
        try
        {
            var cipher = CredentialProtection.Protect(plain, entropy);
            check = CredentialProtection.Unprotect(cipher, entropy);
            if (!CryptographicOperations.FixedTimeEquals(plain, check)) throw new RouterException("Credential-protection verification failed. Nothing was saved.");
            var record = new
            {
                Format = "ARRIS-CfwCredential",
                Version = 1,
                Address = address.Trim(),
                Port = port,
                UserName = userName.Trim(),
                CreatedAtUTC = DateTimeOffset.UtcNow,
                Protection = CredentialProtection.Description,
                Ciphertext = Convert.ToBase64String(cipher),
            };
            File.WriteAllText(temporary, JsonSerializer.Serialize(record, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, target, true);
            temporary = null;
            return target;
        }
        catch (CryptographicException)
        {
            throw new RouterException("This device could not protect the CFW credential. Nothing was saved; plaintext storage is not used.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
            CryptographicOperations.ZeroMemory(entropy);
            if (check is not null) CryptographicOperations.ZeroMemory(check);
            if (temporary is not null && File.Exists(temporary)) File.Delete(temporary);
        }
    }

    public static CfwCredential? Load(string address, int port, string? directory = null)
    {
        directory ??= DefaultDirectory;
        var path = PathFor(directory, address, port);
        if (!File.Exists(path)) return null;
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new RouterException("Invalid CFW credential record.");
            if (Catalog.Text(root["Format"]) != "ARRIS-CfwCredential" || Catalog.Text(root["Version"]) != "1" ||
                Catalog.Text(root["Address"]) != address.Trim() || (int?)root["Port"] != port)
                throw new RouterException("CFW credential metadata changed. Sign in again.");
            var entropy = Encoding.UTF8.GetBytes($"ArrisCfwCredential.v1|{address.Trim()}|{port}");
            var cipher = Convert.FromBase64String(Catalog.Text(root["Ciphertext"]));
            byte[]? plain = null;
            try
            {
                plain = CredentialProtection.Unprotect(cipher, entropy);
                using var document = JsonDocument.Parse(plain);
                var user = document.RootElement.GetProperty("UserName").GetString();
                var pass = document.RootElement.GetProperty("Password").GetString();
                if (string.IsNullOrWhiteSpace(user) || string.IsNullOrEmpty(pass)) throw new RouterException("Empty CFW credential.");
                return new CfwCredential(user, pass);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(cipher);
                CryptographicOperations.ZeroMemory(entropy);
                if (plain is not null) CryptographicOperations.ZeroMemory(plain);
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or FormatException or KeyNotFoundException)
        {
            throw new RouterException("The saved CFW credential could not be read. Sign in again.");
        }
    }

    public static void Delete(string address, int port, string? directory = null)
    {
        var path = PathFor(directory ?? DefaultDirectory, address, port);
        if (File.Exists(path)) File.Delete(path);
    }
}
