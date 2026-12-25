using Android.Views;
using Android.Widget;
using System.Text.Json.Nodes;

namespace ArrisControl;

public sealed partial class MainActivity
{
    /// <summary>
    /// Background port probe with its own error handling. A connected-but-silent shell now answers
    /// the probe itself, so a closed port and a wedged shell are both reported instead of "checking…".
    /// </summary>
    async Task CheckRootPortAsync(Android.Widget.TextView label, string host)
    {
        try
        {
            var open = await RootAccess.IsRootOpenAsync(host, lifetime.Token);
            if (IsDestroyed) return;
            label.Text = open
                ? "Port " + RootAccess.ShellPort + " is open — root shell available at telnet " + host + ":" + RootAccess.ShellPort
                : "Port " + RootAccess.ShellPort + " is closed or not answering. Tap “Enable root shell” to start it.";
        }
        catch (Exception ex) when (ex is RouterException or OperationCanceledException or System.IO.IOException or System.Net.Sockets.SocketException)
        {
            if (!IsDestroyed) label.Text = "Could not check port " + RootAccess.ShellPort + ": " + ex.Message;
        }
    }

    void ShowRoot(Snapshot snapshot)
    {
        var record = client!.Record;

        // --- Root shell for the selected unit -------------------------------------
        var statusLabel = Label("Checking port " + RootAccess.ShellPort + "…", 13, color: Palette.Muted);
        var shell = Card("Root shell",
            "Starts the diagnostic telnet shell (root, no password) on port " + RootAccess.ShellPort +
            " of the selected unit through the documented WIFI_BH driver command. The backhaul radio is briefly moved to channel 100 during the change and restored automatically. Do not unplug the unit while it runs.");
        shell.AddView(statusLabel);
        // Not routed through Run(): ShowRoot is itself reached from a Run() action, so Run() would
        // return immediately on the busy flag and the probe would never start.
        _ = CheckRootPortAsync(statusLabel, record.Address);
        Action(shell, "Enable root shell", async () =>
        {
            if (!await Confirm("Enable the root shell?",
                    "This sends the fixed driver payload to " + record.Address + ". The backhaul radio is briefly moved to channel 100 and restored afterwards.")) return;
            status.Text = "Sending the root payload…";
            try
            {
                await Task.Run(() => client!.SendRootPayloadAsync(RootAccess.EnablePayload, lifetime.Token));
                statusLabel.Text = "Payload sent. Checking port " + RootAccess.ShellPort + "…";
                var open = await RootAccess.IsRootOpenAsync(record.Address, lifetime.Token);
                statusLabel.Text = open
                    ? "Root shell is up at telnet " + record.Address + ":" + RootAccess.ShellPort + "."
                    : "Payload sent, but port " + RootAccess.ShellPort + " is not open yet. Wait a few seconds and refresh.";
                status.Text = open ? "Root shell enabled." : "Payload sent; shell not open yet.";
                await Message("Root shell", statusLabel.Text);
            }
            catch (Exception ex)
            {
                var detail = ex is RouterException re && re.Code.Length > 0 ? re.Code + " — " + re.Message : ex.Message;
                status.Text = "Root payload failed.";
                statusLabel.Text = "Last attempt failed.";
                await Message("Root shell", detail);
            }
        }, Tone.Primary);
        Action(shell, "Disable root shell", async () =>
        {
            if (!await Confirm("Disable the root shell?",
                    "Removes the firewall rule and stops the shell server on " + record.Address + ".")) return;
            status.Text = "Sending the disable payload…";
            try
            {
                await Task.Run(() => client!.SendRootPayloadAsync(RootAccess.DisablePayload, lifetime.Token));
                statusLabel.Text = "Disable payload sent. Checking port " + RootAccess.ShellPort + "…";
                var open = await RootAccess.IsRootOpenAsync(record.Address, lifetime.Token);
                statusLabel.Text = open ? "Payload sent, but port " + RootAccess.ShellPort + " still answers." : "Root shell is stopped.";
                status.Text = "Disable payload sent.";
                await Message("Root shell", statusLabel.Text);
            }
            catch (Exception ex)
            {
                status.Text = "Disable payload failed.";
                await Message("Root shell", ex is RouterException re && re.Code.Length > 0 ? re.Code + " — " + re.Message : ex.Message);
            }
        }, Tone.Danger);

        // --- SoC temperature for the selected unit --------------------------------
        var tempCard = Card("SoC temperature", "Reads the thermal zones over the root shell. The unit needs port " + RootAccess.ShellPort + " open.");
        var tempOutput = Label("No reading yet.", 13, color: Palette.Muted);
        tempOutput.SetTextIsSelectable(true);
        tempCard.AddView(tempOutput);
        Action(tempCard, "Read temperature", async () =>
        {
            tempOutput.Text = "Reading " + record.Address + "…";
            try
            {
                var zones = await RootAccess.ReadTemperaturesAsync(record.Address, lifetime.Token);
                tempOutput.Text = string.Join("\n", zones.Select(z => z.Item1 + ":  " + z.Item2.ToString("0.0") + " °C"));
                status.Text = "Temperature read.";
            }
            catch (Exception ex)
            {
                tempOutput.Text = ex is RouterException re && re.Code.Length > 0 ? re.Code + " — " + re.Message : ex.Message;
                status.Text = "Temperature read failed.";
            }
        });

        // --- Mesh units ------------------------------------------------------------
        var meshCard = Card("Mesh units",
            "Every unit in the topology reported by the selected router. Mesh actions reuse the saved login of the selected unit; each unit must be reachable on this network.");
        MeshTopology topology;
        try { topology = MeshTopology.Parse(snapshot, record); }
        catch (Exception ex)
        {
            meshCard.AddView(Label("Could not parse the topology: " + ex.Message, 13, color: Palette.Muted));
            return;
        }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in topology.Routers.Where(n => seen.Add(n.Address)))
        {
            var heading = (node.Controller ? "Controller" : "Node") + " · " + node.Name + "\n" + node.Address + " · " + node.Model;
            meshCard.AddView(Label(heading, 13, color: Palette.Muted));
            var nodeRecord = record with { Address = node.Address, Mac = node.Mac };
            if (node.Address != record.Address)
            {
                Action(meshCard, "Root " + node.Name, async () =>
                {
                    if (!await Confirm("Enable the root shell on " + node.Name + "?",
                            "Logs in to " + node.Address + " with the saved credentials and sends the fixed driver payload. The backhaul radio is briefly moved and restored.")) return;
                    status.Text = "Rooting " + node.Name + "…";
                    try
                    {
                        AndroidNetwork.UseLocal(nodeRecord.Address);
                        using var nodeClient = new RouterClient(nodeRecord);
                        await Task.Run(() => nodeClient.SendRootPayloadAsync(RootAccess.EnablePayload, lifetime.Token));
                        var open = await RootAccess.IsRootOpenAsync(node.Address, lifetime.Token);
                        status.Text = open ? node.Name + ": root shell up." : node.Name + ": payload sent, shell not open yet.";
                        await Message("Root shell", status.Text);
                    }
                    catch (Exception ex)
                    {
                        status.Text = node.Name + ": failed.";
                        await Message("Root shell", ex is RouterException re && re.Code.Length > 0 ? re.Code + " — " + re.Message : ex.Message);
                    }
                }, Tone.Secondary);
            }
            Action(meshCard, "Temperature " + node.Name, async () =>
            {
                status.Text = "Reading " + node.Name + "…";
                try
                {
                    var zones = await RootAccess.ReadTemperaturesAsync(node.Address, lifetime.Token);
                    status.Text = node.Name + ": " + string.Join(", ", zones.Select(z => z.Item2.ToString("0.0") + " °C"));
                    await Message("SoC temperature · " + node.Name, status.Text);
                }
                catch (Exception ex)
                {
                    status.Text = node.Name + ": failed.";
                    await Message("SoC temperature", ex is RouterException re && re.Code.Length > 0 ? re.Code + " — " + re.Message : ex.Message);
                }
            }, Tone.Secondary);
        }
        if (topology.Links.Count > 0)
            meshCard.AddView(Label(string.Join("\n", topology.Links.Select(l =>
                l.Parent + " → " + l.Child + " · " + l.Kind + " · down " + l.Down + " / up " + l.Up + " · " + l.Signal)),
                12, color: Palette.Muted));
        content.AddView(Label("Safety note: the driver change moves the backhaul radio and does not survive a reboot. Use the laptop tooling (run55.py / tsh.py) for arbitrary root commands; this page only sends the fixed enable/disable payloads.",
            12, color: Palette.Muted));
    }
}
