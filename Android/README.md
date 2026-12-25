# Arris Control for Android

Install `Arris-Control-android.apk` from an **Android preview** on the repository's Releases page. Allow installation from your browser/file manager when Android prompts. Requires Android 8.0+ on ARM64; the APK also contains x86_64 for emulators. No root or separate .NET installation is needed.

## App updates

Use **Updates** at the top of the app. Automatic checks are off by default;
downloads and Android installation approval stay under your control. Public
releases use a permanent signing key and compatible updates preserve saved logins. Older
disposable-key previews need one final reinstall. See [updater details](UPDATES.md).

## Touchscreen interface

The interface uses a black background, white text, large outlined controls, 60 dp minimum buttons and 64 dp option rows. Connection, discovery and saved routers have separate cards. Account setup and returned-field details expand when needed; settings keep Refresh and Connections actions within reach at the bottom. No teal or blue accents are used.

## Local setup and connection

The primary screen is local-first. No ARRIS account, official app, protocol archive,
or Internet connection is needed by these local actions:

1. **Set up a router over Bluetooth** scans for the existing mAX GATT setup services,
   reads the selected unit's identity/state, and opens the existing guided setup.
   It stages local admin credentials and Wi-Fi settings, sends each confirmed phase
   once, then asks you to join Wi-Fi and verify a normal authenticated local login.
2. **Find ARRIS routers on this network** probes the connected Wi-Fi and Ethernet/LAN
   subnets without credentials and lets you select a matching local management API.
   Multiple active local networks are checked; targeting or connecting to a router binds
   requests to the network whose subnet matches that router. A LAN port with only a
   link-local IPv4 address (169.254.x.x), such as an unconfigured extender, is reported
   explicitly instead of being mistaken for a usable router network.
3. **Use an existing local admin login** asks only for the address, username and
   admin password. It discovers the certificate MAC, pins that key before login,
   reads the authenticated serial and routing mode, and saves the login using Android Keystore.
4. Tap a saved router to reconnect locally, including bridge mode when its admin
   API is reachable. Each router has a separate saved login. On startup and local
   network changes, a background check of saved addresses and local gateways selects the
   matching pinned router automatically across Wi-Fi and Ethernet/USB-C LAN adapters.
   No full subnet scan runs automatically. Disable automatic matching on the connection
   screen if desired. Changed bridge-mode addresses may need one manual scan. When
   several saved routers answer, the last selected router is preferred; otherwise choose
   one under Connections. The app does not equate Wi-Fi credentials with admin credentials.

Under **Your routers**, use **Name this router / network** to label a saved
connection, such as Home or Parents' house. The same saved connection can be
renamed from **Overview → Name this network**, or by holding its name there.
The name appears on its connection
button and the selected-router header. It is saved privately on this phone and
follows the router's identity across IP changes and refreshed credential files.
**Clear name** restores the serial-based label. These connection names are
separate from the physical node names in the mesh diagram.

Bluetooth bring-up is separate from local network management. Fresh routers may expose
only Bluetooth. **Offline factory setup is experimental and still needs spare-unit
validation**: the app makes no ARRIS requests, but firmware independence from ARRIS
services is not established. See [offline setup scope](../docs/offline-first-setup.md).

Optional account acquisition remains collapsed under **Optional account access**.
Opening it and signing in explicitly contacts ARRIS. It is not part of local setup.
The optional updater contacts GitHub only when requested or when automatic checks
have been enabled by the user. Existing explicit update preferences are retained.

### CFW Web GUI mode (W30 / W31 CFW)

On the connection screen, **Connect to CFW Web GUI (port 8080)** talks to the CFW Web GUI
JSON API at `http://<router>:8080/api.php` instead of the stock HTTPS API. The CFW
administrator login is separate from the stock LCA login. If the router is at first-run
setup the app creates the administrator login; otherwise it tries the saved encrypted CFW
credential and falls back to a sign-in dialog. The password is stored with Android Keystore
(`CfwCredentialStore`), and the session cookie plus per-session CSRF token live only in
memory. Signing out from **Connections** destroys the router session.

