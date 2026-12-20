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
    sealed record CfwPage(string Id, string Name, string Subtitle);
    static readonly CfwPage[] CfwPages =
    [
        new("dashboard", "Network Map", "System status, memory, CPU, CFE rootfs gate, services and network overview."),
        new("mesh", "Mesh", "Detailed topology, radio bands, backhaul PHY speeds, associated stations and clients."),
        new("monitoring", "Monitoring", "Live CPU, memory, temperature, interface traffic, conntrack, clients and radios."),
        new("monitor", "Monitoring History", "Bounded persistent monitoring samples in /data/cfw/logs/monitor.csv."),
        new("qos", "Adaptive QoS / SQM", "Shape WAN upload and download with HTB + SFQ, per-client limits and an IFB ingress redirect."),
        new("firewall", "Firewall & Port Forwarding", "WAN port forwards, DMZ host and WAN ping policy applied as iptables rules."),
        new("dns", "DNS Director", "Local dnsmasq interception, DHCP DNS steering, extra directives and static hosts."),
        new("vpn", "WireGuard VPN", "Manage wireguard.ko, wg0.conf peers, NAT and kill switch."),
        new("uptime", "Uptime Kuma", "Periodic heartbeat push without cron; the push token is stored only in uptime.conf."),
        new("network", "LAN & WAN", "Interfaces, routing table, ARP clients, DNS resolvers and MTD flash partitions."),
        new("firmware", "Firmware & CFE", "Read-only CFW/stock versions, architecture details and stock-PEB self-restore status."),
        new("ssh", "SSH Access", "Dropbear key-only SSH, port/bind settings and explicit WAN access controls."),
        new("sched", "Scheduled Reboot", "Weekday/time router reboot schedule using the no-cron CFW loop service."),
        new("notify", "Notifications", "Outbound JSON webhook notifications for service failures and scheduled reboot."),
        new("stock", "Stock LCA Settings", "Use the full stock ARRIS settings editors (Wi-Fi, LAN/DHCP, firewall, parental, QoS, LED/time and more)."),
        new("admin", "Administration", "CFW Web GUI settings, administrator password, two-factor, backup/restore and typed-confirmation reboot."),
        new("logs", "System Log", "Tail viewer for CFW, restore, dnsmasq, GUI and system logs."),
        new("addons", "Addons", "Built-in CFW service inventory and the /data/cfw persistent extension model."),
        new("tools", "Tools", "Fixed whitelist of read-only diagnostic commands; no arbitrary shell input."),
    ];

    const string CfwBrand = "SURFBOARD mAX W31 | CFW WEB GUI";
    const int CfwDefaultPort = 8080;
    CfwClient? cfw;
    CfwPage? currentCfwPage;

    void PrepareStockShell()
    {
        Palette.UseStock();
        brandTitle = "ARRIS CONTROL";
    }

    async Task LeaveCfwAsync(bool logout)
    {
        if (logout && cfw is not null)
        {
            try { await cfw.LogoutAsync(lifetime.Token); } catch (Exception) { /* leaving is still allowed if the session already expired */ }
        }
        cfw?.Dispose(); cfw = null; currentCfwPage = null;
        AndroidNetwork.UseInternet();
        ShowConnect();
    }

    async Task EnterCfwLogin()
    {
        var target = address?.Text?.Trim() ?? "";
        if (!CfwProtocol.ValidAddress(target))
            throw new RouterException("Enter the router's private IPv4 address (for example 192.168.7.1) to use the CFW Web GUI.");
        cfw?.Dispose(); cfw = null;
        status.Text = $"Checking the CFW Web GUI at {target}:{CfwDefaultPort}.";
        var candidate = new CfwClient(target, CfwDefaultPort);
        try
        {
            var session = await candidate.SessionAsync(lifetime.Token);
            if (session["setup_required"]?.GetValue<bool>() == true)
            {
                if (!await CfwSetupDialogAsync(target, candidate)) { candidate.Dispose(); status.Text = "CFW first-time setup cancelled."; return; }
            }
            else
            {
                var saved = TryLoadCfwCredential(target);
                var signedIn = false;
                if (saved is not null)
                {
                    status.Text = "Signing in to the CFW Web GUI with the saved encrypted login.";
                    try
                    {
                        await candidate.LoginAsync(saved.UserName, saved.Password, lifetime.Token);
                        signedIn = true;
                    }
                    catch (RouterException ex) when (ex.Code == "CFW_SETUP")
                    {
                        if (!await CfwSetupDialogAsync(target, candidate)) { candidate.Dispose(); return; }
                        signedIn = true;
                    }
                    catch (RouterException ex) when (ex.Code == "CFW_TOTP")
                    {
                        candidate.ClearSession();
                        status.Text = "CFW two-factor code required.";
                    }
                    catch (RouterException)
                    {
                        candidate.ClearSession();
                    }
                }
                if (!signedIn)
                {
                    var entered = await CfwLoginDialogAsync(target);
                    if (entered is null) { candidate.Dispose(); status.Text = "CFW sign-in cancelled."; return; }
                    var loginSucceeded = false;
                    try
                    {
                        await candidate.LoginAsync(entered.Value.User, entered.Value.Password, lifetime.Token, entered.Value.Code);
                        loginSucceeded = true;
                    }
                    catch (RouterException ex) when (ex.Code == "CFW_SETUP")
                    {
                        if (!await CfwSetupDialogAsync(target, candidate)) { candidate.Dispose(); return; }
                    }
                    if (loginSucceeded && candidate.Authenticated && candidate.User.Length > 0)
                        CfwCredentialStore.Save(target, CfwDefaultPort, candidate.User, entered.Value.Password);
                }
            }
        }
        catch
        {
            candidate.Dispose();
            throw;
        }
        if (!candidate.Authenticated) { candidate.Dispose(); throw new RouterException("The CFW Web GUI did not establish a session."); }
        cfw = candidate;
        GetSharedPreferences("connection", FileCreationMode.Private)!.Edit()!.PutString("address", target)!.Apply();
        currentCfwPage = CfwPages[0];
        ShowCfwPage();
        await ReadCfw();
    }

    CfwCredential? TryLoadCfwCredential(string target)
    {
        try { return CfwCredentialStore.Load(target, CfwDefaultPort); }
        catch (RouterException) { return null; }
    }

    async Task<bool> CfwSetupDialogAsync(string target, CfwClient client)
    {
        var form = Column(); form.SetPadding(Dp(20), Dp(4), Dp(20), Dp(4));
        form.AddView(Label("Router: " + target + ":" + CfwDefaultPort + "\nCreate the CFW Web GUI administrator login. It is separate from the stock ARRIS LCA login and is stored encrypted on this phone after setup.", 13));
        var user = Input(form, "CFW administrator username (letters, digits, _ . -)", "admin");
        var pass = Input(form, "CFW administrator password (8-128 characters)", secret: true);
        var pass2 = Input(form, "Confirm CFW administrator password", secret: true);
        var done = new TaskCompletionSource<bool>();
        var dialog = new AlertDialog.Builder(this)!.SetTitle("CFW Web GUI first-time setup")!.SetView(CfwScrollForm(form))!
            .SetPositiveButton("Create login", (_, _) => done.TrySetResult(true))!.SetNegativeButton("Cancel", (_, _) => done.TrySetResult(false))!.Create()!;
        dialog.CancelEvent += (_, _) => done.TrySetResult(false); dialog.Show();
        if (!await done.Task) return false;
        var userName = user.Text?.Trim() ?? "";
        if (userName.Length == 0) userName = "admin";
        var password = pass.Text ?? ""; var confirm = pass2.Text ?? "";
        var problem = CfwProtocol.PasswordProblem(password, confirm);
        if (problem.Length > 0) throw new RouterException(problem);
        status.Text = "Creating the CFW Web GUI administrator login.";
        await client.SetupAsync(userName, password, confirm, lifetime.Token);
        CfwCredentialStore.Save(target, CfwDefaultPort, userName, password);
        return true;
    }

    async Task<(string User, string Password, string Code)?> CfwLoginDialogAsync(string target)
    {
        var form = Column(); form.SetPadding(Dp(20), Dp(4), Dp(20), Dp(4));
        form.AddView(Label("Router: " + target + ":" + CfwDefaultPort + "\nSign in with the CFW Web GUI administrator login. This is separate from the stock ARRIS local admin login. If two-factor authentication is enabled, enter the current 6-digit authenticator code.", 13));
        var user = Input(form, "CFW administrator username", "admin");
        var pass = Input(form, "CFW administrator password", secret: true);
        var code = Input(form, "Two-factor code (leave blank if not enabled)", "");
        code.InputType = InputTypes.ClassNumber;
        var done = new TaskCompletionSource<bool>();
        var dialog = new AlertDialog.Builder(this)!.SetTitle("CFW Web GUI sign in")!.SetView(CfwScrollForm(form))!
            .SetPositiveButton("Sign in", (_, _) => done.TrySetResult(true))!.SetNegativeButton("Cancel", (_, _) => done.TrySetResult(false))!.Create()!;
        dialog.CancelEvent += (_, _) => done.TrySetResult(false); dialog.Show();
        if (!await done.Task) return null;
        var userName = user.Text?.Trim() ?? ""; var password = pass.Text ?? ""; var totp = code.Text?.Trim() ?? "";
        if (userName.Length == 0 || password.Length == 0) throw new RouterException("Enter the CFW administrator username and password.");
        return (userName, password, totp);
    }

    void ShowCfwPage()
    {
        var page = currentCfwPage ?? CfwPages[0];
        Palette.UseCfw();
        brandTitle = CfwBrand;
        Shell(page.Name);
        AddCfwNav();
        backAction = async () =>
        {
            if (!await Discard()) return;
            dirty = false;
            if (currentCfwPage != CfwPages[0]) { currentCfwPage = CfwPages[0]; ShowCfwPage(); await ReadCfw(); }
            else await LeaveCfwAsync(false);
        };
        var navigation = Card();
        selectedRouterHeading = Label("CFW Web GUI | " + AddressLabel(), 20, true);
        navigation.AddView(selectedRouterHeading);
        navigation.AddView(Label("Signed in as " + (cfw?.User ?? "") + " | HTTP port " + CfwDefaultPort + "\n" + page.Subtitle, 14, color: Palette.Muted));
        routerSessionStatus = Label("Session active", 13, color: Palette.Success);
        navigation.AddView(routerSessionStatus);
        var bottom = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        root.AddView(bottom);
        var refresh = Action(bottom, "Refresh", async () => { if (await Discard()) { dirty = false; ShowCfwPage(); await ReadCfw(); } }, Tone.Primary);
        refresh.LayoutParameters = new LinearLayout.LayoutParams(0, Dp(60), 1) { RightMargin = Dp(6) };
        var connections = Action(bottom, "Connections", async () => { if (await Discard()) await LeaveCfwAsync(true); });
        connections.LayoutParameters = new LinearLayout.LayoutParams(0, Dp(60), 1) { LeftMargin = Dp(6) };
    }

    string AddressLabel() => cfw is null ? "" : cfw.Address + ":" + cfw.Port;

    void AddCfwNav()
    {
        var scroller = new HorizontalScrollView(this); scroller.HorizontalScrollBarEnabled = false; scroller.SetClipToPadding(false);
        var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        foreach (var page in CfwPages)
        {
            var current = page == currentCfwPage;
            var chip = new Button(this) { Text = page.Name, TextSize = 14 };
            chip.SetAllCaps(false); chip.StateListAnimator = null;
            chip.SetTextColor(current ? Palette.OnAccent : Palette.Text);
            chip.SetTypeface(Android.Graphics.Typeface.Create("sans-serif-medium", Android.Graphics.TypefaceStyle.Normal), Android.Graphics.TypefaceStyle.Normal);
            chip.Background = Surface(16, current ? Palette.Accent : Palette.Surface, current ? Palette.Accent : Palette.SurfaceStroke, current ? 2 : 1);
            chip.SetPadding(Dp(16), Dp(8), Dp(16), Dp(8)); chip.SetMinHeight(Dp(46)); chip.SetMinWidth(0); chip.SetMinimumWidth(0);
            if (!current) chip.Click += async (_, _) => { if (!busy && await Discard()) { currentCfwPage = page; dirty = false; ShowCfwPage(); await ReadCfw(); } };
            buttons.Add(chip);
            row.AddView(chip, new LinearLayout.LayoutParams(-2, -2) { RightMargin = Dp(8) });
        }
        scroller.SetPadding(Dp(14), Dp(4), Dp(14), Dp(4));
        scroller.AddView(row);
        root.AddView(scroller, root.ChildCount - 1, new LinearLayout.LayoutParams(-1, -2) { TopMargin = Dp(2), BottomMargin = Dp(2) });
    }

    async Task ReadCfw()
    {
        var page = currentCfwPage ?? CfwPages[0];
        status.Text = "Reading " + page.Name + " from the CFW Web GUI.";
        JsonObject data;
        try { data = await FetchCfwPageAsync(page.Id, lifetime.Token); }
        catch (RouterException ex) when (ex.Code == "CFW_AUTH")
        {
            cfw?.ClearSession();
            status.Text = "CFW session expired. Tap Connections and sign in again.";
            await Message("CFW session expired", ex.Message + "\n\nTap Connections, then connect to the CFW Web GUI again.");
            return;
        }
        dirty = false;
        content.AddView(Label(page.Subtitle, 14, color: Palette.Muted));
        RenderCfwPage(page, data);
        status.Text = page.Name + " loaded | " + DateTime.Now.ToString("HH:mm:ss") + ".";
    }

    async Task<JsonObject> FetchCfwPageAsync(string id, CancellationToken token)
    {
        var client = cfw ?? throw new RouterException("Connect to the CFW Web GUI first.");
        return id switch
        {
            "dashboard" => await client.OverviewAsync(token),
            "mesh" => await client.MeshAsync(token),
            "monitoring" => await client.MonitoringAsync(token),
            "monitor" => await client.FeatureConfigAsync("monitor", token),
            "stock" => new JsonObject { ["ok"] = true },
            "qos" => await client.FeatureConfigAsync("qos", token),
            "firewall" => await client.FeatureConfigAsync("firewall", token),
            "dns" => await client.FeatureConfigAsync("dns", token),
            "vpn" => await client.FeatureConfigAsync("wireguard", token),
            "uptime" => await client.FeatureConfigAsync("uptime", token),
            "ssh" => await client.FeatureConfigAsync("ssh", token),
            "sched" => await client.FeatureConfigAsync("sched", token),
            "notify" => await client.FeatureConfigAsync("notify", token),
            "network" => await client.NetworkAsync(token),
            "firmware" => await client.FirmwareAsync(token),
            "admin" => await client.SessionAsync(token),
            "logs" => await client.LogsAsync(token),
            "addons" => await client.AddonsAsync(token),
            "tools" => await client.ToolsAsync(token),
            _ => throw new RouterException("Unsupported CFW page.")
        };
    }

    void CfwShowOutput(string title, string text)
    {
        var card = Card(title, chipText: "Output", chipColor: Palette.Accent);
        var label = Label(string.IsNullOrEmpty(text) ? "(no output)" : text, 12, color: Palette.Text);
        label.SetTypeface(Android.Graphics.Typeface.Monospace, Android.Graphics.TypefaceStyle.Normal);
        label.SetTextIsSelectable(true);
        card.AddView(label);
        status.Text = title + " ready.";
    }

    ScrollView CfwScrollForm(LinearLayout form)
    {
        var scroll = new ScrollView(this);
        scroll.AddView(form);
        return scroll;
    }
}
