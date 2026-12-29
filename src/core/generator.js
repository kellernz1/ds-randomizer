import { createHash } from "node:crypto";
import { createStream } from "./rng.js";
import { normalizeConfig, validateConfig } from "./config.js";
import {
  enemies,
  enemySlots,
  bosses,
  bossSlots,
  items,
  itemLocations,
} from "../data/prototype-data.js";

const byId = (values) => new Map(values.map((value) => [value.id, value]));
// Keep existing categories stable when a release adds an independent option.
// Fashion Souls has its own versioned stream below.
const EXISTING_STREAM_VERSION = "0.6.27";
const enemyStream = (config, name) =>
  createStream(config.enemySeed || config.seed, name, EXISTING_STREAM_VERSION);
const isEnemyBanned = (config, modelName) =>
  config.bannedEnemyModels.includes(String(modelName).toLowerCase());
// Retail NpcParam rows with drawType 2 and SpEffect 7100. Keep their slots
// as well as their archetypes out of the normal permutation when requested.
const gravelordNpcIds = new Set([
  120104, 206003, 206004, 206005, 224002, 227002, 228002, 237003, 238002, 239003,
  241005, 241006, 250032, 250033, 250053, 252001, 254013, 254014, 255043, 255044,
  256003, 256004, 256013, 256014, 257002, 257012, 257022, 266001, 269004, 270002,
  271002, 279060, 279061, 279062, 279063, 281001, 281101, 284003, 284004, 287001,
  287011, 290013, 290014, 291015, 293002, 293003, 295001, 324001, 333003,
  412001, 413004, 413014, 415001, 416001, 418001,
  ...Array.from({ length: 15 }, (_, index) => 349050 + index),
  ...Array.from({ length: 15 }, (_, index) => 349200 + index),
]);
const lordSoulGoodsIds = new Set([2500, 2501, 2502, 2503]);
// Selected boss reward lots participate in the progression pool. Even these
// rewards are not reliably awarded by every randomized encounter, so the
// Lordvessel and Lord Souls are separately restricted to world pickups.
const guaranteedBossProgressionLotIds = new Set([
  2560, 2580, 2630, 2640, 22300000, 22310000,
]);
const isLordSoulEntry = (entry) =>
  entry.category === 0x40000000 && lordSoulGoodsIds.has(Number(entry.itemId));
const isLordvesselEntry = (entry) =>
  entry.category === 0x40000000 && Number(entry.itemId) === 2510;
// These persistent pickups can be reached before placing the Lordvessel,
// without depending on a randomized key or a boss's conditional drop.
const earlyLordvesselLotIds = new Set([1010000, 1010140, 1020210]);
const dragonBodyModels = new Set([
  "c2300", // Titanite Demon
  "c2730", // Crossbreed Priscilla
  "c3420", // Undead Dragon
  "c3421", // Bounding Demon / Undead Dragon legs
  "c3430", // Hellkite Drake
  "c3520", // Drake
  "c5351", // Anor Londo Gargoyle (ordinary enemy)
  "c4510", // Black Dragon Kalameet
  "c5260", // Gaping Dragon
  "c5290", // Seath the Scaleless
]);
const linkedPartModels = new Set([
  "c2731", // Priscilla's tail
  "c3422", // Undead Dragon wing
  "c3431", // Hellkite tail
  "c3451", // Everlasting Dragon tail; its friendly parent stays protected
  "c3472", // Sanctuary Guardian tail
  "c3531", // Hydra heads
  "c4511", // Kalameet tail
  "c5201", "c5202", // Centipede Demon limbs
  "c5261", // Gaping Dragon tail
  "c5291", // Seath's tail
  "c5352", "c5353", // Gargoyle tails
  "c5400", "c5401", // Bed of Chaos linked encounter parts
]);
const internalHelperModels = new Set([
  "c3510", // Asylum transport crow
  "c3511", // Alternate transport-crow dummy
  // Translucent Black Knight memories in the Kiln are scenery-only actors.
  // Their NPC/AI parameter IDs look valid, but they have no combat lifecycle.
  "c2791",
  // Invisible Mass of Souls wisps are moved only by their explicit linked
  // group; standalone variants must never occupy an ordinary enemy slot.
  "c3501",
  // Egg-burdened hollows release several c3220 larvae at the same position.
  // These event-linked children must remain larvae rather than turning each
  // harmless parent into a cluster of unrelated hostile full-sized enemies.
  "c3220",
]);
const MAX_ENEMY_MODELS_PER_MAP = 30;
const staticBridgeDragonSpawn = Object.freeze({
  x: 9.144,
  y: 9.55,
  z: -48.007,
  collisionName: "h1113B1",
});
const staticBridgeCombatSourceByModel = new Map([
  ["c2300", "m13_00_00_00:c2300_0000"],
  ["c3420", "m16_00_00_00:c3420_0000"],
  ["c3520", "m16_00_00_00:c3520_0007"],
]);
const dragonNames = new Map([
  ["c2300", "Titanite Demon"],
  ["c2730", "Crossbreed Priscilla"],
  ["c3420", "Undead Dragon"],
  ["c3421", "Bounding Demon"],
  ["c3430", "Hellkite Drake"],
  ["c3520", "Drake"],
  ["c5351", "Anor Londo Gargoyle"],
  ["c4510", "Black Dragon Kalameet"],
  ["c5260", "Gaping Dragon"],
  ["c5290", "Seath the Scaleless"],
]);
const additionalBossNames = new Map([
  ["c3230", "Moonlight Butterfly"],
  ["c5230", "Bed of Chaos"],
  // The visible c5230 tree is not damageable outside its scripted arena. The
  // c5401 chaos bug is the encounter's real vulnerable body and is therefore
  // the portable representation used by the randomizer.
  ["c5401", "Bed of Chaos"],
  ["c5250", "Ceaseless Discharge"],
  ["c5320", "Dark Sun Gwyndolin"],
]);
const bossArchetypeNames = new Map([
  ["c2360:236001", "Super Smough"],
  ["c5271:527100", "Super Ornstein"],
]);
const additionalBossModels = new Set(additionalBossNames.keys());
const nonBossEncounterSlots = new Set([
  // The Anor Londo gargoyles reuse a boss model/parameter family but are
  // ordinary enemies without an encounter health bar.
  "m15_01_00_00:c5351_0000",
  "m15_01_00_00:c5351_0001",
  // Crystal Cave butterflies share the Moonlight Butterfly model family, but
  // they are ordinary patrol enemies and should remain in the enemy pool.
  "m17_00_00_00:c3230_0000",
  "m17_00_00_00:c3230_0001",
  "m17_00_00_00:c3230_0002",
]);
const additionalBossSlots = new Set([
  // Super Smough uses the phase-one model with distinct second-phase params,
  // so model-based boss detection alone cannot discover it.
  "m15_01_00_00:c2360_0001",
]);
const activeReplacementThinkParams = new Map([
  // Ambush/defensive variants depend on their vanilla area setup. Use each
  // model's ordinary combat brain when it is moved to an unrelated spawn.
  ["c2670", 267000], // Male Ghost
  ["c2680", 268000], // Female Ghost
  ["c3330", 333000], // Pisaca
  ["c2280", 228000], // Mushroom Child (non-ambush combat brain)
  ["c2300", 230000], // Titanite Demon (portable combat brain)
  ["c2780", 278000], // Mimic (awake combat brain; chest variants are event-bound)
]);
const forceCombatActivationModels = new Set([
  "c2280", "c2300", "c2670", "c2680", "c2780",
  // Skeleton variants can retain a dormant state outside their native maps.
  // Preserve each variant's own battle goal but wake it after streaming in.
  "c2900", "c2910", "c2920", "c2930", "c2940", "c2950", "c2960",
]);
const tangibleGhostModels = new Set(["c2670", "c2680"]);
const asylumPassiveSlots = new Set([
  "m18_01_00_00:c2500_0000",
  "m18_01_00_00:c2500_0001",
  // The second accessible Hollow in the opening cell corridor. The similarly
  // numbered c2500_0002 is the hostile Hollow above the rolling-boulder stairs.
  "m18_01_00_00:c2500_0005",
]);
const asylumStateManagedSlots = new Set([
  // Keep the opening corridor actors and the sealed-cell actors vanilla.
  // The remaining revisit enemies can be shuffled while event 11810350 still
  // controls their visibility; combat activation waits for the revisit flag.
  "m18_01_00_00:c2500_0012",
  "m18_01_00_00:c2500_0013",
  "m18_01_00_00:c2500_0014",
  "m18_01_00_00:c2500_0015",
  "m18_01_00_00:c2500_0016",
  "m18_01_00_00:c2500_0017",
]);
const newLondoPassiveSlots = new Set(
  Array.from(
    { length: 15 },
    (_, index) =>
      `m16_00_00_00:c2500_${String(index).padStart(4, "0")}`,
  ),
);
const additionalPassiveSlots = new Set([
  // The second Black Knight in the Kiln should observe the destination's
  // non-hostile opening behavior regardless of which enemy replaces it.
  "m18_00_00_00:c2790_0002",
  // The three non-hostile Hollows in the Sunlight Altar side room below
  // Hellkite's bridge use the passive 250006 AI in the retail map.
  "m10_01_00_00:c2500_0034",
  "m10_01_00_00:c2500_0038",
  "m10_01_00_00:c2500_0039",
]);
const parishBonfirePassiveSlots = new Set([
  // The Titanite Demon chamber is directly below the Undead Parish bonfire.
  // Replacements must not acquire the player through the floor or stairwell.
  "m10_01_00_00:c2300_0000",
]);
const eventBoundEnemyModels = new Set([
  "c3460", // Armored Tusk: native encounter has model-specific EMEVD references.
]);
const deferredBossActivationRegions = new Map([
  // The regions used by the vanilla battle events are beyond the fog gate and
  // below the collapsing Asylum floor respectively. Waiting on the event ID
  // itself is too late and can also expose the character for one load frame.
  // Retail region 1012896 is the boss battle-start volume immediately after
  // the entrance fog (x=50); 1012700 is instead near the far tower (x=0).
  // Hide and pause the replacement until the player enters the arena.
  ["m10_01_00_00:c2250_0000", { enter: 1012896 }],
  // The Butterfly is staged outside its bridge and the vanilla encounter
  // event does not reliably wake grounded replacement bosses. Activate them
  // only after the player crosses into the arena.
  ["m12_00_00_00:c3230_0000", { enter: 1202896 }],
  ["m12_00_00_01:c3230_0000", { enter: 1202896 }],
  [
    "m18_01_00_00:c2230_0000",
    { enter: 1812896, warp: 1812302 },
  ],
]);
const containedBossCombatRegions = new Map([
  // Keep the first Asylum boss visible in its encounter. Pause it when the
  // vanilla side gate closes behind the escaping player, and wake it only
  // after the upper boss fog has actually been traversed.
  [
    "m18_01_00_00:c2232_0000",
    { enter: 1812996, pauseFlag: 11810315, reentryFlag: 11815390 },
  ],
]);
const safeBossSpawnPositions = new Map([
  // The Asylum Demon encounter floor. The vanilla entity begins above this
  // point and enters through a model-specific drop event.
  ["m18_01_00_00:c2232_0000", { x: 3.41, y: 197.61, z: -23.1 }],
  // Keep the second Asylum boss far below both playable floors. Its activation
  // event warps it to region 1812302 only after the player reaches the lower
  // arena, preventing tall replacements from clipping through the upper floor.
  ["m18_01_00_00:c2230_0000", { x: 3.31, y: 100, z: -19 }],
  // Taurus starts inside the tower and normally jumps to the bridge through
  // a model-specific event. Replacements must begin directly on the bridge.
  [
    "m10_01_00_00:c2250_0000",
    { x: 1.16, y: 15.82, z: -114.34, rotationY: -73.54 },
  ],
  // The second Bell Gargoyle has a rooftop staging position.
  ["m10_01_00_00:c5350_0001", { x: 10.69, y: 48.92, z: 124.35 }],
  ["m10_01_00_00:c5350_0002", { x: 6.14, y: 48.92, z: 124.35 }],
  // The Butterfly and Ceaseless encounters also enter from event-controlled
  // off-arena positions in vanilla.
  [
    "m12_00_00_00:c3230_0000",
    { x: 196.12, y: 8.09, z: 62.25, rotationY: 27.37 },
  ],
  [
    "m12_00_00_01:c3230_0000",
    { x: 196.12, y: 8.09, z: 62.25, rotationY: 27.37 },
  ],
  [
    "m14_01_00_00:c5250_0000",
    { x: 396.14, y: -278.14, z: 74.56, rotationY: 130.84 },
  ],
  // The primary Four Kings body begins far below the actual combat plane and
  // rises through a model-specific animation. Portable replacements do not
  // use that animation, so place them directly on the plane used by the
  // remaining king bodies.
  [
    "m16_00_00_00:c5390_0000",
    { x: 12.22, y: -311, z: 8.09, rotationY: -88.32 },
  ],
]);

const bedOfChaosSafeSpawn = Object.freeze({
  x: 105.3,
  y: -51.6,
  z: 570.2,
  rotationY: 180,
});

const bossArchetypeKey = (slot) => {
  // The Bed destination uses the core entity watched by the vanilla victory
  // event, while its portable archetype remains the visible c5230 boss body.
  if (slot.id === "m14_01_00_00:c5401_0000") return "c5230:523000";
  return `${slot.modelName}:${slot.npcParamId}`;
};

function effectiveBossSlots(catalog) {
  const result = new Map(
    (catalog.bossSlots || [])
      .filter((slot) => !nonBossEncounterSlots.has(slot.id))
      .map((slot) => [slot.id, slot]),
  );
  for (const slot of catalog.enemySlots) {
    const modelId = Number(slot.modelName.slice(1));
    if (
      (additionalBossModels.has(slot.modelName) ||
        additionalBossSlots.has(slot.id)) &&
      !nonBossEncounterSlots.has(slot.id) &&
      !slot.dummy &&
      (slot.npcParamId === modelId * 100 || additionalBossSlots.has(slot.id)) &&
      slot.thinkParamId > 1000
    ) {
      result.set(slot.id, slot);
    }
  }
  const bedCore = catalog.enemySlots.find(
    (slot) => slot.id === "m14_01_00_00:c5401_0000",
  );
  if (bedCore) result.set(bedCore.id, bedCore);
  return [...result.values()];
}

function pickCompatibleEnemy(rng, slot, pool) {
  const sizeOrder = { small: 0, medium: 1, large: 2 };
  let candidates = pool.filter(
    (enemy) => sizeOrder[enemy.size] <= sizeOrder[slot.maxSize],
  );
  if (candidates.length === 0) candidates = pool;
  return candidates[rng.int(candidates.length)];
}

function randomizePrototypeEnemies(config) {
  if (!config.randomizeEnemies) return [];
  const rng = enemyStream(config, "enemies");
  const enemyIndex = byId(enemies);
  return enemySlots.map((slot) => {
    const replacement = pickCompatibleEnemy(rng, slot, enemies);
    return {
      slot: slot.id,
      map: slot.map,
      from: enemyIndex.get(slot.original).name,
      to: replacement.name,
      scaling: config.enemyScaling,
      areaTier: slot.areaTier,
    };
  });
}

function bossGrounding(slot, catalog) {
  const safePosition = safeBossSpawnPositions.get(slot.id) || slot.position;
  return {
    groundX: safePosition.x,
    groundY: safePosition.y,
    groundZ: safePosition.z,
    groundRotationY: safePosition.rotationY ?? slot.rotation.y,
  };
}

function portableBossGrounding(slot, catalog, replacementModel) {
  const grounding = bossGrounding(slot, catalog);
  if (replacementModel === "c3230") {
    // Start slightly above each arena's floor so the forced landing sequence
    // can settle cleanly even when the destination has uneven collision.
    grounding.groundY += 3;
  }
  return grounding;
}

