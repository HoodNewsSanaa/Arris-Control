Android 0.5.2 adds CFW parity for the read-only stock update-source check and keeps the 0.5.1 feature set.

- **CFW Firmware & CFE page:** new **Stock Update Source Check** card/button calls the CFW `firmware_check` API and displays stock update status, current/upgrade version, progress and source host. It is read-only (no download, upload or installation), requires an active Stock LCA bridge sign-in via Stock LCA Settings, and reports the server message.
- **Tests:** shared CFW client self-test covers the GET `firmware_check` request and read-only response shape; release checks cover shared regressions, Android compilation, emulator launch/Keystore smoke tests and in-place-update credential retention.
- CFW sign-in remains the normal administrator username/password only (no TOTP UI or code field); stock LCA remains HTTPS with certificate pinning.

Includes persistent Monitoring History, Outbound Notifications with test webhook, Stock LCA Settings switch, and CFW Web GUI page parity: Monitoring, Mesh with stock EasyMesh/HNC data when signed in, QoS per-client limits, Firewall & Port Forwarding, DNS Director, WireGuard with policy-routed clients and key-pair generation, SSH Access, Scheduled Reboot, LAN & WAN, Firmware & CFE, Administration backup/restore and typed reboot, Logs, Addons and Tools.

The manifest permits local cleartext HTTP for CFW port 8080; stock LCA remains HTTPS with certificate pinning. This build uses the existing package and permanent signing key.