CFW mode uses the CFW palette (navy header, white panels, blue actions) and exposes every
CFW Web GUI page and option: **Network Map** (versions, memory/CPU, services, restore gate,
interfaces, routes, clients), **Mesh**, **Monitoring** (CPU/memory/temperature, interface
traffic, conntrack, ARP clients and radios), **Adaptive QoS / SQM** (including per-client
limits), **Firewall & Port Forwarding**, **DNS Director** (including blocklist and
per-client overrides), **WireGuard VPN** (including policy-routed clients), **Uptime Kuma**,
**LAN & WAN**, **Firmware & CFE**, **SSH Access**, **Scheduled Reboot**, **Administration**
(GUI settings, password change, typed-REBOOT confirmation, config backup sharing and
clipboard JSON restore), **System Log**, **Addons** and **Tools**. Feature pages support
enable/disable, every validated field, multi-line extra files (`dns.extra.conf`,
`dns.hosts`, `wg0.conf`, SSH authorized keys), Save Changes, Save & Apply and
Start/Stop/Restart/Run Status actions. Connected-client lists on the CFW Network and
Monitoring pages show the DHCP lease hostname next to each client's IP address, MAC
address, interface and type when the CFW router backend reports it.

**Firmware & CFE** includes a read-only **Check Stock Update Source** action that reads
the stock LCA `UPDATE_ALL` status/current version/upgrade version/source host through
the CFW Stock LCA bridge (sign in under Stock LCA Settings first). It never downloads,
uploads or installs firmware.

**Stock LCA Settings** in CFW mode signs in to the CFW Web GUI's optional stock bridge
(HTTPS port 50011) without leaving CFW mode. The stock password is sent once and not
stored; only the router-side temporary stock session cookie is kept. Allowlisted stock
categories (Wi-Fi, DHCP, routing, parental controls, LED/time, port forwarding,
reservations, blocked sites and more) open as validated editors, including add/edit/delete
for collection rules. Categories that duplicate an enabled CFW DNS, firewall/QoS service
are shown as **Managed by CFW** and cannot be edited there, so one effect has one control.
The same bridge session unlocks stock EasyMesh/HNC data on the Mesh page and the read-only
update-source check on Firmware & CFE. A separate action can still switch to the app's full
native stock connection mode; when that switch comes from CFW mode, stock editors owned by
enabled CFW DNS, firewall or QoS services stay hidden until the CFW service is disabled.

The **Mesh** page reports controller and daughter topology, parent links, radios/bands,
channel width/chanspec, SSID/BSSID, PHY type, backhaul PHY down/up rates and signal,
associated stations (RX/TX bitrate, nrate, timers) and clients. When the Stock LCA bridge
is signed in it also shows stock EasyMesh/HNC controller data: `LINKSPEEDBH` backhaul rates,
AutoOnboarding satellite inventory, hidden backhaul SSID, client-steering fields and
whether the stock HNC network map was returned. Link speeds are PHY rates reported by the
driver, not measured throughput. Daughter CPU temperatures appear only when a node reports
thermal data to the controller. **Open stock mesh and daughter-node pairing
tools** verifies the stock LCA login, pins its certificate, saves it encrypted and opens the
existing Mesh/WOBA tools to add a satellite. Stock LCA uses HTTPS port 50011 and keeps its
certificate pin; only the CFW port 8080 path uses cleartext HTTP.

### Satellite Bluetooth diagnostics: UPGRADING and missing identity

