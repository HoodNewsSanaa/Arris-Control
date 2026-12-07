Satellite pairing now sends the physical-access hash the firmware requires.

The "Use this unit as a mesh satellite" write (OB_SAT_CONFIGURATION) previously sent eight fields and omitted PHY_ACCESS_HASH. Checking the official SURFboard Central 4.3.5 app shows it reads the satellite's hash (woba_getData OB_PHYACCSSHASH_ALL, field PHYSICAL_ACCESS_HASH) and echoes it back in the config write as proof of local access — the firmware refuses the write without it, so provisioning silently failed. The app now reads that hash over the satellite's WOBA API and includes it in the one reviewed write (nine fields); it aborts with a clear message if the satellite does not report a hash. Everything else is unchanged: EXTENDER role only, one attempt per inspection, never retried, and the firmware's always-FAILURE reply is still reported as unverified for separate confirmation. Not yet verified on hardware.

Android 0.4.7 adds a local way to finish onboarding and makes DNS setup behave the way it reads.

**Finish onboarding without Bluetooth.** When a router is already the main router but its onboarding-complete marker is missing, the onboarding process is normally stopped and the old completion command cannot run. The onboarding screen now offers **Finish setup without the Bluetooth agent**, which uses the firmware's own Wi-Fi shutdown request: one reviewed write that marks onboarding complete and turns off the onboarding network. It does not change routing mode, network names, passwords or mesh membership, needs no reboot, and success is only reported after a fresh login confirms the completion flag. The previous Bluetooth-based path remains available where the onboarding process is running.

**DNS servers.** Entering IPv4 or IPv6 DNS server addresses while that family is set to Automatic now switches it to Manual in the same reviewed change instead of being refused or silently dropped; the review shows both the mode and the server change. Empty, partial and invalid entries produce specific messages with examples, the editor explains why the server field starts empty while a family is Automatic, and the mode choices say what Automatic and Manual each use. IPv4 and IPv6 stay independent.

Naming remains where you use it, and the previous backhaul-rate, DFS and band-steering fixes remain included.

This update uses the existing package and permanent signing key. Release checks cover shared regressions, Android compilation and launch, HTTPS/Keystore management and encrypted-login retention after an in-place update.

Normal local management and labels are not W30-specific, but W31 hardware has not been validated. WOBA credential setup and onboarding-completion writes remain restricted to the verified W30 firmware.
