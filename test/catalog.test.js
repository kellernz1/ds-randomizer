import test from "node:test";
import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { generate } from "../src/core/generator.js";
import { defaultConfig } from "../src/core/config.js";

async function catalog() {
  const data = JSON.parse(await readFile("data/dsr-catalog.json", "utf8"));
  const equipType = (category, name) =>
    category === 0
      ? 0
      : category === 0x10000000
        ? 1
        : category === 0x20000000
          ? 2
          : /^(Sorcery|Pyromancy|Miracle):/u.test(name)
            ? 4
            : 3;
  const hydrate = (lots, base) =>
    lots.map((lot, lotIndex) => ({
      ...lot,
      entries: (lot.entries?.length
        ? lot.entries
        : [{ itemId: base + lotIndex, category: 0x40000000, quantity: 1 }]
      ).map((entry, entryIndex) => ({
        ...entry,
        slot: entry.slot ?? entryIndex + 1,
        equipType: entry.equipType ?? equipType(entry.category, lot.name),
        name: entry.name ?? lot.name,
      })),
    }));
  return {
    ...data,
    schemaVersion: 22,
    gifts: hydrate(data.gifts, 8_000_000),
    enemyDropLots: hydrate(data.enemyDropLots, 8_100_000),
    worldItemLots: hydrate(data.worldItemLots, 8_200_000),
  };
}

function vanillaStartingIds(gameCatalog) {
  const weapons = new Set(
    gameCatalog.startingItemLots.flatMap((entry) =>
      Object.entries(entry.cells)
        .filter(([name, value]) => name.startsWith("lotItemId") && value > 0)
        .map(([, value]) => value),
    ),
  );
  const armor = new Set();
  for (const startingClass of gameCatalog.startingClasses) {
    for (const row of [startingClass.display, startingClass.start]) {
      for (const field of [
        "equip_Wep_Right",
        "equip_Subwep_Right",
        "equip_Wep_Left",
        "equip_Subwep_Left",
      ]) {
        if (row[field] >= 0) weapons.add(row[field]);
      }
      for (const field of [
        "equip_Helm",
        "equip_Armer",
        "equip_Gaunt",
        "equip_Leg",
      ]) {
        if (row[field] >= 0) armor.add(row[field]);
      }
    }
  }
  return { weapons, armor };
}

function assertNoCustomThinkParamConflicts(result) {
  const definitions = new Map();
  for (const placement of [
    ...result.placements.enemies,
    ...result.placements.bosses,
  ]) {
    if (placement.baseThinkParamId === undefined) continue;
    const definition = JSON.stringify({
      baseThinkParamId: placement.baseThinkParamId,
      destinationThinkParamId: placement.destinationThinkParamId,
      preserveDestinationPerception:
        placement.preserveDestinationPerception === true,
    });
    const previous = definitions.get(placement.targetThinkParamId);
    if (previous !== undefined) {
      assert.equal(
        definition,
        previous,
        `custom NpcThinkParam ${placement.targetThinkParamId} has conflicting definitions`,
      );
    } else {
      definitions.set(placement.targetThinkParamId, definition);
    }
  }
}

