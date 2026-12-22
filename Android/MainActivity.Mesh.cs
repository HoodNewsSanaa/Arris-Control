using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Views;
using Android.Widget;
using System.Text.Json.Nodes;
using Color=Android.Graphics.Color;

namespace ArrisControl;
public sealed partial class MainActivity
{
    sealed class SatelliteSetupState(CredentialRecord controller, string? pin)
    {
        public CredentialRecord Controller = controller;
        public string? Pin = pin;
        public BleRouterInspection? Inspection;
        public BleDevice? Device;
        public CloudDevice? Target;
        public string? IdentityError;
        public DateTimeOffset SelectedAt;
        public SatelliteJoinResult? Result;
        public bool PairingApplied;
        public string PairingStatus = "";
        public MeshTopology? Baseline;
        public bool CompletionSent;
        public string CompletionStatus = "";
    }
    SatelliteSetupState? satelliteSetup;
    async Task<SatelliteJoinResult> CheckSatelliteJoinAsync(Snapshot snapshot,CloudDevice? target,MeshTopology? baseline,DateTimeOffset selectedAt)
    {
        if(target is not null && (target.Serial.Length>0 || target.Mac.Length>0))
            return SatelliteJoin.Verify(snapshot,client!.Record,target,selectedAt);
        if(target is not null && baseline is not null)
            return SatelliteJoin.VerifyNewNode(baseline,snapshot,client!.Record,selectedAt);
        return new(false,"Manual verification needed","No pre-pairing mesh baseline is available. Open Mesh and check for a new satellite node with an active backhaul.");
    }
    async Task<Snapshot> WaitForSatelliteJoinAsync(Snapshot snapshot,SatelliteSetupState setup,CloudDevice? target,MeshTopology? baseline,string? uncertainPrefix,string? verifyError)
    {
        var meshPage=Catalog.Pages.First(p=>p.Id=="mesh");
        var started=DateTimeOffset.UtcNow;
        var deadline=started.AddSeconds(180);
        var prefix=uncertainPrefix??"Bluetooth writes acknowledged. Waiting for the controller to report the satellite on its backhaul.";
        setup.PairingStatus=prefix;
        status.Text=prefix;
        setup.Result=null;
        var latest=snapshot;
        while(DateTimeOffset.UtcNow<deadline)
        {
            var elapsed=(int)(DateTimeOffset.UtcNow-started).TotalSeconds;
            try
            {
                latest=await client!.ReadPageAsync(meshPage,lifetime.Token);
                setup.Result=await CheckSatelliteJoinAsync(latest,target,baseline,setup.SelectedAt);
                if(setup.Result.Joined)
                {
                    setup.PairingStatus=(verifyError is null?"Satellite joined":"Satellite joined after a lost Bluetooth acknowledgement")+" after "+elapsed+"s: "+setup.Result.State+".";
                    status.Text=setup.PairingStatus;
                    return latest;
                }
                status.Text="Waiting for satellite join ("+elapsed+"s). "+setup.Result.State;
            }
            catch(RouterException ex) { status.Text="Waiting for the controller read ("+elapsed+"s). "+ex.Message; }
            catch(System.Net.Http.HttpRequestException ex) { status.Text="Waiting for the controller read ("+elapsed+"s). "+ex.Message; }
            var delay=elapsed<30?TimeSpan.FromSeconds(2):TimeSpan.FromSeconds(5);
            await Task.Delay(delay,lifetime.Token);
        }
        setup.PairingStatus=(verifyError is null
            ?"Pairing writes were acknowledged, but the controller has not reported the satellite as joined after 180 seconds."
            :"The backhaul commit was sent, but its Bluetooth acknowledgement was lost and the controller has not reported the satellite as joined after 180 seconds.")
            +" Check the controller backhaul, optional discovery below, and the Mesh page; do not resend the writes blindly."
            +(verifyError is null?"":" Last Bluetooth error: "+verifyError);
        return latest;
    }
    void ShowMesh(Snapshot snapshot,CredentialRecord? previewRecord=null)
    {
        var reported=MeshTopology.Parse(snapshot,previewRecord??client!.Record);
        var names=GetSharedPreferences("mesh-node-names",FileCreationMode.Private)!;
        var topology=previewRecord is null?MeshNodeLabels.Apply(reported,key=>names.GetString(key,null)):reported;
        var card=Card("Mesh backhaul",$"{topology.Routers.Count} routers · {topology.Links.Count} reported connections · {topology.Time:HH:mm:ss}");
        var selectedId=topology.Routers[0].Id;
        var selected=Label(topology.Routers[0].Name+"\n"+topology.Describe(topology.Routers[0]),14);
        var nodeButtons=new Dictionary<string,Button>();
        MeshMapView diagram=null!;
        void SelectNode(MeshRouter node)
        {
            selectedId=node.Id;
            selected.Text=node.Name+"\n"+topology.Describe(node);
        }
        async Task RenameNode(string id)
        {
            if(previewRecord is not null)return;
            var node=topology.Routers.First(n=>n.Id==id);
            diagram.Select(node);SelectNode(node);
            var keys=MeshNodeLabels.Keys(node);
            if(keys.Length==0)throw new RouterException("This node has no stable identity for saving a name. Refresh its identity first.");
            var form=Column();form.SetPadding(Dp(20),Dp(4),Dp(20),Dp(4));
            var field=Input(form,"Name in this app · up to 48 characters",node.Name);
            form.AddView(Label("Saved on this phone for this router. Wi-Fi names and router settings are unchanged.",13));
            var done=new TaskCompletionSource<int>();
            var dialog=new AlertDialog.Builder(this)!.SetTitle("Name mesh node")!.SetView(form)!
                .SetPositiveButton("Save",(_,_)=>done.TrySetResult(1))!
                .SetNeutralButton("Use reported name",(_,_)=>done.TrySetResult(0))!
                .SetNegativeButton("Cancel",(_,_)=>done.TrySetResult(-1))!.Create()!;
            dialog.CancelEvent+=(_,_)=>done.TrySetResult(-1);dialog.Show();
            var action=await done.Task;if(action<0)return;
            var value=action==0?"":MeshNodeLabels.Validate(field.Text??"");
            var editor=names.Edit()!;
            foreach(var key in keys)if(value.Length==0)editor.Remove(key);else editor.PutString(key,value);
            if(!editor.Commit())throw new RouterException("The node name could not be saved on this phone. Try again.");
            topology=MeshNodeLabels.Apply(reported,key=>names.GetString(key,null));
            foreach(var current in topology.Routers)nodeButtons[current.Id].Text=current.Name+(current.Controller?" · Main":" · Satellite");
            diagram.SetTopology(topology);
            SelectNode(topology.Routers.First(n=>n.Id==id));
            status.Text=value.Length==0?"Using the router's reported name.":"Node name saved on this phone.";
        }
        diagram=new MeshMapView(this,topology,SelectNode,previewRecord is null
            ? node=>{if(!busy)_=Run(()=>RenameNode(node.Id));}
            : null);
        card.AddView(diagram,new LinearLayout.LayoutParams(-1,Dp(380)));
        card.AddView(selected);
        card.AddView(Label("↓ Local AP → satellite   ↑ Satellite → local AP\nPHY link rates, not measured throughput. A dotted triangle guide means no connection was reported. This snapshot does not refresh automatically.",12));
        if(previewRecord is null)card.AddView(Label("Tap a node to inspect it. Long-press a node or its list button to name it.",13));
        foreach(var node in topology.Routers)
        {
            var button=Action(card,node.Name+(node.Controller?" · Main":" · Satellite"),()=>
            {
                var current=topology.Routers.First(n=>n.Id==node.Id);
                diagram.Select(current);SelectNode(current);return Task.CompletedTask;
            });
            nodeButtons[node.Id]=button;
            if(previewRecord is null)BindLongPress(button,()=>RenameNode(node.Id));
        }
        if(previewRecord is null)
        {
            Action(card,"Name selected node",()=>RenameNode(selectedId));
            Action(content,"Add a mesh node",()=>{ShowAddNode(snapshot);return Task.CompletedTask;},Tone.Primary);
        }
    }
    void ShowAddNode(Snapshot snapshot)
    {
        var controller = client!.Record;
        if (satelliteSetup is null || satelliteSetup.Controller.Serial != controller.Serial ||
            satelliteSetup.Controller.Mac != controller.Mac || satelliteSetup.Pin != client.SessionPin)
            satelliteSetup = new(controller, client.SessionPin);
        var setup = satelliteSetup;
        Shell("Add a mesh node");backAction=async()=>{currentPage=Catalog.Pages.First(p=>p.Id=="mesh");ShowRouter();await Read();};
        var intro=Card("Controller stays connected locally", controller.Address + " · " + controller.Serial);
        StatusRow(intro, "Controller onboarding", RouterStatus.Onboarding(client.OnboardingStatus, "Normal local login"));
        StatusRow(intro, "Controller onboarding service", RouterStatus.BluetoothService(client.BluetoothServiceStatus, "Normal local login"));
        intro.AddView(Label("The controller uses Wi-Fi/Ethernet administration throughout. Its Bluetooth service does not need to advertise. The phone uses Bluetooth to inspect and directly pair the new satellite; no satellite Wi-Fi password or WOBA reachability is needed.",14));
        var backhaul = Card("Backhaul credentials for the controller",
            "Re-publishes the controller's hidden mesh backhaul with a network name and password you choose, using the router's own local API. Direct Bluetooth pairing below reads these stored credentials automatically when the controller returns the passphrase. Replacing the backhaul name/key stops satellites already joined with the old key until they are provisioned again, and the backhaul radio restarts briefly.");
        var backhaulSsid = Input(backhaul, "Backhaul network name (1–32 characters)");
        var backhaulPass = Input(backhaul, "Backhaul password (8–63 characters)", secret: true);
        Action(backhaul, "Set the controller's backhaul to these credentials", async () =>
        {
            var ssid = backhaulSsid.Text?.Trim() ?? "";
            var pass = backhaulPass.Text ?? "";
            BackhaulCredentials.Validate(ssid, pass);
            if (!await Confirm("Replace the controller's backhaul credentials?",
                "Controller: " + controller.Address + "\nBackhaul name: " + ssid +
                "\n\nThe hidden mesh backhaul is re-published with this name and password. Any satellite joined with the old key stops connecting until it is provisioned again. The backhaul radio restarts briefly. One write is attempted; some firmware versions mask the passphrase on read-back, so a satellite joining is what confirms the key.",
                "Set backhaul once")) return;
            var result = await client!.SetBackhaulCredentialsAsync(ssid, pass, lifetime.Token);
            backhaulPass.Text = "";
            status.Text = result;
            await Message("Backhaul credentials", result);
        }, Tone.Danger);
        Action(intro,"1 · Inspect the new satellite over Bluetooth",async()=>
        {
            var device = await PickBleDevice();
            if (device is null) return;
            try
            {
                await BleConnectAndInspect(device, inspection =>
                {
                    setup.Device = device; setup.Inspection = inspection; setup.Target = null; setup.Result = null; setup.IdentityError = null;
                    setup.PairingApplied = false; setup.PairingStatus = "";
                    try
                    {
                        if (!inspection.Application.Trim().Equals("maxrouter", StringComparison.OrdinalIgnoreCase))
                            throw new RouterException("The selected unit did not identify itself as maxrouter.");
                        var serial = inspection.Serial.Trim().ToUpperInvariant();
                        var mac = BleSetupProtocol.NormalizeMac(inspection.Mac);
                        SatelliteBleProtocol.ValidateOptionalIdentity(serial, mac);
                        var target = new CloudDevice(inspection.Model, serial, mac);
                        if ((serial.Length > 0 && serial == controller.Serial) || mac == controller.Mac)
                            throw new RouterException("That is the connected controller. Select the new satellite instead.");
                        SatelliteBleProtocol.ValidateRole(inspection.Role);
                        setup.Target = target; setup.SelectedAt = DateTimeOffset.UtcNow;
                        setup.Baseline = MeshTopology.Parse(snapshot, controller);
                        setup.CompletionSent = false; setup.CompletionStatus = "";
                    }
                    catch (RouterException ex) { setup.IdentityError = ex.Message; }
                    ShowAddNode(snapshot); return Task.CompletedTask;
                });
            }
            finally { ble?.Dispose(); ble = null; }
        },Tone.Primary);
        if (setup.Inspection is { } reading)
        {
            var targetCaption = setup.Target is null ? "Identity unavailable"
                : setup.Target.Serial.Length > 0 ? setup.Target.ToString()
                : setup.Target.Model + " � " + (setup.Target.Mac.Length > 0 ? "serial unavailable � " + setup.Target.Mac : "Bluetooth identity unavailable");
            var node = Card("Selected satellite", targetCaption);
            StatusRow(node, "New unit role", RouterStatus.Role(reading.Role, "Bluetooth inspection"));
            StatusRow(node, "New unit setup state", RouterStatus.BluetoothSetup(reading.Setup, "Bluetooth inspection"));
            if (setup.IdentityError is not null) node.AddView(Label(setup.IdentityError + " Automatic join verification needs readable serial and WAN MAC; they are not guessed from the advertisement.",14,color:Palette.Warning));
            if (setup.Target is { Serial.Length: 0, Mac.Length: > 0 } serialless)
                node.AddView(Label("The serial read was empty or rejected. Direct pairing will identify this satellite by WAN MAC " + serialless.Mac + " and verify the join by MAC. If its upgrade status reports InProcess, wait before pairing.", 14, color: Palette.Warning));
            else if (setup.Target is { Serial.Length: 0, Mac.Length: 0 })
                node.AddView(Label("Both serial and WAN MAC reads were empty or rejected. The official extender flow also does not require them before writing, so direct pairing will rely on this Bluetooth selection, the maxrouter application and its OB/EXTENDER role. Automatic controller join verification needs a serial or WAN MAC, so you will need to check the Mesh page for the new satellite after pairing.", 14, color: Palette.Warning));
            foreach (var error in reading.Errors) node.AddView(Label(MaxBle.Short(error.Key) + ": " + error.Value,12,color:Palette.Warning));
            Action(node,"View Bluetooth diagnostic log",()=>{ShowReport("Satellite Bluetooth diagnostics","Serial/MAC values are withheld in this log.",BleLog.Export());return Task.CompletedTask;});
        }
        var direct = Card("2 · Pair this satellite directly over Bluetooth",
            "Uses the same role and hidden-backhaul fragment writes as the official SURFboard app. It works while the satellite only answers Bluetooth: no satellite Wi-Fi password, phone LAN or WOBA reachability is needed. Pairing does not send SETOBCOMPLETE; success is verified on the controller.");
        if (setup.Target is not null && setup.Inspection is { } selected)
        {
            var role = SatelliteBleProtocol.NormalizeRole(selected.Role);
            direct.AddView(Label(role == SatelliteBleProtocol.RoleOb
                ? "Satellite role: OB. Pairing will write EXTENDER, then the controller's backhaul SSID and password in 16-character fragments (P14 → P11)."
                : "Satellite role: EXTENDER. Pairing writes only the controller's backhaul SSID and password in 16-character fragments (P14 → P11); the role is not rewritten.", 14));
            var overridePass = Input(direct, "Controller backhaul password override (only if the controller does not return its stored password)", secret: true);
            var adminUser = Input(direct, "Optional: satellite local admin username (leave both admin fields blank to skip)");
            var adminPass = Input(direct, "Optional: satellite local admin password (12–64 printable characters)", secret: true);
            Action(direct, "Pair this satellite over Bluetooth", async () =>
            {
                if (setup.Device is null || setup.Target is null)
                    throw new RouterException("Inspect and identify the new satellite first. Nothing was written.");
                var target = setup.Target;
                var identityless = target.Serial.Length == 0 && target.Mac.Length == 0;
                var targetLabel = target.Serial.Length > 0 ? target.ToString()
                    : target.Model + " ? " + (target.Mac.Length > 0 ? "serial unavailable - " + target.Mac : "Bluetooth identity unavailable");
                var meshPage = Catalog.Pages.First(p => p.Id == "mesh");
                var backhaul = BackhaulCredentials.Parse(await client.ReadAsync("WIFI_BH_ALL", lifetime.Token));
                if (backhaul.Name.Length == 0)
                    throw new RouterException("The controller did not return its hidden backhaul name. Refresh the mesh page and try again. Nothing was written to the satellite.");
                if (!backhaul.Enabled)
                    throw new RouterException("The controller reports its hidden backhaul disabled. Enable it first or set backhaul credentials above. Nothing was written to the satellite.");
                var typedPass = overridePass.Text ?? "";
                var psk = typedPass.Length > 0 ? typedPass : backhaul.Password;
                if (psk.Length == 0)
                    throw new RouterException("The controller did not return its hidden backhaul password (it may be masked by this firmware). Type the existing password in the override field, or set known backhaul credentials under Backhaul credentials for the controller first. Nothing was written to the satellite.");
                BackhaulCredentials.Validate(backhaul.Name, psk);
                var user = adminUser.Text?.Trim() ?? "";
                var pass = adminPass.Text ?? "";
                RouterCredential? admin = null;
                if (user.Length > 0 || pass.Length > 0)
                {
                    if (user.Length == 0 || pass.Length == 0)
                        throw new RouterException("Enter both the optional satellite admin username and password, or leave both blank. Nothing was written to the satellite.");
                    SatelliteBleProtocol.AdminWrites(user, pass);
                    admin = new RouterCredential(user, pass);
                }
                var writes = SatelliteBleProtocol.RoleWrites(role).Count + 8 + (admin is null ? 0 : 10);
                var roleStep = role == SatelliteBleProtocol.RoleOb ? "1. Set role OB -> EXTENDER.\n" : "";
                var next = role == SatelliteBleProtocol.RoleOb ? "2. " : "1. ";
                if (!await Confirm("Pair this satellite over Bluetooth?",
                    "Target satellite: " + targetLabel + "\nController backhaul: " + backhaul.Name + " (hidden)\n\n" +
                    roleStep + next + "Write the backhaul SSID and password in 16-character fragments, P14 -> P11; the P11 password write commits and may restart the satellite's Wi-Fi.\n" +
                    (admin is null ? "" : "Also write the optional satellite local admin username/password via SET:1/SET:2.\n") +
                    (identityless ? "Serial and WAN MAC are unavailable; verification will look for one new satellite node with an active backhaul compared with the pre-pairing mesh baseline.\n" : "") +
                    "\n" + writes + " acknowledged write(s) total. The app reconnects, rechecks the satellite application, role, optional identity and active-upgrade status before writing, sends each write once and never retries a lost acknowledgement. No SETOBCOMPLETE is sent during pairing. Keep both units powered; the app checks the controller immediately and then polls for up to 180 seconds.", "Pair satellite once")) return;
                overridePass.Text = ""; adminPass.Text = "";
                if (identityless)
                {
                    // Refresh the before-pairing mesh baseline so identityless verification
                    // compares against the mesh as it was immediately before the writes.
                    try { setup.Baseline = MeshTopology.Parse(await client.ReadPageAsync(meshPage, lifetime.Token), client.Record); }
                    catch (RouterException) { setup.Baseline ??= MeshTopology.Parse(snapshot, client.Record); }
                }
                else setup.Baseline ??= MeshTopology.Parse(snapshot, client.Record);
                SatelliteBleSession? session = null;
                string? pairingError = null;
                var commitUncertain = false;
                ble?.Dispose(); ble = new BleManager(this);
                try
                {
                    await ble.ConnectAsync(setup.Device.Device, lifetime.Token);
                    session = new SatelliteBleSession(ble, target, role, backhaul.Name, psk, admin, message => BleLog.Add(message));
                    await session.PairAsync(lifetime.Token);
                }
                catch (RouterException ex) when (session?.BackhaulCommitAttempted == true)
                {
                    // ab17 commits the backhaul and obagent restarts the radio. The BLE
                    // acknowledgement can be lost or time out after the write was applied.
                    // Never retry; verify the controller immediately instead.
                    commitUncertain = true; pairingError = ex.Message;
                    BleLog.Add("pairing: backhaul commit attempted; acknowledgement lost; verifying controller");
                    setup.PairingStatus = "Backhaul commit was sent, but the Bluetooth acknowledgement was lost while the satellite radio restarted. No write was retried. Checking the controller for the join now.";
                    status.Text = setup.PairingStatus;
                }
                catch
                {
                    setup.PairingApplied = false;
                    setup.PairingStatus = "Direct pairing did not finish cleanly. No write was retried. Inspect the satellite again and check the controller mesh view before trying anything else.";
                    throw;
                }
                finally { ble?.Dispose(); ble = null; }
                setup.PairingApplied = true;
                var latest = await WaitForSatelliteJoinAsync(snapshot, setup, target, setup.Baseline, commitUncertain ? "Backhaul commit sent; acknowledgement was lost. Waiting for the controller to report the satellite." : null, pairingError);
                adminUser.Text = ""; adminPass.Text = "";
                ShowAddNode(latest);
            }, Tone.Danger);
            Action(direct, "Read the controller's backhaul state", async () =>
            {
                var freshBackhaul = BackhaulCredentials.Parse(await client.ReadAsync("WIFI_BH_ALL", lifetime.Token));
                await Message("Controller backhaul", freshBackhaul.Name.Length == 0
                    ? "The controller did not return a hidden backhaul entry. No satellite was contacted."
                    : "Hidden backhaul: " + freshBackhaul.Name + "\nState: " + (freshBackhaul.Enabled ? "enabled" : "disabled") + "\nStored passphrase: " + (freshBackhaul.PasswordAvailable ? "returned by the controller (withheld here)" : "not returned or masked; type it in the override field or set new backhaul credentials above."));
                ShowAddNode(snapshot);
            });
            if (setup.PairingApplied)
                direct.AddView(Label("Last direct pairing: " + setup.PairingStatus, 14, color: Palette.Warning));
            else if (setup.PairingStatus.Length > 0)
                direct.AddView(Label(setup.PairingStatus, 14, color: Palette.Warning));
            direct.AddView(Label("The optional discovery below is not required for this direct Bluetooth path.", 12, color: Palette.Muted));
        }
        else if (setup.Inspection is not null)
            direct.AddView(Label("The selected unit cannot be paired yet: " + (setup.IdentityError ?? "identity or role is unavailable") + ". No writes are possible until inspection succeeds.", 14, color: Palette.Warning));
        else
            direct.AddView(Label("Inspect and identify the new satellite in step 1 first.", 14));
        var discovery = Card("3 · Optional controller discovery", "Open the controller's local discovery window if you also use the stock pairing path. Direct Bluetooth pairing above does not need it and does not prove a node joined.");
        var section=Settings.Sections(snapshot).FirstOrDefault(s=>s.Container=="AUTO_WOBA");
        if(section is not null)
        {
            discovery.AddView(Label("Reported discovery: " + (Catalog.Text(section.Baseline["ENABLE"])=="1"?"Enabled":"Off or unknown"),14));
            Action(discovery,"Review opening discovery for 3 minutes",async()=>
            {
                var fresh = await client.ReadPageAsync(Catalog.Pages.First(p=>p.Id=="mesh"),lifetime.Token);
                var current = Settings.Sections(fresh).FirstOrDefault(s=>s.Container=="AUTO_WOBA")
                    ?? throw new RouterException("The controller did not return its discovery controls. Nothing was changed.");
                var plan = await client.PrepareAsync(current,new(){["ENABLE"]="1",["TIMEOUT"]="180"},token:lifetime.Token);
                if(!await Confirm("Open controller discovery?",plan.Preview,"Open discovery once"))return;
                var result = await client.ApplyAsync(plan,lifetime.Token);
                await Message("Controller discovery",result);
                ShowAddNode(await client.ReadPageAsync(Catalog.Pages.First(p=>p.Id=="mesh"),lifetime.Token));
            });
        }
        else discovery.AddView(Label("The controller did not return discovery controls. Refresh its status to see the read result. No pairing command is guessed.",14));
        var verification = Card("4 · Verify the selected satellite", "A verified result requires a fresh network-map entry and a matching active backhaul association. Wired backhaul without a reported active association remains unverified.");
        if(setup.Target is not null && setup.Target.Serial.Length == 0 && setup.Target.Mac.Length == 0)
            verification.AddView(Label("Serial and WAN MAC were unavailable over Bluetooth. Verification compares the pre-pairing mesh baseline with a fresh controller read and requires exactly one new satellite node in NETWORKMAP_ALL with a matching active backhaul. Check Mesh manually if no baseline is available.",14,color:Palette.Warning));
        if(setup.Target is not null)
            Action(verification,"Check selected satellite on the local network",async()=>
            {
                var fresh=await client.ReadPageAsync(Catalog.Pages.First(p=>p.Id=="mesh"),lifetime.Token);
                setup.Result=await CheckSatelliteJoinAsync(fresh,setup.Target,setup.Baseline,setup.SelectedAt);
                ShowAddNode(fresh);
            },Tone.Primary);
        else verification.AddView(Label("Inspect and identify the new satellite first.",14));
        if(setup.Result is { } checkedJoin)
        {
            verification.AddView(Label(checkedJoin.State,20,true,color:checkedJoin.Joined?Palette.Success:Palette.Warning));
            verification.AddView(Label(checkedJoin.Detail,14));
        }
        var activeSatellites=setup.Target is { Serial.Length: 0, Mac.Length: 0 } && setup.Inspection is not null
            ? SatelliteJoin.ActiveSatellites(snapshot,controller) : [];
        var completionReady=setup.Target is not null && setup.Device is not null && setup.Result is { Joined: true };
        var manualCompletion=!completionReady && setup.Target is { Serial.Length: 0, Mac.Length: 0 } && setup.Device is not null
            && activeSatellites.Count>0 && setup.Inspection is { } completionInspection
            && SatelliteBleProtocol.NormalizeRole(completionInspection.Role)==SatelliteBleProtocol.RoleExtender;
        if(completionReady || manualCompletion)
        {
            var completion=Card("5 - Finish satellite onboarding and stop the pairing LED",
                completionReady
                    ? "The join is verified. Stock obagent keeps its Bluetooth onboarding service running and shows the OBAStatus pairing LED until onboarding is marked complete. This optional final step mirrors SURFboard Central's placement flow and sends SETOBCOMPLETE once over Bluetooth. It stops the pairing LED and disables the satellite's WOBA/Bluetooth onboarding service; mesh membership, backhaul and Wi-Fi settings are not changed."
                    : "Serial and WAN MAC reads were unavailable, so this app cannot automatically match this Bluetooth unit to a Mesh node. Mesh currently reports an active satellite node. If you verified that node is this selected Bluetooth unit, you can send SETOBCOMPLETE once to stop its pairing LED and Bluetooth onboarding service. Mesh membership, backhaul and Wi-Fi settings are not changed.");
            if(setup.CompletionSent)
                completion.AddView(Label(setup.CompletionStatus,14,color:setup.CompletionStatus.StartsWith("SETOBCOMPLETE was acknowledged")?Palette.Success:Palette.Warning));
            else
            {
                Action(completion,manualCompletion?"Finish onboarding (I verified Mesh)":"Finish onboarding and stop pairing LED",async()=>
                {
                    var device=setup.Device!; var target=setup.Target!;
                    var label=target.Serial.Length>0?target.ToString():target.Model+" - "+(target.Mac.Length>0?"serial unavailable - "+target.Mac:"Bluetooth identity unavailable");
                    var meshContext=manualCompletion
                        ? "Automatic identity matching is unavailable. Mesh reports these active satellite node(s): "+string.Join(", ",activeSatellites.Select(n=>n.Name+(n.Address.Length>0?" at "+n.Address:"")))+". Confirm Mesh shows the satellite you selected over Bluetooth.\n\n"
                        : "";
                    if(!await Confirm("Finish satellite onboarding?",
                        "Target: "+label+"\n\n"+meshContext+"Send SETOBCOMPLETE once over Bluetooth. Stock obagent marks onboarding complete, starts its shutdown timer, stops the Bluetooth onboarding service and turns off the pairing LED event. WOBA/onboarding Wi-Fi will be unavailable afterwards. Mesh membership, backhaul and Wi-Fi settings stay unchanged. No retry is attempted.","Send completion once"))return;
                    ble?.Dispose(); ble=new BleManager(this);
                    SatelliteBleCompletion? completionSession=null;
                    try
                    {
                        status.Text="Reconnecting to the satellite over Bluetooth.";
                        await ble.ConnectAsync(device.Device,lifetime.Token);
                        completionSession=new SatelliteBleCompletion(ble,target,message=>BleLog.Add(message));
                        await completionSession.CompleteAsync(lifetime.Token);
                        setup.CompletionSent=true;
                        setup.CompletionStatus="SETOBCOMPLETE was acknowledged. The satellite onboarding service should stop and the pairing LED should clear within a few seconds. Re-inspect or refresh Mesh to confirm.";
                    }
                    catch(RouterException ex) when(completionSession?.Attempted==true)
                    {
                        setup.CompletionSent=true;
                        setup.CompletionStatus=ex.Message;
                    }
                    finally{ble?.Dispose();ble=null;}
                    status.Text=setup.CompletionStatus;
                    ShowAddNode(snapshot);
                },Tone.Danger);
                completion.AddView(Label(manualCompletion
                    ? "Manual-verification path: only use it when Mesh confirms this selected EXTENDER is joined. SETOBCOMPLETE is never part of pairing writes and must not be sent to force a join."
                    : "Only available after a verified join. SETOBCOMPLETE is never part of the pairing writes and must not be sent to force a join.",12,color:Palette.Muted));
            }
        }
        Action(content,"Refresh controller flags, mesh and discovery status",async()=>
        {
            await client.ReconnectAsync(lifetime.Token);
            ShowAddNode(await client.ReadPageAsync(Catalog.Pages.First(p=>p.Id=="mesh"),lifetime.Token));
        });
        content.AddView(Label("Direct pairing writes only the satellite's role (when it reports OB), the controller's backhaul credentials and any optional local admin login over Bluetooth. It never sends SETOBCOMPLETE during pairing, never uses an ARRIS cloud account and never retries a lost write. After a verified join, the separate optional finish step can send SETOBCOMPLETE once to stop the pairing LED and Bluetooth onboarding service.",12,color:Palette.Muted));
        Action(content,"Back to mesh",backAction!);
    }
    void ShowMeshRenderFixture()
    {
        var record=new CredentialRecord("fixture","TESTSERIAL123","001122334455","192.168.7.1");
        var data=new Dictionary<string,JsonObject>{
            ["AUTO_WOBA_SAT_STATUS_ALL"]=JsonNode.Parse("""{"AUTO_WOBA_SAT_STATUS":{"SAT_LIST":[{"MAX_SERIAL_NO":"SATELLITE001","MAX_WAN_MAC":"001122334466","MAX_WiFi_MAC_BH":"001122334467"},{"MAX_SERIAL_NO":"SATELLITE002","MAX_WAN_MAC":"001122334477","MAX_WiFi_MAC_BH":"001122334478"}]}}""")!.AsObject(),
            ["LINKSPEEDBH_ALL"]=JsonNode.Parse("""{"LINKSPEEDBH":[{"ACTIVE":"true","STAADDRESS":"001122334467","DOWNLINKRATE":"2402000","UPLINKRATE":"2161000","SIGNALSTRENGTH":"-56"},{"ACTIVE":"true","STAADDRESS":"001122334478","DOWNLINKRATE":"1800000","UPLINKRATE":"1600000","SIGNALSTRENGTH":"-61"}]}""")!.AsObject()};
        var snapshot=new Snapshot(Catalog.Pages.First(p=>p.Id=="mesh"),data,[],[],DateTimeOffset.UtcNow);
        Shell("Mesh & nodes");content.AddView(Label("Fictional offline rendering fixture — no router changes",12));ShowMesh(snapshot,record);
    }
    sealed class MeshMapView : View
    {
        readonly MainActivity owner;MeshTopology mesh;readonly Action<MeshRouter> changed;
        readonly Paint paint=new(PaintFlags.AntiAlias);readonly List<(MeshRouter Node,float X,float Y)> points=[];
        string selected;float radius;
        MeshRouter? pressed;
        float downX,downY;
        public MeshMapView(MainActivity owner,MeshTopology mesh,Action<MeshRouter> changed,Action<MeshRouter>? held=null):base(owner)
        {
            this.owner=owner;this.mesh=mesh;this.changed=changed;selected=mesh.Routers[0].Id;Clickable=true;
            LongClickable=held is not null;
            Click+=(_,_)=>
            {
                if(owner.busy || pressed is null)return;
                Select(pressed);changed(pressed);
            };
            if(held is not null)LongClick+=(_,args)=>
            {
                args.Handled=true;
                if(owner.busy)return;
                var node=pressed??mesh.Routers.FirstOrDefault(n=>n.Id==selected);
                if(node is null)return;
                Select(node);changed(node);held(node);
            };
            ContentDescription="Mesh topology. "+string.Join(". ",mesh.Routers.Select(n=>n.Name+": "+mesh.Describe(n)));
        }
        public void Select(MeshRouter node){selected=node.Id;Invalidate();}
        public void SetTopology(MeshTopology topology)
        {
            mesh=topology;
            ContentDescription="Mesh topology. "+string.Join(". ",mesh.Routers.Select(n=>n.Name+": "+mesh.Describe(n)));
            Invalidate();
        }
        protected override void OnDraw(Canvas canvas)
        {
            base.OnDraw(canvas);points.Clear();var visible=mesh.Routers.Take(8).ToArray();radius=owner.Dp(28);
            for(var i=0;i<visible.Length;i++)
            {
                float x,y;
                if(visible.Length<=3){x=visible.Length==2?.5f:i==0?.5f:i==1?.18f:.82f;y=i==0?.15f:.73f;}
                else{var angle=-Math.PI/2+2*Math.PI*i/visible.Length;x=.5f+.35f*(float)Math.Cos(angle);y=.45f+.31f*(float)Math.Sin(angle);}
                points.Add((visible[i],Width*x,Height*y));
            }
            // The third side of the approved triangle is a neutral guide, not a claimed link.
            if(points.Count==3 && !mesh.Links.Any(l=>(l.Parent==points[1].Node.Id&&l.Child==points[2].Node.Id)||(l.Parent==points[2].Node.Id&&l.Child==points[1].Node.Id)))
            {
                var a=points[1];var b=points[2];paint.Color=Palette.SurfaceStroke;paint.StrokeWidth=owner.Dp(1);
                using(var dash=new DashPathEffect([owner.Dp(4),owner.Dp(4)],0))
                {paint.SetPathEffect(dash);canvas.DrawLine(a.X,a.Y,b.X,b.Y,paint);paint.SetPathEffect(null);}
                var mx=(a.X+b.X)/2;paint.Color=Palette.Surface;canvas.DrawRect(mx-owner.Dp(53),a.Y-owner.Dp(13),mx+owner.Dp(53),a.Y+owner.Dp(13),paint);
                Text(canvas,"Not reported",mx,a.Y+owner.Dp(4),11,Palette.Muted);
            }
            foreach(var link in mesh.Links)
            {
                var a=points.FindIndex(p=>p.Node.Id==link.Parent);var b=points.FindIndex(p=>p.Node.Id==link.Child);if(a<0||b<0)continue;
                var from=points[a];var to=points[b];paint.Color=Palette.Muted;paint.StrokeWidth=owner.Dp(2);canvas.DrawLine(from.X,from.Y,to.X,to.Y,paint);
                var mx=(from.X+to.X)/2;var my=(from.Y+to.Y)/2;
                var down=link.Down=="Not reported"?"Rate not reported":"↓ "+link.Down;
                var up=link.Up=="Not reported"?link.Kind:"↑ "+link.Up;
                paint.Color=Palette.Surface;canvas.DrawRect(mx-owner.Dp(74),my-owner.Dp(20),mx+owner.Dp(74),my+owner.Dp(26),paint);
                Text(canvas,down,mx,my,12,Palette.Text);Text(canvas,up,mx,my+owner.Dp(18),11,Palette.Muted);
            }
            foreach(var p in points)
            {
                paint.SetStyle(Paint.Style.Fill);paint.Color=Palette.Surface;canvas.DrawCircle(p.X,p.Y,radius,paint);
                paint.SetStyle(Paint.Style.Stroke);paint.StrokeWidth=owner.Dp(p.Node.Id==selected?2:1);paint.Color=p.Node.Id==selected?Palette.Accent:Palette.SurfaceStroke;canvas.DrawCircle(p.X,p.Y,radius,paint);
                paint.SetStyle(Paint.Style.Fill);paint.Color=Palette.Muted;canvas.DrawRoundRect(p.X-owner.Dp(8),p.Y-owner.Dp(16),p.X+owner.Dp(8),p.Y+owner.Dp(16),owner.Dp(5),owner.Dp(5),paint);
                paint.Color=Palette.Surface;canvas.DrawRect(p.X-owner.Dp(3),p.Y+owner.Dp(10),p.X+owner.Dp(3),p.Y+owner.Dp(12),paint);
                var name=p.Node.Name.Length>18?p.Node.Name[..17]+"…":p.Node.Name;
                Text(canvas,name,p.X,p.Y+radius+owner.Dp(21),13,Palette.Text);
                Text(canvas,p.Node.Controller?"Main router":"Satellite",p.X,p.Y+radius+owner.Dp(39),11,Palette.Muted);
            }
            if(mesh.Links.Count==0)Text(canvas,"Backhaul arrangement not reported",Width/2f,Height*.44f,12,Palette.Muted);
        }
        void Text(Canvas canvas,string text,float x,float y,int size,Color color)
        {
            paint.SetStyle(Paint.Style.Fill);paint.TextAlign=Paint.Align.Center;paint.TextSize=size*Resources!.DisplayMetrics!.ScaledDensity;paint.Color=color;canvas.DrawText(text,x,y,paint);
        }
        public override bool OnTouchEvent(MotionEvent? e)
        {
            if(e is null)return false;
            var action=e.ActionMasked;
            if(action==MotionEventActions.Down)
            {
                downX=e.GetX();downY=e.GetY();
                pressed=points.Where(p=>Math.Abs(downX-p.X)<owner.Dp(60)&&Math.Abs(downY-p.Y)<owner.Dp(60))
                    .OrderBy(p=>(downX-p.X)*(downX-p.X)+(downY-p.Y)*(downY-p.Y)).Select(p=>p.Node).FirstOrDefault();
                if(pressed is null)return false;
            }
            else if(action is MotionEventActions.Cancel or MotionEventActions.PointerDown)
            {
                CancelLongPress();pressed=null;
            }
            else if(action==MotionEventActions.Move)
            {
                var slop=ViewConfiguration.Get(owner)!.ScaledTouchSlop;
                if(Math.Abs(e.GetX()-downX)>slop || Math.Abs(e.GetY()-downY)>slop)
                {CancelLongPress();pressed=null;}
            }
            // Android owns tap/hold timing and suppresses the tap after a handled long press.
            return base.OnTouchEvent(e);
        }
        public override bool PerformClick()=>base.PerformClick();
    }
}
