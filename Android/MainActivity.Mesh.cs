using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Views;
using Android.Widget;
using System.Text;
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
        public BackhaulRead? Backhaul;
        public string BackhaulError = "";
        public bool PairingInProgress;
        public bool Verifying;
        public string LiveStatus = "";
        public bool SatelliteWanUp;
        public string SatelliteWan = "";
    }
    SatelliteSetupState? satelliteSetup;
    LinearLayout? pairingLiveRow;
    TextView? pairingLiveLabel;
    void SetPairingLiveStatus(SatelliteSetupState setup, string text)
    {
        setup.LiveStatus = text;
        if (pairingLiveRow is not null) pairingLiveRow.Visibility = ViewStates.Visible;
        if (pairingLiveLabel is not null) pairingLiveLabel.Text = text;
        if (status is not null && !IsDestroyed) status.Text = text;
    }
    async Task RefreshBackhaulAsync(SatelliteSetupState setup)
    {
        try
        {
            setup.Backhaul = BackhaulCredentials.Parse(await client!.ReadAsync("WIFI_BH_ALL", lifetime.Token));
            setup.BackhaulError = "";
        }
        catch (RouterException ex) { setup.Backhaul = null; setup.BackhaulError = ex.Message; }
        catch (System.Net.Http.HttpRequestException ex) { setup.Backhaul = null; setup.BackhaulError = ex.Message; }
    }
    async Task<SatelliteJoinResult> CheckSatelliteJoinAsync(Snapshot snapshot,CloudDevice? target,MeshTopology? baseline,DateTimeOffset selectedAt)
    {
        if(target is not null && (target.Serial.Length>0 || target.Mac.Length>0))
            return SatelliteJoin.Verify(snapshot,client!.Record,target,selectedAt);
        if(target is not null && baseline is not null)
            return SatelliteJoin.VerifyNewNode(baseline,snapshot,client!.Record,selectedAt);
        return new(false,"Manual verification needed","No pre-pairing mesh baseline is available. Open Mesh and check for a new satellite node with an active backhaul.");
    }
    async Task<Snapshot> WaitForSatelliteJoinAsync(Snapshot snapshot,SatelliteSetupState setup,CloudDevice? target,MeshTopology? baseline,string? uncertainPrefix,string? verifyError,BleManager? monitorBle)
    {
        var meshPage=Catalog.Pages.First(p=>p.Id=="mesh");
        var started=DateTimeOffset.UtcNow;
        var deadline=started.AddSeconds(180);
        var prefix=uncertainPrefix??"Step 3 of 4 - writes acknowledged. Checking the satellite and the controller...";
        setup.Verifying=true;
        setup.Result=null;
        setup.SatelliteWanUp=false;
        setup.SatelliteWan="";
        SetPairingLiveStatus(setup,prefix);
        var latest=snapshot;
        var nextBleProbe=DateTimeOffset.MinValue;
        var bleRejects=0;
        while(DateTimeOffset.UtcNow<deadline)
        {
            var elapsed=(int)(DateTimeOffset.UtcNow-started).TotalSeconds;
            // Official app sequence: after the backhaul writes, the satellite's aa11 WAN
            // status is the quickest confirmation that its own backhaul came up. This is a
            // read-only probe on the still-open BLE link; controller mesh verification stays
            // authoritative and continues if the link/status is unavailable.
            if(monitorBle is not null && DateTimeOffset.UtcNow>=nextBleProbe)
            {
                nextBleProbe=DateTimeOffset.UtcNow.AddSeconds(4);
                using var probeCts=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                probeCts.CancelAfter(TimeSpan.FromSeconds(4));
                try
                {
                    var bytes=await monitorBle.ReadAsync(SatelliteBleProtocol.WanStatus,probeCts.Token);
                    var wan=Encoding.UTF8.GetString(bytes).Trim('\0',' ','\r','\n','\t');
                    if(wan.Length>0)
                    {
                        setup.SatelliteWan="WAN "+wan.ToUpperInvariant();
                        setup.SatelliteWanUp=SatelliteBleProtocol.WanIsUp(wan);
                        if(setup.SatelliteWanUp) monitorBle=null;
                    }
                }
                catch(OperationCanceledException) when(!lifetime.IsCancellationRequested)
                {
                    BleLog.Add("verify: satellite WAN status read timed out; continuing with controller verification");
                    monitorBle=null;
                }
                catch(RouterException ex)
                {
                    BleLog.Add("verify: satellite WAN status read failed: "+ex.Message);
                    if(++bleRejects>=3)
                    {
                        monitorBle=null;
                        if(setup.SatelliteWan.Length==0) setup.SatelliteWan="not readable over Bluetooth";
                    }
                }
            }
            try
            {
                latest=await client!.ReadPageAsync(meshPage,lifetime.Token);
                setup.Result=await CheckSatelliteJoinAsync(latest,target,baseline,setup.SelectedAt);
                if(setup.Result.Joined)
                {
                    setup.Verifying=false;
                    setup.PairingStatus=(verifyError is null?"Satellite joined and verified":"Satellite joined after a lost Bluetooth acknowledgement")+" after "+elapsed+"s: "+setup.Result.State+".";
                    status.Text=setup.PairingStatus;
                    return latest;
                }
                var wanNote=setup.SatelliteWan.Length>0?" Satellite: "+setup.SatelliteWan+".":"";
                var recovery=elapsed>=30 && !setup.SatelliteWanUp && setup.SatelliteWan.Length>0
                    ? " If it does not join, power-cycle the satellite once after this check."
                    : "";
                SetPairingLiveStatus(setup,"Step 3 of 4 - checking controller mesh ("+elapsed+"s). "+setup.Result.State+wanNote+recovery);
            }
            catch(RouterException ex) { SetPairingLiveStatus(setup,"Step 3 of 4 - waiting for controller read ("+elapsed+"s). "+ex.Message); }
            catch(System.Net.Http.HttpRequestException ex) { SetPairingLiveStatus(setup,"Step 3 of 4 - waiting for controller read ("+elapsed+"s). "+ex.Message); }
            var delay=elapsed<30?TimeSpan.FromSeconds(2):TimeSpan.FromSeconds(5);
            await Task.Delay(delay,lifetime.Token);
        }
        setup.Verifying=false;
        var wanSummary=setup.SatelliteWan.Length>0?" Satellite Bluetooth status: "+setup.SatelliteWan+".":"";
        setup.PairingStatus=(verifyError is null
            ?"Pairing writes were acknowledged, but the controller has not reported the satellite as joined after 180 seconds."
            :"The backhaul commit was sent, but its Bluetooth acknowledgement was lost and the controller has not reported the satellite as joined after 180 seconds.")
            +(setup.SatelliteWanUp?" The satellite reports its backhaul/WAN is UP; the controller topology may still be catching up."
                :" If the satellite reports WAN DOWN or the controller logs showed it authenticate and then deauthenticate, power-cycle the satellite once (unplug power about 10 seconds, then plug it back in) and wait 2-3 minutes. Its saved EXTENDER role and backhaul remain configured, and a clean boot starts its extender networking services.")
            +wanSummary
            +" Do not resend the Bluetooth writes blindly; use Check controller mesh again after the power-cycle or check Advanced & recovery."
            +(verifyError is null?"":" Last Bluetooth error: "+verifyError);
        status.Text=setup.PairingStatus;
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
        Shell("Add a mesh node");
        pairingLiveRow=null; pairingLiveLabel=null;
        backAction = async () => { currentPage = Catalog.Pages.First(p => p.Id == "mesh"); ShowRouter(); await Read(); };
        var meshPage = Catalog.Pages.First(p => p.Id == "mesh");

        LinearLayout LiveStatusRow(string initial)
        {
            var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
            row.SetGravity(GravityFlags.CenterVertical);
            row.SetPadding(0, Dp(6), 0, Dp(6));
            var spin = new ProgressBar(this, null, Android.Resource.Attribute.ProgressBarStyleSmall);
            spin.IndeterminateTintList = Android.Content.Res.ColorStateList.ValueOf(Palette.Accent);
            row.AddView(spin, new LinearLayout.LayoutParams(Dp(24), Dp(24)));
            var text = Label(initial, 14, color: Palette.Text);
            text.SetPadding(Dp(6), 0, 0, 0);
            row.AddView(text, new LinearLayout.LayoutParams(0, -2, 1));
            pairingLiveRow = row; pairingLiveLabel = text;
            return row;
        }

        var activeSatellites = setup.Target is { Serial.Length: 0, Mac.Length: 0 } && setup.Inspection is not null
            ? SatelliteJoin.ActiveSatellites(snapshot, controller) : [];
        var joined = setup.Result is { Joined: true };
        var completionReady = setup.Target is not null && setup.Device is not null && joined;
        var manualCompletion = !completionReady && setup.Target is { Serial.Length: 0, Mac.Length: 0 } && setup.Device is not null
            && activeSatellites.Count > 0 && setup.Inspection is { } completionInspection
            && SatelliteBleProtocol.NormalizeRole(completionInspection.Role) == SatelliteBleProtocol.RoleExtender;
        var completionAcknowledged = setup.CompletionSent && setup.CompletionStatus.StartsWith("SETOBCOMPLETE was acknowledged");
        var step1Done = setup.Target is not null && setup.Inspection is not null;
        var step2Done = setup.PairingApplied;
        var step3Done = joined;
        var currentStep = completionAcknowledged ? 5 : (step3Done || manualCompletion) ? 4 : step2Done ? 3 : step1Done ? 2 : 1;
        var target = setup.Target;
        var role = setup.Inspection is { } inspected ? SatelliteBleProtocol.NormalizeRole(inspected.Role) : "";
        var targetLabel = target is null ? "No satellite selected"
            : target.Serial.Length > 0 ? target.ToString()
            : target.Model + " - " + (target.Mac.Length > 0 ? "serial unavailable - " + target.Mac : "Bluetooth identity unavailable");
        var backhaul = setup.Backhaul;
        var backhaulReady = backhaul is not null && backhaul.Name.Length > 0 && backhaul.Enabled;
        var radioCheck = backhaul is null ? null : BackhaulRadioGuard.Assess(backhaul.Radio);
        var radioNeedsAttention = radioCheck is not null && (radioCheck.Risky || !radioCheck.Known);

        // Progress summary: completed steps are green, the current step is bright, future steps are dim.
        var progress = Card("Pairing progress", "Work through the steps in order. Each step unlocks after the previous one succeeds.");
        void StepLine(int n, string title, string detail, bool done, bool current, bool warning = false)
        {
            var color = done ? Palette.Success : current ? (warning ? Palette.Warning : Palette.Text) : warning ? Palette.Warning : Palette.Muted;
            var row = new LinearLayout(this) { Orientation = Orientation.Horizontal };
            row.SetPadding(0, Dp(5), 0, Dp(5));
            var mark = new TextView(this) { Text = done ? "\u2713" : current ? "\u25CF" : "\u25CB", TextSize = 18 };
            mark.SetTextColor(color);
            mark.SetPadding(0, 0, Dp(10), 0);
            row.AddView(mark);
            var line = Label(n + ". " + title + (detail.Length > 0 ? " - " + detail : ""), current ? 16 : 14, current, color: color);
            line.SetPadding(0, 0, 0, 0);
            row.AddView(line, new LinearLayout.LayoutParams(0, -2, 1));
            progress.AddView(row);
        }
        StepLine(1, "Select the new satellite",
            step1Done ? (role == SatelliteBleProtocol.RoleOb ? "OB ready to pair" : role == SatelliteBleProtocol.RoleExtender ? "EXTENDER selected" : "Selected") : "Scan over Bluetooth",
            step1Done, currentStep == 1, warning: setup.Inspection is not null && setup.Target is null);
        var step2Detail = setup.PairingInProgress ? "Sending writes over Bluetooth" : step2Done ? "Writes sent" :
            !step1Done ? "Waiting for step 1" :
            setup.PairingStatus.Length > 0 ? "Previous attempt did not finish" :
            backhaulReady ? (radioNeedsAttention ? "Check controller backhaul radio" : backhaul!.PasswordAvailable ? "Ready - controller backhaul available" : "Needs existing backhaul password") :
            "Check controller backhaul";
        var step2Warning = step1Done && !step2Done && (setup.PairingInProgress || setup.PairingStatus.Length > 0 || !backhaulReady || setup.BackhaulError.Length > 0 || radioNeedsAttention);
        StepLine(2, "Pair over Bluetooth", step2Detail, step2Done, currentStep == 2, warning: step2Warning);
        StepLine(3, "Verify join on controller",
            step3Done ? "Joined and verified" : manualCompletion ? "Check Mesh manually" : setup.Verifying ? (setup.SatelliteWanUp ? "Satellite WAN UP - checking controller" : "Checking satellite and controller") : step2Done ? "Waiting for controller mesh" : "Automatic after pairing",
            step3Done, currentStep == 3, warning: manualCompletion && !step3Done);
        StepLine(4, "Finish onboarding / stop LED",
            completionAcknowledged ? "Onboarding complete" : completionReady || manualCompletion ? "Ready" : "After verified join",
            completionAcknowledged, currentStep == 4);
        progress.AddView(Label("Controller: " + controller.Address + " - " + controller.Serial, 12, color: Palette.Muted));

        async Task InspectAsync()
        {
            var device = await PickBleDevice();
            if (device is null) return;
            try
            {
                await BleConnectAndInspect(device, async inspection =>
                {
                    setup.Device = device; setup.Inspection = inspection; setup.Target = null; setup.Result = null; setup.IdentityError = null;
                    setup.PairingApplied = false; setup.PairingStatus = "";
                    setup.PairingInProgress = false; setup.Verifying = false; setup.LiveStatus = "";
                    setup.SatelliteWanUp = false; setup.SatelliteWan = "";
                    setup.CompletionSent = false; setup.CompletionStatus = "";
                    setup.Backhaul = null; setup.BackhaulError = "";
                    try
                    {
                        if (!inspection.Application.Trim().Equals("maxrouter", StringComparison.OrdinalIgnoreCase))
                            throw new RouterException("The selected unit did not identify itself as maxrouter.");
                        var serial = inspection.Serial.Trim().ToUpperInvariant();
                        var mac = BleSetupProtocol.NormalizeMac(inspection.Mac);
                        SatelliteBleProtocol.ValidateOptionalIdentity(serial, mac);
                        var candidate = new CloudDevice(inspection.Model, serial, mac);
                        if ((serial.Length > 0 && serial == controller.Serial) || mac == controller.Mac)
                            throw new RouterException("That is the connected controller. Select the new satellite instead.");
                        SatelliteBleProtocol.ValidateRole(inspection.Role);
                        setup.Target = candidate;
                        setup.SelectedAt = DateTimeOffset.UtcNow;
                        setup.Baseline = MeshTopology.Parse(snapshot, controller);
                        status.Text = "Checking controller backhaul...";
                        await RefreshBackhaulAsync(setup);
                    }
                    catch (RouterException ex) { setup.IdentityError = ex.Message; }
                    ShowAddNode(snapshot);
                    status.Text = setup.Target is not null ? "Satellite inspected. Review step 2 to pair it." : "Satellite selected, but it cannot be paired yet. Check step 1 and Advanced & recovery for details.";
                });
            }
            finally { ble?.Dispose(); ble = null; }
        }

        // Step 1: choose and inspect the unit over Bluetooth.
        var inspectCard = Card("1 - Select the new satellite", "Power on the new satellite near the phone. It only needs Bluetooth; no satellite Wi-Fi password, LAN reachability or WOBA connection is needed.");
        if (setup.Inspection is null)
        {
            Action(inspectCard, "Find and inspect satellite over Bluetooth", InspectAsync, Tone.Primary);
            if (setup.IdentityError is not null)
                inspectCard.AddView(Label(setup.IdentityError, 14, color: Palette.Warning));
        }
        else
        {
            var reading = setup.Inspection;
            var roleDisplay = role == SatelliteBleProtocol.RoleOb ? "OB" : role == SatelliteBleProtocol.RoleExtender ? "EXTENDER" : (reading.Role.Length > 0 ? reading.Role : "unknown");
            inspectCard.AddView(Label(setup.Target is not null ? "Selected: " + targetLabel : "Selected unit is not ready to pair", 16, true,
                color: setup.Target is not null ? Palette.Text : Palette.Warning));
            inspectCard.AddView(Label("Role: " + roleDisplay + " - Setup state: " + RouterStatus.BluetoothSetup(reading.Setup, "Bluetooth inspection").Value, 14));
            if (setup.IdentityError is not null)
                inspectCard.AddView(Label(setup.IdentityError + " Automatic join verification needs readable serial and WAN MAC; they are not guessed.", 14, color: Palette.Warning));
            if (setup.Target is { Serial.Length: 0, Mac.Length: > 0 } serialless)
                inspectCard.AddView(Label("Serial was unavailable; direct pairing will identify this satellite by WAN MAC " + serialless.Mac + " and verify the join by MAC. If upgrade status is active, wait before pairing.", 14, color: Palette.Warning));
            else if (setup.Target is { Serial.Length: 0, Mac.Length: 0 })
                inspectCard.AddView(Label("Serial and WAN MAC were unavailable. Direct pairing will rely on this Bluetooth selection, the maxrouter application and the OB/EXTENDER role; automatic join verification will compare the mesh before and after pairing.", 14, color: Palette.Warning));
            Action(inspectCard, "Choose a different satellite", InspectAsync, setup.Target is null ? Tone.Primary : Tone.Secondary);
        }

        // Step 2: review and pair. This check must come from the refresh callback before the cards are built.
        EditText? overridePass = null;
        if (setup.Target is not null && !setup.PairingApplied)
        {
            var step2 = Card("2 - Pair the satellite", "Writes the reviewed Bluetooth changes once, then verifies the mesh join on the controller.");
            step2.AddView(Label("Satellite: " + targetLabel, 15, true));
            if (setup.PairingStatus.Length > 0)
                step2.AddView(Label(setup.PairingStatus, 14, color: Palette.Warning));
            if (role == SatelliteBleProtocol.RoleOb)
                step2.AddView(Label("Role OB -> EXTENDER, then the controller's hidden backhaul name and password.", 14));
            else
                step2.AddView(Label("Role EXTENDER is already set. Pairing writes only the controller's hidden backhaul name and password.", 14));
            if (setup.BackhaulError.Length > 0)
                step2.AddView(Label("Controller backhaul check failed: " + setup.BackhaulError, 14, color: Palette.Warning));
            else if (backhaul is null)
                step2.AddView(Label("Controller backhaul has not been read yet.", 14, color: Palette.Warning));
            else if (!backhaulReady)
                step2.AddView(Label("Controller hidden backhaul is not ready (" + (backhaul.Name.Length == 0 ? "name unavailable" : "disabled") + "). Open Advanced & recovery below to inspect or set the controller's backhaul credentials.", 14, color: Palette.Warning));
            else if (!backhaul.PasswordAvailable)
            {
                step2.AddView(Label("Controller backhaul: " + backhaul.Name + ". This firmware masks the stored passphrase; enter it to continue.", 14, color: Palette.Warning));
                overridePass = Input(step2, "Existing controller backhaul password", secret: true);
            }
            else
                step2.AddView(Label("Controller backhaul ready: " + backhaul.Name + " (stored passphrase available).", 14, color: Palette.Success));
            if (backhaul is not null)
            {
                var radio = BackhaulRadioGuard.Assess(backhaul.Radio);
                step2.AddView(Label("Controller backhaul radio: " + radio.Message, 14,
                    color: radio.Risky || !radio.Known ? Palette.Warning : Palette.Success));
            }

            if (setup.BackhaulError.Length > 0 || !backhaulReady)
                Action(step2, "Check controller backhaul again", async () =>
                {
                    status.Text = "Checking controller backhaul...";
                    await RefreshBackhaulAsync(setup);
                    ShowAddNode(snapshot);
                }, Tone.Primary);
            else
            {
                var options = Column();
                options.Visibility = ViewStates.Gone;
                EditText adminUser = null!, adminPass = null!;
                Button? optionsButton = null;
                optionsButton = Action(step2, "Pairing options (optional)", () =>
                {
                    var show = options.Visibility != ViewStates.Visible;
                    options.Visibility = show ? ViewStates.Visible : ViewStates.Gone;
                    if (optionsButton is not null) optionsButton.Text = show ? "Hide pairing options" : "Pairing options (optional)";
                    return Task.CompletedTask;
                });
                step2.AddView(options);
                options.AddView(Label("Optional: set a new local admin login for the satellite. Leave both blank to keep the current login.", 13, color: Palette.Muted));
                adminUser = Input(options, "Satellite admin username");
                adminPass = Input(options, "Satellite admin password (12-64 printable characters)", secret: true);
                if (backhaul!.PasswordAvailable)
                    overridePass = Input(options, "Backhaul password override (only if the controller value is wrong)", secret: true);
                var live2 = LiveStatusRow(setup.LiveStatus);
                live2.Visibility = setup.PairingInProgress ? ViewStates.Visible : ViewStates.Gone;
                step2.AddView(live2);
                Action(step2, role == SatelliteBleProtocol.RoleOb ? "Pair satellite (role + backhaul)" : "Pair satellite (backhaul)", async () =>
                {
                    if (setup.Device is null || setup.Target is null)
                        throw new RouterException("Inspect and identify the new satellite first. Nothing was written.");
                    var selected = setup.Target;
                    var identityless = selected.Serial.Length == 0 && selected.Mac.Length == 0;
                    var selectedLabel = selected.Serial.Length > 0 ? selected.ToString()
                        : selected.Model + " - " + (selected.Mac.Length > 0 ? "serial unavailable - " + selected.Mac : "Bluetooth identity unavailable");
                    var freshBackhaul = BackhaulCredentials.Parse(await client.ReadAsync("WIFI_BH_ALL", lifetime.Token));
                    if (freshBackhaul.Name.Length == 0)
                        throw new RouterException("The controller did not return its hidden backhaul name. Open Advanced & recovery to inspect it and try again. Nothing was written to the satellite.");
                    if (!freshBackhaul.Enabled)
                        throw new RouterException("The controller reports its hidden backhaul disabled. Open Advanced & recovery to check the backhaul credentials first. Nothing was written to the satellite.");
                    var typedPass = overridePass?.Text ?? "";
                    var psk = typedPass.Length > 0 ? typedPass : freshBackhaul.Password;
                    if (psk.Length == 0)
                        throw new RouterException("The controller did not return its hidden backhaul password (it may be masked by this firmware). Enter it in step 2, or open Advanced & recovery and set known backhaul credentials first. Nothing was written to the satellite.");
                    BackhaulCredentials.Validate(freshBackhaul.Name, psk);
                    var adminName = adminUser.Text?.Trim() ?? "";
                    var adminSecret = adminPass.Text ?? "";
                    RouterCredential? admin = null;
                    if (adminName.Length > 0 || adminSecret.Length > 0)
                    {
                        if (adminName.Length == 0 || adminSecret.Length == 0)
                            throw new RouterException("Enter both the optional satellite admin username and password, or leave both blank. Nothing was written to the satellite.");
                        SatelliteBleProtocol.AdminWrites(adminName, adminSecret);
                        admin = new RouterCredential(adminName, adminSecret);
                    }
                    var writes = SatelliteBleProtocol.RoleWrites(role).Count + 8 + (admin is null ? 0 : 10);
                    var roleStep = role == SatelliteBleProtocol.RoleOb ? "1. Set role OB -> EXTENDER.\n" : "";
                    var next = role == SatelliteBleProtocol.RoleOb ? "2. " : "1. ";
                    var freshRadio = BackhaulRadioGuard.Assess(freshBackhaul.Radio);
                    if (!await Confirm("Pair this satellite over Bluetooth?",
                        "Target satellite: " + selectedLabel + "\nController backhaul: " + freshBackhaul.Name + " (hidden)\n" +
                        "Controller backhaul radio: " + freshRadio.Message + "\n" +
                        (freshRadio.WarningNote.Length > 0 ? freshRadio.WarningNote + "\n" : "") + "\n" +
                        roleStep + next + "Write the backhaul SSID and password in 16-character fragments, P14 -> P11; the P11 password write commits and may restart the satellite's Wi-Fi.\n" +
                        (admin is null ? "" : "Also write the optional satellite local admin username/password via SET:1/SET:2.\n") +
                        (identityless ? "Serial and WAN MAC are unavailable; verification will look for one new satellite node with an active backhaul compared with the pre-pairing mesh baseline.\n" : "") +
                        "\n" + writes + " acknowledged write(s) total. The app reconnects, rechecks the satellite application, role, optional identity and active-upgrade status, waits for the satellite configuration service to answer a read-only readiness check, then sends each write once and never retries a lost acknowledgement. No SETOBCOMPLETE is sent during pairing. Keep both units powered; after writing, the app checks the satellite's WAN status read-only on the same Bluetooth link and verifies the controller mesh for up to 180 seconds.", "Pair satellite once")) return;
                    overridePass?.Text = ""; adminPass.Text = "";
                    setup.Backhaul = freshBackhaul;
                    setup.BackhaulError = "";
                    if (identityless)
                    {
                        try { setup.Baseline = MeshTopology.Parse(await client.ReadPageAsync(meshPage, lifetime.Token), client.Record); }
                        catch (RouterException) { setup.Baseline ??= MeshTopology.Parse(snapshot, client.Record); }
                    }
                    else setup.Baseline ??= MeshTopology.Parse(snapshot, client.Record);
                    setup.SatelliteWanUp = false; setup.SatelliteWan = "";
                    setup.Verifying = false; setup.Result = null;
                    setup.PairingInProgress = true;
                    SetPairingLiveStatus(setup, "Step 2 of 4 - connecting to the satellite over Bluetooth. Keep both units powered.");
                    ble?.Dispose();
                    var pairingBle = new BleManager(this);
                    ble = pairingBle;
                    SatelliteBleSession? session = null;
                    string? pairingError = null;
                    var commitUncertain = false;
                    try
                    {
                        await pairingBle.ConnectAsync(setup.Device.Device, lifetime.Token);
                        SetPairingLiveStatus(setup, "Step 2 of 4 - connected. Waiting for the satellite configuration service and sending the reviewed writes...");
                        session = new SatelliteBleSession(pairingBle, selected, role, freshBackhaul.Name, psk, admin, message =>
                        {
                            BleLog.Add(message);
                            var line = message switch
                            {
                                _ when message.Contains("waiting for TR-181", StringComparison.Ordinal) => "Step 2 of 4 - waiting for the satellite configuration service to become ready...",
                                _ when message.StartsWith("satellite role", StringComparison.Ordinal) => "Step 2 of 4 - setting the satellite role to EXTENDER...",
                                _ when message.Contains("backhaul slot ab16", StringComparison.Ordinal) => "Step 2 of 4 - writing the hidden backhaul name over Bluetooth...",
                                _ when message.Contains("backhaul slot ab1a", StringComparison.Ordinal) => "Step 2 of 4 - writing the hidden backhaul password. The final fragment commits and may restart the satellite radio...",
                                _ when message.Contains("commit slot ab17", StringComparison.Ordinal) => "Step 2 of 4 - committing the backhaul credentials...",
                                _ when message.StartsWith("satellite admin", StringComparison.Ordinal) => "Step 2 of 4 - applying the optional satellite admin login...",
                                _ => "Step 2 of 4 - " + message + ".",
                            };
                            SetPairingLiveStatus(setup, line);
                        });
                        await session.PairAsync(lifetime.Token);
                    }
                    catch (RouterException ex) when (session?.BackhaulCommitAttempted == true)
                    {
                        // ab17 commits the backhaul and obagent restarts the radio. The BLE
                        // acknowledgement can be lost or rejected after the write was applied.
                        // Never retry; verify read-only on the satellite and controller instead.
                        commitUncertain = true; pairingError = ex.Message;
                        BleLog.Add("pairing: backhaul commit attempted; acknowledgement lost; verifying controller");
                        setup.PairingStatus = "Backhaul commit was sent, but the Bluetooth acknowledgement was lost or rejected while the satellite radio restarted. No write was retried. Checking the satellite WAN status and controller for the join now. Last Bluetooth result: " + ex.Message;
                        SetPairingLiveStatus(setup, setup.PairingStatus);
                    }
                    catch (Exception ex)
                    {
                        setup.PairingInProgress = false; setup.Verifying = false;
                        setup.PairingApplied = false;
                        setup.PairingStatus = ex is OperationCanceledException
                            ? "Pairing was cancelled before completion. No write was retried; inspect the satellite and controller before trying again."
                            : "Pairing did not finish: " + (ex is RouterException ? ex.Message : "check the satellite and controller before trying again.") + " No write was retried.";
                        BleLog.Add("pairing stopped: " + (ex is RouterException ? ex.Message : ex.GetType().Name));
                        ble?.Dispose(); ble = null;
                        ShowAddNode(snapshot);
                        throw;
                    }
                    setup.PairingInProgress = false;
                    setup.PairingApplied = true;
                    setup.Verifying = true;
                    setup.Result = null;
                    setup.LiveStatus = commitUncertain
                        ? "Step 3 of 4 - backhaul commit sent; checking the satellite WAN status and controller mesh..."
                        : "Step 3 of 4 - writes acknowledged. Checking the satellite WAN status and controller mesh...";
                    adminUser.Text = ""; adminPass.Text = "";
                    ShowAddNode(snapshot);
                    try
                    {
                        var latest = await WaitForSatelliteJoinAsync(snapshot, setup, selected, setup.Baseline,
                            commitUncertain ? "Backhaul commit sent; acknowledgement was lost or rejected. Step 3 of 4 - verifying the join read-only." : null,
                            pairingError, pairingBle);
                        ShowAddNode(latest);
                    }
                    catch (Exception)
                    {
                        setup.Verifying = false; setup.PairingInProgress = false;
                        ShowAddNode(snapshot);
                        throw;
                    }
                    finally
                    {
                        if (ReferenceEquals(ble, pairingBle)) { ble?.Dispose(); ble = null; }
                    }
                }, Tone.Primary);
            }
        }

        // Step 3: verify the controller sees the join. Pairing has already been attempted.
        if (setup.PairingApplied || setup.Result is not null)
        {
            var verify = Card("3 - Verify the satellite joined", "Automatic check of the controller mesh and active backhaul. No more Bluetooth writes are needed for verification.");
            if (setup.Verifying)
            {
                var live3 = LiveStatusRow(setup.LiveStatus.Length > 0 ? setup.LiveStatus : "Step 3 of 4 - waiting for the satellite and the controller...");
                live3.Visibility = ViewStates.Visible;
                verify.AddView(live3);
            }
            if (setup.Result is { } result)
            {
                verify.AddView(Label(result.Joined ? "Joined and verified - " + result.State : "Not verified yet - " + result.State, 17, true,
                    color: result.Joined ? Palette.Success : Palette.Warning));
                verify.AddView(Label(result.Detail, 14));
                if (result.Joined && setup.PairingStatus.Contains("lost", StringComparison.OrdinalIgnoreCase))
                    verify.AddView(Label("The Bluetooth acknowledgement was lost; read-only controller verification confirmed the join.", 14, color: Palette.Muted));
            }
            if (!joined && !setup.Verifying)
            {
                if (setup.PairingStatus.Length > 0)
                    verify.AddView(Label(setup.PairingStatus, 14, color: Palette.Warning));
                if (setup.SatelliteWan.Length > 0)
                    verify.AddView(Label("Satellite Bluetooth check: " + setup.SatelliteWan + (setup.SatelliteWanUp ? " (its backhaul link is up)." : " (its backhaul link has not come up)."), 14, color: setup.SatelliteWanUp ? Palette.Success : Palette.Warning));
                if (manualCompletion)
                    verify.AddView(Label("Serial and WAN MAC are unavailable, so automatic correlation cannot identify the new node. Check Mesh manually; Step 4 allows a guarded manual confirmation only if Mesh shows the selected EXTENDER as an active satellite.", 14, color: Palette.Warning));
                verify.AddView(Label(setup.SatelliteWanUp
                    ? "The satellite reports WAN UP; wait briefly and tap Check controller mesh again while the controller topology catches up. Do not resend Bluetooth pairing writes."
                    : "If the satellite reports WAN DOWN or the controller saw it authenticate and drop, power-cycle the satellite once (unplug it about 10 seconds). Saved role and backhaul remain configured, and a clean boot starts its extender networking services. Do not resend Bluetooth writes blindly.",
                    13, color: Palette.Muted));
                Action(verify, "Check controller mesh again", async () =>
                {
                    status.Text = "Step 3 of 4 - checking controller mesh.";
                    var fresh = await client.ReadPageAsync(meshPage, lifetime.Token);
                    setup.Result = await CheckSatelliteJoinAsync(fresh, setup.Target, setup.Baseline, setup.SelectedAt);
                    ShowAddNode(fresh);
                }, Tone.Primary);
            }
        }

        // Step 4: only available after a verified join (or the guarded identity-less manual path).
        if (completionReady || manualCompletion)
        {
            var finish = Card("4 - Finish onboarding and stop the pairing LED",
                completionReady
                    ? "The join is verified. Complete onboarding to stop the pairing LED and disable the satellite's Bluetooth setup service."
                    : "Serial and WAN MAC are unavailable, so automatic matching is not possible. Confirm Mesh shows the selected EXTENDER as an active satellite before using this guarded step.");
            if (setup.CompletionSent)
            {
                finish.AddView(Label(setup.CompletionStatus, 15, true, color: completionAcknowledged ? Palette.Success : Palette.Warning));
                if (!completionAcknowledged)
                    finish.AddView(Label("No retry was attempted. Re-inspect the satellite or refresh Mesh to confirm whether onboarding completed.", 14, color: Palette.Muted));
            }
            else
            {
                if (manualCompletion)
                    finish.AddView(Label("Mesh reports these active satellite node(s): " + string.Join(", ", activeSatellites.Select(n => n.Name + (n.Address.Length > 0 ? " at " + n.Address : ""))) + ". Confirm the selected Bluetooth unit is one of them.", 14, color: Palette.Warning));
                finish.AddView(Label("Sends SETOBCOMPLETE once over Bluetooth. Stock obagent marks onboarding complete and stops its setup service. Mesh membership, backhaul and Wi-Fi settings stay unchanged; WOBA/onboarding Wi-Fi becomes unavailable afterwards.", 14));
                Action(finish, manualCompletion ? "Finish onboarding (I verified Mesh)" : "Finish onboarding and stop pairing LED", async () =>
                {
                    var device = setup.Device!; var finishTarget = setup.Target!;
                    var label = finishTarget.Serial.Length > 0 ? finishTarget.ToString() : finishTarget.Model + " - " + (finishTarget.Mac.Length > 0 ? "serial unavailable - " + finishTarget.Mac : "Bluetooth identity unavailable");
                    var meshContext = manualCompletion
                        ? "Automatic identity matching is unavailable. Mesh reports these active satellite node(s): " + string.Join(", ", activeSatellites.Select(n => n.Name + (n.Address.Length > 0 ? " at " + n.Address : ""))) + ". Confirm Mesh shows the satellite you selected over Bluetooth.\n\n"
                        : "";
                    if (!await Confirm("Finish satellite onboarding?",
                        "Target: " + label + "\n\n" + meshContext + "Send SETOBCOMPLETE once over Bluetooth. Stock obagent marks onboarding complete, starts its shutdown timer, stops the Bluetooth onboarding service and turns off the pairing LED event. WOBA/onboarding Wi-Fi will be unavailable afterwards. Mesh membership, backhaul and Wi-Fi settings stay unchanged. No retry is attempted.", "Send completion once")) return;
                    ble?.Dispose(); ble = new BleManager(this);
                    SatelliteBleCompletion? completionSession = null;
                    try
                    {
                        status.Text = "Step 4 of 4 - finishing onboarding over Bluetooth.";
                        await ble.ConnectAsync(device.Device, lifetime.Token);
                        completionSession = new SatelliteBleCompletion(ble, finishTarget, message => BleLog.Add(message));
                        await completionSession.CompleteAsync(lifetime.Token);
                        setup.CompletionSent = true;
                        setup.CompletionStatus = "SETOBCOMPLETE was acknowledged. Onboarding is complete; the pairing LED should clear within a few seconds.";
                    }
                    catch (RouterException ex) when (completionSession?.Attempted == true)
                    {
                        setup.CompletionSent = true;
                        setup.CompletionStatus = ex.Message;
                    }
                    finally { ble?.Dispose(); ble = null; }
                    status.Text = setup.CompletionStatus;
                    ShowAddNode(snapshot);
                }, Tone.Primary);
                finish.AddView(Label(manualCompletion
                    ? "Use only when Mesh confirms this selected EXTENDER is joined. SETOBCOMPLETE is never part of pairing writes and must not be sent to force a join."
                    : "SETOBCOMPLETE is never part of pairing writes and must not be sent to force a join.", 12, color: Palette.Muted));
            }
        }

        // Advanced/recovery options are collapsed so the normal sequence stays short and clear.
        var advanced = Card("Advanced & recovery", "Optional controller details, backhaul settings, discovery and diagnostics. Normal pairing only needs steps 1-4 above.");
        var advancedBody = Column();
        advancedBody.Visibility = ViewStates.Gone;
        Button? advancedToggle = null;
        advancedToggle = Action(advanced, "Show advanced & recovery options", () =>
        {
            var show = advancedBody.Visibility != ViewStates.Visible;
            advancedBody.Visibility = show ? ViewStates.Visible : ViewStates.Gone;
            if (advancedToggle is not null) advancedToggle.Text = show ? "Hide advanced & recovery options" : "Show advanced & recovery options";
            return Task.CompletedTask;
        });
        advanced.AddView(advancedBody);
        advancedBody.AddView(Label("Controller status", 17, true));
        StatusRow(advancedBody, "Controller onboarding", RouterStatus.Onboarding(client.OnboardingStatus, "Normal local login"));
        StatusRow(advancedBody, "Controller onboarding service", RouterStatus.BluetoothService(client.BluetoothServiceStatus, "Normal local login"));
        advancedBody.AddView(Label("Controller hidden backhaul", 17, true));
        advancedBody.AddView(Label("Re-publishes the controller's hidden mesh backhaul with a network name and password you choose. Replacing it stops satellites joined with the old key until they are provisioned again, and the backhaul radio restarts briefly. One write is attempted; some firmware masks the passphrase on read-back, so a satellite joining is what confirms the key.", 13, color: Palette.Muted));
        advancedBody.AddView(Label("Backhaul radio compatibility", 15, true));
        if (backhaul is not null)
        {
            var radio = BackhaulRadioGuard.Assess(backhaul.Radio);
            advancedBody.AddView(Label(radio.Message, 14, color: radio.Risky || !radio.Known ? Palette.Warning : Palette.Success));
            if (radio.Risky || !radio.Known)
                advancedBody.AddView(Label("For a 2018 W31, pin Radio.1 / wl0 to manual channel 149, 80 MHz, auto-channel off before pairing. This check is read-only; the app does not change the backhaul radio here.", 13, color: Palette.Muted));
        }
        else advancedBody.AddView(Label("Read the controller backhaul after inspecting a satellite, or use Check controller backhaul now.", 13, color: Palette.Muted));
        var backhaulSsid = Input(advancedBody, "Backhaul network name (1-32 characters)");
        var backhaulPass = Input(advancedBody, "Backhaul password (8-63 characters)", secret: true);
        Action(advancedBody, "Set controller backhaul credentials", async () =>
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
            await RefreshBackhaulAsync(setup);
            ShowAddNode(snapshot);
            await Message("Backhaul credentials", result);
        }, Tone.Danger);
        Action(advancedBody, "Check controller backhaul now", async () =>
        {
            status.Text = "Checking controller backhaul...";
            await RefreshBackhaulAsync(setup);
            ShowAddNode(snapshot);
        });
        advancedBody.AddView(Label("Optional controller discovery", 17, true));
        advancedBody.AddView(Label("Only for the stock WOBA pairing path. Direct Bluetooth pairing above does not use discovery and does not prove a node joined.", 13, color: Palette.Muted));
        var section = Settings.Sections(snapshot).FirstOrDefault(s => s.Container == "AUTO_WOBA");
        if (section is not null)
        {
            advancedBody.AddView(Label("Reported discovery: " + (Catalog.Text(section.Baseline["ENABLE"]) == "1" ? "Enabled" : "Off or unknown"), 14));
            Action(advancedBody, "Open controller discovery for 3 minutes", async () =>
            {
                var fresh = await client.ReadPageAsync(meshPage, lifetime.Token);
                var current = Settings.Sections(fresh).FirstOrDefault(s => s.Container == "AUTO_WOBA")
                    ?? throw new RouterException("The controller did not return its discovery controls. Nothing was changed.");
                var plan = await client.PrepareAsync(current, new() { ["ENABLE"] = "1", ["TIMEOUT"] = "180" }, token: lifetime.Token);
                if (!await Confirm("Open controller discovery?", plan.Preview, "Open discovery once")) return;
                var result = await client.ApplyAsync(plan, lifetime.Token);
                await Message("Controller discovery", result);
                ShowAddNode(await client.ReadPageAsync(meshPage, lifetime.Token));
            });
        }
        else advancedBody.AddView(Label("The controller did not return discovery controls. Refresh its status to see the read result. No pairing command is guessed.", 14));
        if (setup.Device is not null)
        {
            Action(advancedBody, "Read selected satellite state over Bluetooth (read-only)", async () =>
            {
                var device = setup.Device!;
                ble?.Dispose();
                var checkBle = new BleManager(this);
                ble = checkBle;
                try
                {
                    await checkBle.ConnectAsync(device.Device, lifetime.Token);
                    async Task<string> ReadField(string uuid)
                    {
                        try
                        {
                            var bytes = await checkBle.ReadAsync(uuid, lifetime.Token);
                            var text = Encoding.UTF8.GetString(bytes).Trim('\0', ' ', '\r', '\n', '\t');
                            return text.Length > 0 ? text : "(empty)";
                        }
                        catch (RouterException ex) { return "unavailable (" + ex.Message + ")"; }
                    }
                    var role = await ReadField(SatelliteBleProtocol.Mode);
                    var wan = await ReadField(SatelliteBleProtocol.WanStatus);
                    var bh = await ReadField(SatelliteBleProtocol.BackhaulSsidSlots[0]);
                    var firmware = new StringBuilder();
                    foreach (var slot in SatelliteBleProtocol.CurrentVersionSlots)
                    {
                        var part = await ReadField(slot);
                        if (!part.StartsWith("unavailable", StringComparison.Ordinal)) firmware.Append(part.Trim().Equals("(empty)", StringComparison.Ordinal) ? "" : part);
                    }
                    await Message("Selected satellite state (read-only)",
                        "Role: " + role + "\nWAN status: " + wan + "\nCurrent backhaul SSID slot (P11): " + bh +
                        "\nFirmware version: " + (firmware.Length > 0 ? firmware.ToString() : "(not reported)") +
                        "\n\nRead-only standard Bluetooth state checks. No configuration or SETOBCOMPLETE was written.");
                    status.Text = "Read-only satellite state check complete.";
                }
                finally
                {
                    if (ReferenceEquals(ble, checkBle)) { ble?.Dispose(); ble = null; }
                }
            });
        }
        if (setup.Inspection is not null)
            Action(advancedBody, "View Bluetooth diagnostic log", () =>
            {
                ShowReport("Satellite Bluetooth diagnostics", "Serial/MAC values are withheld in this log.", BleLog.Export());
                return Task.CompletedTask;
            });
        Action(advancedBody, "Refresh controller flags, mesh and discovery status", async () =>
        {
            await client.ReconnectAsync(lifetime.Token);
            ShowAddNode(await client.ReadPageAsync(meshPage, lifetime.Token));
        });

        content.AddView(Label("Direct pairing writes only the satellite's role (when it reports OB), the controller's backhaul credentials and any optional local admin login over Bluetooth. It never sends SETOBCOMPLETE during pairing, never uses an ARRIS cloud account and never retries a lost write. SETOBCOMPLETE is a separate step only after a verified join.", 12, color: Palette.Muted));
        Action(content, completionAcknowledged ? "Done - back to mesh" : "Back to mesh", backAction!, completionAcknowledged ? Tone.Primary : Tone.Secondary);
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