test("real catalog produces deterministic enemies with visibly different models", async () => {
  const gameCatalog = await catalog();
  const config = { ...defaultConfig, seed: "real-catalog-01" };
  const first = generate(config, { gameCatalog });
  const second = generate(config, { gameCatalog });
  assert.equal(first.dataStatus, "extracted");
  assert.equal(first.placementHash, second.placementHash);
  assertNoCustomThinkParamConflicts(first);
  assert.ok(first.placements.enemies.some((placement) => placement.changed));
  const healthFactors = first.placements.enemies
    .map((placement) => placement.nativeHealthFactor)
    .filter((factor) => factor !== undefined);
  assert.ok(healthFactors.some((factor) => factor < 0.9));
  assert.ok(healthFactors.some((factor) => factor > 1.1));
  assert.ok(healthFactors.every((factor) => factor >= 0.5 && factor <= 2));
  assert.ok(first.placements.enemies.length > 1_500);
  assert.ok(
    first.placements.enemies.filter((placement) => placement.entityId >= 0).length >
      950,
  );
  assert.ok(
    first.placements.enemies.some(
      (placement) => placement.targetModelName !== placement.modelName,
    ),
  );
  assert.ok(
    first.placements.enemies.every(
      (placement) =>
        placement.modelName !== "c2791" &&
        placement.targetModelName !== "c2791",
    ),
    "translucent Kiln Black Knight memories must remain scenery-only helpers",
  );
  assert.ok(
    first.placements.enemies.filter(
      (placement) =>
        placement.map === "m18_01_00_00" &&
        placement.targetModelName !== placement.modelName,
    ).length >= 15,
  );
  const scaled = first.placements.enemies
    .map((placement) => placement.scaledNpcParamId)
    .filter((id) => id !== null);
  assert.equal(new Set(scaled).size, scaled.length);
  assert.equal(
    scaled.length,
    first.placements.enemies.filter(
      (placement) =>
        placement.changed ||
        placement.initialTeamType !== undefined ||
        placement.makeTangible === true,
    ).length,
  );
  const vanillaScaling = generate(
    { ...config, enemyScaling: "vanilla" },
    { gameCatalog },
  );
  assert.ok(
    vanillaScaling.placements.enemies.every(
      (placement) =>
        placement.scaledNpcParamId === null ||
        placement.makeTangible === true ||
        placement.removeSkeletonRevival === true ||
        placement.initialTeamType !== undefined,
    ),
  );
  assert.ok(
    vanillaScaling.placements.enemies
      .filter((placement) => placement.makeTangible === true)
      .every((placement) => placement.scaledNpcParamId !== null),
  );
  assert.deepEqual(
    vanillaScaling.placements.enemies.map((placement) => placement.sourceSlot),
    first.placements.enemies.map((placement) => placement.sourceSlot),
  );
  assert.ok(
    first.placements.enemies.every((placement) =>
      [
        "count-preserving-unrestricted-permutation",
        "count-preserving-identical-source-permutation",
        "count-preserving-fixed-point",
        "passive-asylum-source-ai-permutation",
        "passive-new-londo-entrance-permutation",
        "passive-until-attacked-permutation",
        "passive-parish-bonfire-permutation",
        "passive-egg-carrier-permutation",
        "active-darkroot-butterfly-path-permutation",
        "grounded-new-londo-ghost-slot-permutation",
        "dragon-only-group-permutation",
        "static-bridge-dragon-permutation",
        "disabled-extra-bell-gargoyle-body",
        "disabled-extra-bell-gargoyle-part",
        "disabled-hellkite-flight-auxiliary",
        "linked-dragon-part-permutation",
        "disabled-unmatched-dragon-part",
        "synthetic-linked-dragon-part",
        "portable-hydra-dragon-permutation",
        "synthetic-linked-hydra-head",
        "linked-hydra-dragon-permutation",
        "disabled-native-hydra-head",
        "linked-mass-of-souls-group-permutation",
        "compact-mass-of-souls-replacement",
        "disabled-replaced-mass-wisp",
        "grounded-linked-boss-auxiliary",
        "linked-boss-part-permutation",
        "disabled-bed-of-chaos-script-part",
        "disabled-extra-four-kings-body",
      ].includes(placement.compatibility),
    ),
  );

  const slots = new Map(gameCatalog.enemySlots.map((slot) => [slot.id, slot]));
  const activeReplacementThinkParams = new Map([
    ["c2670", 267000],
    ["c2680", 268000],
    ["c3330", 333000],
    ["c2280", 228000],
    ["c2300", 230000],
    ["c2780", 278000],
  ]);
  const ordinaryPlacements = first.placements.enemies.filter(
    (placement) =>
      !placement.linkedDragonGroup && !placement.linkedEnemyGroup,
  );
  assert.equal(
    new Set(ordinaryPlacements.map((placement) => placement.sourceSlot)).size,
    ordinaryPlacements.length,
  );
  const crowDemonsByMap = new Map();
  for (const placement of ordinaryPlacements.filter(
    (entry) => entry.targetModelName === "c2310",
  )) {
    if (!crowDemonsByMap.has(placement.map)) {
      crowDemonsByMap.set(placement.map, []);
    }
    crowDemonsByMap.get(placement.map).push(slots.get(placement.slot).position);
  }
  assert.ok(
    [...crowDemonsByMap.values()].some((positions) => positions.length > 1),
  );
  for (const positions of crowDemonsByMap.values()) {
    for (let left = 0; left < positions.length; left += 1) {
      for (let right = left + 1; right < positions.length; right += 1) {
        assert.ok(
          Math.hypot(
            positions[left].x - positions[right].x,
            positions[left].y - positions[right].y,
            positions[left].z - positions[right].z,
          ) >= 40,
          "repeated Crow Demons must be dispersed within each map",
        );
      }
    }
  }
  const newLondoSolidGhostSlotReplacements = ordinaryPlacements.filter(
    (placement) => {
      const target = slots.get(placement.slot);
      return target?.mapId === "m16_00_00_00" &&
        ["c2670", "c2680"].includes(target.modelName) &&
        !["c2670", "c2680"].includes(placement.targetModelName);
    },
  );
  assert.ok(newLondoSolidGhostSlotReplacements.length > 0);
  assert.ok(newLondoSolidGhostSlotReplacements.every((placement) =>
    placement.compatibility === "grounded-new-londo-ghost-slot-permutation" &&
    Number.isFinite(placement.groundX) &&
    Number.isFinite(placement.groundY) &&
    Number.isFinite(placement.groundZ) &&
    typeof placement.targetCollisionName === "string"));
  const newLondoGroundAnchors = gameCatalog.enemySlots.filter(
    (slot) =>
      slot.mapId === "m16_00_00_00" &&
      slot.modelName === "c2390" &&
      !slot.dummy &&
      slot.position &&
      slot.collisionName,
  );
  assert.ok(
    newLondoSolidGhostSlotReplacements.every((placement) =>
      newLondoGroundAnchors.some((anchor) =>
        placement.groundX === anchor.position.x &&
        placement.groundY === anchor.position.y + 0.25 &&
        placement.groundZ === anchor.position.z &&
        placement.targetCollisionName === anchor.collisionName,
      ),
    ),
    "ordinary replacements for wall-phasing Ghosts must use an exact vanilla ground spawn",
  );
  assert.ok(
    ordinaryPlacements.every(
      (placement) =>
        !["c3501", "c3510", "c3511"].includes(placement.modelName) &&
        !["c3501", "c3510", "c3511"].includes(placement.targetModelName) &&
        slots.get(placement.slot).npcParamId > 0 &&
        slots.get(placement.sourceSlot).npcParamId > 0 &&
        slots.get(placement.slot).thinkParamId > 0 &&
        slots.get(placement.sourceSlot).thinkParamId > 0,
    ),
  );
  for (const map of gameCatalog.maps) {
    const finalModelBySlot = new Map(
      [...first.placements.enemies, ...first.placements.bosses]
        .filter((placement) => placement.map === map.id)
        .map((placement) => [placement.slot, placement.targetModelName]),
    );
    const declaredModels = new Set(
      gameCatalog.enemySlots
        .filter((slot) => slot.mapId === map.id)
        .map((slot) => finalModelBySlot.get(slot.id) ?? slot.modelName),
    );
    assert.ok(
      declaredModels.size <= 30,
      `${map.id} exceeded the Remastered model declaration budget: ` +
        declaredModels.size,
    );
  }
  const placementsBySlot = new Map(
    ordinaryPlacements.map((placement) => [placement.slot, placement]),
  );
  const massPlacements = first.placements.enemies.filter(
    (placement) => placement.linkedEnemyGroup?.startsWith("mass-of-souls-"),
  );
  assert.equal(massPlacements.length, 14);
  const masses = massPlacements.filter((placement) => placement.modelName === "c3500");
  const wisps = massPlacements.filter((placement) => placement.modelName === "c3501");
  assert.equal(masses.length, 2);
  assert.ok(masses.every((placement) =>
    placement.targetModelName !== "c3500" &&
    placement.compatibility === "compact-mass-of-souls-replacement"));
  assert.equal(wisps.length, 12);
  assert.ok(wisps.every((placement) => placement.disableEntity === true));
  assert.ok(
    first.placements.enemies
      .filter(
        (placement) =>
          ["c2670", "c2680"].includes(placement.targetModelName),
      )
      .every(
        (placement) =>
          placement.makeTangible === true &&
          placement.scaledNpcParamId !== null,
      ),
  );
  const hellkiteBridge = first.placements.enemies.find(
    (placement) => placement.slot === "m10_01_00_00:c3430_0000",
  );
  assert.ok(hellkiteBridge);
  assert.ok(
    ["c2300", "c3420", "c3421", "c3430", "c3520", "c3530", "c5351"]
      .includes(hellkiteBridge.targetModelName),
  );
  assert.notEqual(hellkiteBridge.targetModelName, "c3430");
  assert.equal(hellkiteBridge.staticBridgeDragon, true);
  assert.deepEqual(
    [hellkiteBridge.groundX, hellkiteBridge.groundY, hellkiteBridge.groundZ],
    [9.144, 9.55, -48.007],
  );
  assert.equal(hellkiteBridge.targetCollisionName, "h1113B1");
  assert.equal(hellkiteBridge.forceCombatActivation, true);
  assert.equal(hellkiteBridge.initialTeamType, 0);
  const disabledHellkiteAuxiliaries = first.placements.enemies.filter(
    (placement) =>
      placement.compatibility === "disabled-hellkite-flight-auxiliary",
  );
  assert.equal(disabledHellkiteAuxiliaries.length, 1);
  assert.equal(
    disabledHellkiteAuxiliaries[0].slot,
    "m10_01_00_00:c3430_0001",
  );
  assert.ok(
    disabledHellkiteAuxiliaries.every(
      (placement) => placement.disableEntity && placement.groundY === -1000,
    ),
  );
  const randomizedDrakes = first.placements.enemies.filter(
    (placement) => placement.targetModelName === "c3520",
  );
  assert.ok(randomizedDrakes.length > 10);
  assert.ok(
    randomizedDrakes.every(
      (placement) =>
        placement.sourceSlot === "m16_00_00_00:c3520_0007" &&
        placement.targetNpcParamId === 352002 &&
        (placement.compatibility === "passive-parish-bonfire-permutation" ||
          placement.targetThinkParamId === 352002) &&
        placement.targetBattleGoalId === 352002,
    ),
  );
  for (const slotId of [
    "m18_01_00_00:c2500_0000",
    "m18_01_00_00:c2500_0001",
    "m18_01_00_00:c2500_0005",
  ]) {
    const placement = placementsBySlot.get(slotId);
    const source = slots.get(placement.sourceSlot);
    assert.equal(
      placement.baseThinkParamId,
      activeReplacementThinkParams.get(source.modelName) ?? source.thinkParamId,
    );
    assert.ok(placement.targetThinkParamId >= 9_600_000);
    assert.equal(placement.passiveUntilAttacked, true);
    assert.equal(placement.initialTeamType, 2);
    assert.ok(placement.scaledNpcParamId !== null);
    assert.equal(
      placement.compatibility,
      "passive-asylum-source-ai-permutation",
    );
  }
  const asylumBoulderStairs = placementsBySlot.get(
    "m18_01_00_00:c2500_0002",
  );
  assert.ok(asylumBoulderStairs);
  assert.equal(asylumBoulderStairs.entityId, 1_810_103);
  assert.equal(asylumBoulderStairs.passiveUntilAttacked, undefined);
  assert.notEqual(
    asylumBoulderStairs.compatibility,
    "passive-asylum-source-ai-permutation",
  );
  const newLondoPassive = ordinaryPlacements.filter((placement) =>
    placement.slot.startsWith("m16_00_00_00:c2500_"),
  );
  assert.equal(newLondoPassive.length, 15);
  assert.ok(
    newLondoPassive.every(
      (placement) =>
        placement.passiveUntilAttacked === true &&
        placement.initialTeamType === 2 &&
        placement.scaledNpcParamId !== null &&
        placement.entityId >= 16_099_000 &&
        placement.compatibility ===
          "passive-new-londo-entrance-permutation",
    ),
  );
  const kilnPassive = placementsBySlot.get("m18_00_00_00:c2790_0002");
  assert.ok(kilnPassive);
  assert.equal(kilnPassive.entityId, 1800201);
  assert.equal(kilnPassive.passiveUntilAttacked, true);
  assert.equal(kilnPassive.initialTeamType, 2);
  assert.ok(kilnPassive.targetThinkParamId >= 9_600_000);
  assert.equal(
    kilnPassive.compatibility,
    "passive-until-attacked-permutation",
  );
  const parishPassive = first.placements.enemies.find(
    (placement) => placement.slot === "m10_01_00_00:c2300_0000",
  );
  assert.ok(parishPassive);
  assert.ok(parishPassive.entityId >= 0);
  assert.notEqual(parishPassive.targetModelName, "c2300");
  assert.equal(parishPassive.passiveUntilAttacked, true);
  assert.equal(parishPassive.holdAiUntilAttacked, true);
  assert.equal(parishPassive.initialTeamType, 2);
  assert.equal(
    parishPassive.compatibility,
    "passive-parish-bonfire-permutation",
  );
  assert.equal(parishPassive.forceCombatActivation, undefined);
  const stateManagedAsylumActors = new Set([
    "m18_01_00_00:c2500_0012",
    "m18_01_00_00:c2500_0013",
    "m18_01_00_00:c2500_0014",
    "m18_01_00_00:c2500_0015",
    "m18_01_00_00:c2500_0016",
    "m18_01_00_00:c2500_0017",
  ]);
  assert.ok(
    first.placements.enemies.every(
      (placement) => !stateManagedAsylumActors.has(placement.slot) &&
        !stateManagedAsylumActors.has(placement.sourceSlot),
    ),
    "opening corridor and sealed-cell actors must stay vanilla",
  );
  const revisitedAsylum = first.placements.enemies.filter((placement) =>
    placement.map === "m18_01_00_00" &&
    placement.entityId >= 1810200 && placement.entityId <= 1810213);
  assert.equal(revisitedAsylum.length, 8);
  assert.ok(revisitedAsylum.every((placement) => placement.changed));
  const activeMimics = ordinaryPlacements.filter(
    (placement) =>
      placement.targetModelName === "c2780" &&
      !placement.passiveUntilAttacked,
  );
  assert.ok(activeMimics.length > 0);
  assert.ok(
    activeMimics.every(
      (placement) =>
        placement.baseThinkParamId === 278000 &&
        placement.forceCombatActivation === true,
    ),
  );
  const activeSkeletons = ordinaryPlacements.filter((placement) =>
    ["c2900", "c2910", "c2920", "c2930", "c2940", "c2950", "c2960"]
      .includes(placement.targetModelName) && !placement.passiveUntilAttacked);
  assert.ok(activeSkeletons.length > 0);
  assert.ok(activeSkeletons.every((placement) =>
    placement.entityId >= 0 && placement.forceCombatActivation === true &&
    (placement.baseThinkParamId === undefined ||
      placement.baseThinkParamId === slots.get(placement.sourceSlot).thinkParamId)));
  const activeDarkrootPath = ordinaryPlacements.filter(
    (placement) =>
      ["m12_00_00_00", "m12_00_00_01"].includes(placement.map) &&
      placement.modelName === "c2330",
  );
  assert.ok(activeDarkrootPath.length > 20);
  assert.ok(
    activeDarkrootPath.every(
      (placement) =>
        placement.entityId >= 0 &&
        placement.forceCombatActivation === true &&
        placement.preserveDestinationPerception === false &&
        placement.compatibility ===
          "active-darkroot-butterfly-path-permutation",
    ),
  );
  let longestCycle = 0;
  for (const placement of ordinaryPlacements) {
    const visited = new Set();
    let current = placement.slot;
    while (!visited.has(current)) {
      visited.add(current);
      current = placementsBySlot.get(current).sourceSlot;
    }
    if (current === placement.slot) {
      longestCycle = Math.max(longestCycle, visited.size);
    }
  }
  assert.ok(longestCycle > 2);
  let ignoresMovementCompatibility = false;
  let ignoresSizeCompatibility = false;
  let ignoresDifficultyCompatibility = false;
  for (const placement of ordinaryPlacements.filter(
    (entry) => entry.changed,
  )) {
    const slot = slots.get(placement.slot);
    const source = slots.get(placement.sourceSlot);
    assert.equal(slot.teamType, 0);
    assert.notEqual(slot.modelName, "c0000");
    assert.equal(placement.targetModelName, source.modelName);
    assert.equal(placement.targetNpcParamId, source.npcParamId);
    assert.equal(
      placement.baseThinkParamId,
      activeReplacementThinkParams.get(source.modelName) ?? source.thinkParamId,
    );
    assert.equal(placement.destinationThinkParamId, slot.thinkParamId);
    assert.equal(
      placement.preserveDestinationPerception,
      placement.compatibility ===
        "active-darkroot-butterfly-path-permutation"
        ? false
        : true,
    );
    assert.ok(placement.targetThinkParamId >= 9_600_000);
    if (placement.passiveUntilAttacked) {
      assert.equal(placement.passiveUntilAttacked, true);
      assert.ok(
        [
          "passive-asylum-source-ai-permutation",
          "passive-new-londo-entrance-permutation",
          "passive-until-attacked-permutation",
          "passive-parish-bonfire-permutation",
          "passive-egg-carrier-permutation",
        ].includes(placement.compatibility),
      );
    } else {
      assert.equal(placement.passiveUntilAttacked, undefined);
    }
    ignoresMovementCompatibility ||= (
      source.npcType !== slot.npcType ||
      source.moveType !== slot.moveType ||
      source.disablePathMove !== slot.disablePathMove
    );
    ignoresSizeCompatibility ||= (
      source.hitRadius >
        Math.max(slot.hitRadius * 1.35, slot.hitRadius + 0.15) ||
      source.hitHeight >
        Math.max(slot.hitHeight * 1.35, slot.hitHeight + 0.4)
    );
    ignoresDifficultyCompatibility ||= (
      source.baseHp > Math.max(slot.baseHp * 2, slot.baseHp + 100) ||
      (slot.soulReward > 0 &&
        source.soulReward >
          Math.max(slot.soulReward * 3, slot.soulReward + 200))
    );
  }
  assert.ok(ignoresMovementCompatibility);
  assert.ok(ignoresSizeCompatibility);
  assert.ok(ignoresDifficultyCompatibility);
  assert.ok(
    ordinaryPlacements.every(
      (placement) =>
        !["c2731", "c3422", "c3431", "c3451", "c4511", "c5261",
        ].includes(placement.targetModelName),
    ),
  );
  assert.ok(
    first.placements.enemies.filter(
      (placement) => slots.get(placement.slot)?.dummy,
    ).length > 150,
  );
  assert.ok(
    first.placements.enemies.filter(
      (placement) => slots.get(placement.slot)?.eventModelLocked,
    ).length > 50,
  );
  const dragonModels = new Set([
    "c2300", "c2730", "c2731", "c3420", "c3421", "c3422", "c3430", "c3431",
    "c3520", "c3530", "c3531", "c4510", "c4511", "c5260", "c5261",
    "c5290", "c5291", "c5351", "c5353",
  ]);
  assert.ok(
    first.placements.enemies
      .filter((placement) => placement.linkedDragonGroup)
      .every(
        (placement) =>
          dragonModels.has(placement.modelName) &&
          dragonModels.has(placement.targetModelName),
      ),
  );
  const titaniteDemonBodies = first.placements.enemies.filter(
    (placement) => placement.modelName === "c2300",
  );
  assert.equal(titaniteDemonBodies.length, 8);
  assert.ok(titaniteDemonBodies.every(
    (placement) =>
      placement.linkedDragonGroup?.startsWith("titanite-demon-") &&
      placement.targetModelName !== "c2300" &&
      ["c3420", "c3421", "c3430", "c3520", "c3530", "c5351"].includes(
        placement.targetModelName,
      ),
  ));
  assert.ok(titaniteDemonBodies
    .filter((placement) => placement.slot !== "m10_01_00_00:c2300_0000")
    .every((placement) => placement.entityId >= 0 && placement.forceCombatActivation === true));
  assert.notEqual(titaniteDemonBodies.find((placement) =>
    placement.slot === "m14_01_00_00:c2300_0000")?.targetModelName, "c3530");
  const crystalButterflies = first.placements.enemies.filter(
    (placement) => placement.slot.startsWith("m17_00_00_00:c3230_"),
  );
  assert.equal(crystalButterflies.length, 3);
  assert.ok(crystalButterflies.every((placement) => placement.changed));
  const anorGargoyleBodies = first.placements.enemies.filter(
    (placement) => placement.modelName === "c5351",
  );
  assert.equal(anorGargoyleBodies.length, 2);
  assert.ok(anorGargoyleBodies.every(
    (placement) =>
      placement.linkedDragonGroup?.startsWith("anor-londo-gargoyle-") &&
      ["c2300", "c3420", "c3421", "c3430", "c3520", "c3530", "c5351"]
        .includes(placement.targetModelName),
  ));
  const hellkiteBody = first.placements.enemies.find(
    (placement) =>
      placement.slot === "m10_01_00_00:c3430_0000",
  );
  assert.ok(hellkiteBody);
  assert.ok(
    ordinaryPlacements.every(
      (placement) =>
        placement.sourceSlot !== "m15_01_00_00:c2360_0001" &&
        placement.targetModelName !== "c2360",
    ),
    "Super Smough must never enter the regular-enemy pool",
  );
  const portableHydraBodies = first.placements.enemies.filter(
    (placement) => placement.compatibility ===
      "portable-hydra-dragon-permutation",
  );
  assert.ok(portableHydraBodies.length > 0);
  for (const body of portableHydraBodies) {
    const heads = first.placements.enemies.filter(
      (placement) =>
        placement.linkedDragonGroup === body.linkedDragonGroup &&
        placement.compatibility === "synthetic-linked-hydra-head",
    );
    assert.equal(heads.length, 7);
    assert.ok(heads.every((head) =>
      head.syntheticEnemy === true &&
      head.portableHydraGroup === true &&
      head.map === body.map &&
      head.targetModelName === "c3531" &&
      head.targetCollisionName === body.targetCollisionName));
    assert.deepEqual(
      heads.map((head) => head.entityId).sort((a, b) => a - b),
      Array.from({ length: 7 }, (_, index) => body.entityId + index + 1),
    );
  }
  const nativeHydraTargets = first.placements.enemies.filter(
    (placement) => placement.modelName === "c3530",
  );
  assert.equal(nativeHydraTargets.length, 3);
  assert.ok(nativeHydraTargets.every((body) =>
    first.placements.enemies.filter((placement) =>
      placement.linkedDragonGroup === body.linkedDragonGroup &&
      placement.modelName === "c3531").length === 7));
  assert.ok(
    ordinaryPlacements
      .filter(
        (placement) =>
          ["c2280", "c2300"].includes(placement.targetModelName) &&
          placement.entityId >= 0 &&
          !placement.passiveUntilAttacked,
      )
      .every((placement) => placement.forceCombatActivation === true),
  );
  assert.ok(
    first.placements.enemies.filter(
      (placement) =>
        placement.map === "m10_02_00_00" &&
        placement.targetModelName !== placement.modelName,
    ).length > 10,
  );
  const humanityModels = new Set(["c4170", "c4171", "c4172"]);
  const humanitySlots = gameCatalog.enemySlots.filter((slot) =>
    humanityModels.has(slot.modelName),
  );
  assert.equal(humanitySlots.length, 45);
  assert.ok(
    humanitySlots.every((slot) => placementsBySlot.has(slot.id)),
  );
});

