Android 0.5.0 adds a per-node backhaul speed test.

Open a satellite (Mesh and devices → select it → Open selected satellite) and tap **Run backhaul speed test**. It measures the real throughput of that satellite's wireless link to the main router in both directions, using the router's built-in iperf3 test. This is actual throughput, not the link rate shown in the mesh diagram.

The test runs a few seconds each way and briefly loads the backhaul. It starts a test server on the main router and always stops it when finished, even if you cancel. The satellite's serial is checked first, each direction runs once, and nothing is retried. Still experimental and not yet verified on hardware; a satellite may refuse a request that doesn't come from the main router.

Everything from 0.4.9 is unchanged (the corrected satellite radio readout and fronthaul DFS target, satellite pages, Wi-Fi width/power, split DNS, time zone and other fixes). Details: docs/satellites.md.

Offline tests cover the forwarded start/poll/stop allowlist, both directions, the iperf3 result parsing and the server always being stopped. The release workflow compiles and launches the app; satellite features still need checking on a real mesh.
