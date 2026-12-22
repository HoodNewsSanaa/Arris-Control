using System.Text.Json.Nodes;

namespace ArrisControl;

internal sealed record SatelliteJoinResult(bool Joined, string State, string Detail);
internal static class SatelliteJoin
{
    static string Value(JsonObject? node, params string[] names)
    {
        foreach (var name in names) if (node?[name] is JsonValue value) return Catalog.Text(value);
        return "";
    }
    public static SatelliteJoinResult Verify(Snapshot snapshot, CredentialRecord controller, CloudDevice target, DateTimeOffset selectedAt)
    {
        SatelliteBleProtocol.ValidateIdentity(target.Serial, target.Mac);
        var hasSerial = target.Serial.Length > 0;
        if ((hasSerial && target.Serial == controller.Serial) || target.Mac == controller.Mac)
            return new(false, "Select a satellite", "The selected Bluetooth unit is the connected controller.");
        if (snapshot.Time < selectedAt) return new(false, "Waiting for a fresh read", "This mesh snapshot predates satellite selection.");
        foreach (var key in new[] { "NETWORKMAP_ALL", "LINKSPEEDBH_ALL" })
            if (!snapshot.Reads.Any(r => r.Key == key && r.Readable))
                return new(false, "Join unverified", key + ": " + (snapshot.Reads.FirstOrDefault(r => r.Key == key)?.Status ?? "not read"));
        var list = snapshot.Data.GetValueOrDefault("AUTO_WOBA_SAT_STATUS_ALL")?["AUTO_WOBA_SAT_STATUS"]?["SAT_LIST"] as JsonArray;
        var candidates = list?.OfType<JsonObject>().Where(row => (hasSerial && Value(row, "MAX_SERIAL_NO") == target.Serial) || MeshTopology.Mac(Value(row, "MAX_WAN_MAC")) == target.Mac).ToArray() ?? [];
        if (candidates.Length > 1 || candidates.Any(row => (hasSerial && Value(row, "MAX_SERIAL_NO") != target.Serial) || MeshTopology.Mac(Value(row, "MAX_WAN_MAC")) != target.Mac))
            return new(false, "Identity conflict", "The controller's satellite identities are ambiguous or disagree with the selected Bluetooth unit.");
        var backhaulMac = candidates.Length == 1 ? MeshTopology.Mac(Value(candidates[0], "MAX_WiFi_MAC_BH")) : "";
        var tree = snapshot.Data.GetValueOrDefault("NETWORKMAP_ALL")?["HNC"] as JsonObject;
        var root = tree?["data"] as JsonObject ?? tree;
        var rootMatches = Value(root, "serialNum", "serialNumber") == controller.Serial ||
            MeshTopology.Mac(Value(root, "WANMACAddr", "MACAddr", "macAddress", "wanMac", "mac")) == controller.Mac;
        var visited = 0;
        bool InTopology(JsonObject node, int depth, bool isRoot = false)
        {
            if (depth > 16 || ++visited > 512) return false;
            var data = node["data"] as JsonObject ?? node;
            var kind = Value(data, "deviceType").ToLowerInvariant();
            var serial = Value(data, "serialNum", "serialNumber");
            var mac = MeshTopology.Mac(Value(data, "WANMACAddr", "MACAddr", "macAddress", "wanMac", "mac"));
            var macMatch = mac.Length > 0 && (mac == target.Mac || mac == backhaulMac);
            var match = hasSerial
                ? (serial == target.Serial && (mac.Length == 0 || mac == target.Mac || mac == backhaulMac)) ||
                  (serial.Length == 0 && candidates.Length == 1 && macMatch)
                : macMatch;
            if (!isRoot && kind is ("router" or "extender" or "satellite" or "hne" or "hnc") && match) return true;
            return node["children"] is JsonArray children && children.OfType<JsonObject>().Take(256).Any(child => InTopology(child, depth + 1));
        }
        var joinedTopology = rootMatches && tree is not null && InTopology(tree, 0, true);
        var mesh = MeshTopology.Parse(snapshot, controller);
        var matches = mesh.Routers.Where(n => n.Mac == target.Mac && (!hasSerial || n.Id == target.Serial)).ToArray();
        var active = matches.Length == 1 && mesh.Links.Any(l => l.Child == matches[0].Id && l.Source.StartsWith("LINKSPEEDBH_ALL", StringComparison.Ordinal));
        if (joinedTopology && active) return new(true, "Joined · active backhaul verified", "The selected satellite appears behind this controller in the network map and has a matching active backhaul association.");
        if (joinedTopology) return new(false, "In topology · backhaul unverified", "The selected satellite is in the network map, but no matching active wireless backhaul was reported. A wired link needs separate status evidence.");
        if (active) return new(false, "Backhaul seen · topology unverified", "An active association was reported, but the selected satellite's joined topology was not confirmed.");
        return new(false, "Waiting for the selected satellite", "A discovery-table entry or role assignment alone does not prove the satellite joined.");
    }

