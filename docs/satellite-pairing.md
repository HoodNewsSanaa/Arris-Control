# Pairing a satellite node to the main node (offline)

## Direct Bluetooth pairing (Android 0.5.11)

Android 0.5.11 adds a read-only controller backhaul radio preflight, Ethernet/LAN-aware
connection handling and post-pair power-cycle guidance to this flow. It reads `WIFI_BH_ALL`,
shows the hidden backhaul's 5 GHz channel, supported widths and auto-channel state in Step 2
and **Advanced & recovery**, and warns in Step 2 and the pairing confirmation when automatic
channel selection, a DFS channel, 160 MHz mode or missing radio fields could make a legacy W31
satellite deauthenticate. The reference safe configuration is manual channel 149,
`20/40/80 MHz`, auto-channel off. The check never writes the radio and does not change the
pairing writes, readiness handshake or post-join completion below.

Connection detection now supports a phone or tablet on Wi-Fi or Ethernet/USB-C LAN (including
local-only networks without validated Internet) and selects the interface whose subnet matches
the controller address. A link-local-only extender LAN port (169.254.x.x) is diagnosed with the
Bluetooth-pairing alternative instead of a generic scan failure. Step 3 also explains the live
2018-W31 recovery observed while pairing the second unit: after the satellite authenticates but
does not bridge, power-cycle it once (unplug about 10 seconds) and use **Check controller mesh
again**. The saved EXTENDER role and backhaul persist, and no Bluetooth write is resent.

Android 0.5.4 added the official app's Bluetooth path for adding a satellite. Android
0.5.10 aligns it with a source review of SURFBoard Central 4.3.5 (`PairRouterSuccess*`,
`PlacementList*`, `ConnectInternetFragment`, `RegisteringDevicePresenter`) and the stock
W31/W30 `obagent`/`libarris_utils` binaries. It needs only the phone's Bluetooth link to
the satellite and the normal local connection to the controller: no satellite Wi-Fi
password, no phone LAN/WOBA reachability, no ARRIS account and no manual WOBA inspection.

### Official-app and firmware sequence

| GATT characteristic | Meaning and firmware behavior |
| --- | --- |
| `0000aa07-...` | Device role (`OB`, `EXTENDER`, `MAINAP`). Official add-satellite flow writes `EXTENDER` when the unit reports `OB`; `obagent` calls `arrisUtils_setDeviceMode_EXTENDER()` (writes `/data/arris_device_mode` and commits). |
| `0000ab13`..`0000ab16` | Backhaul SSID fragments P11..P14 (16 characters each), written P14 -> P11. |
| `0000ab17`..`0000ab1a` | Backhaul passphrase fragments P11..P14, written P14 -> P11. Writing `ab17` (P11) is the commit: `obagent` builds the BH TR-181 config (`Device.WiFi.SSID.1.SSID` + `Device.WiFi.AccessPoint.1.Security.KeyPassphrase`), waits for `_wlrestart_`/radio readiness, then calls `CcspBaseIf_setParameterValues`. |
| `0000ab1b` | `PBHWiFiApply` exists in `obagent` (`obaCharsConfig2` entry 26), but the official app never writes it; writing `ab17` itself applies the backhaul. |
| `0000ab1c` | `SET:1` / `SET:2` selector (`Key`) for local admin/cloud fields. |
| `0000ab1d`..`0000ab20` | Username/password or other `SET:n` value fragments P11..P14 (`Value1`..`Value4`). |
| `0000aa11` | WAN status. Official app reads/notifies this after the backhaul writes; `obagent` returns `UP`/`DOWN` from `Device.X_ARRIS_COM_General.StatusEvents.WANStatus`. |
| `0000aa09`..`0000aa0c` | Firmware version fragments, read by the official app after the role stage and used for the main-AP DFS compatibility check. |
| `0000aa1a` | `SETOBCOMPLETE`. **Not sent by direct pairing**: `obagent` calls `arrisUtils_setOnboardingComplete(1)`, starts its shutdown timer and stops the OBA service/LED. |

