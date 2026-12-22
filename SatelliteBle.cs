using System.Text;
using System.Text.RegularExpressions;

namespace ArrisControl;

/// <summary>
/// Direct satellite pairing over the satellite's Bluetooth GATT setup service.
///
/// This mirrors the sequence used by SURFboard Central 4.3.5 when it adds an extender
/// (PairRouterSuccessPresenter / PairRouterSuccessModel): read the role, write EXTENDER
/// when the unit reports OB, then write the controller's hidden backhaul SSID and
/// passphrase in 16-character fragments, highest slot first so the lowest slot commits.
///
/// Firmware contract observed in obagent (stock W31/W30 rootfs):
///  * aa07 DeviceMode: "EXTENDER" persists the extender role; reading returns the mode.
///  * ab13..ab16 = P11..P14 backhaul SSID fragments (written P14 -> P11).
///  * ab17..ab1a = P11..P14 backhaul passphrase fragments (written P14 -> P11).
///  * Writing ab17 (P11 passphrase) commits the backhaul: obagent applies
///    Device.WiFi.SSID.1.SSID / Device.WiFi.AccessPoint.1.Security.KeyPassphrase through
///    CCSP and waits for the radio restart.
///  * ab1c SET:1 / SET:2 plus ab1d..ab20 write the local admin username/password in the
///    same 16-character fragment scheme (optional here).
///
/// SETOBCOMPLETE (aa1a) is deliberately NOT part of this flow: it starts obagent's
/// shutdown/restart timer and is not needed to join a backhaul. Pairing success is
/// verified from the controller's network map and backhaul table instead.
/// </summary>
internal static class SatelliteBleProtocol
{
    public const string RoleOb = "OB";
    public const string RoleExtender = "EXTENDER";

    public static readonly string Mode = BleSetupProtocol.Uuid(0xaa07);
    public static readonly string SetType = BleSetupProtocol.Uuid(0xab1c);

    // P11..P14 slots. BleSetupProtocol.Fragments writes them P14, P13, P12, P11.
    public static readonly string[] BackhaulSsidSlots = Enumerable.Range(0xab13, 4).Select(BleSetupProtocol.Uuid).ToArray();
    public static readonly string[] BackhaulPasswordSlots = Enumerable.Range(0xab17, 4).Select(BleSetupProtocol.Uuid).ToArray();
    public static readonly string[] AdminSlots = Enumerable.Range(0xab1d, 4).Select(BleSetupProtocol.Uuid).ToArray();

    public static readonly HashSet<string> WriteUuids = new(
        new[] { Mode, SetType }
            .Concat(BackhaulSsidSlots).Concat(BackhaulPasswordSlots).Concat(AdminSlots),
        StringComparer.OrdinalIgnoreCase);

    public static bool AllowWrite(string uuid) => WriteUuids.Contains(uuid);

    public static string NormalizeRole(string role) => role.Trim().ToUpperInvariant();

    public static void ValidateRole(string role)
    {
        var normalized = NormalizeRole(role);
        if (normalized is not (RoleOb or RoleExtender))
            throw new RouterException($"This unit reports role '{role}'. Direct Bluetooth pairing only works for a satellite that reports OB (factory setup) or EXTENDER. A MAINAP unit is a router, not a satellite; nothing was written.");
    }

    public static IReadOnlyList<BleSetupWrite> RoleWrites(string observedRole)
    {
        ValidateRole(observedRole);
        return NormalizeRole(observedRole) == RoleOb
            ? [new BleSetupWrite(Mode, RoleExtender)]
            : [];
    }

    /// <summary>
    /// Direct pairing needs a readable WAN MAC to bind writes and verify the join. Some
    /// satellite firmware builds reject aa04 serial reads while in onboarding/upgrading;
    /// the official extender flow does not require the serial before writing, so a missing
    /// serial is allowed when the WAN MAC is valid (MAC becomes the identity).
    /// </summary>
    public static void ValidateOptionalIdentity(string serial, string mac)
    {
        if (serial.Length > 0 && !Regex.IsMatch(serial, "^[A-Z0-9]{12,24}$"))
            throw new RouterException($"The router serial is invalid ({serial.Length} characters received). Reconnect and refresh identity. Nothing was written.");
        if (mac.Length > 0 && !Regex.IsMatch(mac, "^[A-F0-9]{12}$"))
            throw new RouterException($"The WAN MAC is invalid ({mac.Length} characters received). Reconnect and refresh identity. Nothing was written.");
    }

