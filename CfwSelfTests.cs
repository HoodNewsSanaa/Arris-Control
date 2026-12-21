using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace ArrisControl;

internal static class CfwSelfTests
{
    static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    static void Refuse(Func<Task> action, string message)
    {
        try { action().GetAwaiter().GetResult(); }
        catch (RouterException) { return; }
        throw new InvalidOperationException(message);
    }

    public static async Task RunAsync()
    {
        using var handler = new FakeCfwHandler();
        using var client = new CfwClient("192.168.7.1", 8080, handler);
        var session = await client.SessionAsync();
        Check(session["setup_required"]!.GetValue<bool>() && !session["authenticated"]!.GetValue<bool>(), "Fresh CFW session was not setup-required.");
        Check(handler.Requests == 1 && handler.LastMethod == "GET" && handler.LastAction == "session", "session request was not a GET api.php?action=session.");
        Refuse(() => client.OverviewAsync(), "Authenticated endpoint worked before sign-in.");

        var problem = CfwProtocol.PasswordProblem("short");
        Check(problem.Contains("8"), "Short CFW password was not rejected locally.");
        Check(CfwProtocol.PasswordProblem("FictionalCfwPass1!") == "", "Valid CFW password was rejected locally.");
        Check(CfwProtocol.PasswordProblem("FictionalCfwPass1!", "different").Contains("match"), "Mismatched confirmation was not rejected locally.");

        var setup = await client.SetupAsync("admin", "FictionalCfwPass1!", "FictionalCfwPass1!");
        Check(client.Authenticated && client.User == "admin" && client.Csrf == "csrf-token-1", "First-run setup did not adopt cookie/CSRF session.");
        Check(handler.LastBody?["username"]?.GetValue<string>() == "admin" && handler.LastBody?["password2"]?.GetValue<string>() == "FictionalCfwPass1!", "setup body omitted username/password2.");
        Check(handler.LastCsrfHeader || handler.LastBody?["csrf"] is null, "setup unexpectedly required a CSRF token.");

        var overview = await client.OverviewAsync();
        Check(overview["memory"]?["used_percent"]?.GetValue<double>() == 55.5 && handler.LastCookie == "cfw_gui_sid=" + new string('a', 48), "overview did not use the adopted session cookie or return parsed JSON.");

        var fields = new JsonObject { ["UPLOAD_KBIT"] = "10000", ["ENABLE_EGRESS"] = "1" };
        var extras = new JsonObject { ["extra_conf"] = "# note\n" };
        await client.SaveFeatureConfigAsync("qos", fields, true, extras);
        Check(handler.LastMethod == "POST" && handler.LastAction == "save_feature_config", "feature save was not a POST to save_feature_config.");
        Check(handler.LastBody?["feature"]?.GetValue<string>() == "qos" && handler.LastBody?["enabled"]?.GetValue<string>() == "1", "feature save omitted feature/enabled.");
        Check(handler.LastBody?["fields"]?["UPLOAD_KBIT"]?.GetValue<string>() == "10000" && handler.LastBody?["extras"]?["extra_conf"]?.GetValue<string>() == "# note\n", "feature save omitted fields/extras.");
        Check(handler.LastBody?["csrf"]?.GetValue<string>() == "csrf-token-1", "feature save omitted the per-session CSRF token.");

        var action = await client.FeatureActionAsync("qos", "status");
        Check(handler.LastBody?["op"]?.GetValue<string>() == "status" && action["rc"]?.GetValue<int>() == 0, "feature action shape changed.");

        var mesh = await client.MeshAsync();
        Check(mesh["ok"]!.GetValue<bool>() && mesh["nodes"] is JsonArray { Count: 2 }, "CFW mesh response was not parsed.");
        var fwcheck = await client.FirmwareCheckAsync();
        Check(handler.LastMethod == "GET" && handler.LastAction == "firmware_check" &&
              fwcheck["ok"]?.GetValue<bool>() == true && fwcheck["read_only"]?.GetValue<bool>() == true &&
              fwcheck["status"]?.GetValue<string>() == "Unknown" &&
              fwcheck["current_version"]?.GetValue<string>() == "AXR.0814.240522.10" &&
              fwcheck["source_host"]?.GetValue<string>() == "plt.surfboardconnect.com",
              "firmware_check did not return the read-only stock update-source status.");
        var stockStatus = await client.StockStatusAsync();
        Check(handler.LastAction == "stock_status" && stockStatus["authenticated"]?.GetValue<bool>() == true, "stock_status did not report the bridge session.");
        var stockSchema = await client.StockSchemaAsync();
        Check(handler.LastAction == "stock_schema" && stockSchema["categories"] is JsonArray { Count: 2 } &&
              stockSchema["categories"]![1]!["blocked"]!.GetValue<bool>(), "stock_schema did not parse categories/conflict flags.");
        var stockLogin = await client.StockLoginAsync("admin", "FictionalStockPass1!");
        Check(handler.LastAction == "stock_login" && handler.LastMethod == "POST" && handler.LastBody?["csrf"]?.GetValue<string>() == "csrf-token-1" &&
              handler.LastBody?["username"]?.GetValue<string>() == "admin" && handler.LastBody?["password"]?.GetValue<string>() == "FictionalStockPass1!" &&
              stockLogin["ok"]?.GetValue<bool>() == true, "stock_login did not send the bridge credentials with CSRF.");
        var stockValue = await client.StockGetAsync("WIFI_24G_ALL");
        Check(handler.LastAction == "stock_get" && handler.LastRawQuery.Contains("key=WIFI_24G_ALL", StringComparison.Ordinal) &&
              stockValue["value"]?["SSIDNAME"]?.GetValue<string>() == "Pomarancze", "stock_get did not request/parse the allowlisted container.");
        var stockSetFields = new JsonObject { ["SSIDNAME"] = "Pomarancze", ["PASSPHRASE"] = "FictionalWifiPass1" };
        var stockSet = await client.StockSetAsync("WIFI_24G", "MODIFY", stockSetFields, "1");
        Check(handler.LastAction == "stock_set" && handler.LastBody?["csrf"]?.GetValue<string>() == "csrf-token-1" &&
              handler.LastBody?["container"]?.GetValue<string>() == "WIFI_24G" && handler.LastBody?["operation"]?.GetValue<string>() == "MODIFY" &&
              handler.LastBody?["identity"]?.GetValue<string>() == "1" && handler.LastBody?["fields"]?["SSIDNAME"]?.GetValue<string>() == "Pomarancze" &&
              stockSet["ok"]?.GetValue<bool>() == true, "stock_set did not send the complete allowlisted write envelope.");
        await client.StockLogoutAsync();
        Check(handler.LastAction == "stock_logout" && handler.LastBody?["csrf"]?.GetValue<string>() == "csrf-token-1", "stock_logout did not use an authenticated POST.");
        handler.StockSignedIn = false;
        RouterException? missingStock = null;
        try { await client.FirmwareCheckAsync(); } catch (RouterException ex) { missingStock = ex; }
        Check(missingStock?.Code == "CFW_STOCK_AUTH" && missingStock.Message.Contains("stock LCA", StringComparison.OrdinalIgnoreCase) &&
              client.Authenticated, "Missing stock bridge session was misreported as an expired CFW session.");
        handler.StockSignedIn = true;
        var monitoring = await client.MonitoringAsync();
        Check(monitoring["ok"]!.GetValue<bool>() && monitoring["interfaces"] is JsonArray { Count: 1 } && monitoring["cpu"]?["sample"]?["total"]?.GetValue<long>() == 100, "CFW monitoring response was not parsed.");
        var backup = await client.BackupConfigAsync(false);
        Check(backup["format"]?.GetValue<string>() == "W30-CFW-ConfigBackup" && backup["files"]?["cfw.conf"]?.GetValue<string>() == "ENABLE_DNS=0\n", "CFW non-secret backup response was not parsed.");
        Check(handler.LastBody?["include_secrets"]?.GetValue<string>() == "0", "backup_config did not send include_secrets flag.");
        var restored = await client.RestoreConfigAsync(backup);
        Check(restored["written"]?.GetValue<int>() == 1 && handler.LastAction == "restore_config" && handler.LastBody?["format"]?.GetValue<string>() == "W30-CFW-ConfigBackup", "restore_config did not send backup payload.");
        Check(handler.LastBody?["files"]?["cfw.conf"]?.GetValue<string>() == "ENABLE_DNS=0\n", "restore_config did not include files map.");
        var keypair = await client.WgKeypairAsync();
        Check(handler.LastAction == "wg_keypair" && handler.LastBody?["csrf"]?.GetValue<string>() == "csrf-token-1" && keypair["private_key"]?.GetValue<string>() == "FICTIONALPRIVATEKEY000000000000000000000000=", "wg_keypair did not use authenticated POST.");
        var notify = await client.TestNotifyAsync();
        Check(handler.LastAction == "test_notify" && handler.LastBody?["csrf"]?.GetValue<string>() == "csrf-token-1" && notify["ok"]?.GetValue<bool>() == true, "test_notify did not use authenticated POST.");
        var logs = await client.LogsAsync();
        Check(logs["sources"] is JsonArray { Count: 2 }, "CFW logs list was not parsed.");
        var log = await client.LogReadAsync("cfw");
        Check(log["content"]?.GetValue<string>() == "boot complete", "CFW log read query did not include id.");
        Check(handler.LastRawQuery.Contains("id=cfw", StringComparison.Ordinal), "log_read did not send id query parameter.");
        var tools = await client.ToolsAsync();
        Check(tools["tools"] is JsonArray { Count: 2 }, "CFW tools list was not parsed.");
        var tool = await client.RunToolAsync("ps");
        Check(tool["output"]?.GetValue<string>() == "pid 1 init", "CFW tool run did not include tool parameter.");
        Check(handler.LastRawQuery.Contains("tool=ps", StringComparison.Ordinal), "tools run did not send tool query parameter.");

        var gui = new JsonObject { ["GUI_PORT"] = "8080", ["GUI_BIND"] = "0.0.0.0", ["GUI_SESSION_MINUTES"] = "60", ["GUI_ENABLE"] = "1" };
        await client.SaveGuiConfigAsync(gui);
        Check(handler.LastBody?["gui"]?["GUI_PORT"]?.GetValue<string>() == "8080", "GUI save body omitted gui object.");
        await client.ChangePasswordAsync("old", "FictionalCfwPass2!", "FictionalCfwPass2!");
        Check(handler.LastBody?["current"]?.GetValue<string>() == "old" && handler.LastBody?["password2"]?.GetValue<string>() == "FictionalCfwPass2!", "password change body omitted fields.");
        await client.RebootAsync("REBOOT");
        Check(handler.LastBody?["confirm"]?.GetValue<string>() == "REBOOT", "reboot body omitted typed confirmation.");

        // The fake backend rejected a wrong password and returned an error message without a 500.
        using (var wrong = new CfwClient("192.168.7.1", 8080, new FakeCfwHandler { RejectLogin = true }))
        {
            Refuse(() => wrong.LoginAsync("admin", "wrong-password"), "Rejected CFW login was accepted.");
            Check(!wrong.Authenticated, "Rejected CFW login left an authenticated session.");
        }

        // A server-side expired session surfaces auth_required and clears local state only on explicit logout.
        handler.ExpireSession = true;
        Refuse(() => client.OverviewAsync(), "Expired CFW session did not return an auth error.");
        Check(client.Authenticated && client.Csrf == "csrf-token-1", "Auth failure corrupted client state unexpectedly.");
        await client.LogoutAsync();
        Check(!client.Authenticated && !client.HasSessionCookie, "Logout left the CFW session authenticated.");

        // Re-login after logout and ensure the session cookie/token are replaced.
        handler.ExpireSession = false;
        await client.LoginAsync("admin", "FictionalCfwPass1!");
        Check(client.Csrf == "csrf-token-2" && client.HasSessionCookie, "Login did not replace old session cookie/CSRF.");
        await client.LogoutAsync();
        Check(!client.Authenticated && !client.HasSessionCookie, "Second logout did not clear the CFW session.");

        // Credential store round trip, address/port binding and metadata tamper refusal.
        var folder = Path.Combine(Path.GetTempPath(), "cfw-credential-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            CfwCredentialStore.Save("192.168.7.1", 8080, "admin", "FictionalCfwPass1!", folder);
            var loaded = CfwCredentialStore.Load("192.168.7.1", 8080, folder);
            Check(loaded is not null && loaded.UserName == "admin" && loaded.Password == "FictionalCfwPass1!", "Encrypted CFW credential did not round-trip.");
            Check(CfwCredentialStore.Load("192.168.7.2", 8080, folder) is null && CfwCredentialStore.Load("192.168.7.1", 8081, folder) is null, "CFW credential was not bound to address/port.");
            var path = Directory.GetFiles(folder, "cfw-*.json").Single();
            var text = File.ReadAllText(path);
            Check(!text.Contains("FictionalCfwPass1!", StringComparison.Ordinal), "CFW credential was stored in plaintext.");
            var root = JsonNode.Parse(text)!.AsObject();
            root["Address"] = "192.168.7.2";
            File.WriteAllText(path, root.ToJsonString());
            Refuse(() => { CfwCredentialStore.Load("192.168.7.1", 8080, folder); return Task.CompletedTask; }, "Tampered CFW credential metadata was accepted.");
            CfwCredentialStore.Delete("192.168.7.1", 8080, folder);
            Check(Directory.GetFiles(folder, "cfw-*.json").Length == 0, "CFW credential delete did not remove the record.");
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }

        Check(!CfwProtocol.ValidAddress("8.8.8.8") && CfwProtocol.ValidAddress("192.168.7.1") && CfwProtocol.BaseUrl("192.168.7.1") == "http://192.168.7.1:8080/", "CFW address validation/base URL failed.");
        Check(CfwProtocol.FieldOrderFeature("vpn") == "wireguard" && CfwProtocol.FieldOrderFeature("qos") == "qos", "CFW feature page id mapping failed.");
    }