The official app's pre-write handshake also matters: after the role stage it reads
`ab13` (`verifyTR181UP` -> `readPElevenWifiSSID`). `obagent` serves that read by querying
CCSP/TR-181, so a successful read is the readiness signal for the configuration backend.
The official app retries that read-only probe before sending any backhaul writes.

### App flow

The screen is a four-step sequence with a progress header: **1 Select the new satellite**,
**2 Pair the satellite**, **3 Verify the satellite joined**, **4 Finish onboarding**.
Completed steps show green checks, the current step is highlighted, and future steps stay
dim. Backhaul readiness is read as soon as Bluetooth inspection succeeds; if the firmware
masks the passphrase, the required password field appears directly in step 2. Optional
satellite admin credentials and a backhaul password override are under collapsed
**Pairing options**. Once pairing writes are sent, step 2 disappears so they cannot be
resent blindly; clean failures are shown inline. Controller status, changing the hidden
backhaul, optional discovery, diagnostics, a read-only satellite state check and refresh
live under collapsed **Advanced & recovery**.

1. **Inspect the new satellite over Bluetooth.** The `maxrouter` application and an
   `OB`/`EXTENDER` role are required. Serial (`aa04`) and WAN MAC (`aa05`) are validated and
   used as identity when readable; official `PairRouterSuccess*` does not read them before
   writing, and some firmware rejects or leaves them empty during onboarding/upgrading, so
   rejected/empty reads are treated as unavailable rather than fatal. A readable serial or
   WAN MAC is rechecked before each stage; if neither is available the attempt is bound to
   the selected BLE device, application and role, and automatic controller correlation is
   skipped. `MAINAP` units are refused. An active upgrade (upgrade status
   `InProcess`/`Downloading`, or partial download progress 1-99%) and incomplete/ambiguous
   Bluetooth interfaces are refused before any write; a bare `UPGRADING` state with no
   active upgrade evidence is treated as stale.
2. **Pair this satellite directly over Bluetooth.** The app reads the controller's
   `WIFI_BH_ALL` with the normal local login. Some firmware returns the real hidden backhaul
   passphrase (the tested W31 CFW returns it); if a build masks it (`********`), the app does
   not guess: type the existing passphrase in the override field, or use **Backhaul
   credentials for the controller** to publish known values first (same `WIFI_BH` write as
   the firmware's `setPrimaryBHSSIDs()`; existing satellites using the old key must be
   reprovisioned).
3. After one explicit confirmation, the app reconnects, re-reads application/serial/WAN
   MAC/setup state/upgrade status/download progress/role, and sends one stage at a time:
   - if role is `OB`: write `aa07 = EXTENDER`, read it back, and require `EXTENDER`;
   - perform the official read-only readiness handshake: read `ab13` (P11 backhaul SSID)
     and retry rejected reads for up to 60 seconds. No backhaul write is sent until the
     satellite configuration service answers; a timeout sends only the role write that
     already succeeded and leaves the backhaul stage uncommitted;
   - write the backhaul SSID in slots P14 -> P11, then the passphrase in slots P14 -> P11
     (empty slots are written too, clearing stale fragments);
   - optionally set a new satellite local admin login with `SET:1`, four username slots
     P14 -> P11, `SET:2`, four password slots P14 -> P11.
   Every write is acknowledged. A failed or uncertain write locks the attempt; nothing is
   retried and no further stage runs. Writing `ab17` (P11 backhaul passphrase) commits
   the backhaul and makes `obagent` apply it and wait for the radio restart, so its BLE
   acknowledgement can be lost or rejected after the write was applied. The app records
   that the commit slot was attempted (`BackhaulCommitAttempted`), never retries it, and
   proceeds to read-only verification when that specific acknowledgement fails.