test("Pisaca in a necromancer skeleton slot cannot inherit resurrection", async () => {
  const gameCatalog = await catalog();
  for (const enemyScaling of ["area", "vanilla"]) {
    const result = generate({ ...defaultConfig, seed: "catacomb-pisaca-49",
      enemyScaling, randomizeItems: false, randomizeShops: false }, { gameCatalog });
    const pisaca = result.placements.enemies.find((entry) =>
      entry.slot === "m13_00_00_00:c2900_0000");
    assert.equal(pisaca?.targetModelName, "c3330");
    assert.equal(pisaca.sourceNpcParamId, 290020);
    assert.equal(pisaca.removeSkeletonRevival, true);
    assert.ok(Number.isInteger(pisaca.scaledNpcParamId));
    assert.equal(pisaca.entityId, 1300000);
    const sameModelVariants = result.placements.enemies.filter((entry) =>
      entry.modelName === "c2900" && entry.targetModelName === "c2900" && entry.changed);
    assert.ok(sameModelVariants.length > 0);
    assert.ok(sameModelVariants.every((entry) =>
      entry.removeSkeletonRevival === true && Number.isInteger(entry.scaledNpcParamId)));
    assert.ok(result.placements.enemies
      .filter((entry) => entry.modelName === "c2900" && !entry.changed)
      .every((entry) => entry.removeSkeletonRevival !== true));
  }
});

test("friendly NPC and human-character slots are never randomized", async () => {
  const gameCatalog = await catalog();
  assert.equal(gameCatalog.schemaVersion, 22);
  const protectedSlots = gameCatalog.enemySlots.filter(
    (slot) =>
      (slot.teamType >= 2 && slot.modelName !== "c5291") ||
      slot.modelName === "c0000",
  );
  assert.ok(protectedSlots.length > 150);
  assert.ok(protectedSlots.every((slot) => slot.safeCandidate === false));
  const result = generate(
    { ...defaultConfig, seed: "npc-protection-01" },
    { gameCatalog },
  );
  const randomizedIds = new Set(
    result.placements.enemies.map((placement) => placement.slot),
  );
  assert.ok(protectedSlots.every((slot) => !randomizedIds.has(slot.id)));
});

