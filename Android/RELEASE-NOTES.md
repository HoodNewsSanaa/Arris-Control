Android 0.5.11 adds controller backhaul radio preflight and LAN/Ethernet recovery fixes learned while pairing the second (2018) W31.

- **Backhaul radio preflight:** after Bluetooth inspection, Step 2 and **Advanced & recovery** show the 5 GHz backhaul radio from `WIFI_BH_ALL` (channel, supported widths and auto-channel state). Manual channel 149 with `20/40/80 MHz` and auto-channel off is reported as compatible with non-DFS mesh satellites.
- **Legacy W31 warning:** automatic channel selection, a DFS channel, a 160 MHz-capable radio, or missing radio fields adds a visible warning to Step 2 and the pairing confirmation. The warning explains that a legacy 2018 W31 can deauthenticate into DFS and to pin `Radio.1` / `wl0` to manual channel 149 / 80 MHz first.
- **Ethernet / USB-C LAN support:** router discovery, saved-router matching, reconnects and WOBA checks now bind to the Wi-Fi or Ethernet/LAN network whose subnet matches the target router. When both interfaces are active, a LAN address on the router subnet wins over an unrelated default Wi-Fi network. The connection status names `ETHERNET` or `WI-FI` accurately, and UI prompts cover both transports instead of assuming Wi-Fi.
- **Link-local extender LAN diagnosis:** a LAN port with only a link-local IPv4 address (169.254.x.x), such as an unconfigured extender (the second W31 behaved this way when the laptop was plugged into its LAN port), now gets an explicit message explaining that LAN/WOBA needs a router DHCP address and that direct Bluetooth pairing still works. It is no longer reported as a generic missing router.
- **Post-pair power-cycle recovery:** if the controller saw the satellite authenticate and drop, the satellite reports WAN `DOWN`, or it never bridges after pairing, Step 3 now explains the live 2018-W31 recovery: power-cycle the satellite once (unplug ~10 seconds) and tap **Check controller mesh again**. Saved role/backhaul remain; no Bluetooth write is resent.
- **Read-only and pairing-safe:** the radio check does not write the controller backhaul radio. Pairing still uses the reviewed single-attempt BLE writes, the `ab13` readiness handshake, commit-uncertain verification and separate post-join `SETOBCOMPLETE` only.
- **Tests:** portable tests cover manual 149 / 80 MHz, auto-channel, DFS, runtime DFS, 160 MHz, missing fields, `WIFI_BH_ALL` radio parsing, Ethernet/LAN subnet selection, link-local-only diagnosis and bounded candidates. The Android project builds cleanly.

Android 0.5.10 aligns direct satellite pairing with the official SURFBoard Central Bluetooth sequence and the stock `obagent` firmware, and fixes the Step 2 feedback gap.

- **Official readiness handshake before writes:** after the role switch and re-check, the app now performs the same read-only probe the official app does: it reads `ab13` (P11 backhaul SSID), which `obagent` serves through CCSP/TR-181. The probe is retried read-only for up to 60 seconds; backhaul credentials are not written until the satellite configuration service answers. This prevents early writes while the role switch/TR-181 backend is still coming up.
- **Satellite-side WAN confirmation:** while the controller mesh is polled, the app keeps the read-only BLE connection and polls `aa11` (WAN status). `UP` from the satellite is shown inline; controller mesh verification remains authoritative and continues if the BLE status becomes unavailable. Timeout messages now distinguish "satellite WAN UP, controller topology lagging" from "satellite backhaul/WAN has not come up".
- **No silent Step 2 wait:** immediately after the pairing writes are acknowledged (or the `ab17` commit acknowledgement is lost/rejected), the screen switches to Step 3 and shows a live inline spinner/status. Step 2 also shows live write progress while Bluetooth is connecting and sending. The controller poll now updates the visible card instead of only the off-screen top status line.
- **Commit-uncertain clarity:** a lost/rejected `ab17` acknowledgement includes the actual Bluetooth result in the status and advanced diagnostics, and still never retries a write.
- **Read-only satellite check:** **Advanced & recovery** can read the selected satellite's role, WAN status, current backhaul SSID slot, and firmware-version slots over Bluetooth without writing configuration or `SETOBCOMPLETE`.
- **Firmware findings:** stock `obagent` exposes `ab1b` (`PBHWiFiApply`), but the official app never writes it; writing `ab17` itself builds/applies `Device.WiFi.SSID.1.SSID` + `Device.WiFi.AccessPoint.1.Security.KeyPassphrase` and waits for `_wlrestart_`/radio readiness. `aa1a` (`SETOBCOMPLETE`) remains a separate post-join action.
- **Tests:** portable tests cover the `ab13` readiness retry/timeout (including that a timeout sends no backhaul writes), WAN status parsing, and the existing 19 write-failure boundaries; the Android project compiles cleanly.

