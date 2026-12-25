# Implementation status

## Architecture

The project separates three responsibilities:

1. The pure generator accepts a catalog and configuration and produces
   deterministic placements.
2. Validation checks configuration, catalog compatibility, hashes, round trips,
   equipment requirements, uniqueness, and progression protection.
3. `DsrDataTool` reads and writes MSB/PARAM formats and performs guarded package
   activation and restore operations.

The scanner never invents missing IDs and the generator never writes directly to
the source installation. A catalog is a local snapshot of the selected game
files; source hashes prevent applying it to a different installation state.

## Implemented in 0.5.21

- Real catalog schema 15 with 18 maps, event and Lua AI sources, English item
  and boss names, and 2,192 enemy parts
- English FMG names for gifts, drops, shops, and starting equipment prevent
  Japanese internal parameter labels from leaking into seed reports
- Regular enemies use a count-preserving global permutation with no movement,
  size, navigation, AI, or difficulty matching; deterministic cross-map swaps
  cap each map at 30 unique regular models without creating or deleting sources
  instead of sampling with replacement or requiring reciprocal pairs
- All hostile regular slots participate, including dummy and event-controlled
  parts; friendly NPCs and invisible engine helpers remain protected
- Size, height, movement, navigation, AI type, and original difficulty are not
  placement constraints
- Area and progressive modes inherit destination combat stats; vanilla mode
  deliberately keeps the source enemy's original stats
- Invisible helper-only character resources are excluded from cross-map pools
- World items, gifts, enemy drops, and shops preserve their source multisets
  through deterministic permutations
- Spell entries in `ShopLineupParam` stay fixed so inventory spell identity and
  bonfire attunement remain aligned; spell rewards from item lots still shuffle
- Optional replacement-native loot keeps regular enemy drops with their source
  model when global enemy-drop randomization is off; boss rewards stay with
  their encounter
- Mimic conversions remove the chest and its treasure part, then wait for the
  mimic's death before awarding the chest's item lot exactly once; protected
  progression lots remain unchanged when their chest becomes a mimic
- Enemy, boss, and dragon placement accepts a separate enemy seed, allowing
  enemy-only rerolls while leaving item results unchanged
- Configurable enemy model exclusions leave banned models in their original
  slots and keep linked dragon units intact
- An optional progression-only item pool keeps protected progression items
  among protected progression locations
- The Lord Soul toggle places all four souls at protected world pickups, so a
  broken boss death or conditional drop cannot consume a required soul. The
  Lordvessel toggle also allows guaranteed, unconditional boss rewards.
  Conditional rewards such as the Leo Ring and random boss drops remain in the
  ordinary item pool and cannot receive progression items in this mode.
- Lord boss arenas also check their original reward lot after the victory flag
  and grant it if its unique acquisition flag is still unset. This covers
  missing vanilla-position rewards while preventing repeat grants.
- Lord Soul rewards are recognized by their GoodsParam IDs rather than
  localized display text; DLC progression world lots stay vanilla when the
  progression pool is isolated
- Progressive scaling uses permanent map events and SpEffect rows to add
  +10% max HP and outgoing damage per obtained milestone (two Bells, Lordvessel,
  and each of four Lord Souls)
- Per-seed `cheat-locations.txt` showing every randomized world item's original
  and randomized area and Item Lot ID, plus the boss assigned to every
  randomized encounter
- A detached interactive Command Prompt launcher, so stopping the server does
  not show Windows' localized batch-file termination question
- Scaled regular enemies inherit destination combat-scaling `SpEffect`s;
  portable bosses keep their own effects so arena-specific boss multipliers
  and hit reactions do not transfer between encounters
- Randomized boss AI is explicitly enabled when its health bar appears
- The Taurus bridge boss replacement activates from the region centered on the
  arena, rather than the neighboring Titanite Demon entrance region
- Boss models use a strict non-vanilla assignment, while duplicate parts and
  alternate-map copies of one encounter share the same replacement and name