function enemyPlacement(config, target, source, scaledNpcParamId, extra = {}) {
  const effectiveTargetThinkParamId =
    extra.targetThinkParamId ?? source.thinkParamId;
  const changed =
    source.modelName !== target.modelName ||
    source.npcParamId !== target.npcParamId ||
    effectiveTargetThinkParamId !== target.thinkParamId;
  const desiredInitialTeamType =
    extra.initialTeamType ?? target.teamType;
  const requiresTeamOverride =
    Number.isInteger(desiredInitialTeamType) &&
    source.teamType !== desiredInitialTeamType;
  return {
    slot: target.id,
    sourceSlot: source.id,
    sourceMap: source.mapId,
    map: target.mapId,
    entityId: target.entityId,
    from: `${target.modelName} [NPC ${target.npcParamId} / AI ${target.thinkParamId}]`,
    to: `${source.modelName} [NPC ${source.npcParamId} / AI ${source.thinkParamId}]`,
    modelName: target.modelName,
    targetModelName: source.modelName,
    sourceNpcParamId: target.npcParamId,
    sourceThinkParamId: target.thinkParamId,
    targetNpcParamId: source.npcParamId,
    targetThinkParamId: source.thinkParamId,
    targetBattleGoalId: source.battleGoalId,
    scaledNpcParamId:
      (config.enemyScaling === "vanilla" || !changed) &&
      extra.makeTangible !== true &&
      extra.removeSkeletonRevival !== true &&
      !requiresTeamOverride &&
      !(config.randomizeEnemyDrops && changed)
        ? null
        : scaledNpcParamId,
    changed,
    scaling: config.enemyScaling,
    ...(requiresTeamOverride
      ? { initialTeamType: desiredInitialTeamType }
      : {}),
    ...extra,
  };
}

function buildDragonPlan(config, catalog) {
  const bossSlotIds = new Set(effectiveBossSlots(catalog).map((slot) => slot.id));
  const slots = catalog.enemySlots;
  const byModel = (modelName, mapId = null) =>
    slots.filter(
      (slot) =>
        slot.modelName === modelName &&
        (!mapId || slot.mapId === mapId),
    );
  const unit = (id, bodies, parts = []) => ({ id, bodies, parts });
  const hellkiteBodies = byModel("c3430", "m10_01_00_00");
  const hellkitePrimary = hellkiteBodies.find(
    (body) => body.id === "m10_01_00_00:c3430_0000",
  );
  const hellkiteAuxiliary = hellkiteBodies.filter(
    (body) => body !== hellkitePrimary,
  );
  const hellkiteParts = byModel("c3431", "m10_01_00_00");
  const anorGargoyleBodies = byModel("c5351", "m15_01_00_00")
    .sort((left, right) => left.id.localeCompare(right.id));
  const anorGargoyleParts = byModel("c5353", "m15_01_00_00")
    .sort((left, right) => left.id.localeCompare(right.id));
  const hydras = ["m12_00_00_00", "m12_00_00_01", "m13_02_00_00"]
    .map((mapId) =>
      unit(
        `hydra-${mapId}`,
        byModel("c3530", mapId),
        byModel("c3531", mapId),
      ))
    .filter((entry) => entry.bodies.length && entry.parts.length === 7);
  const hydraHeadTemplate = byModel("c3531", "m12_00_00_00")
    .sort((left, right) => left.id.localeCompare(right.id));
  const isHydra = (entry) => entry.id.startsWith("hydra-");
  const simpleRegularDragons = [
    ...(hellkitePrimary
      ? [unit("hellkite-bridge", [hellkitePrimary], hellkiteParts)]
      : []),
    ...anorGargoyleBodies.map((body, index) =>
      unit(
        `anor-londo-gargoyle-${index}`,
        [body],
        anorGargoyleParts[index] ? [anorGargoyleParts[index]] : [],
      )),
    ...byModel("c2300").map((body) =>
      unit(`titanite-demon-${body.id}`, [body])),
    unit(
      "valley-undead-dragon",
      byModel("c3420", "m16_00_00_00"),
    ),
    ...byModel("c3520").map((body) => unit(`drake-${body.id}`, [body])),
    ...hydras,
    ...byModel("c3421", "m14_01_00_00").map((body) =>
      unit(`bounding-${body.id}`, [body])),
  ].filter((entry) => entry.bodies.length > 0);
  const units = [
    unit(
      "priscilla",
      byModel("c2730", "m11_00_00_00"),
      byModel("c2731", "m11_00_00_00"),
    ),
    unit(
      "painted-undead-dragon",
      byModel("c3420", "m11_00_00_00"),
      [
        ...byModel("c3421", "m11_00_00_00"),
        ...byModel("c3422", "m11_00_00_00"),
      ],
    ),
    unit(
      "kalameet",
      byModel("c4510", "m12_01_00_00"),
      byModel("c4511", "m12_01_00_00"),
    ),
    unit(
      "gaping-dragon",
      byModel("c5260", "m10_00_00_00"),
      byModel("c5261", "m10_00_00_00"),
    ),
    unit(
      "seath",
      byModel("c5290", "m17_00_00_00").filter(
        (body) => body.id === "m17_00_00_00:c5290_0001",
      ),
      byModel("c5291", "m17_00_00_00"),
    ),
  ].filter((entry) => entry.bodies.length > 0);

  const enabled = units.filter((entry) => {
    if (entry.bodies.concat(entry.parts).some((part) =>
      isEnemyBanned(config, part.modelName))) return false;
    const boss = entry.bodies.some((body) => bossSlotIds.has(body.id));
    return boss ? config.randomizeBosses : config.randomizeEnemies;
  });
  const assignments = new Map();
  const rng = enemyStream(config, "dragons");
  const isBossUnit = (entry) =>
    entry.bodies.some((body) => bossSlotIds.has(body.id));
  const poolKeys = new Set(enabled.map(
    (entry) => `${isBossUnit(entry) ? "boss" : "regular"}:${entry.parts.length}`,
  ));
  for (const poolKey of poolKeys) {
    const targets = enabled.filter(
      (entry) =>
        `${isBossUnit(entry) ? "boss" : "regular"}:${entry.parts.length}` ===
        poolKey,
    );
    const sources = shuffledWithoutFixedPoints(rng, targets);
    targets.forEach((target, index) => assignments.set(target.id, sources[index]));
  }

  const areaNames = new Map(
    (catalog.maps || []).map((map) => [map.id, map.name]),
  );
  const bossNames = catalog.bossNames || {};
  const result = { enemies: [], bosses: [], reservedSlotIds: new Set() };
  let enemyIndex = 0;
  let bossIndex = 0;
  if (config.randomizeEnemies && simpleRegularDragons.length > 1) {
    const simpleSources = shuffledWithoutNativeTitaniteDemon(
      rng,
      simpleRegularDragons,
    );
    simpleRegularDragons.forEach((target, index) => {
      const source = simpleSources[index];
      const targetBody = target.bodies[0];
      const shuffledSourceBody = source.bodies[0];
      const portableCombatSourceId =
        staticBridgeCombatSourceByModel.get(shuffledSourceBody.modelName);
      const sourceBody = portableCombatSourceId
        ? slots.find((slot) => slot.id === portableCombatSourceId) ??
          shuffledSourceBody
        : shuffledSourceBody;
      const targetIsHydra = isHydra(target);
      const sourceIsHydra = isHydra(source);
      const targetPosition = target.id === "hellkite-bridge"
        ? staticBridgeDragonSpawn
        : targetBody.position;
      const portableCollisionName = target.id === "hellkite-bridge"
        ? staticBridgeDragonSpawn.collisionName
        : targetBody.collisionName;
      const portableHydraEntityBase = 9_650_000 + index * 10;
      const placementExtra = sourceIsHydra && !targetIsHydra
        ? {
            compatibility: "portable-hydra-dragon-permutation",
            linkedDragonGroup: target.id,
            portableHydraGroup: true,
            entityId: portableHydraEntityBase,
            groundX: targetPosition.x,
            groundY: targetPosition.y,
            groundZ: targetPosition.z,
            targetCollisionName: portableCollisionName,
            forceCombatActivation: true,
            ...(target.id === "hellkite-bridge"
              ? {
                  staticBridgeDragon: true,
                  ...(config.randomizeEnemyDrops
                    ? { awardItemLotId: 34_310_000 }
                    : {}),
                }
              : {}),
          }
        : sourceIsHydra && targetIsHydra
          ? {
              compatibility: "linked-hydra-dragon-permutation",
              linkedDragonGroup: target.id,
              linkedEnemyGroup: target.id,
              // Each lake has its own authored combat distances and goals.
              // Keep those destination parameters when Hydras swap lakes.
              targetNpcParamId: targetBody.npcParamId,
              targetThinkParamId: targetBody.thinkParamId,
              targetBattleGoalId: targetBody.battleGoalId,
              forceCombatActivation: targetBody.entityId >= 0,
            }
          : target.id === "hellkite-bridge"
            ? {
                compatibility: "static-bridge-dragon-permutation",
                linkedDragonGroup: target.id,
                staticBridgeDragon: true,
                // The vanilla Hellkite actor is neutral until its fly-in
                // lifecycle changes allegiance. Static replacements skip that
                // lifecycle, so make the bridge occupant hostile immediately.
                initialTeamType: 0,
                forceCombatActivation: true,
                groundX: staticBridgeDragonSpawn.x,
                groundY: staticBridgeDragonSpawn.y,
                groundZ: staticBridgeDragonSpawn.z,
                targetCollisionName: staticBridgeDragonSpawn.collisionName,
                ...(config.randomizeEnemyDrops
                  ? { awardItemLotId: 34_310_000 }
                  : {}),
              }
            : {
                compatibility: "dragon-only-group-permutation",
                linkedDragonGroup: target.id,
                ...(forceCombatActivationModels.has(sourceBody.modelName) ||
                targetBody.modelName === "c2300"
                  ? {
                      // Some dragon slots have no event entity ID. Give the
                      // replacement one so its combat activation event can
                      // also wake portable Titanite Demons in those slots.
                      ...(targetBody.entityId < 0
                        ? { entityId: 9_850_000 + index }
                        : {}),
                      forceCombatActivation: true,
                    }
                  : {}),
              };
      if (
        sourceBody.modelName === "c2730" &&
        targetBody.mapId !== "m11_00_00_00"
      ) {
        placementExtra.preventInvisibility = true;
      }
      if (parishBonfirePassiveSlots.has(targetBody.id)) {
        Object.assign(placementExtra, {
          compatibility: "passive-parish-bonfire-permutation",
          passiveUntilAttacked: true,
          holdAiUntilAttacked: true,
          initialTeamType: 2,
          baseThinkParamId: sourceBody.thinkParamId,
          destinationThinkParamId: targetBody.thinkParamId,
          // Keep passive dragon AI clones out of the 9,700,000 range used by
          // deferred boss arenas (Taurus, Butterfly, and Stray Demon).
          targetThinkParamId: 9_750_000 + enemyIndex,
          preserveDestinationPerception: true,
        });
        delete placementExtra.forceCombatActivation;
      }
      result.reservedSlotIds.add(targetBody.id);
      result.enemies.push(enemyPlacement(
        config,
        targetBody,
        sourceBody,
        9_150_000 + enemyIndex++,
        placementExtra,
      ));

      if (targetIsHydra) {
        target.parts.forEach((targetPart, partIndex) => {
          result.reservedSlotIds.add(targetPart.id);
          if (sourceIsHydra) {
            const sourcePart = source.parts[partIndex];
            result.enemies.push(enemyPlacement(
              config,
              targetPart,
              sourcePart,
              9_150_000 + enemyIndex++,
              {
                compatibility: "linked-hydra-dragon-permutation",
                linkedDragonGroup: target.id,
                linkedEnemyGroup: target.id,
                targetNpcParamId: targetPart.npcParamId,
                targetThinkParamId: targetPart.thinkParamId,
                targetBattleGoalId: targetPart.battleGoalId,
                forceCombatActivation: targetPart.entityId >= 0,
              },
            ));
          } else {
            result.enemies.push(enemyPlacement(
              config,
              targetPart,
              targetPart,
              null,
              {
                compatibility: "disabled-native-hydra-head",
                linkedDragonGroup: target.id,
                linkedEnemyGroup: target.id,
                disableEntity: true,
                groundX: targetPart.position.x,
                groundY: -1000,
                groundZ: targetPart.position.z,
              },
            ));
          }
        });
      } else if (sourceIsHydra) {
        const templateBody = hydras[0].bodies[0];
        source.parts.forEach((sourcePart, partIndex) => {
          const templatePart = hydraHeadTemplate[partIndex];
          const offset = {
            x: templatePart.position.x - templateBody.position.x,
            y: templatePart.position.y - templateBody.position.y,
            z: templatePart.position.z - templateBody.position.z,
          };
          const yawDelta =
            (targetBody.rotation.y - templateBody.rotation.y) * Math.PI / 180;
          const rotatedX =
            offset.x * Math.cos(yawDelta) - offset.z * Math.sin(yawDelta);
          const rotatedZ =
            offset.x * Math.sin(yawDelta) + offset.z * Math.cos(yawDelta);
          const syntheticName = `dsr_hydra_${index}_${partIndex}`;
          result.enemies.push({
            ...enemyPlacement(
              config,
              {
                ...templatePart,
                id: `${targetBody.mapId}:${syntheticName}`,
                mapId: targetBody.mapId,
                name: syntheticName,
                entityId: portableHydraEntityBase + partIndex + 1,
                collisionName: portableCollisionName,
                position: {
                  x: targetPosition.x + rotatedX,
                  y: targetPosition.y + offset.y,
                  z: targetPosition.z + rotatedZ,
                },
                rotation: {
                  ...templatePart.rotation,
                  y: targetBody.rotation.y +
                    (templatePart.rotation.y - templateBody.rotation.y),
                },
              },
              sourcePart,
              9_150_000 + enemyIndex++,
              {
                compatibility: "synthetic-linked-hydra-head",
                linkedDragonGroup: target.id,
                linkedEnemyGroup: target.id,
                portableHydraGroup: true,
                syntheticEnemy: true,
                entityId: portableHydraEntityBase + partIndex + 1,
                groundX: targetPosition.x + rotatedX,
                groundY: targetPosition.y + offset.y,
                groundZ: targetPosition.z + rotatedZ,
                groundRotationY: targetBody.rotation.y +
                  (templatePart.rotation.y - templateBody.rotation.y),
                targetCollisionName: portableCollisionName,
                forceCombatActivation: true,
              },
            ),
            sourceSlot: hydraHeadTemplate[partIndex].id,
            sourceMap: hydraHeadTemplate[partIndex].mapId,
          });
        });
      } else {
        target.parts.forEach((targetPart, partIndex) => {
          result.reservedSlotIds.add(targetPart.id);
          const sourcePart = source.parts[partIndex];
          if (sourcePart) {
            result.enemies.push(enemyPlacement(
              config,
              targetPart,
              sourcePart,
              9_150_000 + enemyIndex++,
              {
                compatibility: "linked-dragon-part-permutation",
                linkedDragonGroup: target.id,
              },
            ));
          } else {
            result.enemies.push(enemyPlacement(
              config,
              targetPart,
              targetPart,
              null,
              {
                compatibility: "disabled-unmatched-dragon-part",
                linkedDragonGroup: target.id,
                disableEntity: true,
                groundX: targetPart.position.x,
                groundY: -1000,
                groundZ: targetPart.position.z,
              },
            ));
          }
        });
        if (source.parts.length > target.parts.length) {
          const sourceBodyTemplate = source.bodies[0];
          source.parts.slice(target.parts.length).forEach(
            (sourcePart, sourcePartIndex) => {
              const partIndex = target.parts.length + sourcePartIndex;
              const offsetX = sourcePart.position.x - sourceBodyTemplate.position.x;
              const offsetY = sourcePart.position.y - sourceBodyTemplate.position.y;
              const offsetZ = sourcePart.position.z - sourceBodyTemplate.position.z;
              const yawDelta =
                (targetBody.rotation.y - sourceBodyTemplate.rotation.y) * Math.PI / 180;
              const rotatedX =
                offsetX * Math.cos(yawDelta) - offsetZ * Math.sin(yawDelta);
              const rotatedZ =
                offsetX * Math.sin(yawDelta) + offsetZ * Math.cos(yawDelta);
              const syntheticEntityId = 9_660_000 + index * 10 + partIndex;
              const syntheticName = `dsr_dragon_part_${index}_${partIndex}`;
              result.enemies.push({
                ...enemyPlacement(
                  config,
                  {
                    ...sourcePart,
                    id: `${targetBody.mapId}:${syntheticName}`,
                    mapId: targetBody.mapId,
                    name: syntheticName,
                    entityId: syntheticEntityId,
                    collisionName: targetBody.collisionName,
                    position: {
                      x: targetPosition.x + rotatedX,
                      y: targetPosition.y + offsetY,
                      z: targetPosition.z + rotatedZ,
                    },
                    rotation: {
                      ...sourcePart.rotation,
                      y: targetBody.rotation.y +
                        (sourcePart.rotation.y - sourceBodyTemplate.rotation.y),
                    },
                  },
                  sourcePart,
                  9_150_000 + enemyIndex++,
                  {
                    compatibility: "synthetic-linked-dragon-part",
                    linkedDragonGroup: target.id,
                    syntheticEnemy: true,
                    entityId: syntheticEntityId,
                    groundX: targetPosition.x + rotatedX,
                    groundY: targetPosition.y + offsetY,
                    groundZ: targetPosition.z + rotatedZ,
                    groundRotationY: targetBody.rotation.y +
                      (sourcePart.rotation.y - sourceBodyTemplate.rotation.y),
                    targetCollisionName: targetBody.collisionName,
                  },
                ),
                sourceSlot: sourcePart.id,
                sourceMap: sourcePart.mapId,
              });
            },
          );
        }
      }
    });
    for (const auxiliary of hellkiteAuxiliary) {
      result.reservedSlotIds.add(auxiliary.id);
      result.enemies.push(enemyPlacement(
        config,
        auxiliary,
        auxiliary,
        null,
        {
          compatibility: "disabled-hellkite-flight-auxiliary",
          linkedDragonGroup: "hellkite-bridge",
          disableEntity: true,
          groundX: auxiliary.position.x,
          groundY: -1000,
          groundZ: auxiliary.position.z,
        },
      ));
    }
  }
  for (const target of enabled) {
    const source = assignments.get(target.id);
    [...target.bodies, ...target.parts].forEach((slot) =>
      result.reservedSlotIds.add(slot.id),
    );
    target.bodies.forEach((targetBody, index) => {
      const sourceBody = source.bodies[index % source.bodies.length];
      const isBoss = bossSlotIds.has(targetBody.id);
      const extra = isBoss
        ? {
            originalBossName:
              bossNames[targetBody.modelName] ||
              dragonNames.get(targetBody.modelName) ||
              targetBody.modelName,
            randomizedBossName:
              bossNames[sourceBody.modelName] ||
              dragonNames.get(sourceBody.modelName) ||
              sourceBody.modelName,
            encounterLocation: {
              area: areaNames.get(targetBody.mapId) || targetBody.mapId,
              map: targetBody.mapId,
              slot: targetBody.name,
            },
            compatibility: "grounded-dragon-group-permutation",
            ...bossGrounding(targetBody, catalog),
            linkedDragonGroup: target.id,
            forceCombatActivation: targetBody.entityId >= 0,
            // Dragon-family bosses use the separate linked body/tail planner,
            // but their destination arena can still apply model-specific
            // protection. Seath's crystal event, for example, makes entity
            // 1700800 immortal and leaves its replacement at 1 HP unless the
            // destination lifecycle is sanitized like every other boss.
            portableBossSanitization:
              targetBody.modelName !== sourceBody.modelName ||
              targetBody.npcParamId !== sourceBody.npcParamId,
          }
        : target.id === "hellkite-bridge"
        ? {
            compatibility: "static-bridge-dragon-permutation",
            linkedDragonGroup: target.id,
            staticBridgeDragon: true,
            initialTeamType: 0,
            groundX: staticBridgeDragonSpawn.x,
            groundY: staticBridgeDragonSpawn.y,
            groundZ: staticBridgeDragonSpawn.z,
            targetCollisionName: staticBridgeDragonSpawn.collisionName,
            forceCombatActivation: targetBody.entityId >= 0,
            ...(config.randomizeEnemyDrops
              ? { awardItemLotId: 34_310_000 }
              : {}),
          }
        : {
            compatibility: "dragon-only-group-permutation",
            linkedDragonGroup: target.id,
            forceCombatActivation: targetBody.entityId >= 0,
          };
      if (
        sourceBody.modelName === "c2730" &&
        targetBody.mapId !== "m11_00_00_00"
      ) {
        extra.preventInvisibility = true;
      }
      const placement = enemyPlacement(
        config,
        targetBody,
        sourceBody,
        isBoss ? 9_250_000 + bossIndex++ : 9_150_000 + enemyIndex++,
        extra,
      );
      (isBoss ? result.bosses : result.enemies).push(placement);
    });
    target.parts.forEach((targetPart, index) => {
      const sourcePart = source.parts[index];
      result.enemies.push(enemyPlacement(
        config,
        targetPart,
        sourcePart,
        9_150_000 + enemyIndex++,
        {
          compatibility: "linked-dragon-part-permutation",
          linkedDragonGroup: target.id,
        },
      ));
    });
  }

  if (config.randomizeBosses) {
    const linkedBossRng = createStream(
      config.seed,
      "linked-bosses",
      EXISTING_STREAM_VERSION,
    );
    const linkedBosses = [
      unit(
        "sanctuary-guardian",
        byModel("c3471", "m12_01_00_00"),
        byModel("c3472", "m12_01_00_00"),
      ),
      unit(
        "centipede-demon",
        byModel("c5200", "m14_01_00_00"),
        [
          ...byModel("c5201", "m14_01_00_00"),
          ...byModel("c5202", "m14_01_00_00"),
        ],
      ),
    ].filter((entry) => entry.bodies.length && entry.parts.length);
    const linkedBossSources = shuffledWithoutFixedPoints(
      linkedBossRng,
      linkedBosses,
    );
    linkedBosses.forEach((target, unitIndex) => {
      const source = linkedBossSources[unitIndex];
      [...target.bodies, ...target.parts].forEach((slot) =>
        result.reservedSlotIds.add(slot.id),
      );
      target.bodies.forEach((targetBody, index) => {
        const sourceBody = source.bodies[index % source.bodies.length];
        const isBossSlot = bossSlotIds.has(targetBody.id);
        const placement = enemyPlacement(
          config,
          targetBody,
          sourceBody,
          isBossSlot
            ? 9_300_000 + bossIndex++
            : 9_350_000 + enemyIndex++,
          isBossSlot
            ? {
                originalBossName:
                  bossNames[targetBody.modelName] || targetBody.modelName,
                randomizedBossName:
                  bossNames[sourceBody.modelName] || sourceBody.modelName,
                encounterLocation: {
                  area: areaNames.get(targetBody.mapId) || targetBody.mapId,
                  map: targetBody.mapId,
                  slot: targetBody.name,
                },
                compatibility: "grounded-linked-boss-group-permutation",
                ...bossGrounding(targetBody, catalog),
                linkedEnemyGroup: target.id,
                forceCombatActivation: targetBody.entityId >= 0,
              }
            : {
                compatibility: "grounded-linked-boss-auxiliary",
                ...bossGrounding(targetBody, catalog),
                linkedEnemyGroup: target.id,
              },
        );
        (isBossSlot ? result.bosses : result.enemies).push(placement);
      });
      target.parts.forEach((targetPart, index) => {
        const sourcePart = source.parts[index % source.parts.length];
        result.enemies.push(enemyPlacement(
          config,
          targetPart,
          sourcePart,
          9_350_000 + enemyIndex++,
          {
            compatibility: "linked-boss-part-permutation",
            linkedEnemyGroup: target.id,
          },
        ));
      });
    });

    const bedVisualBodies = byModel("c5230", "m14_01_00_00");
    const bedArmBodies = byModel("c5400", "m14_01_00_00");
    const bedCoreBodies = byModel("c5401", "m14_01_00_00");
    [...bedVisualBodies, ...bedArmBodies].forEach((slot) =>
      result.reservedSlotIds.add(slot.id),
    );
    for (const part of [...bedVisualBodies, ...bedArmBodies]) {
      result.enemies.push(enemyPlacement(config, part, part, null, {
        compatibility: "disabled-bed-of-chaos-script-part",
        linkedEnemyGroup: "bed-of-chaos",
        disableEntity: true,
        killDisabledEntity: true,
      }));
    }

    const fourKingBodies = byModel("c5390", "m16_00_00_00")
      .sort((left, right) => left.id.localeCompare(right.id));
    for (const part of fourKingBodies.slice(1)) {
      result.reservedSlotIds.add(part.id);
      result.enemies.push(enemyPlacement(config, part, part, null, {
        compatibility: "disabled-extra-four-kings-body",
        linkedEnemyGroup: "four-kings",
        disableEntity: true,
        killDisabledEntity: true,
      }));
    }
    // The core entity (1410802) is retained as the Bed destination because the
    // vanilla victory event watches it. The general boss planner replaces its
    // model and parameters and places it on the intact arena floor.
  }
  return result;
}