Android 0.5.9 turns **Add a mesh node** into a clear four-step guided pairing flow.

- **Sequential progress header:** shows steps 1-4 (Select satellite, Pair over Bluetooth, Verify join, Finish onboarding), marking completed steps green, the current step highlighted, and future steps dimmed. Only the current step's controls are expanded.
- **Step 1 - Select satellite:** one primary **Find and inspect satellite over Bluetooth** action; after inspection the card becomes a compact summary with **Choose a different satellite**. The controller card clutter is removed from the main path.
- **Step 2 - Pair satellite:** automatically reads the controller's hidden backhaul after inspection and shows readiness inline. If the firmware masks the passphrase, the required password field appears directly in this step. Optional admin credentials and any password override live under collapsed **Pairing options**. The main button is a clear primary **Pair satellite**. After the writes are sent, the pair controls disappear so the writes cannot be resent blindly; clean failures stay inline for review.
- **Step 3 - Verify join:** automatic post-pair polling reports progress as Step 3 of 4. If the 180-second window expires without confirmation, the card explains the state and offers **Check controller mesh again** without resending Bluetooth writes.
- **Step 4 - Finish onboarding:** appears only after a verified join (or the guarded identity-less manual path), with a primary **Finish onboarding and stop pairing LED** action and a green completion state when acknowledged.
- **Advanced & recovery collapsed:** controller onboarding flags, changing the hidden backhaul credentials, optional controller discovery, Bluetooth diagnostics and full refresh moved behind **Show advanced & recovery options**, keeping the normal flow short.
- Pairing safety behavior is unchanged: each write is sent once, never retried after a lost acknowledgement, the `ab17` commit-uncertain path is verified on the controller, and `SETOBCOMPLETE` remains a separate post-join step.
- **Tests:** portable shared tests pass; the Android project compiles cleanly.

Android 0.5.8 makes direct satellite pairing respond to the actual join timing and recover cleanly from a lost backhaul-commit acknowledgement.

- **Lost `ab17` acknowledgement handled as uncertain, not failed:** `ab17` (P11 backhaul passphrase) commits the backhaul and makes the satellite restart its radio. Its BLE acknowledgement can fail even when the commit applied (observed live on W31). The app now records that the commit slot was attempted, never retries it, and immediately verifies the controller instead of reporting pairing as failed.
- **Faster, longer join tracking:** the app checks the controller immediately after the Bluetooth writes, then polls every 2 seconds for the first 30 seconds and every 5 seconds after that, for up to 180 seconds, with elapsed time in the status line.
- **Identity-less join verification:** when both serial and WAN MAC reads were rejected, the app snapshots the mesh before pairing and verifies the join by finding exactly one new non-controller satellite node in `NETWORKMAP_ALL` with a matching active `LINKSPEEDBH_ALL` association. Discovery-table entries, inactive links, client nodes and multiple new nodes are not accepted.
- **Finish onboarding to stop the pairing LED:** after a verified join, an optional separate step sends `SETOBCOMPLETE` once over Bluetooth. Stock `obagent` keeps its Bluetooth onboarding service and pairing LED active until onboarding is marked complete; this matches SURFBoard Central's placement flow, clears the pairing LED, and disables WOBA/onboarding Wi-Fi without changing mesh membership, backhaul or Wi-Fi settings. It is never part of pairing. For identity-less units already paired before automatic node-diff verification existed, the card can be unlocked manually only after confirming that Mesh shows the selected EXTENDER as an active satellite.
- **Bluetooth diagnostics:** the diagnostic log now records operation durations, failed/timed-out operations and stage markers (slot names only; values stay withheld).
- **Tests:** portable tests cover commit-uncertain tracking, new-node verification (positive, stale, unread, discovery-only, inactive, ambiguous and client-only cases), guarded one-shot completion, lost completion acknowledgement and trace redaction.

