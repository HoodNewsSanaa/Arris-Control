using Android.App;
using Android.Content;
using Android.Text;
using Android.Views;
using Android.Widget;
using System.Text.Json.Nodes;
using Color = Android.Graphics.Color;

namespace ArrisControl;

public sealed partial class MainActivity
{
    static string CfwVal(JsonNode? node, string key) => node is JsonObject obj ? Catalog.Text(obj[key]) : "";
    static string CfwVal(JsonNode? node) => Catalog.Text(node);
    static bool CfwTrue(JsonNode? node, string key)
    {
        var text = CfwVal(node, key).Trim().ToLowerInvariant();
        return text is "true" or "1" or "yes";
    }
    static string CfwJoin(JsonNode? node)
        => node is JsonArray array ? string.Join(", ", array.Select(item => Catalog.Text(item)).Where(item => item.Length > 0))
           : node is null ? "" : Catalog.Text(node);
    static string CfwDisplay(string value) => string.IsNullOrWhiteSpace(value) ? "-" : value;
    static string CfwNumber(string value, string suffix = "") => string.IsNullOrEmpty(value) ? "-" : value + suffix;

    void CfwLine(LinearLayout parent, string text, bool mono = false, bool selectable = false)
    {
        var label = Label(text, 14, color: Palette.Text);
        if (mono) label.SetTypeface(Android.Graphics.Typeface.Monospace, Android.Graphics.TypefaceStyle.Normal);
        if (selectable) label.SetTextIsSelectable(true);
        parent.AddView(label);
    }

    void CfwKv(LinearLayout parent, string key, string value) => CfwLine(parent, key + ":  " + CfwDisplay(value));

    EditText CfwMultiline(LinearLayout parent, string label, string value, Action onChange)
    {
        parent.AddView(Label(label, 13, color: Palette.Muted));
        var field = new EditText(this)
        {
            Text = value,
            TextSize = 13,
            InputType = InputTypes.ClassText | InputTypes.TextFlagMultiLine | InputTypes.TextFlagNoSuggestions,
            Gravity = GravityFlags.Top | GravityFlags.Left,
        };
        field.SetSingleLine(false);
        field.SetMinLines(6);
        field.SetTextColor(Palette.Text);
        field.SetHintTextColor(Palette.Muted);
        field.SetTypeface(Android.Graphics.Typeface.Monospace, Android.Graphics.TypefaceStyle.Normal);
        field.Background = Surface(12, Palette.InputBg);
        field.SetPadding(Dp(12), Dp(10), Dp(12), Dp(10));
        field.SaveEnabled = false;
        field.TextChanged += (_, _) => onChange();
        parent.AddView(field, new LinearLayout.LayoutParams(-1, -2) { BottomMargin = Dp(14) });
        return field;
    }

    void RenderCfwPage(CfwPage page, JsonObject data)
    {
        switch (page.Id)
        {
            case "dashboard": RenderCfwDashboard(data); break;
            case "mesh": RenderCfwMesh(data); break;
            case "monitoring": RenderCfwMonitoring(data); break;
            case "monitor": RenderCfwFeaturePage(page, "monitor", data); break;
            case "stock": RenderCfwStockBridgePage(data); break;
            case "qos": RenderCfwFeaturePage(page, "qos", data); break;
            case "firewall": RenderCfwFeaturePage(page, "firewall", data); break;
            case "dns": RenderCfwFeaturePage(page, "dns", data); break;
            case "vpn": RenderCfwFeaturePage(page, "wireguard", data); break;
            case "uptime": RenderCfwFeaturePage(page, "uptime", data); break;
            case "ssh": RenderCfwFeaturePage(page, "ssh", data); break;
            case "sched": RenderCfwFeaturePage(page, "sched", data); break;
            case "notify": RenderCfwFeaturePage(page, "notify", data); break;
            case "network": RenderCfwNetwork(data); break;
            case "firmware": RenderCfwFirmware(data); break;
            case "admin": RenderCfwAdmin(data); break;
            case "logs": RenderCfwLogs(data); break;
            case "addons": RenderCfwAddons(data); break;
            case "tools": RenderCfwTools(data); break;
        }
    }

    void RenderCfwDashboard(JsonObject data)
    {
        var network = data["network"] as JsonObject;
        var wanUp = network is not null && CfwTrue(network, "wan_up");
        var summary = Card("Network Map", "System status, network topology and CFW service overview.", chipText: wanUp ? "WAN route present" : "No default route", chipColor: wanUp ? Palette.Success : Palette.Warning);
        var memory = data["memory"] as JsonObject;
        var cpu = data["cpu"] as JsonObject;
        CfwKv(summary, "CFW version", CfwVal(data["versions"], "cfw_version"));
        CfwKv(summary, "Stock version", CfwVal(data["versions"], "stock_version"));
        CfwKv(summary, "Kernel", CfwVal(data["kernel"], "sysname") + " " + CfwVal(data["kernel"], "release") + " (" + CfwVal(data["kernel"], "machine") + ")");
        CfwKv(summary, "Hostname", CfwVal(data["kernel"], "hostname"));
        CfwKv(summary, "Uptime", CfwVal(data, "uptime_human"));
        CfwKv(summary, "Memory", CfwVal(memory, "used_human") + " / " + CfwVal(memory, "total_human") + " (" + CfwVal(memory, "used_percent") + "% used, " + CfwVal(memory, "available_human") + " available)");
        CfwKv(summary, "RAM detail", "MemFree " + CfwVal(memory, "free_kb") + " kB, buffers " + CfwVal(memory, "buffers_kb") + " kB, cached " + CfwVal(memory, "cached_kb") + " kB, used " + CfwVal(memory, "used_kb") + " kB");
        CfwKv(summary, "CPU", CfwVal(cpu, "model") + " | " + CfwVal(cpu, "cpus") + " cores | load " + CfwVal(cpu, "load1") + " / " + CfwVal(cpu, "load5") + " / " + CfwVal(cpu, "load15"));
        CfwKv(summary, "CPU temperature", CfwVal(cpu, "temp_c").Length > 0 ? CfwVal(cpu, "temp_c") + " C (main router thermal_zone0)" : "Not reported");
        CfwKv(summary, "WAN", (CfwVal(network, "wan_interface") + " | " + CfwVal(network, "wan_ipv4") + " | default route: " + CfwVal(network?["default_route"], "raw")).Trim());
        CfwKv(summary, "LAN", CfwVal(network, "lan_ipv4"));
        CfwKv(summary, "Generated", CfwVal(data, "generated_at"));

        var restore = data["restore"] as JsonObject;
        var gate = Card("CFE Rootfs Gate", "Duplicate-PEB bypass and stock-PEB self-restore status.", chipText: CfwDisplay(CfwVal(restore, "result")), chipColor: CfwVal(restore, "result") is "ok" or "check_ok" ? Palette.Success : Palette.Warning);
        CfwKv(gate, "Result", CfwVal(restore, "result")); CfwKv(gate, "Message", CfwVal(restore, "message"));
        CfwKv(gate, "Time", CfwVal(restore, "time")); CfwKv(gate, "Enabled", CfwTrue(restore, "enabled") ? "yes" : "no");
        CfwKv(gate, "Restored this boot", CfwTrue(restore, "done_this_boot") ? "yes at " + CfwVal(restore, "done_time") : "not yet / skipped");
        CfwKv(gate, "Target PEBs", CfwVal(restore, "target_start_peb") + " + " + CfwVal(restore, "target_count") + " (source block " + CfwVal(restore, "source_block") + ")");
        CfwKv(gate, "Source SHA-256", CfwVal(restore, "source_sha256"));

        var services = Card("CFW Services", "Built-in CFW services and their runtime state.");
        foreach (var service in CfwArray(data["services"]))
            CfwLine(services, CfwDisplay(CfwVal(service, "title")) + " [" + CfwVal(service, "id") + "]: " + (CfwTrue(service, "enabled") ? "Enabled" : "Disabled") + ", " + (CfwTrue(service, "running") ? "Running" : "Stopped") + " - " + CfwVal(service, "detail"));

        RenderCfwNetworkReadOnly(network);
        var boot = data["boot"] as JsonObject;
        if (boot is not null)
        {
            var bootCard = Card("Boot", "Kernel command line, root device and bootstate.");
            CfwKv(bootCard, "Command line", CfwVal(boot, "cmdline")); CfwKv(bootCard, "Root", CfwVal(boot, "root"));
            CfwKv(bootCard, "UBI rootfs", "mtd=" + CfwVal(boot, "ubi_mtd") + " block=" + CfwVal(boot, "ubi_block"));
            CfwKv(bootCard, "Bootstate", CfwVal(boot, "bootstate"));
        }
        if (data["gui"] is JsonObject gui)
        {
            var guiCard = Card("Web GUI Service", "Current /data/cfw/etc/gui.conf values.");
            foreach (var kv in gui) CfwKv(guiCard, kv.Key, Catalog.Text(kv.Value));
        }
    }

    static List<JsonObject> CfwArray(JsonNode? node) => node is JsonArray array ? array.OfType<JsonObject>().ToList() : [];

