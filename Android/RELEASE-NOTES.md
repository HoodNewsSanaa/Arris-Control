Android 0.5.0 expands CFW mode to match the newest CFW Web GUI features.

**New in this build**
- **Persistent Monitoring History** - configure the CFW `monitor` history sampler and view the latest persisted `monitor.csv` rows on the Monitoring page.
- **Outbound Notifications** - configure the `WEBHOOK_URL`, timeout and service/reboot event switches, and send a test webhook from the app (URL/token never shown or logged).
- **TOTP two-factor authentication** - CFW sign-in accepts a 6-digit authenticator code when enabled; auto-login falls back to the sign-in dialog with a code field. Administration provides setup, enable and disable actions.
- **Stock LCA Settings** - a CFW page explains the stock bridge and can switch to the full stock ARRIS settings editors after verifying/pinning the stock local admin login separately from the CFW Web GUI login.
- **CFW Web GUI parity** for the current backend: Monitoring, Mesh with stock EasyMesh/HNC data when a stock session is active, QoS per-client limits, Firewall & Port Forwarding, DNS Director with blocklist/rebind/per-domain upstreams/per-client overrides, WireGuard with policy-routed clients and key-pair generation, SSH Access, Scheduled Reboot, LAN & WAN, Firmware & CFE, Administration backup/restore and typed reboot, Logs, Addons and Tools.

The manifest permits local cleartext HTTP for CFW port 8080; stock LCA remains HTTPS with certificate pinning. This build uses the existing package and permanent signing key; release checks cover shared regressions, Android compilation, emulator launch/Keystore smoke tests and in-place-update credential retention.