function buildMassOfSoulsPlan(config, catalog) {
  if (!config.randomizeEnemies) {
    return { placements: [], reservedSlotIds: new Set() };
  }
  const slotsById = new Map(catalog.enemySlots.map((slot) => [slot.id, slot]));
  const group = (index, wispStart) => {
    const ids = [
      `m16_00_00_00:c3500_000${index}`,
      ...Array.from(
        { length: 6 },
        (_, offset) =>
          `m16_00_00_00:c3501_${String(wispStart + offset).padStart(4, "0")}`,
      ),
    ];
    return ids.map((id) => slotsById.get(id)).filter(Boolean);
  };
  const groups = [group(0, 0), group(1, 6)];
  if (groups.some((entry) => entry.length !== 7)) {
    return { placements: [], reservedSlotIds: new Set() };
  }
  const reservedSlotIds = new Set(groups.flat().map((slot) => slot.id));
  // These two encounters occupy low, narrow tunnels. Draw from ordinary
  // compact combat archetypes, and disable only their invisible attached
  // wisps when the mass itself is replaced.
  const compactModels = new Set([
    "c2500", "c2520", "c2530", "c2540", "c2550", "c2560",
    "c2900", "c2940", "c3200", "c3340", "c3480",
  ]);
  const candidatesByModel = new Map();
  for (const slot of catalog.enemySlots) {
    if (!compactModels.has(slot.modelName) || isEnemyBanned(config, slot.modelName) ||
        slot.dummy || slot.teamType !== 0 || slot.baseHp <= 0 ||
        slot.thinkParamId !== Number(slot.modelName.slice(1)) * 100 ||
        !(slot.hitRadius > 0 && slot.hitRadius <= 0.5) ||
        !(slot.hitHeight > 0 && slot.hitHeight <= 1.5) ||
        (config.excludeGravelordEnemies && gravelordNpcIds.has(slot.npcParamId)))
      continue;
    if (!candidatesByModel.has(slot.modelName)) candidatesByModel.set(slot.modelName, slot);
  }
  const candidates = enemyStream(config, "mass-of-souls").shuffle(
    [...candidatesByModel.values()],
  );
  const placements = [];
  groups.forEach((targetGroup, groupIndex) => {
    if (candidates.length > 0) {
      const source = candidates[groupIndex % candidates.length];
      placements.push(enemyPlacement(config, targetGroup[0], source,
        9_180_000 + groupIndex, {
          compatibility: "compact-mass-of-souls-replacement",
          linkedEnemyGroup: `mass-of-souls-${groupIndex}`,
        }));
      for (const wisp of targetGroup.slice(1)) {
        placements.push(enemyPlacement(config, wisp, wisp, null, {
          compatibility: "disabled-replaced-mass-wisp",
          linkedEnemyGroup: `mass-of-souls-${groupIndex}`,
          disableEntity: true,
        }));
      }
      return;
    }
    const sourceGroup = groups[1 - groupIndex];
    targetGroup.forEach((target, index) => {
      placements.push(enemyPlacement(
        config,
        target,
        sourceGroup[index],
        null,
        {
          compatibility: "linked-mass-of-souls-group-permutation",
          linkedEnemyGroup: `mass-of-souls-${groupIndex}`,
        },
      ));
    });
  });
  return { placements, reservedSlotIds };
}