    void RenderCfwNetworkReadOnly(JsonObject? network)
    {
        if (network is null) return;
        var routing = Card("Routing & DNS", "Default gateway, route table and configured resolvers.");
        var defaultRoute = network["default_route"] as JsonObject;
        if (defaultRoute is null && network["route"] is JsonObject routeObj) defaultRoute = routeObj["default"] as JsonObject;
        JsonNode? routesNode = network["routes"];
        if (routesNode is null && network["route"] is JsonObject routeRows) routesNode = routeRows["routes"];
        JsonNode? dnsNode = network["dns_servers"];
        if (dnsNode is null && network["dns"] is JsonObject dnsObj) dnsNode = dnsObj["servers"];
        CfwKv(routing, "Default route", CfwVal(defaultRoute, "raw"));
        CfwKv(routing, "Via / device", CfwVal(defaultRoute, "via") + " / " + CfwVal(defaultRoute, "dev"));
        CfwKv(routing, "WAN interface", CfwVal(network, "wan_interface"));
        CfwKv(routing, "WAN address", CfwVal(network, "wan_ipv4"));
        CfwKv(routing, "LAN address", CfwVal(network, "lan_ipv4"));
        CfwKv(routing, "DNS servers", CfwJoin(dnsNode));
        CfwLine(routing, "Routes:\n" + CfwDisplay(CfwJoin(routesNode).Replace(", ", "\n")), mono: true, selectable: true);

        var ifaces = Card("Network Interfaces", "Interfaces reported by ip link.");
        foreach (var iface in CfwArray(network["interfaces"]))
            CfwLine(ifaces, CfwVal(iface, "name") + ": state " + CfwVal(iface, "state") + " | IPv4 " + CfwDisplay(CfwVal(iface, "primary_ipv4")) +
                " | MAC " + CfwDisplay(CfwVal(iface, "mac")) + " | MTU " + CfwVal(iface, "mtu") + " | flags " + CfwVal(iface, "flags"));

        var clients = Card("Connected Clients", "ARP-discovered LAN clients with DHCP lease hostnames when reported.");
        var clientRows = CfwArray(network["clients"]);
        if (clientRows.Count == 0) clients.AddView(Label("No ARP clients discovered. LAN hosts appear after they exchange traffic with the router.", 13, color: Palette.Muted));
        foreach (var client in clientRows)
            CfwLine(clients, CfwDisplay(CfwVal(client, "hostname")) + " | " + CfwVal(client, "ip") + " | " + CfwVal(client, "mac") + " | " + CfwVal(client, "dev") + " | " + CfwVal(client, "type"));
    }

    void RenderCfwNetwork(JsonObject data)
    {
        var network = data["network"] as JsonObject;
        var n = network ?? data;
        RenderCfwNetworkReadOnly(n);
        if (n["boot"] is JsonObject boot)
        {
            var card = Card("Boot / Root", "Root device and UBI layout.");
            CfwKv(card, "Root device", CfwVal(boot, "root"));
            CfwKv(card, "UBI rootfs", "mtd=" + CfwVal(boot, "ubi_mtd") + " block=" + CfwVal(boot, "ubi_block"));
            CfwKv(card, "Command line", CfwVal(boot, "cmdline"));
            CfwKv(card, "Bootstate", CfwVal(boot, "bootstate"));
        }
        var mtd = Card("Flash Partitions (MTD)", "Partition table from /proc/mtd.");
        foreach (var part in CfwArray(n["mtd"]))
            CfwLine(mtd, CfwDisplay(CfwVal(part, "dev")) + " | " + CfwDisplay(CfwVal(part, "label")) + " | " + CfwVal(part, "size_human") + " (" + CfwVal(part, "size_hex") + ") | erase " + CfwVal(part, "erase_bytes"));
    }

    void RenderCfwFirmware(JsonObject data)
    {
        var info = Card("Firmware Information", "Read-only CFW, stock firmware, kernel and boot data.");
        CfwKv(info, "CFW version", CfwVal(data["versions"], "cfw_version"));
        CfwKv(info, "Stock version", CfwVal(data["versions"], "stock_version"));
        CfwKv(info, "Kernel", CfwVal(data["kernel"], "sysname") + " " + CfwVal(data["kernel"], "release") + " (" + CfwVal(data["kernel"], "machine") + ")");
        CfwKv(info, "Kernel build", CfwVal(data["kernel"], "version"));
        CfwKv(info, "Hostname", CfwVal(data["kernel"], "hostname"));
        CfwKv(info, "Root device", CfwVal(data["boot"], "root"));
        CfwKv(info, "UBI rootfs", "mtd=" + CfwVal(data["boot"], "ubi_mtd") + " block=" + CfwVal(data["boot"], "ubi_block"));
        CfwKv(info, "Bootstate", CfwVal(data["boot"], "bootstate"));

        var stockUpdate = Card("Stock Update Source Check", "Optional read-only stock LCA UPDATE_ALL check. Sign in through Stock LCA Settings first; no download, upload or installation is performed.");
        stockUpdate.AddView(Label("Reads the stock update status, current/upgrade version and source host only. Requires an active Stock LCA bridge session.", 12, color: Palette.Muted));
        Action(stockUpdate, "Check Stock Update Source (Read-only)", async () =>
        {
            status.Text = "Checking stock update source (read-only).";
            var result = await cfw!.FirmwareCheckAsync(lifetime.Token);
            var output = "Status: " + CfwDisplay(CfwVal(result, "status")) +
                "\nCurrent: " + CfwDisplay(CfwVal(result, "current_version")) +
                "\nAvailable/upgrade: " + CfwDisplay(CfwVal(result, "upgrade_version")) +
                "\nProgress: " + CfwDisplay(CfwVal(result, "percentage")) + "%" +
                "\nSource host: " + CfwDisplay(CfwVal(result, "source_host")) +
                "\n\n" + CfwDisplay(CfwVal(result, "message"));
            CfwShowOutput("Stock update-source check (read-only)", output);
        }, Tone.Primary);

        var arch = Card("CFE Validation Gate", "Signed manifest and duplicate-PEB architecture details.");
        if (data["architecture"] is JsonObject architecture)
            foreach (var kv in architecture) CfwKv(arch, kv.Key, Catalog.Text(kv.Value));
        arch.AddView(Label("Firmware upgrade notice: web firmware upload is disabled in the CFW GUI. The custom rootfs is installed through the offline duplicate-PEB bank workflow and must be bench-recovered before persistent use.", 13, color: Palette.Warning));

        var restore = data["restore"] as JsonObject;
        var restoreCard = Card("Stock-PEB Self-Restore", "Restore status, target and log tail.", chipText: CfwDisplay(CfwVal(restore, "result")), chipColor: CfwVal(restore, "result") is "ok" or "check_ok" ? Palette.Success : Palette.Warning);
        CfwKv(restoreCard, "Message", CfwVal(restore, "message")); CfwKv(restoreCard, "Time", CfwVal(restore, "time"));
        CfwKv(restoreCard, "Enabled in cfw.conf", CfwTrue(restore, "enabled") ? "yes (RESTORE_STOCK_PEBS=1)" : "no (RESTORE_STOCK_PEBS=0)");
        CfwKv(restoreCard, "Restored this boot", CfwTrue(restore, "done_this_boot") ? "yes at " + CfwVal(restore, "done_time") : "not yet / skipped");
        CfwKv(restoreCard, "Target", "PEB " + CfwVal(restore, "target_start_peb") + ".." + (int.TryParse(CfwVal(restore, "target_start_peb"), out var start) && int.TryParse(CfwVal(restore, "target_count"), out var count) ? (start + count - 1).ToString() : "?") + " (" + CfwVal(restore, "target_count") + " stock PEBs)");
        CfwKv(restoreCard, "Source window", "/dev/ubiblock0_0 block " + CfwVal(restore, "source_block"));
        CfwKv(restoreCard, "Source SHA-256", CfwVal(restore, "source_sha256"));
        CfwLine(restoreCard, "Restore log tail:\n" + CfwDisplay(CfwVal(restore, "log_tail")), mono: true, selectable: true);
        Action(restoreCard, "Verify stored stock copy", async () =>
        {
            if (!await Confirm("Verify stored stock copy?", "The restore script reads the stored stock PEBs from /dev/ubiblock0_0 and verifies their SHA-256. It does not erase or write NAND.", "Verify now")) return;
            status.Text = "Verifying the stored stock copy.";
            var result = await cfw!.RestoreCheckAsync(lifetime.Token);
            var output = CfwVal(result, "output") + (result["restore"] is JsonObject rr ? "\n\nStatus: " + CfwVal(rr, "result") + " - " + CfwVal(rr, "message") : "");
            CfwShowOutput("Stored stock copy verification (exit " + CfwVal(result, "rc") + ")", output);
        }, Tone.Primary);

        var mtd = Card("Flash Partitions", "MTD table.");
        foreach (var part in CfwArray(data["mtd"]))
            CfwLine(mtd, CfwDisplay(CfwVal(part, "dev")) + " | " + CfwDisplay(CfwVal(part, "label")) + " | " + CfwVal(part, "size_human") + " (" + CfwVal(part, "size_hex") + ") | erase " + CfwVal(part, "erase_bytes"));
    }

