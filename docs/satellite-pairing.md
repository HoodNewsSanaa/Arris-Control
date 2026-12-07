# Pairing a satellite node to the main node (offline)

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
