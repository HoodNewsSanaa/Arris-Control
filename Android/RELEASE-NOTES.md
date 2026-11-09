Android 0.4.9 fixes the satellite radio readout and the experimental DFS target.

The satellite page read the wrong radio. On W30/W31 the radios are: radio 1 = 5 GHz backhaul (the link whose rate shows in the mesh), radio 2 = 2.4 GHz, radio 3 = 5 GHz fronthaul (your client 5 GHz). The previous build read radio 2 and labelled the 2.4 GHz radio's 20/40 MHz as "5 GHz", so a satellite doing a fast 5 GHz backhaul could appear as "40 MHz".

Now **Read satellite radios** shows all three, each labelled by role (5 GHz fronthaul, 5 GHz backhaul, 2.4 GHz) with its channel, width and — for the 5 GHz radios — DFS state. The experimental DFS toggle now changes the **5 GHz fronthaul** radio (radio 3), the same radio the main router's DFS toggle controls, instead of the 2.4 GHz radio. The 5 GHz backhaul radio is shown for reference but not changed.

This is still experimental and untested on hardware; the satellite may refuse a change that doesn't come from the main router. The app checks the satellite's serial twice, sends one request, reads it back and never retries.

Everything else from 0.4.8 is unchanged: satellite pages through the main router, Wi-Fi channel width and power, split DNS fields, time zone and the other firmware-contract fixes. Details: docs/satellites.md.

Offline tests cover the corrected radio indices and labelling, the fronthaul-only DFS write, the forwarding allowlists and read-back. The release workflow compiles and launches the app; satellite features still need checking on a real mesh.
