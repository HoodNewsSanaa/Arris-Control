using System.Text;

namespace ArrisControl;

/// <summary>
/// Offline fixtures for direct satellite pairing over Bluetooth. No radio, router or
/// controller is contacted. The fake wire mirrors the obagent role/backhaul behavior:
/// writing aa07=EXTENDER changes the reported mode and writing ab17 commits the backhaul.
/// </summary>
internal static class SatelliteBleSelfTests
{
    static readonly CloudDevice Target = new("W31", "SATELLITE001", "001122334466");
    const string Ssid = "ARRISBH-B4013DF9C00AE781";
    const string Psk = "3F23B135F4E20E85";
    static readonly RouterCredential Admin = new("localadmin", "Fictional-Admin-42!");

    static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    static void Refuse(Action action, string message)
    {
        try { action(); } catch (RouterException) { return; }
        throw new InvalidOperationException(message);
    }
    static async Task RefuseAsync(Func<Task> action, string message)
    {
        try { await action(); } catch (Exception ex) when (ex is RouterException or OperationCanceledException) { return; }
        throw new InvalidOperationException(message);
    }

    sealed class FakeWire : IBleSetupWire
    {
        public string AppName = "maxrouter", Serial = Target.Serial, Mac = Target.Mac;
        public string State = "PAIRING", Upgrade = "LatestSoftwareInstalled", Download = "", Mode = "OB";
        public string Wan = "DOWN";
        public int ProbeRejections;
        public int ProbeAttempts;
        public int BackhaulWriteProbeAttempts = -1;
        public readonly HashSet<string> Missing = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> RejectedReads = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<BleSetupWrite> Writes = new();
        public readonly List<string> Reads = new();
        public int FailWrite;
        public bool AcknowledgeRoleWithoutChangingMode;
        public bool CanWrite(string uuid) => !Missing.Contains(uuid);
        public Task<byte[]> ReadAsync(string uuid, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Reads.Add(uuid);
            if (RejectedReads.Contains(uuid)) throw new RouterException("simulated read rejected");
            if (uuid == SatelliteBleProtocol.BackhaulSsidSlots[0])
            {
                ProbeAttempts++;
                if (ProbeRejections > 0) { ProbeRejections--; throw new RouterException("simulated TR-181 not ready"); }
                return Task.FromResult(Encoding.UTF8.GetBytes(Ssid));
            }
            if (uuid == SatelliteBleProtocol.WanStatus) return Task.FromResult(Encoding.UTF8.GetBytes(Wan));
            var text = uuid switch
            {
                _ when uuid == BleSetupProtocol.Uuid(0xaa02) => AppName,
                _ when uuid == BleSetupProtocol.Serial => Serial,
                _ when uuid == BleSetupProtocol.Mac => Mac,
                _ when uuid == BleSetupProtocol.State => State,
                _ when uuid == BleSetupProtocol.Uuid(0xaa13) => Upgrade,
                _ when uuid == BleSetupProtocol.Uuid(0xaa12) => Download,
                _ when uuid == SatelliteBleProtocol.Mode => Mode,
                _ => throw new RouterException("Unexpected read " + uuid),
            };
            return Task.FromResult(Encoding.UTF8.GetBytes(text));
        }
        public Task WriteAsync(string uuid, byte[] value, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var text = Encoding.UTF8.GetString(value);
            Writes.Add(new BleSetupWrite(uuid, text));
            if (uuid == BleSetupProtocol.Uuid(0xab16) && BackhaulWriteProbeAttempts < 0)
                BackhaulWriteProbeAttempts = ProbeAttempts;
            if (FailWrite != 0 && Writes.Count == FailWrite) throw new RouterException("simulated lost acknowledgement");
            if (uuid == SatelliteBleProtocol.Mode && text == SatelliteBleProtocol.RoleExtender && !AcknowledgeRoleWithoutChangingMode)
                Mode = SatelliteBleProtocol.RoleExtender;
            return Task.CompletedTask;
        }
    }

    static BleSetupWrite W(int id, string value) => new(BleSetupProtocol.Uuid(id), value);