    void RenderCfwFeaturePage(CfwPage page, string feature, JsonObject data)
    {
        var runtime = data["runtime"] as JsonObject;
        var enabled = CfwTrue(data, "enabled");
        var running = CfwTrue(runtime, "running");
        var summary = Card(page.Name, page.Subtitle, chipText: (enabled ? "Enabled" : "Disabled") + " | " + (running ? "Running" : "Stopped"), chipColor: running ? Palette.Success : enabled ? Palette.Warning : Palette.Muted);
        CfwKv(summary, "Feature id", feature);
        CfwKv(summary, "Config file", CfwVal(data, "file"));
        CfwKv(summary, "Runtime", CfwDisplay(CfwVal(runtime, "detail")));

        var form = Card(page.Name + " Settings", "Server-side validated fields. Save writes the config and CFW enable flag; Save & Apply also restarts or stops the service.");
        var enabledToggle = new Switch(this) { Text = "Enable " + page.Name, Checked = enabled, TextSize = 15 };
        enabledToggle.SetTextColor(Palette.Text); enabledToggle.SetPadding(0, Dp(10), 0, Dp(10));
        enabledToggle.CheckedChange += (_, _) => dirty = true;
        form.AddView(enabledToggle);

        var fieldGetters = new Dictionary<string, Func<string>>();
        var fieldsSpec = data["fields"] as JsonObject;
        var config = data["config"] as JsonObject;
        if (fieldsSpec is not null)
        {
            foreach (var kv in fieldsSpec)
            {
                var key = kv.Key;
                var spec = kv.Value as JsonObject;
                var type = CfwVal(spec, "type");
                var label = CfwVal(spec, "label");
                if (label.Length == 0) label = key;
                var value = Catalog.Text(config?[key]);
                if (value.Length == 0) value = CfwVal(spec, "default");
                if (type == "bool")
                {
                    var toggle = new Switch(this) { Text = label + "  [" + key + "]", Checked = value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase), TextSize = 15 };
                    toggle.SetTextColor(Palette.Text); toggle.SetPadding(0, Dp(8), 0, Dp(8));
                    toggle.SetMinHeight(Dp(56)); toggle.CheckedChange += (_, _) => dirty = true;
                    form.AddView(toggle); fieldGetters[key] = () => toggle.Checked ? "1" : "0";
                }
                else
                {
                    var caption = label + "  [" + key + "]" + (type == "int" ? "  (" + CfwVal(spec, "min") + "-" + CfwVal(spec, "max") + ")" : "");
                    var input = Input(form, caption, value);
                    if (type == "int") input.InputType = InputTypes.ClassNumber;
                    if (type is "url" or "path" or "host" or "cidr4" or "ipclients") input.SetTypeface(Android.Graphics.Typeface.Monospace, Android.Graphics.TypefaceStyle.Normal);
                    input.TextChanged += (_, _) => dirty = true;
                    fieldGetters[key] = () => input.Text ?? "";
                }
            }
        }
        var extraGetters = new Dictionary<string, Func<string>>();
        if (data["text_files"] is JsonObject textFiles)
        {
            foreach (var kv in textFiles)
            {
                var meta = kv.Value as JsonObject;
                var key = kv.Key;
                var field = CfwMultiline(form, CfwDisplay(CfwVal(meta, "label")) + " (" + CfwDisplay(CfwVal(meta, "file")) + ")", CfwVal(meta, "content"), () => dirty = true);
                extraGetters[key] = () => field.Text ?? "";
            }
        }
        if (data["wg_conf"] is JsonObject wgConf)
        {
            var field = CfwMultiline(form, CfwDisplay(CfwVal(wgConf, "label")) + " (" + CfwDisplay(CfwVal(wgConf, "file")) + ")", CfwVal(wgConf, "content"), () => dirty = true);
            extraGetters["wg_conf"] = () => field.Text ?? "";
        }
        Action(form, "Save Changes", () => SaveCfwFeatureAsync(feature, enabledToggle, fieldGetters, extraGetters, apply: false), Tone.Primary);
        Action(form, "Save & Apply", () => SaveCfwFeatureAsync(feature, enabledToggle, fieldGetters, extraGetters, apply: true));

        var control = Card("Service Control", "Calls /usr/sbin/cfw-ctl. Actions may take a few seconds (for example dnsmasq and DHCP pool updates).");
        CfwKv(control, "Runtime", (running ? "Running" : "Stopped") + " - " + CfwDisplay(CfwVal(runtime, "detail")));
        Action(control, "Start", () => RunCfwFeatureActionAsync(feature, "start"), Tone.Primary);
        Action(control, "Stop", () => RunCfwFeatureActionAsync(feature, "stop"), Tone.Danger);
        Action(control, "Restart", () => RunCfwFeatureActionAsync(feature, "restart"));
        Action(control, "Run Status", () => RunCfwFeatureActionAsync(feature, "status"));