function randomizeExtractedEnemies(config, catalog, dragonPlan, bossPlan) {
  if (!config.randomizeEnemies) return dragonPlan.enemies;
  const rng = enemyStream(config, "enemies");
  const massOfSoulsPlan = buildMassOfSoulsPlan(config, catalog);
  const bossSlotIds = new Set(effectiveBossSlots(catalog).map((slot) => slot.id));
  const bossFamilyModels = new Set(
    effectiveBossSlots(catalog).flatMap((slot) => [
      slot.modelName,
      canonicalBossModel.get(slot.modelName) || slot.modelName,
    ]),
  );
  const slots = catalog.enemySlots.filter(
    (slot) =>
      /^m1[0-8]_/u.test(slot.mapId) &&
      !bossSlotIds.has(slot.id) &&
      !dragonPlan.reservedSlotIds.has(slot.id) &&
      !massOfSoulsPlan.reservedSlotIds.has(slot.id) &&
      !(config.excludeGravelordEnemies && gravelordNpcIds.has(slot.npcParamId)) &&
      !asylumStateManagedSlots.has(slot.id) &&
      slot.teamType === 0 &&
      slot.modelName !== "c0000" &&
      slot.modelName.startsWith("c") &&
      !(slot.eventModelLocked && eventBoundEnemyModels.has(slot.modelName)) &&
      slot.npcParamId > 0 &&
      slot.thinkParamId > 0 &&
      slot.baseHp > 0 &&
      (!bossFamilyModels.has(slot.modelName) ||
        nonBossEncounterSlots.has(slot.id)) &&
      !dragonBodyModels.has(slot.modelName) &&
      !linkedPartModels.has(slot.modelName) &&
      !internalHelperModels.has(slot.modelName) &&
      !isEnemyBanned(config, slot.modelName),
  );

  const regularSlotIds = new Set(slots.map((slot) => slot.id));
  const specialPlacements = [
    ...massOfSoulsPlan.placements,
    ...dragonPlan.enemies,
    ...dragonPlan.bosses,
    ...bossPlan,
  ];
  const specialModelBySlot = new Map(
    specialPlacements.map((placement) => [
      placement.slot,
      placement.targetModelName,
    ]),
  );
  const fixedModelsByMap = new Map();
  const addFixedModel = (mapId, modelName) => {
    if (!fixedModelsByMap.has(mapId)) fixedModelsByMap.set(mapId, new Set());
    fixedModelsByMap.get(mapId).add(modelName);
  };
  for (const slot of catalog.enemySlots) {
    if (regularSlotIds.has(slot.id)) continue;
    addFixedModel(
      slot.mapId,
      specialModelBySlot.get(slot.id) ?? slot.modelName,
    );
  }
  for (const placement of specialPlacements) {
    addFixedModel(placement.map, placement.targetModelName);
  }

  const shuffledSources = limitUniqueEnemyModelsByMap(
    slots,
    shuffledWithoutFixedPoints(rng, slots),
    MAX_ENEMY_MODELS_PER_MAP,
    fixedModelsByMap,
  );
  // Compare each replacement with the normal enemies from its native map.
  // This avoids interpreting a late-game area's raw HP as an early-game HP
  // value, while keeping naturally tougher enemies tougher after scaling.
  const nativeHpByMap = new Map();
  for (const entry of slots) {
    if (!nativeHpByMap.has(entry.mapId)) nativeHpByMap.set(entry.mapId, []);
    nativeHpByMap.get(entry.mapId).push(entry.baseHp);
  }
  const nativeMedianHp = new Map([...nativeHpByMap].map(([map, values]) => {
    values.sort((a, b) => a - b);
    return [map, values[Math.floor(values.length / 2)]];
  }));
  const assignment = new Map(
    slots.map((target, index) => [target.id, shuffledSources[index]]),
  );
  const newLondoGroundAnchors = catalog.enemySlots
    .filter((slot) =>
      slot.mapId === "m16_00_00_00" &&
      slot.modelName === "c2390" &&
      !slot.dummy &&
      slot.position &&
      slot.collisionName)
    .sort((left, right) => left.id.localeCompare(right.id));
  // Ghost slots routinely begin inside walls, water, and void volume. An
  // ordinary replacement needs a known walkable position, rather than an
  // offset near one: even a small lateral offset can pass a narrow New Londo
  // ledge and award souls when the replacement falls into the kill plane.
  // Spread the targets among their three nearest vanilla ground-enemy spawns;
  // those exact positions and collision names are proven safe by retail data.
  const newLondoGhostGroundSpawns = new Map();
  if (newLondoGroundAnchors.length > 0) {
    const anchorUseCount = new Map(
      newLondoGroundAnchors.map((anchor) => [anchor.id, 0]),
    );
    slots
      .filter((slot) =>
        slot.mapId === "m16_00_00_00" &&
        tangibleGhostModels.has(slot.modelName) &&
        slot.position,
      )
      .sort((left, right) => left.id.localeCompare(right.id))
      .forEach((slot) => {
        const candidates = newLondoGroundAnchors
          .map((anchor) => ({
            anchor,
            distance: Math.hypot(
              anchor.position.x - slot.position.x,
              anchor.position.y - slot.position.y,
              anchor.position.z - slot.position.z,
            ),
          }))
          .sort((left, right) => left.distance - right.distance)
          .slice(0, 3)
          .sort((left, right) =>
            anchorUseCount.get(left.anchor.id) -
              anchorUseCount.get(right.anchor.id) ||
            left.distance - right.distance ||
            left.anchor.id.localeCompare(right.anchor.id),
          );
        const anchor = candidates[0].anchor;
        anchorUseCount.set(anchor.id, anchorUseCount.get(anchor.id) + 1);
        newLondoGhostGroundSpawns.set(slot.id, {
          x: anchor.position.x,
          y: anchor.position.y + 0.25,
          z: anchor.position.z,
          collisionName: anchor.collisionName,
        });
      });
  }

  const randomized = slots.map((slot, index) => {
    const replacement = assignment.get(slot.id) ?? slot;
    const passiveUntilAttacked =
      asylumPassiveSlots.has(slot.id) ||
      newLondoPassiveSlots.has(slot.id) ||
      slot.modelName === "c3210" ||
      additionalPassiveSlots.has(slot.id);
    const replacementThinkParamId =
      activeReplacementThinkParams.get(replacement.modelName) ??
      replacement.thinkParamId;
    const changed =
      replacement.modelName !== slot.modelName ||
      replacement.npcParamId !== slot.npcParamId ||
      replacementThinkParamId !== slot.thinkParamId;
    const makeTangible = tangibleGhostModels.has(replacement.modelName);
    const replacesWallPhasingGhost =
      slot.mapId === "m16_00_00_00" &&
      tangibleGhostModels.has(slot.modelName) &&
      !tangibleGhostModels.has(replacement.modelName);
    const groundedGhostSpawn = replacesWallPhasingGhost
      ? newLondoGhostGroundSpawns.get(slot.id) ?? null
      : null;
    const darkrootButterflyPath =
      (slot.mapId === "m12_00_00_00" || slot.mapId === "m12_00_00_01") &&
      slot.modelName === "c2330";
    const cloneThinkParam =
      changed || passiveUntilAttacked || darkrootButterflyPath;
    const requiresCombatEvent =
      forceCombatActivationModels.has(replacement.modelName) ||
      darkrootButterflyPath;
    // Necromancer-linked skeletons use a resurrection SpEffect that ordinary
    // replacements cannot finish. It must not travel with either side when a
    // skeleton and a different model exchange locations.
    const removeSkeletonRevival = slot.modelName !== replacement.modelName &&
      (["c2900", "c2910"].includes(slot.modelName) ||
       ["c2900", "c2910"].includes(replacement.modelName));
    const assignedEntityId =
      (passiveUntilAttacked || requiresCombatEvent) && slot.entityId < 0
        ? 16_099_000 + index
        : slot.entityId;
    return enemyPlacement(config, slot, replacement, 9_100_000 + index, {
      entityId: assignedEntityId,
      ...(removeSkeletonRevival ? { removeSkeletonRevival: true } : {}),
      ...(config.enemyScaling === "area" && changed
        ? {
            nativeHealthFactor: Math.max(0.5, Math.min(2,
              Math.sqrt(replacement.baseHp / nativeMedianHp.get(replacement.mapId)))),
          }
        : {}),
      ...(cloneThinkParam
        ? {
            baseThinkParamId: replacementThinkParamId,
            destinationThinkParamId: slot.thinkParamId,
            targetThinkParamId: 9_600_000 + index,
            preserveDestinationPerception: !darkrootButterflyPath,
          }
        : {
            targetThinkParamId: replacementThinkParamId,
          }),
      ...(makeTangible ? { makeTangible: true } : {}),
      ...(groundedGhostSpawn
        ? {
            groundX: groundedGhostSpawn.x,
            groundY: groundedGhostSpawn.y,
            groundZ: groundedGhostSpawn.z,
            targetCollisionName: groundedGhostSpawn.collisionName,
          }
        : {}),
      ...(requiresCombatEvent &&
      !passiveUntilAttacked && assignedEntityId >= 0
        ? { forceCombatActivation: true }
        : {}),
      ...(passiveUntilAttacked
        ? {
            passiveUntilAttacked: true,
            // The event still changes allegiance after the first hit, but the
            // initial PARAM team prevents AI from targeting the player before
            // the map constructor has started that event.
            initialTeamType: 2,
            ...(slot.modelName === "c3210" ? { holdAiUntilAttacked: true } : {}),
          }
        : {}),
      compatibility: passiveUntilAttacked
        ? asylumPassiveSlots.has(slot.id)
          ? "passive-asylum-source-ai-permutation"
          : newLondoPassiveSlots.has(slot.id)
            ? "passive-new-londo-entrance-permutation"
            : slot.modelName === "c3210"
              ? "passive-egg-carrier-permutation"
            : "passive-until-attacked-permutation"
        : groundedGhostSpawn
          ? "grounded-new-londo-ghost-slot-permutation"
          : darkrootButterflyPath
            ? "active-darkroot-butterfly-path-permutation"
            : changed
              ? "count-preserving-unrestricted-permutation"
              : replacement.id !== slot.id
                ? "count-preserving-identical-source-permutation"
                : "count-preserving-fixed-point",
    });
  });
  return randomized
    .concat(massOfSoulsPlan.placements)
    .concat(dragonPlan.enemies);
}

const canonicalBossModel = new Map([
  ["c5351", "c5350"],
]);
function shuffledPortableBosses(rng, archetypeKeys, archetypes) {
  for (let attempt = 0; attempt < 128; attempt += 1) {
    const shuffled = rng.shuffle(archetypes);
    if (shuffled.every((replacement, index) => {
      const replacementModel =
        canonicalBossModel.get(replacement.modelName) || replacement.modelName;
      const replacementKey = bossArchetypeKey(replacement);
      const targetKey = archetypeKeys[index];
      const targetModel = targetKey.split(":")[0];
      return (
        replacementKey !== targetKey &&
        // The Butterfly has no verified safe placement on the suspended
        // upper Asylum Demon floor.
        !(targetKey === "c2232:223200" && replacementModel === "c3230") &&
        // Smough's multi-actor phase transition has no verified Butterfly
        // recovery position. The Butterfly remains available elsewhere.
        !(targetModel === "c2360" && replacementModel === "c3230") &&
        // Phase-two Ornstein inherits phase one's assignment below. Do not
        // consume the sole Butterfly assignment on the discarded phase-two
        // permutation, or it can disappear from the generated seed.
        !(targetModel === "c5271" && replacementModel === "c3230") &&
        // Ceaseless Discharge's retreat/navigation logic walks into the
        // Taurus tower walls on the narrow Undead Burg bridge.
        !(targetModel === "c2250" && replacementModel === "c5250")
      );
    })) {
      return shuffled;
    }
  }
  throw new Error("Could not create a safe boss permutation.");
}

function randomizeExtractedBosses(config, catalog, dragonPlan) {
  if (!config.randomizeBosses || !catalog?.bossSlots?.length) return [];
  const rng = enemyStream(config, "bosses");
  const areaNames = new Map(
    (catalog.maps || []).map((map) => [map.id, map.name]),
  );
  const bossNames = catalog.bossNames || {};
  const effectiveSlots = effectiveBossSlots(catalog);
  const targets = effectiveSlots.filter(
    (slot) =>
      !dragonPlan.reservedSlotIds.has(slot.id) &&
      slot.id !== "m14_01_00_00:c5230_0000" &&
      slot.npcParamId >= 0 &&
      slot.thinkParamId >= 0 &&
      !isEnemyBanned(config, slot.modelName),
  );
  const archetypeKeys = [
    ...new Set(targets.map((slot) => bossArchetypeKey(slot))),
  ];
  const archetypes = archetypeKeys.map((archetypeKey) =>
    targets.find((slot) => bossArchetypeKey(slot) === archetypeKey),
  );
  const shuffled = shuffledPortableBosses(rng, archetypeKeys, archetypes);
  const replacementsByModel = new Map();
  archetypeKeys.forEach((archetypeKey, index) =>
    replacementsByModel.set(archetypeKey, shuffled[index]),
  );
  // Ornstein and Smough's phase-two entities are enabled by the vanilla
  // transition event after one phase-one entity dies. Keep each upgraded
  // entity on the same randomized boss as its phase-one counterpart so the
  // event never has to transition into an unrelated boss archetype.
  for (const [phaseOneKey, phaseTwoKey] of [
    ["c5270:527000", "c5271:527100"], // Ornstein -> Super Ornstein
    ["c2360:236000", "c2360:236001"], // Smough -> Super Smough
  ]) {
    const phaseOneReplacement = replacementsByModel.get(phaseOneKey);
    if (phaseOneReplacement && replacementsByModel.has(phaseTwoKey)) {
      replacementsByModel.set(phaseTwoKey, phaseOneReplacement);
    }
  }
  const placements = targets.map((slot, index) => {
    const sourceArchetypeKey = bossArchetypeKey(slot);
    const sourceArchetypeIndex = archetypeKeys.indexOf(sourceArchetypeKey);
    const sourceModelName = sourceArchetypeKey.split(":")[0];
    const replacement = replacementsByModel.get(sourceArchetypeKey);
    const originalBossName =
      bossArchetypeNames.get(sourceArchetypeKey) ||
      bossNames[sourceModelName] ||
      additionalBossNames.get(sourceModelName) ||
      `${sourceModelName} [NPC ${slot.npcParamId}]`;
    const randomizedBossName =
      bossArchetypeNames.get(bossArchetypeKey(replacement)) ||
      bossNames[replacement.modelName] ||
      additionalBossNames.get(replacement.modelName) ||
      `${replacement.modelName} [NPC ${replacement.npcParamId}]`;
    const deferredActivation = deferredBossActivationRegions.get(slot.id);
    const portableThinkParamId = deferredActivation
      ? 9_700_000 + sourceArchetypeIndex
      : replacement.thinkParamId;
    return enemyPlacement(config, slot, replacement, 9_200_000 + index, {
      ...(deferredActivation
        ? {
            // Preserve the replacement's battle goal while borrowing the
            // destination arena's detection distances. Several bosses (Nito
            // in particular) otherwise remain idle outside their native map.
            baseThinkParamId: replacement.thinkParamId,
            destinationThinkParamId: slot.thinkParamId,
            targetThinkParamId: portableThinkParamId,
            preserveDestinationPerception: true,
          }
        : {}),
      originalBossName,
      randomizedBossName,
      encounterLocation: {
        area: areaNames.get(slot.mapId) || slot.mapId,
        map: slot.mapId,
        slot: slot.name,
      },
      compatibility:
        slot.id === "m14_01_00_00:c5401_0000"
          ? config.keepBedOfChaosFloorIntact
            ? "grounded-flat-floor-bed-of-chaos"
            : "vanilla-flow-bed-of-chaos"
          : canonicalBossModel.has(slot.modelName)
            ? "linked-boss-form"
            : "grounded-unrestricted-boss-permutation",
      ...(deferredActivation
        ? {
            activationRegionId:
              deferredActivation.enter,
            ...(deferredActivation.warp
              ? {
                  activationWarpRegionId:
                    deferredActivation.warp,
                }
              : {}),
          }
        : {}),
      ...(slot.id === "m15_00_00_00:c2320_0000"
        ? { activationRegionId: 1502996 }
        : {}),
      ...(containedBossCombatRegions.has(slot.id)
        ? {
            combatRegionId: containedBossCombatRegions.get(slot.id).enter,
            combatPauseFlagId:
              containedBossCombatRegions.get(slot.id).pauseFlag,
            combatReentryFlagId:
              containedBossCombatRegions.get(slot.id).reentryFlag,
          }
        : {}),
      ...(replacement.modelName === "c2730" &&
      slot.mapId !== "m11_00_00_00"
        ? { preventInvisibility: true }
        : {}),
      // Some portable boss brains start in a neutral/waiting state when they
      // are transplanted into another encounter. If the destination does not
      // already use a deferred or contained activation event, add a small
      // combat event that enables AI and replans goals as soon as the map
      // constructor runs.
      ...(slot.entityId >= 0 ? { forceCombatActivation: true } : {}),
      portableBossSanitization: slot.modelName !== replacement.modelName ||
        slot.npcParamId !== replacement.npcParamId,
      ...(slot.id === "m14_01_00_00:c5401_0000" &&
      config.keepBedOfChaosFloorIntact
        ? {
            groundX: bedOfChaosSafeSpawn.x,
            groundY: bedOfChaosSafeSpawn.y,
            groundZ: bedOfChaosSafeSpawn.z,
            groundRotationY: bedOfChaosSafeSpawn.rotationY,
            preserveBedOfChaosFloor: true,
          }
        : portableBossGrounding(slot, catalog, replacement.modelName)),
    });
  });
  return placements.concat(dragonPlan.bosses);
}

function randomizableWorldItemLots(
  config,
  catalog,
  preservedWorldLotIds = new Set(),
) {
  if (!catalog?.worldItemLots?.length) return [];
  const permanentlyFixedGoods = new Set([2010, 2015]);
  const permanentlyFixedNames = new Set([
    "Archive Prison Extra Key",
    "Archive Tower Giant Cell Key",
    "Archive Tower Giant Door Key",
  ]);
  const isPermanentlyFixed = (lot) =>
    lot.entries?.some(
      (entry) =>
        entry.category === 0x40000000 &&
        permanentlyFixedGoods.has(entry.itemId),
    ) ||
    lot.name === "Dungeon Cell Key" ||
    lot.name === "Undead Asylum F2 East Key" ||
    permanentlyFixedNames.has(lot.name);
  return catalog.worldItemLots.filter(
    (lot) =>
      !preservedWorldLotIds.has(lot.rowId) &&
      !isPermanentlyFixed(lot) &&
      (lot.protectedProgression
        ? config.randomizeProtectedItems
        : config.randomizeItems),
  );
}

