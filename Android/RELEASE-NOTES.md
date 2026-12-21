Android 0.5.1 removes the TOTP two-factor authentication UI from CFW mode (per request) and keeps the rest of the 0.5.0 feature set.

- CFW sign-in uses the normal administrator username/password only; no authenticator code field or two-factor setup controls.
- Includes persistent **Monitoring History**, **Outbound Notifications** with test webhook, **Stock LCA Settings** switch, and full current CFW Web GUI page parity: Monitoring, Mesh with stock EasyMesh/HNC data when signed in, QoS per-client limits, Firewall & Port Forwarding, DNS Director with blocklist/rebind/per-domain upstreams/per-client overrides, WireGuard with policy-routed clients and key-pair generation, SSH Access, Scheduled Reboot, LAN & WAN, Firmware & CFE, Administration backup/restore and typed reboot, Logs, Addons and Tools.
- CFW Web GUI/source also removes the TOTP endpoints and controls.

The manifest permits local cleartext HTTP for CFW port 8080; stock LCA remains HTTPS with certificate pinning. This build uses the existing package and permanent signing key; release checks cover shared regressions, Android compilation, emulator launch/Keystore smoke tests and in-place-update credential retention.