The official extender Bluetooth flow (SURFBoard Central `PairRouterSuccess*`) does not
read or require the serial (`aa04`) or WAN MAC (`aa05`) before writing the role and
backhaul. Arris Control likewise treats both as optional: it validates either value
when non-empty, ignores rejected/empty reads, rechecks any known value before each
stage, and otherwise binds the attempt to the selected BLE device, the `maxrouter`
application and the satellite's `OB`/`EXTENDER` role. If the serial is missing but the
WAN MAC is readable, controller join verification uses the WAN MAC. If both are
unavailable, the app snapshots the controller mesh before pairing and verifies the join
by a fresh before/after topology difference: exactly one new non-controller satellite
node in `NETWORKMAP_ALL` with a matching active `LINKSPEEDBH_ALL` association. It still
refuses writes when upgrade status (`aa13`)
reports `InProcess`/`Downloading` or when download progress (`aa12`) reports partial
progress (1-99%); a bare `UPGRADING` setup state with no active upgrade evidence is
treated as stale. A non-empty malformed serial/WAN MAC or an active upgrade blocks
without writing. Check the Selected satellite card and **View Bluetooth diagnostic log**:

- If `aa13` reports `InProcess`/`Downloading` or `aa12` shows partial progress, leave
  the satellite powered until the update finishes, then reconnect and inspect again.
- If `aa04`/`aa05` reads are rejected or empty, direct pairing still proceeds by
  BLE selection/application/role and verifies the join by the new-node mesh comparison.
  If the application or role is unreadable, or the unit is not in `OB`/`EXTENDER`
  mode, pairing remains blocked.
- Pairing writes never depend on `SETOBCOMPLETE`; do not use that command to bypass checks.
- If the `ab17` backhaul commit acknowledgement is lost (timeout, GATT drop or radio
  restart), the app does not retry it. It immediately checks the controller and keeps
  polling for up to 180 seconds (2-second checks for the first 30 seconds, then 5 seconds)
  because the commit may have applied even though the BLE reply was lost.
- After the join is verified, **4 - Finish onboarding and stop the pairing LED**
  can send `SETOBCOMPLETE` once over Bluetooth. Stock obagent keeps its Bluetooth
  onboarding service and OBAStatus pairing LED active until onboarding is marked
  complete. This optional final step matches SURFBoard Central's placement flow; it
  stops the pairing LED and disables the satellite's WOBA/onboarding Wi-Fi, without
  changing mesh membership, backhaul or Wi-Fi settings. It is never sent during pairing.
  For identity-less units paired before this verification existed, the same card can be
  unlocked manually only when Mesh already shows an active satellite and you confirm the
  selected EXTENDER is that node.

### Backhaul radio compatibility

Direct pairing also reads the controller backhaul radio from `WIFI_BH_ALL` and shows its
5 GHz channel, supported widths and auto-channel state in Step 2 and **Advanced & recovery**.
The check is read-only and uses the hidden backhaul entry (Radio.1 / `wl0`), not the main 5 GHz
`WIFI_5G_ALL` settings. Manual channel 149 with `20/40/80 MHz` and auto-channel off is reported
as compatible. Automatic channel selection, a DFS channel, a 160 MHz-capable radio, or missing
fields show a warning in Step 2 and in the pairing confirmation: a 2018 W31 satellite can
deauthenticate when the controller backhaul moves into DFS, so pin the controller backhaul to
manual channel 149 / 80 MHz first. The app does not change that radio setting; pairing writes,
the `ab13` readiness handshake and post-join `SETOBCOMPLETE` are unchanged.

If the satellite authenticates to the controller backhaul but never joins or its WAN stays
`DOWN`, Step 3 explains the live W31 recovery: power-cycle the satellite once (unplug about
10 seconds). Its saved `EXTENDER` role and backhaul persist, and a clean boot starts its extender
networking services. **Check controller mesh again** verifies the join without resending any
Bluetooth write. This recovery also covers a satellite that stayed in a bare setup-mode link
after the backhaul commit, even though its WPA2 authentication succeeded.

### WOBA local admin setup

Android 0.4.4 labels WOBA as **Initial admin setup / recovery**. Saved normal
admin credentials remain the ongoing connection path independently of the
onboarding flag. **Check or finish onboarding locally** reads fresh completion
and service flags over the normal API. Its reviewed completion request needs
the router's onboarding process, but no phone Bluetooth connection. If that
process is stopped, the app explains the limit and leaves normal settings usable.
See [0.4.4 details](../docs/android-0.4.4-changes.md).

