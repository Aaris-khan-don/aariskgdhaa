# Aaris map, mobile HUD and gameplay audit

Baseline commit `a27f67da1cdacbefe048d0b95ee9daf8177a3da9`. The target is Unity 6000.3.26f1 and the saved 2 × 2 km offline island.

| Finding | Change |
| --- | --- |
| The rotating terrain radar had no full map or zone boundaries. Its edge glyphs used a separate range conversion that could put their artwork past the terrain circle. | Both views share an X/Z projection and one static terrain texture. Road centre lines and house landmarks come from the authored map layout. The mini map follows camera yaw and its arrow shows actor facing. The north-up overview accepts a waypoint tap. |
| The zone UI pointed at a centre rather than showing playable boundaries. | The blue boundary reads the director's current centre and radius. The white forecast reads the next safe circle. The local lens clips ring segments and the overview clips to the island rectangle. |
| Nearby rivals and parked vehicles had no tracked map markers. | The map samples the two existing close, sight-verified combat contacts and active, unoccupied nearby vehicles. Sound cues keep their existing expiry. Airdrop and waypoint markers use the same world mapping. The offline roster has no teammate markers. |
| The DRIVE touch area covered the right-hand weapon controls. Several tactical buttons also allowed the movement controller to claim the same touch as camera look. | DRIVE sits by the left thumb and EXIT remains on the right while seated. Gloo, grenade, medkit, map, bag and vehicle entry touches are captured by their UI. |
| The game had no bag overlay. There was no shared input transition for opening a panel. | The bag reads actual weapon slots, ammunition, health, protection and carried supplies. Opening either panel releases held pointers, buffered combat, ADS, healing and steering. Closing restores fresh input. |
| The main actions relied on silhouettes, the pickup label was abbreviated, and reload lacked a remaining-time display. | The buttons say FIRE, JUMP, CROUCH, LIE DOWN and SPRINT. The loot action says PICK UP. Reload shows tenths of a second while the real reload is in progress. |
| The medkit caption could miss a capacity-only change. Kills appeared in transient notifications, and protection was text-only. | Capacity changes refresh the medkit count. The match status includes the real kill tally. Helmet and armor show both durability and a proportional fill. |

## Validation

The Python HUD validator compares the runtime landmarks with the canonical layout and checks authored touch geometry across five safe-area configurations. Native Play Mode includes the map and bag checks when `AARIS_MAP_HUD_QA=1`. The overlay shader audit uses `Aaris.MapReview.Editor.AarisTacticalSystemsShaderQA.RunMobileOverlay` to exercise Android GLES3x and Vulkan clipping variants.

Temporary captures, logs and editor exports are kept outside the tracked project under `/tmp`. The editor-only evidence and handset measurements are recorded separately.