    static HashSet<string> NodeMacs(MeshRouter node) => new[] { node.Mac, node.BackhaulMac }
        .Concat(node.ReportedMacs ?? []).Select(MeshTopology.Mac).Where(m => m.Length > 0).ToHashSet();

    static bool SameNode(MeshRouter a, MeshRouter b) =>
        (a.Id.Length > 0 && a.Id == b.Id) || NodeMacs(a).Overlaps(NodeMacs(b));

    /// <summary>
    /// Join verification for a satellite whose serial and WAN MAC reads were both rejected.
    /// It cannot be correlated by identity, so it is accepted only when exactly one new
    /// non-controller router appears in NETWORKMAP_ALL compared with the pre-pairing mesh
    /// baseline and LINKSPEEDBH_ALL reports an active association for that same node. A
    /// discovery-table entry alone, an inactive link, a client node or multiple new nodes
    /// never count as joined.
    /// </summary>
    public static SatelliteJoinResult VerifyNewNode(MeshTopology baseline, Snapshot snapshot, CredentialRecord controller, DateTimeOffset selectedAt)
    {
        if (snapshot.Time < selectedAt) return new(false, "Waiting for a fresh read", "This mesh snapshot predates satellite selection.");
        foreach (var key in new[] { "NETWORKMAP_ALL", "LINKSPEEDBH_ALL" })
            if (!snapshot.Reads.Any(r => r.Key == key && r.Readable))
                return new(false, "Join unverified", key + ": " + (snapshot.Reads.FirstOrDefault(r => r.Key == key)?.Status ?? "not read"));
        var after = MeshTopology.Parse(snapshot, controller);
        var existing = baseline.Routers.Where(n => !n.Controller).ToArray();
        var added = after.Routers.Where(n => !n.Controller && !existing.Any(b => SameNode(b, n))).ToArray();
        if (added.Length == 0)
            return new(false, "Waiting for a new satellite node", "No new non-controller node has appeared compared with the pre-pairing mesh baseline. A discovery-table entry alone is not accepted.");
        if (added.Length > 1)
            return new(false, "Multiple new nodes - check Mesh manually", "More than one new non-controller node appeared after pairing; automatic verification will not guess which one is this satellite.");
        var node = added[0];
        var active = after.Links.Any(l => l.Parent == controller.Serial && l.Child == node.Id && l.Source.StartsWith("LINKSPEEDBH_ALL", StringComparison.Ordinal));
        var label = (node.Name.Length > 0 ? node.Name : "new node") + (node.Address.Length > 0 ? " at " + node.Address : "");
        if (node.InTopology && active)
            return new(true, "Joined - new satellite verified", "The controller reported one new satellite node (" + label + ") in the network map with a matching active backhaul association. Identity was not available over Bluetooth, so this result is based on the before/after topology difference.");
        if (node.InTopology)
            return new(false, "New node in topology - backhaul unverified", "The controller network map contains the new node (" + label + "), but no matching active wireless backhaul was reported.");
        if (active)
            return new(false, "Backhaul seen - topology unverified", "An active backhaul association appeared for the new node, but the joined topology entry was not confirmed.");
        return new(false, "New node found - verification incomplete", "A new node appeared in the controller data, but neither the topology entry nor an active backhaul association was confirmed. A discovery-table entry alone is not proof of joining.");
    }

    /// <summary>
    /// Mesh satellites that currently appear as topology routers with an active wireless
    /// backhaul. Used only to show explicit manual verification context for a satellite
    /// whose identity reads were unavailable (the app cannot correlate it automatically).
    /// </summary>
    public static IReadOnlyList<MeshRouter> ActiveSatellites(Snapshot snapshot, CredentialRecord controller)
    {
        var mesh = MeshTopology.Parse(snapshot, controller);
        return mesh.Routers.Where(n => !n.Controller && n.InTopology &&
            mesh.Links.Any(l => l.Parent == controller.Serial && l.Child == n.Id && l.Source.StartsWith("LINKSPEEDBH_ALL", StringComparison.Ordinal))).ToArray();
    }
}
