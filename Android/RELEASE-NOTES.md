Android 0.4.9 expands the CFW Web GUI mode so it matches the current CFW Web GUI feature set.

**New CFW pages and controls**
- **Monitoring** - snapshot of CPU/load/temperature, memory, uptime, interface traffic counters, conntrack entries, ARP clients and wireless radio/station counts.
- **Firewall & Port Forwarding** - WAN TCP/UDP port forwards, DMZ host and WAN ICMP accept switch, using the same validated CFW backend configuration.
- **Scheduled Reboot** - weekday/time schedule in router local time using the CFW no-cron loop service.
- **QoS per-client limits** and **DNS per-client overrides / blocklist settings** are now editable through the existing CFW feature forms.
- **WireGuard VPN** gains the VPN Director-style `WG_POLICY_CLIENTS` field (per-client policy routing via table 51820) and an on-router key-pair generator (private key shown once, never stored/logged).
- **DNS Director** adds rebind protection/exceptions, per-domain upstreams, configurable cache size and blocklist refresh interval alongside per-client overrides.
- **Administration backup & restore** - share a non-secret configuration backup, or include secrets after an explicit warning; restore a `W30-CFW-ConfigBackup` JSON bundle pasted into the clipboard after confirmation. Allowlisted config paths only; services are not restarted automatically.

**CFW protocol/client**
- Shared `CfwClient` adds monitoring, backup and restore endpoints with offline protocol tests.
- Existing CFW mode keeps first-run setup, login/logout, cookie + CSRF sessions, encrypted CFW credentials and all prior pages (Network Map, Mesh, QoS/SQM, DNS Director, WireGuard, Uptime Kuma, SSH Access, LAN & WAN, Firmware & CFE, System Log, Addons, Tools).

The manifest continues to allow local cleartext HTTP for CFW port 8080; stock LCA remains HTTPS with certificate pinning. This build uses the existing package and permanent signing key; release checks cover shared regressions, Android compilation, emulator launch/Keystore smoke tests and in-place-update credential retention.