- Only required cross-map Lua battle/logic scripts, matching goal records, and
  referenced globals are merged into each destination map's `luabnd`
- Transferable enemy FFX effects, textures, and effect models from map bundles
  are merged into the package's `CommonEffects` bundle so cross-map attacks
  remain visible, including Demonic Statue fire projectiles
- EMEVD instruction edits preserve parameter indices, and the adapted Asylum
  AI activation runs before the intro event terminates
- Cross-model event slots retain generic lifecycle commands, while animation,
  warp, and body-part actions tied to the original model are removed together
  with only their attached event-argument mappings
- Preset definitions and preset CLI/config handling have been removed
- 1,800+ hostile regular-enemy slots, including dummy and event-linked enemies
- `NpcParam` team classification that excludes friendly and neutral characters
- Unrestricted cross-map placement pools for eligible regular enemies
- Cross-model animation reset that prevents frozen bind poses and inactive AI
- Round-trip assertions that preserve every spawn transform and all unselected NPCs
- Ordinary event enable/disable references do not block cross-model enemies
- Deterministic multi-enemy permutation cycles with no eligible source reused
- A 30-character-model total budget per map includes regular enemies, bosses,
  dragons, protected NPCs, and helpers; unused MSB model declarations are
  pruned so asynchronous resource loading stays within stable Remastered limits
- Count-preserving swaps prefer maps with fewer copies of the incoming model,
  then spread repeated models across distant spawn points inside each map so
  random enemies do not form avoidable same-model clusters
- Area scaling copies combat-scaling `SpEffect`s from the destination for
  regular enemies. Portable bosses retain model-specific effects but inherit
  the destination's level multiplier, so late-game HP/defense scaling cannot
  leak into early encounters
- Moonlight Butterfly is excluded from the suspended upper Asylum Demon floor,
  where its flying collision can fall into the lower Stray Demon arena
- Bosses use a strict boss-only permutation; ordinary Anor Londo gargoyles
  cannot enter boss encounters
- Every boss destination receives a complete terrain-safe X/Y/Z position.
  Event-staged Taurus, Bell Gargoyle, Moonlight Butterfly, Ceaseless Discharge,
  and Asylum slots use explicit playable-arena points
- Dragons are isolated into boss-dragon and regular-dragon permutation groups;
  detachable parts and alternate encounter bodies follow their parent group
- Hydras use linked hydra-only body/head groups. Moonlight Butterfly,
  Ceaseless Discharge, Bed of Chaos, Four Kings, Super Ornstein, and
  Super Smough are distinct portable boss sources and destinations
- Pinwheel and Gwyndolin remain in the boss permutation as both destinations
  and replacement sources
- Gwyndolin in the first Asylum encounter uses two custom teleport regions at
  opposite ends of the upper arena, triggered by its native teleport animation.
  The Asylum Demon in Quelaag's arena receives a post-intro AI activation retry.
- Moonlight Butterfly remains eligible for Sif and Nito arenas. Its spawn is
  raised 1.5 units for the landing animation to settle onto those uneven floors
- Ornstein and Smough phase-two entities use the same randomized boss as their
  corresponding phase-one entity, preserving the vanilla transition in either
  kill order
- Portable boss replacements have destination-specific immortality instructions
  removed, so Seath's crystal mechanic cannot leave a replacement at 1 HP
- All 45 Humanity enemy slots participate in the regular permutation
- Sanctuary Guardian tails and all Centipede Demon removable parts follow
  their linked boss assignment
- Bell Gargoyles are not a restricted linked group. Their boss slots use the
  global boss permutation, while the staged extra body and both tail entities
  remain present instead of being disabled or killed
- Bed of Chaos body, core, and bug are reserved out of the regular-enemy
  permutation. Its victory-tracked core receives one boss replacement and the
  original helper entities are disabled. By default, the vanilla side-root and
  collapsing-floor progression remains active; an option restores the
  intact-floor behavior for a flat replacement-boss encounter