test("friendly NPC death drops and the Dusk Crown Ring enter the item pool", async () => {
  const gameCatalog = await catalog();
  const dropRows = new Map(
    gameCatalog.enemyDropLots.map((entry) => [entry.rowId, entry]),
  );
  for (const [rowId, itemName] of [
    [25_100_100, "Uchigatana"],
    [26_400_000, "Blacksmith Hammer"],
    [28_600_100, "Blacksmith Giant Hammer"],
    [29_200_000, "Hammer of Vamos"],
    [35_300_101, "Dusk Crown Ring"],
  ]) {
    assert.equal(dropRows.get(rowId)?.entries[0]?.name, itemName);
  }
  const result = generate(
    {
      ...defaultConfig,
      seed: "friendly-npc-drops-01",
      randomizeEnemyDrops: true,
    },
    { gameCatalog },
  );
  const randomizedRows = new Set(
    result.placements.enemyDrops.map((entry) => entry.rowId),
  );
  for (const rowId of [
    25_100_100,
    26_400_000,
    28_600_100,
    29_200_000,
    35_300_101,
  ]) {
    assert.ok(randomizedRows.has(rowId));
  }
});

test("all report-facing item names come from English message tables", async () => {
  const gameCatalog = await catalog();
  const reportEntries = [
    ...gameCatalog.gifts,
    ...gameCatalog.enemyDropLots,
    ...gameCatalog.shopEntries,
    ...Object.values(gameCatalog.startingEquipmentPools).flat(),
  ];
  const japaneseText = /[\u3040-\u30ff\u3400-\u9fff\uff00-\uffef]/u;
  assert.ok(reportEntries.length > 500);
  assert.ok(
    reportEntries.every(
      (entry) =>
        typeof entry.name === "string" &&
        entry.name.length > 0 &&
        !japaneseText.test(entry.name),
    ),
  );
});

test("obsolete catalogs require a fresh import", async () => {
  const gameCatalog = await catalog();
  assert.throws(
    () =>
      generate(
        { ...defaultConfig, seed: "obsolete-catalog" },
        { gameCatalog: { ...gameCatalog, schemaVersion: 5 } },
      ),
    /import its data again/u,
  );
});

test("real catalog produces real boss and world-item placements", async () => {
  const gameCatalog = await catalog();
  const result = generate(
    {
      ...defaultConfig,
      seed: "real-no-prototype",
      keepBedOfChaosFloorIntact: true,
    },
    { gameCatalog },
  );
  assert.ok(result.placements.bosses.length > 20);
  assert.equal(
    result.placements.items.length,
    gameCatalog.worldItemLots.filter((lot) => !lot.protectedProgression).length,
  );
  assert.deepEqual(
    result.placements.items.map((entry) => entry.sourceRowId).sort((a, b) => a - b),
    result.placements.items.map((entry) => entry.rowId).sort((a, b) => a - b),
  );
  assert.ok(
    result.placements.items.every(
      (entry) => entry.sourceTargetKind === "lot",
    ),
  );
  const blueTearstoneLot = gameCatalog.worldItemLots.find(
    (lot) => lot.rowId === 1_010_160,
  );
  assert.equal(blueTearstoneLot?.protectedProgression, false);
  assert.notEqual(
    result.placements.items.find((entry) => entry.rowId === 1_010_160)
      ?.sourceRowId,
    1_010_160,
  );
  const newlyRandomizedProgressionItems = new Set([
    "Large Ember",
    "Very Large Ember",
    "Crystal Ember",
    "Large Magic Ember",
    "Enchanted Ember",
    "Divine Ember",
    "Large Divine Ember",
    "Dark Ember",
    "Large Flame Ember",
    "Chaos Flame Ember",
    "Peculiar Doll",
    "Darkmoon Seance Ring",
  ]);
  const randomizedFormerProgressionLots = gameCatalog.worldItemLots.filter(
    (lot) => newlyRandomizedProgressionItems.has(lot.name),
  );
  assert.equal(randomizedFormerProgressionLots.length, 12);
  assert.ok(
    randomizedFormerProgressionLots.every(
      (lot) => !lot.protectedProgression,
    ),
  );
  assert.equal(
    gameCatalog.worldItemLots.filter((lot) => lot.protectedProgression).length,
    13,
  );
  assert.ok(result.placements.bosses.every((entry) => entry.changed));
  assert.ok(
    result.placements.bosses.every(
      (entry) =>
        entry.targetModelName !== entry.modelName ||
        entry.linkedEnemyGroup === "bed-of-chaos",
    ),
  );
  assert.ok(
    result.placements.bosses.every(
      (entry) =>
        Number.isFinite(entry.groundX) &&
        Number.isFinite(entry.groundY) &&
        Number.isFinite(entry.groundZ),
    ),
  );
  for (const modelName of ["c3230", "c5250", "c5271", "c5390"]) {
    assert.ok(
      result.placements.bosses.some((entry) => entry.modelName === modelName),
      `${modelName} must be included in the boss permutation`,
    );
  }
  const asylum = result.placements.bosses.find(
    (entry) => entry.slot === "m18_01_00_00:c2232_0000",
  );
  assert.ok(asylum);
  assert.notEqual(asylum.targetModelName, "c2232");
  assert.equal(asylum.groundX, 3.41);
  assert.equal(asylum.groundY, 197.61);
  assert.equal(asylum.groundZ, -23.1);
  assert.equal(asylum.combatRegionId, 1812996);
  assert.equal(asylum.combatPauseFlagId, 11810315);
  assert.equal(asylum.combatReentryFlagId, 11815390);
  assert.notEqual(
    asylum.targetModelName,
    "c3230",
    "Moonlight Butterfly must not fall through the upper Asylum floor",
  );
  const stray = result.placements.bosses.find(
    (entry) => entry.slot === "m18_01_00_00:c2230_0000",
  );
  assert.ok(stray);
  assert.notEqual(stray.targetModelName, "c2230");
  assert.equal(stray.activationRegionId, 1812896);
  assert.equal(stray.activationWarpRegionId, 1812302);
  assert.deepEqual(
    [stray.groundX, stray.groundY, stray.groundZ],
    [3.31, 100, -19],
  );
  const fourKings = result.placements.bosses.find(
    (entry) => entry.slot === "m16_00_00_00:c5390_0000",
  );
  assert.ok(fourKings?.changed, "Four Kings must be a real randomized boss destination");
  assert.deepEqual(
    [fourKings.groundX, fourKings.groundY, fourKings.groundZ],
    [12.22, -311, 8.09],
  );
  const assignmentsByVanillaModel = new Map();
  for (const entry of result.placements.bosses.filter(
    (placement) =>
      !placement.linkedDragonGroup && !placement.linkedEnemyGroup,
  )) {
    const archetype = `${entry.modelName}:${entry.sourceNpcParamId}`;
    const previous = assignmentsByVanillaModel.get(archetype);
    if (previous) {
      assert.equal(entry.targetModelName, previous.targetModelName);
      assert.equal(entry.targetThinkParamId, previous.targetThinkParamId);
    } else {
      assignmentsByVanillaModel.set(archetype, entry);
    }
  }
  const dragonModels = new Set([
    "c2730", "c3420", "c3421", "c3430", "c3520",
    "c4510", "c5260", "c5290",
  ]);
  assert.ok(
    result.placements.bosses
      .filter((placement) => placement.linkedDragonGroup)
      .every((placement) => dragonModels.has(placement.targetModelName)),
  );
  assert.ok(
    result.placements.bosses
      .filter((placement) => placement.linkedDragonGroup && placement.changed)
      .every((placement) => placement.portableBossSanitization === true),
    "linked dragon bosses must remove destination immortality and invincibility actions",
  );
  const seathDestination = result.placements.bosses.find(
    (placement) => placement.slot === "m17_00_00_00:c5290_0001",
  );
  assert.ok(seathDestination?.changed);
  assert.equal(seathDestination.entityId, 1_700_800);
  assert.equal(seathDestination.portableBossSanitization, true);
  assert.ok(
    result.placements.bosses
      .filter(
        (placement) =>
          placement.targetModelName === "c2730" &&
          placement.map !== "m11_00_00_00",
      )
      .every((placement) => placement.preventInvisibility === true),
    "portable Priscilla placements must suppress the map-bound invisibility effect",
  );
  const trueBossModels = new Set(
    gameCatalog.bossSlots
      .filter((slot) => slot.mapId !== "m15_01_00_00" || slot.modelName !== "c5351")
      .map((slot) => slot.modelName),
  );
  assert.ok(
    result.placements.bosses.every(
      (placement) =>
        trueBossModels.has(placement.targetModelName) ||
        placement.targetModelName === "c5401",
    ),
    "boss encounters must only receive boss replacements",
  );
  assert.ok(
    result.placements.bosses.every(
      (placement) => placement.targetModelName !== "c5351",
    ),
    "ordinary Anor Londo gargoyles must not enter the boss pool",
  );
  const sourceCoverageResult = generate(
    {
      ...defaultConfig,
      seed: "boss-source-coverage-1",
      keepBedOfChaosFloorIntact: true,
    },
    { gameCatalog },
  );
  const bossSourcePlacements = [
    ...result.placements.bosses,
    ...sourceCoverageResult.placements.bosses,
  ];
  for (const [modelName, npcParamId, label] of [
    ["c2360", 236001, "Super Smough"],
    ["c3230", 323000, "Moonlight Butterfly"],
    ["c5401", 540100, "Bed of Chaos"],
    ["c5271", 527100, "Super Ornstein"],
    ["c5390", 539000, "Four Kings"],
  ]) {
    assert.ok(
      bossSourcePlacements.some(
        (placement) =>
          placement.targetModelName === modelName &&
          placement.targetNpcParamId === npcParamId,
      ),
      `${label} must be available as a portable replacement boss`,
    );
  }
  assert.ok(
    result.placements.bosses
      .filter(
        (placement) =>
          !placement.activationRegionId &&
          !placement.combatRegionId &&
          placement.entityId >= 0,
      )
      .every((placement) => placement.forceCombatActivation === true),
    "portable boss replacements must force AI activation unless an arena event already does it",
  );
  for (const modelName of ["c3320", "c5320"]) {
    const encounters = result.placements.bosses.filter(
      (placement) => placement.modelName === modelName,
    );
    assert.ok(encounters.length > 0);
    assert.ok(
      encounters.every(
        (placement) =>
          placement.changed &&
          placement.targetModelName !== modelName,
      ),
      "Pinwheel and Gwyndolin encounters must still be randomized",
    );
  }
  for (const modelName of ["c3320", "c5320"]) {
    assert.ok(
      result.placements.bosses.some(
        (placement) => placement.targetModelName === modelName,
      ),
      "Pinwheel and Gwyndolin must remain replacement sources",
    );
  }
  assert.ok(
    result.placements.bosses
      .filter((placement) => placement.modelName === "c3230")
      .every((placement) => placement.targetModelName !== "c3230"),
    "the original Butterfly encounter must still be randomized",
  );
  assert.ok(
    result.placements.bosses
      .filter((placement) => placement.modelName === "c3230")
      .every(
        (placement) =>
          placement.baseThinkParamId > 0 &&
          placement.destinationThinkParamId === placement.sourceThinkParamId &&
          placement.targetThinkParamId >= 9_700_000 &&
          placement.preserveDestinationPerception === true,
      ),
    "Butterfly-arena bosses must retain their combat goal with arena detection ranges",
  );
  const taurus = result.placements.bosses.find(
    (entry) => entry.slot === "m10_01_00_00:c2250_0000",
  );
  assert.equal(taurus.activationRegionId, 1012896);
  assert.equal(taurus.forceCombatActivation, true);
  assert.deepEqual(
    [taurus.groundX, taurus.groundY, taurus.groundZ],
    [1.16, 15.82, -114.34],
  );
  assert.equal(taurus.groundRotationY, -73.54);
  assert.notEqual(taurus.targetModelName, "c5250");
  for (const [slot, expected] of new Map([
    ["m12_00_00_00:c3230_0000", [196.12, 8.09, 62.25]],
    ["m12_00_00_01:c3230_0000", [196.12, 8.09, 62.25]],
    ["m14_01_00_00:c5250_0000", [396.14, -278.14, 74.56]],
  ])) {
    const placement = result.placements.bosses.find((entry) => entry.slot === slot);
    assert.deepEqual(
      [placement.groundX, placement.groundY, placement.groundZ],
      expected,
      `${slot} must use its playable-arena spawn`,
    );
    if (slot.includes(":c3230_0000"))
      assert.equal(placement.activationRegionId, 1202896);
  }
  const gargoyleBosses = result.placements.bosses.filter((entry) =>
    [
      "m10_01_00_00:c5350_0000",
      "m10_01_00_00:c5350_0002",
    ].includes(entry.slot),
  );
  assert.equal(gargoyleBosses.length, 2);
  assert.ok(gargoyleBosses.every((entry) => entry.changed));
  assert.ok(
    gargoyleBosses.every((entry) => entry.linkedEnemyGroup === undefined),
  );
  assert.ok(
    result.placements.enemies.every(
      (entry) =>
        ![
          "m10_01_00_00:c5350_0001",
          "m10_01_00_00:c5352_0000",
          "m10_01_00_00:c5352_0001",
        ].includes(entry.slot),
    ),
    "the staged Gargoyle body and both tails must remain present",
  );
  assert.equal(
    assignmentsByVanillaModel.get("c5270:527000").targetNpcParamId,
    assignmentsByVanillaModel.get("c5271:527100").targetNpcParamId,
    "Super Ornstein must use the boss assigned to Ornstein's phase-two transition",
  );
  const linkedBossFamilies = new Map([
    ["sanctuary-guardian", new Set(["c3471", "c3472"])],
    ["centipede-demon", new Set(["c5200", "c5201", "c5202"])],
  ]);
  for (const [group, targetFamily] of linkedBossFamilies) {
    const body = result.placements.bosses.find(
      (entry) => entry.linkedEnemyGroup === group,
    );
    const parts = result.placements.enemies.filter(
      (entry) => entry.linkedEnemyGroup === group,
    );
    assert.ok(body?.changed);
    assert.ok(parts.length > 0);
    const sourceFamily = [...linkedBossFamilies.values()].find((family) =>
      family.has(body.targetModelName),
    );
    assert.ok(sourceFamily);
    assert.ok(
      parts.every(
        (entry) => entry.disableEntity || sourceFamily.has(entry.targetModelName),
      ),
    );
    assert.ok(
      [...targetFamily].some((modelName) =>
        [body, ...parts].some((entry) => entry.modelName === modelName),
      ),
    );
  }
  const bed = result.placements.bosses.find(
    (entry) => entry.slot === "m14_01_00_00:c5401_0000",
  );
  assert.ok(bed?.changed);
  assert.equal(bed.originalBossName, "Bed of Chaos");
  assert.equal(bed.compatibility, "grounded-flat-floor-bed-of-chaos");
  assert.equal(bed.preserveBedOfChaosFloor, true);
  assert.notEqual(bed.targetModelName, "c5401");
  const portableBed = bossSourcePlacements.find(
    (entry) => entry.targetModelName === "c5401",
  );
  assert.ok(portableBed, "the vulnerable Bed of Chaos core must be portable");
  assert.equal(portableBed.targetNpcParamId, 540100);
  assert.equal(portableBed.targetThinkParamId, 540100);
  assert.ok(
    result.placements.bosses.every(
      (entry) => entry.targetModelName !== "c5230",
    ),
    "the invulnerable Bed of Chaos scenery body must never be portable",
  );
  assert.equal(
    result.placements.enemies.filter(
      (entry) => entry.linkedEnemyGroup === "bed-of-chaos",
    ).length,
    2,
  );
  assert.ok(
    result.placements.enemies
      .filter((entry) => entry.linkedEnemyGroup === "bed-of-chaos")
      .every((entry) => entry.disableEntity && entry.killDisabledEntity),
  );
  const extraFourKings = result.placements.enemies.filter(
    (entry) => entry.compatibility === "disabled-extra-four-kings-body",
  );
  assert.equal(extraFourKings.length, 4);
  assert.ok(
    extraFourKings.every(
      (entry) => entry.disableEntity && entry.killDisabledEntity,
    ),
  );
  assert.ok(result.placements.items.every((entry) => !entry.preserved));
  assert.ok(
    result.placements.items.every(
      (entry) => !entry.progression && entry.rowId !== entry.sourceRowId,
    ),
  );
});