function randomizeChestMimics(config, catalog) {
  const chance = config.mimicChance;
  if (chance <= 0 || !catalog?.chests?.length) return [];
  const mimicSource = catalog.enemySlots
    .filter((slot) =>
      slot.modelName === "c2780" &&
      slot.npcParamId === 278000 &&
      slot.thinkParamId === 278000 &&
      !slot.dummy &&
      slot.entityId >= 0)
    .sort((left, right) => left.id.localeCompare(right.id))[0];
  if (!mimicSource) return [];
  const knownWorldLotIds = new Set(catalog.worldItemLots.map((lot) => lot.rowId));
  const rng = createStream(
    config.enemySeed || config.seed,
    "mimic-chests",
    EXISTING_STREAM_VERSION,
  );
  const chests = catalog.chests
    .filter((chest) =>
      Number.isInteger(chest.itemLotId) &&
      knownWorldLotIds.has(chest.itemLotId) &&
      chest.entityId >= 0 &&
      chest.position && chest.rotation)
    .sort((left, right) => left.id.localeCompare(right.id));
  const usedEntityIdsByMap = new Map();
  const nextEntityIdByMap = new Map();
  const mapEntities = [
    ...(catalog.enemySlots || []),
    ...(catalog.bossSlots || []),
    ...catalog.chests,
  ];
  for (const slot of mapEntities) {
    if (!Number.isInteger(slot.entityId) || slot.entityId < 0 || !slot.mapId) continue;
    if (!usedEntityIdsByMap.has(slot.mapId)) {
      usedEntityIdsByMap.set(slot.mapId, new Set());
    }
    usedEntityIdsByMap.get(slot.mapId).add(slot.entityId);
  }
  function allocateMimicEntityId(mapId) {
    const used = usedEntityIdsByMap.get(mapId) || new Set();
    let candidate = nextEntityIdByMap.get(mapId) ?? 9_000_000;
    while (used.has(candidate)) candidate++;
    used.add(candidate);
    usedEntityIdsByMap.set(mapId, used);
    nextEntityIdByMap.set(mapId, candidate + 1);
    return candidate;
  }
  return chests.flatMap((chest) => rng.next() * 100 < chance ? [{
    slot: chest.id,
    map: chest.mapId,
    sourceSlot: mimicSource.id,
    targetModelName: "c2780",
    targetNpcParamId: mimicSource.npcParamId,
    targetThinkParamId: 278000,
    targetBattleGoalId: mimicSource.battleGoalId,
    sourceNpcParamId: mimicSource.npcParamId,
    // Chest entity IDs are referenced by vanilla chest events. Reusing one
    // lets those events disable the replacement enemy after it is spawned.
    entityId: allocateMimicEntityId(chest.mapId),
    groundX: chest.position.x,
    groundY: chest.position.y,
    groundZ: chest.position.z,
    groundRotationY: chest.rotation.y,
    forceCombatActivation: true,
    syntheticEnemy: true,
    awardItemLotId: chest.itemLotId,
    chestMimic: true,
  }] : []);
}

const bulkShopGoodNames = new Set([
  "Throwing Knife",
  "Poison Throwing Knife",
  "Firebomb",
  "Black Firebomb",
  "Dung Pie",
  "Lloyd's Talisman",
  "Alluring Skull",
  "Prism Stone",
]);

const randomizableProtectedShopItems = new Set([
  "Armor Smithbox",
  "Bottomless Box",
  "Crest of Artorias",
  "Master Key",
  "Repairbox",
  "Weapon Smithbox",
  "Book of the Guilty",
  "Dried Finger",
  "Eye of Death",
  "Orange Guidance Soapstone",
  "Divine Blessing",
  "Gold Pine Resin",
  "Humanity",
  "Purging Stone",
  "Transient Curse",
  "Twin Humanities",
  "Cast Light",
  "Fire Orb",
  "Great Combustion",
  "Great Heal Excerpt",
  "Homeward",
  "Iron Flesh",
  "Magic Weapon",
  "Seek Guidance",
  "Soul Spear",
  "Force",
  "Great Heal",
  "Heal",
  "Karmic Justice",
  "Magic Barrier",
  "Wrath of the Gods",
  "Combustion",
  "Fire Whip",
  "Fireball",
  "Firestorm",
  "Flash Sweat",
  "Great Fireball",
  "Poison Mist",
  "Toxic Mist",
  "Undead Rapport",
  "Aural Decoy",
  "Chameleon",
  "Crystal Magic Weapon",
  "Crystal Soul Spear",
  "Fall Control",
  "Great Heavy Soul Arrow",
  "Great Soul Arrow",
  "Heavy Soul Arrow",
  "Hidden Body",
  "Hidden Weapon",
  "Homing Crystal Soulmass",
  "Homing Soulmass",
  "Magic Shield",
  "Repair",
  "Resist Curse",
  "Soul Arrow",
]);

function canonicalShopItemName(name) {
  return String(name).replace(/^(?:Sorcery|Pyromancy|Miracle):\s*/u, "");
}

function isBulkShopConsumable(entry) {
  return (
    (entry.equipType === 0 && /(?:Arrow|Bolt)$/u.test(entry.name)) ||
    (entry.equipType === 3 && bulkShopGoodNames.has(entry.name))
  );
}

function isConsumableSoul(entry) {
  return (
    /^(?:Large )?Soul of /u.test(entry.name) ||
    entry.name === "Fire Keeper Soul"
  );
}

function isUnsupportedCutItem(entry) {
  // Escape Death is an unfinished miracle. It remains in ShopLineupParam and
  // has residual English metadata, but retail localized Magic_name tables do
  // not provide a usable player-facing name for ID 5200.
  return entry.equipType === 4 && entry.itemId === 5200;
}

function shopPurchaseLimit(entry) {
  // Retail ShopLineupParam uses -1 for unlimited arrow/bolt stock. A finite
  // 99 cap also prevents buying the game's normal maximum in one transaction.
  if (entry.equipType === 0 && /(?:Arrow|Bolt)$/u.test(entry.name)) return -1;
  if (isBulkShopConsumable(entry)) return 99;
  if (isConsumableSoul(entry)) return 1;
  if (
    entry.equipType === 0 ||
    entry.equipType === 1 ||
    entry.equipType === 4 ||
    /^(?:Sorcery|Pyromancy|Miracle):/u.test(entry.name)
  ) {
    return 1;
  }
  return 10;
}

function randomizeExtractedItemLots(
  config,
  catalog,
  preservedWorldLotIds = new Set(),
) {
  const lordRewardsEnabled = config.randomizeLordvessel || config.randomizeLordSouls;
  const worldLots = randomizableWorldItemLots({
    ...config,
    randomizeProtectedItems: config.randomizeProtectedItems || lordRewardsEnabled,
  }, catalog, preservedWorldLotIds);
  if (config.randomizeLordvessel &&
      !(catalog?.gifts || []).some((gift) => gift.rowId === 1090)) {
    throw new Error("The catalog is missing the Lordvessel reward. Import game data again.");
  }
  const lordSoulLots = catalog?.lordSoulLots || [];
  if (config.randomizeLordSouls && lordSoulLots.length !== 4) {
    throw new Error(
      `Expected four Lord Soul boss rewards in the catalog, found ${lordSoulLots.length}. Import game data again.`,
    );
  }
  const protectedGiftRows = new Set([1090, 1100]);
  const giftLots = (catalog?.gifts || []).filter((gift) => {
    if (gift.rowId === 1090) return config.randomizeLordvessel;
    return config.randomizeGifts &&
      (!config.progressionLogic || !protectedGiftRows.has(gift.rowId));
  }).map((gift) => ({
    ...gift,
    protectedProgression: gift.rowId === 1090,
  }));
  const bossRewardLots = lordRewardsEnabled
    ? catalog?.bossRewardLots || []
    : [];
  const bossRewardIds = new Set(bossRewardLots.map((lot) => lot.rowId));
  const enemyLots = [
    ...(config.randomizeEnemyDrops
      ? (catalog?.enemyDropLots || []).filter((lot) => !bossRewardIds.has(lot.rowId))
      : []),
    ...bossRewardLots.map((lot) => ({
      ...lot,
      protectedProgression: guaranteedBossProgressionLotIds.has(lot.rowId),
      bossReward: true,
      entries: (lot.entries || []).filter((entry) =>
        config.randomizeLordSouls || !isLordSoulEntry(entry)),
    })),
  ];
  const shopRows = config.randomizeShops
    ? (catalog?.shopEntries || []).filter(
        (entry) =>
          // ShopLineupParam also backs the bonfire attunement list. Moving a
          // spell to another row leaves its ownership/event flag tied to the
          // original row and can make one inventory spell attune as another.
          // Keep spell shop rows fixed; spell item lots still randomize using
          // their matching GoodsParam magic IDs.
          entry.equipType !== 4 &&
          (!config.progressionLogic ||
            entry.equipType !== 3 ||
            entry.eventFlag < 0 ||
            randomizableProtectedShopItems.has(canonicalShopItemName(entry.name))),
      )
    : [];
  const allLots = [
    ...worldLots.map((lot) => ({ ...lot, pool: "world" })),
    ...giftLots.map((lot) => ({ ...lot, pool: "gift" })),
    ...enemyLots.map((lot) => ({ ...lot, pool: "enemy" })),
  ];
  if (allLots.some((lot) => !Array.isArray(lot.entries))) {
    throw new Error(
      "The item catalog has no per-slot data. Verify the clean game and import its data again.",
    );
  }
  const lotTargets = allLots.flatMap((lot) =>
    lot.entries.map((entry) => ({
      ...entry,
      rowId: lot.rowId,
      mapId: lot.mapId,
      pool: lot.pool,
      kind: "lot",
      progression: Boolean(lot.protectedProgression),
      bossReward: Boolean(lot.bossReward),
      magicId: Number(entry.magicId) > 0 ? entry.magicId : -1,
      goodsId: entry.itemId,
      name: entry.name || lot.name,
    })).filter((entry) => !isUnsupportedCutItem(entry)),
  );
  const shopTargets = shopRows.map((entry) => ({
    rowId: entry.rowId,
    pool: "shop",
    kind: "shop",
    slot: null,
    itemId: entry.equipId,
    category:
      entry.equipType === 0
        ? 0
        : entry.equipType === 1
          ? 0x10000000
          : entry.equipType === 2
            ? 0x20000000
            : 0x40000000,
    equipType: entry.equipType,
    magicId: entry.equipType === 4 ? entry.equipId : -1,
    goodsId: entry.equipType === 4 ? entry.magicGoodsId : entry.equipId,
    quantity: 1,
    name: entry.name,
    eventFlag: entry.eventFlag,
    progression: false,
  }));
  const shopOnlyTargets = shopTargets.filter(isBulkShopConsumable);
  const globalTargets = [
    ...lotTargets,
    ...shopTargets.filter((entry) => !isBulkShopConsumable(entry)),
  ];
  const result = { items: [], gifts: [], enemyDrops: [], shops: [] };
  if (globalTargets.length + shopOnlyTargets.length < 2) {
    if (config.randomizeStartingGifts) {
      throw new Error("Starting-gift randomization requires randomized world items.");
    }
    return result;
  }

  const areaNames = new Map(
    (catalog.maps || []).map((map) => [map.id, map.name]),
  );
  const describeLocation = (entry) =>
    entry.pool === "world"
      ? {
          area: areaNames.get(entry.mapId) || entry.mapId,
          map: entry.mapId,
          itemLot: entry.rowId,
        }
      : entry.pool === "gift"
        ? {
            area: `NPC gift: ${entry.name}`,
            map: "ItemLotParam",
            itemLot: entry.rowId,
          }
      : entry.pool === "shop"
        ? {
            area: `Shop inventory: ${entry.name}`,
            map: "ShopLineupParam",
            itemLot: entry.rowId,
          }
        : entry.bossReward
          ? {
              area: `Boss reward: ${entry.name}`,
              map: "ItemLotParam",
              itemLot: entry.rowId,
            }
        : {
              area: `Enemy drop: ${entry.name}`,
              map: "ItemLotParam",
              itemLot: entry.rowId,
            };
  const addPlacement = (target, source) => {
    const singleQuantity =
      [0, 1, 2, 4].includes(source.equipType) ||
      /^(Sorcery|Pyromancy|Miracle):/.test(source.name);
    const placement = {
      rowId: target.rowId,
      sourceRowId: source.rowId,
      sourceSlot: source.slot,
      sourceTargetKind: source.kind,
      targetKind: target.kind,
      targetSlot: target.slot,
      itemId:
        target.kind === "shop" && source.equipType === 4
          ? source.magicId
          : target.kind !== "shop" && source.equipType === 4
            ? source.goodsId
            : source.itemId,
      itemCategory: source.category,
      equipType: source.equipType,
      itemQuantity: singleQuantity
        ? 1
        : Math.max(1, Number(source.quantity) || 1),
      ...(target.kind === "shop"
        ? { shopQuantity: shopPurchaseLimit(source) }
        : {}),
      from: target.name,
      to: source.name,
      itemName: source.name,
      sourcePool: source.pool,
      targetPool: target.pool,
      originalLocation: describeLocation(source),
      randomizedLocation: describeLocation(target),
      progression: source.progression,
      preserved:
        target.kind === source.kind &&
        target.rowId === source.rowId &&
        target.slot === source.slot,
    };
    if (target.pool === "world") {
      placement.location = `itemlot:${target.rowId}`;
      placement.map = target.mapId;
      result.items.push(placement);
    } else if (target.pool === "gift") {
      result.gifts.push(placement);
    } else if (target.pool === "enemy") {
      result.enemyDrops.push(placement);
    } else {
      result.shops.push(placement);
    }
  };
  // ShopLineupParam also supplies the spell list shown by Attune Magic at
  // bonfires. Keep magic entries in their own permutation so those rows never
  // become weapons, goods, or other non-magic shop entries.
  const nonMagicTargets = globalTargets.filter((entry) => entry.equipType !== 4);
  const magicTargets = globalTargets.filter((entry) => entry.equipType === 4);
  const isolateProgressionPool = config.separateProgressionItems || lordRewardsEnabled;
  const progressionTargets = isolateProgressionPool
    ? globalTargets.filter((entry) =>
        entry.progression && entry.mapId !== "m12_01_00_00",
      )
    : [];
  const generalTargets = isolateProgressionPool
    ? globalTargets.filter((entry) => !entry.progression)
    : globalTargets;
  const generalNonMagicTargets = generalTargets.filter((entry) => entry.equipType !== 4);
  const generalMagicTargets = generalTargets.filter((entry) => entry.equipType === 4);
  for (const [stream, targets] of [
    ["all-item-sources", isolateProgressionPool ? generalNonMagicTargets : nonMagicTargets],
    ["magic-item-sources", isolateProgressionPool ? generalMagicTargets : magicTargets],
    ["progression-item-sources", progressionTargets],
    ["shop-consumables", shopOnlyTargets],
  ]) {
    if (targets.length === 0) continue;
    const rng = createStream(config.seed, stream, EXISTING_STREAM_VERSION);
    let sources = stream === "all-item-sources" || stream === "progression-item-sources"
      ? shuffledWithoutDlcRestrictedItems(rng, targets)
      : shuffledWithoutEquivalentItems(rng, targets);
    if (stream === "progression-item-sources" && lordRewardsEnabled) {
      const isRequired = (source) =>
        (config.randomizeLordSouls && isLordSoulEntry(source)) ||
        (config.randomizeLordvessel && isLordvesselEntry(source));
      const safeTarget = (source, target) => target.pool === "world" &&
        (!isLordvesselEntry(source) || earlyLordvesselLotIds.has(target.rowId));
      // Boss drops can be conditional or skipped by a kill plane. Place the
      // Lordvessel and Lord Souls at persistent pickups, and prevent the
      // vessel from ending up behind an area that requires it.
      const requiredSources = sources.filter(isRequired).sort((left, right) =>
        Number(isLordvesselEntry(right)) - Number(isLordvesselEntry(left)));
      for (const source of requiredSources) {
        const index = sources.indexOf(source);
        if (!isRequired(sources[index]) || safeTarget(sources[index], targets[index])) continue;
        const donor = targets.findIndex((target, candidate) =>
          safeTarget(sources[index], target) &&
          (!isRequired(sources[candidate]) || isLordvesselEntry(source)) &&
          !hasSameItemIdentity(sources[index], target) &&
          !hasSameItemIdentity(sources[candidate], targets[index]));
        if (donor < 0)
          throw new Error("Not enough safe progression pickups for the Lordvessel and Lord Souls.");
        [sources[index], sources[donor]] = [sources[donor], sources[index]];
      }
    }
    if (stream === "all-item-sources") {
      sources = keepConsumableSoulsInFiniteShops(targets, sources);
    }
    targets.forEach((target, index) => addPlacement(target, sources[index]));
  }
  if (config.randomizeStartingGifts) {
    const gifts = [
      [2401, 240, 3, "Divine Blessing"],
      [2402, 297, 10, "Black Firebomb"],
      [2403, 501, 1, "Twin Humanities"],
      [2404, 371, 1, "Binoculars"],
      [2405, 376, 1, "Pendant"],
      ...(!config.progressionLogic ? [[2406, 2100, 1, "Master Key"]] : []),
      [2407, 111, 1, "Tiny Being's Ring", 2],
      [2408, 137, 1, "Old Witch's Ring", 2],
    ].map(([rowId, itemId, quantity, name, type]) => ({
      rowId, itemId, quantity, name, equipType: type || 3,
      category: type === 2 ? 0x20000000 : 0x40000000,
    }));
    const eligible = result.items.filter((entry) =>
      entry.targetKind === "lot" && !entry.progression &&
      [2, 3].includes(entry.equipType) &&
      !/(?:Titanite|\bEmber\b)/iu.test(entry.itemName) &&
      !(entry.itemCategory === 0x20000000 && [102, 103, 138, 139].includes(entry.itemId)) &&
      !(entry.itemCategory === 0x40000000 &&
        ((entry.itemId >= 100 && entry.itemId <= 114) ||
         (entry.itemId >= 377 && entry.itemId <= 384) ||
         (entry.itemId >= 800 && entry.itemId <= 810))) &&
      !(entry.itemCategory === 0x40000000 && entry.itemId >= 2000 && entry.itemId < 3000),
    );
    if (eligible.length < gifts.length) {
      throw new Error("Starting-gift randomization requires enough randomized world items. Enable world item randomization.");
    }
    const rng = createStream(config.seed, "starting-gifts", EXISTING_STREAM_VERSION);
    const selected = rng.shuffle(eligible).slice(0, gifts.length);
    gifts.forEach((gift, index) => {
      const placement = selected[index];
      const incoming = { ...placement };
      Object.assign(placement, {
        sourceRowId: gift.rowId, sourceSlot: 1, sourceTargetKind: "startingGift",
        sourcePool: "startingGift", itemId: gift.itemId,
        itemCategory: gift.category, equipType: gift.equipType,
        itemQuantity: gift.quantity, itemName: gift.name, to: gift.name,
        originalLocation: { area: `Starting gift: ${gift.name}`, map: "CharaInitParam", itemLot: gift.rowId },
        preserved: false,
      });
      result.gifts.push({
        ...incoming, rowId: gift.rowId, targetKind: "startingGift", targetSlot: 1,
        targetPool: "startingGift", from: gift.name,
        preserved: false,
        randomizedLocation: { area: `Starting gift: ${gift.name}`, map: "CharaInitParam", itemLot: gift.rowId },
      });
    });
  }
  return result;
}

