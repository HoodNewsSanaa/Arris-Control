Android 0.4.8 adds a CFW Web GUI mode alongside the existing stock ARRIS local connection.

**CFW Web GUI mode (W30/W31 CFW, HTTP port 8080).** The connection screen now has **Connect to CFW Web GUI (port 8080)**. First-run admin setup and normal sign-in are supported; the CFW administrator credential is separate from the stock ARRIS LCA login and is stored encrypted with Android Keystore on this phone. The session cookie and per-session CSRF token stay in memory; sessions are never shared with the stock connection.

**CFW-styled pages and all CFW options.** In CFW mode the app uses the navy-header/white-panel/blue-action palette from the CFW Web GUI and exposes:
- **Network Map** - CFW/stock versions, kernel, uptime, memory/RAM detail, CPU load/temperature, WAN/LAN, interfaces, routes, DNS, ARP clients, boot state, CFE rootfs gate and services.
- **Mesh** - detailed topology for the controller and daughter nodes, parent links, radios/bands (2.4/5/6 GHz, channel/width/chanspec), SSID/BSSID, PHY type, chain/base rate, backhaul links with PHY down/up rates and signal, associated stations with RX/TX bitrates, nrates and timers, mesh clients, and a sign-in path to the stock mesh/WOBA daughter-node pairing tools.
- **Adaptive QoS / SQM, DNS Director, WireGuard VPN, Uptime Kuma, SSH Access** - every field is editable (including enable/disable switches and multi-line files such as dnsmasq extra directives/hosts, wg0.conf and SSH authorized keys); Save Changes, Save & Apply, Start, Stop, Restart and Run Status call the same `cfw-ctl` actions as the Web GUI.
- **LAN & WAN, Firmware & CFE, Administration, System Log, Addons, Tools** - full read/diagnostic views, restore-copy verification, GUI settings save, administrator password change, typed-REBOOT confirmation, log tail viewer per source, add-on/file inventory and fixed read-only diagnostic tools.
- **SSH Access** - key-only Dropbear control (port, bind, WAN firewall switch, authorized OpenSSH public keys); private-key material is rejected and SSH cannot be enabled without at least one key.

**Mesh / daughter nodes.** The stock Mesh and devices section remains available, including **Add a mesh node** (WOBA/Bluetooth provisioning and backhaul credentials). In CFW mode the Mesh page's **Open stock mesh and daughter-node pairing tools** action verifies the stock local admin login, pins the router certificate, saves it encrypted, and opens that existing pairing flow. Physical daughter-node pairing still needs hardware validation; no daughter node is invented in the display.

**Earlier 0.4.7 changes remain included:** satellite provisioning sends `PHY_ACCESS_HASH`, local onboarding completion without the Bluetooth agent, and Automatic/Manual DNS handling.

The manifest now permits local cleartext HTTP for CFW port 8080; the stock API remains HTTPS-only with certificate pinning. Release checks include shared CFW protocol unit tests, Android launch/Keystore smoke tests and in-place-update retention using the existing permanent signing key.