- First Asylum boss rooftop animation is replaced by a floor spawn
- Adapted Asylum intro explicitly enables replacement AI after arena entry
- The first three regular Asylum slots remain randomized with their
  tutorial-specific passive-until-attacked behavior.
- Male Ghost, Female Ghost, and Pisaca replacements use their canonical active
  combat brains instead of area-dependent ambush/defensive AI variants.
- Incompatible replacements for necromancer-linked skeletons do not inherit
  the skeleton resurrection effect or its parameterized immortality event.
  Other skeletons retain their original necromancer-linked events.
- Male and Female Ghost replacements receive per-placement `NpcParam` clones
  with `isGhost` disabled in every area, including New Londo, so they are
  vulnerable without a Transient Curse.
- Every changed regular enemy receives a per-placement `NpcThinkParam` clone:
  its movement and battle goals come from the randomized enemy, while battle,
  sight, and hearing distances come from the destination slot.
- The first three Asylum slots and the fifteen passive Hollows at New Londo's
  elevator entrance use race-free neutral PARAM rows and hostility events. AI
  is stopped and its target cleared during initialization, then restored to
  hostile only after the player attacks.
- Armored Tusk (`c3460`) is kept in its native encounter because that slot has
  model-specific EMEVD references that are not relocated with the model.
- Second-visit Asylum enemies retain event 11810350's disabled/enabled
  lifecycle. The Stray Demon slot remains disabled until the player reaches the
  lower arena region after the floor breaks. Before activation it is staged
  well below the map, then warped to the lower arena and assigned a new home
  point; even exceptionally tall replacements cannot clip through the upper
  floor. The Taurus slot remains disabled until the player reaches the bridge
  region beyond the fog wall.
- Per-placement boss `NpcParam` rows inherit the destination encounter's team.
  Bosses whose vanilla PARAM is neutral therefore
  become hostile and run their combat AI when moved to another arena.
- Boss activation clears model-specific standby state, forces enemy allegiance,
  enables AI, clears stale targets, and replans when the destination encounter
  begins. This covers Asylum Demon-family brains and Gwyn on the Butterfly bridge.
- The randomized occupant beside the Undead Parish bonfire keeps AI disabled
  until it is actually damaged, then clears standby state and becomes hostile.
- Portable boss bodies also emit a small EMEVD combat-activation event unless
  the destination already has deferred arena activation. The event enables AI
  and replans goals for replacements that otherwise spawn visible but idle.
- New Londo's two Masses of Souls use compact replacement archetypes that fit
  their low tunnels. Their twelve invisible attached Wisps are disabled for
  those replacements and remain excluded from the ordinary enemy pool.
- When a New Londo Ghost receives an ordinary enemy replacement, it is moved
  to an exact vanilla ground-enemy spawn and collision rather than offset from
  its wall/water position, preventing kill-plane deaths and free souls.
- Internal boss forms such as Super Ornstein and Super Smough are excluded from
  regular-enemy sources and enter the boss-only archetype permutation instead.
  The Hellkite bridge uses any non-boss member of the regular dragon pool at the
  bridge combat point and loading sector, removes the fly-in lifecycle and
  disables and stages its obsolete auxiliary body/tail entities below the map.
  Drake replacements use a ground-combat AI instead of a patrol-flight brain.
- Both transport-crow models and all zero-parameter dummy character slots are
  protected from the ordinary enemy permutation.
- Translucent Black Knight memory actors (`c2791`) are treated as technical
  scenery rather than enemies. They remain in their vanilla Kiln sequence and
  cannot replace combatants or be replaced in ordinary enemy locations.
- The first Asylum boss starts directly on its actual encounter floor and its
  vanilla rooftop warp is removed, preventing pre-fight fall damage. Portable
  Moonlight Butterflies retain flight, with a below-floor recovery event in
  each eligible boss arena.