function keepConsumableSoulsInFiniteShops(targets, initialSources) {
  const sources = [...initialSources];
  const invalid = () => targets
    .map((target, index) => ({ target, index }))
    .filter(({ target, index }) =>
      target.kind === "shop" &&
      target.eventFlag < 0 &&
      isConsumableSoul(sources[index]));
  for (const { index: soulIndex } of invalid()) {
    const donorIndex = targets.findIndex((target, index) =>
      target.kind === "shop" &&
      target.eventFlag >= 0 &&
      !isConsumableSoul(sources[index]) &&
      !hasSameItemIdentity(sources[index], targets[soulIndex]) &&
      !hasSameItemIdentity(sources[soulIndex], target));
    if (donorIndex < 0) {
      throw new Error(
        "Could not assign consumable souls to finite shop stock.",
      );
    }
    [sources[soulIndex], sources[donorIndex]] =
      [sources[donorIndex], sources[soulIndex]];
  }
  return sources;
}

function isDlcRestrictedItem(entry) {
  return (
    entry.progression === true ||
    /(?:Titanite|\bEmber\b)/iu.test(entry.name) ||
    entry.name === "Havel's Ring" ||
    entry.name === "Fire Keeper Soul" ||
    entry.name === "Rusted Iron Ring"
  );
}

function itemIdentity(entry) {
  if (entry.equipType === 4 && Number(entry.magicId) > 0) {
    return `magic:${entry.magicId}`;
  }
  return `${entry.category}:${entry.itemId}`;
}

function hasSameItemIdentity(left, right) {
  return itemIdentity(left) === itemIdentity(right);
}

function shuffledWithoutNativeTitaniteDemon(rng, values) {
  if (values.length < 2) return [...values];
  for (let attempt = 0; attempt < 256; attempt += 1) {
    const shuffled = shuffledWithoutFixedPoints(rng, values);
    if (shuffled.every((value, index) => {
      const targetModel = values[index].bodies[0]?.modelName;
      const sourceModel = value.bodies[0]?.modelName;
      const lostIzalithBridge = values[index].bodies[0]?.id ===
        "m14_01_00_00:c2300_0000";
      return (targetModel !== "c2300" || sourceModel !== "c2300") &&
        !(lostIzalithBridge && sourceModel === "c3530");
    })) {
      return shuffled;
    }
  }
  throw new Error("Could not create a compatible Titanite Demon permutation.");
}

function shuffledWithoutDlcRestrictedItems(rng, values) {
  if (values.length < 2) return [...values];
  for (let attempt = 0; attempt < 32; attempt += 1) {
    const shuffled = shuffledWithoutEquivalentItems(rng, values);
    const badTargets = values
      .map((target, index) => ({ target, index }))
      .filter(
        ({ target, index }) =>
          target.mapId === "m12_01_00_00" &&
          isDlcRestrictedItem(shuffled[index]),
      );
    let repaired = true;
    for (const { index: dlcIndex } of badTargets) {
      const restrictedSource = shuffled[dlcIndex];
      const donorIndex = values.findIndex(
        (target, index) =>
          target.mapId !== "m12_01_00_00" &&
          !isDlcRestrictedItem(shuffled[index]) &&
          !hasSameItemIdentity(shuffled[index], values[dlcIndex]) &&
          !hasSameItemIdentity(restrictedSource, target),
      );
      if (donorIndex < 0) {
        repaired = false;
        break;
      }
      [shuffled[dlcIndex], shuffled[donorIndex]] =
        [shuffled[donorIndex], shuffled[dlcIndex]];
    }
    if (
      repaired &&
      shuffled.every((source, index) =>
        !hasSameItemIdentity(source, values[index]),
      )
    ) {
      return shuffled;
    }
  }
  throw new Error(
    "Could not keep DLC-restricted items out of DLC locations.",
  );
}

function shuffledWithoutEquivalentItems(rng, values) {
  if (values.length < 2) return [...values];
  let best = null;
  let bestMatches = Number.POSITIVE_INFINITY;
  for (let attempt = 0; attempt < 32; attempt += 1) {
    const shuffled = rng.shuffle(values);
    const matchingIndices = () => shuffled
      .map((source, index) => ({ source, index }))
      .filter(({ source, index }) =>
        hasSameItemIdentity(source, values[index]),
      )
      .map(({ index }) => index);
    for (const badIndex of matchingIndices()) {
      const badSource = shuffled[badIndex];
      const start = rng.int(values.length);
      let donorIndex = -1;
      for (let offset = 0; offset < values.length; offset += 1) {
        const candidate = (start + offset) % values.length;
        if (
          candidate !== badIndex &&
          !hasSameItemIdentity(shuffled[candidate], values[badIndex]) &&
          !hasSameItemIdentity(badSource, values[candidate])
        ) {
          donorIndex = candidate;
          break;
        }
      }
      if (donorIndex >= 0) {
        [shuffled[badIndex], shuffled[donorIndex]] =
          [shuffled[donorIndex], shuffled[badIndex]];
      }
    }
    const matches = shuffled.reduce(
      (count, source, index) =>
        count + Number(hasSameItemIdentity(source, values[index])),
      0,
    );
    if (matches === 0) return shuffled;
    if (matches < bestMatches) {
      best = shuffled;
      bestMatches = matches;
    }
  }
  // Extremely small or duplicate-heavy pools may have no perfect
  // identity-level derangement. Keep the closest deterministic permutation;
  // the ordinary fixed-point fallback still guarantees that source locations
  // move whenever that is mathematically possible.
  return bestMatches < values.length
    ? best
    : shuffledWithoutFixedPoints(rng, values);
}

function shuffledWithoutFixedPoints(rng, values) {
  if (values.length < 2) return [...values];
  for (let attempt = 0; attempt < 32; attempt += 1) {
    const shuffled = rng.shuffle(values);
    if (shuffled.every((value, index) => value !== values[index])) return shuffled;
  }
  return [...values.slice(1), values[0]];
}

function limitUniqueEnemyModelsByMap(
  targets,
  initialSources,
  maximumUnique,
  fixedModelsByMap = new Map(),
) {
  const sources = [...initialSources];
  const indicesByMap = new Map();
  targets.forEach((target, index) => {
    if (!indicesByMap.has(target.mapId)) indicesByMap.set(target.mapId, []);
    indicesByMap.get(target.mapId).push(index);
  });

  const modelCounts = () => {
    const result = new Map();
    for (const [mapId, indices] of indicesByMap) {
      const counts = new Map();
      for (const modelName of fixedModelsByMap.get(mapId) ?? []) {
        counts.set(modelName, 1);
      }
      for (const index of indices) {
        const modelName = sources[index].modelName;
        counts.set(modelName, (counts.get(modelName) || 0) + 1);
      }
      result.set(mapId, counts);
    }
    return result;
  };

  for (let pass = 0; pass < 200; pass += 1) {
    let countsByMap = modelCounts();
    const overBudget = [...countsByMap]
      .filter(([, counts]) => counts.size > maximumUnique)
      .sort((left, right) =>
        right[1].size - left[1].size ||
        left[0].localeCompare(right[0]));
    if (overBudget.length === 0) {
      return spreadRepeatedEnemyModelsAcrossMaps(
        targets,
        sources,
        maximumUnique,
        fixedModelsByMap,
      );
    }

    let madeProgress = false;
    for (const [mapId, initialCounts] of overBudget) {
      const mapIndices = indicesByMap.get(mapId);
      const models = [...initialCounts]
        .sort((left, right) =>
          left[1] - right[1] ||
          left[0].localeCompare(right[0]));
      for (const [modelName] of models) {
        const sourceIndices = mapIndices.filter(
          (index) => sources[index].modelName === modelName,
        );
        const before = [...sources];
        let completed = true;

        for (const sourceIndex of sourceIndices) {
          countsByMap = modelCounts();
          const destinationCounts = countsByMap.get(mapId);
          const candidates = [];
          for (
            let partnerIndex = 0;
            partnerIndex < sources.length;
            partnerIndex += 1
          ) {
            const partnerMap = targets[partnerIndex].mapId;
            const partnerModel = sources[partnerIndex].modelName;
            if (
              partnerMap === mapId ||
              partnerModel === modelName ||
              !destinationCounts.has(partnerModel) ||
              sources[sourceIndex].id === targets[partnerIndex].id ||
              sources[partnerIndex].id === targets[sourceIndex].id
            ) {
              continue;
            }

            const partnerCounts = countsByMap.get(partnerMap);
            const partnerUniqueAfter =
              partnerCounts.size +
              (partnerCounts.has(modelName) ? 0 : 1) -
              (partnerCounts.get(partnerModel) === 1 ? 1 : 0);
            if (partnerUniqueAfter > maximumUnique) continue;
            candidates.push({
              index: partnerIndex,
              incomingModelCount: partnerCounts.get(modelName) || 0,
              outgoingModelCount: partnerCounts.get(partnerModel),
              introducesModel: partnerCounts.has(modelName) ? 0 : 1,
              uniqueAfter: partnerUniqueAfter,
              currentUnique: partnerCounts.size,
            });
          }

          candidates.sort((left, right) =>
            left.incomingModelCount - right.incomingModelCount ||
            left.outgoingModelCount - right.outgoingModelCount ||
            left.uniqueAfter - right.uniqueAfter ||
            left.currentUnique - right.currentUnique ||
            left.introducesModel - right.introducesModel ||
            left.index - right.index);
          if (candidates.length === 0) {
            completed = false;
            break;
          }
          const partnerIndex = candidates[0].index;
          [sources[sourceIndex], sources[partnerIndex]] =
            [sources[partnerIndex], sources[sourceIndex]];
        }

        const uniqueAfter = modelCounts().get(mapId).size;
        if (completed && uniqueAfter < initialCounts.size) {
          madeProgress = true;
          break;
        }
        sources.splice(0, sources.length, ...before);
      }
    }

    if (!madeProgress) {
      const unresolved = [...modelCounts()]
        .filter(([, counts]) => counts.size > maximumUnique)
        .map(([mapId, counts]) => `${mapId}=${counts.size}`)
        .join(", ");
      throw new Error(
        `Could not satisfy the per-map enemy model budget: ${unresolved}`,
      );
    }
  }
  throw new Error("Enemy model-budget balancing did not converge.");
}