        if (feature == "notify")
        {
            var notifyCard = Card("Test Notification", "Send a test JSON webhook POST using the saved WEBHOOK_URL. The URL/token is never shown in the output or log.");
            Action(notifyCard, "Send Test Notification", async () =>
            {
                status.Text = "Sending test notification.";
                var result = await cfw!.TestNotifyAsync(lifetime.Token);
                await Message("Test notification", CfwDisplay(CfwVal(result, "output")) + "\n\nWebhook POST completed.");
                status.Text = "Test notification sent.";
            });
        }
        if (feature == "wireguard")
        {
            var keyCard = Card("WireGuard Key Pair Generator", "Generates a key pair on the router for this session only. The private key is shown once and is never stored or logged; copy it into the wg0.conf [Interface] PrivateKey or a peer configuration, then clear it when done.");
            Action(keyCard, "Generate Key Pair", async () =>
            {
                status.Text = "Generating a WireGuard key pair on the router.";
                var result = await cfw!.WgKeypairAsync(lifetime.Token);
                var keys = "PrivateKey = " + CfwVal(result, "private_key") + "\nPublicKey = " + CfwVal(result, "public_key") + "\n\n" + CfwVal(result, "notice");
                await Message("WireGuard key pair", keys);
                status.Text = "WireGuard key pair generated (not stored).";
            });
        }
    }

    async Task SaveCfwFeatureAsync(string feature, Switch enabledToggle, Dictionary<string, Func<string>> fieldGetters, Dictionary<string, Func<string>> extraGetters, bool apply)
    {
        var fields = new JsonObject();
        foreach (var pair in fieldGetters) fields[pair.Key] = pair.Value();
        JsonObject? extras = null;
        if (extraGetters.Count > 0)
        {
            extras = new JsonObject();
            foreach (var pair in extraGetters) extras[pair.Key] = pair.Value();
        }
        status.Text = "Saving " + feature + " settings.";
        await cfw!.SaveFeatureConfigAsync(feature, fields, enabledToggle.Checked, extras, lifetime.Token);
        dirty = false;
        if (!apply)
        {
            status.Text = "CFW settings saved.";
            await Message("CFW settings", feature + " settings saved. Changes are applied when you restart the service or on the next boot.");
            ShowCfwPage(); await ReadCfw(); return;
        }
        var op = enabledToggle.Checked ? "restart" : "stop";
        status.Text = "Applying " + feature + " (" + op + ").";
        var result = await cfw.FeatureActionAsync(feature, op, lifetime.Token);
        var output = CfwVal(result, "output");
        await Message("CFW settings applied", "Saved and " + (op == "stop" ? "stopped" : "restarted") + " " + feature + " (exit code " + CfwVal(result, "rc") + ").\n\n" + output);
        ShowCfwPage(); await ReadCfw();
    }

    async Task RunCfwFeatureActionAsync(string feature, string operation)
    {
        status.Text = "Running " + operation + " for " + feature + ".";
        var result = await cfw!.FeatureActionAsync(feature, operation, lifetime.Token);
        var output = CfwVal(result, "output");
        CfwShowOutput(feature.ToUpperInvariant() + " - " + operation + " (exit " + CfwVal(result, "rc") + ")", output);
    }

    void RenderCfwAdmin(JsonObject data)
    {
        var gui = data["gui"] as JsonObject ?? new JsonObject();
        var user = CfwVal(data, "user");
        if (user.Length == 0) user = cfw?.User ?? "";
        var guiCard = Card("Web GUI Service Settings", "Stored in /data/cfw/etc/gui.conf. Port, bind and enable apply on the next boot or service restart; session timeout applies immediately.");
        var enableToggle = new Switch(this) { Text = "Enable web GUI service", Checked = CfwVal(gui, "GUI_ENABLE") == "1" || CfwTrue(gui, "GUI_ENABLE"), TextSize = 15 };
        enableToggle.SetTextColor(Palette.Text); enableToggle.CheckedChange += (_, _) => dirty = true; guiCard.AddView(enableToggle);
        var portInput = Input(guiCard, "HTTP port (default 8080; stock ARRIS UI uses 50011 / 50022)", CfwVal(gui, "GUI_PORT")); portInput.InputType = InputTypes.ClassNumber; portInput.TextChanged += (_, _) => dirty = true;
        var bindInput = Input(guiCard, "Bind address (0.0.0.0 listens on all interfaces)", CfwVal(gui, "GUI_BIND")); bindInput.TextChanged += (_, _) => dirty = true;
        var timeoutInput = Input(guiCard, "Session timeout in minutes (5-1440)", CfwVal(gui, "GUI_SESSION_MINUTES")); timeoutInput.InputType = InputTypes.ClassNumber; timeoutInput.TextChanged += (_, _) => dirty = true;
        Action(guiCard, "Save GUI Settings", async () =>
        {
            var payload = new JsonObject
            {
                ["GUI_ENABLE"] = enableToggle.Checked ? "1" : "0",
                ["GUI_PORT"] = portInput.Text?.Trim() ?? "",
                ["GUI_BIND"] = bindInput.Text?.Trim() ?? "",
                ["GUI_SESSION_MINUTES"] = timeoutInput.Text?.Trim() ?? "",
            };
            status.Text = "Saving CFW Web GUI settings.";
            var result = await cfw!.SaveGuiConfigAsync(payload, lifetime.Token);
            dirty = false;
            await Message("CFW Web GUI", "GUI settings saved." + (CfwVal(result["gui"], "GUI_PORT") != CfwVal(gui, "GUI_PORT") || CfwVal(result["gui"], "GUI_BIND") != CfwVal(gui, "GUI_BIND") ? "\n\nPort/bind changes apply after /etc/init.d/cfw-gui.sh restart or reboot." : ""));
            ShowCfwPage(); await ReadCfw();
        }, Tone.Primary);

        var passCard = Card("Change Administrator Password", "Signed in as " + CfwDisplay(user) + ". Credentials are stored as a salted, iterated SHA-256 hash in /data/cfw/etc/gui.passwd (mode 600). Use at least 8 characters.");
        var currentPass = Input(passCard, "Current CFW administrator password", secret: true);
        var newPass = Input(passCard, "New CFW administrator password (8-128 characters)", secret: true);
        var confirmPass = Input(passCard, "Confirm new CFW administrator password", secret: true);
        Action(passCard, "Update Password", async () =>
        {
            var cur = currentPass.Text ?? ""; var p1 = newPass.Text ?? ""; var p2 = confirmPass.Text ?? "";
            var problem = CfwProtocol.PasswordProblem(p1, p2);
            if (problem.Length > 0) throw new RouterException(problem);
            status.Text = "Updating the CFW administrator password.";
            var result = await cfw!.ChangePasswordAsync(cur, p1, p2, lifetime.Token);
            if (cfw is not null && cfw.User.Length > 0)
            {
                try { CfwCredentialStore.Save(cfw.Address, cfw.Port, cfw.User, p1); } catch (RouterException) { /* keep old saved record; user can sign in manually */ }
            }
            currentPass.Text = ""; newPass.Text = ""; confirmPass.Text = "";
            dirty = false;
            await Message("CFW administrator password", CfwDisplay(CfwVal(result, "message")));
        }, Tone.Primary);

        var systemCard = Card("System Control", "Reboot restarts the router; the active bank goes through CFE validation and the stock-PEB self-restore cycle. Make sure console/programmer recovery is available before rebooting a modified bank.", chipText: "Caution", chipColor: Palette.Warning);
        CfwKv(systemCard, "Signed-in user", user);
        CfwKv(systemCard, "Service scripts", "/usr/sbin/cfw-ctl, cfw-restore, cfw-gui.sh, cfw-ctl boot");
        CfwKv(systemCard, "Web server", "lighttpd 1.4.50 + php-cgi FastCGI (ARM32 userland)");
        Action(systemCard, "Reboot Router", () => CfwRebootAsync(), Tone.Danger);

        var backupCard = Card("Configuration Backup & Restore", "Share or restore /data/cfw/etc text configuration files. Backups without secrets omit gui.passwd/SSH authorized keys and mask WireGuard keys and the Uptime Kuma push URL. Restore only writes allowlisted configuration paths.", chipText: "JSON bundle", chipColor: Palette.Accent);
        Action(backupCard, "Share non-secret configuration backup", () => CfwShareBackupAsync(false), Tone.Primary);
        Action(backupCard, "Share backup including secrets", () => CfwShareBackupAsync(true), Tone.Danger);
        Action(backupCard, "Restore from clipboard JSON", CfwRestoreFromClipboardAsync);
        backupCard.AddView(Label("For restore, copy a W30-CFW-ConfigBackup JSON bundle to the clipboard first. The administrator password hash is never restored here; change it from the password card.", 12, color: Palette.Muted));
    }

    async Task CfwRebootAsync()
    {
        var form = Column(); form.SetPadding(Dp(20), Dp(8), Dp(20), Dp(4));
        form.AddView(Label("This will reboot the router immediately. Type REBOOT in capitals to enable the action.", 14, color: Color.White));
        var field = CfwDialogInput(form, "Confirmation token", "");
        var done = new TaskCompletionSource<bool>();
        var dialog = new AlertDialog.Builder(this)!.SetTitle("Reboot Router")!.SetView(CfwScrollForm(form))!
            .SetPositiveButton("Reboot", (_, _) => done.TrySetResult(true))!.SetNegativeButton("Cancel", (_, _) => done.TrySetResult(false))!.Create()!;
        dialog.CancelEvent += (_, _) => done.TrySetResult(false); dialog.Show();
        if (!await done.Task) { status.Text = "Reboot cancelled."; return; }
        if ((field.Text ?? "").Trim() != "REBOOT") { status.Text = "Confirmation token did not match; reboot cancelled."; await Message("Reboot cancelled", "The typed token did not match REBOOT. Nothing was sent."); return; }
        status.Text = "Sending the reboot request.";
        var result = await cfw!.RebootAsync("REBOOT", lifetime.Token);
        await Message("Reboot requested", "The router is rebooting. The CFW web interface may disconnect and will be available again after the stock-PEB self-restore cycle and init complete.");
    }

    void RenderCfwLogs(JsonObject data)
    {
        var sources = CfwArray(data["sources"]);
        var card = Card("Log Viewer", "Tails up to 64 KiB per source. Output appears below as selectable text.", chipText: sources.Count + " sources", chipColor: Palette.Accent);
        if (sources.Count == 0) card.AddView(Label("No log sources were returned.", 13, color: Palette.Muted));
        foreach (var source in sources)
        {
            var id = CfwVal(source, "id"); var label = CfwVal(source, "label");
            CfwLine(card, CfwDisplay(label) + " [" + id + "] - " + CfwDisplay(CfwVal(source, "desc")) + " | " + CfwProtocol.HumanBytes((long)(double.TryParse(CfwVal(source, "size"), out var size) ? size : 0)) + " | " + (CfwTrue(source, "exists") ? "Present" : "Missing"));
            Action(card, "View " + (label.Length > 0 ? label : id), async () =>
            {
                status.Text = "Reading log " + label + ".";
                var result = await cfw!.LogReadAsync(id, lifetime.Token);
                var exists = CfwTrue(result, "exists");
                var meta = exists ? (CfwTrue(result, "truncated") ? "Showing last 64 KiB" : CfwProtocol.HumanBytes((long)(double.TryParse(CfwVal(result, "size"), out var logSize) ? logSize : 0))) : "Log file not present yet";
                CfwShowOutput("Log: " + CfwDisplay(CfwVal(result, "label")) + " (" + meta + ")", exists ? CfwVal(result, "content") : "(log file not present yet)");
            });
        }
        var notes = Card("Log Notes", "The restore log records early-init stock-PEB restores. Uptime Kuma tokens are never logged; DNS query logging is disabled unless LOG_QUERIES=1. Access/error logs for this GUI live under /tmp/cfw/.");
    }

    void RenderCfwTools(JsonObject data)
    {
        var tools = CfwArray(data["tools"]);
        var card = Card("Diagnostic Console", "These tools run a small fixed set of read-only commands. No arbitrary shell input is accepted.", chipText: tools.Count + " tools", chipColor: Palette.Accent);
        foreach (var tool in tools)
        {
            var id = CfwVal(tool, "id"); var label = CfwVal(tool, "label");
            Action(card, (label.Length > 0 ? label : id) + "  [" + id + "]", async () =>
            {
                status.Text = "Running diagnostic tool " + id + ".";
                var result = await cfw!.RunToolAsync(id, lifetime.Token);
                var output = "$ " + CfwVal(result, "command") + "\n\n" + CfwVal(result, "output") + "\n\nexit " + CfwVal(result, "rc");
                CfwShowOutput("Tool: " + (label.Length > 0 ? label : id), output);
            });
        }
    }

    void RenderCfwAddons(JsonObject data)
    {
        var summary = Card("Installed CFW Add-ons", "Built-in CFW services and the /data/cfw persistent extension model.", chipText: CfwVal(data["versions"], "cfw_version"), chipColor: Palette.Accent);
        CfwKv(summary, "State directory", CfwVal(data, "state_dir"));
        CfwKv(summary, "Config directory", CfwVal(data["extension_model"], "config_dir"));
        CfwKv(summary, "Log directory", CfwVal(data["extension_model"], "log_dir"));
        CfwKv(summary, "Extension note", CfwVal(data["extension_model"], "note"));
        CfwKv(summary, "Restore", CfwVal(data["restore"], "result") + " - " + CfwVal(data["restore"], "message"));
        foreach (var service in CfwArray(data["services"]))
            CfwLine(summary, CfwDisplay(CfwVal(service, "title")) + " [" + CfwVal(service, "id") + "]: " + (CfwTrue(service, "enabled") ? "Enabled" : "Disabled") + ", " + (CfwTrue(service, "running") ? "Running" : "Stopped") + " - " + CfwVal(service, "detail"));
        var files = Card("Files under " + CfwDisplay(CfwVal(data, "state_dir")), "Persistent configuration and scripts under /data/cfw.");
        var rows = CfwArray(data["files"]);
        if (rows.Count == 0) files.AddView(Label("No extension files found yet.", 13, color: Palette.Muted));
        foreach (var file in rows)
            CfwLine(files, CfwDisplay(CfwVal(file, "path")) + " | " + CfwVal(file, "size") + " bytes | mode " + CfwDisplay(CfwVal(file, "mode")) + " | " + CfwDisplay(CfwVal(file, "mtime")), mono: true);
        var notes = Card("Add-on notes", "Instead of Asus JFFS, W30 CFW keeps persistent configuration and scripts under /data/cfw on the writable UBI data volume. Configs are seeded from /usr/share/cfw/defaults on first use and preserved across boots. Boot hooks are plain rc3.d init scripts: S26cfw-restore and S71cfw (service bring-up through cfw-ctl boot).");
    }

    static long CfwLong(string value) => long.TryParse(value, out var parsed) ? parsed : 0;

    void RenderCfwMonitoring(JsonObject data)
    {
        var cpu = data["cpu"] as JsonObject;
        var memory = data["memory"] as JsonObject;
        var summary = Card("Monitoring Snapshot", "CPU, memory, temperature, interface traffic, conntrack, clients and radios. Tap Refresh for a new snapshot.", chipText: CfwDisplay(CfwVal(data, "uptime_human")), chipColor: Palette.Accent);
        var sample = cpu?["sample"] as JsonObject;
        CfwKv(summary, "CPU model", CfwVal(cpu, "model"));
        CfwKv(summary, "CPU cores / load", CfwVal(cpu, "cpus") + " cores | load " + CfwVal(cpu, "load1") + " / " + CfwVal(cpu, "load5") + " / " + CfwVal(cpu, "load15"));
        CfwKv(summary, "CPU sample", "total " + CfwVal(sample, "total") + " ticks, idle " + CfwVal(sample, "idle"));
        CfwKv(summary, "CPU temperature", CfwVal(cpu, "temp_c").Length > 0 ? CfwVal(cpu, "temp_c") + " C" : "Not reported");
        CfwKv(summary, "Memory", CfwVal(memory, "used_human") + " / " + CfwVal(memory, "total_human") + " (" + CfwVal(memory, "used_percent") + "% used, " + CfwVal(memory, "available_human") + " available)");
        CfwKv(summary, "Memory detail", "free " + CfwVal(memory, "free_kb") + " kB, buffers " + CfwVal(memory, "buffers_kb") + " kB, cached " + CfwVal(memory, "cached_kb") + " kB");
        CfwKv(summary, "Uptime", CfwVal(data, "uptime_human") + " (" + CfwVal(data, "uptime_seconds") + " s)");
        CfwKv(summary, "WAN interface", CfwVal(data, "wan_interface"));
        CfwKv(summary, "Conntrack", CfwDisplay(CfwVal(data["conntrack"], "count")) + (CfwVal(data["conntrack"], "limit").Length > 0 ? " / " + CfwVal(data["conntrack"], "limit") : ""));
        CfwKv(summary, "Clients / generated", CfwArray(data["clients"]).Count + " ARP clients | " + CfwVal(data, "generated_at"));

        var interfaces = Card("Interface Traffic", "Counters from /proc/net/dev.");
        foreach (var iface in CfwArray(data["interfaces"]))
            CfwLine(interfaces, CfwDisplay(CfwVal(iface, "name")) + ": RX " + CfwProtocol.HumanBytes(CfwLong(CfwVal(iface, "rx_bytes"))) + " (" + CfwVal(iface, "rx_packets") + " pkts, " + CfwVal(iface, "rx_errors") + "/" + CfwVal(iface, "rx_dropped") + " err/drop) | TX " + CfwProtocol.HumanBytes(CfwLong(CfwVal(iface, "tx_bytes"))) + " (" + CfwVal(iface, "tx_packets") + " pkts, " + CfwVal(iface, "tx_errors") + "/" + CfwVal(iface, "tx_dropped") + " err/drop)", mono: true, selectable: true);

        var wifi = Card("Wireless Radios", "Live radio and assoclist summary.");
        var radios = CfwArray(data["wifi"]);
        if (radios.Count == 0) wifi.AddView(Label("No wireless radios detected.", 13, color: Palette.Muted));
        foreach (var radio in radios)
            CfwLine(wifi, CfwDisplay(CfwVal(radio, "interface")) + " | " + CfwDisplay(CfwVal(radio, "ssid")) + " | " + CfwDisplay(CfwVal(radio, "band")) + " ch " + CfwDisplay(CfwVal(radio, "channel")) + "/" + CfwDisplay(CfwVal(radio, "width_mhz")) + " MHz | base rate " + CfwDisplay(CfwVal(radio, "rate_text")) + " | stations " + CfwDisplay(CfwVal(radio, "station_count")), mono: true, selectable: true);

        var clients = Card("ARP Clients", "LAN hosts currently visible in the ARP table, joined with DHCP lease hostnames when reported.");
        var rows = CfwArray(data["clients"]);
        if (rows.Count == 0) clients.AddView(Label("No ARP clients discovered.", 13, color: Palette.Muted));
        foreach (var client in rows)
            CfwLine(clients, CfwDisplay(CfwVal(client, "hostname")) + " | " + CfwDisplay(CfwVal(client, "ip")) + " | " + CfwDisplay(CfwVal(client, "mac")) + " | " + CfwDisplay(CfwVal(client, "dev")) + " | " + CfwDisplay(CfwVal(client, "type")), mono: true, selectable: true);

        var history = Card("Persisted History", "Latest 20 rows from /data/cfw/logs/monitor.csv. Enable and configure sampling on the Monitoring History page.", chipText: CfwArray(data["history"]).Count + " samples", chipColor: Palette.Accent);
        var historyRows = CfwArray(data["history"]);
        if (historyRows.Count == 0) history.AddView(Label("No persisted monitoring history yet (enable Monitoring History to collect samples).", 13, color: Palette.Muted));
        foreach (var hist in historyRows.Skip(Math.Max(0, historyRows.Count - 20)).Reverse())
        {
            var total = CfwLong(CfwVal(hist, "mem_total"));
            var avail = CfwLong(CfwVal(hist, "mem_avail"));
            var memPct = total > 0 ? (total - avail) * 100.0 / total : 0;
            var stamp = CfwLong(CfwVal(hist, "t"));
            var timeText = stamp > 0 ? DateTimeOffset.FromUnixTimeSeconds(stamp).UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss") : "-";
            CfwLine(history, timeText + " UTC | mem " + memPct.ToString("0.0") + "% | temp " + CfwDisplay(CfwVal(hist, "temp_c")) + " C | load " + CfwVal(hist, "load1") + " | " + CfwDisplay(CfwVal(hist, "iface")) + " | RX " + CfwVal(hist, "rx_bytes") + " | TX " + CfwVal(hist, "tx_bytes"), mono: true, selectable: true);
        }
    }

    async Task CfwShareBackupAsync(bool includeSecrets)
    {
        if (includeSecrets && !await Confirm("Share CFW backup including secrets?",
            "The backup will include the WireGuard private/preshared keys, SSH authorized public keys and the Uptime Kuma push URL. Only share it with a destination you trust and delete it when no longer needed.", "Include secrets")) return;
        status.Text = "Preparing CFW configuration backup.";
        var backup = await cfw!.BackupConfigAsync(includeSecrets, lifetime.Token);
        var bundle = new JsonObject
        {
            ["format"] = CfwVal(backup, "format"),
            ["version"] = backup["version"]?.DeepClone(),
            ["created_at"] = CfwVal(backup, "created_at"),
            ["include_secrets"] = includeSecrets,
            ["files"] = backup["files"]?.DeepClone(),
        };
        var send = new Intent(Intent.ActionSend);
        send.SetType("text/plain");
        send.PutExtra(Intent.ExtraSubject, "W30 CFW configuration backup" + (includeSecrets ? " (includes secrets)" : " (non-secret)"));
        send.PutExtra(Intent.ExtraText, bundle.ToJsonString());
        StartActivity(Intent.CreateChooser(send, "Share CFW configuration backup"));
        status.Text = "CFW backup ready: " + ((backup["files"] as JsonObject)?.Count ?? 0) + " file(s), secrets " + (includeSecrets ? "included" : "masked/omitted") + ".";
    }

    async Task CfwRestoreFromClipboardAsync()
    {
        var clipboard = (Android.Content.ClipboardManager)GetSystemService(ClipboardService)!;
        var text = clipboard.PrimaryClip?.GetItemAt(0)?.Text ?? "";
        if (string.IsNullOrWhiteSpace(text)) throw new RouterException("Copy a CFW backup JSON text to the clipboard first, then tap Restore from clipboard JSON.");
        JsonObject? backup;
        try { backup = JsonNode.Parse(text) as JsonObject; }
        catch (System.Text.Json.JsonException) { throw new RouterException("Clipboard text is not valid JSON. Copy the CFW backup JSON and try again."); }
        if (backup is null || CfwVal(backup, "format") != "W30-CFW-ConfigBackup" || backup["files"] is not JsonObject files || files.Count == 0)
            throw new RouterException("Clipboard JSON is not a W30-CFW-ConfigBackup bundle with files.");
        var names = string.Join(", ", files.Select(pair => pair.Key));
        if (!await Confirm("Restore CFW configuration?",
            "This overwrites " + files.Count + " configuration file(s):\n" + names + "\n\nOnly allowlisted config paths are accepted. Services are not restarted automatically; restart them or reboot after restoring.", "Restore")) { status.Text = "Cancelled; nothing was restored."; return; }
        status.Text = "Restoring CFW configuration files.";
        var result = await cfw!.RestoreConfigAsync(backup, lifetime.Token);
        dirty = false;
        status.Text = "CFW configuration restored.";
        await Message("CFW configuration restored", CfwVal(result, "message") + "\n\nRestart services or reboot to apply.");
        ShowCfwPage(); await ReadCfw();
    }

    static string CfwStockValue(JsonObject? item, string key)
    {
        if (item is null) return "";
        foreach (var kv in item)
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase)) return Catalog.Text(kv.Value);
        return "";
    }

    static List<JsonArray> CfwPairs(JsonNode? node)
        => node is JsonArray array ? array.OfType<JsonArray>().ToList() : [];

    static List<JsonObject> CfwStockItems(JsonNode? raw) => raw switch
    {
        JsonArray array => array.OfType<JsonObject>().ToList(),
        JsonObject obj => [obj],
        _ => []
    };

    EditText CfwDialogInput(LinearLayout parent, string label, string text, bool secret = false)
    {
        parent.AddView(Label(label, 13, color: Color.LightGray));
        var field = new EditText(this)
        {
            Text = text,
            TextSize = 16,
            InputType = secret ? InputTypes.ClassText | InputTypes.TextVariationPassword : InputTypes.ClassText | InputTypes.TextFlagNoSuggestions,
        };
        field.SetSingleLine(true);
        field.SetTextColor(Color.White);
        field.SetHintTextColor(Color.Gray);
        field.Background = Surface(12, Color.Rgb(0x26, 0x26, 0x26), Color.Rgb(0x55, 0x55, 0x55), 1);
        field.SetPadding(Dp(12), Dp(10), Dp(12), Dp(10));
        field.SetMinHeight(Dp(52));
        field.SaveEnabled = false;
        parent.AddView(field, new LinearLayout.LayoutParams(-1, -2) { BottomMargin = Dp(12) });
        return field;
    }

    Button CfwDialogButton(LinearLayout parent, string text, Func<Task> action, bool danger = false, int weight = 0)
    {
        var button = new Button(this) { Text = text, TextSize = 14, Gravity = GravityFlags.Center };
        button.SetAllCaps(false);
        button.StateListAnimator = null;
        button.SetTextColor(danger ? Color.Rgb(0xF8, 0x51, 0x49) : Color.White);
        button.Background = Surface(10, Color.Rgb(0x24, 0x24, 0x24), Color.Rgb(0x50, 0x50, 0x50), 1);
        button.SetPadding(Dp(10), Dp(6), Dp(10), Dp(6));
        button.SetMinHeight(Dp(50));
        button.SetMinWidth(0); button.SetMinimumWidth(0);
        button.Click += async (_, _) => { if (!busy) await Run(action); };
        var lp = new LinearLayout.LayoutParams(weight > 0 ? 0 : -2, -2) { LeftMargin = Dp(4), RightMargin = Dp(4) };
        if (weight > 0) lp.Weight = weight;
        parent.AddView(button, lp);
        return button;
    }

    void RenderCfwStockBridgePage(JsonObject data)
    {
        var bridgeStatus = data["status"] as JsonObject;
        var schema = data["schema"] as JsonObject;
        var authenticated = bridgeStatus is not null && CfwTrue(bridgeStatus, "authenticated");
        var categories = CfwArray(schema?["categories"]);
        var sessionCard = Card("Stock ARRIS LCA Bridge", "The optional CFW bridge to the stock LCA service on HTTPS port 50011. The stock password is used once and not stored; only a temporary stock session cookie stays on the router. Stock options that duplicate an enabled CFW feature are blocked here so the same effect is not configured twice.", chipText: authenticated ? "Stock LCA authenticated" : "Not signed in", chipColor: authenticated ? Palette.Success : Palette.Muted);
        if (!authenticated)
        {
            var stockUser = Input(sessionCard, "Stock local admin username", "admin");
            var stockPass = Input(sessionCard, "Stock local admin password (not the CFW password)", secret: true);
            Action(sessionCard, "Sign in to Stock LCA", async () =>
            {
                var user = stockUser.Text?.Trim() ?? "";
                var pass = stockPass.Text ?? "";
                if (user.Length == 0 || pass.Length == 0) throw new RouterException("Enter the stock ARRIS local admin username and password.");
                status.Text = "Signing in to the stock LCA bridge.";
                try { await cfw!.StockLoginAsync(user, pass, lifetime.Token); }
                catch { stockPass.Text = ""; throw; }
                stockPass.Text = "";
                dirty = false;
                ShowCfwPage(); await ReadCfw();
            }, Tone.Primary);
            sessionCard.AddView(Label("Signing in here unlocks the allowlisted stock settings below, the Firmware & CFE stock update-source check, and stock EasyMesh/HNC data on the Mesh page. It does not change the CFW Web GUI login.", 12, color: Palette.Muted));
        }
        else
        {
            sessionCard.AddView(Label("Stock session active on the router until timeout, sign-out, reboot or CFW GUI restart.", 12, color: Palette.Muted));
            Action(sessionCard, "Sign out of Stock LCA bridge", async () =>
            {
                await cfw!.StockLogoutAsync(lifetime.Token);
                dirty = false;
                ShowCfwPage(); await ReadCfw();
            }, Tone.Danger);
        }

        var categoriesCard = Card("Stock Setting Categories", "Allowlisted stock containers only. A write fetches the current full container, merges the validated edits and posts the full object to stock LCA; reopen the category to read the applied values back. Locally active CFW DNS, firewall and QoS services own their conflicting stock settings.", chipText: categories.Count + " categories", chipColor: Palette.Accent);
        if (!authenticated)
        {
            categoriesCard.AddView(Label("Sign in to Stock LCA above to list the stock categories and manage them without leaving CFW mode.", 13, color: Palette.Muted));
        }
        else if (categories.Count == 0)
        {
            categoriesCard.AddView(Label("The bridge returned no stock categories for this firmware.", 13, color: Palette.Muted));
        }
        else
        {
            foreach (var category in categories)
            {
                var label = CfwDisplay(CfwVal(category, "label"));
                if (CfwTrue(category, "blocked"))
                {
                    categoriesCard.AddView(Label(label + " - Managed by CFW: " + CfwDisplay(CfwVal(category, "blocked_message")), 13, color: Palette.Warning));
                    continue;
                }
                var cat = category;
                Action(categoriesCard, (CfwTrue(cat, "collection") ? "Manage " : "Open ") + label, () => CfwStockOpenCategoryAsync(cat));
            }
        }

        var stockModeCard = Card("Native stock connection mode", "The app's stock connection mode offers the full stock ARRIS local API editor, including Wi-Fi, LAN/DHCP, firewall/ports, parental controls, device priority, LED/time, firmware status and diagnostics. It verifies and pins the stock login separately from CFW.", chipText: "Stock LCA HTTPS", chipColor: Palette.Accent);
        Action(stockModeCard, "Open stock ARRIS settings now", () => CfwOpenStockModeAsync(""), Tone.Primary);
        stockModeCard.AddView(Label("Switching signs out the CFW Web GUI session. If a CFW DNS, firewall or QoS service is enabled, its conflicting stock editors stay hidden in stock mode so the same effect is not configured twice.", 12, color: Palette.Muted));
    }

    async Task CfwStockOpenCategoryAsync(JsonObject category)
    {
        var label = CfwDisplay(CfwVal(category, "label"));
        status.Text = "Loading stock " + label + ".";
        var result = await cfw!.StockGetAsync(CfwVal(category, "key"), lifetime.Token);
        if (CfwTrue(category, "collection"))
        {
            await CfwStockCollectionDialogAsync(category, CfwStockItems(result["value"]));
            return;
        }
        var item = result["value"] as JsonObject;
        if (item is null && result["value"] is JsonArray array && array.Count > 0) item = array[0] as JsonObject;
        if (item is null) throw new RouterException("Stock LCA did not return current values for " + label + ".");
        await CfwStockEditItemAsync(category, item, adding: false, identity: CfwStockValue(item, "IDX"));
    }

    async Task CfwStockEditItemAsync(JsonObject category, JsonObject item, bool adding, string identity)
    {
        var container = CfwVal(category, "container");
        var label = CfwDisplay(CfwVal(category, "label"));
        var form = Column();
        form.SetPadding(Dp(20), Dp(8), Dp(20), Dp(4));
        var getters = new Dictionary<string, Func<string?>>(StringComparer.Ordinal);
        foreach (var field in CfwArray(category["fields"]))
        {
            var key = CfwVal(field, "key");
            var fieldLabel = CfwVal(field, "label");
            if (fieldLabel.Length == 0) fieldLabel = key;
            var type = CfwVal(field, "type");
            var raw = CfwStockValue(item, key);
            if (type == "toggle")
            {
                var toggle = new Switch(this)
                {
                    Text = fieldLabel + "  [" + key + "]",
                    Checked = raw == "1" || raw.Equals("true", StringComparison.OrdinalIgnoreCase),
                    TextSize = 15,
                };
                toggle.SetTextColor(Color.White);
                toggle.SetPadding(0, Dp(8), 0, Dp(8));
                toggle.SetMinHeight(Dp(52));
                form.AddView(toggle);
                getters[key] = () => toggle.Checked ? "1" : "0";
            }
            else if (type == "choice")
            {
                var pairs = CfwPairs(field["choices"]);
                var labels = pairs.Select(p => p.Count > 1 ? Catalog.Text(p[1]) : Catalog.Text(p[0])).ToList();
                var values = pairs.Select(p => p.Count > 0 ? Catalog.Text(p[0]) : "").ToList();
                form.AddView(Label(fieldLabel + "  [" + key + "]", 13, color: Color.LightGray));
                var spinner = new Spinner(this);
                var adapter = new ArrayAdapter<string>(this, Android.Resource.Layout.SimpleSpinnerItem, labels);
                adapter.SetDropDownViewResource(Android.Resource.Layout.SimpleSpinnerDropDownItem);
                spinner.Adapter = adapter;
                var selected = values.FindIndex(v => v == raw);
                if (selected >= 0) spinner.SetSelection(selected);
                form.AddView(spinner, new LinearLayout.LayoutParams(-1, -2) { BottomMargin = Dp(14) });
                getters[key] = () => values.Count == 0 ? "" : values[Math.Clamp(spinner.SelectedItemPosition, 0, values.Count - 1)];
            }
            else
            {
                var secret = type == "password";
                var caption = fieldLabel + "  [" + key + "]" + (secret && !adding ? " (leave blank to keep current)" : "");
                var input = CfwDialogInput(form, caption, secret ? "" : raw, secret);
                getters[key] = () => secret && string.IsNullOrEmpty(input.Text) ? null : (input.Text ?? "");
            }
        }
        var done = new TaskCompletionSource<bool>();
        var dialog = new AlertDialog.Builder(this)!.SetTitle(adding ? "Add " + label : "Edit " + label)!
            .SetView(CfwScrollForm(form))!.SetPositiveButton(adding ? "Add" : "Save", (_, _) => done.TrySetResult(true))!
            .SetNegativeButton("Cancel", (_, _) => done.TrySetResult(false))!.Create()!;
        dialog.CancelEvent += (_, _) => done.TrySetResult(false);
        dialog.Show();
        if (!await done.Task)
        {
            status.Text = "Stock setting edit cancelled.";
            if (CfwTrue(category, "collection"))
            {
                var current = await cfw!.StockGetAsync(CfwVal(category, "key"), lifetime.Token);
                await CfwStockCollectionDialogAsync(category, CfwStockItems(current["value"]));
            }
            return;
        }
        var fields = new JsonObject();
        foreach (var pair in getters)
        {
            var value = pair.Value();
            if (value is not null) fields[pair.Key] = value;
        }
        if (fields.Count == 0) { status.Text = "No stock fields to save."; return; }
        status.Text = "Saving stock " + label + ".";
        var result = await cfw!.StockSetAsync(container, adding ? "ADD" : "MODIFY", fields, identity, lifetime.Token);
        dirty = false;
        if (CfwTrue(category, "collection"))
        {
            var fresh = await cfw.StockGetAsync(CfwVal(category, "key"), lifetime.Token);
            await CfwStockCollectionDialogAsync(category, CfwStockItems(fresh["value"]), CfwVal(result, "message"));
            return;
        }
        await Message("Stock LCA setting saved", (CfwVal(result, "message") + "\n\nReopen the category or refresh to read the applied values back.").Trim());
        ShowCfwPage();
        await ReadCfw();
    }

    async Task CfwStockCollectionDialogAsync(JsonObject category, List<JsonObject> items, string message = "")
    {
        var label = CfwDisplay(CfwVal(category, "label"));
        var form = Column();
        form.SetPadding(Dp(20), Dp(8), Dp(20), Dp(4));
        if (message.Length > 0) form.AddView(Label(message, 13, color: Color.LightGray));
        form.AddView(Label(items.Count + " existing item(s). Values are read from stock LCA; edits are merged with the full current item on the router.", 13, color: Color.LightGray));
        AlertDialog? dialog = null;
        if (items.Count == 0) form.AddView(Label("No items returned by stock LCA for this category.", 14, color: Color.White));
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var identity = CfwStockValue(item, "IDX");
            var name = CfwStockValue(item, "ALIAS");
            if (name.Length == 0) name = CfwStockValue(item, "DESCRIPTION");
            if (name.Length == 0) name = CfwStockValue(item, "URL");
            if (name.Length == 0) name = label + " " + (i + 1);
            var summaryParts = new List<string>();
            foreach (var field in CfwArray(category["fields"]))
            {
                var key = CfwVal(field, "key");
                var value = CfwStockValue(item, key);
                if (value.Length > 0 && CfwVal(field, "type") != "password") summaryParts.Add(key + "=" + value);
            }
            var row = Column();
            row.SetPadding(0, Dp(6), 0, Dp(6));
            row.AddView(Label(name, 15, true, Color.White));
            row.AddView(Label(summaryParts.Count > 0 ? string.Join(" | ", summaryParts) : "(no mapped fields)", 12, color: Color.LightGray));
            var buttons = new LinearLayout(this) { Orientation = Orientation.Horizontal };
            CfwDialogButton(buttons, "Edit", async () =>
            {
                dialog?.Dismiss();
                await CfwStockEditItemAsync(category, item, adding: false, identity: identity);
            }, weight: 1);
            CfwDialogButton(buttons, "Delete", async () =>
            {
                dialog?.Dismiss();
                await CfwStockDeleteItemAsync(category, name, identity);
            }, danger: true, weight: 1);
            row.AddView(buttons);
            form.AddView(row);
        }
        var footer = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        CfwDialogButton(footer, "Add New", async () =>
        {
            dialog?.Dismiss();
            await CfwStockEditItemAsync(category, new JsonObject(), adding: true, identity: "");
        }, weight: 1);
        CfwDialogButton(footer, "Close", () => { dialog?.Dismiss(); return Task.CompletedTask; }, weight: 1);
        form.AddView(footer);
        dialog = new AlertDialog.Builder(this)!.SetTitle(label)!.SetView(CfwScrollForm(form))!.Create()!;
        dialog.Show();
        await Task.CompletedTask;
    }

    async Task CfwStockDeleteItemAsync(JsonObject category, string name, string identity)
    {
        if (identity.Length == 0) throw new RouterException("This stock item has no IDX identifier; delete it in the stock UI.");
        if (!await Confirm("Delete stock item?", "Delete " + name + " from " + CfwDisplay(CfwVal(category, "label")) + "? This writes directly to stock LCA.", "Delete"))
        { status.Text = "Cancelled; nothing deleted."; return; }
        status.Text = "Deleting stock item.";
        var result = await cfw!.StockSetAsync(CfwVal(category, "container"), "DELETE", new JsonObject(), identity, lifetime.Token);
        var fresh = await cfw.StockGetAsync(CfwVal(category, "key"), lifetime.Token);
        await CfwStockCollectionDialogAsync(category, CfwStockItems(fresh["value"]), CfwVal(result, "message"));
    }

    void RenderCfwMesh(JsonObject data)
    {
        var summary = data["summary"] as JsonObject;
        var nodes = CfwArray(data["nodes"]);
        var links = CfwArray(data["links"]);
        var radios = CfwArray(data["radios"]);
        var stations = CfwArray(data["stations"]);
        var clients = CfwArray(data["clients"]);
        var bands = CfwJoin(summary?["bands_used"]);
        var top = Card("Mesh Overview", "Detailed topology, radio bands, backhaul PHY speeds, associated stations and clients. Link rates are PHY rates, not measured throughput.", chipText: nodes.Count + (nodes.Count == 1 ? " node" : " nodes"), chipColor: nodes.Count > 1 ? Palette.Success : Palette.Accent);
        CfwKv(top, "Nodes", CfwDisplay(CfwVal(summary, "node_count")));
        CfwKv(top, "Clients", CfwDisplay(CfwVal(summary, "client_count")));
        CfwKv(top, "Backhaul mode", CfwDisplay(CfwVal(summary, "backhaul_mode")));
        CfwKv(top, "Bands used", CfwDisplay(bands));
        CfwKv(top, "Topology source", CfwDisplay(CfwVal(data, "source")) + (CfwTrue(data, "stock_topology_available") ? " (stock HNC topology available)" : " (derived from local radios/ARP)"));
        CfwKv(top, "Generated", CfwDisplay(CfwVal(data, "generated_at")));
        if (summary?["notes"] is JsonArray notes)
            foreach (var note in notes) CfwLine(top, "- " + Catalog.Text(note), mono: false);

        var stockMesh = data["stock_mesh"] as JsonObject;
        var stockAvailable = CfwTrue(stockMesh, "available");
        var stockCard = Card("Stock EasyMesh / HNC Controller Data", "Stock LCA topology, backhaul rates, AutoOnboarding satellites and client steering. Requires a Stock LCA bridge session.", chipText: stockAvailable ? "stock LCA" : "not loaded", chipColor: stockAvailable ? Palette.Success : Palette.Muted);
        if (stockAvailable)
        {
            var auto = stockMesh?["auto_onboarding"] as JsonObject;
            CfwKv(stockCard, "Stock HNC network map", stockMesh?["networkmap"] is JsonObject ? "returned" : "not returned");
            CfwKv(stockCard, "Auto-onboarding", "enable " + CfwDisplay(CfwVal(auto, "enable")) + " | agent timeout " + CfwDisplay(CfwVal(auto, "agent_timeout")) + "s");
            CfwKv(stockCard, "Hidden backhaul SSID", CfwVal(stockMesh, "backhaul_ssid").Length > 0 ? CfwVal(stockMesh, "backhaul_ssid") : "Not reported");
            CfwKv(stockCard, "Backhaul speedtest rows", stockMesh?["speedtestbh"] is not null ? "returned" : "not present");
            var stockLinks = CfwArray(stockMesh?["linkspeed"]);
            if (stockLinks.Count == 0) stockCard.AddView(Label("No LINKSPEEDBH rows returned by stock LCA.", 13, color: Palette.Muted));
            foreach (var link in stockLinks)
            {
                var active = CfwVal(link, "active").ToLowerInvariant() is "true" or "1" ? "active" : "idle";
                CfwLine(stockCard, "Backhaul " + active + ": " + CfwDisplay(CfwVal(link, "sta")) + " | MAC " + CfwDisplay(CfwVal(link, "mac")) +
                    " | down " + CfwDisplay(CfwVal(link, "down_kbps")) + " kbps | up " + CfwDisplay(CfwVal(link, "up_kbps")) +
                    " kbps | signal " + CfwDisplay(CfwVal(link, "signal")) + " | " + CfwDisplay(CfwVal(link, "opstandard")) +
                    " | TX/RX rate " + CfwDisplay(CfwVal(link, "txrate")) + " / " + CfwDisplay(CfwVal(link, "rxrate")), mono: true, selectable: true);
            }
            var satellites = CfwArray(auto?["satellites"]);
            if (satellites.Count == 0) stockCard.AddView(Label("No AutoOnboarding satellite entries returned.", 13, color: Palette.Muted));
            foreach (var sat in satellites)
                CfwLine(stockCard, "Satellite: " + CfwDisplay(CfwVal(sat, "serial")) + " | model " + CfwDisplay(CfwVal(sat, "model")) +
                    " | WAN MAC " + CfwDisplay(CfwVal(sat, "wan_mac")) + " | BH MAC " + CfwDisplay(CfwVal(sat, "bh_mac")) +
                    " | state " + CfwDisplay(CfwVal(sat, "state")), mono: true, selectable: true);
            if (stockMesh?["client_steering"] is JsonObject steering)
            {
                if (steering.Count == 0) stockCard.AddView(Label("HNC client-steering fields not returned.", 13, color: Palette.Muted));
                foreach (var kv in steering.Take(30))
                    CfwLine(stockCard, "Client steering " + kv.Key + ": " + CfwDisplay(Catalog.Text(kv.Value)), mono: true, selectable: true);
            }
        }
        else
        {
            var reason = CfwVal(stockMesh, "reason");
            stockCard.AddView(Label((reason.Length > 0 ? reason : "Stock LCA bridge session not established.") +
                " Sign in on Stock LCA Settings to load stock EasyMesh/HNC topology, backhaul rates, satellite inventory and client steering. The driver-derived view below remains available without it.", 13, color: Palette.Muted));
        }

        var topology = Card("Topology", "Main controller and daughter nodes with parent links and backhaul details.");
        if (nodes.Count == 0) topology.AddView(Label("No mesh nodes were reported. The controller itself should still be listed; check lan/radios or use the stock LCA mesh view.", 13, color: Palette.Muted));
        foreach (var node in nodes)
        {
            var role = CfwVal(node, "role");
            var title = CfwDisplay(CfwVal(node, "name")) + (role.Length > 0 ? "  [" + role + "]" : "");
            CfwLine(topology, title, mono: false);
            CfwLine(topology, "  model: " + CfwDisplay(CfwVal(node, "model")) + " | serial: " + CfwDisplay(CfwVal(node, "serial")) +
                " | IP: " + CfwDisplay(CfwVal(node, "ip")) + " | MAC: " + CfwDisplay(CfwVal(node, "mac")), mono: true, selectable: true);
            CfwLine(topology, "  parent: " + CfwDisplay(CfwVal(node, "parent")) + " | depth: " + CfwDisplay(CfwVal(node, "depth")) +
                " | online: " + (CfwTrue(node, "online") ? "yes" : "no") + " | clients: " + CfwDisplay(CfwVal(node, "client_count")) +
                " | SoC temp: " + (CfwVal(node, "temperature_c").Length > 0 ? CfwVal(node, "temperature_c") + " C" : "Not reported"), mono: true, selectable: true);
            if (node["backhaul"] is JsonObject backhaul && backhaul.Count > 0)
                CfwLine(topology, "  backhaul: " + CfwDisplay(CfwVal(backhaul, "medium")) + " | band " + CfwDisplay(CfwVal(backhaul, "band")) +
                    " | channel/width " + CfwDisplay(CfwVal(backhaul, "channel")) + "/" + CfwDisplay(CfwVal(backhaul, "width_mhz")) + " MHz" +
                    " | PHY down " + CfwDisplay(CfwVal(backhaul, "down_text")) + " | up " + CfwDisplay(CfwVal(backhaul, "up_text")) +
                    " | signal " + CfwDisplay(CfwVal(backhaul, "signal_text")) + " | " + CfwDisplay(CfwVal(backhaul, "source")), mono: true, selectable: true);
        }
        foreach (var link in links)
        {
            CfwLine(topology, "Link: " + CfwDisplay(CfwVal(link, "parent")) + " -> " + CfwDisplay(CfwVal(link, "child")) +
                " | medium " + CfwDisplay(CfwVal(link, "kind")) + " | band " + CfwDisplay(CfwVal(link, "band")) +
                " | channel/width " + CfwDisplay(CfwVal(link, "channel")) + "/" + CfwDisplay(CfwVal(link, "width_mhz")) + " MHz" +
                " | down " + CfwDisplay(CfwVal(link, "down_text")) + " | up " + CfwDisplay(CfwVal(link, "up_text")) +
                " | signal " + CfwDisplay(CfwVal(link, "signal_text")) + " | " + CfwDisplay(CfwVal(link, "source")), mono: true, selectable: true);
        }
        if (nodes.Count > 0)
            topology.AddView(Label("Daughter CPU temperatures are only available when a node exposes thermal data to the controller (for example through the diagnostic root shell/SSH). Unknown values are shown as Not reported rather than guessed.", 12, color: Palette.Muted));

        var radioCard = Card("Radios and Bands", "Per-interface SSID, band, channel/width, PHY type, chain/rate and associated station count.", chipText: radios.Count + " radios", chipColor: Palette.Accent);
        foreach (var radio in radios)
            CfwLine(radioCard, CfwDisplay(CfwVal(radio, "interface")) + " [" + CfwDisplay(CfwVal(radio, "role")) + "]: " +
                CfwDisplay(CfwVal(radio, "band")) + " | ch " + CfwDisplay(CfwVal(radio, "channel")) + " / " + CfwDisplay(CfwVal(radio, "width_mhz")) + " MHz (" + CfwDisplay(CfwVal(radio, "chanspec")) + ")" +
                " | SSID " + CfwDisplay(CfwVal(radio, "ssid")) + " | BSSID " + CfwDisplay(CfwVal(radio, "bssid")) +
                " | " + CfwDisplay(CfwVal(radio, "mode")) + (CfwTrue(radio, "hidden") ? " hidden" : "") +
                " | PHY " + CfwDisplay(CfwVal(radio, "phytype")) + " | base rate " + CfwDisplay(CfwVal(radio, "rate_text")) +
                " | chains " + CfwDisplay(CfwVal(radio, "txchain")) + " | stations " + CfwDisplay(CfwVal(radio, "station_count")), mono: true, selectable: true);

        var stationCard = Card("Backhaul Peers and Associated Stations", "Driver station info: band, width, signal, RX/TX bitrates and negotiated nrate.", chipText: stations.Count + " stations", chipColor: Palette.Accent);
        if (stations.Count == 0) stationCard.AddView(Label("No associated stations were reported by the radios.", 13, color: Palette.Muted));
        foreach (var station in stations)
            CfwLine(stationCard, (CfwTrue(station, "is_backhaul") ? "BACKHAUL " : "CLIENT ") + CfwDisplay(CfwVal(station, "hostname")) + " | IP " + CfwDisplay(CfwVal(station, "ip")) + " | MAC " + CfwDisplay(CfwVal(station, "mac")) +
                " | radio " + CfwDisplay(CfwVal(station, "radio")) + " | SSID " + CfwDisplay(CfwVal(station, "ssid")) +
                " | " + CfwDisplay(CfwVal(station, "band")) + " ch " + CfwDisplay(CfwVal(station, "channel")) + "/" + CfwDisplay(CfwVal(station, "width_mhz")) + " MHz" +
                " | signal " + CfwDisplay(CfwVal(station, "signal_text")) + " | RX " + CfwDisplay(CfwVal(station, "rx_bitrate_text")) + " | TX " + CfwDisplay(CfwVal(station, "tx_bitrate_text")) +
                " | nrate RX " + CfwDisplay(CfwVal(station, "rx_nrate")) + " / TX " + CfwDisplay(CfwVal(station, "tx_nrate")), mono: true, selectable: true);

        var clientCard = Card("Mesh Clients", "ARP/LAN clients correlated with associated wireless stations.", chipText: clients.Count + " clients", chipColor: Palette.Accent);
        if (clients.Count == 0 && stations.Count == 0)
            clientCard.AddView(Label("No mesh clients discovered. LAN hosts appear after they exchange traffic with the router.", 13, color: Palette.Muted));
        foreach (var client in clients)
            CfwLine(clientCard, CfwDisplay(CfwVal(client, "hostname")) + " | IP " + CfwDisplay(CfwVal(client, "ip")) + " | MAC " + CfwDisplay(CfwVal(client, "mac")) +
                " | interface " + CfwDisplay(CfwVal(client, "interface")) + " | radio " + CfwDisplay(CfwVal(client, "radio")) +
                " | band " + CfwDisplay(CfwVal(client, "band")) + " | signal " + CfwDisplay(CfwVal(client, "signal_text")), mono: true, selectable: true);

        var add = Card("Add a daughter mesh node", "Daughter node provisioning uses the controller's stock local LCA APIs, WOBA and Bluetooth. Sign in with the controller's stock ARRIS local admin login to open the existing Mesh and pairing tools; the CFW administrator login is separate.");
        Action(add, "Open stock mesh and daughter-node pairing tools", CfwStockMeshPairingAsync, Tone.Primary);
        add.AddView(Label("No physical daughter node has been paired in this build's tests. The stock mesh view refreshes from the controller and shows the new node only after its backhaul association is reported.", 12, color: Palette.Muted));
    }

    Task CfwStockMeshPairingAsync() => CfwOpenStockModeAsync("mesh");

    async Task CfwOpenStockModeAsync(string targetPageId)
    {
        var target = cfw?.Address ?? throw new RouterException("Connect to the CFW Web GUI first.");
        var form = Column(); form.SetPadding(Dp(20), Dp(8), Dp(20), Dp(4));
        form.AddView(Label("Router: " + target + " (stock ARRIS LCA API on port 50011)\nEnter the stock ARRIS local administrator login. It is used once to pin the router certificate and save an encrypted credential for the Mesh and WOBA tools; it is not the CFW Web GUI password.", 13, color: Color.White));
        var user = CfwDialogInput(form, "Stock local admin username", "admin");
        var pass = CfwDialogInput(form, "Stock local admin password (not Wi-Fi password)", "", secret: true);
        var done = new TaskCompletionSource<bool>();
        var dialog = new AlertDialog.Builder(this)!.SetTitle("Stock LCA sign-in")!.SetView(CfwScrollForm(form))!
            .SetPositiveButton("Verify and continue", (_, _) => done.TrySetResult(true))!.SetNegativeButton("Cancel", (_, _) => done.TrySetResult(false))!.Create()!;
        dialog.CancelEvent += (_, _) => done.TrySetResult(false); dialog.Show();
        if (!await done.Task) { status.Text = "Cancelled; nothing was sent."; return; }
        if (string.IsNullOrWhiteSpace(user.Text) || string.IsNullOrEmpty(pass.Text)) throw new RouterException("Enter the stock ARRIS local admin username and password.");
        status.Text = "Verifying the stock ARRIS local login and pinning its certificate.";
        var credential = new RouterCredential(user.Text.Trim(), pass.Text); pass.Text = "";
        var record = await LocalAdminAccess.LoginAndSaveAsync(target, credential, lifetime.Token);
        var overview = await cfw!.OverviewAsync(lifetime.Token);
        cfwManagedStock.Clear();
        foreach (var service in CfwArray(overview["services"]))
        {
            if (!CfwTrue(service, "enabled")) continue;
            switch (CfwVal(service, "id"))
            {
                case "dns": cfwManagedStock.Add("NETWORKDNS"); break;
                case "firewall": cfwManagedStock.Add("PORTFORWARDING"); break;
                case "qos": cfwManagedStock.Add("DEVICEIPRIORITY"); cfwManagedStock.Add("QoS"); break;
            }
        }
        try { if (cfw is not null) await cfw.LogoutAsync(lifetime.Token); } catch (Exception) { }
        cfw?.Dispose(); cfw = null; currentCfwPage = null;
        await Connect(record);
        if (targetPageId.Length > 0)
        {
            currentPage = Catalog.Pages.First(p => p.Id == targetPageId);
            ShowRouter(); await Read();
        }
    }
}