    public static void ValidateIdentity(string serial, string mac)
    {
        if (!Regex.IsMatch(mac, "^[A-F0-9]{12}$"))
            throw new RouterException($"The WAN MAC is missing or invalid ({mac.Length} characters received). Direct pairing requires a readable WAN MAC; reconnect and refresh identity. Nothing was written.");
        ValidateOptionalIdentity(serial, mac);
    }

    /// <summary>
    /// True only when there is evidence of an active firmware download/upgrade. A bare
    /// onboarding state of UPGRADING with a non-active upgrade status (for example
    /// LatestSoftwareInstalled) and no partial progress is a stale flag and may proceed.
    /// </summary>
    public static bool ActiveUpgrade(string state, string upgrade, string download)
    {
        var u = upgrade.Trim().ToUpperInvariant();
        if (u is "INPROCESS" or "IN_PROGRESS" or "IN PROGRESS" or "DOWNLOADING") return true;
        var digits = new string(download.Where(char.IsDigit).ToArray());
        return int.TryParse(digits, out var percent) && percent > 0 && percent < 100;
    }

    public static void ValidateUpgradeState(string state, string upgrade, string download)
    {
        if (ActiveUpgrade(state, upgrade, download))
            throw new RouterException("The satellite reports an active firmware upgrade. Leave it powered and refresh after it finishes. Nothing was written.");
    }

    public static IReadOnlyList<BleSetupWrite> BackhaulWrites(string ssid, string password)
    {
        BackhaulCredentials.Validate(ssid, password);
        return BleSetupProtocol.Fragments(0xab13, ssid)
            .Concat(BleSetupProtocol.Fragments(0xab17, password)).ToArray();
    }

    public static IReadOnlyList<BleSetupWrite> AdminWrites(string username, string password)
    {
        if (username.Length is < 1 or > 64 || password.Length is < 12 or > 64 || (username + password).Any(c => c < 32 || c > 126))
            throw new RouterException("For the optional satellite admin login, use 1-64 printable ASCII characters for the username and 12-64 printable ASCII characters for the password.");
        return new[] { new BleSetupWrite(SetType, "SET:1") }
            .Concat(BleSetupProtocol.Fragments(0xab1d, username))
            .Concat([new BleSetupWrite(SetType, "SET:2")])
            .Concat(BleSetupProtocol.Fragments(0xab1d, password)).ToArray();
    }
}