- The first Asylum boss AI is enabled for the opening encounter, paused and
  stripped of its target by the vanilla side-gate closing flag, then enabled
  again only after the player traverses the upper boss fog gate.
- Portable seed files contain deterministic options, version, catalog fingerprint, and verified placement hash
- English-only launcher status, dependency, and failure messages
- Cross-map enemy model declarations and validated MSB round trips
- Explicit boss catalog with grounded, unrestricted replacement pools
- Boss health-bar name patching in EMEVD while preserving encounter entity IDs
- Per-slot scaled `NpcParam` clones for area and progressive scaling modes
- 527 world item lots, including 13 recognized progression lots
- Independent world-item, enemy, boss, class, gift, drop, and shop streams
- Progression-lot and acquisition-flag preservation
- Ground-item location flags remain persistent through death/reload; Firelink's
  recovery event follows the randomized location of each recoverable item
- Ten real starting classes from `CharaInitParam`
- Unique, requirement-compatible weapon matching without replacement
- Full named base-weapon and armor pools, per-slot armor randomization, and
  vanilla starting-item exclusion; character-creator and technical armor parts
  are excluded from class previews and starting gear
- Reinforced and infusion weapon IDs are excluded from starting lots; only the
  base item is safe for the Undead Asylum pickup flow
- Asylum floor pickups preserved separately from spawn equipment
- 20 NPC gift lots, hostile NPC drop lots, one-time drops, event-awarded
  boss/tail lots, and 392 shop rows
- Isolated packages containing changed MSBs, AI/event bundles, `GameParam`,
  and the hash-guarded common enemy-effect bundle when enemies are randomized
- Source and output hashes, round-trip validation, atomic install, backup,
  rollback, and guarded restore

## Protected entities

Friendly/neutral teams, human-NPC models, and invisible technical helper
characters are not randomized. Hostile regular enemies do not require
compatible movement, dimensions, vertical offset, pathing, AI type, original
difficulty, dummy status, or event linkage at their destination. Entity IDs are
preserved so generic enable/disable and encounter events continue to target the
slot. Actions that reference animations, warps, or body parts belonging to the
replaced model are removed. Dragon bodies and detachable parts use linked
dragon-only groups.

World-item payload fields are copied while each destination keeps its
acquisition flag. Progression protection recognizes key goods plus the
Covenant of Artorias and Orange Charred Ring. Embers, the Peculiar Doll,
Darkmoon Seance Ring, and ordinary accessories remain in the world-item
permutation. Havel's Ring is allowed in the shared pool but cannot land in DLC
world locations. The optional protected-item mode merges ordinary and protected
world lots into one global permutation. Dungeon Cell Key, Undead Asylum F2
East Key, Archive Prison Extra Key, Archive Tower Giant Cell Key, and Archive
Tower Giant Door Key are permanently excluded as both sources and destinations.
Shop rows
preserve price, stock, flags, and conditions while only the item ID is
redistributed within its item type.
The unfinished `Escape Death` miracle (Magic ID 5200) is excluded when
importing retail data and when generating from older compatible catalogs, so
it cannot appear as the in-game `?MagicName?` placeholder.

## Known limitations

- Boss replacement remains experimental. Replacements are grounded and the
  first Asylum encounter bypasses its model-specific rooftop animation, but
  some later arenas still contain bespoke cutscenes or geometry.
- Four Kings now contributes its main body to the boss permutation; its four
  event-created extra bodies are disabled so the encounter remains a single
  randomized boss lifecycle.
- Protected-item randomization can still produce progression softlocks; the
  optional separate progression pool limits protected items to protected
  progression locations. Only the two Asylum escape keys are permanently fixed.
- Progressive milestone effects are structurally validated during packaging,
  but still need in-game checks against unusual enemy types and boss phases.
- The project activates generated packages through direct, hash-guarded file
  replacement. Mod-loader packaging is not implemented.

Prototype data remains available for tests that run without the game. The real
catalog is always generated locally and is intentionally ignored by Git.