4. **Verify the join (satellite + controller).** Immediately after the writes are
   acknowledged (or the `ab17` commit becomes uncertain), the app switches to Step 3 and
   shows live inline progress in the card. On the still-open BLE link it also polls the
   satellite's `aa11` WAN status read-only, just as the official app's
   `ConnectInternetFragment` does; `UP` is shown inline. In parallel it polls the
   controller mesh page (`NETWORKMAP_ALL`, `LINKSPEEDBH_ALL`,
   `AUTO_WOBA_SAT_STATUS_ALL`) for up to 180 seconds (every 2 seconds for the first 30
   seconds, then every 5 seconds). With a readable identity it requires a fresh topology
   entry for the selected serial/MAC (or WAN MAC alone when the serial was unavailable)
   plus an active backhaul association (`SatelliteJoin.Verify`). When both serial and WAN
   MAC were unavailable, it snapshots the mesh before pairing and uses
   `SatelliteJoin.VerifyNewNode`: exactly one new non-controller satellite node in
   `NETWORKMAP_ALL` with a matching active `LINKSPEEDBH_ALL` association. A discovery-table
   entry, inactive link, client node or multiple new nodes never count as joined. If the
   satellite reports WAN `UP` but the controller has not listed it, the timeout message
   distinguishes that from a satellite backhaul that never came up. **Check controller mesh
   again** retries controller verification only; it never resends Bluetooth writes.
5. **Finish onboarding (separate, after verified join).** A verified join unlocks
   **Finish onboarding and stop the pairing LED**. This sends `SETOBCOMPLETE` to `aa1a`
   once over Bluetooth, matching SURFBoard Central's placement flow
   (`PlacementListModel.obaComplete` after `mIsExtenderInNetwork`). Stock `obagent` sets
   the onboarding-complete marker, starts its shutdown timer, turns the OBAStatus LED
   event off when it exits, and stops the Bluetooth onboarding service; WOBA/onboarding
   Wi-Fi becomes unavailable. Mesh membership, backhaul and Wi-Fi settings are unchanged.
   `SETOBCOMPLETE` is never sent during pairing or used to trigger a join, and a lost
   acknowledgement is not retried.

   **Why the LED stays in the pairing pattern:** stock `obagent` calls
   `arrisLEDCtl_SetEvents` with OBAStatus `Pairing` (enum 1) while disconnected and
   `Paired` (enum 2) only while a BLE link is up; on BLE disconnect it returns to
   `Pairing`. `onboarding.sh` keeps starting `obagent` on each boot until the
   onboarding-complete flag is set. `SETOBCOMPLETE` persists that flag and causes
   `obagent` to turn the OBAStatus event off, clearing the pairing pattern.

**Read-only satellite state check:** **Advanced & recovery** can reconnect to the selected
satellite without writing anything and display its role (`aa07`), WAN status (`aa11`),
current P11 backhaul SSID slot (`ab13`), and firmware-version slots (`aa09`..`aa0c`). This
is diagnostic only; it does not send `SETOBCOMPLETE` or change configuration.

The optional **Backhaul credentials for the controller** card and **Controller discovery**
section remain available for recovery or the stock WOBA path, but neither is required for
direct Bluetooth pairing. A masked passphrase or a missing controller backhaul is reported
before any Bluetooth write.

**Verification status:** the exact fragment order, empty-slot clearing, role read-back,
optional admin writes, identity/upgrade/role guards, cancellation, controller backhaul parsing,
commit-uncertain tracking, new-node verification, guarded post-join completion, the `ab13`
readiness retry/timeout and WAN-status parsing and every one of the 19 possible
lost-acknowledgement boundaries are covered by portable tests; the Android project compiles
against the shared code. Live W31 pairing was observed on 2026-12-21: the `ab17`
acknowledgement was lost, the commit had nevertheless applied, the satellite switched to
EXTENDER and joined the controller (present at 192.168.7.180 with the front-haul SSIDs
replicated), which motivated the lost-commit verification and identity-less new-node check
above. The satellite LED remained in the pairing pattern until onboarding completion; that
is explained and addressed by the separate finish step.

