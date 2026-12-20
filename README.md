# Arris Control

An Android app for local management of ARRIS SURFboard mAX routers (W30/W31, hardware
`WR11AXER1`, firmware `AXR.0814.240522.10`). It talks only to the router's own HTTPS API on
port 50011 and, optionally, the W30/W31 CFW Web GUI's local HTTP JSON API on port 8080 - no
ARRIS cloud login, no telemetry, no third-party servers.

## Install

Download the latest APK from the repository releases and install it. The app updates itself
from the same release feed:

- **Updates** → **Check for updates now** (automatic checks run at most every six hours).
- The APK is verified by SHA-256, package/version, minimum SDK, and the signing certificate
  before installation. Updates only install over a build signed with the same permanent key.

Android 8.0 (API 26) or newer; a release build for `arm64-v8a` and `x86_64`.

## What it does

Local management over the router's own API:

- **Saved logins** — each router keeps its own encrypted admin login (Android Keystore) and
  pinned certificate (SPKI + `CN=<MAC>`). Address changes are re-detected on the local
  network; only a unique matching certificate and exact serial are accepted.
- **WOBA** — inspect the router's onboarding API and, where the firmware allows it,
  establish a local admin login without completing cloud onboarding. Read-only inspection
  first; writes are reviewed and applied once.
- **Onboarding completion** — finish setup locally on a router whose onboarding flag is
  missing, through the firmware's own completion handlers. Success requires a fresh login
  reporting completion; an acknowledgement alone is not success.
- **Wi-Fi, DNS, LAN, DHCP, firewall, router mode** — reviewed, validated writes with
  read-back verification. DNS servers can be entered while a family is on Automatic; the
  same reviewed write switches it to Manual.
- **Mesh and satellites** - node list, pairing window, automatic onboarding, backhaul
  credentials and satellite provisioning over the local WOBA API.
- **CFW Web GUI mode** - a separate CFW connection on HTTP port 8080 with first-run setup,
  login/logout, cookie + CSRF sessions and encrypted CFW credentials. It mirrors the CFW
  Web GUI look and exposes Network Map, a detailed Mesh page (topology, radio bands,
  backhaul PHY speeds, stations and clients), Monitoring, QoS/SQM (including per-client
  limits), DNS Director (including blocklist and per-client overrides), WireGuard (including
  per-client policy routing), Uptime Kuma, SSH Access, Firewall & Port Forwarding, LAN & WAN,
  Firmware & CFE, Scheduled Reboot, Administration (including config backup/restore), System
  Log, Addons and Tools. The CFW Mesh page links to the stock mesh/WOBA daughter-node
  pairing tools.
- **Diagnostics** - firmware/status reads, redacted WOBA report, root-shell diagnostics
  (telnet on port 2323 and SoC temperatures, when the router permits).
- **Firmware lookup capture** - capture the router's update check without installing.

The manifest permits cleartext HTTP only because CFW serves its local JSON API over plain
HTTP on the LAN/tunnel port 8080; stock LCA management stays HTTPS with certificate pinning.

Every mutating action follows the same pattern: refresh the current state, re-check router
identity and certificate pin, show exactly what will change, send one request, then read it
back. Uncertain writes are never retried automatically.

## Build and test

Requires the .NET 10 SDK. The shared logic has no third-party dependencies.

```sh
# Portable tests (no Android workload, no router)
dotnet run --project Tests/Arris-Control.Tests.csproj -c Release

# Android APK (requires the Android workload)
dotnet workload install android
dotnet publish Android/Arris-Control.Android.csproj -c Release -f net10.0-android
```

CI (`.github/workflows/android.yml`) runs the portable tests, builds the APK, signs it with
the permanent key, launches it on an emulator for a smoke test, and publishes
`android-preview-<run>` releases that the app's updater consumes.

## Layout

| Path | Contents |
|---|---|
| `Android/` | Android app: activities, updater, Bluetooth capture, smoke test |
| `Tests/` | Portable test project (shared files linked in) |
| root `*.cs` | Shared protocol, router client, settings model and offline self-tests |
| `docs/` | Firmware notes, satellite pairing, offline setup, WOBA admin, audit |

## Limitations

- W31 hardware has not been validated for stock LCA paths; the app is written against an
  inspected W30. The CFW client mirrors the W31 CFW Web GUI API, including the new Mesh and
  SSH Access pages.
- Some paths are mapped from inspected firmware and still need physical validation: offline
  satellite provisioning, BLE onboarding writes, the root-shell diagnostics, and actual
  daughter-node pairing. CFW daughter-node topology/temperatures are reported only when the
  controller/driver exposes them.
- Android builds cannot be produced without the Android workload; the portable tests cover
  the shared logic offline.