Includes Android 0.5.7 identity-optional pairing, 0.5.6 serial-optional MAC pairing, 0.5.5 hostname display and 0.5.4 direct satellite pairing.

Android 0.5.7 makes direct satellite pairing follow the official extender flow when the satellite rejects both identity reads.

- **Identity reads optional:** the official SURFBoard Central `PairRouterSuccess*` flow reads role, firmware versions and backhaul, but does not require the serial (`aa04`) or WAN MAC (`aa05`) reads before writing. Direct pairing now validates whichever of serial/WAN MAC is readable, ignores rejected/empty reads, and otherwise binds the attempt to the selected BLE device, `maxrouter` application and `OB`/`EXTENDER` role. A readable identity is still rechecked before every stage.
- **Join verification:** when serial is missing but WAN MAC is readable, controller verification uses WAN MAC. When both are unavailable, the app reports that automatic correlation is unavailable and tells the user to check Mesh for a new satellite node with active backhaul.
- **Upgrade guard:** only active upgrade evidence blocks pairing (`aa13` `InProcess`/`Downloading` or `aa12` partial progress 1–99%). A bare stale `UPGRADING` state no longer blocks; rejected upgrade/status reads are treated as no evidence, matching the official flow.
- **Tests:** portable tests cover rejected serial, rejected WAN MAC, rejected both identity reads, rejected status/upgrade reads, stale versus active upgrades, exact fragment order and all failure boundaries.

Includes Android 0.5.6 serial-optional MAC pairing, 0.5.5 hostname display and 0.5.4 direct satellite pairing.

Android 0.5.6 makes direct satellite pairing work when the satellite rejects the serial read.

- **Serial-optional direct pairing:** direct Bluetooth pairing now requires a readable WAN MAC (`aa05`) and uses the serial (`aa04`) when available. If a satellite firmware build rejects or returns an empty `aa04` during onboarding/upgrading, the app identifies the satellite by WAN MAC, rechecks that MAC before every stage and verifies the controller join by MAC as well. A wrong or missing WAN MAC still blocks all writes.
- **Stale UPGRADING handling:** a bare onboarding state of `UPGRADING` with a non-active upgrade status (for example `LatestSoftwareInstalled`) and no partial download progress no longer blocks direct pairing. `InProcess`/`Downloading` upgrade status, or `UPGRADING` with partial progress (1–99%), still refuses writes.
- **Tests:** portable tests cover serial-less pairing by MAC, wrong-MAC refusal, stale versus active upgrade states, and controller join verification without a serial.

Includes Android 0.5.5 CFW client hostname display, direct Bluetooth satellite pairing and all 0.5.3 parity fixes.

Android 0.5.5 shows client hostnames on the CFW Network and Monitoring pages.

- **Client hostnames:** CFW Network → Connected Clients and Monitoring → ARP Clients now display the DHCP lease hostname alongside the client's IP address, MAC address, interface and type. A missing hostname is shown as `-` instead of hiding the column. The Mesh clients list continues to use the same joined name data.
- **Requires matching CFW router backend:** the names come from the CFW Web GUI backend reading the stock DHCP lease file (`/data/udhcpd.leases`) and joining it with `/proc/net/arp`. Update the CFW backend/rootfs paired with this app for hostnames to appear (the app change alone only adds the display column).
- **Tests:** the CFW PHP unit suite covers stock lease-file discovery, lease parsing, newest-lease selection, ARP client hostname joining and Mesh host-map joining; the Android project compiles against the updated CFW pages.

Includes Android 0.5.4 direct Bluetooth satellite pairing and all 0.5.3 CFW/stock parity fixes.

Android 0.5.4 adds direct satellite pairing over Bluetooth.

