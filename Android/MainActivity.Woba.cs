using Android.Widget;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ArrisControl;
public sealed partial class MainActivity
{
    WobaSession? managementWoba;
    RouterApiEndpoint? managementWobaEndpoint;
    WobaSession ManagementWoba(RouterApiEndpoint endpoint)
    {
        if(managementWoba is null || managementWobaEndpoint!=endpoint)
        {
            managementWoba?.Dispose();
            managementWoba=new WobaSession(endpoint){Progress=m=>status.Text=m};
            managementWobaEndpoint=endpoint;
        }
        return managementWoba;
    }
    void ShowWobaStart(string? selectedAddress=null)
    {
        ble?.Dispose();ble=null;
        var previous=selectedAddress??address?.Text?.Trim()??"192.168.7.1";
        client?.Dispose();client=null;acquired=null;
        Shell("WOBA local setup");backAction=BackToStart;
        var intro=Card("WOBA access and settings","Keep WOBA active while using the full local settings interface. Inspect the router, then reuse a saved admin login or establish one through WOBA. Settings use that local login; no ARRIS account or onboarding completion is required.");
        var target=Input(intro,"Router IPv4 address",previous);
        CheckScanNetwork();
        var knownNetwork=AndroidNetwork.ConnectionKey;
        var knownPins=new Dictionary<string,string>(scannedPins,StringComparer.Ordinal);
        Action(intro,"Find routers on this Wi-Fi",async()=>
        {
            AndroidNetwork.UseLocal();knownNetwork=AndroidNetwork.ConnectionKey;
            var results=await RouterDiscovery.DiscoverApisAsync(AndroidNetwork.Candidates(),null,lifetime.Token);
            if(knownNetwork!=AndroidNetwork.ConnectionKey)throw new RouterException("Wi-Fi changed during discovery. Search again on the current network.");
            if(results.Count==0)throw new RouterException("No local admin API answered. A factory-reset unit may need Bluetooth bring-up first.");
            var choice=await Choose("Select your router",results.Select(r=>r.Address+" · key "+r.Fingerprint).ToArray());
            if(choice<0)return;target.Text=results[choice].Address;knownPins[results[choice].Address]=results[choice].Pin;
        });
        Action(intro,"Inspect WOBA access (no settings changes)",async()=>
        {
            AndroidNetwork.UseLocal();
            if(knownNetwork!=AndroidNetwork.ConnectionKey){knownPins.Clear();knownNetwork=AndroidNetwork.ConnectionKey;}
            var endpoint=await RouterDiscovery.ProbeApiAsync(target.Text?.Trim()??"",lifetime.Token)??throw new RouterException("The local ARRIS API did not answer with a valid device certificate. Check Wi-Fi and Bluetooth bring-up.");
            if(knownPins.TryGetValue(endpoint.Address,out var expectedPin) && endpoint.Pin!=expectedPin)throw new RouterException("The certificate key changed since discovery. No WOBA login was sent.");
            knownPins[endpoint.Address]=endpoint.Pin;
            var session=ManagementWoba(endpoint);
            var inspection=await session.InspectAsync(lifetime.Token);
            ShowWobaInspection(endpoint,inspection);
        },Tone.Primary);
        Action(content,"Bluetooth bring-up / inspection",BleScanAndPick);
        Action(content,"Back to connections",BackToStart);
    }
    void ShowWobaInspection(RouterApiEndpoint endpoint,WobaInspection inspection)
    {
        Shell("WOBA inspection");backAction=()=>{ShowWobaStart();return Task.CompletedTask;};
        var identity=Card("Selected router",inspection.Device.ToString(),chipText:inspection.Incomplete?"Onboarding incomplete":"State unverified");
        identity.AddView(Label("Local address: "+inspection.Address+"\nRole: "+inspection.Role+"\nFirmware: "+inspection.Firmware+"\nCertificate key: "+endpoint.Fingerprint,14));
        ShowWobaStatus(inspection);
        var management=Card("Manage settings · keep WOBA active","All normal settings, including Wi-Fi, DFS, band steering and mesh tools, remain available while onboarding is incomplete. WOBA's own API exposes fewer settings; the app uses a remembered local admin login for the full interface.");
        Action(management,"Manage settings — keep WOBA active",async()=>
        {
            var matches=LocalAdminAccess.MatchSaved(CredentialStore.Find(),[endpoint])
                .Where(m=>m.Record.Serial==inspection.Device.Serial).ToList();
            if(matches.Count==1){await Connect(matches[0].Record,endpoint.Address);return;}
            var session=ManagementWoba(endpoint);
            var credential=new RouterCredential("admin",GeneratePassword());
            var plan=session.Prepare(inspection,credential);
            if(!await Confirm("Enable full local settings?",plan.Preview+"\n\nThe app generates and remembers the new password. WOBA and onboarding stay active. No completion command is sent.","Set and remember admin login"))return;
            string? pending=null;
            try
            {
                await session.ApplyAsync(plan,draft=>pending=OfflineSetupStore.Save(draft),lifetime.Token);
                var draft=OfflineSetupStore.Load(pending!);
                ShowOfflineVerification(pending!,draft);
                await VerifyOfflineDraft(pending!,draft,draft.Address,draft.Credential.CertificatePin);
            }
            catch(Exception ex) when(ex is RouterException or System.Net.Http.HttpRequestException or OperationCanceledException or IOException)
            {
                if(pending is not null && File.Exists(pending))ShowOfflineVerification(pending,OfflineSetupStore.Load(pending));
                throw;
            }
        },Tone.Primary);
        var diagnostics=Card("Onboarding diagnostics","Identity, role, WAN, update progress and supported setup fields. Passwords, physical-access hashes and cloud configuration are excluded.");
        var fields=inspection.Data.SelectMany(kv=>Catalog.Flatten(kv.Value,kv.Key)).ToArray();
        var text=Label(string.Join("\n\n",fields.Select(f=>f.Field+"\n"+f.Value)),13);text.SetTextIsSelectable(true);diagnostics.AddView(text);
        var unavailable=inspection.Reads.Where(r=>!r.Readable).Select(r=>r.Key+": "+r.Status).ToArray();
        if(unavailable.Length>0)diagnostics.AddView(Label("Unavailable reads\n"+string.Join("\n",unavailable),12));
        Action(diagnostics,"Copy redacted WOBA report",()=>
        {
            var report=WobaProtocol.Report(inspection);
            ((Android.Content.ClipboardManager)GetSystemService(ClipboardService)!).PrimaryClip=Android.Content.ClipData.NewPlainText("WOBA diagnostics",report);
            status.Text="Redacted onboarding report copied.";return Task.CompletedTask;
        });
        string? blocked=null;try{WobaSession.CheckWritable(inspection);}catch(RouterException ex){blocked=ex.Message;}
        if(blocked is not null)content.AddView(Label("Local admin setup unavailable: "+blocked,14));
        else
        {
            var form=Card("Establish a local admin login","This replaces the local admin credential. It leaves Wi-Fi credentials and mesh membership alone. Review the target before applying.");
            var user=Input(form,"New local username","admin");
            var pass=Input(form,"New local admin password (12–64 characters)",secret:true);
            var again=Input(form,"Confirm the new password",secret:true);
            Action(form,"Review local admin setup",async()=>
            {
                if(pass.Text!=again.Text)throw new RouterException("The new passwords do not match.");
                var credential=new RouterCredential(user.Text?.Trim()??"",pass.Text??"");
                var session=ManagementWoba(endpoint);
                var plan=session.Prepare(inspection,credential);
                if(!await Confirm("Set this router's local admin credential?",plan.Preview,"Set admin credential once"))return;
                string? pending=null;
                try
                {
                    await session.ApplyAsync(plan,draft=>pending=OfflineSetupStore.Save(draft),lifetime.Token);
                    pass.Text="";again.Text="";
                    var saved=OfflineSetupStore.Load(pending!);
                    ShowOfflineVerification(pending!,saved);
                    await VerifyOfflineDraft(pending!,saved,saved.Address,saved.Credential.CertificatePin);
                }
                catch(Exception ex) when(ex is RouterException or System.Net.Http.HttpRequestException or OperationCanceledException or IOException)
                {
                    pass.Text="";again.Text="";
                    if(pending is not null && File.Exists(pending))
                    {
                        ShowOfflineVerification(pending,OfflineSetupStore.Load(pending));
                        status.Text=ex is RouterException?ex.Message:"Admin setup/verification is unconfirmed. The pending recovery login was retained. Verify it before repeating setup.";
                    }
                    else throw;
                }
            },Tone.Primary);
        }
        if (inspection.Role is "EXTENDER" or "ONBOARDING")
        {
            var pairing=Card("Use this unit as a mesh satellite","Configures this unit with the controller's backhaul network, a local admin login and the EXTENDER role through the firmware's own OB_SAT_CONFIGURATION write. The backhaul name and password here must match what the controller broadcasts; check the controller's backhaul settings first.");
            var ssid=Input(pairing,"Controller backhaul network name");
            var psk=Input(pairing,"Controller backhaul password",secret:true);
            var satelliteUser=Input(pairing,"Satellite local admin username","admin");
            var satellitePass=Input(pairing,"Satellite local admin password (12–64 characters)",secret:true);
            Action(pairing,"Configure this unit as a satellite",async()=>
            {
                var config=new SatelliteConfig(ssid.Text?.Trim()??"",psk.Text??"",satelliteUser.Text?.Trim()??"",satellitePass.Text??"");
                SatelliteProvisioning.Validate(config);
                if(!await Confirm("Configure this unit as a satellite?",
                    "Unit: "+inspection.Device+"\nRole now: "+inspection.Role+"\nFirmware: "+inspection.Firmware+
                    "\n\nThis writes the controller's backhaul credentials and a new local admin login, then switches this unit to EXTENDER and restarts its Wi-Fi. One write is attempted; the reply may be FAILURE even on success, so verify the unit afterwards.","Configure once")) return;
                var result=await ManagementWoba(endpoint).ConfigureSatelliteAsync(config,lifetime.Token);
                satellitePass.Text="";psk.Text="";
                status.Text=result.State==SatelliteApplyState.Accepted?"Satellite configuration accepted.":"Satellite configuration unverified — check the unit's role.";
                await Message("Satellite configuration",result.Detail+"\n\nReported status: "+result.Status);
            },Tone.Primary);
            pairing.AddView(Label("After configuring, refresh the inspection: a working satellite reports role EXTENDER and then appears in the controller's mesh view with an active backhaul. The controller's automatic-onboarding window is not required for this write.",12,color:Palette.Muted));
        }
        AddWobaCompletion(endpoint,inspection);
        Action(content,"Refresh WOBA inspection",async()=>
        {
            var session=ManagementWoba(endpoint);ShowWobaInspection(endpoint,await session.InspectAsync(lifetime.Token));
        });
        Action(content,"Back to connections",BackToStart);
    }
}