**WOBA · inspect or establish local admin** opens the local onboarding API after
Bluetooth/network bring-up. Inspect identity, role, WAN/onboarding state and
firmware progress without normal admin credentials. A reviewed **OB_LCAINFO**
request can establish the local admin credential on the inspected W30 build,
followed by a separate normal login and protected identity/mode verification.
An encrypted pending credential and original certificate pin are retained before
the one write, so uncertain attempts can be verified after restart without
repeating setup. Completed onboarding returns **LoginNotApplicable**; the app
does not reset the router. W31 inspections are allowed but its credential-write
path is not yet enabled. [WOBA scope and new capabilities](../docs/woba-local-admin.md).

### Triangle mesh view and adding nodes

**Mesh and devices** draws up to eight known routers, with a triangle arrangement
for three nodes. All known routers also have accessible selection buttons below
the map. Tap a router to view its parent links, medium, directional PHY rates,
signal and the source of the report. More than eight routers remain available in
that list. A node in the satellite inventory alone does not establish its parent
or an active backhaul. Clients and radio/interface tree entries are excluded from
router nodes. Unknown links/rates are shown explicitly; the display is a timestamped
snapshot refreshed with **Refresh**, not a continuously measured speed test.

Backhaul association records are joined to a unique satellite MAC/backhaul MAC.
Only the mapped standard DOWNLINKRATE/UPLINKRATE values are converted from kbit/s;
proprietary TXRATE/RXRATE units are not guessed. Link rate is not throughput.

**Add a mesh node** is a four-step guided flow: **1 Select the new satellite**
(Bluetooth inspection, compact selected summary), **2 Pair the satellite** (controller
backhaul readiness is read automatically; masked passphrases prompt inline; optional
admin login and password overrides are under collapsed **Pairing options**; once writes
are sent the pair controls are hidden), **3 Verify the satellite joined** (automatic
polling with live inline progress, satellite WAN status and **Check controller mesh
again**, never resending Bluetooth writes), and **4 Finish onboarding and stop the
pairing LED** (only after a verified join or the guarded identity-less manual path).
A progress header marks completed, current and future steps; controller flags,
hidden-backhaul edits, optional discovery, diagnostics, a read-only satellite state
check and refresh are collapsed under **Advanced & recovery**. Direct pairing mirrors SURFBoard
Central 4.3.5: it reads the satellite's role, writes
`EXTENDER` only when the unit reports `OB` (confirming the role by read-back), then
waits for the same read-only readiness probe the official app uses (`ab13`, served by
`obagent` through CCSP/TR-181; retried read-only for up to 60 seconds before any
backhaul write), writes the controller's hidden backhaul SSID and password to
`ab13`..`ab1a` in 16-character fragments P14 → P11, and can optionally set the
satellite's local admin login through `SET:1`/`SET:2` and `ab1d`..`ab20`. It reads
the controller's `WIFI_BH_ALL` automatically when that firmware returns the
passphrase; if masked, enter the existing passphrase or set known backhaul
credentials first. **It never sends `SETOBCOMPLETE` during pairing**, never uses an
ARRIS account and never retries a lost write. Setting EXTENDER or enabling discovery
alone is not reported as a successful join: after the writes the app switches to
Step 3 immediately with live progress, polls the satellite's `aa11` WAN status
read-only over the same BLE link, and checks the controller network map and backhaul
table for up to 180 seconds, requiring a fresh topology entry with a matching active
backhaul association (or, when both identity reads were unavailable, exactly one new
node in the before/after mesh difference). If the satellite reports WAN UP but the
controller has not listed it, the result says the controller topology may still be
catching up. If the satellite reports WAN `DOWN`, the controller saw it authenticate and
drop, or it stays in a bare setup-mode link, Step 3 explains the live W31 recovery: power-cycle
the satellite once (unplug ~10 seconds), then tap **Check controller mesh again**. Saved
`EXTENDER` role and backhaul remain configured, and the clean boot starts extender networking
(DHCP/bridge); no Bluetooth write is resent. A lost or rejected `ab17` commit acknowledgement is treated as an
uncertain commit and verified rather than retried. After a verified join, a separate
optional finish step can send `SETOBCOMPLETE` once to stop the pairing LED and
Bluetooth onboarding service. The optional discovery controls use a reviewed,
single AUTO_WOBA write with stale/identity checks and read-back, with a 1-3600 second
timeout. Live pairing on a W31 was observed after `ab17`'s acknowledgement was lost;
portable tests cover the readiness handshake/timeout, exact fragment order, role
guards, commit-uncertain tracking, new-node verification and failure boundaries.

