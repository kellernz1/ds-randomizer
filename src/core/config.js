import { randomBytes } from "node:crypto";

export const RANDOMIZER_VERSION = "0.6.46";

export const defaultConfig = Object.freeze({
  version: RANDOMIZER_VERSION,
  seed: "817293615",
  enemySeed: "",
  bannedEnemyModels: [],
  excludeGravelordEnemies: false,
  separateProgressionItems: false,
  randomizeLordvessel: false,
  randomizeLordSouls: false,
  gameDirectory: "",
  outputDirectory: "output",
  lastPackageDirectory: "",
  randomizeEnemies: true,
  mimicChance: 0,
  randomizeBosses: true,
  keepBedOfChaosFloorIntact: false,
  randomizeItems: true,
  randomizeProtectedItems: false,
  progressionLogic: true,
  enemyScaling: "area",
  guaranteeEarlyWeapon: true,
  balancedEarlyLoot: true,
  randomizeStartingClass: false,
  randomizeStartingEquipment: false,
  removeEquipmentRequirements: false,
  infiniteSpells: false,
  preserveDeprived: false,
  fashionSouls: false,
  randomizeGifts: false,
  randomizeStartingGifts: false,
  randomizeEnemyDrops: false,
  useReplacementEnemyDrops: false,
  guaranteedEnemyDrops: false,
  randomizeShops: false,
  includeDlc: true,
  generateSpoilerLog: true,
  useExtractedData: true,
  dryRun: true,
});

const booleanKeys = [
  "randomizeEnemies",
  "excludeGravelordEnemies",
  "randomizeBosses",
  "keepBedOfChaosFloorIntact",
  "randomizeItems",
  "randomizeProtectedItems",
  "separateProgressionItems",
  "randomizeLordvessel",
  "randomizeLordSouls",
  "progressionLogic",
  "guaranteeEarlyWeapon",
  "balancedEarlyLoot",
  "randomizeStartingClass",
  "randomizeStartingEquipment",
  "removeEquipmentRequirements",
  "infiniteSpells",
  "preserveDeprived",
  "fashionSouls",
  "randomizeGifts",
  "randomizeStartingGifts",
  "randomizeEnemyDrops",
  "useReplacementEnemyDrops",
  "guaranteedEnemyDrops",
  "randomizeShops",
  "includeDlc",
  "generateSpoilerLog",
  "useExtractedData",
  "dryRun",
];

export function generateSeed() {
  return randomBytes(8).readBigUInt64LE().toString();
}

export function normalizeConfig(input = {}) {
  const config = { ...defaultConfig };
  for (const key of Object.keys(defaultConfig)) {
    if (Object.hasOwn(input, key)) config[key] = input[key];
  }

  config.seed = String(config.seed || generateSeed()).trim();
  config.enemySeed = String(config.enemySeed || "").trim();
  config.bannedEnemyModels = [...new Set(
    (Array.isArray(input.bannedEnemyModels) ? input.bannedEnemyModels : [])
      .map((model) => String(model).trim().toLowerCase())
      .filter((model) => /^c\d{4}$/u.test(model)),
  )].sort();
  config.version = RANDOMIZER_VERSION;
  config.gameDirectory = String(config.gameDirectory || "").trim();
  config.outputDirectory = String(config.outputDirectory || "output").trim();
  config.lastPackageDirectory = String(config.lastPackageDirectory || "").trim();
  config.enemyScaling = ["vanilla", "area", "progressive"].includes(config.enemyScaling)
    ? config.enemyScaling
    : defaultConfig.enemyScaling;
  config.mimicChance = Number.isFinite(Number(config.mimicChance))
    ? Math.min(100, Math.max(0, Math.round(Number(config.mimicChance))))
    : defaultConfig.mimicChance;

  for (const key of booleanKeys) {
    config[key] = Boolean(config[key]);
  }

  return config;
}

export function validateConfig(config, { requireGame = false } = {}) {
  const errors = [];
  if (!/^[\w.-]{1,64}$/u.test(config.seed)) {
    errors.push("The seed must contain 1-64 characters (letters, numbers, dot, hyphen, or underscore).");
  }
  if (config.enemySeed && !/^[\w.-]{1,64}$/u.test(config.enemySeed)) {
    errors.push("The enemy seed must contain 1-64 characters (letters, numbers, dot, hyphen, or underscore).");
  }
  if (requireGame && !config.gameDirectory) {
    errors.push("Select the Dark Souls Remastered game directory.");
  }
  if (
    !config.randomizeEnemies &&
    !config.randomizeBosses &&
    !config.randomizeItems &&
    !config.randomizeProtectedItems &&
    !config.randomizeLordvessel &&
    !config.randomizeLordSouls &&
    !config.randomizeStartingClass &&
    !config.randomizeStartingEquipment &&
    !config.removeEquipmentRequirements &&
    !config.infiniteSpells &&
    !config.fashionSouls &&
    !config.randomizeGifts &&
    !config.randomizeStartingGifts &&
    !config.randomizeEnemyDrops &&
    !config.guaranteedEnemyDrops &&
    !config.randomizeShops
  ) {
    errors.push("Enable at least one category to randomize.");
  }
  return errors;
}