    sealed class FakeCfwHandler : HttpMessageHandler
    {
        public int Requests;
        public string LastMethod = "", LastAction = "", LastRawQuery = "", LastCookie = "";
        public JsonObject? LastBody;
        public bool LastCsrfHeader;
        public bool RejectLogin, ExpireSession, StockSignedIn = true;
        string? cookie;
        int sessionVersion;

        static Dictionary<string, string> ParseQuery(string query)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = part.Split('=', 2);
                result[Uri.UnescapeDataString(kv[0].Replace('+', ' '))] = kv.Length > 1 ? Uri.UnescapeDataString(kv[1].Replace('+', ' ')) : "";
            }
            return result;
        }

        static HttpResponseMessage Json(JsonObject body, int status = 200, string? setCookie = null)
        {
            var response = new HttpResponseMessage((HttpStatusCode)status)
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
            };
            if (setCookie is not null) response.Headers.TryAddWithoutValidation("Set-Cookie", setCookie);
            return response;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            LastMethod = request.Method.Method;
            LastRawQuery = request.RequestUri!.Query;
            LastCookie = request.Headers.TryGetValues("Cookie", out var cookieValues) ? string.Join(";", cookieValues) : "";
            var query = ParseQuery(request.RequestUri.Query);
            LastAction = query.GetValueOrDefault("action", "");
            LastCsrfHeader = request.Headers.Contains("X-CSRF-Token");
            string? bodyText = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            LastBody = bodyText is null ? null : JsonNode.Parse(bodyText) as JsonObject;
            var action = LastAction;
            var csrf = LastBody?["csrf"]?.GetValue<string>();

            if (action == "session")
                return Json(new JsonObject { ["ok"] = true, ["authenticated"] = cookie is not null, ["setup_required"] = sessionVersion == 0, ["user"] = cookie is null ? "" : "admin", ["csrf"] = cookie is null ? "" : "csrf-token-" + sessionVersion, ["gui"] = new JsonObject { ["GUI_PORT"] = "8080" } });

            if (action == "setup")
            {
                sessionVersion = 1;
                cookie = "cfw_gui_sid=" + new string('a', 48);
                return Json(new JsonObject { ["ok"] = true, ["authenticated"] = true, ["setup_required"] = false, ["user"] = "admin", ["csrf"] = "csrf-token-1" }, 200, cookie);
            }
            if (action == "login")
            {
                if (RejectLogin) return Json(new JsonObject { ["ok"] = false, ["error"] = "invalid username or password" }, 401);
                sessionVersion = 2;
                cookie = "cfw_gui_sid=" + new string('b', 48);
                return Json(new JsonObject { ["ok"] = true, ["authenticated"] = true, ["setup_required"] = false, ["user"] = "admin", ["csrf"] = "csrf-token-2" }, 200, cookie);
            }
            if (action == "logout")
            {
                if (cookie is not null && csrf == null) return Json(new JsonObject { ["ok"] = false, ["error"] = "invalid CSRF token" }, 403);
                cookie = null; sessionVersion = 0;
                return Json(new JsonObject { ["ok"] = true }, 200, "cfw_gui_sid=; Path=/; Max-Age=0");
            }
            if (cookie is null || ExpireSession)
                return Json(new JsonObject { ["ok"] = false, ["error"] = "authentication required", ["auth_required"] = true }, 401);

            if (request.Method == HttpMethod.Post)
            {
                var expected = "csrf-token-" + sessionVersion;
                if (csrf != expected) return Json(new JsonObject { ["ok"] = false, ["error"] = "invalid CSRF token" }, 403);
            }

            switch (action)
            {
                case "overview":
                    return Json(new JsonObject { ["ok"] = true, ["memory"] = new JsonObject { ["used_percent"] = 55.5 } });
                case "save_feature_config":
                    return Json(new JsonObject { ["ok"] = true, ["feature"] = LastBody?["feature"]?.GetValue<string>() });
                case "feature_action":
                    return Json(new JsonObject { ["ok"] = true, ["rc"] = 0, ["output"] = "running" });
                case "mesh":
                    return Json(new JsonObject { ["ok"] = true, ["nodes"] = new JsonArray(new JsonObject { ["name"] = "Main" }, new JsonObject { ["name"] = "Satellite 1" }), ["links"] = new JsonArray(), ["radios"] = new JsonArray() });
                case "firmware_check":
                    if (!StockSignedIn) return Json(new JsonObject { ["ok"] = false, ["auth_required"] = true, ["error"] = "stock LCA session not established; sign in first" }, 401);
                    return Json(new JsonObject { ["ok"] = true, ["read_only"] = true, ["status"] = "Unknown", ["percentage"] = "0", ["current_version"] = "AXR.0814.240522.10", ["upgrade_version"] = "", ["source_host"] = "plt.surfboardconnect.com", ["message"] = "Read-only stock update-source check." });
                case "stock_status":
                    return Json(new JsonObject { ["ok"] = true, ["authenticated"] = StockSignedIn });
                case "stock_schema":
                    return Json(new JsonObject { ["ok"] = true, ["categories"] = new JsonArray(
                        new JsonObject { ["container"] = "WIFI_24G", ["key"] = "WIFI_24G_ALL", ["label"] = "Main Wi-Fi 2.4 GHz", ["blocked"] = false, ["fields"] = new JsonArray() },
                        new JsonObject { ["container"] = "NETWORKDNS", ["key"] = "NETWORKDNS_ALL", ["label"] = "Stock WAN DNS servers", ["blocked"] = true, ["blocked_message"] = "Managed by CFW DNS Director." }) });
                case "stock_login":
                    StockSignedIn = true;
                    return Json(new JsonObject { ["ok"] = true, ["message"] = "Stock LCA session established." });
                case "stock_get":
                    if (!StockSignedIn) return Json(new JsonObject { ["ok"] = false, ["auth_required"] = true, ["error"] = "stock LCA session not established; sign in first" }, 401);
                    return Json(new JsonObject { ["ok"] = true, ["key"] = query.GetValueOrDefault("key", ""), ["value"] = new JsonObject { ["SSIDNAME"] = "Pomarancze" } });
                case "stock_set":
                    if (!StockSignedIn) return Json(new JsonObject { ["ok"] = false, ["auth_required"] = true, ["error"] = "stock LCA session not established; sign in first" }, 401);
                    return Json(new JsonObject { ["ok"] = true, ["message"] = "Stock LCA setting saved.", ["container"] = LastBody?["container"]?.GetValue<string>() });
                case "stock_logout":
                    StockSignedIn = false;
                    return Json(new JsonObject { ["ok"] = true, ["message"] = "Stock LCA session cleared." });
                case "monitoring":
                    return Json(new JsonObject { ["ok"] = true, ["cpu"] = new JsonObject { ["sample"] = new JsonObject { ["total"] = 100, ["idle"] = 50 } }, ["memory"] = new JsonObject { ["used_percent"] = 50.0 }, ["interfaces"] = new JsonArray(new JsonObject { ["name"] = "br0", ["rx_bytes"] = 1000, ["tx_bytes"] = 2000 }), ["clients"] = new JsonArray(), ["wifi"] = new JsonArray(), ["conntrack"] = new JsonObject { ["count"] = 3, ["limit"] = 1000 } });
                case "wg_keypair":
                    return Json(new JsonObject { ["ok"] = true, ["private_key"] = "FICTIONALPRIVATEKEY000000000000000000000000=", ["public_key"] = "FICTIONALPUBLICKEY0000000000000000000000000=", ["notice"] = "not stored" });
                case "test_notify":
                    return Json(new JsonObject { ["ok"] = true, ["rc"] = 0, ["output"] = "cfw-notify: sent event=test" });
                case "backup_config":
                    return Json(new JsonObject { ["ok"] = true, ["format"] = "W30-CFW-ConfigBackup", ["version"] = 1, ["files"] = new JsonObject { ["cfw.conf"] = "ENABLE_DNS=0\n" }, ["omitted"] = new JsonArray() });
                case "restore_config":
                    return Json(new JsonObject { ["ok"] = true, ["written"] = 1, ["files"] = new JsonArray("cfw.conf"), ["message"] = "Restored 1 file(s)." });
                case "logs":
                    return Json(new JsonObject { ["ok"] = true, ["sources"] = new JsonArray(new JsonObject { ["id"] = "cfw" }, new JsonObject { ["id"] = "restore" }) });
                case "log_read":
                    return Json(new JsonObject { ["ok"] = true, ["id"] = query.GetValueOrDefault("id", ""), ["content"] = "boot complete" });
                case "tools":
                    if (!query.ContainsKey("tool"))
                        return Json(new JsonObject { ["ok"] = true, ["tools"] = new JsonArray(new JsonObject { ["id"] = "ps", ["label"] = "Processes" }, new JsonObject { ["id"] = "free", ["label"] = "Memory" }) });
                    return Json(new JsonObject { ["ok"] = true, ["command"] = "ps", ["output"] = "pid 1 init", ["rc"] = 0 });
                case "save_gui_config":
                    return Json(new JsonObject { ["ok"] = true, ["gui"] = LastBody?["gui"]?.DeepClone() });
                case "change_password":
                    return Json(new JsonObject { ["ok"] = true, ["message"] = "administrator password updated" });
                case "reboot":
                    return Json(new JsonObject { ["ok"] = true, ["message"] = "reboot requested" });
                default:
                    return Json(new JsonObject { ["ok"] = false, ["error"] = "unknown action" }, 400);
            }
        }
    }
}