### Record a stalled onboarding state

On **Router over Bluetooth**, choose **Record state for 3 minutes (read-only)**.
The app makes a baseline of the known identity/firmware/status fields, then
sequentially samples role, onboarding state, WAN status, download progress and
upgrade status with a five-second pause between completed samples. It preserves
UTC timestamps, elapsed time, exact escaped UTF-8/hex, service properties and
explicit GATT rejection codes. Serial/MAC bytes are withheld and replaced by
consistent tokens within that capture; unknown/secret fields are never read.

**Stop and save capture** stays available during reads. Leaving the app also
stops recording and closes the connection. A partial report is saved privately
on the phone as each sample completes; **Open saved Bluetooth captures** is
available under More options and Bluetooth inspection after relaunch. Each recording
has its own dated file, so later attempts retain the earlier baseline. Copy/share
is user-started. This is an app read-only capture, not an HCI log of the official
app or a capture/decryption of router WAN traffic. UPGRADING alone does not prove
that firmware is downloading or that a cloud service is required.

### Individual Bluetooth commands

The inspection screen also offers **Set role…** (MAINAP or EXTENDER) and
**Send SETOBCOMPLETE…**. These experimental commands are separate from guided
provisioning and can be attempted with missing bootstrap identity or a reported
UPGRADING state. Each needs explicit confirmation showing the selected unit and
last reported state. It reconnects, checks the onboarding interface and all
previously known application/role/serial/WAN-MAC values, sends one acknowledged
write, attempts read-back, then disconnects. An incomplete write is never retried;
inspect the unit again before another attempt. If an update is really running,
changing onboarding may disrupt it. Use a spare unit and preserve the baseline.
An acknowledgement is not proof of completed setup. EXTENDER alone does not pair
a mesh; neither command installs firmware or contacts ARRIS services.

### Personal builds with the settings bundled

Public releases never include ARRIS's app client secret. If you build your own APK, you can bundle it so sign-in never needs SURFboard Central:

```sh
dotnet run --project Tests/Arris-Control.Tests.csproj -- --export-protocol /path/to/SURFboardCentral_4.3.5.xapk Android/protocol.local.json
dotnet publish Android/Arris-Control.Android.csproj -c Release -p:AndroidPackageFormats=apk -o artifacts
```

`Android/protocol.local.json` is plaintext and gitignored. Keep it and any APK built with it private. CI refuses to build if the file exists, and a self-test fails if a CI build embeds it.

Android Keystore credentials are bound to this app installation; clearing app data or uninstalling loses them. Backups and screenshots are disabled. Account fields allow password-manager autofill; router credentials do not. The router's certificate public key is pinned inside the encrypted credential at the first successful login; later connections refuse any other certificate before sending a credential. See **Router certificate pinning** in the main README.

## Find the router after an address change