/// <summary>
/// One confirmed direct-pairing attempt bound to one BLE connection and one satellite
/// identity. Every stage preflights its full writable interface, re-checks identity,
/// role and upgrade state, then sends acknowledged writes in order. A failure or lost
/// acknowledgement permanently stops the attempt; nothing is ever retried.
/// </summary>
internal sealed class SatelliteBleSession(
    IBleSetupWire wire,
    CloudDevice target,
    string observedRole,
    string backhaulSsid,
    string backhaulPassword,
    RouterCredential? admin = null)
{
    int stage;
    int inFlight;
    public bool Faulted { get; private set; }
    public bool RoleAcknowledged { get; private set; }
    public bool BackhaulAcknowledged { get; private set; }
    public bool AdminAcknowledged { get; private set; }

    public static string RoleOf(string observedRole)
    {
        SatelliteBleProtocol.ValidateRole(observedRole);
        return SatelliteBleProtocol.NormalizeRole(observedRole);
    }

    static string Text(byte[] bytes) => Encoding.UTF8.GetString(bytes).Trim('\0', ' ', '\r', '\n', '\t');
    static string Canonical(string uuid, string value) => uuid == BleSetupProtocol.Mac
        ? BleSetupProtocol.NormalizeMac(value) : value.Trim();

    // Firmware may reject aa04/aa05 reads during onboarding/upgrading even though the
    // official extender write flow does not need them. Treat a rejected optional identity
    // read as empty; a target that was identified by MAC/serial still requires exact match.
    async Task<string> TryReadIdentityAsync(string uuid, CancellationToken token)
    {
        try { return Text(await wire.ReadAsync(uuid, token)); }
        catch (RouterException) { return ""; }
    }

    void Enter(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Interlocked.CompareExchange(ref inFlight, 1, 0) != 0) throw new RouterException("Another satellite pairing step is still running.");
    }

    // Reads the nonsecret fields the vendor flow checks before writing. Identity changes,
    // a different application, an unexpected role or an active upgrade all stop the attempt.
    async Task<string> InspectAsync(string expectedRole, CancellationToken token)
    {
        if (!Text(await wire.ReadAsync(BleSetupProtocol.Uuid(0xaa02), token)).Equals("maxrouter", StringComparison.OrdinalIgnoreCase))
            throw new RouterException("The connected unit did not identify itself as maxrouter. Nothing was written.");
        var serial = (await TryReadIdentityAsync(BleSetupProtocol.Serial, token)).ToUpperInvariant();
        var mac = BleSetupProtocol.DecodeMac(Encoding.UTF8.GetBytes(await TryReadIdentityAsync(BleSetupProtocol.Mac, token)));
        SatelliteBleProtocol.ValidateOptionalIdentity(serial, mac);
        if ((target.Mac.Length > 0 && mac != target.Mac) || (target.Serial.Length > 0 && serial != target.Serial))
            throw new RouterException("The connected satellite identity changed. Nothing was written in this step. Inspect the unit again.");
        var state = await TryReadIdentityAsync(BleSetupProtocol.State, token);
        var upgrade = await TryReadIdentityAsync(BleSetupProtocol.Uuid(0xaa13), token);
        var download = await TryReadIdentityAsync(BleSetupProtocol.Uuid(0xaa12), token);
        SatelliteBleProtocol.ValidateUpgradeState(state, upgrade, download);
        var mode = Text(await wire.ReadAsync(SatelliteBleProtocol.Mode, token));
        SatelliteBleProtocol.ValidateRole(mode);
        if (mode.ToUpperInvariant() != expectedRole)
            throw new RouterException($"The satellite role changed from {expectedRole} to '{mode}' after inspection. Nothing was written in this step. Inspect it again.");
        return mode;
    }

    void RequireWritable(IEnumerable<string> uuids)
    {
        if (uuids.Any(uuid => !wire.CanWrite(uuid)))
            throw new RouterException("The satellite does not expose the complete writable Bluetooth setup interface for this step. Nothing was written in this step.");
    }

    static RouterException Uncertain(int attempted) =>
        new($"Direct satellite pairing stopped after sending {attempted} write(s) in this step. The last write may have applied. No writes were retried and pairing success is unknown. Keep the satellite powered, inspect it again, and verify the controller's mesh view before any further write.");

    /// <summary>Stage 1: switch an OB unit to EXTENDER and confirm the role by reading it back. An EXTENDER unit needs no write.</summary>
    public async Task WriteRoleAsync(CancellationToken token)
    {
        Enter(token);
        var attempted = 0;
        try
        {
            var role = RoleOf(observedRole);
            if (stage != 0) throw new RouterException("This satellite pairing step is locked. Inspect the satellite again before another attempt.");
            if (Faulted) throw new RouterException("This satellite pairing attempt is locked. Inspect the satellite again.");
            if (role == SatelliteBleProtocol.RoleExtender) { stage = 1; RoleAcknowledged = true; return; }
            var writes = SatelliteBleProtocol.RoleWrites(role);
            RequireWritable(writes.Select(w => w.Uuid));
            await InspectAsync(role, token);
            token.ThrowIfCancellationRequested();
            foreach (var write in writes)
            {
                token.ThrowIfCancellationRequested();
                var bytes = Encoding.UTF8.GetBytes(write.Value);
                try { attempted++; await wire.WriteAsync(write.Uuid, bytes, token); }
                finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes); }
            }
            string confirmed;
            try { confirmed = Text(await wire.ReadAsync(SatelliteBleProtocol.Mode, token)); }
            catch (Exception ex) when (ex is RouterException or OperationCanceledException)
            {
                throw new RouterException("The EXTENDER role write was acknowledged, but the role read-back failed. No backhaul writes were sent. Inspect the satellite again.");
            }
            if (confirmed.ToUpperInvariant() != SatelliteBleProtocol.RoleExtender)
                throw new RouterException($"The EXTENDER role write was acknowledged, but read-back reported '{confirmed}'. No backhaul writes were sent. Inspect the satellite again.");
            RoleAcknowledged = true; stage = 1;
        }
        catch (RouterException) { if (attempted > 0) Faulted = true; throw; }
        catch
        {
            Faulted = true;
            if (attempted > 0) throw Uncertain(attempted);
            throw;
        }
        finally { Volatile.Write(ref inFlight, 0); }
    }

    /// <summary>Stage 2: write the controller's backhaul credentials in 16-character fragments (P14 -> P11), committing on P11's passphrase.</summary>
    public async Task WriteBackhaulAsync(CancellationToken token)
    {
        Enter(token);
        var attempted = 0;
        try
        {
            if (Faulted || stage != 1) throw new RouterException("This satellite pairing step is locked. Reconnect, inspect the satellite again, then pair it once more.");
            var writes = SatelliteBleProtocol.BackhaulWrites(backhaulSsid, backhaulPassword);
            RequireWritable(writes.Select(w => w.Uuid));
            var role = RoleOf(observedRole);
            if (role == SatelliteBleProtocol.RoleOb)
            {
                // If the unit was switched to EXTENDER by this session, InspectAsync should see EXTENDER now.
                role = SatelliteBleProtocol.RoleExtender;
            }
            await InspectAsync(role, token);
            token.ThrowIfCancellationRequested();
            foreach (var write in writes)
            {
                token.ThrowIfCancellationRequested();
                var bytes = Encoding.UTF8.GetBytes(write.Value);
                try { attempted++; await wire.WriteAsync(write.Uuid, bytes, token); }
                finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes); }
            }
            BackhaulAcknowledged = true; stage = 2;
        }
        catch (RouterException) { if (attempted > 0) Faulted = true; throw; }
        catch
        {
            Faulted = true;
            if (attempted > 0) throw Uncertain(attempted);
            throw;
        }
        finally { Volatile.Write(ref inFlight, 0); }
    }

    /// <summary>Stage 3 (optional): set the satellite's local admin login via SET:1/SET:2 and slots P14 -> P11.</summary>
    public async Task WriteAdminAsync(CancellationToken token)
    {
        Enter(token);
        var attempted = 0;
        try
        {
            if (Faulted || stage != 2 || admin is null) throw new RouterException("This satellite pairing step is locked. Reconnect and inspect the satellite again.");
            var writes = SatelliteBleProtocol.AdminWrites(admin.UserName, admin.Password);
            RequireWritable(writes.Select(w => w.Uuid));
            await InspectAsync(SatelliteBleProtocol.RoleExtender, token);
            token.ThrowIfCancellationRequested();
            foreach (var write in writes)
            {
                token.ThrowIfCancellationRequested();
                var bytes = Encoding.UTF8.GetBytes(write.Value);
                try { attempted++; await wire.WriteAsync(write.Uuid, bytes, token); }
                finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes); }
            }
            AdminAcknowledged = true; stage = 3;
        }
        catch (RouterException) { if (attempted > 0) Faulted = true; throw; }
        catch
        {
            Faulted = true;
            if (attempted > 0) throw Uncertain(attempted);
            throw;
        }
        finally { Volatile.Write(ref inFlight, 0); }
    }

    /// <summary>Runs the full confirmed pairing sequence. Preflights the complete writable interface before the first write.</summary>
    public async Task PairAsync(CancellationToken token)
    {
        var needed = SatelliteBleProtocol.RoleWrites(observedRole).Select(w => w.Uuid)
            .Concat(SatelliteBleProtocol.BackhaulWrites(backhaulSsid, backhaulPassword).Select(w => w.Uuid));
        if (admin is not null) needed = needed.Concat(SatelliteBleProtocol.AdminWrites(admin.UserName, admin.Password).Select(w => w.Uuid));
        if (needed.Any(uuid => !wire.CanWrite(uuid)))
            throw new RouterException("The satellite does not expose the complete writable Bluetooth setup interface for pairing. Nothing was written.");
        await WriteRoleAsync(token);
        await WriteBackhaulAsync(token);
        if (admin is not null) await WriteAdminAsync(token);
    }
}
