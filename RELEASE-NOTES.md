Adds mesh-node management derived from the router's local API: node list with
serial/model/MAC/state, a pairing window that enables automatic onboarding
(`AUTO_WOBA`) and starts the satellite onboarding agent (`OB_SOBA_STATE`), live
polling for a new node, a stop control, and a fast-topology-update toggle
(`TOPOLOGY_UPDATE`). Every action is one confirmed request with validated fields
and no retry; offline tests cover the new validation and action paths, and the
WPF smoke test covers the mesh page fixture. Live add-node behavior still needs
validation on real hardware.

Automatically locates the selected router when its saved IP stops matching or
responding, including address changes after enabling bypass. Checks the saved
address first, then performs bounded local Wi-Fi/Ethernet discovery on port 50011.
Only a unique matching certificate is eligible for login; authenticated exact
serial and protected mode reads are required before selecting the new address.

Retains the updated address in a new encrypted credential profile, preserves old
versions, and updates the router selector/status. No cloud requests or router
settings writes are used for discovery. Interrupted settings writes are not retried.

Offline checks cover saved-address selection, moved addresses, subnet bounds,
public-address exclusion, ambiguous/missing matches, cancellation, and encrypted
payload preservation. Existing protocol, credential, settings, WPF and updater
checks remain. No live router settings were changed for this release. Native
live automatic reconnection and bridge-to-router recovery still need validation.