Use **Scan for ARRIS routers** on the connection screen. The app checks private IPv4 addresses on the currently connected Wi-Fi/Ethernet subnet at port 50011 (24 probes at a time, up to 1024 addresses, with large networks limited to the device's /24). It requires a currently valid ARRIS-labelled device certificate with a MAC-shaped common name, then checks the fixed management API without credentials. A `SessionTimeout` response confirms that the API is present and requires login. Each result shows a short key fingerprint. Select one to fill the address; saved routers only connect to their pinned key, and first-time verification at a scanned address requires the key that was scanned.

The address field now applies to **saved-router reconnect** as well as account verification. Only a successfully authenticated address is persisted with the encrypted credential. Saved credentials do not require the SURFboard reference again. The installed-reference action runs off the UI thread, checks base and split APKs, and explains when the app is missing or its version does not expose the supported configuration.

## Features and limits

**New in this build:** band steering, DFS channels, Wi-Fi fast lane, static WAN IPv4, light-ring brightness, time zone and blocked websites. Each appears only when your router's firmware returns it. Wi-Fi channels are now a dropdown of valid channels per band, with DFS channels marked. **Tools and tests** runs a speed test from the router and renews the Internet (WAN) connection, each after a confirmation.

**Setup and mesh diagnostics** (under More options) surveys nearby Bluetooth devices for 10 seconds, lists units advertising the mAX setup services, and can map one unit's Bluetooth services and characteristics with their permissions. It reads only identity and state values (model, mode, setup state, WAN status, firmware). The encryption key, credential slots, router password and Wi-Fi passphrases are listed by presence only, never read, and nothing is written.

**Diagnostics** (in the section list) reads about 60 endpoints and reports which ones your firmware answers, with field names and safe values. Names, addresses, MACs, serials and passwords are replaced. It never writes anything. Use **Copy report** or **Share report** to send the output.

From that report, **Software access diagnostics** runs a separate authenticated
read-only sweep of login/web-interface configuration, remote access, vendor
information, cloud features and metrics. It reports whether the known groups
exist and describes their returned fields, with account values and whole secret
subtrees hidden. It does not enable services or expose configuration editors.
Some firmware will return Unsupported/InvalidOption for particular groups.

The app shares the Windows protocol and settings engine: status, mesh/client fields, bridge/bypass ON/OFF, Wi-Fi names/passwords, guest settings, DNS, DHCP, UPnP, reservations/forwarding, priority/QoS, parental-control enable and LED state. Only fields returned by the unit's firmware have editors. All returned nonsecret fields appear below the forms. Settings require a preview confirmation, fresh identity/current-value checks, and a single write with read-back. A lost save reply is reported as unknown and never retried.

Complete factory onboarding and live direct-Bluetooth satellite pairing remain unverified on physical hardware (the shared protocol and guards are tested offline). Account recovery, MFA challenges, firmware updates and full vendor-app parity are not implemented. A visible SSID that refuses association/IP assignment must be diagnosed separately; the app cannot contact a unit until the phone has a working local network connection.

## Build and verification

GitHub Actions builds on `main`, `codex/android`, relevant PRs and manual dispatch. Permanently signed push builds publish the latest stable Android release. The numbered `android-preview-N` tags are retained for updater compatibility. The workflow runs shared offline regressions, builds the APK, launches it on an Android 15 x86_64 emulator, and checks Android Keystore encryption and a real in-place update that retains an encrypted login. An emulator-host HTTPS router fixture verifies discovery, login/session cookies, address changes and reconnect. Publishing requires all checks and permanent signing.

The optional browser-interface experiment is available only from Software access
diagnostics. Review and confirm it separately. It changes only WEBUIENABLE on the
inspected W30 hardware/firmware and reads back the result; it does not promise a
working browser interface or shell. See [software-access notes](../docs/software-access.md).

Locally with .NET 10, JDK 21 and the Android SDK:

```sh
dotnet workload install android
dotnet run --project Tests/Arris-Control.Tests.csproj
dotnet publish Android/Arris-Control.Android.csproj -c Release -p:AndroidPackageFormats=apk -o artifacts
```

Public updater releases require the permanent signing key stored in GitHub Actions secrets. Unsigned-setup and pull-request builds use disposable keys for testing and are not published to the updater feed. Switching from an older disposable-key preview requires one final reinstall. See [permanent signing and update verification](UPDATES.md).

Shared tests use fictional credentials only. The Keystore smoke test also uses fictional data and performs no router/cloud requests. Passing CI establishes installation/startup/protocol behavior, not physical-router compatibility; live changes still need user testing.