test("protected world items join the global pool except both Asylum keys", async () => {
  const gameCatalog = await catalog();
  const eastKeyRowId = 1_020_220;
  const catalogWithEastKey = {
    ...gameCatalog,
    worldItemLots: [
      ...gameCatalog.worldItemLots,
      {
        rowId: eastKeyRowId,
        name: "Undead Asylum F2 East Key",
        mapId: "m10_02_00_00",
        protectedProgression: true,
        entries: [
          { itemId: 2015, category: 0x40000000, quantity: 1 },
        ],
      },
    ],
  };
  const result = generate(
    {
      ...defaultConfig,
      seed: "all-world-items-except-asylum-keys",
      randomizeItems: true,
      randomizeProtectedItems: true,
    },
    { gameCatalog: catalogWithEastKey },
  );
  const fixedRowIds = new Set([
    1_810_000,
    1_700_210,
    1_700_590,
    1_700_630,
    eastKeyRowId,
  ]);
  assert.ok(
    result.placements.items.every(
      (entry) =>
        !fixedRowIds.has(entry.rowId) &&
        !fixedRowIds.has(entry.sourceRowId),
    ),
  );
  assert.equal(
    result.placements.items.length,
    catalogWithEastKey.worldItemLots.length - fixedRowIds.size,
  );
  const protectedRowIds = new Set(
    gameCatalog.worldItemLots
      .filter(
        (lot) => lot.protectedProgression && !fixedRowIds.has(lot.rowId),
      )
      .map((lot) => lot.rowId),
  );
  assert.ok(protectedRowIds.size > 0);
  assert.ok(
    [...protectedRowIds].every((rowId) =>
      result.placements.items.some(
        (entry) => entry.rowId === rowId || entry.sourceRowId === rowId,
      )),
  );
  assert.ok(
    result.placements.items.some(
      (entry) =>
        protectedRowIds.has(entry.sourceRowId) &&
        !protectedRowIds.has(entry.rowId),
    ),
  );
  const dlcPlacements = result.placements.items.filter(
    (entry) => entry.map === "m12_01_00_00",
  );
  assert.ok(dlcPlacements.length > 0);
  assert.ok(dlcPlacements.every(
    (entry) =>
      entry.progression !== true &&
      !/(?:Titanite|\bEmber\b)/iu.test(entry.itemName) &&
      entry.itemName !== "Havel's Ring" &&
      entry.itemName !== "Fire Keeper Soul" &&
      entry.itemName !== "Rusted Iron Ring",
  ));
});