The second (2018) W31 pairing on 2026-12-23/24 added three lessons now reflected in the app:
the 2018 firmware (`AXR.0155.181011.22`) authenticated to the controller backhaul and was
deauthenticated by the controller about 27–41 seconds later when automatic channel selection
moved the backhaul into DFS; a laptop had to be plugged into the new W31's LAN port for
diagnosis and received only a link-local IPv6 address because the extender was not bridging yet;
and after the backhaul commit the satellite still needed one power-cycle before extender
networking/DHCP came up. The controller was pinned to manual channel 149 / 80 MHz (non-DFS),
and both satellites associated. Android 0.5.11 adds the read-only backhaul radio preflight,
Ethernet/LAN-aware connection selection and link-local LAN diagnosis, plus the Step 3
power-cycle recovery guidance without resending Bluetooth writes.

---

Android 0.4.8 adds the firmware's own satellite provisioning write, so a W30/W31 satellite
can be joined to a controller without the ARRIS cloud.

## What the firmware actually does

The W30 LCA exposes one write that configures a satellite: `OB_SAT_CONFIGURATION`
(`_rootfs/MobAppOperation.php`, case `OB_SAT_CONFIGURATION`, ~line 5471). It is a "set"
component in the same table as `OB_LCAINFO` (`_rootfs/FrontendHandler.php:311`), so it is
reachable over the onboarding interface (`/woba_setData`) on the satellite itself.

Preconditions, straight from the handler:

- the unit must report device mode `ONBOARDING` or `EXTENDER`
  (`gLCAUtilsIsDeviceModeONBOARDING() || gLCAUtilsIsDeviceModeEXTENDER()`); otherwise the
  firmware answers `InvalidDeviceMode` and writes nothing;