    public static async Task RunAsync()
    {
        // Role handling: only OB (switch) and EXTENDER (already paired role) are eligible.
        Check(SatelliteBleProtocol.RoleWrites("OB").SequenceEqual(new[] { new BleSetupWrite(SatelliteBleProtocol.Mode, "EXTENDER") }), "OB role write changed.");
        Check(SatelliteBleProtocol.RoleWrites("extender").Count == 0, "EXTENDER should not be rewritten.");
        foreach (var banned in new[] { "MAINAP", "ONBOARDING", "", "ROUTER" })
        {
            Refuse(() => SatelliteBleProtocol.RoleWrites(banned), $"Role {banned} was accepted for satellite pairing.");
            var blocked = new FakeWire(); blocked.Mode = banned;
            await RefuseAsync(() => new SatelliteBleSession(blocked, Target, banned, Ssid, Psk).PairAsync(default), $"Session accepted role {banned}.");
            Check(blocked.Writes.Count == 0, $"Role {banned} still received a write.");
        }

        // Exact backhaul fragment order (P14 -> P11 for SSID, then P14 -> P11 for passphrase).
        var expectedBackhaul = new[]
        {
            W(0xab16, ""), W(0xab15, ""), W(0xab14, "C00AE781"), W(0xab13, "ARRISBH-B4013DF9"),
            W(0xab1a, ""), W(0xab19, ""), W(0xab18, ""), W(0xab17, "3F23B135F4E20E85")
        };
        var backhaul = SatelliteBleProtocol.BackhaulWrites(Ssid, Psk);
        Check(backhaul.Count == expectedBackhaul.Length, "Unexpected backhaul write count.");
        for (var i = 0; i < expectedBackhaul.Length; i++)
            Check(backhaul[i] == expectedBackhaul[i], $"Wrong backhaul fragment at {i}.");

        // Maximum-length values use all four 16-byte slots without truncation.
        var longSsid = new string('A', 16) + new string('B', 16);
        var longSsidWrites = BleSetupProtocol.Fragments(0xab13, longSsid);
        Check(string.Concat(longSsidWrites.Reverse().Select(x => x.Value)) == longSsid, "A 32-character SSID was not reassembled from P11..P14.");
        Check(longSsidWrites[0].Uuid == BleSetupProtocol.Uuid(0xab16) && longSsidWrites[0].Value == "" && longSsidWrites[2].Uuid == BleSetupProtocol.Uuid(0xab14) && longSsidWrites[2].Value == new string('B', 16), "A 32-character SSID should occupy P11 and P12 only, with P13/P14 cleared.");
        var longPsk = new string('p', 63);
        var longPskWrites = BleSetupProtocol.Fragments(0xab17, longPsk);
        Check(longPskWrites.Count == 4 && longPskWrites[0].Value.Length == 15 && longPskWrites[3].Value.Length == 16, "A 63-character passphrase did not use slots 4..1 with the 15-character tail in P14.");
        Check(string.Concat(longPskWrites.Reverse().Select(x => x.Value)) == longPsk, "A 63-character passphrase was not reassembled.");
        Refuse(() => BleSetupProtocol.Fragments(0xab13, new string('a', 65)), "An over-long slot value was accepted.");
        Refuse(() => SatelliteBleProtocol.BackhaulWrites("", Psk), "An empty backhaul SSID was accepted.");
        Refuse(() => SatelliteBleProtocol.BackhaulWrites(Ssid, "short"), "A short backhaul password was accepted.");
        Refuse(() => SatelliteBleProtocol.BackhaulWrites(Ssid + new string('x', 9), Psk), "An over-long backhaul SSID was accepted.");
        Refuse(() => SatelliteBleProtocol.AdminWrites("", "Fictional-Admin-42!"), "An empty admin username was accepted.");
        Refuse(() => SatelliteBleProtocol.AdminWrites("admin", "short"), "A short admin password was accepted.");

        // Official app readiness handshake: obagent must answer a read of ab13 (served through
        // TR-181) before the backhaul fragments are sent. Transient rejects are retried read-only.
        Check(SatelliteBleProtocol.WanIsUp("UP") && SatelliteBleProtocol.WanIsUp("up\0\r\n") && !SatelliteBleProtocol.WanIsUp("DOWN") && !SatelliteBleProtocol.WanIsUp(""), "WAN status parsing failed.");
        var readyWire = new FakeWire { Mode = "OB", ProbeRejections = 2 };
        var readySession = new SatelliteBleSession(readyWire, Target, "OB", Ssid, Psk, null, null, TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(5));
        await readySession.PairAsync(default);
        Check(readyWire.ProbeAttempts == 3 && readyWire.BackhaulWriteProbeAttempts == 3, "Backhaul writes started before TR-181 readiness was confirmed.");
        Check(readyWire.Writes.Count == 9 && readySession.BackhaulAcknowledged, "Readiness handshake changed the write sequence or count.");
        var neverReady = new FakeWire { Mode = "OB", ProbeRejections = 1000 };
        var neverReadySession = new SatelliteBleSession(neverReady, Target, "OB", Ssid, Psk, null, null, TimeSpan.FromMilliseconds(60), TimeSpan.FromMilliseconds(5));
        await RefuseAsync(() => neverReadySession.PairAsync(default), "A satellite whose TR-181 never became ready was not refused.");
        Check(neverReady.Writes.Count == 1 && neverReady.Writes[0] == W(0xaa07, "EXTENDER"), "A readiness timeout still sent backhaul writes or rewrote the role.");
        Check(neverReadySession.RoleAcknowledged && !neverReadySession.BackhaulAcknowledged && !neverReadySession.BackhaulCommitAttempted && !neverReadySession.Faulted, "A pre-write readiness timeout should leave the backhaul stage uncommitted and retryable after re-inspection.");

        // Full pair from OB, including optional admin login: exact write order, no SETOBCOMPLETE.
        var wire = new FakeWire { Mode = "OB" };
        var session = new SatelliteBleSession(wire, Target, "OB", Ssid, Psk, Admin);
        await session.PairAsync(default);
        var expected = new[]
        {
            W(0xaa07, "EXTENDER"),
            W(0xab16, ""), W(0xab15, ""), W(0xab14, "C00AE781"), W(0xab13, "ARRISBH-B4013DF9"),
            W(0xab1a, ""), W(0xab19, ""), W(0xab18, ""), W(0xab17, "3F23B135F4E20E85"),
            W(0xab1c, "SET:1"), W(0xab20, ""), W(0xab1f, ""), W(0xab1e, ""), W(0xab1d, "localadmin"),
            W(0xab1c, "SET:2"), W(0xab20, ""), W(0xab1f, ""), W(0xab1e, "42!"), W(0xab1d, "Fictional-Admin-")
        };
        Check(wire.Writes.Count == expected.Length, $"Expected {expected.Length} writes, got {wire.Writes.Count}.");
        for (var i = 0; i < expected.Length; i++)
            Check(wire.Writes[i] == expected[i], $"Wrong satellite pairing write at {i}: {wire.Writes[i].Uuid[4..8]}.");
        Check(wire.Mode == "EXTENDER", "Role did not become EXTENDER.");
        Check(session.RoleAcknowledged && session.BackhaulAcknowledged && session.AdminAcknowledged && !session.Faulted, "Pairing flags are wrong.");
        Check(wire.Writes.All(w => w.Uuid != BleSetupProtocol.Complete), "Direct pairing must never send SETOBCOMPLETE.");
        Check(session.AttemptedWrites == expected.Length && session.BackhaulCommitAttempted && session.LastAttemptedUuid == BleSetupProtocol.Uuid(0xab1d), "Pairing progress counters were wrong.");
        Check(wire.Reads.Contains(SatelliteBleProtocol.Mode), "The role was not confirmed by read-back.");
        await RefuseAsync(() => session.PairAsync(default), "A completed pairing session ran again.");
        Check(wire.Writes.Count == expected.Length, "A repeated call sent extra writes.");

        // Already EXTENDER: no role write, no admin when omitted.
        var extenderWire = new FakeWire { Mode = "EXTENDER" };
        var extender = new SatelliteBleSession(extenderWire, Target, "EXTENDER", Ssid, Psk);
        await extender.PairAsync(default);
        Check(extenderWire.Writes.Count == 8 && extenderWire.Writes[0] == W(0xab16, ""), "EXTENDER should go straight to the eight backhaul fragments.");
        Check(extender.RoleAcknowledged && extender.BackhaulAcknowledged && !extender.AdminAcknowledged, "Flags for an already-EXTENDER unit are wrong.");

        // Every lost-acknowledgement boundary stops the attempt and is never retried.
        for (var failure = 1; failure <= expected.Length; failure++)
        {
            var broken = new FakeWire { FailWrite = failure };
            var stopped = new SatelliteBleSession(broken, Target, "OB", Ssid, Psk, Admin);
            await RefuseAsync(() => stopped.PairAsync(default), $"Failure at write {failure} was not reported.");
            Check(stopped.Faulted && broken.Writes.Count == failure, $"Pairing continued or did not send the failing write at boundary {failure}.");
            // The P11 passphrase commit slot is write 9 in the full OB + admin sequence.
            // Once it has been attempted, a lost acknowledgement must be treated as an
            // uncertain commit rather than as evidence that nothing was applied.
            Check((failure >= 9) == stopped.BackhaulCommitAttempted, $"Commit-attempt flag was wrong at boundary {failure}.");
            if (failure == 9) Check(stopped.LastAttemptedUuid == BleSetupProtocol.Uuid(0xab17), "The commit write was not recorded as the last attempted write.");
            await RefuseAsync(() => stopped.WriteRoleAsync(default), "A faulted session accepted another role write.");
            await RefuseAsync(() => stopped.WriteBackhaulAsync(default), "A faulted session accepted another backhaul write.");
            await RefuseAsync(() => stopped.WriteAdminAsync(default), "A faulted session accepted another admin write.");
            Check(broken.Writes.Count == failure, "A failed pairing write was retried.");
        }

        // Preflight: a missing writable characteristic blocks the whole action before any write.
        foreach (var missing in new[] { 0xaa07, 0xab16, 0xab13, 0xab1a, 0xab17, 0xab1c, 0xab1d })
        {
            var partial = new FakeWire(); partial.Missing.Add(BleSetupProtocol.Uuid(missing));
            await RefuseAsync(() => new SatelliteBleSession(partial, Target, "OB", Ssid, Psk, Admin).PairAsync(default), $"Missing {missing:x4} was not detected by preflight.");
            Check(partial.Writes.Count == 0, $"Preflight still wrote with missing {missing:x4}.");
        }
        var noAdminWire = new FakeWire(); noAdminWire.Missing.Add(BleSetupProtocol.Uuid(0xab1d));
        await new SatelliteBleSession(noAdminWire, Target, "OB", Ssid, Psk).PairAsync(default);
        Check(noAdminWire.Writes.Count == 9, "The optional admin interface should not be required when no admin login is supplied.");

        // Satellite firmware that rejects aa04 (empty serial) can still pair by WAN MAC.
        var noSerialTarget = new CloudDevice("W31", "", "001122334466");
        var noSerialWire = new FakeWire { Serial = "" };
        noSerialWire.RejectedReads.Add(BleSetupProtocol.Serial);
        var noSerialSession = new SatelliteBleSession(noSerialWire, noSerialTarget, "OB", Ssid, Psk);
        await noSerialSession.PairAsync(default);
        Check(noSerialWire.Writes.Count == 9 && noSerialSession.BackhaulAcknowledged, "A serial-less satellite with a valid WAN MAC was not paired.");
        var noSerialWrongMac = new FakeWire { Serial = "", Mac = "001122334477" };
        await RefuseAsync(() => new SatelliteBleSession(noSerialWrongMac, noSerialTarget, "OB", Ssid, Psk).PairAsync(default), "Serial-less pairing ignored a changed WAN MAC.");
        Check(noSerialWrongMac.Writes.Count == 0, "Serial-less identity mismatch still wrote.");

        // Official extender flow does not require serial or WAN MAC before writing. If both
        // reads are rejected, pairing still proceeds using the selected BLE device, application
        // and role; automatic controller verification is skipped by the UI in that case.
        var identitylessTarget = new CloudDevice("W31", "", "");
        var identitylessWire = new FakeWire { Serial = "", Mac = "" };
        identitylessWire.RejectedReads.Add(BleSetupProtocol.Serial);
        identitylessWire.RejectedReads.Add(BleSetupProtocol.Mac);
        var identitylessSession = new SatelliteBleSession(identitylessWire, identitylessTarget, "OB", Ssid, Psk);
        await identitylessSession.PairAsync(default);
        Check(identitylessWire.Writes.Count == 9 && identitylessSession.BackhaulAcknowledged, "A both-identity-reads-rejected satellite was not paired.");

        // A stale onboarding UPGRADING flag with a non-active upgrade status does not block;
        // an actually active upgrade still does (covered above).
        var staleUpgrade = new FakeWire { State = "UPGRADING", Upgrade = "LatestSoftwareInstalled", Download = "" };
        await new SatelliteBleSession(staleUpgrade, Target, "OB", Ssid, Psk).PairAsync(default);
        Check(staleUpgrade.Writes.Count == 9, "A stale UPGRADING state with no active upgrade evidence blocked pairing.");

        // Identity, application, upgrade, role-change and read-back guards.
        foreach (var bad in new[]
        {
            new FakeWire { Serial = "OTHERSERIAL12" }, new FakeWire { Mac = "001122334477" },
            new FakeWire { AppName = "other-device" },
            new FakeWire { State = "UPGRADING", Upgrade = "LatestSoftwareInstalled", Download = "42%" },
            new FakeWire { Upgrade = "InProcess" }, new FakeWire { Mode = "MAINAP" }, new FakeWire { Mode = "" }
        })
        {
            await RefuseAsync(() => new SatelliteBleSession(bad, Target, "OB", Ssid, Psk).PairAsync(default), "Satellite preconditions were ignored.");
            Check(bad.Writes.Count == 0, "A guarded pairing failure still wrote.");
        }
        var changedRole = new FakeWire(); var changedSession = new SatelliteBleSession(changedRole, Target, "OB", Ssid, Psk);
        changedRole.Mode = "EXTENDER";
        await RefuseAsync(() => changedSession.PairAsync(default), "A role change after inspection was ignored.");
        Check(changedRole.Writes.Count == 0, "A changed role still received a write.");
        var unconfirmed = new FakeWire { AcknowledgeRoleWithoutChangingMode = true };
        var unconfirmedSession = new SatelliteBleSession(unconfirmed, Target, "OB", Ssid, Psk);
        await RefuseAsync(() => unconfirmedSession.PairAsync(default), "An unconfirmed EXTENDER role read-back was ignored.");
        Check(unconfirmedSession.Faulted && unconfirmed.Writes.Count == 1 && unconfirmed.Writes[0] == W(0xaa07, "EXTENDER"), "A failed role read-back should stop before any backhaul write.");
        var identityChanged = new FakeWire(); var identitySession = new SatelliteBleSession(identityChanged, Target, "OB", Ssid, Psk);
        await identitySession.WriteRoleAsync(default); identityChanged.Mac = "0011223344aa";
        await RefuseAsync(() => identitySession.WriteBackhaulAsync(default), "An identity change between stages was ignored.");
        Check(identityChanged.Writes.Count == 1, "An identity change still sent backhaul writes.");

        // Cancellation before the first write sends nothing.
        var cancelled = new FakeWire();
        await RefuseAsync(() => new SatelliteBleSession(cancelled, Target, "OB", Ssid, Psk).PairAsync(new CancellationToken(true)), "Cancellation was ignored.");
        Check(cancelled.Writes.Count == 0, "A cancelled pairing sent a write.");
        var cancelledBetween = new FakeWire(); var betweenSession = new SatelliteBleSession(cancelledBetween, Target, "OB", Ssid, Psk);
        await betweenSession.WriteRoleAsync(default);
        await RefuseAsync(() => betweenSession.WriteBackhaulAsync(new CancellationToken(true)), "Cancellation between stages was ignored.");
        Check(cancelledBetween.Writes.Count == 1, "Cancellation after the role stage sent backhaul writes.");

        // Progress tracing records slots and stages only, never credential or identity values.
        var trace = new List<string>();
        var tracedWire = new FakeWire { Serial = "", Mac = "" };
        tracedWire.RejectedReads.Add(BleSetupProtocol.Serial); tracedWire.RejectedReads.Add(BleSetupProtocol.Mac);
        await new SatelliteBleSession(tracedWire, new CloudDevice("W31", "", ""), "OB", Ssid, Psk, Admin, trace.Add).PairAsync(default);
        Check(trace.Any(t => t.Contains("backhaul commit slot ab17")) && trace.Any(t => t.Contains("admin slot ab1d")), "Pairing trace omitted stage markers.");
        Check(trace.All(t => !t.Contains(Ssid) && !t.Contains(Psk) && !t.Contains(Admin.Password) && !t.Contains(Admin.UserName)), "Pairing trace leaked a value.");

        // Official placement flow final step: after a verified join, SETOBCOMPLETE is a
        // separate one-shot write. It is never part of PairAsync and never retried.
        var completeWire = new FakeWire { Mode = "EXTENDER" };
        var completion = new SatelliteBleCompletion(completeWire, Target, trace.Add);
        Check(await completion.CompleteAsync(default), "Onboarding completion was not acknowledged.");
        Check(completion.Attempted && completion.Acknowledged, "Completion flags were wrong.");
        Check(completeWire.Writes.Count == 1 && completeWire.Writes[0] == new BleSetupWrite(BleSetupProtocol.Complete, BleSetupProtocol.CompleteValue), "Completion did not send exactly SETOBCOMPLETE to aa1a.");
        await RefuseAsync(() => completion.CompleteAsync(default), "Completion could be sent twice.");
        Check(completeWire.Writes.Count == 1, "A repeated completion sent another write.");
        Check(trace.All(t => !t.Contains(Ssid) && !t.Contains(Psk)), "Completion trace leaked a value.");

        // Lost completion acknowledgement: one attempt, no retry, reported as uncertain.
        var completeLost = new FakeWire { Mode = "EXTENDER", FailWrite = 1 };
        var lostCompletion = new SatelliteBleCompletion(completeLost, Target);
        await RefuseAsync(() => lostCompletion.CompleteAsync(default), "A lost completion acknowledgement was reported as success.");
        Check(lostCompletion.Attempted && !lostCompletion.Acknowledged && completeLost.Writes.Count == 1, "Lost completion acknowledgement was retried or misreported.");
        await RefuseAsync(() => lostCompletion.CompleteAsync(default), "A lost completion attempt was retried.");
        Check(completeLost.Writes.Count == 1, "A lost completion attempt sent a second write.");

        // Completion guards: wrong application/role/identity, active upgrade or missing
        // writable aa1a all refuse before writing. Identity-less extender completion works.
        foreach (var bad in new[]
        {
            new FakeWire { Mode = "EXTENDER", AppName = "other-device" },
            new FakeWire { Mode = "OB" }, new FakeWire { Mode = "MAINAP" },
            new FakeWire { Mode = "EXTENDER", Serial = "OTHERSERIAL12" },
            new FakeWire { Mode = "EXTENDER", Mac = "001122334477" },
            new FakeWire { Mode = "EXTENDER", Upgrade = "InProcess" },
            new FakeWire { Mode = "EXTENDER", Upgrade = "LatestSoftwareInstalled", Download = "42%" }
        })
        {
            var refusedComplete = new SatelliteBleCompletion(bad, Target);
            await RefuseAsync(() => refusedComplete.CompleteAsync(default), "Completion preconditions were ignored.");
            Check(bad.Writes.Count == 0 && !refusedComplete.Attempted, "A guarded completion still wrote.");
        }
        var noCompleteChar = new FakeWire { Mode = "EXTENDER" };
        noCompleteChar.Missing.Add(BleSetupProtocol.Complete);
        await RefuseAsync(() => new SatelliteBleCompletion(noCompleteChar, Target).CompleteAsync(default), "Missing aa1a was not refused.");
        Check(noCompleteChar.Writes.Count == 0, "Missing aa1a still received a write.");
        var identitylessComplete = new FakeWire { Mode = "EXTENDER", Serial = "", Mac = "" };
        identitylessComplete.RejectedReads.Add(BleSetupProtocol.Serial); identitylessComplete.RejectedReads.Add(BleSetupProtocol.Mac);
        Check(await new SatelliteBleCompletion(identitylessComplete, new CloudDevice("W31", "", "")).CompleteAsync(default), "An identity-less EXTENDER could not be completed.");
        Check(identitylessComplete.Writes.Count == 1 && identitylessComplete.Writes[0].Uuid == BleSetupProtocol.Complete, "Identity-less completion sent the wrong write.");

        Console.WriteLine("PASS: direct satellite Bluetooth pairing - role read/write, official ab13 TR-181 readiness retry/timeout before writes, exact P14..P11 backhaul fragments, WAN status parsing, optional admin login, preflight/identity/upgrade guards, commit-uncertain tracking, all 19 failure boundaries, tracing without values and guarded one-shot post-join SETOBCOMPLETE; pairing never sends SETOBCOMPLETE.");
    }
}