test("classes use deterministic stats and general-catalog equipment", async () => {
  const gameCatalog = await catalog();
  const config = {
    ...defaultConfig,
    seed: "starting-classes-01",
    randomizeStartingClass: true,
    randomizeStartingEquipment: true,
  };
  const result = generate(config, { gameCatalog });
  const classes = result.placements.startingClasses;
  assert.equal(classes.length, 10);
  assert.ok(classes.every((entry) => entry.statsFrom === entry.slot));
  assert.ok(classes.every((entry) => entry.stats));
  assert.ok(classes.every((entry) => entry.equipment));

  const poolWeaponIds = new Set(
    gameCatalog.startingEquipmentPools.weapons.map((entry) => entry.id),
  );
  const vanillaPickupIds = new Set(
    gameCatalog.startingItemLots.map((entry) => entry.cells.lotItemId01),
  );
  assert.ok(
    classes.every(
      (entry) =>
        poolWeaponIds.has(entry.equipment.pickupWeapon.id) &&
        poolWeaponIds.has(entry.equipment.pickupOffhand.id) &&
        !Object.hasOwn(entry.equipment, "rightWeapon"),
    ),
  );
  const classById = new Map(
    gameCatalog.startingClasses.map((entry) => [entry.id, entry]),
  );
  const statFields = [
    "baseVit", "baseWil", "baseEnd", "baseStr",
    "baseDex", "baseMag", "baseFai", "baseLuc",
  ];
  const vanillaVectors = new Set(gameCatalog.startingClasses.map((entry) =>
    statFields.map((field) => entry.start[field]).join(","),
  ));
  const randomizedVectors = classes.map((entry) =>
    statFields.map((field) => entry.stats[field]).join(","),
  );
  assert.equal(new Set(randomizedVectors).size, classes.length);
  assert.ok(randomizedVectors.every((vector) => !vanillaVectors.has(vector)));
  assert.ok(classes.every((entry) => {
    const original = classById.get(entry.slot).start;
    const originalTotal = statFields.reduce(
      (sum, field) => sum + original[field],
      0,
    );
    const randomizedTotal = statFields.reduce(
      (sum, field) => sum + entry.stats[field],
      0,
    );
    return randomizedTotal === originalTotal &&
      statFields.every((field) =>
        entry.stats[field] >= 8 && entry.stats[field] <= 15);
  }));
  const canUse = (stats, weapon, twoHanded = false) =>
    weapon.strength <= Math.floor(stats.baseStr * (twoHanded ? 1.5 : 1)) &&
    weapon.dexterity <= stats.baseDex &&
    weapon.intelligence <= stats.baseMag &&
    weapon.faith <= stats.baseFai;
  assert.ok(
    classes.every((entry) => {
      const stats = entry.stats;
      return (
        canUse(stats, entry.equipment.pickupWeapon, true) &&
        entry.equipment.pickupWeapon.isPrimaryWeapon === true &&
        canUse(stats, entry.equipment.pickupOffhand) &&
        (!entry.equipment.pickupSpecial ||
          canUse(stats, entry.equipment.pickupSpecial))
      );
    }),
  );
  assert.ok(
    classes.some(
      (entry) => !vanillaPickupIds.has(entry.equipment.pickupWeapon.id),
    ),
  );
  for (const [field, pool] of [
    ["helm", gameCatalog.startingEquipmentPools.helms],
    ["armor", gameCatalog.startingEquipmentPools.armors],
    ["gauntlets", gameCatalog.startingEquipmentPools.gauntlets],
    ["legs", gameCatalog.startingEquipmentPools.legs],
  ]) {
    const ids = new Set(pool.map((entry) => entry.id));
    assert.ok(
      classes
        .filter((entry) => entry.slot !== "deprived")
        .every((entry) => ids.has(entry.equipment[field].id)),
    );
  }

  const statsOnly = generate(
    { ...config, randomizeStartingEquipment: false },
    { gameCatalog },
  );
  assert.deepEqual(
    classes.map((entry) => entry.stats),
    statsOnly.placements.startingClasses.map((entry) => entry.stats),
  );
  const repeated = generate(config, { gameCatalog });
  assert.deepEqual(classes, repeated.placements.startingClasses);
});

test("Fashion Souls deterministically randomizes only human NPC armor profiles", async () => {
  const gameCatalog = await catalog();
  const config = {
    ...defaultConfig,
    seed: "fashion-souls-01",
    randomizeEnemies: false,
    randomizeBosses: false,
    randomizeItems: false,
    fashionSouls: true,
  };
  const first = generate(config, { gameCatalog });
  const repeated = generate(config, { gameCatalog });
  const placements = first.placements.npcFashion;
  const expectedRows = new Set(
    gameCatalog.enemySlots
      .filter((slot) => slot.modelName === "c0000" && slot.charaInitId >= 0)
      .map((slot) => slot.charaInitId),
  );
  assert.equal(placements.length, expectedRows.size);
  assert.deepEqual(placements, repeated.placements.npcFashion);
  assert.equal(
    new Set(placements.map((entry) => entry.charaInitId)).size,
    placements.length,
  );
  const pools = {
    helm: new Set(gameCatalog.startingEquipmentPools.helms.map((item) => item.id)),
    armor: new Set(gameCatalog.startingEquipmentPools.armors.map((item) => item.id)),
    gauntlets: new Set(gameCatalog.startingEquipmentPools.gauntlets.map((item) => item.id)),
    legs: new Set(gameCatalog.startingEquipmentPools.legs.map((item) => item.id)),
  };
  for (const placement of placements) {
    assert.ok(expectedRows.has(placement.charaInitId));
    assert.ok(placement.sourceSlots.length > 0);
    for (const field of Object.keys(pools)) {
      assert.ok(pools[field].has(placement[field].id));
    }
  }
  const disabled = generate({ ...config, fashionSouls: false, randomizeItems: true }, { gameCatalog });
  assert.deepEqual(disabled.placements.npcFashion, []);
});

test("every class receives a primary weapon as its first pickup", async () => {
  const gameCatalog = await catalog();
  const vanilla = vanillaStartingIds(gameCatalog);
  const classById = new Map(
    gameCatalog.startingClasses.map((entry) => [entry.id, entry]),
  );
  const vanillaDeprived = classById.get("deprived");
  let foundTwoHandOnlyPrimary = false;
  for (let seed = 1; seed <= 100; seed += 1) {
    const result = generate(
      {
        ...defaultConfig,
        seed: `primary-weapon-${seed}`,
        randomizeStartingClass: true,
        randomizeStartingEquipment: true,
      },
      { gameCatalog },
    );
    const deprived = result.placements.startingClasses.find(
      (entry) => entry.slot === "deprived",
    );
    assert.equal(deprived.equipment.preserveVanillaArmor, true);
    assert.deepEqual(
      [
        deprived.equipment.helm.id,
        deprived.equipment.armor.id,
        deprived.equipment.gauntlets.id,
        deprived.equipment.legs.id,
      ],
      [
        vanillaDeprived.start.equip_Helm,
        vanillaDeprived.start.equip_Armer,
        vanillaDeprived.start.equip_Gaunt,
        vanillaDeprived.start.equip_Leg,
      ],
    );
    assert.ok(
      result.placements.startingClasses.every(
        (entry) =>
          entry.equipment.pickupWeapon.isPrimaryWeapon === true &&
          entry.equipment.pickupWeapon.name !== "Fists" &&
          entry.equipment.pickupWeapon.id < 1_200_000,
      ),
    );
    const allWeapons = result.placements.startingClasses.flatMap((entry) => [
      entry.equipment.pickupWeapon.id,
      entry.equipment.pickupOffhand.id,
      ...(entry.equipment.pickupSpecial
        ? [entry.equipment.pickupSpecial.id]
        : []),
    ]);
    assert.equal(new Set(allWeapons).size, allWeapons.length);
    assert.ok(allWeapons.every((id) => id % 1_000 === 0));
    assert.ok(allWeapons.every((id) => !vanilla.weapons.has(id)));
    for (const field of ["helm", "armor", "gauntlets", "legs"]) {
      const armorIds = result.placements.startingClasses
        .filter((entry) => entry.slot !== "deprived")
        .map((entry) => entry.equipment[field].id);
      assert.equal(new Set(armorIds).size, armorIds.length);
      assert.ok(armorIds.every((id) => !vanilla.armor.has(id)));
    }
    const allArmor = result.placements.startingClasses
      .filter((entry) => entry.slot !== "deprived")
      .flatMap((entry) => [
        entry.equipment.helm.id,
        entry.equipment.armor.id,
        entry.equipment.gauntlets.id,
        entry.equipment.legs.id,
      ]);
    assert.equal(new Set(allArmor).size, allArmor.length);
    foundTwoHandOnlyPrimary ||= result.placements.startingClasses.some(
      (entry) => {
        const stats = entry.stats;
        const weapon = entry.equipment.pickupWeapon;
        return (
          weapon.strength > stats.baseStr &&
          weapon.strength <= Math.floor(stats.baseStr * 1.5)
        );
      },
    );
  }
  assert.equal(foundTwoHandOnlyPrimary, true);
});

test("egg carriers remain passive and their larvae stay event-linked", async () => {
  const gameCatalog = await catalog();
  const result = generate({ ...defaultConfig, seed: "egg-carrier-behavior" }, { gameCatalog });
  const larvae = new Set(gameCatalog.enemySlots.filter((entry) => entry.modelName === "c3220").map((entry) => entry.id));
  assert.ok(larvae.size > 0);
  assert.ok(result.placements.enemies.every((entry) => !larvae.has(entry.slot) && !larvae.has(entry.sourceSlot)));
  const carriers = result.placements.enemies.filter((entry) => entry.modelName === "c3210");
  assert.ok(carriers.length > 0);
  assert.ok(carriers.every((entry) => entry.passiveUntilAttacked && entry.holdAiUntilAttacked && entry.initialTeamType === 2));
});

test("Gravelord enemies can remain outside the regular permutation", async () => {
  const gameCatalog = await catalog();
  const config = { ...defaultConfig, seed: "exclude-gravelord", excludeGravelordEnemies: true };
  const result = generate(config, { gameCatalog });
  const gravelordIds = new Set([120104, 206003, 206004, 206005, 238002, 239003, 250053, 290013, 290014, 293003, 415001, 416001, 418001]);
  const slots = new Map(gameCatalog.enemySlots.map((entry) => [entry.id, entry]));
  assert.ok(gameCatalog.enemySlots.some((entry) => gravelordIds.has(entry.npcParamId)));
  assert.ok(result.placements.enemies.every((entry) =>
    !gravelordIds.has(slots.get(entry.slot)?.npcParamId) &&
    !gravelordIds.has(slots.get(entry.sourceSlot)?.npcParamId)));
  assert.equal(result.placementHash, generate(config, { gameCatalog }).placementHash);
});