- `DEVICE_MODE` in the request must be exactly `EXTENDER`;
- the write stores `LCA_USERNAME` / `LCA_PASSWORD` (the satellite's new local admin login) and,
  when the unit is not already an extender, `STOMP_URL`, `ENDPOINT_ID`
  (`AD.RATINFO.ENDPOINT.ID`), `PROFILE_SYNC_TIMEOUT` (`AD.Update.ProfileSyncTimeout`),
  `BACKHAUL_SSID`, `BACKHAUL_PASSWORD`, then calls `gLCAUtilsSetDeviceModeEXTENDER()`.

Response body is `{"RESPONSE":{"STATUS":…}}` with `SUCCESS`, `FAILURE`, `InvalidDeviceMode` or
`InvalidOption`.

### The firmware bug that makes pairing look broken

The final success test in that case reads `$ratSetResult`, a variable that is **never
assigned** in this handler (it appears only in that comparison, line 5530). So the comparison
is always false and the handler returns `FAILURE` **even when every write succeeded**.

Consequence: `FAILURE` must not be treated as "did not work". The app reports it as
*unverified* and tells you to check the unit's role and the controller's mesh view.

Related, and deliberately not required by this flow: the controller's pairing window
(`OB_SOBA_STATE`) signals a process named `soba` (`killall -SIGUSR1 soba`,
`MobAppOperation.php:5562`; `pidof soba` in `Common.php:978`). Two constraints come from
the firmware:

- `OB_SOBA_STATE` exists only in the **WOBA** operation (`MobAppOperation.php:5557`), so it
  is reachable only on a URI containing `woba_` (`/woba_setData`); the `/setData` twin is
  `SOBA_STATE` (`MobAppOperation.php:4956`, same `killall`). Because WOBA mode is derived
  per request from the URI (`Common.php:296–300`), an existing admin session plus
  `/woba_setData` does reach it — a provisioned MAINAP is *not* automatically unreachable.
- Whether anything is listening under the name `soba` is **unverified**. Project logs record
  `obagent` absent from `ps` on the observed soft-CFW boot, but the `_rootfs` source cannot
  prove which binary owns that name. A signal to a name that is not running is a no-op; the
  satellite-side write below does not depend on it.

Minor firmware detail: `PROFILE_SYNC_TIMEOUT` is applied only when present
(`FrontendJsonHandler.php:2554–2558` logs a warning and continues otherwise). Only a missing
`LCA_USERNAME`/`LCA_PASSWORD` short-circuits to an error. This app always sends all eight
fields, which the handler accepts.

## What the app does now

- `SatelliteProvisioning` builds the exact `MODIFY`/`OB_SAT_CONFIGURATION` envelope with the
  eight firmware fields, validates SSID/password/admin bounds, and refuses any other role
  than `EXTENDER`.
- `WobaProtocol.ValidateBody` admits only that exact body (eight fields, no extras) besides
  the existing `OB_LCAINFO` credential write, so the transport allowlist stays narrow.
- `WobaSession.ConfigureSatelliteAsync` sends one write per inspection, never retries, and
  maps the status: `SUCCESS` → accepted, `FAILURE`/`InvalidDeviceMode`/`InvalidOption` →
  unverified with an explanation.
- On the WOBA inspection screen of a unit that reports `EXTENDER` or `ONBOARDING`, a new card
  **"Use this unit as a mesh satellite"** asks for the controller's backhaul name and password
  plus a new satellite admin login, confirms the target, writes once, and clears the password
  fields afterwards.
- Self-tests cover the envelope, the field guards, the EXTENDER-only rule, the
  FAILURE-as-unverified behaviour and the single-shot rule.

## Procedure

1. Get the satellite onto a local network you can reach (its onboarding AP or a cable) and run
   **WOBA → Inspect**. It must report `ONBOARDING` or `EXTENDER`.
2. Read the controller's backhaul settings: the hidden `ARRISBH-…` network name and its
   password. On the controller these live in the backhaul configuration
   (`WIFI_BH_ALL` shows the name; the password is the one set at onboarding).
   The app can now set this itself: **Mesh → Add a mesh node → Backhaul credentials for the new
   node** writes `WIFI_BH` (name + password only) over the normal authenticated local API,
   verifies the name by reading it back, and never retries a lost reply. That is the same
   operation the vendor firmware's `setPrimaryBHSSIDs()` performs; it uses no ARRIS server.
   Changing it drops any satellite that joined with the old key, and the passphrase is masked on
   read-back, so a satellite joining is what confirms the key.
3. In the satellite's WOBA screen, fill in the backhaul name/password and a new admin login,
   confirm, and let the one write run.
4. The satellite restarts its Wi-Fi in `EXTENDER` mode and associates to the controller's
   hidden backhaul. Refresh the inspection: role should now be `EXTENDER`.
5. Verify from the controller: **Mesh** shows the unit in the topology with an active
   backhaul, and `AUTO_WOBA_SAT_STATUS` lists it.

## What is not proven

- No hardware run: the code path is covered by portable fixtures only. The first live pairing
  must be observed on a spare unit.
- The backhaul credentials must match what the controller broadcasts. The vendor flow makes
  the backhaul equal to the 5 GHz front-haul name/password (`setPrimaryBHSSIDs()`), so if the
  controller's backhaul password is not known, set the backhaul to the 5 GHz credentials first
  — that is the same operation the vendor firmware performs.
- Whether the controller accepts the pairing window is untested. `OB_SOBA_STATE` is reachable
  from the app over `/woba_setData`, but its effect depends on a process named `soba` running
  on the controller, which the `_rootfs` source does not establish either way. This flow does
  not rely on that window: the satellite is configured directly and joins the controller's
  existing hidden backhaul.
- The satellite write was not exercised against a unit, so "role becomes EXTENDER and the
  backhaul associates" is the expected firmware behaviour, not an observed one.