function spreadRepeatedEnemyModelsAcrossMaps(
  targets,
  initialSources,
  maximumUnique,
  fixedModelsByMap = new Map(),
) {
  const sources = [...initialSources];
  const indicesByMap = new Map();
  targets.forEach((target, index) => {
    if (!indicesByMap.has(target.mapId)) indicesByMap.set(target.mapId, []);
    indicesByMap.get(target.mapId).push(index);
  });

  const modelCounts = () => {
    const result = new Map();
    for (const [mapId, indices] of indicesByMap) {
      const counts = new Map();
      for (const modelName of fixedModelsByMap.get(mapId) ?? []) {
        counts.set(modelName, 1);
      }
      for (const index of indices) {
        const modelName = sources[index].modelName;
        counts.set(modelName, (counts.get(modelName) || 0) + 1);
      }
      result.set(mapId, counts);
    }
    return result;
  };

  const sourceTotals = new Map();
  for (const source of sources) {
    sourceTotals.set(
      source.modelName,
      (sourceTotals.get(source.modelName) || 0) + 1,
    );
  }

  const uniqueAfter = (counts, adjustments) => {
    let size = counts.size;
    for (const [modelName, delta] of adjustments) {
      const before = counts.get(modelName) || 0;
      const after = before + delta;
      if (before === 0 && after > 0) size += 1;
      if (before > 0 && after === 0) size -= 1;
    }
    return size;
  };

  const safePairs = (donorIndices, receiverIndices) => {
    const count = receiverIndices.length;
    if (count > donorIndices.length) return null;
    for (let donorOffset = 0; donorOffset < donorIndices.length; donorOffset += 1) {
      const selectedDonors = Array.from(
        { length: count },
        (_, index) => donorIndices[(donorOffset + index) % donorIndices.length],
      );
      if (new Set(selectedDonors).size !== count) continue;
      for (let receiverOffset = 0; receiverOffset < count; receiverOffset += 1) {
        const pairs = selectedDonors.map((donorIndex, index) => ({
          donorIndex,
          receiverIndex:
            receiverIndices[(receiverOffset + index) % receiverIndices.length],
        }));
        if (pairs.every(({ donorIndex, receiverIndex }) =>
          sources[receiverIndex].id !== targets[donorIndex].id &&
          sources[donorIndex].id !== targets[receiverIndex].id)) {
          return pairs;
        }
      }
    }
    return null;
  };

  // Once every map is under the resource budget, exchange complete model
  // groups between maps. Moving a whole outgoing group allows a repeated
  // model to enter a map already at the 30-model cap without increasing that
  // cap, while preserving every source instance and avoiding vanilla slots.
  for (let pass = 0; pass < 1; pass += 1) {
    let moved = false;
    const countsAtStart = modelCounts();
    const models = [...sourceTotals.keys()]
      .filter((modelName) =>
        sourceTotals.get(modelName) > 1 && sourceTotals.get(modelName) <= 12)
      .sort((left, right) => {
      const leftPeak = Math.max(
        ...[...countsAtStart.values()].map((counts) => counts.get(left) || 0),
      );
      const rightPeak = Math.max(
        ...[...countsAtStart.values()].map((counts) => counts.get(right) || 0),
      );
      const leftRatio = leftPeak / sourceTotals.get(left);
      const rightRatio = rightPeak / sourceTotals.get(right);
      return rightRatio - leftRatio ||
        sourceTotals.get(left) - sourceTotals.get(right) ||
        left.localeCompare(right);
      });

    for (const modelName of models) {
      const maximumMoves = Math.min(sourceTotals.get(modelName), 4);
      for (let move = 0; move < maximumMoves; move += 1) {
        const countsByMap = modelCounts();
        let best = null;
        for (const [donorMap, donorIndices] of indicesByMap) {
          const donorCounts = countsByMap.get(donorMap);
          const donorModelCount = donorCounts.get(modelName) || 0;
          const movableDonors = donorIndices.filter(
            (index) => sources[index].modelName === modelName,
          );
          if (donorModelCount <= 1 || movableDonors.length <= 1) continue;

          for (const [receiverMap, receiverIndices] of indicesByMap) {
            if (receiverMap === donorMap) continue;
            const receiverCounts = countsByMap.get(receiverMap);
            const receiverModelCount = receiverCounts.get(modelName) || 0;
            if (receiverModelCount >= donorModelCount - 1) continue;

            const receiverGroups = new Map();
            for (const receiverIndex of receiverIndices) {
              const receiverModel = sources[receiverIndex].modelName;
              if (!receiverGroups.has(receiverModel)) {
                receiverGroups.set(receiverModel, []);
              }
              receiverGroups.get(receiverModel).push(receiverIndex);
            }
            for (const [outgoingModel, outgoingIndices] of receiverGroups) {
              if (outgoingModel === modelName) continue;
              const exchangeCount = outgoingIndices.length;
              if (exchangeCount >= movableDonors.length) continue;
              const pairs = safePairs(movableDonors, outgoingIndices);
              if (!pairs) continue;

              const donorOutgoingCount = donorCounts.get(outgoingModel) || 0;
              const receiverOutgoingCount =
                receiverCounts.get(outgoingModel) || 0;
              if (
                uniqueAfter(donorCounts, new Map([
                  [modelName, -exchangeCount],
                  [outgoingModel, exchangeCount],
                ])) > maximumUnique ||
                uniqueAfter(receiverCounts, new Map([
                  [modelName, exchangeCount],
                  [outgoingModel, -exchangeCount],
                ])) > maximumUnique
              ) {
                continue;
              }

              const concentrationDelta =
                (donorModelCount - exchangeCount) ** 2 +
                (receiverModelCount + exchangeCount) ** 2 -
                donorModelCount ** 2 - receiverModelCount ** 2 +
                (donorOutgoingCount + exchangeCount) ** 2 +
                (receiverOutgoingCount - exchangeCount) ** 2 -
                donorOutgoingCount ** 2 - receiverOutgoingCount ** 2;
              if (concentrationDelta >= 0) continue;
              const candidate = {
                pairs,
                concentrationDelta,
                receiverModelCount,
                exchangeCount,
                donorMap,
                receiverMap,
                outgoingModel,
              };
              if (
                !best ||
                candidate.concentrationDelta < best.concentrationDelta ||
                (candidate.concentrationDelta === best.concentrationDelta &&
                  (candidate.receiverModelCount < best.receiverModelCount ||
                    (candidate.receiverModelCount === best.receiverModelCount &&
                      (candidate.exchangeCount < best.exchangeCount ||
                        (candidate.exchangeCount === best.exchangeCount &&
                          `${candidate.donorMap}:${candidate.receiverMap}:${candidate.outgoingModel}`
                            .localeCompare(`${best.donorMap}:${best.receiverMap}:${best.outgoingModel}`) < 0)))))
              ) {
                best = candidate;
              }
            }
          }
        }
        if (!best) break;
        for (const { donorIndex, receiverIndex } of best.pairs) {
          [sources[donorIndex], sources[receiverIndex]] =
            [sources[receiverIndex], sources[donorIndex]];
        }
        moved = true;
      }
    }
    if (!moved) break;
  }
  return spreadRepeatedEnemyModelsWithinMaps(targets, sources);
}

function spreadRepeatedEnemyModelsWithinMaps(targets, initialSources) {
  const sources = [...initialSources];
  const indicesByMap = new Map();
  targets.forEach((target, index) => {
    if (!indicesByMap.has(target.mapId)) indicesByMap.set(target.mapId, []);
    indicesByMap.get(target.mapId).push(index);
  });

  const distanceSquared = (leftIndex, rightIndex) => {
    const left = targets[leftIndex].position;
    const right = targets[rightIndex].position;
    if (!left || !right) return Math.abs(leftIndex - rightIndex) ** 2;
    return (
      (left.x - right.x) ** 2 +
      (left.y - right.y) ** 2 +
      (left.z - right.z) ** 2
    );
  };

  for (const indices of indicesByMap.values()) {
    const groups = new Map();
    for (const index of indices) {
      const source = sources[index];
      if (!groups.has(source.modelName)) groups.set(source.modelName, []);
      groups.get(source.modelName).push({ source, originalIndex: index });
    }
    const orderedGroups = [...groups]
      .sort((left, right) =>
        (left[1].length === 1) - (right[1].length === 1) ||
        left[1].length - right[1].length ||
        left[0].localeCompare(right[0]));
    const availableTargets = new Set(indices);
    const assignedByTarget = new Map();

    for (const [, group] of orderedGroups) {
      const modelTargets = [];
      for (const { source, originalIndex } of group) {
        const candidates = [...availableTargets]
          .filter((targetIndex) => source.id !== targets[targetIndex].id)
          .map((targetIndex) => ({
            targetIndex,
            separation: modelTargets.length === 0
              ? Number.POSITIVE_INFINITY
              : Math.min(...modelTargets.map((placedIndex) =>
                  distanceSquared(targetIndex, placedIndex))),
            keepsInitialRandomPosition: targetIndex === originalIndex ? 0 : 1,
          }))
          .sort((left, right) =>
            right.separation - left.separation ||
            left.keepsInitialRandomPosition - right.keepsInitialRandomPosition ||
            left.targetIndex - right.targetIndex);
        if (candidates.length > 0) {
          const targetIndex = candidates[0].targetIndex;
          assignedByTarget.set(targetIndex, source);
          availableTargets.delete(targetIndex);
          modelTargets.push(targetIndex);
          continue;
        }

        // A final source can occasionally be left with only its vanilla slot.
        // Exchange it with an earlier assignment when both resulting slots
        // remain non-vanilla.
        const blockedTarget = [...availableTargets][0];
        const repair = [...assignedByTarget]
          .find(([assignedTarget, assignedSource]) =>
            source.id !== targets[assignedTarget].id &&
            assignedSource.id !== targets[blockedTarget].id);
        if (!repair) {
          throw new Error("Could not spread repeated enemy models safely.");
        }
        const [assignedTarget, assignedSource] = repair;
        assignedByTarget.set(assignedTarget, source);
        assignedByTarget.set(blockedTarget, assignedSource);
        availableTargets.delete(blockedTarget);
        modelTargets.push(assignedTarget);
      }
    }
    for (const [targetIndex, source] of assignedByTarget) {
      sources[targetIndex] = source;
    }
  }
  return sources;
}

function randomizeStartingClasses(config, catalog) {
  if (
    (!config.randomizeStartingClass && !config.randomizeStartingEquipment) ||
    !catalog?.startingClasses?.length
  ) {
    return [];
  }
  const classes = catalog.startingClasses.filter(
    (entry) => !config.preserveDeprived || entry.id !== "deprived",
  );
  const statsRng = createStream(
    config.seed,
    "starting-classes",
    EXISTING_STREAM_VERSION,
  );
  const equipmentRng = createStream(
    config.seed,
    "starting-equipment",
    EXISTING_STREAM_VERSION,
  );
  const startingAttributeFields = [
    "baseVit", "baseWil", "baseEnd", "baseStr",
    "baseDex", "baseMag", "baseFai", "baseLuc",
  ];
  const vanillaAttributeVectors = new Set(classes.map((entry) =>
    startingAttributeFields.map((field) => Number(entry.start[field])).join(","),
  ));
  const generatedAttributeVectors = new Set();
  const randomizeAttributes = (target) => {
    const total = startingAttributeFields.reduce(
      (sum, field) => sum + Number(target.start[field]),
      0,
    );
    for (let attempt = 0; attempt < 256; attempt += 1) {
      const values = Array(startingAttributeFields.length).fill(8);
      let remaining = total - values.reduce((sum, value) => sum + value, 0);
      while (remaining > 0) {
        const available = values
          .map((value, index) => (value < 15 ? index : -1))
          .filter((index) => index >= 0);
        if (available.length === 0) {
          throw new Error(`Could not distribute starting stats for ${target.name}.`);
        }
        values[available[statsRng.int(available.length)]] += 1;
        remaining -= 1;
      }
      const key = values.join(",");
      if (!vanillaAttributeVectors.has(key) && !generatedAttributeVectors.has(key)) {
        generatedAttributeVectors.add(key);
        return Object.fromEntries(
          startingAttributeFields.map((field, index) => [field, values[index]]),
        );
      }
    }
    throw new Error(`Could not create unique randomized stats for ${target.name}.`);
  };
  const finalStats = classes.map((target) =>
    config.randomizeStartingClass
      ? randomizeAttributes(target)
      : Object.fromEntries(startingAttributeFields.map(
          (field) => [field, Number(target.start[field])],
        )),
  );
  const equipmentPools = catalog.startingEquipmentPools;
  const hasGeneralEquipmentPools = Boolean(
    equipmentPools?.weapons?.length &&
      equipmentPools?.helms?.length &&
      equipmentPools?.armors?.length &&
      equipmentPools?.gauntlets?.length &&
      equipmentPools?.legs?.length,
  );
  const specialIds = new Set(["hunter", "sorcerer", "pyromancer", "cleric"]);
  const vanillaStartingWeaponIds = new Set();
  const vanillaStartingArmorIds = new Set();
  for (const itemLot of catalog.startingItemLots || []) {
    for (const [name, value] of Object.entries(itemLot.cells || {})) {
      if (name.startsWith("lotItemId") && Number(value) > 0) {
        vanillaStartingWeaponIds.add(Number(value));
      }
    }
  }
  for (const startingClass of catalog.startingClasses) {
    for (const row of [startingClass.display, startingClass.start]) {
      for (const field of ["equip_Wep_Right", "equip_Subwep_Right", "equip_Wep_Left", "equip_Subwep_Left"]) {
        if (Number(row[field]) >= 0) vanillaStartingWeaponIds.add(Number(row[field]));
      }
      for (const field of ["equip_Helm", "equip_Armer", "equip_Gaunt", "equip_Leg"]) {
        if (Number(row[field]) >= 0) vanillaStartingArmorIds.add(Number(row[field]));
      }
    }
  }
  const randomArmorPools = {
    helms: (equipmentPools?.helms || []).filter(
      (item) => !vanillaStartingArmorIds.has(item.id),
    ),
    armors: (equipmentPools?.armors || []).filter(
      (item) => !vanillaStartingArmorIds.has(item.id),
    ),
    gauntlets: (equipmentPools?.gauntlets || []).filter(
      (item) => !vanillaStartingArmorIds.has(item.id),
    ),
    legs: (equipmentPools?.legs || []).filter(
      (item) => !vanillaStartingArmorIds.has(item.id),
    ),
  };
  // One shared set makes the no-duplicate rule explicit across every class
  // and every armor slot, even if future game data contains overlapping IDs.
  const usedArmorIds = new Set();
  const pickUnique = (pool, used, label) => {
    const available = pool.filter((item) => !used.has(item.id));
    if (available.length === 0) {
      throw new Error(`No unique options remain in the ${label} pool.`);
    }
    const selected = available[equipmentRng.int(available.length)];
    used.add(selected.id);
    return selected;
  };
  const weaponAssignments = new Map();
  if (config.randomizeStartingEquipment && hasGeneralEquipmentPools) {
    const requests = [];
    classes.forEach((target, index) => {
      const stats = finalStats[index];
      const baseStrength = Number(stats.baseStr);
      const otherwiseUsableWeapons = equipmentPools.weapons.filter(
        (weapon) =>
          weapon.dexterity <= Number(stats.baseDex) &&
          weapon.intelligence <= Number(stats.baseMag) &&
          weapon.faith <= Number(stats.baseFai) &&
          !vanillaStartingWeaponIds.has(weapon.id) &&
          weapon.id < 2_000_000 &&
          weapon.id % 1_000 === 0 &&
          weapon.name !== "Fists" &&
          !(weapon.id >= 1_200_000 && weapon.id < 1_300_000),
      );
      const oneHandedWeapons = otherwiseUsableWeapons.filter(
        (weapon) => weapon.strength <= baseStrength,
      );
      const twoHandCompatibleWeapons = otherwiseUsableWeapons.filter(
        (weapon) => weapon.strength <= Math.floor(baseStrength * 1.5),
      );
      const roles = specialIds.has(target.id)
        ? ["primary", "offhand", "special"]
        : ["primary", "offhand"];
      for (const role of roles) {
        const candidates =
          role === "primary"
            ? twoHandCompatibleWeapons.filter(
                (weapon) => weapon.isPrimaryWeapon === true,
              )
            : oneHandedWeapons;
        if (candidates.length === 0) {
          throw new Error(
            `Not enough compatible equipment for ${target.name}:${role}.`,
          );
        }
        requests.push({
          key: `${target.id}:${role}`,
          candidates: equipmentRng.shuffle(candidates),
        });
      }
    });

    // Bipartite matching gives every slot a unique weapon and can reassign an
    // earlier choice when a class has fewer compatible alternatives.
    requests.sort(
      (left, right) =>
        left.candidates.length - right.candidates.length ||
        left.key.localeCompare(right.key),
    );
    const ownerByItemId = new Map();
    const requestByKey = new Map(requests.map((request) => [request.key, request]));
    const assign = (request, seenItems, seenRequests) => {
      if (seenRequests.has(request.key)) return false;
      seenRequests.add(request.key);
      for (const candidate of request.candidates) {
        if (seenItems.has(candidate.id)) continue;
        seenItems.add(candidate.id);
        const currentOwnerKey = ownerByItemId.get(candidate.id);
        if (
          !currentOwnerKey ||
          assign(
            requestByKey.get(currentOwnerKey),
            seenItems,
            seenRequests,
          )
        ) {
          ownerByItemId.set(candidate.id, request.key);
          weaponAssignments.set(request.key, candidate);
          return true;
        }
      }
      return false;
    };
    for (const request of requests) {
      if (!assign(request, new Set(), new Set())) {
        throw new Error(
          `Could not assign a unique weapon to ${request.key}.`,
        );
      }
    }
  }

  return classes.map((target, index) => {
    const stats = finalStats[index];
    let equipment = null;
    if (config.randomizeStartingEquipment && hasGeneralEquipmentPools) {
      const preserveVanillaArmor = target.id === "deprived";
      const vanillaArmor = (field, name) => ({
        id: Number(target.start[field]),
        name,
      });
      equipment = {
        pickupWeapon: weaponAssignments.get(`${target.id}:primary`),
        pickupOffhand: weaponAssignments.get(`${target.id}:offhand`),
        pickupSpecial: specialIds.has(target.id)
          ? weaponAssignments.get(`${target.id}:special`)
          : null,
        helm: preserveVanillaArmor
          ? vanillaArmor("equip_Helm", "No helmet")
          : pickUnique(randomArmorPools.helms, usedArmorIds, "helm"),
        armor: preserveVanillaArmor
          ? vanillaArmor("equip_Armer", "No chest armor")
          : pickUnique(randomArmorPools.armors, usedArmorIds, "chest armor"),
        gauntlets: preserveVanillaArmor
          ? vanillaArmor("equip_Gaunt", "No gauntlets")
          : pickUnique(randomArmorPools.gauntlets, usedArmorIds, "gauntlets"),
        legs: preserveVanillaArmor
          ? vanillaArmor("equip_Leg", "No leg armor")
          : pickUnique(randomArmorPools.legs, usedArmorIds, "leg armor"),
        preserveVanillaArmor,
      };
    }
    return {
      slot: target.id,
      name: target.name,
      from: target.name,
      to: config.randomizeStartingClass
        ? `${target.name} with randomized stats`
        : target.name,
      statsFrom: target.id,
      stats: config.randomizeStartingClass ? stats : null,
      equipmentFrom: target.id,
      equipment,
      randomizeStats: config.randomizeStartingClass,
      randomizeEquipment:
        config.randomizeStartingEquipment && hasGeneralEquipmentPools,
    };
  });
}