test("Deprived can stay vanilla while other classes are randomized", async () => {
  const gameCatalog = await catalog();
  const config = { ...defaultConfig, seed: "preserve-deprived", randomizeStartingClass: true, randomizeStartingEquipment: true, preserveDeprived: true };
  const result = generate(config, { gameCatalog });
  assert.equal(result.placements.startingClasses.length, 9);
  assert.ok(result.placements.startingClasses.every((entry) => entry.slot !== "deprived" && entry.randomizeStats && entry.randomizeEquipment));
  assert.equal(result.placementHash, generate(config, { gameCatalog }).placementHash);
  const unprotected = generate({ ...config, preserveDeprived: false }, { gameCatalog });
  assert.ok(unprotected.placements.startingClasses.some((entry) => entry.slot === "deprived" && entry.randomizeStats && entry.randomizeEquipment));
});

test("Gwyndolin remains eligible for Asylum and Asylum Demon for Quelaag", async () => {
  const gameCatalog = await catalog();
  const asylum = generate({ ...defaultConfig, seed: "arena-15" }, { gameCatalog });
  const quelaag = generate({ ...defaultConfig, seed: "arena-10" }, { gameCatalog });
  const gwyndolin = asylum.placements.bosses.find((entry) =>
    entry.slot === "m18_01_00_00:c2232_0000");
  const asylumDemon = quelaag.placements.bosses.find((entry) =>
    entry.slot === "m14_00_00_00:c5280_0000");
  assert.equal(gwyndolin.targetModelName, "c5320");
  assert.equal(gwyndolin.combatRegionId, 1812996);
  assert.equal(asylumDemon.targetModelName, "c2232");
  assert.equal(asylumDemon.forceCombatActivation, true);
});

test("Pinwheel remains eligible for Quelaag's arena", async () => {
  const gameCatalog = await catalog();
  const result = generate({
    ...defaultConfig,
    seed: "pinwheel-quelaag-11",
    randomizeItems: false,
    randomizeShops: false,
  }, { gameCatalog });
  assert.equal(result.placements.bosses.find((entry) =>
    entry.slot === "m14_00_00_00:c5280_0000")?.targetModelName, "c3320");
});

test("Moonlight Butterfly remains eligible for Artorias's arena", async () => {
  const gameCatalog = await catalog();
  const result = generate({
    ...defaultConfig,
    seed: "artorias-butterfly-37",
    randomizeItems: false,
    randomizeShops: false,
  }, { gameCatalog });
  const artorias = result.placements.bosses.find((entry) =>
    entry.slot === "m12_01_00_00:c4100_0000");
  assert.equal(artorias?.targetModelName, "c3230");
  assert.equal(artorias.entityId, 1210820);
});

test("reported boss replacements retain deferred arena activation", async () => {
  const gameCatalog = await catalog();
  for (const [seed, slot, model, region] of [
    ["feedback-aggro-4", "m10_01_00_00:c2250_0000", "c2232", 1012896],
    ["feedback-aggro-9", "m15_00_00_00:c2320_0000", "c5210", 1502996],
    ["ornstein-taurus-19", "m10_01_00_00:c2250_0000", "c5270", 1012896],
  ]) {
    const result = generate({ ...defaultConfig, seed, randomizeItems: false,
      randomizeShops: false }, { gameCatalog });
    const boss = result.placements.bosses.find((entry) => entry.slot === slot);
    assert.equal(boss?.targetModelName, model);
    assert.equal(boss.activationRegionId, region);
    assert.equal(boss.forceCombatActivation, true);
  }
});

test("Hydras stay available but never replace the Lost Izalith bridge demon", async () => {
  const gameCatalog = await catalog();
  let portableHydraFound = false;
  for (let index = 0; index < 12; index++) {
    const result = generate({ ...defaultConfig, seed: `lost-bridge-${index}` }, { gameCatalog });
    const bridge = result.placements.enemies.find((entry) =>
      entry.slot === "m14_01_00_00:c2300_0000");
    assert.ok(bridge);
    assert.notEqual(bridge.targetModelName, "c3530");
    portableHydraFound ||= result.placements.enemies.some((entry) =>
      entry.targetModelName === "c3530" && entry.slot !== bridge.slot);
  }
  assert.equal(portableHydraFound, true);
});

test("Butterfly remains in the boss pool but never occupies either Smough phase", async () => {
  const gameCatalog = await catalog();
  for (let seed = 0; seed < 8; seed += 1) {
    const result = generate({ ...defaultConfig, seed: `butterfly-smough-${seed}` }, { gameCatalog });
    const smough = result.placements.bosses.filter((entry) => entry.modelName === "c2360");
    assert.ok(smough.length >= 2);
    assert.ok(smough.every((entry) => entry.targetModelName !== "c3230"));
    assert.ok(result.placements.bosses.some((entry) => entry.targetModelName === "c3230"));
  }
});

test("starting gifts exchange items with world locations", async () => {
  const gameCatalog = await catalog();
  const config = { ...defaultConfig, seed: "starting-gift-regression", randomizeStartingGifts: true };
  const result = generate(config, { gameCatalog });
  const gifts = result.placements.gifts.filter((entry) => entry.targetKind === "startingGift");
  const placedGifts = result.placements.items.filter((entry) => entry.sourceTargetKind === "startingGift");
  assert.equal(gifts.length, 7);
  assert.equal(placedGifts.length, 7);
  assert.ok(gifts.every((entry) => [2, 3].includes(entry.equipType)));
  assert.ok(gifts.every((entry) => entry.rowId !== 2406));
  assert.equal(generate(config, { gameCatalog }).placementHash, result.placementHash);
  const unrestricted = generate({ ...config, progressionLogic: false }, { gameCatalog });
  assert.ok(unrestricted.placements.gifts.some((entry) => entry.rowId === 2406));
});

test("world items, gifts, enemy drops, and shops share one deterministic pool", async () => {
  const gameCatalog = await catalog();
  const config = {
    ...defaultConfig,
    seed: "economy-01",
    randomizeGifts: true,
    randomizeEnemyDrops: true,
    randomizeShops: true,
  };
  const first = generate(config, { gameCatalog });
  const second = generate(config, { gameCatalog });
  assert.equal(first.placementHash, second.placementHash);
  assert.equal(first.placements.gifts.length, 18);
  assert.equal(
    first.placements.enemyDrops.length,
    gameCatalog.enemyDropLots.reduce(
      (count, lot) => count + lot.entries.length,
      0,
    ),
  );
  assert.ok(first.placements.shops.length > 200);
  assert.ok(first.placements.gifts.every((entry) => entry.rowId !== entry.sourceRowId));
  assert.ok(first.placements.enemyDrops.every((entry) => !entry.preserved));
  assert.ok(first.placements.shops.every((entry) => entry.rowId !== entry.sourceRowId));
  assert.ok(
    [
      ...first.placements.items,
      ...first.placements.gifts,
      ...first.placements.enemyDrops,
      ...first.placements.shops,
    ].every(
      (entry) => entry.sourceTargetKind ===
        (entry.sourcePool === "shop" ? "shop" : "lot"),
    ),
    "placements must identify whether acquisition flags come from a lot or shop",
  );
  const originalItemByTarget = new Map(
    [
      ...gameCatalog.worldItemLots,
      ...gameCatalog.gifts,
      ...gameCatalog.enemyDropLots,
    ].flatMap((lot) => lot.entries.map((entry) => [
      `${lot.rowId}:${entry.slot}`,
      entry.equipType === 4
        ? `magic:${entry.magicId}`
        : `${entry.category}:${entry.itemId}`,
    ])),
  );
  assert.ok(
    [
      ...first.placements.items,
      ...first.placements.gifts,
      ...first.placements.enemyDrops,
    ].every((entry) => {
      // Loot placements store the associated GoodsParam ID for spells, while
      // the catalog identity uses MagicParam. The generator's magic-only pool
      // has separate coverage; this assertion targets ordinary enemy loot.
      if (entry.equipType === 4) return true;
      const assignedIdentity = `${entry.itemCategory}:${entry.itemId}`;
      return originalItemByTarget.get(`${entry.rowId}:${entry.targetSlot}`) !==
        assignedIdentity;
    }),
    "randomized item-lot slots should not retain an identical native item",
  );
  const bulkGoods = new Set([
    "Throwing Knife",
    "Poison Throwing Knife",
    "Firebomb",
    "Black Firebomb",
    "Dung Pie",
    "Lloyd's Talisman",
    "Alluring Skull",
    "Prism Stone",
  ]);
  const isBulk = (entry) =>
    (entry.equipType === 0 && /(?:Arrow|Bolt)$/u.test(entry.name ?? entry.to)) ||
    (entry.equipType === 3 && bulkGoods.has(entry.name ?? entry.to));
  const isConsumableSoul = (entry) =>
    /^(?:Large )?Soul of /u.test(entry.name ?? entry.to) ||
    (entry.name ?? entry.to) === "Fire Keeper Soul";
  assert.ok(first.placements.shops.some(isConsumableSoul));
  assert.ok(
    first.placements.shops
      .filter(isConsumableSoul)
      .every((entry) => {
        const target = gameCatalog.shopEntries.find(
          (shop) => shop.rowId === entry.rowId,
        );
        return entry.shopQuantity === 1 && target.eventFlag >= 0;
      }),
    "consumable souls must only use shop rows with persistent finite stock",
  );
  const restrictedShopRows = new Set(
    gameCatalog.shopEntries.filter(isBulk).map((entry) => entry.rowId),
  );
  const restrictedShopPlacements = first.placements.shops.filter((entry) =>
    restrictedShopRows.has(entry.rowId),
  );
  assert.equal(restrictedShopPlacements.length, restrictedShopRows.size);
  assert.ok(
    restrictedShopPlacements.every(
      (entry) => entry.sourcePool === "shop" && isBulk(entry),
    ),
  );
  assert.ok(
    first.placements.shops.every((entry) => {
      const magic =
        entry.equipType === 4 ||
        /^(?:Sorcery|Pyromancy|Miracle):/u.test(entry.to);
      const expected = entry.equipType === 0 && /(?:Arrow|Bolt)$/u.test(entry.to)
        ? -1
        : isBulk(entry)
        ? 99
        : isConsumableSoul(entry)
          ? 1
        : entry.equipType === 0 || entry.equipType === 1 || magic
          ? 1
          : 10;
      return entry.shopQuantity === expected;
    }),
  );
  for (const placement of [
    ...first.placements.items,
    ...first.placements.gifts,
    ...first.placements.enemyDrops,
  ]) {
    if (
      [0, 1, 2, 4].includes(placement.equipType) ||
      /^(?:Sorcery|Pyromancy|Miracle):/u.test(placement.to)
    ) {
      assert.equal(placement.itemQuantity, 1);
    }
  }
  assert.ok(
    first.placements.items.some((entry) => entry.sourcePool === "enemy"),
    "at least one enemy drop should move to a world-item location",
  );
  assert.ok(
    first.placements.enemyDrops.some((entry) => entry.sourcePool === "world"),
    "at least one world item should move to an enemy-drop location",
  );
  const vanillaDropScaling = generate(
    { ...config, enemyScaling: "vanilla" },
    { gameCatalog },
  );
  assert.ok(
    vanillaDropScaling.placements.enemies
      .filter((placement) => placement.changed)
      .every((placement) => placement.scaledNpcParamId !== null),
    "changed enemies need a cloned NPC row so randomized location drops persist",
  );
  for (const bossDropRowId of [33_006_000, 34_310_000, 53_520_000]) {
    assert.ok(
      first.placements.enemyDrops.some(
        (entry) => entry.rowId === bossDropRowId,
      ),
    );
  }
  for (const protectedRowId of [1090, 2670, 26_900_100, 27_100_200]) {
    assert.ok(
      first.placements.enemyDrops.every(
        (entry) =>
          entry.rowId !== protectedRowId &&
          entry.sourceRowId !== protectedRowId,
      ),
    );
  }
  const sharedItemPlacements = [
    ...first.placements.items,
    ...first.placements.gifts,
    ...first.placements.enemyDrops,
    ...first.placements.shops,
  ];
  assert.deepEqual(
    sharedItemPlacements.map((entry) => entry.sourceRowId).sort((a, b) => a - b),
    sharedItemPlacements.map((entry) => entry.rowId).sort((a, b) => a - b),
  );
  assert.ok(first.placements.gifts.some((entry) => entry.sourcePool !== "gift"));
  assert.ok(first.placements.shops.some((entry) => entry.sourcePool !== "shop"));
});