- **Direct satellite pairing:** Mesh → Add a mesh node can now provision a new satellite without the satellite's default Wi-Fi password, phone LAN or manual WOBA reachability. It mirrors the official SURFboard Central 4.3.5 Bluetooth flow: inspect the satellite identity/role, switch `OB` → `EXTENDER` over `aa07` and confirm by read-back, write the controller's hidden backhaul SSID and passphrase in 16-character fragments (`ab16`..`ab13`, then `ab1a`..`ab17`, P14 → P11; P11 commits), and optionally set a new satellite local admin login (`SET:1`/`SET:2`, `ab20`..`ab1d`). It never sends `SETOBCOMPLETE` for pairing and never retries a lost acknowledgement.
- **Automatic controller backhaul read:** the app reads `WIFI_BH_ALL` from the connected controller and uses the stored hidden backhaul credentials automatically when the firmware returns the passphrase (the live W31 CFW does). If a firmware masks it, the user can enter the existing passphrase or publish known credentials with the existing backhaul card first; masked values are never guessed.
- **Join verification:** after the Bluetooth writes, the app polls the controller's network map and backhaul table and only reports a joined satellite when the selected serial/MAC has a fresh topology entry and matching active backhaul association. Optional discovery and the stock WOBA provisioning path remain available.
- **Tests and docs:** portable tests cover exact fragment order, empty-slot clearing, role read-back, optional admin writes, identity/upgrade/role/interface guards, cancellation, controller backhaul parsing (unmasked and masked) and all 19 lost-acknowledgement boundaries. Android compiles against the shared code. Live hardware pairing of the physical satellite remains to be confirmed; see `docs/satellite-pairing.md`.

Includes all Android 0.5.3 CFW/stock parity fixes.

Android 0.5.3 fixes remaining CFW/stock parity gaps found after 0.5.2.

- **Stock LCA bridge in CFW mode:** Stock LCA Settings now signs in to the CFW Web GUI's optional stock bridge without leaving CFW mode, with allowlisted category editors (including add/edit/delete for collection rules) and sign-out. Categories owned by an enabled CFW DNS, firewall or QoS service are shown as **Managed by CFW** and blocked, so one effect has one control. The bridge session also unlocks stock EasyMesh/HNC data on Mesh and the read-only update-source check on Firmware & CFE.
- **Stock EasyMesh / HNC data:** the CFW Mesh page now displays stock `LINKSPEEDBH` backhaul rates, AutoOnboarding satellite inventory, hidden backhaul SSID, client-steering fields and HNC map status when the bridge is signed in.
- **W31 time zone fix:** native stock mode now reads/writes `TIME_ALL` under the W31 `TIME` container and preserves `CONTAINER`/`TIMEZONE` metadata. The old `TIMEZONE` container mapping is removed.
- **Stock conflict guard in native stock mode:** switching from CFW mode to the native stock editor hides stock DNS, port-forwarding, device-priority and QoS editors when the matching CFW service is enabled, with a clear Managed by CFW notice.
- **Auth and dialog fixes:** a missing stock bridge session no longer appears as an expired CFW Web GUI session, and CFW reboot/stock sign-in dialogs now use readable high-contrast controls.
- **Tests:** shared tests cover `TIME_ALL` container resolution/write metadata, stock bridge status/schema/login/get/set/logout payloads and the distinct missing-stock-session error; release checks cover shared regressions, Android compilation, emulator launch/Keystore smoke tests and in-place-update credential retention.

Includes the 0.5.2 read-only **Check Stock Update Source** action, persistent Monitoring History, Outbound Notifications with test webhook, Stock LCA Settings, and CFW Web GUI page parity: Monitoring, Mesh, QoS per-client limits, Firewall & Port Forwarding, DNS Director, WireGuard with policy-routed clients and key-pair generation, SSH Access, Scheduled Reboot, LAN & WAN, Firmware & CFE, Administration backup/restore and typed reboot, Logs, Addons and Tools.

CFW sign-in remains the normal administrator username/password only; stock LCA remains HTTPS with certificate pinning. The manifest permits local cleartext HTTP for CFW port 8080. This build uses the existing package and permanent signing key.