function randomizeNpcFashion(config, catalog) {
  if (!config.fashionSouls || !catalog?.enemySlots?.length) return [];
  const pools = catalog.startingEquipmentPools;
  const slotPools = {
    helm: pools?.helms || [],
    armor: pools?.armors || [],
    gauntlets: pools?.gauntlets || [],
    legs: pools?.legs || [],
  };
  if (Object.values(slotPools).some((pool) => pool.length === 0)) {
    throw new Error("Fashion Souls requires complete armor pools from imported game data.");
  }

  const appearances = new Map();
  for (const slot of catalog.enemySlots) {
    if (slot.modelName !== "c0000" || slot.charaInitId < 0) continue;
    const current = appearances.get(slot.charaInitId) || [];
    current.push(slot.id);
    appearances.set(slot.charaInitId, current);
  }
  const targets = [...appearances].sort(([left], [right]) => left - right);
  const rng = createStream(config.seed, "fashion-souls", config.version);
  const shuffledPools = Object.fromEntries(
    Object.entries(slotPools).map(([name, pool]) => [name, rng.shuffle(pool)]),
  );
  const pick = (name, index) => {
    const pool = shuffledPools[name];
    return pool[index % pool.length];
  };
  return targets.map(([charaInitId, sourceSlots], index) => ({
    charaInitId,
    sourceSlots: [...sourceSlots].sort(),
    helm: pick("helm", index),
    armor: pick("armor", index),
    gauntlets: pick("gauntlets", index),
    legs: pick("legs", index),
  }));
}

function randomizeBosses(config) {
  if (!config.randomizeBosses) return [];
  const rng = enemyStream(config, "bosses");
  const bossIndex = byId(bosses);
  return bossSlots.map((slot) => {
    const candidates = bosses.filter(
      (boss) =>
        boss.safe &&
        boss.arena.every((tag) => slot.capabilities.includes(tag)),
    );
    const pool = candidates.length > 0 ? candidates : [bossIndex.get(slot.original)];
    const replacement = pool[rng.int(pool.length)];
    return {
      slot: slot.id,
      map: slot.map,
      from: bossIndex.get(slot.original).name,
      to: replacement.name,
      compatibility: candidates.length > 0 ? "safe" : "vanilla-fallback",
    };
  });
}

function randomizeItems(config) {
  const itemIndex = byId(items);
  const normalItems = items.filter((item) => !item.progression);
  const keyItems = items.filter((item) => item.progression);
  const keyLocations = itemLocations.filter(
    (location) => itemIndex.get(location.original).progression,
  );
  const assignments = new Map(
    itemLocations.map((location) => [location.id, itemIndex.get(location.original)]),
  );
  const keyDestinationIds = new Set();

  if (config.randomizeProtectedItems) {
    const rng = createStream(config.seed, "progression", EXISTING_STREAM_VERSION);
    const safeLocations = itemLocations
      .filter((location) => location.acceptsProgression)
      .sort((left, right) => left.sphere - right.sphere);
    const available = rng.shuffle(safeLocations.filter((location) => location.sphere <= 1));
    keyItems.forEach((item, index) => {
      const destination = available[index % available.length];
      const originalLocation = keyLocations.find(
        (location) => location.original === item.id,
      );
      const displacedItem = assignments.get(destination.id);
      assignments.set(destination.id, item);
      assignments.set(originalLocation.id, displacedItem);
      keyDestinationIds.add(destination.id);
    });
  }

  if (config.randomizeItems) {
    const rng = createStream(config.seed, "items", EXISTING_STREAM_VERSION);
    const targetLocations = itemLocations.filter(
      (location) => !keyDestinationIds.has(location.id),
    );
    const fixedKeyIds = new Set(
      config.randomizeProtectedItems
        ? []
        : keyLocations.map((location) => location.id),
    );
    const randomizableLocations = targetLocations.filter(
      (location) => !fixedKeyIds.has(location.id),
    );
    let shuffled = rng.shuffle(normalItems);

    const promoteCategory = (category, sphere, startIndex = 0) => {
      const targetIndex = randomizableLocations.findIndex(
        (location, index) => index >= startIndex && location.sphere <= sphere,
      );
      const itemIndexByCategory = shuffled.findIndex(
        (item, index) => index >= startIndex && item.category === category,
      );
      if (targetIndex >= 0 && itemIndexByCategory >= 0) {
        [randomizableLocations[startIndex], randomizableLocations[targetIndex]] = [
          randomizableLocations[targetIndex],
          randomizableLocations[startIndex],
        ];
        [shuffled[startIndex], shuffled[itemIndexByCategory]] = [
          shuffled[itemIndexByCategory],
          shuffled[startIndex],
        ];
      }
    };

    let guaranteed = 0;
    if (config.guaranteeEarlyWeapon) {
      promoteCategory("weapon", 0, guaranteed);
      guaranteed += 1;
    }
    if (config.balancedEarlyLoot) {
      promoteCategory("shield", 1, guaranteed);
      guaranteed += 1;
      promoteCategory("upgrade", 1, guaranteed);
    }
    randomizableLocations.forEach((location, index) => {
      assignments.set(location.id, shuffled[index % shuffled.length]);
    });
  }

  if (!config.randomizeItems && !config.randomizeProtectedItems) return [];

  return itemLocations.map((location) => {
    const original = itemIndex.get(location.original);
    const replacement = assignments.get(location.id);
    return {
      location: location.id,
      map: location.map,
      sphere: location.sphere,
      from: original.name,
      to: replacement.name,
      progression: replacement.progression,
      preserved: original.id === replacement.id,
    };
  });
}

export function generate(inputConfig, { gameCatalog = null } = {}) {
  const config = normalizeConfig(inputConfig);
  const errors = validateConfig(config);
  if (errors.length > 0) {
    throw new Error(errors.join("\n"));
  }
  if (gameCatalog && gameCatalog.schemaVersion !== 22) {
    throw new Error(
      `Catalog schema ${gameCatalog.schemaVersion} is obsolete. ` +
        "Verify the clean game and import its data again.",
    );
  }

  const extractedData = Boolean(
    gameCatalog?.enemySlots?.length && gameCatalog?.enemyArchetypes?.length,
  );
  const lordRewardsEnabled = config.randomizeLordvessel || config.randomizeLordSouls;
  const isolateProgressionPool =
    config.separateProgressionItems || lordRewardsEnabled;
  const dragonPlan = extractedData
    ? buildDragonPlan(config, gameCatalog)
    : null;
  const bossPlan = extractedData
    ? randomizeExtractedBosses(config, gameCatalog, dragonPlan)
    : null;
  const chestMimicPlan = extractedData
    ? randomizeChestMimics(config, gameCatalog)
    : [];
  const protectedWorldLotIds = new Set(
    (gameCatalog?.worldItemLots || [])
      .filter((lot) => lot.protectedProgression)
      .map((lot) => lot.rowId),
  );
  const preservedMimicRewardLotIds = new Set(
    chestMimicPlan
      .filter((placement) => protectedWorldLotIds.has(placement.awardItemLotId))
      .map((placement) => placement.awardItemLotId),
  );
  const itemLotPlan = extractedData
    ? randomizeExtractedItemLots(
        config,
        gameCatalog,
        preservedMimicRewardLotIds,
      )
    : null;
  const enemyPlan = extractedData
    ? randomizeExtractedEnemies(config, gameCatalog, dragonPlan, bossPlan)
    : randomizePrototypeEnemies(config);
  const useReplacementEnemyDrops =
    extractedData &&
    config.useReplacementEnemyDrops &&
    !config.randomizeEnemyDrops;
  const result = {
    schemaVersion: 1,
    randomizerVersion: config.version,
    dataStatus: extractedData ? "extracted" : "prototype",
    warning: extractedData
      ? "Real game data detected. The output uses conservative slots and validated MSB/PARAM edits."
      : "This result uses development data and does not contain real IDs for a game patch.",
    seed: config.seed,
    config,
    placements: {
      enemies: useReplacementEnemyDrops
        ? enemyPlan.map((placement) => ({
            ...placement,
            useReplacementDrops: true,
          }))
        : enemyPlan,
      bosses: extractedData
        ? bossPlan
        : randomizeBosses(config),
      items: extractedData
        ? itemLotPlan.items
        : randomizeItems(config),
      startingClasses: extractedData
        ? randomizeStartingClasses(config, gameCatalog)
        : [],
      npcFashion: extractedData
        ? randomizeNpcFashion(config, gameCatalog)
        : [],
      gifts: extractedData ? itemLotPlan.gifts : [],
      enemyDrops: extractedData
        ? itemLotPlan.enemyDrops
        : [],
      shops: extractedData ? itemLotPlan.shops : [],
      chestMimics: chestMimicPlan,
    },
    validation: {
      valid: true,
      finalBossReachable: !(
        config.randomizeProtectedItems ||
        config.randomizeLordvessel ||
        config.randomizeLordSouls
      ),
      notes: extractedData
        ? [
            "All hostile regular-enemy slots use a count-preserving global permutation within a 30-character-model total map budget; friendly NPCs and invisible technical helpers stay vanilla.",
            config.enemyScaling === "progressive"
              ? "Progressive scaling adds +10% max HP and outgoing damage per Bell, Lordvessel, and Lord Soul obtained."
              : config.enemyScaling === "area"
                ? "Area scaling uses destination combat stats while retaining a bounded share of each regular enemy's native health and physical damage-type defenses."
                : "Vanilla scaling keeps each enemy's original combat stats.",
            "Bosses use a safe permutation and are grounded at their destination encounter; dragons only exchange complete linked dragon groups.",
            config.mimicChance > 0
              ? `${chestMimicPlan.length} chests converted to mimics at ${config.mimicChance}% chance; protected chest rewards stay unchanged and are granted after the mimic is defeated.`
              : "Normal chests stayed vanilla (mimic chance is 0%).",
            ...(config.randomizeBosses
              ? [
                  config.keepBedOfChaosFloorIntact
                    ? "The Bed of Chaos arena floor stays intact for the replacement boss encounter."
                    : "The Bed of Chaos keeps its vanilla branch and collapsing-floor progression.",
                ]
              : []),
            config.randomizeProtectedItems && !isolateProgressionPool
              ? "Protected world items joined the full item pool; the two Asylum escape keys stayed vanilla."
              : config.randomizeProtectedItems || lordRewardsEnabled
                ? "Protected progression items and selected boss rewards were shuffled only among progression locations; the two Asylum escape keys stayed vanilla."
                : "World items were randomized while protected progression lots stayed vanilla.",
            ...(isolateProgressionPool
              ? [
                  "Progression item lots located in the DLC stayed vanilla so protected items are not moved into DLC locations.",
                ]
              : []),
            config.randomizeStartingClass
              ? "Starting-class base stats were redistributed."
              : "Starting-class base stats were preserved.",
            config.randomizeStartingEquipment
              ? "Asylum pickups were selected for each class's final stats."
              : "Starting loadouts were preserved.",
            config.fashionSouls
              ? "Fashion Souls randomized only the equipped armor of human NPC profiles; weapons, AI, body parts, and teams were preserved."
              : "NPC outfits were preserved.",
            config.randomizeGifts
              ? "Items granted by NPCs joined the enabled global item pool."
              : config.randomizeLordvessel
                ? "NPC gifts were preserved apart from the separately randomized Lordvessel."
                : "NPC gifts were preserved.",
            config.randomizeLordvessel
              ? "The Lordvessel was shuffled among accessible early-world progression pickups."
              : "The Lordvessel stayed at its original location.",
            config.randomizeLordSouls
              ? "Lord Souls were shuffled among protected world pickups."
              : "Lord Soul rewards stayed at their original locations.",
            config.randomizeEnemyDrops
              ? "Enemy drops joined the enabled global item pool."
              : config.useReplacementEnemyDrops
                ? "Regular randomized enemies use their replacement's native drops; boss rewards remain tied to their encounters."
                : "Drops from each original enemy slot were preserved.",
            config.guaranteedEnemyDrops
              ? "Every catalogued enemy drop lot was normalized to a 100% total item chance."
              : "Enemy drop rates were preserved.",
            config.randomizeShops
              ? config.progressionLogic
                ? "Non-spell shop inventory joined the enabled global item pool; spell shop rows stayed vanilla to preserve attunement, while arrows, bolts, and throwable stock stayed shop-only and protected progression stock stayed protected."
                : "Non-spell shop inventory joined the enabled global item pool; spell shop rows stayed vanilla to preserve attunement, while arrows, bolts, and throwable stock stayed shop-only."
              : "Shops were preserved.",
          ]
        : config.randomizeProtectedItems
          ? ["Prototype progression was validated through the opening sphere; full graph validation remains pending."]
          : ["Key items were preserved."],
    },
  };

  result.placementHash = createHash("sha256")
    .update(JSON.stringify({
      placements: result.placements,
      guaranteedEnemyDrops: config.guaranteedEnemyDrops,
    }))
    .digest("hex");
  return result;
}