test("progression protection fixes Lordvessel and Key to the Seal", async () => {
  const gameCatalog = await catalog();
  const protectedResult = generate(
    {
      ...defaultConfig,
      seed: "gifts-protected",
      randomizeGifts: true,
      progressionLogic: true,
    },
    { gameCatalog },
  );
  const chaosResult = generate(
    {
      ...defaultConfig,
      seed: "gifts-protected",
      randomizeGifts: true,
      progressionLogic: false,
    },
    { gameCatalog },
  );
  const rows = new Set(protectedResult.placements.gifts.map((entry) => entry.rowId));
  assert.ok(!rows.has(1090));
  assert.ok(!rows.has(1100));
  assert.equal(
    chaosResult.placements.gifts.length,
    gameCatalog.gifts.filter((entry) => entry.rowId !== 1090).length,
  );
});

test("Lord Souls never occupy conditional or random boss reward slots", async () => {
  const gameCatalog = await catalog();
  const conditionalBossRows = new Set([
    52710000, // Leo Ring: only the second-phase Ornstein reward
    22400000, 22400100, 22500000, 22500200, // rare demon weapons
    33200000, 33200200, // mutually exclusive / random Pinwheel masks
  ]);
  for (const randomizeEnemyDrops of [false, true]) {
    for (const randomizeLordvessel of [false, true]) {
      for (const seed of ["leo-progression-6", "lord-reward-safety-1"]) {
        const result = generate({
          ...defaultConfig, seed, randomizeLordSouls: true,
          randomizeLordvessel, randomizeEnemyDrops,
          randomizeGifts: true, randomizeShops: true,
        }, { gameCatalog });
        const placements = [
          ...result.placements.items, ...result.placements.enemyDrops,
          ...result.placements.gifts, ...result.placements.shops,
        ];
        const lordSouls = placements.filter((entry) =>
          entry.itemCategory === 0x40000000 &&
          [2500, 2501, 2502, 2503].includes(entry.itemId));
        assert.deepEqual(lordSouls.map((entry) => entry.itemId).sort(),
          [2500, 2501, 2502, 2503]);
        assert.ok(placements.every((entry) =>
          !conditionalBossRows.has(entry.rowId) || !entry.progression));
        assert.ok(lordSouls.every((entry) =>
          entry.progression && entry.targetPool === "world" &&
          !conditionalBossRows.has(entry.rowId)));
        if (randomizeLordvessel) {
          const vessels = placements.filter((entry) =>
            entry.itemCategory === 0x40000000 && entry.itemId === 2510);
          assert.equal(vessels.length, 1);
          assert.ok(vessels[0].targetPool === "world" &&
            [1010000, 1010140, 1020210].includes(vessels[0].rowId));
        }
        assert.ok(placements.some((entry) => entry.rowId === 52710000));
        assert.ok(placements.some((entry) => entry.sourceRowId === 52710000));
      }
    }
  }
  const vesselOnly = generate({
    ...defaultConfig, seed: "vessel-reward-safety", randomizeLordvessel: true,
    randomizeLordSouls: false, randomizeEnemyDrops: true,
  }, { gameCatalog });
  const vesselPlacements = [
    ...vesselOnly.placements.items, ...vesselOnly.placements.enemyDrops,
    ...vesselOnly.placements.gifts, ...vesselOnly.placements.shops,
  ];
  const vessel = vesselPlacements.find((entry) => entry.sourceRowId === 1090);
  assert.ok(vessel?.progression);
  assert.equal(vessel.targetPool, "world");
  assert.ok([1010000, 1010140, 1020210].includes(vessel.rowId));
  assert.ok(!conditionalBossRows.has(vessel.rowId));
  assert.ok(vesselPlacements.every((entry) =>
    entry.itemCategory !== 0x40000000 || ![2500, 2501, 2502, 2503].includes(entry.itemId)));
  const mimicResult = generate({
    ...defaultConfig, seed: "lord-mimic-0", randomizeLordSouls: true,
    randomizeLordvessel: true,
    randomizeItems: false, mimicChance: 100,
  }, { gameCatalog });
  const mimicSouls = mimicResult.placements.items.filter((entry) =>
    entry.itemCategory === 0x40000000 && [2500, 2501, 2502, 2503].includes(entry.itemId));
  assert.equal(mimicSouls.length, 4);
  const mimicRewards = new Set(mimicResult.placements.chestMimics.map((entry) => entry.awardItemLotId));
  assert.ok(mimicSouls.every((entry) => !mimicRewards.has(entry.rowId)));
  const mimicVessel = mimicResult.placements.items.find((entry) =>
    entry.itemCategory === 0x40000000 && entry.itemId === 2510);
  assert.ok(mimicVessel && [1010000, 1010140, 1020210].includes(mimicVessel.rowId));
  assert.ok(!mimicRewards.has(mimicVessel.rowId));
});

test("requested event-bound shop goods randomize while the remainder stay protected", async () => {
  const gameCatalog = await catalog();
  const protectedResult = generate(
    {
      ...defaultConfig,
      seed: "shops-protected",
      randomizeShops: true,
      progressionLogic: true,
    },
    { gameCatalog },
  );
  const unprotectedResult = generate(
    {
      ...defaultConfig,
      seed: "shops-protected",
      randomizeShops: true,
      progressionLogic: false,
    },
    { gameCatalog },
  );
  const protectedRows = new Set(protectedResult.placements.shops.map((entry) => entry.rowId));
  const finiteGoods = gameCatalog.shopEntries.filter(
    (entry) => entry.equipType === 3 && entry.eventFlag >= 0,
  );
  assert.ok(finiteGoods.length > 0);
  const stillProtectedNames = new Set([
    "Residence Key",
    "Servant Roster",
    "Hello Carving",
    "Thank you Carving",
  ]);
  const stillProtected = finiteGoods.filter((entry) =>
    stillProtectedNames.has(entry.name),
  );
  const explicitlyRandomizable = finiteGoods.filter(
    (entry) => !stillProtectedNames.has(entry.name),
  );
  assert.ok(stillProtected.length > 0);
  assert.ok(explicitlyRandomizable.length > 50);
  assert.ok(stillProtected.every((entry) => !protectedRows.has(entry.rowId)));
  assert.ok(explicitlyRandomizable.every((entry) => protectedRows.has(entry.rowId)));
  assert.ok(unprotectedResult.placements.shops.length > protectedResult.placements.shops.length);
});

test("unfinished Escape Death miracle never enters the item pool", async () => {
  const gameCatalog = await catalog();
  const result = generate(
    {
      ...defaultConfig,
      seed: "exclude-cut-miracle-5200",
      randomizeItems: true,
      randomizeGifts: true,
      randomizeEnemyDrops: true,
      randomizeShops: true,
    },
    { gameCatalog },
  );
  const placements = [
    ...result.placements.items,
    ...result.placements.gifts,
    ...result.placements.enemyDrops,
    ...result.placements.shops,
  ];
  assert.ok(
    placements.every(
      (entry) =>
        !(entry.equipType === 4 && entry.itemId === 5200) &&
        entry.sourceRowId !== 10055 &&
        entry.rowId !== 10055,
    ),
  );
});
