using System.Security.Cryptography;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using SoulsFormats;

const int SchemaVersion = 22;
const int DataToolProtocolVersion = 1;
const string RandomizerVersion = "0.6.55";
const int ProgressiveEffectIdBase = 9_600_000;
const int ProgressiveMilestoneCount = 7;
Console.OutputEncoding = new UTF8Encoding(false);
Console.InputEncoding = new UTF8Encoding(false);

try
{
    if (args.Length == 0 || args[0] is "--help" or "-h")
    {
        PrintUsage();
        return 0;
    }

    var command = args[0].ToLowerInvariant();
    var options = ParseOptions(args.Skip(1).ToArray());
    var jsonOptions = new JsonSerializerOptions
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    if (command == "version")
    {
        Console.WriteLine($"Protocol: {DataToolProtocolVersion}");
        Console.WriteLine($"Randomizer: {RandomizerVersion}");
    }
    else if (command == "scan")
    {
        var gameDirectory = RequireDirectory(options, "game");
        var outputPath = RequireValue(options, "output");
        var catalog = ScanGame(gameDirectory);
        var fullOutputPath = Path.GetFullPath(outputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullOutputPath)!);
        File.WriteAllText(
            fullOutputPath,
            JsonSerializer.Serialize(catalog, jsonOptions) + Environment.NewLine);

        Console.WriteLine($"Maps: {catalog.Maps.Count}");
        Console.WriteLine($"Enemy slots: {catalog.EnemySlots.Count}");
        Console.WriteLine($"Boss slots: {catalog.BossSlots.Count}");
        Console.WriteLine($"World item lots: {catalog.WorldItemLots.Count}");
        Console.WriteLine($"Archetypes: {catalog.EnemyArchetypes.Count}");
        Console.WriteLine($"Read errors: {catalog.Errors.Count}");
        Console.WriteLine($"Output: {fullOutputPath}");
    }
    else if (command == "patch-enemies")
    {
        var report = PatchEnemies(
            RequireDirectory(options, "game"),
            Path.GetFullPath(RequireValue(options, "catalog")),
            Path.GetFullPath(RequireValue(options, "placements")),
            Path.GetFullPath(RequireValue(options, "output")),
            jsonOptions);
        Console.WriteLine($"Changed maps: {report.PatchedMaps.Count}");
        Console.WriteLine($"Changed AI bundles: {report.LuaBundles.Count}");
        Console.WriteLine($"Changed effect bundles: {(report.FfxBundle == null ? 0 : 1)}");
        Console.WriteLine($"Changed slots: {report.ChangedSlots}");
        Console.WriteLine($"Output: {report.OutputDirectory}");
    }
    else if (command == "install")
    {
        var report = InstallPackage(
            RequireDirectory(options, "game"),
            RequireDirectory(options, "package"),
            jsonOptions);
        Console.WriteLine($"Installed files: {report.Files.Count}");
        Console.WriteLine("State: ACTIVE");
    }
    else if (command == "restore")
    {
        var report = RestorePackage(
            RequireDirectory(options, "game"),
            RequireDirectory(options, "package"),
            jsonOptions);
        Console.WriteLine($"Restored files: {report.Files.Count}");
        Console.WriteLine("State: INACTIVE");
    }
    else if (command == "inspect-boss-bars")
    {
        InspectBossBars(RequireDirectory(options, "game"));
    }
    else
    {
        throw new ArgumentException($"Unknown command: {command}");
    }
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}

static void PrintUsage()
{
    Console.WriteLine("DsrDataTool");
    Console.WriteLine();
    Console.WriteLine("  version");
    Console.WriteLine("  scan --game <DSR directory> --output <catalog.json>");
    Console.WriteLine(
        "  patch-enemies --game <DSR directory> --catalog <catalog.json> " +
        "--placements <randomizer.json> --output <directory>");
    Console.WriteLine("  install --game <DSR directory> --package <seed directory>");
    Console.WriteLine("  restore --game <DSR directory> --package <seed directory>");
    Console.WriteLine("  inspect-boss-bars --game <DSR directory>");
}

static void InspectBossBars(string gameDirectory)
{
    var eventDirectory = Path.Combine(gameDirectory, "event");
    foreach (var eventPath in Directory.EnumerateFiles(eventDirectory, "*.emevd.dcx")
                 .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
    {
        var emevd = EMEVD.Read(eventPath);
        foreach (var entry in emevd.Events)
        {
            foreach (var instruction in entry.Instructions.Where(value =>
                         value.Bank == 2003 && value.ID == 11))
            {
                Console.WriteLine(
                    $"{Path.GetFileName(eventPath)} event={entry.ID} " +
                    $"bytes={instruction.ArgData.Length} hex={Convert.ToHexString(instruction.ArgData)}");
            }
        }
    }
}


static Dictionary<string, string> ParseOptions(string[] values)
{
    var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    for (var index = 0; index < values.Length; index++)
    {
        var current = values[index];
        if (!current.StartsWith("--", StringComparison.Ordinal))
            throw new ArgumentException($"Invalid argument: {current}");
        if (index + 1 >= values.Length || values[index + 1].StartsWith("--", StringComparison.Ordinal))
            throw new ArgumentException($"Missing value for {current}.");
        result[current[2..]] = values[++index];
    }
    return result;
}

static string RequireValue(Dictionary<string, string> options, string name)
{
    if (!options.TryGetValue(name, out var value) || string.IsNullOrWhiteSpace(value))
        throw new ArgumentException($"Provide --{name}.");
    return value;
}

static string RequireDirectory(Dictionary<string, string> options, string name)
{
    var value = Path.GetFullPath(RequireValue(options, name));
    if (!Directory.Exists(value))
        throw new DirectoryNotFoundException($"Directory not found: {value}");
    return value;
}

static GameCatalog ScanGame(string gameDirectory)
{
    var executablePath = Path.Combine(gameDirectory, "DarkSoulsRemastered.exe");
    var mapDirectory = Path.Combine(gameDirectory, "map", "MapStudio");
    var gameParamPath = Path.Combine(
        gameDirectory, "param", "GameParam", "GameParam.parambnd.dcx");
    var paramdefPath = Path.Combine(
        gameDirectory, "paramdef", "paramdef.paramdefbnd.dcx");
    var itemMessagePath = Path.Combine(
        gameDirectory, "msg", "ENGLISH", "item.msgbnd.dcx");
    if (!File.Exists(executablePath))
        throw new FileNotFoundException("DarkSoulsRemastered.exe not found.", executablePath);
    if (!Directory.Exists(mapDirectory))
        throw new DirectoryNotFoundException($"MapStudio not found: {mapDirectory}");
    if (!File.Exists(itemMessagePath))
        throw new FileNotFoundException("English item messages not found.", itemMessagePath);

    var errors = new List<ScanError>();
    var enemyMetadata = new EnemyMetadataLookup(new(), new());
    if (File.Exists(gameParamPath) && File.Exists(paramdefPath))
    {
        try
        {
            enemyMetadata = ReadEnemyMetadata(gameParamPath, paramdefPath);
        }
        catch (Exception error)
        {
            errors.Add(new ScanError(
                "param/GameParam/GameParam.parambnd.dcx",
                "enemy-metadata-read",
                error.Message));
        }
    }

    var sourceFiles = new List<SourceFile>
    {
        DescribeSource(executablePath, gameDirectory),
    };
    if (File.Exists(gameParamPath))
        sourceFiles.Add(DescribeSource(gameParamPath, gameDirectory));
    if (File.Exists(paramdefPath))
        sourceFiles.Add(DescribeSource(paramdefPath, gameDirectory));
    sourceFiles.Add(DescribeSource(itemMessagePath, gameDirectory));

    var maps = new List<MapRecord>();
    var slots = new List<EnemySlotRecord>();
    var chests = new List<ChestRecord>();
    var eventAwardItemLotIds = new HashSet<int>();
    var ignoredFiles = new List<string>();
    var mapNames = CreateMapNames();
    foreach (var mapPath in Directory.EnumerateFiles(mapDirectory, "*.msb")
                 .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
    {
        var mapId = Path.GetFileNameWithoutExtension(mapPath);
        if (!IsGameplayMap(mapId))
        {
            ignoredFiles.Add(
                Path.GetRelativePath(gameDirectory, mapPath).Replace('\\', '/'));
            continue;
        }
        sourceFiles.Add(DescribeSource(mapPath, gameDirectory));
        var eventPath = Path.Combine(
            gameDirectory, "event", $"{mapId}.emevd.dcx");
        if (File.Exists(eventPath))
        {
            sourceFiles.Add(DescribeSource(eventPath, gameDirectory));
            eventAwardItemLotIds.UnionWith(
                ReadEventAwardItemLots(eventPath));
        }
        try
        {
            var map = MSB1.Read(mapPath);
            var eventModelLockedEntities = File.Exists(eventPath)
                ? ReadEventModelLockedEntities(eventPath)
                : new HashSet<int>();
            maps.Add(new MapRecord(
                mapId,
                mapNames.GetValueOrDefault(mapId, mapId),
                map.Parts.Enemies.Count,
                map.Parts.DummyEnemies.Count));

            slots.AddRange(map.Parts.Enemies.Select(
                enemy => ToSlot(
                    mapId, enemy, false, enemyMetadata,
                    eventModelLockedEntities)));
            slots.AddRange(map.Parts.DummyEnemies.Select(
                enemy => ToSlot(
                    mapId, enemy, true, enemyMetadata,
                    eventModelLockedEntities)));
            var chestObjects = map.Parts.Objects
                .Where(part => part.ModelName == "o0110")
                .ToDictionary(part => part.Name, StringComparer.Ordinal);
            foreach (var treasure in map.Events.Treasures)
            {
                if (!chestObjects.TryGetValue(treasure.TreasurePartName, out var chest))
                    continue;
                // SoulsFormats represents the treasure lot slots as an array;
                // unused slots may be zero or negative. Only a chest with one
                // distinct positive lot is safe to transfer to a mimic.
                var itemLotIds = treasure.ItemLots
                    .Where(itemLotId => itemLotId > 0)
                    .Distinct()
                    .ToArray();
                chests.Add(new ChestRecord(
                    $"{mapId}:{chest.Name}",
                    mapId,
                    chest.Name,
                    chest.EntityID,
                    new VectorRecord(chest.Position.X, chest.Position.Y, chest.Position.Z),
                    new VectorRecord(chest.Rotation.X, chest.Rotation.Y, chest.Rotation.Z),
                    itemLotIds.Length == 1 ? itemLotIds[0] : -1,
                    itemLotIds.Length == 1 && chest.EntityID >= 0));
            }
        }
        catch (Exception error)
        {
            errors.Add(new ScanError(
                Path.GetRelativePath(gameDirectory, mapPath).Replace('\\', '/'),
                "msb-read",
                error.Message));
        }
    }

    var aiBundlePaths = maps
        .Select(map => NormalizeSharedMapId(map.Id))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Select(mapId => Path.Combine(
            gameDirectory, "script", $"{mapId}.luabnd.dcx"))
        .Append(Path.Combine(
            gameDirectory, "script", "aiCommon.luabnd.dcx"))
        .ToList();
    foreach (var aiBundlePath in aiBundlePaths)
    {
        if (!File.Exists(aiBundlePath))
            throw new FileNotFoundException(
                "Required AI bundle not found.", aiBundlePath);
        sourceFiles.Add(DescribeSource(aiBundlePath, gameDirectory));
    }
    var aiGoalIds = aiBundlePaths
        .SelectMany(ReadLuaGoals)
        .Select(goal => goal.ID)
        .Distinct()
        .Order()
        .ToList();

    var archetypes = slots
        .Where(slot => slot.NpcParamId >= 0 && slot.ThinkParamId >= 0)
        .GroupBy(slot => new
        {
            slot.ModelName,
            slot.NpcParamId,
            slot.ThinkParamId,
            slot.CharaInitId,
            slot.TeamType,
            slot.NpcType,
            slot.MoveType,
            slot.HitHeight,
            slot.HitRadius,
            slot.BaseHp,
            slot.SoulReward,
            slot.BattleStartDistance,
            slot.EyeDistance,
            slot.EarDistance,
            slot.DisablePathMove,
            slot.BattleGoalId,
        })
        .Select(group => new EnemyArchetypeRecord(
            $"{group.Key.ModelName}:{group.Key.NpcParamId}:{group.Key.ThinkParamId}:{group.Key.CharaInitId}",
            group.Key.ModelName,
            group.Key.NpcParamId,
            group.Key.ThinkParamId,
            group.Key.CharaInitId,
            group.Key.TeamType,
            group.Key.NpcType,
            group.Key.MoveType,
            group.Key.HitHeight,
            group.Key.HitRadius,
            group.Key.BaseHp,
            group.Key.SoulReward,
            group.Key.BattleStartDistance,
            group.Key.EyeDistance,
            group.Key.EarDistance,
            group.Key.DisablePathMove,
            group.Key.BattleGoalId,
            group.Count(),
            group.Select(slot => slot.MapId).Distinct().Order().ToArray(),
            group.Count(slot => slot.SafeCandidate)))
        .OrderBy(archetype => archetype.ModelName)
        .ThenBy(archetype => archetype.NpcParamId)
        .ToList();

    var binderFiles = new List<BinderEntryRecord>();
    var startingClasses = new List<StartingClassRecord>();
    var startingItemLots = new List<StartingItemLotRecord>();
    var gifts = new List<ItemLotRecord>();
    var enemyDropLots = new List<ItemLotRecord>();
    var lordSoulLots = new List<ItemLotRecord>();
    var bossRewardLots = new List<ItemLotRecord>();
    var worldItemLots = new List<WorldItemLotRecord>();
    var shopEntries = new List<ShopEntryRecord>();
    var startingEquipmentPools = new StartingEquipmentPools(
        new(), new(), new(), new(), new());
    var itemNames = ReadEnglishItemNames(itemMessagePath);
    var bossNames = ReadEnglishBossNames(itemMessagePath, slots);
    if (File.Exists(gameParamPath))
    {
        try
        {
            var binder = BND3.Read(gameParamPath);
            binderFiles.AddRange(binder.Files.Select(file => new BinderEntryRecord(
                file.ID,
                file.Name.Replace('\\', '/'),
                file.Bytes.Length,
                Convert.ToHexString(SHA256.HashData(file.Bytes)).ToLowerInvariant())));
            if (File.Exists(paramdefPath))
            {
                var startingData = ReadStartingData(binder, paramdefPath);
                startingClasses = startingData.Classes;
                startingItemLots = startingData.ItemLots;
                var randomizerData = ReadRandomizerParamData(
                    binder,
                    paramdefPath,
                    itemNames,
                    slots.Where(slot =>
                            slot.NpcParamId >= 0 &&
                            slot.ModelName.StartsWith('c'))
                        .Select(slot => slot.NpcParamId)
                        .ToHashSet(),
                    slots.Where(slot =>
                            slot.NpcParamId >= 0 && IsBossModel(slot.ModelName))
                        .Select(slot => slot.NpcParamId)
                        .ToHashSet(),
                    eventAwardItemLotIds);
                gifts = randomizerData.Gifts;
                enemyDropLots = randomizerData.EnemyDropLots;
                lordSoulLots = randomizerData.LordSoulLots;
                bossRewardLots = randomizerData.BossRewardLots;
                worldItemLots = randomizerData.WorldItemLots;
                shopEntries = randomizerData.ShopEntries;
                startingEquipmentPools = randomizerData.StartingEquipmentPools;
            }
        }
        catch (Exception error)
        {
            errors.Add(new ScanError(
                Path.GetRelativePath(gameDirectory, gameParamPath).Replace('\\', '/'),
                "gameparam-read",
                error.Message));
        }
    }

    return new GameCatalog(
        SchemaVersion,
        DateTimeOffset.UtcNow,
        "Dark Souls Remastered",
        "read-only-scan",
        sourceFiles,
        maps,
        slots,
        chests,
        archetypes,
        slots.Where(slot => IsBossModel(slot.ModelName))
            .Where(slot => !slot.Dummy && IsPrimaryBossSlot(slot))
            .OrderBy(slot => slot.MapId).ThenBy(slot => slot.Name).ToList(),
        binderFiles,
        startingClasses,
        startingItemLots,
        gifts,
        enemyDropLots,
        lordSoulLots,
        bossRewardLots,
        worldItemLots,
        shopEntries,
        startingEquipmentPools,
        bossNames,
        aiGoalIds,
        errors,
        ignoredFiles);
}

static RandomizerParamData ReadRandomizerParamData(
    BND3 gameParam,
    string paramdefPath,
    ItemNameLookup itemNames,
    HashSet<int> safeNpcParamIds,
    HashSet<int> bossNpcParamIds,
    HashSet<int> eventAwardItemLotIds)
{
    var paramdefs = BND3.Read(paramdefPath).Files
        .Select(file => PARAMDEF.Read(file.Bytes))
        .ToList();
    PARAM ReadParam(string suffix)
    {
        var file = gameParam.Files.Single(entry =>
            entry.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
        var param = PARAM.Read(file.Bytes);
        ApplyCompatibleParamdef(param, paramdefs);
        return param;
    }

    var itemLotParam = ReadParam("ItemLotParam.param");
    var goodsParam = ReadParam("EquipParamGoods.param");
    var magicGoodsByMagicId = goodsParam.Rows
        .Select(row => new
        {
            GoodsId = row.ID,
            MagicId = GetCellInt(row, "magicId", -1),
        })
        .Where(entry => entry.MagicId > 0 && itemNames.Magic.ContainsKey(entry.MagicId))
        .GroupBy(entry => entry.MagicId)
        .ToDictionary(group => group.Key, group => group.Min(entry => entry.GoodsId));
    var magicIdByGoodsId = goodsParam.Rows
        .Select(row => new
        {
            GoodsId = row.ID,
            MagicId = GetCellInt(row, "magicId", -1),
        })
        .Where(entry => entry.MagicId > 0 && itemNames.Magic.ContainsKey(entry.MagicId))
        .ToDictionary(entry => entry.GoodsId, entry => entry.MagicId);
    string DescribeItemLot(PARAM.Row row)
    {
        var names = Enumerable.Range(1, 8)
            .Select(slot =>
            {
                var suffix = slot.ToString("00");
                var itemId = GetCellInt(row, $"lotItemId{suffix}");
                if (itemId <= 0)
                    return null;
                var category = GetCellInt(row, $"lotItemCategory{suffix}");
                var quantity = GetCellInt(row, $"lotItemNum{suffix}", 1);
                var name = category == 0x40000000 &&
                    magicIdByGoodsId.TryGetValue(itemId, out var magicId)
                    ? itemNames.Magic.GetValueOrDefault(magicId, itemNames.GetName(category, itemId))
                    : itemNames.GetName(category, itemId);
                return quantity > 1 ? $"{name} x{quantity}" : name;
            })
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToList();
        return names.Count > 0
            ? string.Join(" + ", names)
            : $"Item lot {row.ID}";
    }
    List<ItemLotEntryRecord> ItemLotEntries(PARAM.Row row) =>
        Enumerable.Range(1, 8)
            .Select(slot =>
            {
                var suffix = slot.ToString("00");
                var itemId = GetCellInt(row, $"lotItemId{suffix}");
                var category = GetCellInt(row, $"lotItemCategory{suffix}");
                var magicId = category == 0x40000000
                    ? magicIdByGoodsId.GetValueOrDefault(itemId, -1)
                    : -1;
                var equipType = category switch
                {
                    0 => 0,
                    0x10000000 => 1,
                    0x20000000 => 2,
                    0x40000000 when magicId > 0 => 4,
                    0x40000000 => 3,
                    _ => -1,
                };
                return new ItemLotEntryRecord(
                    slot,
                    itemId,
                    category,
                    GetCellInt(row, $"lotItemNum{suffix}", 1),
                    equipType,
                    equipType == 4
                        ? itemNames.Magic.GetValueOrDefault(magicId, itemNames.GetName(category, itemId))
                        : itemNames.GetName(category, itemId),
                    magicId);
            })
            .Where(entry => entry.ItemId > 0 && entry.EquipType >= 0)
            .ToList();
    bool ContainsDuskCrownRing(PARAM.Row row) =>
        ItemLotEntries(row).Any(entry =>
            entry.Name.Equals("Dusk Crown Ring", StringComparison.OrdinalIgnoreCase));
    var giftIds = new HashSet<int>
    {
        1010, 1040, 1050, 1060, 1090, 1100, 1110, 1140, 1150, 1190,
        1200, 1210, 1240, 1250, 1280, 1290, 1300, 1500, 1510, 1520,
    };
    var gifts = itemLotParam.Rows
        .Where(row => giftIds.Contains(row.ID))
        .Where(row => row.Cells.Any(cell =>
            cell.Def.InternalName.StartsWith("lotItemId", StringComparison.Ordinal) &&
            Convert.ToInt32(cell.Value) > 0))
        .Select(row => new ItemLotRecord(
            row.ID,
            DescribeItemLot(row),
            ItemLotEntries(row)))
        .OrderBy(row => row.RowId)
        .ToList();

    var npcParam = ReadParam("NpcParam.param");
    var dropLotIds = npcParam.Rows
        .Where(row => safeNpcParamIds.Contains(row.ID))
        .SelectMany(row => row.Cells
            .Where(cell => cell.Def.InternalName.StartsWith(
                "itemLotId_", StringComparison.OrdinalIgnoreCase))
            .Select(cell => Convert.ToInt32(cell.Value)))
        .Where(id => id > 0)
        .ToHashSet();
    dropLotIds.UnionWith(eventAwardItemLotIds);
    // The Darkroot Basin Hydra grants this ring through encounter-specific
    // logic that is not represented by the ordinary hostile NPC drop scan.
    dropLotIds.UnionWith(itemLotParam.Rows
        .Where(ContainsDuskCrownRing)
        .Select(row => row.ID));
    bool ContainsProtectedProgression(PARAM.Row row)
    {
        const int accessoryCategory = 0x20000000;
        const int goodsCategory = 0x40000000;
        return Enumerable.Range(1, 8).Any(slot =>
        {
            var suffix = slot.ToString("00");
            var itemId = GetCellInt(row, $"lotItemId{suffix}");
            var category = GetCellInt(row, $"lotItemCategory{suffix}");
            return
                (category == goodsCategory &&
                 itemId is >= 2000 and < 3000) ||
                (category == accessoryCategory &&
                 itemId is 138 or 139);
        });
    }
    var enemyDropLots = itemLotParam.Rows
        .Where(row => dropLotIds.Contains(row.ID))
        .Where(row => !giftIds.Contains(row.ID))
        .Where(row =>
            !ContainsProtectedProgression(row) || ContainsDuskCrownRing(row))
        .Where(row => row.Cells.Any(cell =>
            cell.Def.InternalName.StartsWith("lotItemId", StringComparison.Ordinal) &&
            Convert.ToInt32(cell.Value) > 0))
        .Select(row => new ItemLotRecord(
            row.ID,
            DescribeItemLot(row),
            ItemLotEntries(row)))
        .OrderBy(row => row.RowId)
        .ToList();
    var bossDropLotIds = npcParam.Rows
        .Where(row => bossNpcParamIds.Contains(row.ID))
        .SelectMany(row => row.Cells
            .Where(cell => cell.Def.InternalName.StartsWith(
                "itemLotId_", StringComparison.OrdinalIgnoreCase))
            .Select(cell => Convert.ToInt32(cell.Value)))
        .Where(id => id > 0)
        .ToHashSet();
    var lordSoulBossRewardLotIds = new HashSet<int>
    {
        2560, // Nito
        2580, // Bed of Chaos
        2630, // Four Kings
        2640, // Seath
    };
    var lordSoulLots = itemLotParam.Rows
        .Where(row =>
            lordSoulBossRewardLotIds.Contains(row.ID) ||
            bossDropLotIds.Contains(row.ID) ||
            eventAwardItemLotIds.Contains(row.ID))
        .Where(row => !giftIds.Contains(row.ID))
        .Where(row => ItemLotEntries(row).Any(entry =>
            IsLordSoulGoods(entry.Category, entry.ItemId)))
        .Select(row => new ItemLotRecord(
            row.ID,
            DescribeItemLot(row),
            ItemLotEntries(row)))
        .OrderBy(row => row.RowId)
        .ToList();
    var bossRewardLots = itemLotParam.Rows
        .Where(row => bossDropLotIds.Contains(row.ID) ||
            lordSoulBossRewardLotIds.Contains(row.ID) ||
            (dropLotIds.Contains(row.ID) && ItemLotEntries(row).Any(entry =>
                IsLordSoulGoods(entry.Category, entry.ItemId))))
        .Where(row => !giftIds.Contains(row.ID))
        .Where(row => row.Cells.Any(cell =>
            cell.Def.InternalName.StartsWith("lotItemId", StringComparison.Ordinal) &&
            Convert.ToInt32(cell.Value) > 0))
        .Select(row => new ItemLotRecord(
            row.ID,
            DescribeItemLot(row),
            ItemLotEntries(row)))
        .OrderBy(row => row.RowId)
        .ToList();

    var startingLotIds = StartingLotDefinitions().Values
        .SelectMany(roles => roles.Values)
        .Where(id => id.HasValue)
        .Select(id => id!.Value)
        .ToHashSet();
    var worldItemLots = itemLotParam.Rows
        .Where(row => row.ID is >= 1_000_000 and < 1_900_000)
        .Where(row => !startingLotIds.Contains(row.ID))
        .Where(row => row.Cells.Any(cell =>
            cell.Def.InternalName.StartsWith("lotItemId", StringComparison.Ordinal) &&
            Convert.ToInt32(cell.Value) > 0))
        .Select(row =>
        {
            var entries = ItemLotEntries(row);
            const int accessoryCategory = 0x20000000;
            const int goodsCategory = 0x40000000;
            var protectedProgression = entries.Any(entry =>
                (entry.Category == goodsCategory &&
                    entry.ItemId is >= 2000 and < 3000) ||
                (entry.Category == accessoryCategory &&
                    entry.ItemId is 138 or 139));
            var area = row.ID / 100_000 % 100;
            var block = row.ID / 10_000 % 10;
            var displayName = string.Join(" + ", entries.Select(entry =>
            {
                var name = itemNames.GetName(entry.Category, entry.ItemId);
                return entry.Quantity > 1 ? $"{name} x{entry.Quantity}" : name;
            }));
            return new WorldItemLotRecord(
                row.ID,
                string.IsNullOrWhiteSpace(displayName)
                    ? $"Unknown item lot {row.ID}"
                    : displayName,
                $"m{area:00}_{block:00}_00_00",
                protectedProgression,
                entries);
        })
        .OrderBy(row => row.RowId)
        .ToList();

    var shopParam = ReadParam("ShopLineupParam.param");
    var shopEntries = shopParam.Rows
        .Select(row =>
        {
            var equipId = GetCellInt(row, "equipId");
            var equipType = GetCellInt(row, "equipType");
            return new ShopEntryRecord(
                row.ID,
                itemNames.GetShopName(equipType, equipId),
                equipId,
                equipType,
                GetCellInt(row, "eventFlag", -1),
                equipType == 4
                    ? magicGoodsByMagicId.GetValueOrDefault(equipId, -1)
                    : -1);
        })
        .Where(row => row.EquipId >= 0 && row.EquipType is >= 0 and <= 4)
        // Escape Death is a cut miracle left in the shop PARAM. Its residual
        // English text is not a usable localized Magic_name entry in retail
        // DSR, so awarding it produces ?MagicName? ID: 5200.
        .Where(row => row.EquipType != 4 || row.EquipId != 5200)
        .OrderBy(row => row.RowId)
        .ToList();

    var weaponParam = ReadParam("EquipParamWeapon.param");
    var weapons = weaponParam.Rows
        // Use every named base weapon rather than only equipment that happens
        // to appear in a shop, loot table, or vanilla class. Explicitly named
        // reinforcement levels (such as Pyromancy Flame +1) are not valid
        // starting items.
        .Where(row => row.ID is >= 0 and < 2_000_000)
        // DSR reserves the final three digits for reinforcement/infusion
        // variants. Starting lots must use the base item ID; giving a class a
        // reinforced shield or weapon can corrupt the Asylum pickup flow.
        .Where(row => row.ID % 1_000 == 0)
        .Where(row => itemNames.Weapons.ContainsKey(row.ID))
        .Where(row => !Regex.IsMatch(itemNames.Weapons[row.ID], @"\+\d+$"))
        .Select(row => new ItemCandidate(
            row.ID,
            itemNames.Weapons.GetValueOrDefault(row.ID) ?? $"Weapon {row.ID}",
            Math.Max(0, GetCellInt(row, "properStrength", 0)),
            Math.Max(0, GetCellInt(row, "properAgility", 0)),
            Math.Max(0, GetCellInt(row, "properMagic", 0)),
            Math.Max(0, GetCellInt(row, "properFaith", 0)),
            row.ID < 1_200_000 &&
                !string.Equals(
                    itemNames.Weapons.GetValueOrDefault(row.ID),
                    "Fists",
                    StringComparison.OrdinalIgnoreCase)))
        .OrderBy(row => row.Id)
        .ToList();
    var protectorParam = ReadParam("EquipParamProtector.param");
    var armorBySlot = protectorParam.Rows
        // The English item table filters unused/unnamed parameter rows while
        // retaining every legitimate armor piece, including equipment that is
        // never sold or placed as ordinary loot.
        // IDs below 10,000 are character-creator hair/body entries. The
        // 900,000+ range holds invisible, no-travel, and transformation parts
        // rather than player armor. Neither range is safe for class previews
        // or equipped starting gear.
        .Where(row => row.ID is >= 10_000 and < 900_000)
        .Where(row => itemNames.Armor.ContainsKey(row.ID))
        .Where(row => (row.ID / 1000) % 10 is >= 0 and <= 3)
        .Select(row => new
        {
            Slot = (row.ID / 1000) % 10,
            Item = new ItemCandidate(
                row.ID,
                itemNames.Armor.GetValueOrDefault(row.ID) ?? $"Armor {row.ID}"),
        })
        .GroupBy(row => row.Slot)
        .ToDictionary(group => group.Key, group => group.Select(row => row.Item).ToList());
    var startingEquipmentPools = new StartingEquipmentPools(
        weapons,
        armorBySlot.GetValueOrDefault(0, new()),
        armorBySlot.GetValueOrDefault(1, new()),
        armorBySlot.GetValueOrDefault(2, new()),
        armorBySlot.GetValueOrDefault(3, new()));

    return new RandomizerParamData(
        gifts,
        enemyDropLots,
        lordSoulLots,
        bossRewardLots,
        worldItemLots,
        shopEntries,
        startingEquipmentPools);
}

static ItemNameLookup ReadEnglishItemNames(string itemMessagePath)
{
    var binder = BND3.Read(itemMessagePath);
    Dictionary<int, string> ReadTable(string fileName)
    {
        var file = binder.Files.FirstOrDefault(entry =>
            Path.GetFileName(entry.Name).Equals(
                fileName, StringComparison.OrdinalIgnoreCase));
        if (file is null)
            return new();
        return FMG.Read(file.Bytes).Entries
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Text))
            .GroupBy(entry => entry.ID)
            .ToDictionary(group => group.Key, group => group.First().Text.Trim());
    }

    return new ItemNameLookup(
        ReadTable("Item_name_.fmg"),
        ReadTable("Weapon_name_.fmg"),
        ReadTable("Armor_name_.fmg"),
        ReadTable("Accessory_name_.fmg"),
        ReadTable("Magic_name_.fmg"));
}

static Dictionary<string, string> ReadEnglishBossNames(
    string itemMessagePath,
    List<EnemySlotRecord> slots)
{
    var binder = BND3.Read(itemMessagePath);
    var file = binder.Files.First(entry =>
        Path.GetFileName(entry.Name).Equals(
            "NPC_name_.fmg", StringComparison.OrdinalIgnoreCase));
    var names = FMG.Read(file.Bytes).Entries
        .Where(entry => !string.IsNullOrWhiteSpace(entry.Text))
        .GroupBy(entry => entry.ID)
        .ToDictionary(group => group.Key, group => group.First().Text.Trim());
    return slots
        .Where(slot => IsBossModel(slot.ModelName))
        .Select(slot => slot.ModelName)
        .Distinct()
        .Select(modelName => new
        {
            ModelName = modelName,
            NameId = GetBossNameId(modelName) ??
                (int.TryParse(modelName.AsSpan(1), out var value)
                    ? (short)value
                    : (short)-1),
        })
        .Where(entry => names.ContainsKey(entry.NameId))
        .ToDictionary(
            entry => entry.ModelName,
            entry => names[entry.NameId]);
}

static EnemyMetadataLookup ReadEnemyMetadata(
    string gameParamPath,
    string paramdefPath)
{
    var binder = BND3.Read(gameParamPath);
    var paramdefs = BND3.Read(paramdefPath).Files
        .Select(file => PARAMDEF.Read(file.Bytes))
        .ToList();
    PARAM ReadParam(string suffix)
    {
        var file = binder.Files.Single(entry =>
            entry.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
        var param = PARAM.Read(file.Bytes);
        ApplyCompatibleParamdef(param, paramdefs);
        return param;
    }

    var npcRows = ReadParam("NpcParam.param").Rows.ToDictionary(
        row => row.ID,
        row => new NpcMetadata(
            GetCellInt(row, "teamType"),
            GetCellInt(row, "npcType"),
            GetCellInt(row, "moveType"),
            GetCellFloat(row, "hitHeight"),
            GetCellFloat(row, "hitRadius"),
            GetCellFloat(row, "hitYOffset"),
            GetCellInt(row, "hp"),
            GetCellInt(row, "getSoul")));
    var thinkRows = ReadParam("NpcThinkParam.param").Rows.ToDictionary(
        row => row.ID,
        row => new ThinkMetadata(
            GetCellFloat(row, "BattleStartDist"),
            GetCellFloat(row, "eye_dist"),
            GetCellFloat(row, "ear_dist"),
            GetCellInt(row, "disablePathMove") != 0,
            GetCellInt(row, "battleGoalID")));
    return new EnemyMetadataLookup(npcRows, thinkRows);
}

static StartingData ReadStartingData(
    BND3 gameParam,
    string paramdefPath)
{
    var paramdefBinder = BND3.Read(paramdefPath);
    var paramdefs = paramdefBinder.Files
        .Select(file => PARAMDEF.Read(file.Bytes))
        .ToList();
    var charaFile = gameParam.Files.Single(file =>
        file.Name.EndsWith("CharaInitParam.param", StringComparison.OrdinalIgnoreCase));
    var charaParam = PARAM.Read(charaFile.Bytes);
    if (!charaParam.ApplyParamdefCarefully(paramdefs))
    {
        var compatibleLayout = paramdefs.SingleOrDefault(definition =>
            definition.ParamType == charaParam.ParamType &&
            definition.GetRowSize() == charaParam.DetectedSize);
        if (compatibleLayout == null)
            throw new InvalidDataException("Incompatible CharaInitParam layout.");
        charaParam.ApplyParamdef(compatibleLayout);
    }

    var classDefinitions = new[]
    {
        ("warrior", "Warrior", 3000, 2000),
        ("knight", "Knight", 3001, 2001),
        ("wanderer", "Wanderer", 3002, 2002),
        ("thief", "Thief", 3003, 2003),
        ("bandit", "Bandit", 3004, 2004),
        ("hunter", "Hunter", 3005, 2005),
        ("sorcerer", "Sorcerer", 3006, 2006),
        ("pyromancer", "Pyromancer", 3007, 2007),
        ("cleric", "Cleric", 3008, 2008),
        ("deprived", "Deprived", 3009, 2009),
    };
    var classes = classDefinitions.Select(definition => new StartingClassRecord(
        definition.Item1,
        definition.Item2,
        definition.Item3,
        definition.Item4,
        RowCells(charaParam.Rows.Single(row => row.ID == definition.Item3)),
        RowCells(charaParam.Rows.Single(row => row.ID == definition.Item4))))
        .ToList();

    var itemLotFile = gameParam.Files.Single(file =>
        file.Name.EndsWith("ItemLotParam.param", StringComparison.OrdinalIgnoreCase));
    var itemLotParam = PARAM.Read(itemLotFile.Bytes);
    ApplyCompatibleParamdef(itemLotParam, paramdefs);
    var lotDefinitions = StartingLotDefinitions();
    var itemLots = lotDefinitions.SelectMany(definition =>
        definition.Value
            .Where(role => role.Value.HasValue)
            .Select(role =>
            {
                var rowId = role.Value!.Value;
                return new StartingItemLotRecord(
                    definition.Key,
                    role.Key,
                    rowId,
                    RowCells(itemLotParam.Rows.Single(row => row.ID == rowId)));
            }))
        .ToList();
    return new StartingData(classes, itemLots);
}

static Dictionary<string, Dictionary<string, int?>> StartingLotDefinitions() => new()
{
    ["warrior"] = new() { ["weapon"] = 1810100, ["offhand"] = 1810110, ["special"] = null },
    ["knight"] = new() { ["weapon"] = 1810120, ["offhand"] = 1810130, ["special"] = null },
    ["wanderer"] = new() { ["weapon"] = 1810140, ["offhand"] = 1810150, ["special"] = null },
    ["thief"] = new() { ["weapon"] = 1810160, ["offhand"] = 1810170, ["special"] = null },
    ["bandit"] = new() { ["weapon"] = 1810180, ["offhand"] = 1810190, ["special"] = null },
    ["hunter"] = new() { ["weapon"] = 1810200, ["offhand"] = 1810210, ["special"] = 1810220 },
    ["sorcerer"] = new() { ["weapon"] = 1810230, ["offhand"] = 1810240, ["special"] = 1810250 },
    ["pyromancer"] = new() { ["weapon"] = 1810260, ["offhand"] = 1810270, ["special"] = 1810280 },
    ["cleric"] = new() { ["weapon"] = 1810290, ["offhand"] = 1810300, ["special"] = 1810310 },
    ["deprived"] = new() { ["weapon"] = 1810320, ["offhand"] = 1810330, ["special"] = null },
};

static void ApplyCompatibleParamdef(PARAM param, List<PARAMDEF> paramdefs)
{
    if (param.ApplyParamdefCarefully(paramdefs))
        return;
    var compatibleLayout = paramdefs.SingleOrDefault(definition =>
        definition.ParamType == param.ParamType &&
        definition.GetRowSize() == param.DetectedSize);
    if (compatibleLayout == null)
        throw new InvalidDataException($"Incompatible layout for {param.ParamType}.");
    param.ApplyParamdef(compatibleLayout);
}

static Dictionary<string, object> RowCells(PARAM.Row row) =>
    row.Cells.ToDictionary(cell => cell.Def.InternalName, cell => cell.Value);

static bool IsGameplayMap(string mapId)
{
    if (mapId.Length < 3 || mapId[0] != 'm' || mapId[1] != '1')
        return false;
    return mapId[2] is >= '0' and <= '8';
}

static string NormalizeSharedMapId(string mapId) =>
    mapId == "m12_00_00_01" ? "m12_00_00_00" : mapId;

static List<LUAINFO.Goal> ReadLuaGoals(string bundlePath)
{
    var binder = BND3.Read(bundlePath);
    var infoFile = binder.Files.SingleOrDefault(file => file.ID == 1_000_001)
        ?? throw new InvalidDataException(
            $"LUAINFO entry is missing from {Path.GetFileName(bundlePath)}.");
    return LUAINFO.Read(infoFile.Bytes).Goals;
}

static bool IsBossModel(string modelName) => modelName is
    "c2230" or "c2231" or "c2232" or "c2240" or "c2250" or "c2320" or
    "c2360" or "c2730" or "c3230" or "c3320" or "c3471" or "c4100" or
    "c4500" or "c4510" or "c5200" or "c5210" or "c5220" or "c5230" or
    "c5401" or "c5250" or
    "c5260" or "c5270" or "c5271" or "c5280" or "c5290" or "c5320" or
    "c5350" or "c5351" or "c5370" or "c5390";

static bool IsSkeletonModel(string modelName) => modelName is
    "c2900" or "c2910" or "c2920" or "c2930" or "c2940" or "c2950" or "c2960";

static bool NeedsButterflyRecovery(PatchPlacement placement) =>
    placement.TargetModelName == "c3230" && placement.PortableBossSanitization &&
    placement.EntityId >= 0 && placement.GroundX.HasValue &&
    placement.GroundY.HasValue && placement.GroundZ.HasValue;

static int FindButterflyRecoveryRegionBase(MSB1 msb, string mapId, int count)
{
    if (count == 0) return 0;
    var area = int.Parse(mapId.Substring(1, 2));
    var block = int.Parse(mapId.Substring(4, 2));
    var start = area * 100_000 + block * 10_000 + 2_000;
    var existing = msb.Regions.GetEntries().Select(region => region.EntityID).ToHashSet();
    for (var offset = 0; offset <= 1000 - count * 2; offset++)
    {
        var candidate = start + offset;
        if (Enumerable.Range(0, count * 2).All(step =>
                !existing.Contains(candidate + step) &&
                (candidate + step) % 10_000 is not (2980 or 2981)))
            return candidate;
    }
    throw new InvalidDataException($"No free Butterfly recovery region range in {mapId}.");
}

static bool IsEarlyBossArenaSlot(string slotId) => slotId is
    "m10_01_00_00:c2240_0000" or // Taurus Demon
    "m10_01_00_00:c2250_0000" or // Capra Demon
    "m10_01_00_00:c5350_0000" or // Bell Gargoyle
    "m10_01_00_00:c5350_0002";   // Bell Gargoyle

static bool HasEarlyBossPoiseOverride(PatchPlacement placement) =>
    placement.Scaling.Equals("area", StringComparison.Ordinal) &&
    IsEarlyBossArenaSlot(placement.SlotId);

static int GetEarlyBossPoise(
    PatchPlacement placement,
    PARAM.Row target,
    PARAM.Row source) =>
    Math.Max(
        GetCellInt(target, "superArmorDurability"),
        Math.Clamp(GetCellInt(source, "superArmorDurability") + 10, 25, 40));

static bool IsNpcSpEffectField(string name) =>
    name.StartsWith("spEffectID", StringComparison.Ordinal);

// NpcParam's fifth SpEffect slot carries the game's area/level multiplier
// (7000-7015 in retail DSR). Portable bosses must inherit this one effect from
// the destination while retaining their other model-specific effects.
static bool IsNpcAreaScalingSpEffectField(string name) =>
    name.Equals("spEffectID4", StringComparison.Ordinal);

static bool IsLordSoulGoods(int category, int itemId) =>
    category == 0x40000000 && itemId is (2500 or 2501 or 2502 or 2503);

static bool IsLinkedDragonPartModel(string modelName) => modelName is
    "c2731" or "c3422" or "c3431" or "c3531" or "c4511" or "c5261" or
    "c5291" or "c5352" or "c5353";

static short? GetBossNameId(string modelName) => modelName switch
{
    "c2230" => 2231,
    "c2231" => 2230,
    "c2232" => 2232,
    "c2240" => 2240,
    "c2250" => 2250,
    "c2320" => 2320,
    "c2360" => 2360,
    "c2730" => 2730,
    "c3230" => 3230,
    "c3320" => 3320,
    "c3420" => 3420,
    "c3421" => 3421,
    "c3430" => 3430,
    "c3471" => 3471,
    "c3520" => 3520,
    "c4100" => 4100,
    "c4500" => 4500,
    "c4510" => 4510,
    "c5200" => 5200,
    "c5210" => 5210,
    "c5220" => 5220,
    // The Bed's visible c5230 body uses the c5400 encounter name entry. There
    // is no NPC_name FMG row 5230, which otherwise renders as ?NpcName?.
    "c5230" => 5400,
    "c5401" => 5400,
    "c5250" => 5250,
    "c5260" => 5260,
    "c5270" => 5270,
    "c5271" => 5270,
    "c5280" => 5280,
    "c5290" => 5290,
    "c5320" => 5320,
    "c5350" => 5350,
    "c5370" => 5370,
    "c5390" => 5390,
    _ => null,
};

static bool IsPrimaryBossSlot(EnemySlotRecord slot)
{
    if (slot.ModelName.Length != 5 ||
        !int.TryParse(slot.ModelName[1..], out var modelId))
        return false;
    return slot.NpcParamId == modelId * 100 && slot.ThinkParamId > 1000;
}

static PatchReport PatchEnemies(
    string gameDirectory,
    string catalogPath,
    string placementsPath,
    string outputDirectory,
    JsonSerializerOptions jsonOptions)
{
    if (!File.Exists(catalogPath))
        throw new FileNotFoundException("Catalog not found.", catalogPath);
    if (!File.Exists(placementsPath))
        throw new FileNotFoundException("Placements file not found.", placementsPath);

    var relativeOutput = Path.GetRelativePath(gameDirectory, outputDirectory);
    if (!relativeOutput.StartsWith("..", StringComparison.Ordinal) &&
        !Path.IsPathRooted(relativeOutput))
    {
        throw new InvalidOperationException(
            "Patch output cannot be placed inside the game installation.");
    }

    var catalog = JsonSerializer.Deserialize<GameCatalog>(
        File.ReadAllText(catalogPath), jsonOptions)
        ?? throw new InvalidDataException("Invalid catalog.");
    if (catalog.SchemaVersion != SchemaVersion)
        throw new InvalidDataException(
            $"Catalog schema {catalog.SchemaVersion} is obsolete. " +
            "Import the clean game data again.");
    using var placementDocument = JsonDocument.Parse(File.ReadAllText(placementsPath));
    var guaranteedEnemyDrops =
        placementDocument.RootElement.TryGetProperty("config", out var configRoot) &&
        configRoot.TryGetProperty(
            "guaranteedEnemyDrops", out var guaranteedDropsElement) &&
        guaranteedDropsElement.ValueKind == JsonValueKind.True;
    var removeEquipmentRequirements =
        placementDocument.RootElement.TryGetProperty("config", out configRoot) &&
        configRoot.TryGetProperty("removeEquipmentRequirements", out var removeRequirementsElement) &&
        removeRequirementsElement.ValueKind == JsonValueKind.True;
    var infiniteSpells =
        placementDocument.RootElement.TryGetProperty("config", out configRoot) &&
        configRoot.TryGetProperty("infiniteSpells", out var infiniteSpellsElement) &&
        infiniteSpellsElement.ValueKind == JsonValueKind.True;
    var progressiveScaling =
        placementDocument.RootElement.TryGetProperty("config", out configRoot) &&
        configRoot.TryGetProperty("enemyScaling", out var scalingElement) &&
        scalingElement.GetString() == "progressive" &&
        (!configRoot.TryGetProperty("randomizeEnemies", out var randomizeEnemiesElement) ||
            randomizeEnemiesElement.ValueKind == JsonValueKind.True ||
         !configRoot.TryGetProperty("randomizeBosses", out var randomizeBossesElement) ||
            randomizeBossesElement.ValueKind == JsonValueKind.True);
    var placementsRoot = placementDocument.RootElement.GetProperty("placements");
    IEnumerable<PatchPlacement> ReadEnemyPlacements(string propertyName)
    {
        if (!placementsRoot.TryGetProperty(propertyName, out var array))
            return Enumerable.Empty<PatchPlacement>();
        return array.EnumerateArray()
            .Where(element =>
                element.TryGetProperty("targetNpcParamId", out _) &&
                element.TryGetProperty("targetThinkParamId", out _))
            .Select(element => new PatchPlacement(
                element.GetProperty("slot").GetString()
                    ?? throw new InvalidDataException("Placement has no slot."),
                element.GetProperty("map").GetString()
                    ?? throw new InvalidDataException("Placement has no map."),
                element.TryGetProperty("sourceSlot", out var sourceSlot) &&
                    sourceSlot.ValueKind == JsonValueKind.String
                        ? sourceSlot.GetString()
                        : null,
                element.TryGetProperty("targetModelName", out var modelName)
                    ? modelName.GetString()
                        ?? throw new InvalidDataException("Placement has no target model.")
                    : "",
                element.GetProperty("targetNpcParamId").GetInt32(),
                element.GetProperty("targetThinkParamId").GetInt32(),
                element.GetProperty("targetBattleGoalId").GetInt32(),
                element.GetProperty("sourceNpcParamId").GetInt32(),
                element.TryGetProperty("scaledNpcParamId", out var scaledNpc) &&
                    scaledNpc.ValueKind == JsonValueKind.Number
                        ? scaledNpc.GetInt32()
                        : null,
                element.TryGetProperty("entityId", out var entityId)
                    ? entityId.GetInt32()
                    : -1,
                element.TryGetProperty("groundX", out var groundX) &&
                    groundX.ValueKind == JsonValueKind.Number
                        ? groundX.GetSingle()
                        : null,
                element.TryGetProperty("groundY", out var groundY) &&
                    groundY.ValueKind == JsonValueKind.Number
                        ? groundY.GetSingle()
                        : null,
                element.TryGetProperty("groundZ", out var groundZ) &&
                    groundZ.ValueKind == JsonValueKind.Number
                        ? groundZ.GetSingle()
                        : null,
                element.TryGetProperty("groundRotationY", out var groundRotationY) &&
                    groundRotationY.ValueKind == JsonValueKind.Number
                        ? groundRotationY.GetSingle()
                        : null,
                element.TryGetProperty(
                        "targetCollisionName", out var targetCollisionName) &&
                    targetCollisionName.ValueKind == JsonValueKind.String
                        ? targetCollisionName.GetString()
                        : null,
                element.TryGetProperty("baseThinkParamId", out var baseThinkParam) &&
                    baseThinkParam.ValueKind == JsonValueKind.Number
                        ? baseThinkParam.GetInt32()
                        : null,
                element.TryGetProperty(
                        "destinationThinkParamId", out var destinationThinkParam) &&
                    destinationThinkParam.ValueKind == JsonValueKind.Number
                        ? destinationThinkParam.GetInt32()
                        : null,
                element.TryGetProperty(
                        "preserveDestinationPerception", out var perception) &&
                    perception.ValueKind == JsonValueKind.True,
                element.TryGetProperty("passiveUntilAttacked", out var passive) &&
                    passive.ValueKind == JsonValueKind.True,
                element.TryGetProperty("holdAiUntilAttacked", out var holdAi) &&
                    holdAi.ValueKind == JsonValueKind.True,
                element.TryGetProperty(
                        "forceCombatActivation", out var forceCombat) &&
                    forceCombat.ValueKind == JsonValueKind.True,
                element.TryGetProperty(
                        "portableBossSanitization", out var portableBoss) &&
                    portableBoss.ValueKind == JsonValueKind.True,
                element.TryGetProperty(
                        "useReplacementDrops", out var replacementDrops) &&
                    replacementDrops.ValueKind == JsonValueKind.True,
                element.TryGetProperty(
                        "preserveBedOfChaosFloor", out var preserveBedFloor) &&
                    preserveBedFloor.ValueKind == JsonValueKind.True,
                element.TryGetProperty("initialTeamType", out var initialTeamType) &&
                    initialTeamType.ValueKind == JsonValueKind.Number
                        ? initialTeamType.GetInt32()
                        : null,
                element.TryGetProperty("linkedDragonGroup", out var dragonGroup) &&
                    dragonGroup.ValueKind == JsonValueKind.String ||
                element.TryGetProperty("linkedEnemyGroup", out var enemyGroup) &&
                    enemyGroup.ValueKind == JsonValueKind.String,
                element.TryGetProperty("makeTangible", out var tangible) &&
                    tangible.ValueKind == JsonValueKind.True,
                element.TryGetProperty("removeSkeletonRevival", out var removeSkeletonRevival) &&
                    removeSkeletonRevival.ValueKind == JsonValueKind.True,
                element.TryGetProperty(
                        "preventInvisibility", out var preventInvisibility) &&
                    preventInvisibility.ValueKind == JsonValueKind.True,
                element.TryGetProperty("scaling", out var scaling) &&
                    scaling.ValueKind == JsonValueKind.String
                        ? scaling.GetString() ?? "vanilla"
                        : "vanilla",
                element.TryGetProperty("nativeHealthFactor", out var nativeHealthFactor) &&
                    nativeHealthFactor.ValueKind == JsonValueKind.Number
                        ? nativeHealthFactor.GetSingle()
                        : null,
                element.TryGetProperty("activationRegionId", out var activation) &&
                    activation.ValueKind == JsonValueKind.Number
                        ? activation.GetInt32()
                        : null,
                element.TryGetProperty(
                        "activationWarpRegionId", out var activationWarp) &&
                    activationWarp.ValueKind == JsonValueKind.Number
                        ? activationWarp.GetInt32()
                        : null,
                element.TryGetProperty("combatRegionId", out var combatRegion) &&
                    combatRegion.ValueKind == JsonValueKind.Number
                        ? combatRegion.GetInt32()
                        : null,
                element.TryGetProperty(
                        "combatPauseFlagId", out var combatPauseFlag) &&
                    combatPauseFlag.ValueKind == JsonValueKind.Number
                        ? combatPauseFlag.GetInt32()
                        : null,
                element.TryGetProperty(
                        "combatReentryFlagId", out var combatReentryFlag) &&
                    combatReentryFlag.ValueKind == JsonValueKind.Number
                        ? combatReentryFlag.GetInt32()
                        : null,
                element.TryGetProperty(
                        "staticBridgeDragon", out var staticBridge) &&
                    staticBridge.ValueKind == JsonValueKind.True,
                element.TryGetProperty("disableEntity", out var disableEntity) &&
                    disableEntity.ValueKind == JsonValueKind.True,
                element.TryGetProperty(
                        "killDisabledEntity", out var killDisabledEntity) &&
                    killDisabledEntity.ValueKind == JsonValueKind.True,
                element.TryGetProperty("syntheticEnemy", out var syntheticEnemy) &&
                    syntheticEnemy.ValueKind == JsonValueKind.True,
                element.TryGetProperty(
                        "portableHydraGroup", out var portableHydraGroup) &&
                    portableHydraGroup.ValueKind == JsonValueKind.True,
                element.TryGetProperty("awardItemLotId", out var awardItemLot) &&
                    awardItemLot.ValueKind == JsonValueKind.Number
                        ? awardItemLot.GetInt32()
                        : null,
                element.TryGetProperty("chestMimic", out var chestMimic) &&
                    chestMimic.ValueKind == JsonValueKind.True))
            .Where(placement =>
                placement.TargetNpcParamId >= 0 && placement.TargetThinkParamId >= 0);
    }
    var regularEnemyPlacements = ReadEnemyPlacements("enemies")
        .Concat(ReadEnemyPlacements("chestMimics"))
        .ToList();
    var bossPlacements = ReadEnemyPlacements("bosses").ToList();
    var slotsById = catalog.EnemySlots.ToDictionary(slot => slot.Id);
    foreach (var placement in regularEnemyPlacements)
    {
        var validSyntheticDragonPart =
            placement.SyntheticEnemy &&
            placement.LinkedEnemyGroup &&
            placement.EntityId >= 0 &&
            placement.SourceSlotId != null &&
            slotsById.TryGetValue(placement.SourceSlotId, out var sourceSlot) &&
            sourceSlot.ModelName == placement.TargetModelName &&
            (placement.TargetModelName == "c3531" ||
             IsLinkedDragonPartModel(placement.TargetModelName));
        var validChestMimic = placement.ChestMimic &&
            placement.SyntheticEnemy &&
            placement.TargetModelName == "c2780" &&
            placement.EntityId >= 0 &&
            placement.SourceSlotId != null &&
            slotsById.TryGetValue(placement.SourceSlotId, out var mimicSource) &&
            mimicSource.ModelName == "c2780" &&
            catalog.Chests.Any(chest => chest.Id == placement.SlotId &&
                chest.EntityId >= 0 &&
                chest.Position != null &&
                chest.Rotation != null &&
                chest.ItemLotId > 0 &&
                chest.ItemLotId == placement.AwardItemLotId &&
                chest.ItemLotId <= 1_900_000);
        var hasTargetSlot = slotsById.TryGetValue(
            placement.SlotId,
            out var targetSlot);
        if ((!hasTargetSlot && !validSyntheticDragonPart && !validChestMimic) ||
            (placement.SyntheticEnemy && !validSyntheticDragonPart && !validChestMimic) ||
            (hasTargetSlot && targetSlot!.TeamType != 0 &&
             !placement.LinkedEnemyGroup) ||
            (hasTargetSlot && targetSlot!.ModelName == "c0000") ||
            (hasTargetSlot &&
             targetSlot!.NpcParamId != placement.SourceNpcParamId) ||
            placement.TargetNpcParamId < 0 ||
            placement.TargetThinkParamId < 0 ||
            (placement.PassiveUntilAttacked &&
             (placement.EntityId < 0 ||
              !placement.BaseThinkParamId.HasValue ||
              placement.BaseThinkParamId.Value < 0)) ||
            (placement.PreserveDestinationPerception &&
             (!placement.BaseThinkParamId.HasValue ||
              !placement.DestinationThinkParamId.HasValue)))
        {
            throw new InvalidDataException(
                $"Protected or obsolete regular-enemy placement: {placement.SlotId}. " +
                "Generate a new package from a fresh catalog.");
        }
    }
    var bossSlotIds = catalog.BossSlots
        .Concat(catalog.EnemySlots.Where(slot =>
            IsBossModel(slot.ModelName) && IsPrimaryBossSlot(slot)))
        .Select(slot => slot.Id)
        .ToHashSet();
    // These are intentional boss destinations that cannot be inferred solely
    // from the model's primary NPC row: Super Smough has distinct phase-two
    // params, and the Bed destination uses the core entity watched by its
    // vanilla victory event.
    bossSlotIds.Add("m15_01_00_00:c2360_0001");
    bossSlotIds.Add("m14_01_00_00:c5401_0000");
    if (bossPlacements.Any(placement => !bossSlotIds.Contains(placement.SlotId)))
        throw new InvalidDataException("A boss placement targets a protected slot.");
    var allEnemyPlacements = regularEnemyPlacements
        .Concat(bossPlacements)
        .DistinctBy(placement => placement.SlotId)
        .ToList();
    var enemyPlacements = allEnemyPlacements
        .GroupBy(placement => placement.MapId)
        .ToList();
    var startingPlacements = new List<StartingPlacement>();
    if (placementsRoot.TryGetProperty("startingClasses", out var startingElement))
    {
        startingPlacements = startingElement
            .EnumerateArray()
            .Select(element =>
            {
                RandomStartingStats? stats = null;
                if (element.TryGetProperty("stats", out var statsElement) &&
                    statsElement.ValueKind == JsonValueKind.Object)
                {
                    stats = new RandomStartingStats(
                        statsElement.GetProperty("baseVit").GetInt32(),
                        statsElement.GetProperty("baseWil").GetInt32(),
                        statsElement.GetProperty("baseEnd").GetInt32(),
                        statsElement.GetProperty("baseStr").GetInt32(),
                        statsElement.GetProperty("baseDex").GetInt32(),
                        statsElement.GetProperty("baseMag").GetInt32(),
                        statsElement.GetProperty("baseFai").GetInt32(),
                        statsElement.GetProperty("baseLuc").GetInt32());
                }
                RandomStartingEquipment? equipment = null;
                if (element.TryGetProperty("equipment", out var equipmentElement) &&
                    equipmentElement.ValueKind == JsonValueKind.Object)
                {
                    int ItemId(string name) =>
                        equipmentElement.GetProperty(name).GetProperty("id").GetInt32();
                    int? OptionalItemId(string name) =>
                        equipmentElement.TryGetProperty(name, out var item) &&
                        item.ValueKind == JsonValueKind.Object
                            ? item.GetProperty("id").GetInt32()
                            : null;
                    equipment = new RandomStartingEquipment(
                        ItemId("pickupWeapon"),
                        ItemId("pickupOffhand"),
                        OptionalItemId("pickupSpecial"),
                        ItemId("helm"),
                        ItemId("armor"),
                        ItemId("gauntlets"),
                        ItemId("legs"),
                        equipmentElement.TryGetProperty(
                                "preserveVanillaArmor", out var preserveArmor) &&
                            preserveArmor.ValueKind == JsonValueKind.True);
                }
                return new StartingPlacement(
                    element.GetProperty("slot").GetString()
                        ?? throw new InvalidDataException("Class placement has no slot."),
                    element.GetProperty("statsFrom").GetString()
                        ?? throw new InvalidDataException("Class placement has no statsFrom."),
                    element.GetProperty("equipmentFrom").GetString()
                        ?? throw new InvalidDataException("Class placement has no equipmentFrom."),
                    element.GetProperty("randomizeStats").GetBoolean(),
                    element.GetProperty("randomizeEquipment").GetBoolean(),
                    stats,
                    equipment);
            })
            .ToList();
    }
    var fashionPlacements = placementsRoot.TryGetProperty(
            "npcFashion", out var fashionElement)
        ? fashionElement.EnumerateArray()
            .Select(element => new FashionPlacement(
                element.GetProperty("charaInitId").GetInt32(),
                element.GetProperty("helm").GetProperty("id").GetInt32(),
                element.GetProperty("armor").GetProperty("id").GetInt32(),
                element.GetProperty("gauntlets").GetProperty("id").GetInt32(),
                element.GetProperty("legs").GetProperty("id").GetInt32()))
            .ToList()
        : new List<FashionPlacement>();
    List<RowPlacement> ReadRowPlacements(string propertyName)
    {
        if (!placementsRoot.TryGetProperty(propertyName, out var element))
            return new List<RowPlacement>();
        return element.EnumerateArray()
            .Where(row => !row.TryGetProperty("targetKind", out _))
            .Select(row => new RowPlacement(
                row.GetProperty("rowId").GetInt32(),
                row.GetProperty("sourceRowId").GetInt32()))
            .ToList();
    }
    var giftPlacements = ReadRowPlacements("gifts");
    var enemyDropPlacements = ReadRowPlacements("enemyDrops");
    var worldItemPlacements = ReadRowPlacements("items");
    var shopPlacements = ReadRowPlacements("shops");
    var itemAssignments = new[] { "items", "gifts", "enemyDrops", "shops" }
        .Where(propertyName => placementsRoot.TryGetProperty(propertyName, out _))
        .SelectMany(propertyName => placementsRoot.GetProperty(propertyName).EnumerateArray())
        .Where(row => row.TryGetProperty("targetKind", out _))
        .Select(row => new ItemAssignment(
            row.GetProperty("targetKind").GetString()
                ?? throw new InvalidDataException("Item assignment has no target kind."),
            row.GetProperty("rowId").GetInt32(),
            row.TryGetProperty("targetSlot", out var slot) &&
                slot.ValueKind == JsonValueKind.Number
                    ? slot.GetInt32()
                    : null,
            row.GetProperty("sourceRowId").GetInt32(),
            row.TryGetProperty("sourceSlot", out var sourceSlot) &&
                sourceSlot.ValueKind == JsonValueKind.Number
                    ? sourceSlot.GetInt32()
                    : null,
            row.TryGetProperty("sourceTargetKind", out var sourceTargetKind) &&
                sourceTargetKind.ValueKind == JsonValueKind.String
                    ? sourceTargetKind.GetString()
                        ?? throw new InvalidDataException(
                            "Item assignment has an invalid source target kind.")
                    : row.GetProperty("targetKind").GetString()
                        ?? throw new InvalidDataException(
                            "Item assignment has no source target kind."),
            row.GetProperty("itemId").GetInt32(),
            row.GetProperty("itemCategory").GetInt32(),
            row.GetProperty("equipType").GetInt32(),
            row.GetProperty("itemQuantity").GetInt32(),
            row.TryGetProperty("shopQuantity", out var shopQuantity) &&
                shopQuantity.ValueKind == JsonValueKind.Number
                    ? shopQuantity.GetInt32()
                    : null))
        .ToList();

    Directory.CreateDirectory(outputDirectory);
    var patchedMaps = new List<PatchedMap>();
    var changedSlots = 0;

    foreach (var mapGroup in enemyPlacements)
    {
        var relativeMapPath = $"map/MapStudio/{mapGroup.Key}.msb";
        var sourceRecord = catalog.SourceFiles.SingleOrDefault(
            source => source.Path.Equals(relativeMapPath, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException($"Map missing from catalog: {mapGroup.Key}");
        var sourcePath = Path.Combine(
            gameDirectory, relativeMapPath.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(sourcePath))
            throw new FileNotFoundException("Source map not found.", sourcePath);

        var sourceHashBefore = HashFile(sourcePath);
        if (!sourceHashBefore.Equals(sourceRecord.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Map {mapGroup.Key} changed after the catalog was extracted. " +
                "Run the scan again.");
        }

        var msb = MSB1.Read(sourcePath);
        var butterflyRecovery = mapGroup.Where(NeedsButterflyRecovery)
            .OrderBy(placement => placement.EntityId).ToArray();
        var butterflyRecoveryBase = FindButterflyRecoveryRegionBase(msb, mapGroup.Key, butterflyRecovery.Length);
        for (var i = 0; i < butterflyRecovery.Length; i++)
        {
            var placement = butterflyRecovery[i];
            var anchor = new System.Numerics.Vector3(
                placement.GroundX!.Value, placement.GroundY!.Value, placement.GroundZ!.Value);
            if (placement.ActivationWarpRegionId.HasValue)
            {
                var destination = msb.Regions.GetEntries().Single(region =>
                    region.EntityID == placement.ActivationWarpRegionId.Value);
                anchor = destination.Position + new System.Numerics.Vector3(0, 3f, 0);
            }
            var floorRegion = butterflyRecoveryBase + i * 2;
            var returnRegion = floorRegion + 1;
            if (msb.Regions.GetEntries().Any(region => region.EntityID == floorRegion || region.EntityID == returnRegion))
                throw new InvalidDataException("Butterfly recovery region ID is already in use.");
            // A broad recovery volume below the encounter catches a fall
            // before the normal kill plane; the return point is the same
            // arena spawn used by the replacement.
            msb.Regions.Add(new MSB1.Region
            {
                Name = $"Randomizer_Butterfly_Fall_{i}", EntityID = floorRegion,
                Shape = new MSB.Shape.Box { Width = 1000f, Height = 8f, Depth = 1000f },
                Position = anchor - new System.Numerics.Vector3(0, 10f, 0),
            });
            msb.Regions.Add(new MSB1.Region
            {
                Name = $"Randomizer_Butterfly_Home_{i}", EntityID = returnRegion,
                Shape = new MSB.Shape.Point(), Position = anchor,
                Rotation = new System.Numerics.Vector3(0, placement.GroundRotationY ?? 0, 0),
            });
        }
        var artoriasButterfly = mapGroup.Any(placement =>
            placement.SlotId == "m12_01_00_00:c4100_0000" &&
            placement.TargetModelName == "c3230");
        if (artoriasButterfly)
        {
            foreach (var id in new[] { 1212980, 1212981 })
                if (msb.Regions.GetEntries().Any(region => region.EntityID == id))
                    throw new InvalidDataException($"Artorias Butterfly region {id} is already in use.");
            // The original Artorias spawn is at the center of the arena.
            // The sphere covers the arena and enough vertical space for flight,
            // but not the out-of-bounds area beyond its walls or floor.
            msb.Regions.Add(new MSB1.Region
            {
                Name = "Randomizer_Artorias_Butterfly_Bounds", EntityID = 1212980,
                Shape = new MSB.Shape.Sphere { Radius = 28f },
                Position = new System.Numerics.Vector3(1059f, -323f, 816f),
            });
            msb.Regions.Add(new MSB1.Region
            {
                Name = "Randomizer_Artorias_Butterfly_Return", EntityID = 1212981,
                Shape = new MSB.Shape.Point(),
                Position = new System.Numerics.Vector3(1059f, -327f, 816f),
                Rotation = new System.Numerics.Vector3(0, 60f, 0),
            });
        }
        var quelaagPinwheel = mapGroup.Any(placement =>
            placement.SlotId == "m14_00_00_00:c5280_0000" &&
            placement.TargetModelName == "c3320");
        if (quelaagPinwheel)
        {
            // Retail entrance warp and Quelaag's authored spawn are known
            // walkable points at opposite ends of the arena.
            foreach (var (id, position, rotation) in new[]
                     {
                         (1402980, new System.Numerics.Vector3(17.2f, -237.14f, 113.51f), 90f),
                         (1402981, new System.Numerics.Vector3(77.26f, -238.83f, 124.99f), -90f),
                     })
            {
                if (msb.Regions.GetEntries().Any(region => region.EntityID == id))
                    throw new InvalidDataException($"Quelaag teleport region {id} is already in use.");
                msb.Regions.Add(new MSB1.Region
                {
                    Name = $"Randomizer_Pinwheel_{id}", EntityID = id,
                    Shape = new MSB.Shape.Point(), Position = position,
                    Rotation = new System.Numerics.Vector3(0, rotation, 0),
                });
            }
        }
        if (mapGroup.Any(placement =>
                placement.SlotId == "m18_01_00_00:c2232_0000" &&
                placement.TargetModelName == "c5320"))
        {
            // Both points are on the upper arena floor, near opposite ends.
            foreach (var (id, z, rotation) in new[]
                     { (1812980, -15.0f, 180.0f), (1812981, -32.0f, 0.0f) })
            {
                if (msb.Regions.GetEntries().Any(region => region.EntityID == id))
                    throw new InvalidDataException($"Asylum teleport region {id} is already in use.");
                msb.Regions.Add(new MSB1.Region
                {
                    Name = $"Randomizer_Gwyndolin_{id}",
                    EntityID = id,
                    Shape = new MSB.Shape.Point(),
                    Position = new System.Numerics.Vector3(3.1f, 197.61f, z),
                    Rotation = new System.Numerics.Vector3(0, rotation, 0),
                });
            }
        }
        foreach (var placement in mapGroup.Where(entry => entry.ChestMimic))
        {
            var chestName = placement.SlotId[(placement.SlotId.IndexOf(':') + 1)..];
            var removed = msb.Parts.Objects.RemoveAll(part => part.Name == chestName);
            var removedTreasures = msb.Events.Treasures.RemoveAll(
                treasure => treasure.TreasurePartName == chestName);
            if (removed != 1 || removedTreasures != 1)
                throw new InvalidDataException(
                    $"Could not safely replace chest {placement.SlotId}.");
        }
        var localEnemyCollisions = msb.Parts.Enemies
            .Cast<MSB1.Part.EnemyBase>()
            .Concat(msb.Parts.DummyEnemies)
            .Where(enemy => !string.IsNullOrWhiteSpace(enemy.CollisionName))
            .ToArray();
        var mapCollisionNames = msb.Parts.Collisions
            .Select(collision => collision.Name)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var placement in mapGroup.Where(entry => entry.SyntheticEnemy))
        {
            if (placement.SourceSlotId == null ||
                !slotsById.TryGetValue(placement.SourceSlotId, out var sourceSlot))
                throw new InvalidDataException(
                    $"Synthetic enemy source is missing: {placement.SlotId}.");
            var sourceRelativePath = $"map/MapStudio/{sourceSlot.MapId}.msb";
            var sourceMapRecord = catalog.SourceFiles.SingleOrDefault(source =>
                source.Path.Equals(
                    sourceRelativePath,
                    StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidDataException(
                    $"Synthetic source map is missing: {sourceSlot.MapId}.");
            var sourceMapPath = ResolveGamePath(gameDirectory, sourceRelativePath);
            AssertHash(
                sourceMapPath,
                sourceMapRecord.Sha256,
                $"Synthetic source map {sourceSlot.MapId} changed after extraction");
            var sourceMsb = MSB1.Read(sourceMapPath);
            var sourceEnemy = sourceMsb.Parts.Enemies
                .Cast<MSB1.Part.EnemyBase>()
                .Concat(sourceMsb.Parts.DummyEnemies)
                .SingleOrDefault(enemy => enemy.Name == sourceSlot.Name)
                ?? throw new InvalidDataException(
                    $"Synthetic source slot was not found: {placement.SourceSlotId}.");
            var clone = sourceEnemy.DeepCopy();
            var separator = placement.SlotId.IndexOf(':');
            clone.Name = separator >= 0
                ? placement.SlotId[(separator + 1)..]
                : placement.SlotId;
            if (placement.ChestMimic && clone is MSB1.Part.EnemyBase mimicClone)
            {
                // A mimic is cloned from another map. Do not carry its patrol
                // node or collision references into the chest's destination;
                // those part names are only valid in the source MSB.
                Array.Clear(mimicClone.MovePointNames);
                var destinationPosition = new System.Numerics.Vector3(
                    placement.GroundX ?? 0,
                    placement.GroundY ?? 0,
                    placement.GroundZ ?? 0);
                var nearbyEnemyCollision = localEnemyCollisions
                    .OrderBy(enemy => System.Numerics.Vector3.DistanceSquared(
                        enemy.Position,
                        destinationPosition))
                    .Select(enemy => enemy.CollisionName)
                    .FirstOrDefault(collisionName =>
                        collisionName != null &&
                        mapCollisionNames.Contains(collisionName));
                mimicClone.CollisionName = nearbyEnemyCollision ??
                    msb.Parts.Collisions
                        .OrderBy(collision =>
                            System.Numerics.Vector3.DistanceSquared(
                                collision.Position,
                                destinationPosition))
                        .FirstOrDefault()?.Name;
            }
            if (clone is MSB1.Part.Enemy enemyClone)
                msb.Parts.Enemies.Add(enemyClone);
            else if (clone is MSB1.Part.DummyEnemy dummyClone)
                msb.Parts.DummyEnemies.Add(dummyClone);
            else
                throw new InvalidDataException(
                    $"Unsupported synthetic enemy type: {sourceEnemy.GetType().Name}.");
        }
        var allMapEnemies = msb.Parts.Enemies
            .Cast<MSB1.Part.EnemyBase>()
            .Concat(msb.Parts.DummyEnemies);
        var enemiesByName = allMapEnemies.ToDictionary(
            enemy => enemy.Name, StringComparer.Ordinal);
        var originalEnemies = allMapEnemies.ToDictionary(
            enemy => enemy.Name,
            SnapshotEnemy,
            StringComparer.Ordinal);
        var mapChanges = 0;
        foreach (var placement in mapGroup)
        {
            var separator = placement.SlotId.IndexOf(':');
            var enemyName = separator >= 0
                ? placement.SlotId[(separator + 1)..]
                : placement.SlotId;
            if (!enemiesByName.TryGetValue(enemyName, out var enemy))
                throw new InvalidDataException($"Slot not found: {placement.SlotId}");

            var targetModelName = string.IsNullOrWhiteSpace(placement.TargetModelName)
                ? enemy.ModelName
                : placement.TargetModelName;
            if (enemy.ModelName == targetModelName &&
                enemy.NPCParamID == placement.EffectiveNpcParamId &&
                enemy.ThinkParamID == placement.TargetThinkParamId &&
                (placement.EntityId < 0 || enemy.EntityID == placement.EntityId) &&
                (string.IsNullOrWhiteSpace(placement.TargetCollisionName) ||
                 enemy.CollisionName == placement.TargetCollisionName) &&
                !placement.GroundX.HasValue &&
                !placement.GroundY.HasValue &&
                !placement.GroundZ.HasValue)
                continue;
            if (!msb.Models.Enemies.Any(model => model.Name == targetModelName))
            {
                msb.Models.Enemies.Add(new MSB1.Model.Enemy
                {
                    Name = targetModelName,
                    SibPath = $@"N:\FRPG\data\Model\chr\{targetModelName}.sib",
                });
            }
            var modelChanged = enemy.ModelName != targetModelName;
            enemy.ModelName = targetModelName;
            enemy.NPCParamID = placement.EffectiveNpcParamId;
            enemy.ThinkParamID = placement.TargetThinkParamId;
            if (placement.EntityId >= 0)
            {
                if (enemy.EntityID >= 0 &&
                    enemy.EntityID != placement.EntityId &&
                    !placement.SyntheticEnemy &&
                    !placement.PortableHydraGroup)
                    throw new InvalidDataException(
                        $"Cannot replace existing entity ID for {placement.SlotId}.");
                enemy.EntityID = placement.EntityId;
            }
            if (!string.IsNullOrWhiteSpace(placement.TargetCollisionName))
                enemy.CollisionName = placement.TargetCollisionName;
            if (placement.GroundX.HasValue ||
                placement.GroundY.HasValue ||
                placement.GroundZ.HasValue)
                enemy.Position = new System.Numerics.Vector3(
                    placement.GroundX ?? enemy.Position.X,
                    placement.GroundY ?? enemy.Position.Y,
                    placement.GroundZ ?? enemy.Position.Z);
            if (placement.GroundRotationY.HasValue)
                enemy.Rotation = new System.Numerics.Vector3(
                    enemy.Rotation.X,
                    placement.GroundRotationY.Value,
                    enemy.Rotation.Z);
            if (modelChanged ||
                placement.GroundX.HasValue ||
                placement.GroundY.HasValue ||
                placement.GroundZ.HasValue)
            {
                // Initial/damage animation IDs belong to the original character
                // model. Retaining them can leave a replacement in a frozen bind
                // pose and prevent its AI from entering combat.
                enemy.InitAnimID = -1;
                enemy.DamageAnimID = -1;
            }
            mapChanges++;
        }

        if (mapChanges == 0)
            continue;

        // Replacements can leave the original character declarations unused.
        // Keeping both the old and new declarations makes the Remaster stream
        // resources for models that no part references and can eventually
        // corrupt the spatial/physics update when a dense map is loaded.
        var usedEnemyModels = msb.Parts.Enemies
            .Cast<MSB1.Part.EnemyBase>()
            .Concat(msb.Parts.DummyEnemies)
            .Select(enemy => enemy.ModelName)
            .ToHashSet(StringComparer.Ordinal);
        msb.Models.Enemies.RemoveAll(
            model => !usedEnemyModels.Contains(model.Name));
        var declaredEnemyModels = msb.Models.Enemies
            .Select(model => model.Name)
            .ToHashSet(StringComparer.Ordinal);

        var outputPath = Path.Combine(
            outputDirectory, "mod", "map", "MapStudio", $"{mapGroup.Key}.msb");
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        msb.Write(outputPath);
        var verification = MSB1.Read(outputPath);
        for (var i = 0; i < butterflyRecovery.Length; i++)
        {
            var floor = verification.Regions.GetEntries().SingleOrDefault(region => region.EntityID == butterflyRecoveryBase + i * 2);
            var home = verification.Regions.GetEntries().SingleOrDefault(region => region.EntityID == butterflyRecoveryBase + i * 2 + 1);
            if (floor?.Shape is not MSB.Shape.Box || home?.Shape is not MSB.Shape.Point)
                throw new InvalidDataException("Butterfly fall recovery regions did not persist.");
        }
        if (artoriasButterfly)
        {
            var bounds = verification.Regions.GetEntries().SingleOrDefault(region => region.EntityID == 1212980);
            var home = verification.Regions.GetEntries().SingleOrDefault(region => region.EntityID == 1212981);
            if (bounds?.Shape is not MSB.Shape.Sphere sphere || sphere.Radius != 28f ||
                bounds.Position != new System.Numerics.Vector3(1059f, -323f, 816f) ||
                home?.Shape is not MSB.Shape.Point ||
                home.Position != new System.Numerics.Vector3(1059f, -327f, 816f))
                throw new InvalidDataException("Artorias Butterfly containment regions did not persist.");
        }
        if (quelaagPinwheel && new[] { 1402980, 1402981 }.Any(id =>
                !verification.Regions.GetEntries().Any(region => region.EntityID == id)))
            throw new InvalidDataException("Quelaag Pinwheel teleport regions did not persist.");
        if (mapGroup.Any(placement =>
                placement.SlotId == "m18_01_00_00:c2232_0000" &&
                placement.TargetModelName == "c5320"))
        {
            foreach (var (id, z) in new[] { (1812980, -15.0f), (1812981, -32.0f) })
            {
                var region = verification.Regions.GetEntries().SingleOrDefault(value => value.EntityID == id);
                if (region == null || region.Position.X != 3.1f ||
                    region.Position.Y != 197.61f || region.Position.Z != z)
                    throw new InvalidDataException($"Gwyndolin teleport region {id} did not persist.");
            }
        }
        if (verification.Parts.Enemies.Count != msb.Parts.Enemies.Count ||
            verification.Parts.DummyEnemies.Count != msb.Parts.DummyEnemies.Count)
            throw new InvalidDataException($"Invalid round-trip for map {mapGroup.Key}.");
        var verifiedEnemies = verification.Parts.Enemies
            .Cast<MSB1.Part.EnemyBase>()
            .Concat(verification.Parts.DummyEnemies)
            .ToDictionary(
            enemy => enemy.Name, StringComparer.Ordinal);
        var verifiedModelNames = verification.Models.Enemies
            .Select(model => model.Name)
            .ToHashSet(StringComparer.Ordinal);
        if (!declaredEnemyModels.SetEquals(verifiedModelNames))
            throw new InvalidDataException(
                $"Enemy model declaration pruning did not persist: {mapGroup.Key}.");
        var placementsByName = mapGroup.ToDictionary(
            placement =>
            {
                var separator = placement.SlotId.IndexOf(':');
                return separator >= 0
                    ? placement.SlotId[(separator + 1)..]
                    : placement.SlotId;
            },
            StringComparer.Ordinal);
        var placedNames = mapGroup
            .Select(placement =>
            {
                var separator = placement.SlotId.IndexOf(':');
                return separator >= 0
                    ? placement.SlotId[(separator + 1)..]
                    : placement.SlotId;
            })
            .ToHashSet(StringComparer.Ordinal);
        foreach (var (name, original) in originalEnemies)
        {
            var verified = verifiedEnemies[name];
            placementsByName.TryGetValue(name, out var placement);
            AssertSpawnUnchanged(
                original,
                verified,
                mapGroup.Key,
                placement?.GroundX,
                placement?.GroundY,
                placement?.GroundZ,
                placement?.GroundRotationY,
                placement?.TargetCollisionName,
                placement?.EntityId >= 0
                    ? placement.EntityId
                    : null);
            if (!placedNames.Contains(name) &&
                SnapshotEnemy(verified) != original)
            {
                throw new InvalidDataException(
                    $"Unselected enemy or NPC changed in {mapGroup.Key}: {name}.");
            }
        }
        foreach (var placement in mapGroup)
        {
            var separator = placement.SlotId.IndexOf(':');
            var enemyName = separator >= 0
                ? placement.SlotId[(separator + 1)..]
                : placement.SlotId;
            var verifiedEnemy = verifiedEnemies[enemyName];
            var expectedModel = string.IsNullOrWhiteSpace(placement.TargetModelName)
                ? enemiesByName[enemyName].ModelName
                : placement.TargetModelName;
            if (!verification.Models.Enemies.Any(model => model.Name == expectedModel))
                throw new InvalidDataException(
                    $"Enemy model declaration did not persist: {expectedModel} in {mapGroup.Key}.");
            if (verifiedEnemy.ModelName != expectedModel ||
                verifiedEnemy.NPCParamID != placement.EffectiveNpcParamId ||
                verifiedEnemy.ThinkParamID != placement.TargetThinkParamId ||
                (placement.EntityId >= 0 &&
                 verifiedEnemy.EntityID != placement.EntityId) ||
                (placement.GroundX.HasValue &&
                 verifiedEnemy.Position.X != placement.GroundX.Value) ||
                (placement.GroundY.HasValue &&
                 verifiedEnemy.Position.Y != placement.GroundY.Value) ||
                (placement.GroundZ.HasValue &&
                 verifiedEnemy.Position.Z != placement.GroundZ.Value) ||
                (placement.GroundRotationY.HasValue &&
                 verifiedEnemy.Rotation.Y != placement.GroundRotationY.Value) ||
                (!string.IsNullOrWhiteSpace(placement.TargetCollisionName) &&
                 verifiedEnemy.CollisionName != placement.TargetCollisionName))
                throw new InvalidDataException(
                    $"Enemy placement did not persist: {placement.SlotId}.");
            var original = originalEnemies[enemyName];
            if (expectedModel != original.ModelName &&
                (verifiedEnemy.InitAnimID != -1 || verifiedEnemy.DamageAnimID != -1))
            {
                throw new InvalidDataException(
                    $"Model-specific animations were not cleared: {placement.SlotId}.");
            }
        }
        if (!HashFile(sourcePath).Equals(sourceHashBefore, StringComparison.OrdinalIgnoreCase))
            throw new IOException($"Source file changed during patching: {mapGroup.Key}");

        changedSlots += mapChanges;
        patchedMaps.Add(new PatchedMap(
            mapGroup.Key,
            relativeMapPath,
            Path.GetRelativePath(outputDirectory, outputPath).Replace('\\', '/'),
            mapChanges,
            sourceHashBefore,
            HashFile(outputPath)));
    }

    var patchedLuaBundles = PatchLuaAiBundles(
        gameDirectory, outputDirectory, catalog, allEnemyPlacements);

    var patchedGameParamResult =
        allEnemyPlacements.Any(placement => placement.ScaledNpcParamId.HasValue) ||
        allEnemyPlacements.Any(placement => placement.BaseThinkParamId.HasValue) ||
        startingPlacements.Count > 0 ||
        fashionPlacements.Count > 0 ||
        giftPlacements.Count > 0 ||
        enemyDropPlacements.Count > 0 ||
        worldItemPlacements.Count > 0 ||
        shopPlacements.Count > 0 ||
        itemAssignments.Count > 0 ||
        removeEquipmentRequirements ||
        infiniteSpells ||
        guaranteedEnemyDrops ||
        progressiveScaling
        ? PatchGameParam(
            gameDirectory,
            outputDirectory,
            catalog,
            allEnemyPlacements,
            startingPlacements,
            fashionPlacements,
            giftPlacements,
            enemyDropPlacements,
            worldItemPlacements,
            shopPlacements,
            itemAssignments,
            removeEquipmentRequirements,
            infiniteSpells,
            guaranteedEnemyDrops,
            progressiveScaling)
        : null;
    var patchedGameParam = patchedGameParamResult?.File;

    var patchedEvents = PatchBossNames(
        gameDirectory,
        outputDirectory,
        catalog,
        allEnemyPlacements,
        patchedGameParamResult?.RecoveryFlagRemaps ?? new Dictionary<int, int>());
    if (progressiveScaling)
    {
        var progressiveEvents = PatchProgressiveScalingEvents(
            gameDirectory,
            outputDirectory,
            catalog);
        patchedEvents = patchedEvents
            .Where(existing => !progressiveEvents.Any(progressive =>
                progressive.Output.Equals(
                    existing.Output, StringComparison.OrdinalIgnoreCase)))
            .Concat(progressiveEvents)
            .ToList();
    }

    // Enemy effects are normally spread across map-local SFX bundles. An enemy
    // moved to another map can otherwise attack correctly while its projectile
    // or elemental effect is invisible (for example, the Demonic Statue fire).
    // Make the transferable enemy effects globally available to this package.
    var patchedFfxBundle = allEnemyPlacements.Count > 0
        ? PatchEnemyEffects(gameDirectory, outputDirectory)
        : null;

    var report = new PatchReport(
        2,
        DateTimeOffset.UtcNow,
        outputDirectory,
        changedSlots,
        patchedMaps,
        patchedLuaBundles,
        patchedEvents,
        patchedFfxBundle,
        patchedGameParam);
    File.WriteAllText(
        Path.Combine(outputDirectory, "patch-manifest.json"),
        JsonSerializer.Serialize(report, jsonOptions) + Environment.NewLine);
    return report;
}

static PatchedFile PatchEnemyEffects(string gameDirectory, string outputDirectory)
{
    const string commonRelative = "sfx/FRPG_SfxBnd_CommonEffects.ffxbnd.dcx";
    var mapBundles = new[]
    {
        "m10", "m10_00", "m10_01", "m10_02", "m11", "m12", "m12_00",
        "m12_01", "m13", "m13_00", "m13_01", "m13_02", "m14", "m14_00",
        "m14_01", "m15", "m15_00", "m15_01", "m16", "m17", "m18",
        "m18_00", "m18_01",
    };
    var effectName = new Regex(@"f00([1-9][0-9]{4})\.ffx$", RegexOptions.IgnoreCase);
    var resourceName = new Regex(@"s([1-9][0-9]{4})\.(flver|tpf)$", RegexOptions.IgnoreCase);

    static BinderFile CopyFile(BinderFile file, int id) => new(
        file.Flags,
        id,
        file.Name,
        file.Bytes.ToArray())
    {
        CompressionType = file.CompressionType,
    };

    bool IsEnemyEffect(BinderFile file)
    {
        var name = Path.GetFileName(file.Name);
        var effectMatch = effectName.Match(name);
        if (effectMatch.Success)
            return int.Parse(effectMatch.Groups[1].Value) < 20_001;
        var resourceMatch = resourceName.Match(name);
        return resourceMatch.Success &&
            int.Parse(resourceMatch.Groups[1].Value) < 20_001;
    }

    var sourcePath = ResolveGamePath(gameDirectory, commonRelative);
    if (!File.Exists(sourcePath))
        throw new FileNotFoundException("Common enemy-effect bundle was not found.", sourcePath);
    var sourceHash = HashFile(sourcePath);
    var binder = BND3.Read(sourcePath);
    var existingNames = binder.Files
        .Select(file => file.Name)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);
    var nextIds = new Dictionary<int, int>
    {
        [0] = binder.Files.Where(file => file.ID < 100_000)
            .Select(file => file.ID).DefaultIfEmpty(0).Max(),
        [1] = binder.Files.Where(file => file.ID is >= 100_000 and < 200_000)
            .Select(file => file.ID).DefaultIfEmpty(100_000).Max(),
        [2] = binder.Files.Where(file => file.ID >= 200_000)
            .Select(file => file.ID).DefaultIfEmpty(200_000).Max(),
    };
    var additions = new List<BinderFile>();
    foreach (var mapId in mapBundles)
    {
        var relative = $"sfx/FRPG_SfxBnd_{mapId}.ffxbnd.dcx";
        var mapPath = ResolveGamePath(gameDirectory, relative);
        if (!File.Exists(mapPath))
            throw new FileNotFoundException("Map enemy-effect bundle was not found.", mapPath);
        var mapHash = HashFile(mapPath);
        foreach (var file in BND3.Read(mapPath).Files.Where(IsEnemyEffect))
        {
            if (!existingNames.Add(file.Name))
                continue;
            var group = file.ID < 100_000 ? 0 : file.ID < 200_000 ? 1 : 2;
            additions.Add(CopyFile(file, ++nextIds[group]));
        }
        if (!HashFile(mapPath).Equals(mapHash, StringComparison.OrdinalIgnoreCase))
            throw new IOException($"Source effect bundle changed during patching: {relative}");
    }

    if (additions.Count == 0)
        throw new InvalidDataException("No transferable enemy effects were found.");
    // The engine expects effect, texture, and model entries grouped by ID range.
    binder.Files.AddRange(additions.OrderBy(file => file.ID));
    var outputRelative = $"mod/{commonRelative}";
    var outputPath = ResolvePackagePath(outputDirectory, outputRelative);
    Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
    binder.Write(outputPath);

    var verification = BND3.Read(outputPath);
    var verifiedNames = verification.Files
        .Select(file => file.Name)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);
    if (!additions.Select(file => file.Name).All(verifiedNames.Contains))
        throw new InvalidDataException("Enemy effects did not persist in CommonEffects.");
    if (!HashFile(sourcePath).Equals(sourceHash, StringComparison.OrdinalIgnoreCase))
        throw new IOException("Source CommonEffects bundle changed during patching.");
    return new PatchedFile(
        commonRelative,
        outputRelative,
        sourceHash,
        HashFile(outputPath));
}

static List<PatchedFile> PatchLuaAiBundles(
    string gameDirectory,
    string outputDirectory,
    GameCatalog catalog,
    List<PatchPlacement> placements)
{
    const int luaGnlId = 1_000_000;
    const int luaInfoId = 1_000_001;
    var bundleRecords = catalog.SourceFiles
        .Where(source =>
            source.Path.StartsWith("script/m1", StringComparison.OrdinalIgnoreCase) &&
            source.Path.EndsWith(".luabnd.dcx", StringComparison.OrdinalIgnoreCase))
        .OrderBy(source => source.Path, StringComparer.OrdinalIgnoreCase)
        .ToList();
    var commonRecord = catalog.SourceFiles.SingleOrDefault(source =>
        source.Path.Equals(
            "script/aiCommon.luabnd.dcx",
            StringComparison.OrdinalIgnoreCase))
        ?? throw new InvalidDataException("aiCommon is missing from the catalog.");

    BND3 ReadBundle(SourceFile source)
    {
        var sourcePath = ResolveGamePath(gameDirectory, source.Path);
        AssertHash(sourcePath, source.Sha256, $"{source.Path} changed after extraction");
        return BND3.Read(sourcePath);
    }

    static LUAINFO ReadInfo(BND3 binder, string name)
    {
        var file = binder.Files.SingleOrDefault(entry => entry.ID == luaInfoId)
            ?? throw new InvalidDataException($"LUAINFO is missing from {name}.");
        return LUAINFO.Read(file.Bytes);
    }

    static LUAGNL ReadGlobals(BND3 binder, string name)
    {
        var file = binder.Files.SingleOrDefault(entry => entry.ID == luaGnlId)
            ?? throw new InvalidDataException($"LUAGNL is missing from {name}.");
        return LUAGNL.Read(file.Bytes);
    }

    var commonGoals = ReadInfo(
            ReadBundle(commonRecord),
            commonRecord.Path)
        .Goals.Select(goal => goal.ID)
        .ToHashSet();
    var sourceBundles = bundleRecords
        .Select(record =>
        {
            var binder = ReadBundle(record);
            return new LuaBundleSource(
                record,
                binder,
                ReadInfo(binder, record.Path),
                ReadGlobals(binder, record.Path));
        })
        .ToList();
    var transferableGoalIds = sourceBundles
        .SelectMany(bundle => bundle.Info.Goals)
        .Select(goal => goal.ID)
        .Concat(commonGoals)
        .ToHashSet();
    var results = new List<PatchedFile>();
    foreach (var mapGroup in placements
                 .GroupBy(placement => NormalizeSharedMapId(placement.MapId))
                 .OrderBy(group => group.Key, StringComparer.Ordinal))
    {
        var targetRelative = $"script/{mapGroup.Key}.luabnd.dcx";
        var targetSource = bundleRecords.SingleOrDefault(record =>
            record.Path.Equals(
                targetRelative,
                StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException(
                $"AI bundle missing from catalog: {targetRelative}");
        var targetPath = ResolveGamePath(gameDirectory, targetRelative);
        AssertHash(
            targetPath,
            targetSource.Sha256,
            $"{targetRelative} changed after extraction");
        var targetBinder = BND3.Read(targetPath);
        var targetInfoFile = targetBinder.Files.Single(file => file.ID == luaInfoId);
        var targetGnlFile = targetBinder.Files.Single(file => file.ID == luaGnlId);
        var targetInfo = LUAINFO.Read(targetInfoFile.Bytes);
        var targetGlobals = LUAGNL.Read(targetGnlFile.Bytes);
        static string GoalKey(LUAINFO.Goal goal) =>
            $"{goal.ID}\0{goal.Name}\0{goal.BattleInterrupt}\0" +
            $"{goal.LogicInterrupt}\0{goal.LogicInterruptName}";
        static bool ContainsAscii(byte[] bytes, string value)
        {
            var needle = Encoding.ASCII.GetBytes(value);
            if (needle.Length == 0 || needle.Length > bytes.Length)
                return false;
            for (var offset = 0; offset <= bytes.Length - needle.Length; offset++)
            {
                if (bytes.AsSpan(offset, needle.Length).SequenceEqual(needle))
                    return true;
            }
            return false;
        }

        var existingGoalIds = targetInfo.Goals
            .Select(goal => goal.ID)
            .ToHashSet();
        var existingGoalKeys = targetInfo.Goals
            .Select(GoalKey)
            .ToHashSet(StringComparer.Ordinal);
        var requiredGoalIds = mapGroup
            .Select(placement => placement.TargetBattleGoalId)
            .Distinct()
            .Order()
            .ToList();
        var missingGoalIds = requiredGoalIds
            .Where(id =>
                !existingGoalIds.Contains(id) &&
                !commonGoals.Contains(id) &&
                transferableGoalIds.Contains(id))
            .ToList();
        if (missingGoalIds.Count == 0)
            continue;

        var requiredEntries = new List<LuaAiEntry>();
        foreach (var goalId in missingGoalIds)
        {
            var source = sourceBundles.FirstOrDefault(bundle =>
                    bundle.Info.Goals.Any(goal =>
                        goal.ID == goalId && goal.BattleInterrupt))
                ?? sourceBundles.FirstOrDefault(bundle =>
                    bundle.Info.Goals.Any(goal => goal.ID == goalId));
            if (source == null)
            {
                throw new InvalidDataException(
                    $"No Lua AI goal {goalId} was found for {mapGroup.Key}. " +
                    "This replacement is not safe.");
            }
            var scriptPrefix = $"{goalId:D6}_";
            var goals = source.Info.Goals
                .Where(goal => goal.ID == goalId)
                .ToList();
            var logicScriptNames = goals
                .Select(goal => goal.LogicInterruptName)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => Path.GetFileName(name!))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var scripts = source.Binder.Files
                .Where(file =>
                    file.ID != luaGnlId &&
                    file.ID != luaInfoId &&
                    (Path.GetFileName(file.Name).StartsWith(
                         scriptPrefix,
                         StringComparison.OrdinalIgnoreCase) ||
                     logicScriptNames.Contains(Path.GetFileName(file.Name))))
                .ToList();
            if (scripts.Count == 0)
            {
                throw new InvalidDataException(
                    $"No Lua AI script for goal {goalId} was found in " +
                    $"{source.Record.Path}.");
            }
            var globals = source.Globals.Globals
                .Where(value => scripts.Any(script =>
                    ContainsAscii(script.Bytes, value)))
                .ToList();
            requiredEntries.Add(new LuaAiEntry(
                scripts,
                goals,
                globals));
        }

        var existingScriptNames = targetBinder.Files
            .Where(file => file.ID != luaGnlId && file.ID != luaInfoId)
            .Select(file => Path.GetFileName(file.Name))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var existingGlobals = targetGlobals.Globals
            .ToHashSet(StringComparer.Ordinal);
        var nextFileId = targetBinder.Files
            .Where(file => file.ID < luaGnlId)
            .Select(file => file.ID)
            .DefaultIfEmpty(0)
            .Max();
        var metadataIndex = targetBinder.Files.FindIndex(file =>
            file.ID is luaGnlId or luaInfoId);
        if (metadataIndex < 0)
            metadataIndex = targetBinder.Files.Count;

        var expectedScriptNames = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);
        var expectedGoalKeys = new HashSet<string>(StringComparer.Ordinal);
        var expectedGlobals = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in requiredEntries)
        {
            foreach (var file in entry.Scripts)
            {
                var scriptName = Path.GetFileName(file.Name);
                expectedScriptNames.Add(scriptName);
                if (!existingScriptNames.Add(scriptName))
                    continue;
                var copy = new BinderFile(
                    file.Flags,
                    ++nextFileId,
                    file.Name,
                    file.Bytes.ToArray())
                {
                    CompressionType = file.CompressionType,
                };
                targetBinder.Files.Insert(metadataIndex++, copy);
            }
            foreach (var value in entry.Globals)
                expectedGlobals.Add(value);
            var newGlobals = entry.Globals
                .Where(value => existingGlobals.Add(value))
                .ToList();
            targetGlobals.Globals.InsertRange(0, newGlobals);
            foreach (var goal in entry.Goals)
            {
                var goalKey = GoalKey(goal);
                expectedGoalKeys.Add(goalKey);
                if (!existingGoalKeys.Add(goalKey))
                    continue;
                existingGoalIds.Add(goal.ID);
                targetInfo.Goals.Insert(
                    0,
                    new LUAINFO.Goal(
                        goal.ID,
                        goal.Name,
                        goal.BattleInterrupt,
                        goal.LogicInterrupt,
                        goal.LogicInterruptName ?? ""));
            }
        }

        targetGnlFile.Bytes = targetGlobals.Write();
        targetInfoFile.Bytes = targetInfo.Write();
        var outputRelative = $"mod/{targetRelative}";
        var outputPath = ResolvePackagePath(outputDirectory, outputRelative);
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        targetBinder.Write(outputPath);

        var verification = BND3.Read(outputPath);
        var verifiedGoals = ReadInfo(verification, outputRelative)
            .Goals;
        var verifiedGoalIds = verifiedGoals
            .Select(goal => goal.ID)
            .ToHashSet();
        var verifiedGoalKeys = verifiedGoals
            .Select(GoalKey)
            .ToHashSet(StringComparer.Ordinal);
        var unavailable = requiredGoalIds
            .Where(id =>
                transferableGoalIds.Contains(id) &&
                !verifiedGoalIds.Contains(id) &&
                !commonGoals.Contains(id))
            .ToList();
        if (unavailable.Count > 0)
        {
            throw new InvalidDataException(
                $"Lua AI goals did not persist for {mapGroup.Key}: " +
                string.Join(", ", unavailable));
        }
        var verifiedScripts = verification.Files
            .Where(file => file.ID != luaGnlId && file.ID != luaInfoId)
            .Select(file => Path.GetFileName(file.Name))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!existingScriptNames.IsSubsetOf(verifiedScripts))
            throw new InvalidDataException(
                $"Lua AI scripts did not persist for {mapGroup.Key}.");
        if (!expectedScriptNames.IsSubsetOf(verifiedScripts) ||
            !expectedGoalKeys.IsSubsetOf(verifiedGoalKeys))
        {
            throw new InvalidDataException(
                $"Required Lua AI entries did not persist for {mapGroup.Key}.");
        }
        var verifiedGlobals = ReadGlobals(verification, outputRelative)
            .Globals.ToHashSet(StringComparer.Ordinal);
        if (!expectedGlobals.IsSubsetOf(verifiedGlobals))
            throw new InvalidDataException(
                $"Required Lua AI globals did not persist for {mapGroup.Key}.");
        AssertHash(
            targetPath,
            targetSource.Sha256,
            $"Source AI bundle changed during patching: {mapGroup.Key}");
        results.Add(new PatchedFile(
            targetRelative,
            outputRelative,
            targetSource.Sha256,
            HashFile(outputPath)));
    }
    return results;
}

static void InsertEventInstruction(
    EMEVD.Event entry,
    int index,
    EMEVD.Instruction instruction)
{
    // The O&S transition branches over the complete first phase-two path.
    // Keep its relative target stable when inserting a wake-up instruction.
    if (entry.ID == 11515396)
    {
        for (var position = 0; position < index; position++)
        {
            var branch = entry.Instructions[position];
            if (branch.Bank != 1000 || branch.ID != 7 || branch.ArgData.Length < 1)
                continue;
            var destination = position + 1 + branch.ArgData[0];
            if (index <= destination)
                branch.ArgData[0] = checked((byte)(branch.ArgData[0] + 1));
        }
    }
    foreach (var parameter in entry.Parameters.Where(parameter =>
                 parameter.InstructionIndex >= index))
        parameter.InstructionIndex++;
    entry.Instructions.Insert(index, instruction);
}

static int FindFreeCustomEventRange(
    EMEVD emevd,
    int preferredEventId,
    int count)
{
    if (count <= 0)
        return preferredEventId;
    var usedEventIds = emevd.Events
        .Select(entry => entry.ID)
        .ToHashSet();
    var candidate = preferredEventId;
    while (Enumerable.Range(0, count).Any(offset =>
               usedEventIds.Contains((long)candidate + offset)))
    {
        candidate = checked(candidate + 1);
    }
    return candidate;
}

static void RemoveEventInstruction(
    EMEVD.Event entry,
    int index,
    bool removeInstructionParameters = false)
{
    var attachedParameters = entry.Parameters
        .Where(parameter => parameter.InstructionIndex == index)
        .ToList();
    if (attachedParameters.Count > 0 && !removeInstructionParameters)
    {
        throw new InvalidDataException(
            $"Cannot remove parameterized instruction {index} from event {entry.ID}.");
    }
    foreach (var parameter in attachedParameters)
        entry.Parameters.Remove(parameter);
    foreach (var parameter in entry.Parameters.Where(parameter =>
                 parameter.InstructionIndex > index))
        parameter.InstructionIndex--;
    entry.Instructions.RemoveAt(index);
}

static EMEVD.Instruction IfAttackedInstruction(
    int conditionGroup,
    int attackedEntity,
    int attacker)
{
    var args = new byte[12];
    args[0] = unchecked((byte)(sbyte)conditionGroup);
    BitConverter.GetBytes(attackedEntity).CopyTo(args, 4);
    BitConverter.GetBytes(attacker).CopyTo(args, 8);
    return new EMEVD.Instruction(4, 1, args);
}

static EMEVD.Instruction IfDeadInstruction(
    int conditionGroup,
    int entityId)
{
    var args = new byte[12];
    args[0] = unchecked((byte)(sbyte)conditionGroup);
    BitConverter.GetBytes(entityId).CopyTo(args, 4);
    args[8] = 1;
    return new EMEVD.Instruction(4, 0, args);
}

static EMEVD.Instruction IfAliveInstruction(
    int conditionGroup,
    int entityId)
{
    var args = new byte[12];
    args[0] = unchecked((byte)(sbyte)conditionGroup);
    BitConverter.GetBytes(entityId).CopyTo(args, 4);
    args[8] = 0;
    return new EMEVD.Instruction(4, 0, args);
}

static EMEVD.Instruction IfWithinDistanceInstruction(
    int conditionGroup, int entityId, int otherEntityId, float distance)
{
    var args = new byte[16];
    args[0] = unchecked((byte)(sbyte)conditionGroup);
    args[1] = 1;
    BitConverter.GetBytes(entityId).CopyTo(args, 4);
    BitConverter.GetBytes(otherEntityId).CopyTo(args, 8);
    BitConverter.GetBytes(distance).CopyTo(args, 12);
    return new EMEVD.Instruction(3, 3, args);
}

static EMEVD.Instruction IfBackreadEnabledInstruction(int entityId)
{
    var args = new byte[12];
    BitConverter.GetBytes(entityId).CopyTo(args, 4);
    args[8] = 1;
    return new EMEVD.Instruction(4, 7, args);
}

static EMEVD.Instruction IfCharacterInsideRegionInstruction(
    int conditionGroup,
    int regionId)
{
    var args = new byte[12];
    args[0] = unchecked((byte)(sbyte)conditionGroup);
    args[1] = 1;
    BitConverter.GetBytes(10_000).CopyTo(args, 4);
    BitConverter.GetBytes(regionId).CopyTo(args, 8);
    return new EMEVD.Instruction(3, 2, args);
}

static EMEVD.Instruction IfCharacterHasSpecialEffectInstruction(
    int conditionGroup,
    int entityId,
    int specialEffectId)
{
    var args = new byte[16];
    args[0] = unchecked((byte)(sbyte)conditionGroup);
    BitConverter.GetBytes(entityId).CopyTo(args, 4);
    BitConverter.GetBytes(specialEffectId).CopyTo(args, 8);
    args[12] = 1;
    return new EMEVD.Instruction(4, 5, args);
}

static EMEVD.Instruction IfEventFlagEnabledInstruction(
    int conditionGroup,
    int flagId)
{
    var args = new byte[8];
    args[0] = unchecked((byte)(sbyte)conditionGroup);
    args[1] = 1;
    BitConverter.GetBytes(flagId).CopyTo(args, 4);
    return new EMEVD.Instruction(3, 0, args);
}

static EMEVD.Instruction IfConditionGroupInstruction(
    int resultConditionGroup,
    int desiredState,
    int targetConditionGroup) =>
    new(0, 0, new object[]
    {
        resultConditionGroup, desiredState, targetConditionGroup,
    });

static EMEVD.Instruction IfPlayerHasGoodsInstruction(
    int conditionGroup,
    int itemId)
{
    var args = new byte[12];
    args[0] = unchecked((byte)(sbyte)conditionGroup);
    args[1] = 3;
    BitConverter.GetBytes(itemId).CopyTo(args, 4);
    args[8] = 1;
    return new EMEVD.Instruction(3, 4, args);
}

static EMEVD.Instruction ForceAnimationInstruction(
    int entityId,
    int animationId,
    bool waitForCompletion)
{
    var args = new byte[12];
    BitConverter.GetBytes(entityId).CopyTo(args, 0);
    BitConverter.GetBytes(animationId).CopyTo(args, 4);
    args[8] = 0;
    args[9] = waitForCompletion ? (byte)1 : (byte)0;
    args[10] = 0;
    return new EMEVD.Instruction(2003, 18, args);
}

static EMEVD.Instruction ClearSpecialStandbyInstruction(int entityId) =>
    new(
        2004,
        9,
        new object[] { entityId, -1, -1, -1, -1, -1 });

static EMEVD.Instruction SetBackreadInstruction(int entityId, bool enabled) =>
    new(
        2004,
        29,
        // Dark Souls uses a reversed Boolean here: 0 loads backread and 1
        // removes it.
        new object[] { entityId, enabled ? 0 : 1 });

static EMEVD.Instruction SetAnimationsInstruction(int entityId, bool enabled) =>
    new(
        2004,
        39,
        new object[] { entityId, enabled ? 1 : 0 });

static bool IsClearSpecialStandbyInstruction(EMEVD.Instruction instruction) =>
    instruction.Bank == 2004 &&
    instruction.ID == 9 &&
    instruction.ArgData.Length >= 24 &&
    Enumerable.Range(1, 5).All(index =>
        BitConverter.ToInt32(instruction.ArgData, index * 4) == -1);

static bool IsModelSpecificEnemyInstruction(EMEVD.Instruction instruction)
{
    return
        (instruction.Bank == 2003 && instruction.ID == 18) ||
        (instruction.Bank == 2004 && instruction.ID is 8 or 9 or 17 or 21 or 41);
}

static bool IsPortableBossSpecificInstruction(EMEVD.Instruction instruction)
{
    return IsModelSpecificEnemyInstruction(instruction) ||
        // SetCharacterImmortality (2004[12]) and SetCharacterInvincibility
        // (2004[15]) can leave a replacement boss unable to die or take damage
        // when the destination encounter uses a special protection mechanic,
        // as Seath does with the Primordial Crystal.
        (instruction.Bank == 2004 &&
         instruction.ID is 10 or 12 or 13 or 14 or 15 or 18 or 19 or 22 or
             27 or 28 or 29 or 30 or 31 or 32 or 35 or 36 or 40 or 42);
}

static bool IsOrnsteinSmoughPhaseProtectionInstruction(
    string mapId,
    EMEVD.Instruction instruction) =>
    mapId == "m15_01_00_00" &&
    instruction.Bank == 2004 &&
    instruction.ID == 12 &&
    instruction.ArgData.Length >= 8 &&
    // Keep the phase transition's explicit release of immortality. Applying
    // immortality to a replacement can strand it at zero HP indefinitely.
    BitConverter.ToInt32(instruction.ArgData, 4) == 0 &&
    BitConverter.ToInt32(instruction.ArgData, 0) is 1510650 or 1510800 or 1510810;

static bool IsStaticEnemyLifecycleInstruction(EMEVD.Instruction instruction)
{
    return
        (instruction.Bank == 2003 && instruction.ID == 18) ||
        (instruction.Bank == 2004 &&
         instruction.ID is 1 or 5 or 8 or 9 or 10 or 12 or 13 or 15 or 17 or
             21 or 26 or 27 or 29 or 31 or 35 or 36 or 40 or 41 or 42);
}

static List<PatchedFile> PatchBossNames(
    string gameDirectory,
    string outputDirectory,
    GameCatalog catalog,
    List<PatchPlacement> allEnemyPlacements,
    IReadOnlyDictionary<int, int> recoveryFlagRemaps)
{
    var results = new List<PatchedFile>();
    // Secondary bodies such as the second Bell Gargoyle live in the regular
    // placement list even though their vanilla event still creates a boss bar.
    var namedBossPlacements = allEnemyPlacements
        .Where(placement =>
            placement.EntityId >= 0 &&
            GetBossNameId(placement.TargetModelName).HasValue)
        .ToList();
    var lordClaimFlags = new Dictionary<int, int>();
    if (namedBossPlacements.Any(placement => placement.SlotId is
        "m13_01_00_00:c5220_0000" or "m14_01_00_00:c5401_0000" or
        "m16_00_00_00:c5390_0000" or "m17_00_00_00:c5290_0001"))
    {
        var paramBinder = BND3.Read(Path.Combine(gameDirectory, "param", "GameParam", "GameParam.parambnd.dcx"));
        var definitions = BND3.Read(Path.Combine(gameDirectory, "paramdef", "paramdef.paramdefbnd.dcx"))
            .Files.Select(file => PARAMDEF.Read(file.Bytes)).ToList();
        var itemLots = PARAM.Read(paramBinder.Files.Single(file =>
            file.Name.EndsWith("ItemLotParam.param", StringComparison.OrdinalIgnoreCase)).Bytes);
        ApplyCompatibleParamdef(itemLots, definitions);
        foreach (var lotId in new[] { 2560, 2580, 2630, 2640 })
        {
            var row = itemLots.Rows.Single(entry => entry.ID == lotId);
            var claimFlag = GetCellInt(row, "getItemFlagId", -1);
            if (claimFlag <= 0 || lordClaimFlags.Values.Contains(claimFlag) ||
                itemLots.Rows.Count(entry => GetCellInt(entry, "getItemFlagId", -1) == claimFlag) != 1)
                throw new InvalidDataException($"Lord reward lot {lotId} lacks a unique acquisition flag.");
            lordClaimFlags[lotId] = claimFlag;
        }
    }
    var passivePlacements = allEnemyPlacements
        .Where(placement =>
            placement.PassiveUntilAttacked &&
            placement.EntityId >= 0)
        .ToList();
    var deferredActivationPlacements = allEnemyPlacements
        .Where(placement =>
            placement.ActivationRegionId.HasValue &&
            placement.EntityId >= 0)
        .ToList();
    var containedCombatPlacements = allEnemyPlacements
        .Where(placement =>
            placement.CombatRegionId.HasValue &&
            placement.CombatPauseFlagId.HasValue &&
            placement.CombatReentryFlagId.HasValue &&
            placement.EntityId >= 0)
        .ToList();
    var staticBridgePlacements = allEnemyPlacements
        .Where(placement =>
            placement.StaticBridgeDragon &&
            placement.EntityId >= 0)
            .ToList();
    var visiblePriscillaPlacements = allEnemyPlacements
        .Where(placement =>
            placement.PreventInvisibility &&
            placement.EntityId >= 0)
        .ToList();
    var disabledPlacements = allEnemyPlacements
        .Where(placement =>
            placement.DisableEntity &&
            placement.EntityId >= 0)
        .ToList();
    var forceCombatPlacements = allEnemyPlacements
        .Where(placement =>
            placement.ForceCombatActivation &&
            placement.EntityId >= 0 &&
            !placement.PassiveUntilAttacked &&
            !placement.ActivationRegionId.HasValue &&
            !placement.CombatRegionId.HasValue)
        .ToList();
    var slotsById = catalog.EnemySlots
        .Concat(catalog.BossSlots)
        .DistinctBy(slot => slot.Id)
        .ToDictionary(slot => slot.Id);
    var replacedRevivalSkeletons = allEnemyPlacements.Where(placement =>
        placement.RemoveSkeletonRevival && placement.EntityId >= 0 &&
        placement.MapId is "m13_00_00_00" or "m13_01_00_00" &&
        slotsById.TryGetValue(placement.SlotId, out var slot) &&
        slot.ModelName is "c2900" or "c2910").ToList();
    var modelSpecificPlacements = allEnemyPlacements
        .Where(placement =>
            placement.EntityId >= 0 &&
            slotsById.TryGetValue(placement.SlotId, out var slot) &&
            slot.EventModelLocked &&
            slot.ModelName != placement.TargetModelName)
        .ToList();
    var portableBossPlacements = allEnemyPlacements
        .Where(placement =>
            placement.PortableBossSanitization &&
            placement.EntityId >= 0)
        .ToList();
    var preserveBedFloor = allEnemyPlacements.Any(placement =>
        placement.MapId == "m14_01_00_00" &&
        placement.PreserveBedOfChaosFloor);
    var eventMapIds = namedBossPlacements
        .Select(placement => placement.MapId)
        .Concat(passivePlacements.Select(placement => placement.MapId))
        .Concat(deferredActivationPlacements.Select(placement => placement.MapId))
        .Concat(containedCombatPlacements.Select(placement => placement.MapId))
        .Concat(staticBridgePlacements.Select(placement => placement.MapId))
        .Concat(disabledPlacements.Select(placement => placement.MapId))
        .Concat(forceCombatPlacements.Select(placement => placement.MapId))
        .Concat(modelSpecificPlacements.Select(placement => placement.MapId))
        .Concat(portableBossPlacements.Select(placement => placement.MapId))
        .Concat(replacedRevivalSkeletons.Select(placement => placement.MapId))
        .Concat(recoveryFlagRemaps.Count > 0
            ? new[] { "m10_02_00_00" }
            : Array.Empty<string>())
        .Concat(preserveBedFloor ? new[] { "m14_01_00_00" } : Array.Empty<string>())
        .Distinct(StringComparer.Ordinal)
        .Order(StringComparer.Ordinal);
    foreach (var mapId in eventMapIds)
    {
        var mapGroup = namedBossPlacements
            .Where(placement => placement.MapId == mapId)
            .ToList();
        var butterflyRecoveryMap = mapGroup.Where(NeedsButterflyRecovery)
            .OrderBy(placement => placement.EntityId).ToArray();
        var butterflyRecoveryBase = butterflyRecoveryMap.Length > 0
            ? FindButterflyRecoveryRegionBase(
                MSB1.Read(ResolveGamePath(gameDirectory, $"map/MapStudio/{mapId}.msb")),
                mapId, butterflyRecoveryMap.Length)
            : 0;
        var butterflyReturnRegions = butterflyRecoveryMap
            .Select((placement, index) => (placement.EntityId, Region: butterflyRecoveryBase + index * 2 + 1))
            .ToDictionary(entry => entry.EntityId, entry => entry.Region);
        var passiveMapPlacements = passivePlacements
            .Where(placement => placement.MapId == mapId)
            .ToList();
        var deferredMapPlacements = deferredActivationPlacements
            .Where(placement => placement.MapId == mapId)
            .ToList();
        var containedMapPlacements = containedCombatPlacements
            .Where(placement => placement.MapId == mapId)
            .ToList();
        var staticBridgeMapPlacements = staticBridgePlacements
            .Where(placement => placement.MapId == mapId)
            .ToList();
        var visiblePriscillaMapPlacements = visiblePriscillaPlacements
            .Where(placement => placement.MapId == mapId)
            .ToList();
        var disabledMapPlacements = disabledPlacements
            .Where(placement => placement.MapId == mapId)
            .ToList();
        var forceCombatMapPlacements = forceCombatPlacements
            .Where(placement => placement.MapId == mapId)
            .ToList();
        var modelSpecificEntityIds = modelSpecificPlacements
            .Where(placement => placement.MapId == mapId)
            .Select(placement => placement.EntityId)
            .ToHashSet();
        var portableBossEntityIds = portableBossPlacements
            .Where(placement => placement.MapId == mapId)
            .Select(placement => placement.EntityId)
            .ToHashSet();
        var namesByEntity = mapGroup
            .GroupBy(placement => placement.EntityId)
            .ToDictionary(
                group => group.Key,
                group => GetBossNameId(group.First().TargetModelName)!.Value);
        var randomizedEntityIds = mapGroup
            .Where(placement =>
                slotsById.TryGetValue(placement.SlotId, out var slot) &&
                slot.ModelName != placement.TargetModelName)
            .Select(placement => placement.EntityId)
            .ToHashSet();
        var butterflyEntityIds = mapGroup
            .Where(placement =>
                randomizedEntityIds.Contains(placement.EntityId) &&
                placement.TargetModelName == "c3230")
            .Select(placement => placement.EntityId)
            .ToHashSet();
        var awakeMimicEntityIds = forceCombatMapPlacements
            .Where(placement => placement.TargetModelName == "c2780")
            .Select(placement => placement.EntityId)
            .ToHashSet();
        var visiblePriscillaEntityIds = visiblePriscillaMapPlacements
            .Select(placement => placement.EntityId)
            .ToHashSet();
        var relativeSource = $"event/{mapId}.emevd.dcx";
        var sourceRecord = catalog.SourceFiles.SingleOrDefault(source =>
            source.Path.Equals(relativeSource, StringComparison.OrdinalIgnoreCase));
        if (sourceRecord == null)
        {
            if (replacedRevivalSkeletons.Any(placement => placement.MapId == mapId))
                throw new InvalidDataException($"Skeleton revival event file is missing from the catalog: {mapId}.");
            continue;
        }
        var sourcePath = Path.Combine(
            gameDirectory, relativeSource.Replace('/', Path.DirectorySeparatorChar));
        AssertHash(sourcePath, sourceRecord.Sha256, $"Event {mapId} changed after extraction");

        var emevd = EMEVD.Read(sourcePath);
        var changed = 0;
        var incompatibleRevivalEntities = replacedRevivalSkeletons
            .Where(placement => placement.MapId == mapId)
            .Select(placement => placement.EntityId).ToHashSet();
        if (incompatibleRevivalEntities.Count > 0)
        {
            foreach (var entry in emevd.Events)
            {
                for (var index = 0; index < entry.Instructions.Count; index++)
                {
                    var instruction = entry.Instructions[index];
                    if (instruction.Bank != 2000 || instruction.ID != 0 || instruction.ArgData.Length < 12)
                        continue;
                    var eventId = BitConverter.ToInt32(instruction.ArgData, 4);
                    // Catacombs: (necromancer, skeleton); Nito arena: (skeleton).
                    var entityOffset = mapId == "m13_00_00_00" && eventId == 11305100 ? 12 :
                        mapId == "m13_01_00_00" && eventId == 11315350 ? 8 : -1;
                    if (entityOffset < 0 || instruction.ArgData.Length < entityOffset + 4 ||
                        !incompatibleRevivalEntities.Contains(BitConverter.ToInt32(instruction.ArgData, entityOffset)))
                        continue;
                    // Keep the instruction count and skip targets unchanged.
                    entry.Parameters.RemoveAll(parameter => parameter.InstructionIndex == index);
                    entry.Instructions[index] = new EMEVD.Instruction(1001, 1, new object[] { 0 });
                    changed++;
                }
            }
        }
        if (mapId == "m16_00_00_00")
        {
            var disabledWisps = disabledMapPlacements
                .Where(placement => placement.TargetModelName == "c3501")
                .Select(placement => placement.EntityId).ToHashSet();
            if (disabledWisps.Count > 0)
            {
                // These parameterized vanilla events re-enable each wisp and
                // issue Mass of Souls-specific AI commands to its parent.
                // Remove only the instances belonging to replaced masses.
                var constructor = emevd.Events.Single(entry => entry.ID == 0);
                for (var i = constructor.Instructions.Count - 1; i >= 0; i--)
                {
                    var ins = constructor.Instructions[i];
                    if (ins.Bank != 2000 || ins.ID != 0 || ins.ArgData.Length < 12)
                        continue;
                    var eventId = BitConverter.ToInt32(ins.ArgData, 4);
                    var wispOffset = eventId == 11605200 ? 12 :
                        eventId == 11605250 ? 8 : -1;
                    if (wispOffset < 0 || ins.ArgData.Length < wispOffset + 4 ||
                        !disabledWisps.Contains(BitConverter.ToInt32(ins.ArgData, wispOffset)))
                        continue;
                    RemoveEventInstruction(constructor, i, removeInstructionParameters: true);
                    changed++;
                }
            }
        }
        if (mapId == "m10_02_00_00" && recoveryFlagRemaps.Count > 0)
        {
            var recoveryEvent = emevd.Events.SingleOrDefault(entry => entry.ID == 50)
                ?? throw new InvalidDataException(
                    "Firelink recovery event 50 is missing.");
            foreach (var instruction in recoveryEvent.Instructions)
            {
                if (instruction.Bank != 2000 || instruction.ID != 0 ||
                    instruction.ArgData.Length < 28 ||
                    BitConverter.ToInt32(instruction.ArgData, 4) != 11020800)
                    continue;
                var sourceFlag = BitConverter.ToInt32(instruction.ArgData, 8);
                if (!recoveryFlagRemaps.TryGetValue(sourceFlag, out var targetFlag))
                    continue;
                BitConverter.GetBytes(targetFlag).CopyTo(instruction.ArgData, 8);
                changed++;
            }
            if (changed != recoveryFlagRemaps.Count)
                throw new InvalidDataException(
                    "Could not redirect every randomized Firelink recovery flag.");
        }
        // Quelaag's Sister (the Daughter of Chaos) is a friendly Fire Keeper,
        // not an enemy placement. Rebuilding Quelaag's portable boss lifecycle
        // can leave her c5340 actor disabled while alive, which also removes
        // her talk interaction. Keep living instances visible without changing
        // the NPC's normal death behavior.
        var protectQuelaagFireKeeper =
            mapId == "m14_00_00_00" &&
            portableBossPlacements.Any(placement =>
                placement.MapId == mapId && placement.EntityId == 1400800);
        var wakeSecondGargoyle = mapId == "m10_01_00_00" &&
            mapGroup.Any(placement => placement.SlotId == "m10_01_00_00:c5350_0000" &&
                placement.TargetModelName != "c5350");
        var lordReward = mapId switch
        {
            "m13_01_00_00" => (Slot: "m13_01_00_00:c5220_0000", BossFlag: 7, Lot: 2560),
            "m14_01_00_00" => (Slot: "m14_01_00_00:c5401_0000", BossFlag: 10, Lot: 2580),
            "m16_00_00_00" => (Slot: "m16_00_00_00:c5390_0000", BossFlag: 13, Lot: 2630),
            "m17_00_00_00" => (Slot: "m17_00_00_00:c5290_0001", BossFlag: 14, Lot: 2640),
            _ => (Slot: "", BossFlag: 0, Lot: 0),
        };
        var recoverLordReward = lordReward.Lot != 0 &&
            mapGroup.Any(placement => placement.SlotId == lordReward.Slot);
        var lordClaimFlag = recoverLordReward ? lordClaimFlags[lordReward.Lot] : 0;
        if (protectQuelaagFireKeeper)
        {
            // Quelaag's entrance cutscene temporarily disables the Daughter
            // of Chaos backread. A transplanted boss can bypass the matching
            // vanilla re-enable and leave her rendered and interactable state
            // unloaded forever. Never allow that temporary disable to target
            // this friendly NPC in a randomized encounter.
            const int fireKeeperEntityId = 1400700;
            foreach (var entry in emevd.Events)
            {
                for (var index = entry.Instructions.Count - 1; index >= 0; index--)
                {
                    var instruction = entry.Instructions[index];
                    if (instruction.Bank != 2004 ||
                        instruction.ID != 29 ||
                        instruction.ArgData.Length < 8 ||
                        BitConverter.ToInt32(instruction.ArgData, 0) !=
                            fireKeeperEntityId ||
                        BitConverter.ToInt32(instruction.ArgData, 4) != 1)
                        continue;
                    RemoveEventInstruction(
                        entry,
                        index,
                        removeInstructionParameters: true);
                    changed++;
                }
            }
        }
        var customEventCount =
            passiveMapPlacements.Count +
            deferredMapPlacements.Count * 2 +
            containedMapPlacements.Count +
            staticBridgeMapPlacements.Count +
            visiblePriscillaMapPlacements.Count +
            disabledMapPlacements.Count +
            forceCombatMapPlacements.Count +
            butterflyRecoveryMap.Length +
            (protectQuelaagFireKeeper ? 1 : 0) +
            (wakeSecondGargoyle ? 1 : 0) +
            (recoverLordReward ? 1 : 0) +
            (mapId == "m12_01_00_00" && mapGroup.Any(placement =>
                placement.SlotId == "m12_01_00_00:c4100_0000" &&
                placement.TargetModelName == "c3230") ? 1 : 0) +
            (mapId == "m14_00_00_00" && mapGroup.Any(placement =>
                placement.SlotId == "m14_00_00_00:c5280_0000" &&
                placement.TargetModelName == "c3320") ? 1 : 0) +
            (mapId == "m18_01_00_00" && mapGroup.Any(placement =>
                placement.SlotId == "m18_01_00_00:c2232_0000" &&
                placement.TargetModelName == "c5320") ? 1 : 0);
        var mapNumber = int.Parse(mapId.Substring(1, 2));
        var preferredCustomEventId =
            10_000_000 + mapNumber * 100_000 + 19_900;
        var customEventBase = FindFreeCustomEventRange(
            emevd,
            preferredCustomEventId,
            customEventCount);
        var patchAsylumIntro =
            mapId == "m18_01_00_00" &&
            mapGroup.Any(placement =>
                placement.SlotId.EndsWith(":c2232_0000", StringComparison.Ordinal) &&
                placement.TargetModelName != "c2232");
        var generallyPatchedEntityIds = modelSpecificEntityIds.ToHashSet();
        var deferredActivationEntityIds = deferredMapPlacements
            .Select(placement => placement.EntityId)
            .ToHashSet();
        var deferredWarpRegionsByEntity = deferredMapPlacements
            .Where(placement => placement.ActivationWarpRegionId.HasValue)
            .ToDictionary(
                placement => placement.EntityId,
                placement => placement.ActivationWarpRegionId!.Value);
        bool IsDeferredWarpInstruction(EMEVD.Instruction instruction)
        {
            if (instruction.Bank == 2004 && instruction.ArgData.Length >= 8 &&
                butterflyReturnRegions.TryGetValue(BitConverter.ToInt32(instruction.ArgData, 0), out var butterflyHome) &&
                ((instruction.ID == 41 && instruction.ArgData.Length >= 12 &&
                  BitConverter.ToInt32(instruction.ArgData, 8) == butterflyHome) ||
                 (instruction.ID == 13 && BitConverter.ToInt32(instruction.ArgData, 4) == butterflyHome)))
                return true;
            if (mapId == "m12_01_00_00" &&
                mapGroup.Any(placement => placement.SlotId == "m12_01_00_00:c4100_0000" &&
                    placement.TargetModelName == "c3230") &&
                instruction.Bank == 2004 && instruction.ArgData.Length >= 8 &&
                BitConverter.ToInt32(instruction.ArgData, 0) == 1210820 &&
                ((instruction.ID == 41 && instruction.ArgData.Length >= 12 &&
                  BitConverter.ToInt32(instruction.ArgData, 8) == 1212981) ||
                 (instruction.ID == 13 && BitConverter.ToInt32(instruction.ArgData, 4) == 1212981)))
                return true;
            if (mapId == "m14_00_00_00" &&
                mapGroup.Any(placement => placement.SlotId == "m14_00_00_00:c5280_0000" &&
                    placement.TargetModelName == "c3320") &&
                instruction.Bank == 2004 && instruction.ArgData.Length >= 8 &&
                BitConverter.ToInt32(instruction.ArgData, 0) == 1400800 &&
                ((instruction.ID == 41 && instruction.ArgData.Length >= 12 &&
                  BitConverter.ToInt32(instruction.ArgData, 8) is 1402980 or 1402981) ||
                 (instruction.ID == 13 &&
                  BitConverter.ToInt32(instruction.ArgData, 4) is 1402980 or 1402981)))
                return true;
            if (mapId == "m18_01_00_00" &&
                mapGroup.Any(placement => placement.SlotId == "m18_01_00_00:c2232_0000" &&
                    placement.TargetModelName == "c5320") &&
                instruction.Bank == 2004 && instruction.ArgData.Length >= 8 &&
                BitConverter.ToInt32(instruction.ArgData, 0) == 1810800 &&
                ((instruction.ID == 41 && instruction.ArgData.Length >= 12 &&
                  BitConverter.ToInt32(instruction.ArgData, 8) is 1812980 or 1812981) ||
                 (instruction.ID == 13 &&
                  BitConverter.ToInt32(instruction.ArgData, 4) is 1812980 or 1812981)))
                return true;
            if (instruction.Bank != 2004 ||
                instruction.ArgData.Length < 8 ||
                !deferredWarpRegionsByEntity.TryGetValue(
                    BitConverter.ToInt32(instruction.ArgData, 0),
                    out var warpRegionId))
                return false;
            return
                (instruction.ID == 41 &&
                 instruction.ArgData.Length >= 12 &&
                 BitConverter.ToInt32(instruction.ArgData, 8) == warpRegionId) ||
                (instruction.ID == 13 &&
                 BitConverter.ToInt32(instruction.ArgData, 4) == warpRegionId);
        }
        bool IsPinwheelTeleportAnimation(EMEVD.Instruction instruction) =>
            mapId == "m14_00_00_00" &&
            mapGroup.Any(placement => placement.SlotId == "m14_00_00_00:c5280_0000" &&
                placement.TargetModelName == "c3320") &&
            instruction.Bank == 2003 && instruction.ID == 18 && instruction.ArgData.Length >= 8 &&
            BitConverter.ToInt32(instruction.ArgData, 0) == 1400800 &&
            BitConverter.ToInt32(instruction.ArgData, 4) == 7000;
        var staticLifecycleEntityIds = staticBridgeMapPlacements
            .Concat(disabledMapPlacements)
            .Select(placement => placement.EntityId)
            .ToHashSet();
        if (mapId == "m10_01_00_00" && staticBridgeMapPlacements.Count > 0)
            staticLifecycleEntityIds.Add(1010300);
        generallyPatchedEntityIds.ExceptWith(staticLifecycleEntityIds);
        if (patchAsylumIntro)
        {
            // The first boss has a dedicated rewrite below that preserves its
            // required arena warp while removing the rooftop sequence.
            generallyPatchedEntityIds.Remove(1810800);
        }
        if (staticLifecycleEntityIds.Count > 0)
        {
            foreach (var entry in emevd.Events)
            {
                for (var index = entry.Instructions.Count - 1; index >= 0; index--)
                {
                    var instruction = entry.Instructions[index];
                    if (!IsStaticEnemyLifecycleInstruction(instruction) ||
                        instruction.ArgData.Length < 4 ||
                        !staticLifecycleEntityIds.Contains(
                            BitConverter.ToInt32(instruction.ArgData, 0)))
                        continue;
                    RemoveEventInstruction(
                        entry,
                        index,
                        removeInstructionParameters: true);
                    changed++;
                }
            }
        }
        if (mapId == "m10_01_00_00" && staticBridgeMapPlacements.Count > 0)
        {
            // Vanilla Hellkite's event flag is persistent, but its original
            // death sequence depends on flight animations that replacements
            // cannot perform. Keep the vanilla event/flag and finish it only
            // after the replacement dies, so it stays dead after resting.
            var deathEvent = emevd.Events.Single(entry => entry.ID == 11010900);
            var skipIfAlive = deathEvent.Instructions[0];
            if (skipIfAlive.Bank != 1003 || skipIfAlive.ID != 1 ||
                skipIfAlive.ArgData.Length != 8)
                throw new InvalidDataException("Unexpected Hellkite death event layout.");
            deathEvent.Instructions.Clear();
            deathEvent.Parameters.Clear();
            deathEvent.Instructions.Add(skipIfAlive);
            var bridgeEntity = staticBridgeMapPlacements.Single().EntityId;
            foreach (var entity in new[] { bridgeEntity, 1010301, 1010302 })
                deathEvent.Instructions.Add(new EMEVD.Instruction(
                    2004, 5, new object[] { entity, 0 }));
            deathEvent.Instructions.Add(new EMEVD.Instruction(
                1000, 4, Array.Empty<object>()));
            deathEvent.Instructions.Add(IfDeadInstruction(0, bridgeEntity));
            changed++;
        }
        if (mapId == "m15_00_00_00" && mapGroup.Any(placement =>
                placement.SlotId == "m15_00_00_00:c2320_0000" &&
                placement.TargetModelName != "c2320"))
        {
            // Iron Golem's leg-break and arena-collision scripts interpret
            // animation events from the replacement as Golem-specific signals.
            // Keep their event IDs intact, but stop those scripts for other bosses.
            foreach (var eventId in new[] { 11505351, 11505352, 11505353 })
            {
                var entry = emevd.Events.Single(eventEntry => eventEntry.ID == eventId);
                entry.Instructions.Clear();
                entry.Parameters.Clear();
                entry.Instructions.Add(new EMEVD.Instruction(1000, 4, Array.Empty<object>()));
                changed++;
            }
        }
        void RemovePortableBossAction(EMEVD.Event entry, int index)
        {
            var entityId = BitConverter.ToInt32(entry.Instructions[index].ArgData, 0);
            if ((mapId == "m15_00_00_00" && entityId == 1500800) ||
                (mapId == "m10_01_00_00" && entityId == 1010700) ||
                (mapId == "m15_01_00_00" && entityId is 1510800 or 1510801 or 1510810 or 1510650))
            {
                // Preserve relative skip counts in the original Taurus and
                // Iron Golem events while removing their model-specific action.
                entry.Parameters.RemoveAll(parameter => parameter.InstructionIndex == index);
                entry.Instructions[index] = new EMEVD.Instruction(1001, 1, new object[] { 0 });
            }
            else
                RemoveEventInstruction(entry, index, removeInstructionParameters: true);
        }
        if (generallyPatchedEntityIds.Count > 0)
        {
            foreach (var entry in emevd.Events)
            {
                for (var index = entry.Instructions.Count - 1; index >= 0; index--)
                {
                    var instruction = entry.Instructions[index];
                    if (!IsModelSpecificEnemyInstruction(instruction) ||
                        instruction.ArgData.Length < 4 ||
                        !generallyPatchedEntityIds.Contains(
                            BitConverter.ToInt32(instruction.ArgData, 0)))
                        continue;
                    // The Stray Demon event contains an early vanilla
                    // DisableCharacter that is safe for every replacement and
                    // closes the constructor-frame visibility race.
                    if (instruction.Bank == 2004 &&
                        instruction.ID == 5 &&
                        instruction.ArgData.Length >= 8 &&
                        deferredActivationEntityIds.Contains(
                            BitConverter.ToInt32(instruction.ArgData, 0)) &&
                        BitConverter.ToInt32(instruction.ArgData, 4) == 0)
                        continue;
                    RemovePortableBossAction(entry, index);
                    changed++;
                }
            }
        }
        if (portableBossEntityIds.Count > 0)
        {
            foreach (var entry in emevd.Events)
            {
                for (var index = entry.Instructions.Count - 1; index >= 0; index--)
                {
                    var instruction = entry.Instructions[index];
                    if (!IsPortableBossSpecificInstruction(instruction) ||
                        IsOrnsteinSmoughPhaseProtectionInstruction(
                            mapId, instruction) ||
                        instruction.ArgData.Length < 4 ||
                        !portableBossEntityIds.Contains(
                            BitConverter.ToInt32(instruction.ArgData, 0)))
                        continue;
                    RemovePortableBossAction(entry, index);
                    changed++;
                }
            }
        }
        if (preserveBedFloor && mapId == "m14_01_00_00")
        {
            var constructor = emevd.Events.Single(entry => entry.ID == 0);
            for (var index = constructor.Instructions.Count - 1; index >= 0; index--)
            {
                var instruction = constructor.Instructions[index];
                if (instruction.Bank != 2000 || instruction.ID != 0 ||
                    instruction.ArgData.Length < 8)
                    continue;
                var initializedEvent = BitConverter.ToInt32(instruction.ArgData, 4);
                if (initializedEvent is not (11410200 or 11410201 or 11410250))
                    continue;
                RemoveEventInstruction(
                    constructor,
                    index,
                    removeInstructionParameters: true);
                changed++;
            }
            var floorEventId = FindFreeCustomEventRange(emevd, 11419980, 1);
            var floorEvent = new EMEVD.Event(
                floorEventId,
                EMEVD.Event.RestBehaviorType.Restart);
            foreach (var entityId in Enumerable.Range(1411200, 5)
                         .Concat(Enumerable.Range(1411210, 13))
                         .Concat(Enumerable.Range(1411250, 48)))
            {
                floorEvent.Instructions.Add(new EMEVD.Instruction(
                    2005,
                    2,
                    new object[] { entityId }));
                floorEvent.Instructions.Add(new EMEVD.Instruction(
                    2005,
                    3,
                    new object[] { entityId, 1 }));
                floorEvent.Instructions.Add(new EMEVD.Instruction(
                    2005,
                    13,
                    new object[] { entityId, 1 }));
            }
            emevd.Events.Add(floorEvent);
            constructor.Instructions.Add(new EMEVD.Instruction(
                2000,
                0,
                new object[] { 0, floorEventId, 0 }));
            changed++;
        }
        if (patchAsylumIntro)
        {
            var intro = emevd.Events.Single(entry => entry.ID == 11810310);
            var removed = 0;
            for (var index = intro.Instructions.Count - 1; index >= 0; index--)
            {
                var instruction = intro.Instructions[index];
                if (instruction.ArgData.Length < 4 ||
                    BitConverter.ToInt32(instruction.ArgData, 0) != 1810800 ||
                    !((instruction.Bank == 2004 &&
                       instruction.ID is 8 or 9 or 10 or 21 or 41) ||
                      (instruction.Bank == 2003 && instruction.ID == 18)))
                    continue;
                RemoveEventInstruction(intro, index);
                removed++;
            }
            changed += removed;

            // The vanilla drop sequence disables AI before playing model-specific
            // animations. Re-enable it before the event terminates; instructions
            // appended after EndEvent are unreachable.
            var terminalIndex = intro.Instructions.FindLastIndex(instruction =>
                instruction.Bank == 2006 && instruction.ID == 2);
            if (terminalIndex < 0)
                throw new InvalidDataException(
                    "Asylum intro event has no terminal instruction.");
            InsertEventInstruction(
                intro,
                terminalIndex,
                new EMEVD.Instruction(
                    2004,
                    1,
                    new object[] { 1810800, 1 }));
            changed++;
        }
        if (passiveMapPlacements.Count > 0 ||
            deferredMapPlacements.Count > 0 ||
            containedMapPlacements.Count > 0 ||
            staticBridgeMapPlacements.Count > 0 ||
            disabledMapPlacements.Count > 0 ||
            forceCombatMapPlacements.Count > 0 ||
            butterflyRecoveryMap.Length > 0 ||
            visiblePriscillaMapPlacements.Count > 0 ||
            protectQuelaagFireKeeper || wakeSecondGargoyle || recoverLordReward)
        {
            var constructor = emevd.Events.Single(entry => entry.ID == 0);
            var nextCustomEventId = customEventBase;
            void RegisterCustomEvent(EMEVD.Event customEvent)
            {
                if (emevd.Events.Any(entry => entry.ID == customEvent.ID))
                    throw new InvalidDataException(
                        $"Randomizer event ID is already used: {customEvent.ID}.");
                emevd.Events.Add(customEvent);
                constructor.Instructions.Add(new EMEVD.Instruction(
                    2000,
                    0,
                    new object[] { 0, (int)customEvent.ID, 0 }));
                changed++;
            }
            foreach (var (placement, eventIndex) in passiveMapPlacements
                         .OrderBy(placement => placement.EntityId)
                         .Select((placement, index) => (placement, index)))
            {
                var eventId = nextCustomEventId++;
                var passiveEvent = new EMEVD.Event(
                    eventId,
                    EMEVD.Event.RestBehaviorType.Restart);
                // The valid neutral PARAM team is present before the map's
                // first frame. This event only controls AI state and changes
                // the character to a hostile event team after the first hit.
                passiveEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    1,
                    new object[] { placement.EntityId, 0 }));
                passiveEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    16,
                    new object[] { placement.EntityId }));
                passiveEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    20,
                    new object[] { placement.EntityId }));
                if (!placement.HoldAiUntilAttacked)
                {
                    passiveEvent.Instructions.Add(new EMEVD.Instruction(
                        2004,
                        1,
                        new object[] { placement.EntityId, 1 }));
                }
                var parishDemon = placement.SlotId == "m10_01_00_00:c2300_0000";
                passiveEvent.Instructions.Add(IfAttackedInstruction(
                    parishDemon ? -1 : 0,
                    placement.EntityId,
                    10_000));
                if (parishDemon)
                {
                    // The chamber is below a bonfire; this short 3D radius
                    // wakes its occupant in the room without reaching the
                    // bonfire above. A hit remains an independent trigger.
                    passiveEvent.Instructions.Add(IfWithinDistanceInstruction(
                        -1, placement.EntityId, 10_000, 6f));
                    passiveEvent.Instructions.Add(new EMEVD.Instruction(0, 0,
                        new byte[] { 0, 1, 255, 0 }));
                }
                passiveEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    2,
                    new object[] { placement.EntityId, 6 }));
                passiveEvent.Instructions.Add(ClearSpecialStandbyInstruction(
                    placement.EntityId));
                passiveEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    16,
                    new object[] { placement.EntityId }));
                passiveEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    1,
                    new object[] { placement.EntityId, 1 }));
                passiveEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    20,
                    new object[] { placement.EntityId }));
                passiveEvent.Instructions.Add(IfDeadInstruction(
                    0,
                    placement.EntityId));
                RegisterCustomEvent(passiveEvent);
            }
            foreach (var placement in deferredMapPlacements
                         .OrderBy(placement => placement.EntityId))
            {
                var activationEvent = new EMEVD.Event(
                    nextCustomEventId++,
                    EMEVD.Event.RestBehaviorType.Restart);
                activationEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    5,
                    new object[] { placement.EntityId, 0 }));
                activationEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    1,
                    new object[] { placement.EntityId, 0 }));
                activationEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    16,
                    new object[] { placement.EntityId }));
                activationEvent.Instructions.Add(IfCharacterInsideRegionInstruction(
                    0,
                    placement.ActivationRegionId!.Value));
                if (placement.ActivationWarpRegionId.HasValue)
                {
                    activationEvent.Instructions.Add(new EMEVD.Instruction(
                        2004,
                        41,
                        new object[]
                        {
                            placement.EntityId,
                            1,
                            placement.ActivationWarpRegionId.Value,
                            -1,
                        }));
                    activationEvent.Instructions.Add(new EMEVD.Instruction(
                        2004,
                        13,
                        new object[]
                        {
                            placement.EntityId,
                            placement.ActivationWarpRegionId.Value,
                        }));
                }
                activationEvent.Instructions.Add(ClearSpecialStandbyInstruction(
                    placement.EntityId));
                activationEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    2,
                    new object[] { placement.EntityId, 6 }));
                activationEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    5,
                    new object[] { placement.EntityId, 1 }));
                activationEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    1,
                    new object[] { placement.EntityId, 1 }));
                activationEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    20,
                    new object[] { placement.EntityId }));
                // Keep a restarting event alive for the duration of the fight.
                // End events reuse persistent completion flags from existing
                // saves, which could skip the initial hide on a later seed.
                activationEvent.Instructions.Add(IfDeadInstruction(
                    0,
                    placement.EntityId));
                RegisterCustomEvent(activationEvent);

                // Some vanilla boss events disable AI again during their own
                // staging sequence. Reassert combat after that sequence has
                // settled, without hiding the replacement a second time.
                var watchdogEvent = new EMEVD.Event(
                    nextCustomEventId++,
                    EMEVD.Event.RestBehaviorType.Restart);
                watchdogEvent.Instructions.Add(IfCharacterInsideRegionInstruction(
                    0,
                    placement.ActivationRegionId.Value));
                watchdogEvent.Instructions.Add(new EMEVD.Instruction(
                    1001,
                    0,
                    new object[] { 1.0f }));
                watchdogEvent.Instructions.Add(ClearSpecialStandbyInstruction(
                    placement.EntityId));
                watchdogEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    2,
                    new object[] { placement.EntityId, 6 }));
                watchdogEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    5,
                    new object[] { placement.EntityId, 1 }));
                watchdogEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    1,
                    new object[] { placement.EntityId, 1 }));
                watchdogEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    20,
                    new object[] { placement.EntityId }));
                // The arena's own startup can overwrite the first activation.
                // Retry once when the player actually approaches or hits the
                // boss, after the player has crossed the activation region.
                watchdogEvent.Instructions.Add(IfAttackedInstruction(
                    -1, placement.EntityId, 10_000));
                watchdogEvent.Instructions.Add(IfWithinDistanceInstruction(
                    -1, placement.EntityId, 10_000, 12f));
                watchdogEvent.Instructions.Add(IfAliveInstruction(1, placement.EntityId));
                watchdogEvent.Instructions.Add(new EMEVD.Instruction(0, 0,
                    new byte[] { 1, 1, 255, 0 }));
                watchdogEvent.Instructions.Add(new EMEVD.Instruction(0, 0,
                    new byte[] { 0, 1, 1, 0 }));
                watchdogEvent.Instructions.Add(ClearSpecialStandbyInstruction(placement.EntityId));
                watchdogEvent.Instructions.Add(new EMEVD.Instruction(2004, 2,
                    new object[] { placement.EntityId, 6 }));
                watchdogEvent.Instructions.Add(new EMEVD.Instruction(2004, 1,
                    new object[] { placement.EntityId, 1 }));
                watchdogEvent.Instructions.Add(new EMEVD.Instruction(2004, 16,
                    new object[] { placement.EntityId }));
                watchdogEvent.Instructions.Add(new EMEVD.Instruction(2004, 20,
                    new object[] { placement.EntityId }));
                watchdogEvent.Instructions.Add(IfDeadInstruction(
                    0,
                    placement.EntityId));
                RegisterCustomEvent(watchdogEvent);
            }
            foreach (var placement in containedMapPlacements
                         .OrderBy(placement => placement.EntityId))
            {
                var combatEvent = new EMEVD.Event(
                    nextCustomEventId++,
                    EMEVD.Event.RestBehaviorType.Restart);
                combatEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    1,
                    new object[] { placement.EntityId, 0 }));
                combatEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    16,
                    new object[] { placement.EntityId }));
                combatEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    20,
                    new object[] { placement.EntityId }));
                combatEvent.Instructions.Add(IfCharacterInsideRegionInstruction(
                    0,
                    placement.CombatRegionId!.Value));
                combatEvent.Instructions.Add(ClearSpecialStandbyInstruction(
                    placement.EntityId));
                combatEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    2,
                    new object[] { placement.EntityId, 6 }));
                combatEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    1,
                    new object[] { placement.EntityId, 1 }));
                combatEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    20,
                    new object[] { placement.EntityId }));
                combatEvent.Instructions.Add(IfEventFlagEnabledInstruction(
                    0,
                    placement.CombatPauseFlagId!.Value));
                combatEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    1,
                    new object[] { placement.EntityId, 0 }));
                combatEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    16,
                    new object[] { placement.EntityId }));
                combatEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    20,
                    new object[] { placement.EntityId }));
                combatEvent.Instructions.Add(IfEventFlagEnabledInstruction(
                    0,
                    placement.CombatReentryFlagId!.Value));
                combatEvent.Instructions.Add(ClearSpecialStandbyInstruction(
                    placement.EntityId));
                combatEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    2,
                    new object[] { placement.EntityId, 6 }));
                combatEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    1,
                    new object[] { placement.EntityId, 1 }));
                combatEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    20,
                    new object[] { placement.EntityId }));
                combatEvent.Instructions.Add(IfDeadInstruction(
                    0,
                    placement.EntityId));
                if (placement.AwardItemLotId.HasValue)
                    combatEvent.Instructions.Add(new EMEVD.Instruction(
                        2003,
                        36,
                        new object[] { placement.AwardItemLotId.Value }));
                RegisterCustomEvent(combatEvent);
            }
            foreach (var placement in staticBridgeMapPlacements
                         .OrderBy(placement => placement.EntityId))
            {
                var staticEvent = new EMEVD.Event(
                    nextCustomEventId++,
                    EMEVD.Event.RestBehaviorType.End);
                // Event 11010900 is the persistent vanilla Hellkite death
                // flag. Do not re-enable a defeated replacement on load.
                var skipDead = new byte[8];
                skipDead[0] = (byte)(placement.AwardItemLotId.HasValue ? 11 : 9);
                skipDead[1] = 1;
                BitConverter.GetBytes(11010900).CopyTo(skipDead, 4);
                staticEvent.Instructions.Add(new EMEVD.Instruction(1003, 1, skipDead));
                staticEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    5,
                    new object[] { placement.EntityId, 1 }));
                staticEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    10,
                    new object[] { placement.EntityId, 1 }));
                staticEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    31,
                    new object[] { placement.EntityId, 0 }));
                staticEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    12,
                    new object[] { placement.EntityId, 0 }));
                staticEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    15,
                    new object[] { placement.EntityId, 0 }));
                staticEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    1,
                    new object[] { placement.EntityId, 1 }));
                staticEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    2,
                    new object[] { placement.EntityId, 6 }));
                staticEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    16,
                    new object[] { placement.EntityId }));
                staticEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    20,
                    new object[] { placement.EntityId }));
                if (placement.AwardItemLotId.HasValue)
                {
                    staticEvent.Instructions.Add(IfDeadInstruction(
                        0,
                        placement.EntityId));
                    staticEvent.Instructions.Add(new EMEVD.Instruction(
                        2003,
                        36,
                        new object[] { placement.AwardItemLotId.Value }));
                }
                staticEvent.Instructions.Add(new EMEVD.Instruction(
                    1000, 4, Array.Empty<object>()));
                RegisterCustomEvent(staticEvent);
            }
            foreach (var placement in visiblePriscillaMapPlacements
                         .OrderBy(placement => placement.EntityId))
            {
                var visibilityEvent = new EMEVD.Event(
                    nextCustomEventId++,
                    EMEVD.Event.RestBehaviorType.Restart);
                visibilityEvent.Instructions.Add(
                    IfCharacterHasSpecialEffectInstruction(
                        0,
                        placement.EntityId,
                        5162));
                visibilityEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    21,
                    new object[] { placement.EntityId, 5162 }));
                visibilityEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    20,
                    new object[] { placement.EntityId }));
                visibilityEvent.Instructions.Add(new EMEVD.Instruction(
                    1000,
                    4,
                    Array.Empty<object>()));
                RegisterCustomEvent(visibilityEvent);
            }
            foreach (var placement in disabledMapPlacements
                         .OrderBy(placement => placement.EntityId))
            {
                var disableEvent = new EMEVD.Event(
                    nextCustomEventId++,
                    EMEVD.Event.RestBehaviorType.Restart);
                disableEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    5,
                    new object[] { placement.EntityId, 0 }));
                disableEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    1,
                    new object[] { placement.EntityId, 0 }));
                if (placement.KillDisabledEntity)
                {
                    disableEvent.Instructions.Add(new EMEVD.Instruction(
                        2004,
                        4,
                        new object[] { placement.EntityId, 0 }));
                }
                RegisterCustomEvent(disableEvent);
            }
            foreach (var placement in forceCombatMapPlacements
                         .OrderBy(placement => placement.EntityId))
            {
                var chestMimicReward =
                    placement.ChestMimic && placement.AwardItemLotId.HasValue;
                var combatEvent = new EMEVD.Event(
                    nextCustomEventId++,
                    EMEVD.Event.RestBehaviorType.Restart);
                if (mapId == "m18_01_00_00" &&
                    placement.EntityId is >= 1810200 and <= 1810213)
                {
                    // Event 11810350 keeps revisit actors disabled during the
                    // opening. Do not wake or enable a mimic/ghost until its
                    // own vanilla revisit lifecycle is active.
                    combatEvent.Instructions.Add(
                        IfEventFlagEnabledInstruction(0, 11810000));
                }
                if (placement.TargetModelName is "c2670" or "c2680" ||
                    IsSkeletonModel(placement.TargetModelName) ||
                    placement.SlotId.Contains(":c2300_", StringComparison.Ordinal))
                {
                    // AI changes sent before a distant character is streamed
                    // in can be lost. Wake it once its backread exists.
                    combatEvent.Instructions.Add(
                        IfBackreadEnabledInstruction(placement.EntityId));
                }
                if (placement.TargetModelName == "c2780")
                {
                    // Synthetic chest mimics may inherit an unopened/disabled
                    // character state from their source actor. Enable the
                    // character before issuing its wake-up animation.
                    combatEvent.Instructions.Add(new EMEVD.Instruction(
                        2004,
                        5,
                        new object[] { placement.EntityId, 1 }));
                    // Mimics retain their closed-chest special-effect state
                    // even with the awake ThinkParam. Animation 3001 is the
                    // vanilla attacked wake-up transition and releases the
                    // model into its normal combat animation graph.
                    // A mimic that is already standing may not play that
                    // transition; waiting for it can block AI activation.
                    combatEvent.Instructions.Add(ForceAnimationInstruction(
                        placement.EntityId,
                        3001,
                        false));
                }
                combatEvent.Instructions.Add(ClearSpecialStandbyInstruction(
                    placement.EntityId));
                combatEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    2,
                    new object[] { placement.EntityId, 6 }));
                combatEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    1,
                    new object[] { placement.EntityId, 1 }));
                combatEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    16,
                    new object[] { placement.EntityId }));
                combatEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    20,
                    new object[] { placement.EntityId }));
                if (IsBossModel(placement.TargetModelName))
                {
                    // If a transplanted boss stays idle after map scripts
                    // override startup, the first surviving hit retries its AI.
                    combatEvent.Instructions.Add(IfAttackedInstruction(1, placement.EntityId, 10_000));
                    combatEvent.Instructions.Add(IfAliveInstruction(1, placement.EntityId));
                    combatEvent.Instructions.Add(new EMEVD.Instruction(0, 0,
                        new byte[] { 0, 1, 1, 0 }));
                    combatEvent.Instructions.Add(ClearSpecialStandbyInstruction(placement.EntityId));
                    combatEvent.Instructions.Add(new EMEVD.Instruction(2004, 2,
                        new object[] { placement.EntityId, 6 }));
                    combatEvent.Instructions.Add(new EMEVD.Instruction(2004, 1,
                        new object[] { placement.EntityId, 1 }));
                    combatEvent.Instructions.Add(new EMEVD.Instruction(2004, 16,
                        new object[] { placement.EntityId }));
                    combatEvent.Instructions.Add(new EMEVD.Instruction(2004, 20,
                        new object[] { placement.EntityId }));
                }
                else if (IsSkeletonModel(placement.TargetModelName))
                {
                    // The destination's own startup can still overwrite the
                    // first wake-up after streaming. Retry once when the
                    // player is nearby or hits this active skeleton.
                    combatEvent.Instructions.Add(IfAttackedInstruction(-1, placement.EntityId, 10_000));
                    combatEvent.Instructions.Add(IfWithinDistanceInstruction(-1, placement.EntityId, 10_000, 8f));
                    combatEvent.Instructions.Add(IfAliveInstruction(1, placement.EntityId));
                    combatEvent.Instructions.Add(new EMEVD.Instruction(0, 0, new byte[] { 1, 1, 255, 0 }));
                    combatEvent.Instructions.Add(new EMEVD.Instruction(0, 0, new byte[] { 0, 1, 1, 0 }));
                    combatEvent.Instructions.Add(ClearSpecialStandbyInstruction(placement.EntityId));
                    combatEvent.Instructions.Add(new EMEVD.Instruction(2004, 2, new object[] { placement.EntityId, 6 }));
                    combatEvent.Instructions.Add(new EMEVD.Instruction(2004, 1, new object[] { placement.EntityId, 1 }));
                    combatEvent.Instructions.Add(new EMEVD.Instruction(2004, 16, new object[] { placement.EntityId }));
                    combatEvent.Instructions.Add(new EMEVD.Instruction(2004, 20, new object[] { placement.EntityId }));
                }
                combatEvent.Instructions.Add(IfDeadInstruction(
                    0,
                    placement.EntityId));
                if (chestMimicReward)
                {
                    // Keep checking until the mimic dies. This event must
                    // restart while the mimic is alive; otherwise an End
                    // event would perform its death check only once at load.
                    combatEvent.Instructions.Add(new EMEVD.Instruction(
                        2003,
                        36,
                        new object[] { placement.AwardItemLotId!.Value }));
                    combatEvent.Instructions.Add(IfDeadInstruction(
                        0,
                        placement.EntityId));
                    combatEvent.Instructions.Add(new EMEVD.Instruction(
                        2006,
                        2,
                        Array.Empty<object>()));
                }
                RegisterCustomEvent(combatEvent);
            }
            for (var i = 0; i < butterflyRecoveryMap.Length; i++)
            {
                var placement = butterflyRecoveryMap[i];
                var recovery = new EMEVD.Event(nextCustomEventId++, EMEVD.Event.RestBehaviorType.Restart);
                recovery.Instructions.Add(IfBackreadEnabledInstruction(placement.EntityId));
                recovery.Instructions.Add(new EMEVD.Instruction(2004, 10, new object[] { placement.EntityId, 0 }));
                var belowFloor = new byte[12];
                belowFloor[0] = 1;
                belowFloor[1] = 1;
                BitConverter.GetBytes(placement.EntityId).CopyTo(belowFloor, 4);
                BitConverter.GetBytes(butterflyRecoveryBase + i * 2).CopyTo(belowFloor, 8);
                recovery.Instructions.Add(new EMEVD.Instruction(3, 2, belowFloor));
                recovery.Instructions.Add(IfAliveInstruction(1, placement.EntityId));
                recovery.Instructions.Add(new EMEVD.Instruction(0, 0, new byte[] { 0, 1, 1, 0 }));
                recovery.Instructions.Add(new EMEVD.Instruction(2004, 1, new object[] { placement.EntityId, 0 }));
                recovery.Instructions.Add(new EMEVD.Instruction(2004, 41,
                    new object[] { placement.EntityId, 1, butterflyRecoveryBase + i * 2 + 1, -1 }));
                recovery.Instructions.Add(new EMEVD.Instruction(2004, 13,
                    new object[] { placement.EntityId, butterflyRecoveryBase + i * 2 + 1 }));
                recovery.Instructions.Add(new EMEVD.Instruction(2004, 10, new object[] { placement.EntityId, 0 }));
                recovery.Instructions.Add(ClearSpecialStandbyInstruction(placement.EntityId));
                recovery.Instructions.Add(new EMEVD.Instruction(2004, 1, new object[] { placement.EntityId, 1 }));
                recovery.Instructions.Add(new EMEVD.Instruction(2004, 20, new object[] { placement.EntityId }));
                recovery.Instructions.Add(new EMEVD.Instruction(1001, 0, new object[] { 1f }));
                recovery.Instructions.Add(new EMEVD.Instruction(1000, 4, new object[] { 1 }));
                RegisterCustomEvent(recovery);
            }
            var asylumGwyndolin = mapGroup.FirstOrDefault(placement =>
                placement.SlotId == "m18_01_00_00:c2232_0000" &&
                placement.TargetModelName == "c5320");
            if (asylumGwyndolin != null)
            {
                var teleport = new EMEVD.Event(nextCustomEventId++,
                    EMEVD.Event.RestBehaviorType.Restart);
                foreach (var region in new[] { 1812980, 1812981 })
                {
                    // Vanilla Gwyndolin's event 11510450 waits for TAE 600
                    // to begin and finish before resolving its teleport.
                    foreach (var state in new[] { 0, 1 })
                    {
                        var args = new byte[16];
                        BitConverter.GetBytes(asylumGwyndolin.EntityId).CopyTo(args, 4);
                        BitConverter.GetBytes(600).CopyTo(args, 8);
                        BitConverter.GetBytes(state).CopyTo(args, 12);
                        teleport.Instructions.Add(new EMEVD.Instruction(4, 8, args));
                    }
                    teleport.Instructions.Add(new EMEVD.Instruction(2004, 41,
                        new object[] { asylumGwyndolin.EntityId, 1, region, -1 }));
                    teleport.Instructions.Add(new EMEVD.Instruction(2004, 13,
                        new object[] { asylumGwyndolin.EntityId, region }));
                    teleport.Instructions.Add(new EMEVD.Instruction(2004, 5,
                        new object[] { asylumGwyndolin.EntityId, 1 }));
                    teleport.Instructions.Add(new EMEVD.Instruction(2004, 1,
                        new object[] { asylumGwyndolin.EntityId, 1 }));
                    teleport.Instructions.Add(new EMEVD.Instruction(2004, 20,
                        new object[] { asylumGwyndolin.EntityId }));
                }
                RegisterCustomEvent(teleport);
            }
            var pinwheel = mapGroup.FirstOrDefault(placement =>
                placement.SlotId == "m14_00_00_00:c5280_0000" &&
                placement.TargetModelName == "c3320");
            if (pinwheel != null)
            {
                var teleport = new EMEVD.Event(nextCustomEventId++,
                    EMEVD.Event.RestBehaviorType.Restart);
                foreach (var region in new[] { 1402980, 1402981 })
                {
                    var trigger = new byte[16];
                    BitConverter.GetBytes(pinwheel.EntityId).CopyTo(trigger, 4);
                    BitConverter.GetBytes(600).CopyTo(trigger, 8);
                    trigger[12] = 1;
                    teleport.Instructions.Add(new EMEVD.Instruction(4, 8, trigger));
                    teleport.Instructions.Add(new EMEVD.Instruction(2004, 5,
                        new object[] { pinwheel.EntityId, 0 }));
                    teleport.Instructions.Add(new EMEVD.Instruction(1001, 0,
                        new object[] { 3.0f }));
                    teleport.Instructions.Add(new EMEVD.Instruction(2004, 41,
                        new object[] { pinwheel.EntityId, 1, region, -1 }));
                    teleport.Instructions.Add(new EMEVD.Instruction(2004, 13,
                        new object[] { pinwheel.EntityId, region }));
                    teleport.Instructions.Add(new EMEVD.Instruction(2004, 5,
                        new object[] { pinwheel.EntityId, 1 }));
                    teleport.Instructions.Add(ForceAnimationInstruction(pinwheel.EntityId, 7000, false));
                    teleport.Instructions.Add(new EMEVD.Instruction(2004, 1,
                        new object[] { pinwheel.EntityId, 1 }));
                    teleport.Instructions.Add(new EMEVD.Instruction(2004, 20,
                        new object[] { pinwheel.EntityId }));
                    var ended = (byte[])trigger.Clone();
                    ended[12] = 0;
                    teleport.Instructions.Add(new EMEVD.Instruction(4, 8, ended));
                }
                teleport.Instructions.Add(new EMEVD.Instruction(1000, 4, new object[] { 1 }));
                RegisterCustomEvent(teleport);
            }
            var artoriasButterfly = mapGroup.FirstOrDefault(placement =>
                placement.SlotId == "m12_01_00_00:c4100_0000" &&
                placement.TargetModelName == "c3230");
            if (artoriasButterfly != null)
            {
                var containment = new EMEVD.Event(nextCustomEventId++,
                    EMEVD.Event.RestBehaviorType.Restart);
                // Wait until the battle event has completed its opening and
                // health-bar sequence; never pull the boss in before the fog.
                containment.Instructions.Add(IfEventFlagEnabledInstruction(0, 11215013));
                var outside = new byte[12];
                outside[0] = 1;
                BitConverter.GetBytes(artoriasButterfly.EntityId).CopyTo(outside, 4);
                BitConverter.GetBytes(1212980).CopyTo(outside, 8);
                containment.Instructions.Add(new EMEVD.Instruction(3, 2, outside));
                containment.Instructions.Add(IfAliveInstruction(1, artoriasButterfly.EntityId));
                // IfConditionTrue(0, input_condition=1) uses packed byte
                // arguments; full-width integer arguments do not activate
                // the engine's condition group correctly.
                containment.Instructions.Add(new EMEVD.Instruction(0, 0,
                    new byte[] { 0, 1, 1, 0 }));
                containment.Instructions.Add(new EMEVD.Instruction(2004, 1,
                    new object[] { artoriasButterfly.EntityId, 0 }));
                containment.Instructions.Add(new EMEVD.Instruction(2004, 41,
                    new object[] { artoriasButterfly.EntityId, 1, 1212981, -1 }));
                containment.Instructions.Add(new EMEVD.Instruction(2004, 13,
                    new object[] { artoriasButterfly.EntityId, 1212981 }));
                containment.Instructions.Add(new EMEVD.Instruction(2004, 10,
                    new object[] { artoriasButterfly.EntityId, 0 }));
                containment.Instructions.Add(ClearSpecialStandbyInstruction(
                    artoriasButterfly.EntityId));
                containment.Instructions.Add(new EMEVD.Instruction(2004, 1,
                    new object[] { artoriasButterfly.EntityId, 1 }));
                containment.Instructions.Add(new EMEVD.Instruction(2004, 20,
                    new object[] { artoriasButterfly.EntityId }));
                containment.Instructions.Add(new EMEVD.Instruction(1000, 4, new object[] { 1 }));
                RegisterCustomEvent(containment);
            }
            if (wakeSecondGargoyle)
            {
                var wake = new EMEVD.Event(nextCustomEventId++, EMEVD.Event.RestBehaviorType.Restart);
                var flagOff = new byte[8];
                flagOff[0] = 1;
                BitConverter.GetBytes(3).CopyTo(flagOff, 4);
                wake.Instructions.Add(new EMEVD.Instruction(3, 0, flagOff));
                var lowHealth = new byte[16];
                lowHealth[0] = 1;
                BitConverter.GetBytes(1010800).CopyTo(lowHealth, 4);
                BitConverter.GetBytes(5).CopyTo(lowHealth, 8);
                BitConverter.GetBytes(0.6f).CopyTo(lowHealth, 12);
                wake.Instructions.Add(new EMEVD.Instruction(4, 2, lowHealth));
                wake.Instructions.Add(IfAliveInstruction(1, 1010801));
                wake.Instructions.Add(new EMEVD.Instruction(0, 0, new byte[] { 0, 1, 1, 0 }));
                // Let the original arrival sequence finish before retrying.
                wake.Instructions.Add(new EMEVD.Instruction(1001, 0, new object[] { 3f }));
                wake.Instructions.Add(ClearSpecialStandbyInstruction(1010801));
                wake.Instructions.Add(new EMEVD.Instruction(2004, 2, new object[] { 1010801, 6 }));
                wake.Instructions.Add(new EMEVD.Instruction(2004, 15, new object[] { 1010801, 0 }));
                wake.Instructions.Add(new EMEVD.Instruction(2004, 1, new object[] { 1010801, 1 }));
                wake.Instructions.Add(new EMEVD.Instruction(2004, 20, new object[] { 1010801 }));
                wake.Instructions.Add(IfDeadInstruction(0, 1010801));
                RegisterCustomEvent(wake);
            }
            if (recoverLordReward)
            {
                var reward = new EMEVD.Event(nextCustomEventId++, EMEVD.Event.RestBehaviorType.Restart);
                reward.Instructions.Add(IfEventFlagEnabledInstruction(0, lordReward.BossFlag));
                // Give the game's normal reward event time to complete first.
                reward.Instructions.Add(new EMEVD.Instruction(1001, 0, new object[] { 10f }));
                var unclaimed = new byte[8];
                BitConverter.GetBytes(lordClaimFlag).CopyTo(unclaimed, 4);
                reward.Instructions.Add(new EMEVD.Instruction(3, 0, unclaimed));
                reward.Instructions.Add(new EMEVD.Instruction(2003, 36, new object[] { lordReward.Lot }));
                reward.Instructions.Add(IfEventFlagEnabledInstruction(0, lordClaimFlag));
                RegisterCustomEvent(reward);
            }
            if (protectQuelaagFireKeeper)
            {
                const int fireKeeperEntityId = 1400700;
                var visibilityEvent = new EMEVD.Event(
                    nextCustomEventId++,
                    EMEVD.Event.RestBehaviorType.Restart);
                visibilityEvent.Instructions.Add(IfAliveInstruction(
                    0,
                    fireKeeperEntityId));
                visibilityEvent.Instructions.Add(SetBackreadInstruction(
                    fireKeeperEntityId,
                    true));
                visibilityEvent.Instructions.Add(SetAnimationsInstruction(
                    fireKeeperEntityId,
                    true));
                visibilityEvent.Instructions.Add(new EMEVD.Instruction(
                    2004,
                    5,
                    new object[] { fireKeeperEntityId, 1 }));
                visibilityEvent.Instructions.Add(new EMEVD.Instruction(
                    1001,
                    0,
                    new object[] { 1.0f }));
                visibilityEvent.Instructions.Add(new EMEVD.Instruction(
                    1000,
                    4,
                    Array.Empty<object>()));
                RegisterCustomEvent(visibilityEvent);
            }
        }
        foreach (var entry in emevd.Events)
        {
            for (var index = 0; index < entry.Instructions.Count; index++)
            {
                var instruction = entry.Instructions[index];
                if (instruction.Bank != 2003 ||
                    instruction.ID != 11 ||
                    instruction.ArgData.Length != 12)
                    continue;
                var entityId = BitConverter.ToInt32(instruction.ArgData, 4);
                var disabledPlacement = disabledMapPlacements.FirstOrDefault(
                    placement => placement.EntityId == entityId);
                if (disabledPlacement != null)
                {
                    RemoveEventInstruction(entry, index);
                    index--;
                    changed++;
                    continue;
                }
                if (!namesByEntity.TryGetValue(entityId, out var nameId))
                    continue;
                var nameBytes = BitConverter.GetBytes(nameId);
                if (instruction.ArgData[10] != nameBytes[0] ||
                    instruction.ArgData[11] != nameBytes[1])
                {
                    instruction.ArgData[10] = nameBytes[0];
                    instruction.ArgData[11] = nameBytes[1];
                    changed++;
                }
                if (!randomizedEntityIds.Contains(entityId))
                    continue;
                if (mapId == "m15_01_00_00" && mapGroup.Any(placement =>
                        placement.EntityId == entityId &&
                        placement.TargetModelName is "c2230" or "c2231" or "c2232"))
                {
                    // The arena can restore a boss's standby state during its
                    // intro or phase change, after the constructor wake-up.
                    InsertEventInstruction(entry, index + 1,
                        ClearSpecialStandbyInstruction(entityId));
                    index++;
                    changed++;
                }
                if (butterflyEntityIds.Contains(entityId))
                {
                    InsertEventInstruction(
                        entry,
                        index + 1,
                        new EMEVD.Instruction(
                            2004,
                            1,
                            new object[] { entityId, 0 }));
                    InsertEventInstruction(
                        entry,
                        index + 2,
                        new EMEVD.Instruction(
                            2004,
                            10,
                            new object[] { entityId, 0 }));
                    InsertEventInstruction(
                        entry,
                        index + 3,
                        ClearSpecialStandbyInstruction(entityId));
                    InsertEventInstruction(
                        entry,
                        index + 4,
                        new EMEVD.Instruction(
                            2004,
                            1,
                            new object[] { entityId, 1 }));
                    InsertEventInstruction(
                        entry,
                        index + 5,
                        new EMEVD.Instruction(
                            2004,
                            20,
                            new object[] { entityId }));
                    index += 5;
                    changed += 5;
                    continue;
                }
                var nextIsEnable =
                    index + 1 < entry.Instructions.Count &&
                    entry.Instructions[index + 1].Bank == 2004 &&
                    entry.Instructions[index + 1].ID == 1 &&
                    entry.Instructions[index + 1].ArgData.Length == 8 &&
                    BitConverter.ToInt32(
                        entry.Instructions[index + 1].ArgData, 0) == entityId &&
                    BitConverter.ToInt32(
                        entry.Instructions[index + 1].ArgData, 4) == 1;
                if (!nextIsEnable)
                {
                    InsertEventInstruction(
                        entry,
                        index + 1,
                        new EMEVD.Instruction(
                            2004,
                            1,
                            new object[] { entityId, 1 }));
                    changed++;
                }
                InsertEventInstruction(
                    entry,
                    index + 2,
                    new EMEVD.Instruction(
                        2004,
                        20,
                        new object[] { entityId }));
                if (mapId == "m14_00_00_00" && entityId == 1400800 &&
                    mapGroup.Any(placement => placement.EntityId == entityId &&
                        placement.TargetModelName is "c2230" or "c2231" or "c2232"))
                {
                    InsertEventInstruction(entry, index + 3,
                        new EMEVD.Instruction(1001, 0, new object[] { 1.0f }));
                    InsertEventInstruction(entry, index + 4,
                        ClearSpecialStandbyInstruction(entityId));
                    InsertEventInstruction(entry, index + 5,
                        new EMEVD.Instruction(2004, 1, new object[] { entityId, 1 }));
                    InsertEventInstruction(entry, index + 6,
                        new EMEVD.Instruction(2004, 20, new object[] { entityId }));
                    changed += 4;
                }
                index += 2;
                changed++;
            }
        }
        if (changed == 0)
            continue;

        var outputRelative = $"mod/{relativeSource}";
        var outputPath = Path.Combine(
            outputDirectory, outputRelative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        emevd.Write(outputPath);
        var verification = EMEVD.Read(outputPath);
        if (incompatibleRevivalEntities.Count > 0)
        {
            IEnumerable<int> RevivalTargets(EMEVD file) => file.Events
                .SelectMany(entry => entry.Instructions)
                .Where(instruction => instruction.Bank == 2000 && instruction.ID == 0 &&
                    instruction.ArgData.Length >= 12)
                .Select(instruction =>
                {
                    var eventId = BitConverter.ToInt32(instruction.ArgData, 4);
                    var offset = mapId == "m13_00_00_00" && eventId == 11305100 ? 12 :
                        mapId == "m13_01_00_00" && eventId == 11315350 ? 8 : -1;
                    return offset >= 0 && instruction.ArgData.Length >= offset + 4
                        ? BitConverter.ToInt32(instruction.ArgData, offset) : -1;
                })
                .Where(entity => entity >= 0);
            var originalTargets = RevivalTargets(EMEVD.Read(sourcePath)).ToLookup(entity => entity);
            var actualTargets = RevivalTargets(verification).ToLookup(entity => entity);
            foreach (var group in originalTargets)
            {
                var expected = incompatibleRevivalEntities.Contains(group.Key) ? 0 : group.Count();
                if (actualTargets[group.Key].Count() != expected)
                    throw new InvalidDataException($"Skeleton revival event mismatch for {group.Key} in {mapId}.");
            }
        }
        if (mapId == "m15_00_00_00" && mapGroup.Any(placement =>
                placement.SlotId == "m15_00_00_00:c2320_0000" &&
                placement.TargetModelName != "c2320"))
        {
            foreach (var eventId in new[] { 11505351, 11505352, 11505353 })
            {
                var entry = verification.Events.Single(value => value.ID == eventId);
                if (entry.Instructions.Count != 1 || entry.Instructions[0].Bank != 1000 ||
                    entry.Instructions[0].ID != 4)
                    throw new InvalidDataException($"Iron Golem-specific event {eventId} remained active.");
            }
        }
        if (mapId == "m16_00_00_00")
        {
            var disabledWisps = disabledMapPlacements
                .Where(placement => placement.TargetModelName == "c3501")
                .Select(placement => placement.EntityId).ToHashSet();
            var constructor = verification.Events.Single(entry => entry.ID == 0);
            foreach (var ins in constructor.Instructions.Where(ins =>
                         ins.Bank == 2000 && ins.ID == 0 && ins.ArgData.Length >= 12))
            {
                var eventId = BitConverter.ToInt32(ins.ArgData, 4);
                var offset = eventId == 11605200 ? 12 : eventId == 11605250 ? 8 : -1;
                if (offset >= 0 && ins.ArgData.Length >= offset + 4 &&
                    disabledWisps.Contains(BitConverter.ToInt32(ins.ArgData, offset)))
                    throw new InvalidDataException("Replaced Mass of Souls wisp event remained active.");
            }
        }
        if (mapId == "m14_00_00_00" && mapGroup.Any(placement =>
                placement.EntityId == 1400800 &&
                placement.TargetModelName is "c2230" or "c2231" or "c2232"))
        {
            var hasRetry = verification.Events.Any(entry =>
                entry.Instructions.Select((instruction, index) => (instruction, index)).Any(pair =>
                    pair.instruction.Bank == 2003 && pair.instruction.ID == 11 &&
                    pair.instruction.ArgData.Length == 12 &&
                    BitConverter.ToInt32(pair.instruction.ArgData, 4) == 1400800 &&
                    pair.index + 6 < entry.Instructions.Count &&
                    entry.Instructions[pair.index + 3].Bank == 1001 &&
                    entry.Instructions[pair.index + 4].Bank == 2004 &&
                    entry.Instructions[pair.index + 4].ID == 9 &&
                    entry.Instructions[pair.index + 5].Bank == 2004 &&
                    entry.Instructions[pair.index + 5].ID == 1 &&
                    entry.Instructions[pair.index + 6].Bank == 2004 &&
                    entry.Instructions[pair.index + 6].ID == 20));
            if (!hasRetry)
                throw new InvalidDataException("Quelaag arena Asylum Demon combat retry did not persist.");
        }
        if (mapId == "m18_01_00_00" && mapGroup.Any(placement =>
                placement.SlotId == "m18_01_00_00:c2232_0000" &&
                placement.TargetModelName == "c5320"))
        {
            var teleport = verification.Events.SingleOrDefault(entry =>
                entry.Instructions.Count == 14 &&
                new[] { 1812980, 1812981 }.All(region =>
                    entry.Instructions.Any(instruction => instruction.Bank == 2004 &&
                        instruction.ID == 41 && instruction.ArgData.Length >= 12 &&
                        BitConverter.ToInt32(instruction.ArgData, 0) == 1810800 &&
                        BitConverter.ToInt32(instruction.ArgData, 8) == region)));
            if (teleport == null || teleport.RestBehavior != EMEVD.Event.RestBehaviorType.Restart ||
                !verification.Events.Single(entry => entry.ID == 0).Instructions.Any(instruction =>
                    instruction.Bank == 2000 && instruction.ID == 0 && instruction.ArgData.Length >= 8 &&
                    BitConverter.ToInt32(instruction.ArgData, 4) == teleport.ID))
                throw new InvalidDataException("Asylum Gwyndolin teleport event did not persist.");
        }
        if (patchAsylumIntro)
        {
            var intro = verification.Events.Single(entry => entry.ID == 11810310);
            var terminalIndex = intro.Instructions.FindLastIndex(instruction =>
                instruction.Bank == 2006 && instruction.ID == 2);
            var enableIndex = intro.Instructions.FindIndex(instruction =>
                instruction.Bank == 2004 &&
                instruction.ID == 1 &&
                instruction.ArgData.Length == 8 &&
                BitConverter.ToInt32(instruction.ArgData, 0) == 1810800 &&
                BitConverter.ToInt32(instruction.ArgData, 4) == 1);
            if (intro.Instructions.Any(instruction =>
                    instruction.ArgData.Length >= 4 &&
                    BitConverter.ToInt32(instruction.ArgData, 0) == 1810800 &&
                    ((instruction.Bank == 2004 &&
                      instruction.ID is 8 or 9 or 10 or 21 or 41) ||
                     (instruction.Bank == 2003 && instruction.ID == 18))) ||
                enableIndex < 0 ||
                terminalIndex < 0 ||
                enableIndex >= terminalIndex)
            {
                throw new InvalidDataException(
                    "Randomized Asylum boss intro did not persist safely.");
            }
        }
        if (mapId == "m10_02_00_00" && recoveryFlagRemaps.Count > 0)
        {
            var recoveryEvent = verification.Events.Single(entry => entry.ID == 50);
            foreach (var (sourceFlag, targetFlag) in recoveryFlagRemaps)
            {
                if (!recoveryEvent.Instructions.Any(instruction =>
                        instruction.Bank == 2000 && instruction.ID == 0 &&
                        instruction.ArgData.Length >= 28 &&
                        BitConverter.ToInt32(instruction.ArgData, 4) == 11020800 &&
                        BitConverter.ToInt32(instruction.ArgData, 8) == targetFlag))
                {
                    throw new InvalidDataException(
                        $"Firelink recovery flag {sourceFlag} did not redirect " +
                        $"to randomized location flag {targetFlag}.");
                }
            }
        }
        if (mapId == "m18_01_00_00")
        {
            var secondVisitEntityIds = allEnemyPlacements
                .Where(placement =>
                    placement.MapId == mapId &&
                    placement.EntityId is >= 1810200 and <= 1810213)
                .Select(placement => placement.EntityId)
                .ToHashSet();
            if (secondVisitEntityIds.Count > 0)
            {
                var lifecycle = verification.Events.Single(entry =>
                    entry.ID == 11810350);
                foreach (var entityId in secondVisitEntityIds)
                {
                    bool HasState(int state) =>
                        lifecycle.Instructions.Any(instruction =>
                            instruction.Bank == 2004 &&
                            instruction.ID == 5 &&
                            instruction.ArgData.Length >= 8 &&
                            BitConverter.ToInt32(
                                instruction.ArgData, 0) == entityId &&
                            BitConverter.ToInt32(
                                instruction.ArgData, 4) == state);
                    if (!HasState(0) || !HasState(1))
                        throw new InvalidDataException(
                            $"Second-visit Asylum lifecycle was lost for " +
                            $"entity {entityId}.");
                }
            }
        }
        if (preserveBedFloor && mapId == "m14_01_00_00")
        {
            var constructor = verification.Events.Single(entry => entry.ID == 0);
            var obsoleteFloorEvents = new HashSet<int>
            {
                11410200, 11410201, 11410250,
            };
            if (constructor.Instructions.Any(instruction =>
                    instruction.Bank == 2000 &&
                    instruction.ID == 0 &&
                    instruction.ArgData.Length >= 8 &&
                    obsoleteFloorEvents.Contains(
                        BitConverter.ToInt32(instruction.ArgData, 4))))
            {
                throw new InvalidDataException(
                    "Bed of Chaos floor-break events remained initialized.");
            }
            var floorObjectIds = Enumerable.Range(1411200, 5)
                .Concat(Enumerable.Range(1411210, 13))
                .Concat(Enumerable.Range(1411250, 48))
                .ToHashSet();
            var floorEvent = verification.Events.SingleOrDefault(entry =>
                entry.Instructions.Count == floorObjectIds.Count * 3 &&
                floorObjectIds.All(entityId =>
                    entry.Instructions.Any(instruction =>
                        instruction.Bank == 2005 &&
                        instruction.ID == 13 &&
                        instruction.ArgData.Length >= 8 &&
                        BitConverter.ToInt32(instruction.ArgData, 0) == entityId &&
                        BitConverter.ToInt32(instruction.ArgData, 4) == 1)));
            if (floorEvent == null ||
                !constructor.Instructions.Any(instruction =>
                    instruction.Bank == 2000 &&
                    instruction.ID == 0 &&
                    instruction.ArgData.Length >= 8 &&
                    BitConverter.ToInt32(instruction.ArgData, 4) == floorEvent.ID))
            {
                throw new InvalidDataException(
                    "The protected Bed of Chaos floor event did not persist.");
            }
        }
        if (!preserveBedFloor && mapId == "m14_01_00_00" &&
            mapGroup.Any(placement =>
                placement.SlotId == "m14_01_00_00:c5401_0000"))
        {
            var constructor = verification.Events.Single(entry => entry.ID == 0);
            var vanillaFloorEvents = new HashSet<int>
            {
                11410200, 11410201, 11410250,
            };
            var initializedFloorEvents = constructor.Instructions
                .Where(instruction =>
                    instruction.Bank == 2000 &&
                    instruction.ID == 0 &&
                    instruction.ArgData.Length >= 8)
                .Select(instruction =>
                    BitConverter.ToInt32(instruction.ArgData, 4))
                .ToHashSet();
            if (!vanillaFloorEvents.IsSubsetOf(initializedFloorEvents))
            {
                throw new InvalidDataException(
                    "Vanilla Bed of Chaos floor-break events were not preserved.");
            }
        }
        if (passiveMapPlacements.Count > 0 ||
            deferredMapPlacements.Count > 0 ||
            containedMapPlacements.Count > 0 ||
            staticBridgeMapPlacements.Count > 0 ||
            disabledMapPlacements.Count > 0 ||
            forceCombatMapPlacements.Count > 0 ||
            butterflyRecoveryMap.Length > 0 ||
            visiblePriscillaMapPlacements.Count > 0 ||
            protectQuelaagFireKeeper || wakeSecondGargoyle || recoverLordReward)
        {
            var constructor = verification.Events.Single(entry => entry.ID == 0);
            var nextCustomEventId = customEventBase;
            bool IsInitialized(int eventId) =>
                constructor.Instructions.Any(instruction =>
                    instruction.Bank == 2000 &&
                    instruction.ID == 0 &&
                    instruction.ArgData.Length >= 8 &&
                    BitConverter.ToInt32(instruction.ArgData, 4) == eventId);
            foreach (var placement in passiveMapPlacements
                         .OrderBy(placement => placement.EntityId))
            {
                var eventId = nextCustomEventId++;
                var passiveEvent = verification.Events.Single(entry =>
                    entry.ID == eventId);
                var attackedIndex = placement.HoldAiUntilAttacked ? 3 : 4;
                var parishDemon = placement.SlotId == "m10_01_00_00:c2300_0000";
                var allegianceIndex = attackedIndex + (parishDemon ? 3 : 1);
                var standbyIndex = allegianceIndex + 1;
                var clearTargetIndex = allegianceIndex + 2;
                var enableAiIndex = allegianceIndex + 3;
                var replanIndex = allegianceIndex + 4;
                var deadIndex = allegianceIndex + 5;
                if (passiveEvent.RestBehavior !=
                        EMEVD.Event.RestBehaviorType.Restart ||
                    passiveEvent.Instructions.Count != deadIndex + 1 ||
                    passiveEvent.Instructions[0].Bank != 2004 ||
                    passiveEvent.Instructions[0].ID != 1 ||
                    BitConverter.ToInt32(
                        passiveEvent.Instructions[0].ArgData, 4) != 0 ||
                    BitConverter.ToInt32(
                        passiveEvent.Instructions[0].ArgData, 0) !=
                        placement.EntityId ||
                    passiveEvent.Instructions[1].Bank != 2004 ||
                    passiveEvent.Instructions[1].ID != 16 ||
                    BitConverter.ToInt32(
                        passiveEvent.Instructions[1].ArgData, 0) !=
                        placement.EntityId ||
                    passiveEvent.Instructions[2].Bank != 2004 ||
                    passiveEvent.Instructions[2].ID != 20 ||
                    BitConverter.ToInt32(
                        passiveEvent.Instructions[2].ArgData, 0) !=
                        placement.EntityId ||
                    (!placement.HoldAiUntilAttacked &&
                     (passiveEvent.Instructions[3].Bank != 2004 ||
                      passiveEvent.Instructions[3].ID != 1 ||
                      BitConverter.ToInt32(
                          passiveEvent.Instructions[3].ArgData, 0) !=
                          placement.EntityId ||
                      BitConverter.ToInt32(
                          passiveEvent.Instructions[3].ArgData, 4) != 1)) ||
                    passiveEvent.Instructions[attackedIndex].Bank != 4 ||
                    passiveEvent.Instructions[attackedIndex].ID != 1 ||
                    passiveEvent.Instructions[attackedIndex].ArgData[0] != (parishDemon ? 255 : 0) ||
                    BitConverter.ToInt32(
                        passiveEvent.Instructions[attackedIndex].ArgData, 4) !=
                        placement.EntityId ||
                    BitConverter.ToInt32(
                        passiveEvent.Instructions[attackedIndex].ArgData, 8) != 10_000 ||
                    (parishDemon &&
                     (passiveEvent.Instructions[attackedIndex + 1].Bank != 3 ||
                      passiveEvent.Instructions[attackedIndex + 1].ID != 3 ||
                      passiveEvent.Instructions[attackedIndex + 1].ArgData[0] != 255 ||
                      BitConverter.ToSingle(passiveEvent.Instructions[attackedIndex + 1].ArgData, 12) != 6f ||
                      !passiveEvent.Instructions[attackedIndex + 2].ArgData.SequenceEqual(
                          new byte[] { 0, 1, 255, 0 }))) ||
                    passiveEvent.Instructions[allegianceIndex].Bank != 2004 ||
                    passiveEvent.Instructions[allegianceIndex].ID != 2 ||
                    BitConverter.ToInt32(
                        passiveEvent.Instructions[allegianceIndex].ArgData, 0) !=
                        placement.EntityId ||
                    BitConverter.ToInt32(
                        passiveEvent.Instructions[allegianceIndex].ArgData, 4) != 6 ||
                    passiveEvent.Instructions[standbyIndex].Bank != 2004 ||
                    passiveEvent.Instructions[standbyIndex].ID != 9 ||
                    passiveEvent.Instructions[clearTargetIndex].Bank != 2004 ||
                    passiveEvent.Instructions[clearTargetIndex].ID != 16 ||
                    passiveEvent.Instructions[enableAiIndex].Bank != 2004 ||
                    passiveEvent.Instructions[enableAiIndex].ID != 1 ||
                    BitConverter.ToInt32(
                        passiveEvent.Instructions[enableAiIndex].ArgData, 4) != 1 ||
                    passiveEvent.Instructions[replanIndex].Bank != 2004 ||
                    passiveEvent.Instructions[replanIndex].ID != 20 ||
                    passiveEvent.Instructions[deadIndex].Bank != 4 ||
                    passiveEvent.Instructions[deadIndex].ID != 0 ||
                    BitConverter.ToInt32(
                        passiveEvent.Instructions[deadIndex].ArgData, 4) !=
                        placement.EntityId ||
                    passiveEvent.Instructions[deadIndex].ArgData[8] != 1 ||
                    !IsInitialized(eventId))
                {
                    throw new InvalidDataException(
                        $"Passive-until-attacked event did not persist for " +
                        $"{placement.SlotId}.");
                }
            }
            foreach (var placement in deferredMapPlacements
                         .OrderBy(placement => placement.EntityId))
            {
                var eventId = nextCustomEventId++;
                var activation = verification.Events.Single(entry =>
                    entry.ID == eventId);
                var warpOffset = placement.ActivationWarpRegionId.HasValue ? 2 : 0;
                var standbyIndex = 4 + warpOffset;
                var allegianceIndex = 5 + warpOffset;
                var enableCharacterIndex = 6 + warpOffset;
                var enableAiIndex = 7 + warpOffset;
                var replanIndex = 8 + warpOffset;
                var deadIndex = 9 + warpOffset;
                if (activation.RestBehavior !=
                        EMEVD.Event.RestBehaviorType.Restart ||
                    activation.Instructions.Count != 10 + warpOffset ||
                    activation.Instructions[0].Bank != 2004 ||
                    activation.Instructions[0].ID != 5 ||
                    BitConverter.ToInt32(
                        activation.Instructions[0].ArgData, 4) != 0 ||
                    activation.Instructions[1].Bank != 2004 ||
                    activation.Instructions[1].ID != 1 ||
                    BitConverter.ToInt32(
                        activation.Instructions[1].ArgData, 4) != 0 ||
                    activation.Instructions[2].Bank != 2004 ||
                    activation.Instructions[2].ID != 16 ||
                    activation.Instructions[3].Bank != 3 ||
                    activation.Instructions[3].ID != 2 ||
                    BitConverter.ToInt32(
                        activation.Instructions[3].ArgData, 8) !=
                        placement.ActivationRegionId ||
                    (placement.ActivationWarpRegionId.HasValue &&
                     (activation.Instructions[4].Bank != 2004 ||
                      activation.Instructions[4].ID != 41 ||
                      BitConverter.ToInt32(
                          activation.Instructions[4].ArgData, 8) !=
                          placement.ActivationWarpRegionId ||
                      activation.Instructions[5].Bank != 2004 ||
                      activation.Instructions[5].ID != 13 ||
                      BitConverter.ToInt32(
                          activation.Instructions[5].ArgData, 4) !=
                          placement.ActivationWarpRegionId)) ||
                    activation.Instructions[standbyIndex].Bank != 2004 ||
                    activation.Instructions[standbyIndex].ID != 9 ||
                    activation.Instructions[allegianceIndex].Bank != 2004 ||
                    activation.Instructions[allegianceIndex].ID != 2 ||
                    BitConverter.ToInt32(
                        activation.Instructions[allegianceIndex].ArgData, 4) != 6 ||
                    activation.Instructions[enableCharacterIndex].Bank != 2004 ||
                    activation.Instructions[enableCharacterIndex].ID != 5 ||
                    BitConverter.ToInt32(
                        activation.Instructions[enableCharacterIndex].ArgData,
                        4) != 1 ||
                    activation.Instructions[enableAiIndex].Bank != 2004 ||
                    activation.Instructions[enableAiIndex].ID != 1 ||
                    BitConverter.ToInt32(
                        activation.Instructions[enableAiIndex].ArgData, 4) != 1 ||
                    activation.Instructions[replanIndex].Bank != 2004 ||
                    activation.Instructions[replanIndex].ID != 20 ||
                    activation.Instructions[deadIndex].Bank != 4 ||
                    activation.Instructions[deadIndex].ID != 0 ||
                    !IsInitialized(eventId))
                {
                    throw new InvalidDataException(
                        $"Deferred boss activation did not persist for " +
                        $"{placement.SlotId}.");
                }

                var watchdogEventId = nextCustomEventId++;
                var watchdog = verification.Events.Single(entry =>
                    entry.ID == watchdogEventId);
                if (watchdog.RestBehavior !=
                        EMEVD.Event.RestBehaviorType.Restart ||
                    watchdog.Instructions.Count != 18 ||
                    watchdog.Instructions[0].Bank != 3 ||
                    watchdog.Instructions[0].ID != 2 ||
                    BitConverter.ToInt32(
                        watchdog.Instructions[0].ArgData, 8) !=
                        placement.ActivationRegionId ||
                    watchdog.Instructions[1].Bank != 1001 ||
                    watchdog.Instructions[1].ID != 0 ||
                    watchdog.Instructions[2].Bank != 2004 ||
                    watchdog.Instructions[2].ID != 9 ||
                    watchdog.Instructions[3].Bank != 2004 ||
                    watchdog.Instructions[3].ID != 2 ||
                    BitConverter.ToInt32(
                        watchdog.Instructions[3].ArgData, 4) != 6 ||
                    watchdog.Instructions[4].Bank != 2004 ||
                    watchdog.Instructions[4].ID != 5 ||
                    BitConverter.ToInt32(
                        watchdog.Instructions[4].ArgData, 4) != 1 ||
                    watchdog.Instructions[5].Bank != 2004 ||
                    watchdog.Instructions[5].ID != 1 ||
                    BitConverter.ToInt32(
                        watchdog.Instructions[5].ArgData, 4) != 1 ||
                    watchdog.Instructions[6].Bank != 2004 ||
                    watchdog.Instructions[6].ID != 20 ||
                    watchdog.Instructions[7].Bank != 4 ||
                    watchdog.Instructions[7].ID != 1 ||
                    watchdog.Instructions[8].Bank != 3 ||
                    watchdog.Instructions[8].ID != 3 ||
                    BitConverter.ToSingle(watchdog.Instructions[8].ArgData, 12) != 12f ||
                    !watchdog.Instructions[10].ArgData.SequenceEqual(new byte[] { 1, 1, 255, 0 }) ||
                    !watchdog.Instructions[11].ArgData.SequenceEqual(new byte[] { 0, 1, 1, 0 }) ||
                    watchdog.Instructions[17].Bank != 4 ||
                    watchdog.Instructions[17].ID != 0 ||
                    BitConverter.ToInt32(
                        watchdog.Instructions[17].ArgData, 4) !=
                        placement.EntityId ||
                    !IsInitialized(watchdogEventId))
                {
                    throw new InvalidDataException(
                        $"Deferred boss combat watchdog did not persist for " +
                        $"{placement.SlotId}.");
                }
            }
            foreach (var placement in containedMapPlacements
                         .OrderBy(placement => placement.EntityId))
            {
                var eventId = nextCustomEventId++;
                var combatEvent = verification.Events.Single(entry =>
                    entry.ID == eventId);
                if (combatEvent.RestBehavior !=
                        EMEVD.Event.RestBehaviorType.Restart ||
                    combatEvent.Instructions.Count != 18 ||
                    combatEvent.Instructions[0].Bank != 2004 ||
                    combatEvent.Instructions[0].ID != 1 ||
                    BitConverter.ToInt32(
                        combatEvent.Instructions[0].ArgData, 4) != 0 ||
                    combatEvent.Instructions[3].Bank != 3 ||
                    combatEvent.Instructions[3].ID != 2 ||
                    combatEvent.Instructions[3].ArgData[1] != 1 ||
                    BitConverter.ToInt32(
                        combatEvent.Instructions[3].ArgData, 8) !=
                        placement.CombatRegionId ||
                    combatEvent.Instructions[4].Bank != 2004 ||
                    combatEvent.Instructions[4].ID != 9 ||
                    combatEvent.Instructions[5].Bank != 2004 ||
                    combatEvent.Instructions[5].ID != 2 ||
                    BitConverter.ToInt32(
                        combatEvent.Instructions[5].ArgData, 4) != 6 ||
                    combatEvent.Instructions[6].Bank != 2004 ||
                    combatEvent.Instructions[6].ID != 1 ||
                    BitConverter.ToInt32(
                        combatEvent.Instructions[6].ArgData, 4) != 1 ||
                    combatEvent.Instructions[7].Bank != 2004 ||
                    combatEvent.Instructions[7].ID != 20 ||
                    combatEvent.Instructions[8].Bank != 3 ||
                    combatEvent.Instructions[8].ID != 0 ||
                    BitConverter.ToInt32(
                        combatEvent.Instructions[8].ArgData, 4) !=
                        placement.CombatPauseFlagId ||
                    combatEvent.Instructions[9].Bank != 2004 ||
                    combatEvent.Instructions[9].ID != 1 ||
                    BitConverter.ToInt32(
                        combatEvent.Instructions[9].ArgData, 4) != 0 ||
                    combatEvent.Instructions[10].Bank != 2004 ||
                    combatEvent.Instructions[10].ID != 16 ||
                    combatEvent.Instructions[11].Bank != 2004 ||
                    combatEvent.Instructions[11].ID != 20 ||
                    combatEvent.Instructions[12].Bank != 3 ||
                    combatEvent.Instructions[12].ID != 0 ||
                    BitConverter.ToInt32(
                        combatEvent.Instructions[12].ArgData, 4) !=
                        placement.CombatReentryFlagId ||
                    combatEvent.Instructions[13].Bank != 2004 ||
                    combatEvent.Instructions[13].ID != 9 ||
                    combatEvent.Instructions[14].Bank != 2004 ||
                    combatEvent.Instructions[14].ID != 2 ||
                    BitConverter.ToInt32(
                        combatEvent.Instructions[14].ArgData, 4) != 6 ||
                    combatEvent.Instructions[15].Bank != 2004 ||
                    combatEvent.Instructions[15].ID != 1 ||
                    BitConverter.ToInt32(
                        combatEvent.Instructions[15].ArgData, 4) != 1 ||
                    combatEvent.Instructions[16].Bank != 2004 ||
                    combatEvent.Instructions[16].ID != 20 ||
                    combatEvent.Instructions[17].Bank != 4 ||
                    combatEvent.Instructions[17].ID != 0 ||
                    !IsInitialized(eventId))
                {
                    throw new InvalidDataException(
                        $"Contained boss combat event did not persist for " +
                        $"{placement.SlotId}.");
                }
            }
            foreach (var placement in staticBridgeMapPlacements
                         .OrderBy(placement => placement.EntityId))
            {
                var eventId = nextCustomEventId++;
                var staticEvent = verification.Events.Single(entry =>
                    entry.ID == eventId);
                var expectedInstructionCount =
                    placement.AwardItemLotId.HasValue ? 13 : 11;
                if (staticEvent.Instructions.Count != expectedInstructionCount ||
                    staticEvent.Instructions[0].Bank != 1003 ||
                    staticEvent.Instructions[0].ID != 1 ||
                    BitConverter.ToInt32(staticEvent.Instructions[0].ArgData, 4) != 11010900 ||
                    staticEvent.Instructions[1].Bank != 2004 ||
                    staticEvent.Instructions[1].ID != 5 ||
                    BitConverter.ToInt32(
                        staticEvent.Instructions[1].ArgData, 4) != 1 ||
                    staticEvent.Instructions[6].ID != 1 ||
                    BitConverter.ToInt32(
                        staticEvent.Instructions[6].ArgData, 4) != 1 ||
                    staticEvent.Instructions[7].Bank != 2004 ||
                    staticEvent.Instructions[7].ID != 2 ||
                    BitConverter.ToInt32(
                        staticEvent.Instructions[7].ArgData, 4) != 6 ||
                    (placement.AwardItemLotId.HasValue &&
                     (staticEvent.Instructions[10].Bank != 4 ||
                      staticEvent.Instructions[10].ID != 0 ||
                      staticEvent.Instructions[11].Bank != 2003 ||
                      staticEvent.Instructions[11].ID != 36 ||
                      BitConverter.ToInt32(
                          staticEvent.Instructions[11].ArgData, 0) !=
                          placement.AwardItemLotId.Value)) ||
                    !IsInitialized(eventId))
                {
                    throw new InvalidDataException(
                        $"Static bridge dragon event did not persist for " +
                        $"{placement.SlotId}.");
                }
                var deathEvent = verification.Events.Single(entry => entry.ID == 11010900);
                if (deathEvent.Instructions.Count != 6 ||
                    deathEvent.Instructions[5].Bank != 4 ||
                    deathEvent.Instructions[5].ID != 0 ||
                    BitConverter.ToInt32(deathEvent.Instructions[5].ArgData, 4) != placement.EntityId)
                    throw new InvalidDataException("Hellkite death persistence event did not persist.");
            }
            foreach (var placement in visiblePriscillaMapPlacements
                         .OrderBy(placement => placement.EntityId))
            {
                var eventId = nextCustomEventId++;
                var visibilityEvent = verification.Events.Single(entry =>
                    entry.ID == eventId);
                if (visibilityEvent.RestBehavior !=
                        EMEVD.Event.RestBehaviorType.Restart ||
                    visibilityEvent.Instructions.Count != 4 ||
                    visibilityEvent.Instructions[0].Bank != 4 ||
                    visibilityEvent.Instructions[0].ID != 5 ||
                    BitConverter.ToInt32(
                        visibilityEvent.Instructions[0].ArgData, 4) !=
                        placement.EntityId ||
                    BitConverter.ToInt32(
                        visibilityEvent.Instructions[0].ArgData, 8) != 5162 ||
                    visibilityEvent.Instructions[0].ArgData[12] != 1 ||
                    visibilityEvent.Instructions[1].Bank != 2004 ||
                    visibilityEvent.Instructions[1].ID != 21 ||
                    BitConverter.ToInt32(
                        visibilityEvent.Instructions[1].ArgData, 4) != 5162 ||
                    visibilityEvent.Instructions[2].Bank != 2004 ||
                    visibilityEvent.Instructions[2].ID != 20 ||
                    visibilityEvent.Instructions[3].Bank != 1000 ||
                    visibilityEvent.Instructions[3].ID != 4 ||
                    !IsInitialized(eventId))
                {
                    throw new InvalidDataException(
                        $"Portable Priscilla visibility event did not persist " +
                        $"for {placement.SlotId}.");
                }
            }
            foreach (var placement in disabledMapPlacements
                         .OrderBy(placement => placement.EntityId))
            {
                var eventId = nextCustomEventId++;
                var disableEvent = verification.Events.Single(entry =>
                    entry.ID == eventId);
                var expectedInstructionCount =
                    placement.KillDisabledEntity ? 3 : 2;
                if (disableEvent.RestBehavior !=
                        EMEVD.Event.RestBehaviorType.Restart ||
                    disableEvent.Instructions.Count != expectedInstructionCount ||
                    disableEvent.Instructions.Take(2).Any(instruction =>
                        instruction.Bank != 2004 ||
                        instruction.ID is not (1 or 5) ||
                        BitConverter.ToInt32(instruction.ArgData, 4) != 0) ||
                    (placement.KillDisabledEntity &&
                     (disableEvent.Instructions[2].Bank != 2004 ||
                      disableEvent.Instructions[2].ID != 4 ||
                      BitConverter.ToInt32(
                          disableEvent.Instructions[2].ArgData, 0) !=
                          placement.EntityId)) ||
                    !IsInitialized(eventId))
                {
                    throw new InvalidDataException(
                        $"Disabled auxiliary event did not persist for " +
                        $"{placement.SlotId}.");
                }
            }
            foreach (var placement in forceCombatMapPlacements
                         .OrderBy(placement => placement.EntityId))
            {
                var eventId = nextCustomEventId++;
                var combatEvent = verification.Events.Single(entry =>
                    entry.ID == eventId);
                var revisitOffset = mapId == "m18_01_00_00" &&
                    placement.EntityId is >= 1810200 and <= 1810213 ? 1 : 0;
                if (revisitOffset == 1 &&
                    (combatEvent.Instructions.Count == 0 ||
                     combatEvent.Instructions[0].Bank != 3 ||
                     combatEvent.Instructions[0].ID != 0 ||
                     combatEvent.Instructions[0].ArgData[1] != 1 ||
                     BitConverter.ToInt32(combatEvent.Instructions[0].ArgData, 4) != 11810000))
                    throw new InvalidDataException("Asylum revisit combat guard did not persist.");
                var backreadOffset = placement.TargetModelName is "c2670" or "c2680" ||
                    IsSkeletonModel(placement.TargetModelName) ||
                    placement.SlotId.Contains(":c2300_", StringComparison.Ordinal) ? 1 : 0;
                if (backreadOffset == 1 &&
                    (combatEvent.Instructions.Count <= revisitOffset ||
                     combatEvent.Instructions[revisitOffset].Bank != 4 ||
                     combatEvent.Instructions[revisitOffset].ID != 7 ||
                     BitConverter.ToInt32(combatEvent.Instructions[revisitOffset].ArgData, 4) != placement.EntityId ||
                     combatEvent.Instructions[revisitOffset].ArgData[8] != 1))
                    throw new InvalidDataException("Combat backread guard did not persist.");
                var instructions = combatEvent.Instructions.Skip(revisitOffset + backreadOffset).ToList();
                var mimicOffset = placement.TargetModelName == "c2780" ? 2 : 0;
                var bossRetryOffset = IsBossModel(placement.TargetModelName) ? 8 : 0;
                var skeletonRetryOffset = IsSkeletonModel(placement.TargetModelName) ? 10 : 0;
                var chestMimicReward =
                    placement.ChestMimic && placement.AwardItemLotId.HasValue;
                var expectedRestBehavior = EMEVD.Event.RestBehaviorType.Restart;
                var expectedInstructionCount =
                    6 + mimicOffset + bossRetryOffset + skeletonRetryOffset + (chestMimicReward ? 3 : 0);
                var invalidChestMimicReward = chestMimicReward &&
                    (instructions.Count < 3 ||
                     instructions[^3].Bank != 2003 ||
                     instructions[^3].ID != 36 ||
                     BitConverter.ToInt32(
                         instructions[^3].ArgData, 0) != placement.AwardItemLotId ||
                     instructions[^2].Bank != 4 ||
                     instructions[^2].ID != 0 ||
                     instructions[^1].Bank != 2006 ||
                     instructions[^1].ID != 2);
                if (combatEvent.RestBehavior != expectedRestBehavior ||
                    instructions.Count != expectedInstructionCount ||
                    invalidChestMimicReward ||
                    (mimicOffset == 2 &&
                     (instructions[0].Bank != 2004 ||
                      instructions[0].ID != 5 ||
                      BitConverter.ToInt32(
                          instructions[0].ArgData, 4) != 1 ||
                      instructions[1].Bank != 2003 ||
                      instructions[1].ID != 18 ||
                      BitConverter.ToInt32(
                          instructions[1].ArgData, 4) != 3001 ||
                      instructions[1].ArgData[9] != 0)) ||
                    instructions[mimicOffset].Bank != 2004 ||
                    instructions[mimicOffset].ID != 9 ||
                    BitConverter.ToInt32(
                        instructions[mimicOffset].ArgData, 0) !=
                        placement.EntityId ||
                    instructions[1 + mimicOffset].Bank != 2004 ||
                    instructions[1 + mimicOffset].ID != 2 ||
                    instructions[2 + mimicOffset].Bank != 2004 ||
                    instructions[2 + mimicOffset].ID != 1 ||
                    BitConverter.ToInt32(
                        instructions[2 + mimicOffset].ArgData, 4) != 1 ||
                    instructions[3 + mimicOffset].Bank != 2004 ||
                    instructions[3 + mimicOffset].ID != 16 ||
                    instructions[4 + mimicOffset].Bank != 2004 ||
                    instructions[4 + mimicOffset].ID != 20 ||
                    (bossRetryOffset > 0 &&
                     (instructions[5 + mimicOffset].Bank != 4 ||
                      instructions[5 + mimicOffset].ID != 1 ||
                      instructions[6 + mimicOffset].Bank != 4 ||
                      instructions[6 + mimicOffset].ID != 0 ||
                      !instructions[7 + mimicOffset].ArgData.SequenceEqual(new byte[] { 0, 1, 1, 0 }))) ||
                    (skeletonRetryOffset > 0 &&
                     (instructions[5 + mimicOffset].Bank != 4 || instructions[5 + mimicOffset].ID != 1 ||
                      instructions[6 + mimicOffset].Bank != 3 || instructions[6 + mimicOffset].ID != 3 ||
                      BitConverter.ToSingle(instructions[6 + mimicOffset].ArgData, 12) != 8f ||
                      !instructions[8 + mimicOffset].ArgData.SequenceEqual(new byte[] { 1, 1, 255, 0 }) ||
                      !instructions[9 + mimicOffset].ArgData.SequenceEqual(new byte[] { 0, 1, 1, 0 }))) ||
                    instructions[5 + mimicOffset + bossRetryOffset + skeletonRetryOffset].Bank != 4 ||
                    instructions[5 + mimicOffset + bossRetryOffset + skeletonRetryOffset].ID != 0 ||
                    !IsInitialized(eventId))
                {
                    throw new InvalidDataException(
                        $"Forced combat activation did not persist for " +
                        $"{placement.SlotId}.");
                }
            }
            for (var i = 0; i < butterflyRecoveryMap.Length; i++)
            {
                var eventId = nextCustomEventId++;
                var recovery = verification.Events.Single(entry => entry.ID == eventId);
                if (recovery.RestBehavior != EMEVD.Event.RestBehaviorType.Restart ||
                    recovery.Instructions.Count != 14 ||
                    recovery.Instructions[0].Bank != 4 || recovery.Instructions[0].ID != 7 ||
                    recovery.Instructions[1].Bank != 2004 || recovery.Instructions[1].ID != 10 ||
                    BitConverter.ToInt32(recovery.Instructions[1].ArgData, 4) != 0 ||
                    recovery.Instructions[2].Bank != 3 || recovery.Instructions[2].ID != 2 ||
                    BitConverter.ToInt32(recovery.Instructions[2].ArgData, 4) != butterflyRecoveryMap[i].EntityId ||
                    BitConverter.ToInt32(recovery.Instructions[2].ArgData, 8) != butterflyRecoveryBase + i * 2 ||
                    recovery.Instructions[6].Bank != 2004 || recovery.Instructions[6].ID != 41 ||
                    BitConverter.ToInt32(recovery.Instructions[6].ArgData, 8) != butterflyRecoveryBase + i * 2 + 1 ||
                    !IsInitialized(eventId))
                    throw new InvalidDataException("Butterfly fall recovery event did not persist.");
            }
            if (mapId == "m14_00_00_00" && mapGroup.Any(placement =>
                    placement.SlotId == "m14_00_00_00:c5280_0000" &&
                    placement.TargetModelName == "c3320"))
            {
                var eventId = nextCustomEventId++;
                var teleport = verification.Events.Single(entry => entry.ID == eventId);
                if (teleport.RestBehavior != EMEVD.Event.RestBehaviorType.Restart ||
                    teleport.Instructions.Count != 21 ||
                    !new[] { 1402980, 1402981 }.All(region =>
                        teleport.Instructions.Any(ins => ins.Bank == 2004 && ins.ID == 41 &&
                            BitConverter.ToInt32(ins.ArgData, 8) == region)) ||
                    !IsInitialized(eventId))
                    throw new InvalidDataException("Quelaag Pinwheel teleport event did not persist.");
            }
            if (mapId == "m12_01_00_00" && mapGroup.Any(placement =>
                    placement.SlotId == "m12_01_00_00:c4100_0000" &&
                    placement.TargetModelName == "c3230"))
            {
                var eventId = nextCustomEventId++;
                var containment = verification.Events.Single(entry => entry.ID == eventId);
                if (containment.RestBehavior != EMEVD.Event.RestBehaviorType.Restart ||
                    containment.Instructions.Count != 12 ||
                    containment.Instructions[0].Bank != 3 ||
                    containment.Instructions[0].ID != 0 ||
                    containment.Instructions[0].ArgData[1] != 1 ||
                    BitConverter.ToInt32(containment.Instructions[0].ArgData, 4) != 11215013 ||
                    containment.Instructions[1].Bank != 3 ||
                    containment.Instructions[1].ID != 2 ||
                    containment.Instructions[1].ArgData[1] != 0 ||
                    BitConverter.ToInt32(containment.Instructions[1].ArgData, 4) != 1210820 ||
                    BitConverter.ToInt32(containment.Instructions[1].ArgData, 8) != 1212980 ||
                    containment.Instructions[3].Bank != 0 ||
                    containment.Instructions[3].ID != 0 ||
                    !containment.Instructions[3].ArgData.SequenceEqual(new byte[] { 0, 1, 1, 0 }) ||
                    containment.Instructions[5].Bank != 2004 ||
                    containment.Instructions[5].ID != 41 ||
                    BitConverter.ToInt32(containment.Instructions[5].ArgData, 8) != 1212981 ||
                    containment.Instructions[^1].Bank != 1000 ||
                    containment.Instructions[^1].ID != 4 ||
                    !IsInitialized(eventId))
                    throw new InvalidDataException("Artorias Butterfly containment event did not persist.");
            }
            if (wakeSecondGargoyle)
            {
                var eventId = nextCustomEventId++;
                var wake = verification.Events.Single(entry => entry.ID == eventId);
                if (wake.RestBehavior != EMEVD.Event.RestBehaviorType.Restart ||
                    wake.Instructions.Count != 11 ||
                    wake.Instructions[1].Bank != 4 || wake.Instructions[1].ID != 2 ||
                    BitConverter.ToInt32(wake.Instructions[1].ArgData, 4) != 1010800 ||
                    BitConverter.ToSingle(wake.Instructions[1].ArgData, 12) != 0.6f ||
                    wake.Instructions[8].Bank != 2004 || wake.Instructions[8].ID != 1 ||
                    BitConverter.ToInt32(wake.Instructions[8].ArgData, 0) != 1010801 ||
                    BitConverter.ToInt32(wake.Instructions[8].ArgData, 4) != 1 ||
                    !IsInitialized(eventId))
                    throw new InvalidDataException("Second Gargoyle combat retry did not persist.");
            }
            if (recoverLordReward)
            {
                var eventId = nextCustomEventId++;
                var reward = verification.Events.Single(entry => entry.ID == eventId);
                if (reward.RestBehavior != EMEVD.Event.RestBehaviorType.Restart ||
                    reward.Instructions.Count != 5 ||
                    reward.Instructions[0].Bank != 3 || reward.Instructions[0].ID != 0 ||
                    reward.Instructions[0].ArgData[1] != 1 ||
                    BitConverter.ToInt32(reward.Instructions[0].ArgData, 4) != lordReward.BossFlag ||
                    reward.Instructions[2].Bank != 3 || reward.Instructions[2].ID != 0 ||
                    reward.Instructions[2].ArgData[1] != 0 ||
                    BitConverter.ToInt32(reward.Instructions[2].ArgData, 4) != lordClaimFlag ||
                    reward.Instructions[3].Bank != 2003 || reward.Instructions[3].ID != 36 ||
                    BitConverter.ToInt32(reward.Instructions[3].ArgData, 0) != lordReward.Lot ||
                    !IsInitialized(eventId))
                    throw new InvalidDataException("Lord reward recovery event did not persist.");
            }
            if (protectQuelaagFireKeeper)
            {
                const int fireKeeperEntityId = 1400700;
                var eventId = nextCustomEventId++;
                var visibilityEvent = verification.Events.Single(entry =>
                    entry.ID == eventId);
                if (!IsInitialized(eventId) ||
                    visibilityEvent.RestBehavior !=
                        EMEVD.Event.RestBehaviorType.Restart ||
                    visibilityEvent.Instructions.Count != 6 ||
                    visibilityEvent.Instructions[0].Bank != 4 ||
                    visibilityEvent.Instructions[0].ID != 0 ||
                    BitConverter.ToInt32(
                        visibilityEvent.Instructions[0].ArgData, 4) !=
                        fireKeeperEntityId ||
                    visibilityEvent.Instructions[0].ArgData[8] != 0 ||
                    visibilityEvent.Instructions[1].Bank != 2004 ||
                    visibilityEvent.Instructions[1].ID != 29 ||
                    BitConverter.ToInt32(
                        visibilityEvent.Instructions[1].ArgData, 0) !=
                        fireKeeperEntityId ||
                    BitConverter.ToInt32(
                        visibilityEvent.Instructions[1].ArgData, 4) != 0 ||
                    visibilityEvent.Instructions[2].Bank != 2004 ||
                    visibilityEvent.Instructions[2].ID != 39 ||
                    BitConverter.ToInt32(
                        visibilityEvent.Instructions[2].ArgData, 4) !=
                        1 ||
                    visibilityEvent.Instructions[3].Bank != 2004 ||
                    visibilityEvent.Instructions[3].ID != 5 ||
                    BitConverter.ToInt32(
                        visibilityEvent.Instructions[3].ArgData, 4) != 1 ||
                    visibilityEvent.Instructions[4].Bank != 1001 ||
                    visibilityEvent.Instructions[4].ID != 0 ||
                    visibilityEvent.Instructions[5].Bank != 1000 ||
                    visibilityEvent.Instructions[5].ID != 4 ||
                    verification.Events.SelectMany(entry => entry.Instructions)
                        .Any(instruction =>
                            instruction.Bank == 2004 &&
                            instruction.ID == 29 &&
                            instruction.ArgData.Length >= 8 &&
                            BitConverter.ToInt32(instruction.ArgData, 0) ==
                                fireKeeperEntityId &&
                            BitConverter.ToInt32(instruction.ArgData, 4) == 1))
                {
                    throw new InvalidDataException(
                        "Quelaag Fire Keeper visibility protection did not persist.");
                }
            }
        }
        if (generallyPatchedEntityIds.Count > 0)
        {
            foreach (var instruction in verification.Events
                         .SelectMany(entry => entry.Instructions))
            {
                if (IsModelSpecificEnemyInstruction(instruction) &&
                    instruction.ArgData.Length >= 4 &&
                    generallyPatchedEntityIds.Contains(
                        BitConverter.ToInt32(instruction.ArgData, 0)) &&
                    !IsClearSpecialStandbyInstruction(instruction) &&
                    !(instruction.Bank == 2004 &&
                      instruction.ID == 5 &&
                      instruction.ArgData.Length >= 8 &&
                      deferredActivationEntityIds.Contains(
                          BitConverter.ToInt32(instruction.ArgData, 0)) &&
                      BitConverter.ToInt32(instruction.ArgData, 4) == 0) &&
                    !IsDeferredWarpInstruction(instruction) &&
                    !IsPinwheelTeleportAnimation(instruction) &&
                    !(instruction.Bank == 2004 &&
                      instruction.ID == 21 &&
                      instruction.ArgData.Length >= 8 &&
                      visiblePriscillaEntityIds.Contains(
                          BitConverter.ToInt32(instruction.ArgData, 0)) &&
                      BitConverter.ToInt32(instruction.ArgData, 4) == 5162) &&
                    !(instruction.Bank == 2003 &&
                      instruction.ID == 18 &&
                      instruction.ArgData.Length >= 8 &&
                      butterflyEntityIds.Contains(
                          BitConverter.ToInt32(instruction.ArgData, 0)) &&
                      BitConverter.ToInt32(instruction.ArgData, 4) == 3020) &&
                    !(instruction.Bank == 2003 &&
                      instruction.ID == 18 &&
                      instruction.ArgData.Length >= 8 &&
                      awakeMimicEntityIds.Contains(
                          BitConverter.ToInt32(instruction.ArgData, 0)) &&
                      BitConverter.ToInt32(instruction.ArgData, 4) == 3001))
                {
                    throw new InvalidDataException(
                        $"Model-specific event action remained for randomized " +
                        $"entity {BitConverter.ToInt32(instruction.ArgData, 0)} " +
                        $"in {mapId}: {instruction.Bank}/{instruction.ID}.");
                }
            }
        }
        if (portableBossEntityIds.Count > 0)
        {
            foreach (var instruction in verification.Events
                         .SelectMany(entry => entry.Instructions))
            {
                if (IsPortableBossSpecificInstruction(instruction) &&
                    !IsOrnsteinSmoughPhaseProtectionInstruction(
                        mapId, instruction) &&
                    instruction.ArgData.Length >= 4 &&
                    portableBossEntityIds.Contains(
                        BitConverter.ToInt32(instruction.ArgData, 0)) &&
                    !IsClearSpecialStandbyInstruction(instruction) &&
                    !IsDeferredWarpInstruction(instruction) &&
                    !IsPinwheelTeleportAnimation(instruction) &&
                    !(instruction.Bank == 2004 &&
                      instruction.ID == 21 &&
                      instruction.ArgData.Length >= 8 &&
                      visiblePriscillaEntityIds.Contains(
                          BitConverter.ToInt32(instruction.ArgData, 0)) &&
                      BitConverter.ToInt32(instruction.ArgData, 4) == 5162) &&
                    !(instruction.Bank == 2003 &&
                      instruction.ID == 18 &&
                      instruction.ArgData.Length >= 8 &&
                      butterflyEntityIds.Contains(
                          BitConverter.ToInt32(instruction.ArgData, 0)) &&
                      BitConverter.ToInt32(instruction.ArgData, 4) == 3020) &&
                    // Butterfly replacements keep gravity disabled after the
                    // boss bar starts so their flying body does not fall.
                    !(instruction.Bank == 2004 &&
                      instruction.ID == 10 &&
                      instruction.ArgData.Length >= 8 &&
                      butterflyEntityIds.Contains(
                          BitConverter.ToInt32(instruction.ArgData, 0)) &&
                      BitConverter.ToInt32(instruction.ArgData, 4) == 0))
                {
                    var eventId = verification.Events.FirstOrDefault(entry =>
                        entry.Instructions.Contains(instruction))?.ID;
                    throw new InvalidDataException(
                        $"Boss-specific event action remained for portable " +
                        $"entity {BitConverter.ToInt32(instruction.ArgData, 0)} " +
                        $"in {mapId}: event action {instruction.Bank}/{instruction.ID} " +
                        $"in event {eventId}.");
                }
            }
        }
        foreach (var instruction in verification.Events
                     .SelectMany(entry => entry.Instructions)
                     .Where(value =>
                         value.Bank == 2003 &&
                         value.ID == 11 &&
                         value.ArgData.Length == 12))
        {
            var entityId = BitConverter.ToInt32(instruction.ArgData, 4);
            if (disabledMapPlacements.Any(
                    placement => placement.EntityId == entityId))
                throw new InvalidDataException(
                    $"Disabled entity retained a boss health bar: " +
                    $"{entityId} in {mapId}.");
            if (namesByEntity.TryGetValue(entityId, out var expectedNameId) &&
                BitConverter.ToInt16(instruction.ArgData, 10) != expectedNameId)
                throw new InvalidDataException(
                    $"Boss name did not persist for entity {entityId} in {mapId}.");
        }
        foreach (var entry in verification.Events)
        {
            for (var index = 0; index + 1 < entry.Instructions.Count; index++)
            {
                var instruction = entry.Instructions[index];
                if (instruction.Bank != 2003 ||
                    instruction.ID != 11 ||
                    instruction.ArgData.Length != 12)
                    continue;
                var entityId = BitConverter.ToInt32(instruction.ArgData, 4);
                if (!randomizedEntityIds.Contains(entityId))
                    continue;
                if (butterflyEntityIds.Contains(entityId))
                {
                    if (index + 5 >= entry.Instructions.Count)
                        throw new InvalidDataException(
                            $"Moonlight Butterfly flight setup is incomplete " +
                            $"for entity {entityId} in {mapId}.");
                    var disable = entry.Instructions[index + 1];
                    var gravity = entry.Instructions[index + 2];
                    var landing = entry.Instructions[index + 3];
                    var landingEnable = entry.Instructions[index + 4];
                    var landingReplan = entry.Instructions[index + 5];
                    if (disable.Bank != 2004 ||
                        disable.ID != 1 ||
                        BitConverter.ToInt32(disable.ArgData, 0) != entityId ||
                        BitConverter.ToInt32(disable.ArgData, 4) != 0 ||
                        gravity.Bank != 2004 ||
                        gravity.ID != 10 ||
                        BitConverter.ToInt32(gravity.ArgData, 0) != entityId ||
                        BitConverter.ToInt32(gravity.ArgData, 4) != 0 ||
                        !IsClearSpecialStandbyInstruction(landing) ||
                        BitConverter.ToInt32(landing.ArgData, 0) != entityId ||
                        landingEnable.Bank != 2004 ||
                        landingEnable.ID != 1 ||
                        BitConverter.ToInt32(
                            landingEnable.ArgData, 0) != entityId ||
                        BitConverter.ToInt32(
                            landingEnable.ArgData, 4) != 1 ||
                        landingReplan.Bank != 2004 ||
                        landingReplan.ID != 20 ||
                        BitConverter.ToInt32(
                            landingReplan.ArgData, 0) != entityId)
                    {
                        throw new InvalidDataException(
                            $"Moonlight Butterfly flight setup did not persist for " +
                            $"entity {entityId} in {mapId}.");
                    }
                    index += 4;
                    continue;
                }
                var enable = entry.Instructions[index + 1];
                var replan = index + 2 < entry.Instructions.Count
                    ? entry.Instructions[index + 2]
                    : null;
                if (enable.Bank != 2004 ||
                    enable.ID != 1 ||
                    enable.ArgData.Length != 8 ||
                    BitConverter.ToInt32(enable.ArgData, 0) != entityId ||
                    BitConverter.ToInt32(enable.ArgData, 4) != 1 ||
                    replan == null ||
                    replan.Bank != 2004 ||
                    replan.ID != 20 ||
                    BitConverter.ToInt32(replan.ArgData, 0) != entityId)
                {
                    throw new InvalidDataException(
                        $"Randomized boss AI activation did not persist for " +
                        $"entity {entityId} in {mapId}.");
                }
            }
        }
        results.Add(new PatchedFile(
            relativeSource,
            outputRelative,
            sourceRecord.Sha256,
            HashFile(outputPath)));
    }
    return results;
}

static List<PatchedFile> PatchProgressiveScalingEvents(
    string gameDirectory,
    string outputDirectory,
    GameCatalog catalog)
{
    var soulGoodsIds = catalog.LordSoulLots
        .SelectMany(lot => lot.Entries)
        .Where(entry => IsLordSoulGoods(entry.Category, entry.ItemId))
        .Select(entry => entry.ItemId)
        .Distinct()
        .Order()
        .ToArray();
    if (soulGoodsIds.Length != 4)
        throw new InvalidDataException(
            $"Progressive scaling requires four Lord Soul goods; catalog found {soulGoodsIds.Length}.");
    var enemySlots = catalog.EnemySlots
        .Where(slot => slot.TeamType == 0 &&
            slot.ModelName.StartsWith('c') &&
            slot.NpcParamId > 0 &&
            slot.EntityId > 0)
        .Concat(catalog.BossSlots.Where(slot => slot.EntityId > 0))
        .DistinctBy(slot => slot.Id)
        .ToList();
    var results = new List<PatchedFile>();
    // Some areas have a second MSB but share the primary map's EMEVD. Keep
    // their entities in the same progressive event patch so we read, write,
    // and package that shared event file only once.
    foreach (var mapGroup in enemySlots
                 .GroupBy(slot => NormalizeSharedMapId(slot.MapId))
                 .OrderBy(group => group.Key, StringComparer.Ordinal))
    {
        var relativeSource = $"event/{mapGroup.Key}.emevd.dcx";
        var sourceRecord = catalog.SourceFiles.SingleOrDefault(source =>
            source.Path.Equals(relativeSource, StringComparison.OrdinalIgnoreCase));
        if (sourceRecord is null)
            throw new InvalidDataException(
                $"The extracted catalog has no event file for {mapGroup.Key}.");
        var sourcePath = Path.Combine(
            gameDirectory, relativeSource.Replace('/', Path.DirectorySeparatorChar));
        AssertHash(sourcePath, sourceRecord.Sha256,
            $"Source event file changed: {mapGroup.Key}");
        var outputRelative = $"mod/{relativeSource}";
        var outputPath = Path.Combine(
            outputDirectory, outputRelative.Replace('/', Path.DirectorySeparatorChar));
        var emevd = EMEVD.Read(File.Exists(outputPath) ? outputPath : sourcePath);
        var constructor = emevd.Events.SingleOrDefault(entry => entry.ID == 0)
            ?? throw new InvalidDataException(
                $"The map constructor event is missing in {mapGroup.Key}.");

        var staleEvents = emevd.Events
            .Where(entry => entry.Instructions.Any(instruction =>
                instruction.Bank == 2004 && instruction.ID == 8 &&
                instruction.ArgData.Length == 8 &&
                BitConverter.ToInt32(instruction.ArgData, 4) >= ProgressiveEffectIdBase &&
                BitConverter.ToInt32(instruction.ArgData, 4) <
                    ProgressiveEffectIdBase + ProgressiveMilestoneCount))
            .Select(entry => entry.ID)
            .ToHashSet();
        for (var index = constructor.Instructions.Count - 1; index >= 0; index--)
        {
            var instruction = constructor.Instructions[index];
            if (instruction.Bank == 2000 && instruction.ID == 0 &&
                instruction.ArgData.Length >= 8 &&
                staleEvents.Contains(BitConverter.ToInt32(instruction.ArgData, 4)))
                RemoveEventInstruction(constructor, index);
        }
        emevd.Events.RemoveAll(entry => staleEvents.Contains(entry.ID));

        var eventIds = new HashSet<int>();
        var customEventBase = FindFreeCustomEventRange(
            emevd, 9_500_000, ProgressiveMilestoneCount);
        var entities = mapGroup.Select(slot => slot.EntityId)
            .Distinct().Order().ToArray();
        var milestones = new List<int[][]>
        {
            new[] { new[] { 11010700 } },
            new[] { new[] { 11400200 } },
            new[] { new[] { 710 } },
        };
        for (var soulCount = 1; soulCount <= soulGoodsIds.Length; soulCount++)
            milestones.Add(Combinations(soulGoodsIds, soulCount));

        for (var milestone = 0; milestone < ProgressiveMilestoneCount; milestone++)
        {
            var eventId = checked(customEventBase + milestone);
            if (!eventIds.Add(eventId))
                throw new InvalidDataException(
                    $"Progressive scaling event ID collision in {mapGroup.Key}.");
            var eventEntry = new EMEVD.Event(
                eventId,
                EMEVD.Event.RestBehaviorType.End);
            var triggers = milestones[milestone];
            if (milestone < 3)
            {
                eventEntry.Instructions.Add(
                    IfEventFlagEnabledInstruction(0, triggers[0][0]));
            }
            else
            {
                for (var combinationIndex = 0;
                     combinationIndex < triggers.Length;
                     combinationIndex++)
                {
                    var conditionGroup = combinationIndex + 1;
                    foreach (var soulItemId in triggers[combinationIndex])
                        eventEntry.Instructions.Add(
                            IfPlayerHasGoodsInstruction(conditionGroup, soulItemId));
                    eventEntry.Instructions.Add(IfConditionGroupInstruction(
                        -1, 1, conditionGroup));
                }
                eventEntry.Instructions.Add(IfConditionGroupInstruction(0, 1, -1));
            }
            eventEntry.Instructions.Add(new EMEVD.Instruction(
                1001, 1, new object[] { 1 }));
            var effectId = ProgressiveEffectIdBase + milestone;
            foreach (var entityId in entities)
                eventEntry.Instructions.Add(new EMEVD.Instruction(
                    2004, 8, new object[] { entityId, effectId }));
            emevd.Events.Add(eventEntry);
            constructor.Instructions.Add(new EMEVD.Instruction(
                2000, 0, new object[] { 0, eventId, 0 }));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        emevd.Write(outputPath);
        var verification = EMEVD.Read(outputPath);
        var verifiedConstructor = verification.Events.Single(entry => entry.ID == 0);
        foreach (var eventId in eventIds)
        {
            var eventEntry = verification.Events.SingleOrDefault(entry => entry.ID == eventId)
                ?? throw new InvalidDataException(
                    $"Progressive scaling event {eventId} did not persist in {mapGroup.Key}.");
            if (!verifiedConstructor.Instructions.Any(instruction =>
                    instruction.Bank == 2000 && instruction.ID == 0 &&
                    BitConverter.ToInt32(instruction.ArgData, 4) == eventId) ||
                !entities.All(entityId => eventEntry.Instructions.Any(instruction =>
                    instruction.Bank == 2004 && instruction.ID == 8 &&
                    BitConverter.ToInt32(instruction.ArgData, 0) == entityId &&
                    BitConverter.ToInt32(instruction.ArgData, 4) >= ProgressiveEffectIdBase &&
                    BitConverter.ToInt32(instruction.ArgData, 4) <
                        ProgressiveEffectIdBase + ProgressiveMilestoneCount)))
            {
                throw new InvalidDataException(
                    $"Progressive scaling instructions did not persist in {mapGroup.Key}.");
            }
        }
        results.Add(new PatchedFile(
            relativeSource,
            outputRelative,
            sourceRecord.Sha256,
            HashFile(outputPath)));
    }
    return results;

    static int[][] Combinations(int[] values, int count)
    {
        var result = new List<int[]>();
        void Add(int start, List<int> current)
        {
            if (current.Count == count)
            {
                result.Add(current.ToArray());
                return;
            }
            for (var index = start; index <= values.Length - (count - current.Count); index++)
            {
                current.Add(values[index]);
                Add(index + 1, current);
                current.RemoveAt(current.Count - 1);
            }
        }
        Add(0, new List<int>());
        return result.ToArray();
    }
}

static GameParamPatchResult? PatchGameParam(
    string gameDirectory,
    string outputDirectory,
    GameCatalog catalog,
    List<PatchPlacement> enemyPlacements,
    List<StartingPlacement> placements,
    List<FashionPlacement> fashionPlacements,
    List<RowPlacement> giftPlacements,
    List<RowPlacement> enemyDropPlacements,
    List<RowPlacement> worldItemPlacements,
    List<RowPlacement> shopPlacements,
    List<ItemAssignment> itemAssignments,
    bool removeEquipmentRequirements,
    bool infiniteSpells,
    bool guaranteedEnemyDrops,
    bool progressiveScaling)
{
    if (!enemyPlacements.Any(placement => placement.ScaledNpcParamId.HasValue) &&
        !enemyPlacements.Any(placement => placement.BaseThinkParamId.HasValue) &&
        !placements.Any(placement =>
            placement.RandomizeStats || placement.RandomizeEquipment) &&
        fashionPlacements.Count == 0 &&
        giftPlacements.Count == 0 &&
        enemyDropPlacements.Count == 0 &&
        worldItemPlacements.Count == 0 &&
        shopPlacements.Count == 0 &&
        itemAssignments.Count == 0 &&
        !removeEquipmentRequirements &&
        !infiniteSpells &&
        !guaranteedEnemyDrops &&
        !progressiveScaling)
        return null;

    const string relativeSource = "param/GameParam/GameParam.parambnd.dcx";
    var sourceRecord = catalog.SourceFiles.Single(source =>
        source.Path.Equals(relativeSource, StringComparison.OrdinalIgnoreCase));
    var sourcePath = Path.Combine(
        gameDirectory, relativeSource.Replace('/', Path.DirectorySeparatorChar));
    AssertHash(sourcePath, sourceRecord.Sha256, "GameParam changed after extraction");

    var paramdefPath = Path.Combine(
        gameDirectory, "paramdef", "paramdef.paramdefbnd.dcx");
    var paramdefs = BND3.Read(paramdefPath).Files
        .Select(file => PARAMDEF.Read(file.Bytes))
        .ToList();
    var binder = BND3.Read(sourcePath);
    var charaFile = binder.Files.Single(file =>
        file.Name.EndsWith("CharaInitParam.param", StringComparison.OrdinalIgnoreCase));
    var itemLotFile = binder.Files.Single(file =>
        file.Name.EndsWith("ItemLotParam.param", StringComparison.OrdinalIgnoreCase));
    var shopFile = binder.Files.Single(file =>
        file.Name.EndsWith("ShopLineupParam.param", StringComparison.OrdinalIgnoreCase));
    var npcFile = binder.Files.Single(file =>
        file.Name.EndsWith("NpcParam.param", StringComparison.OrdinalIgnoreCase));
    var thinkFile = binder.Files.Single(file =>
        file.Name.EndsWith("NpcThinkParam.param", StringComparison.OrdinalIgnoreCase));
    var spEffectFile = binder.Files.Single(file =>
        file.Name.EndsWith("SpEffectParam.param", StringComparison.OrdinalIgnoreCase));
    var weaponFile = binder.Files.Single(file =>
        file.Name.EndsWith("EquipParamWeapon.param", StringComparison.OrdinalIgnoreCase));
    var weaponParam = PARAM.Read(weaponFile.Bytes);
    ApplyCompatibleParamdef(weaponParam, paramdefs);
    var requirementFields = new[] { "properStrength", "properAgility", "properMagic", "properFaith" };
    if (removeEquipmentRequirements)
    {
        foreach (var row in weaponParam.Rows)
            foreach (var field in requirementFields)
                SetCell(row, field, 0);
        weaponFile.Bytes = weaponParam.Write();
    }
    var magicFile = binder.Files.Single(file =>
        file.Name.EndsWith("Magic.param", StringComparison.OrdinalIgnoreCase));
    var magicParam = PARAM.Read(magicFile.Bytes);
    ApplyCompatibleParamdef(magicParam, paramdefs);
    var infiniteSpellRowIds = infiniteSpells
        ? magicParam.Rows.Where(row => GetCellInt(row, "maxQuantity") > 0)
            .Select(row => row.ID).ToHashSet()
        : new HashSet<int>();
    if (infiniteSpells)
    {
        foreach (var row in magicParam.Rows.Where(row => infiniteSpellRowIds.Contains(row.ID)))
            SetCell(row, "maxQuantity", -1);
        magicFile.Bytes = magicParam.Write();
    }
    var charaParam = PARAM.Read(charaFile.Bytes);
    var itemLotParam = PARAM.Read(itemLotFile.Bytes);
    var shopParam = PARAM.Read(shopFile.Bytes);
    var npcParam = PARAM.Read(npcFile.Bytes);
    var thinkParam = PARAM.Read(thinkFile.Bytes);
    var spEffectParam = PARAM.Read(spEffectFile.Bytes);
    ApplyCompatibleParamdef(charaParam, paramdefs);
    ApplyCompatibleParamdef(itemLotParam, paramdefs);
    ApplyCompatibleParamdef(shopParam, paramdefs);
    ApplyCompatibleParamdef(npcParam, paramdefs);
    ApplyCompatibleParamdef(thinkParam, paramdefs);
    ApplyCompatibleParamdef(spEffectParam, paramdefs);

    AddScaledNpcRows(
        npcParam,
        enemyPlacements.Where(placement => placement.ScaledNpcParamId.HasValue).ToList());
    AddCustomThinkRows(
        thinkParam,
        enemyPlacements.Where(placement => placement.BaseThinkParamId.HasValue).ToList());
    if (progressiveScaling)
        AddProgressiveSpEffectRows(spEffectParam);

    var classes = catalog.StartingClasses.ToDictionary(entry => entry.Id);
    var classRows = classes.ToDictionary(
        pair => pair.Key,
        pair => new
        {
            Display = charaParam.Rows.Single(row => row.ID == pair.Value.DisplayRowId),
            Start = charaParam.Rows.Single(row => row.ID == pair.Value.StartRowId),
        });
    var classSnapshots = classRows.ToDictionary(
        pair => pair.Key,
        pair => new
        {
            Display = RowCells(pair.Value.Display),
            Start = RowCells(pair.Value.Start),
        });
    var startingLotDefinitions = StartingLotDefinitions();
    var vanillaStartingWeaponIds = new HashSet<int>();
    var vanillaStartingArmorIds = new HashSet<int>();
    foreach (var rows in classRows.Values)
    {
        foreach (var row in new[] { rows.Display, rows.Start })
        {
            foreach (var field in new[]
                     {
                         "equip_Wep_Right", "equip_Subwep_Right",
                         "equip_Wep_Left", "equip_Subwep_Left",
                     })
            {
                var id = GetCellInt(row, field);
                if (id >= 0)
                    vanillaStartingWeaponIds.Add(id);
            }
            foreach (var field in new[]
                     {
                         "equip_Helm", "equip_Armer", "equip_Gaunt", "equip_Leg",
                     })
            {
                var id = GetCellInt(row, field);
                if (id >= 0)
                    vanillaStartingArmorIds.Add(id);
            }
        }
    }
    foreach (var rowId in startingLotDefinitions.Values
                 .SelectMany(roles => roles.Values)
                 .Where(id => id.HasValue)
                 .Select(id => id!.Value))
    {
        var row = itemLotParam.Rows.Single(entry => entry.ID == rowId);
        foreach (var cell in row.Cells.Where(cell =>
                     cell.Def.InternalName.StartsWith(
                         "lotItemId", StringComparison.Ordinal)))
        {
            var id = Convert.ToInt32(cell.Value);
            if (id > 0)
                vanillaStartingWeaponIds.Add(id);
        }
    }
    var statFields = new HashSet<string>(StringComparer.Ordinal)
    {
        "soulLv", "baseHp", "baseMp", "baseSp",
        "baseVit", "baseWil", "baseEnd", "baseStr", "baseDex",
        "baseMag", "baseFai", "baseLuc", "baseHeroPoint", "baseDurability",
    };
    var randomizedAttributeFields = new HashSet<string>(StringComparer.Ordinal)
    {
        "baseVit", "baseWil", "baseEnd", "baseStr",
        "baseDex", "baseMag", "baseFai", "baseLuc",
    };
    static Dictionary<string, int> StartingStatValues(RandomStartingStats stats) =>
        new(StringComparer.Ordinal)
        {
            ["baseVit"] = stats.BaseVit,
            ["baseWil"] = stats.BaseWil,
            ["baseEnd"] = stats.BaseEnd,
            ["baseStr"] = stats.BaseStr,
            ["baseDex"] = stats.BaseDex,
            ["baseMag"] = stats.BaseMag,
            ["baseFai"] = stats.BaseFai,
            ["baseLuc"] = stats.BaseLuc,
        };

    foreach (var placement in placements)
    {
        var target = classRows[placement.Slot];
        if (placement.RandomizeStats)
        {
            if (placement.Stats != null)
            {
                var values = StartingStatValues(placement.Stats);
                if (values.Values.Any(value => value is < 8 or > 15))
                    throw new InvalidDataException(
                        $"Randomized stats for {placement.Slot} must stay between 8 and 15.");
                var originalTotal = randomizedAttributeFields.Sum(field =>
                    Convert.ToInt32(classSnapshots[placement.Slot].Start[field]));
                if (values.Values.Sum() != originalTotal)
                    throw new InvalidDataException(
                        $"Randomized stats for {placement.Slot} changed its point total.");
                foreach (var row in new[] { target.Display, target.Start })
                {
                    foreach (var pair in values)
                        SetCell(row, pair.Key, pair.Value);
                }
            }
            else
            {
                // Support placement files from releases that swapped complete
                // class rows instead of generating bounded attribute values.
                var source = classSnapshots[placement.StatsFrom];
                CopyCells(source.Display, target.Display, name => statFields.Contains(name));
                CopyCells(source.Start, target.Start, name => statFields.Contains(name));
            }
        }
        if (placement.RandomizeEquipment)
        {
            if (placement.Equipment != null)
            {
                if (placement.Equipment.PreserveVanillaArmor &&
                    placement.Slot != "deprived")
                {
                    throw new InvalidDataException(
                        "Only the Deprived class may preserve vanilla armor.");
                }
                ValidateStartingEquipmentPools(
                    catalog.StartingEquipmentPools,
                    placement.Equipment,
                    vanillaStartingWeaponIds,
                    vanillaStartingArmorIds);
                SetCell(
                    target.Display,
                    "equip_Wep_Right",
                    placement.Equipment.PickupWeapon);
                SetCell(
                    target.Display,
                    "equip_Wep_Left",
                    placement.Equipment.PickupOffhand);
                if (placement.Equipment.PickupSpecial.HasValue)
                {
                    SetCell(
                        target.Display,
                        "equip_Subwep_Right",
                        placement.Equipment.PickupSpecial.Value);
                }
                if (!placement.Equipment.PreserveVanillaArmor)
                {
                    SetStartingArmor(target.Display, placement.Equipment);
                    SetStartingArmor(target.Start, placement.Equipment);
                }
            }
            else
            {
                var source = classSnapshots[placement.EquipmentFrom];
                CopyCells(source.Display, target.Display, IsEquipmentField);
                CopyCells(source.Start, target.Start, IsEquipmentField);
            }
        }
    }

    if (fashionPlacements.Select(entry => entry.CharaInitId).Distinct().Count() !=
        fashionPlacements.Count)
        throw new InvalidDataException("Fashion Souls contains duplicate CharaInit rows.");
    var allowedFashionRows = catalog.EnemySlots
        .Where(slot => slot.ModelName == "c0000" && slot.CharaInitId >= 0)
        .Select(slot => slot.CharaInitId)
        .ToHashSet();
    var fashionPools = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal)
    {
        ["equip_Helm"] = catalog.StartingEquipmentPools.Helms.Select(item => item.Id).ToHashSet(),
        ["equip_Armer"] = catalog.StartingEquipmentPools.Armors.Select(item => item.Id).ToHashSet(),
        ["equip_Gaunt"] = catalog.StartingEquipmentPools.Gauntlets.Select(item => item.Id).ToHashSet(),
        ["equip_Leg"] = catalog.StartingEquipmentPools.Legs.Select(item => item.Id).ToHashSet(),
    };
    var fashionRows = new Dictionary<int, PARAM.Row>();
    var fashionSnapshots = new Dictionary<int, Dictionary<string, object>>();
    foreach (var placement in fashionPlacements)
    {
        if (!allowedFashionRows.Contains(placement.CharaInitId))
            throw new InvalidDataException(
                $"Fashion Souls cannot target CharaInit {placement.CharaInitId}.");
        var row = charaParam.Rows.SingleOrDefault(entry => entry.ID == placement.CharaInitId)
            ?? throw new InvalidDataException(
                $"CharaInit {placement.CharaInitId} does not exist.");
        var values = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["equip_Helm"] = placement.Helm,
            ["equip_Armer"] = placement.Armor,
            ["equip_Gaunt"] = placement.Gauntlets,
            ["equip_Leg"] = placement.Legs,
        };
        foreach (var pair in values)
        {
            if (!fashionPools[pair.Key].Contains(pair.Value))
                throw new InvalidDataException(
                    $"Fashion Souls item {pair.Value} is not valid for {pair.Key}.");
        }
        fashionRows.Add(placement.CharaInitId, row);
        fashionSnapshots.Add(placement.CharaInitId, RowCells(row));
        foreach (var pair in values)
            SetCell(row, pair.Key, pair.Value);
    }
    foreach (var placement in fashionPlacements)
    {
        var row = fashionRows[placement.CharaInitId];
        AssertCell(row, "equip_Helm", placement.Helm);
        AssertCell(row, "equip_Armer", placement.Armor);
        AssertCell(row, "equip_Gaunt", placement.Gauntlets);
        AssertCell(row, "equip_Leg", placement.Legs);
        AssertCells(
            fashionSnapshots[placement.CharaInitId],
            row,
            name => !IsArmorField(name) &&
                !name.StartsWith("pad", StringComparison.OrdinalIgnoreCase));
    }
    foreach (var placement in placements)
    {
        var target = classRows[placement.Slot];
        if (placement.RandomizeStats)
        {
            if (placement.Stats != null)
            {
                var values = StartingStatValues(placement.Stats);
                foreach (var row in new[] { target.Display, target.Start })
                {
                    foreach (var pair in values)
                        AssertCell(row, pair.Key, pair.Value);
                }
                var original = classSnapshots[placement.Slot];
                AssertCells(
                    original.Display,
                    target.Display,
                    name => statFields.Contains(name) &&
                        !randomizedAttributeFields.Contains(name));
                AssertCells(
                    original.Start,
                    target.Start,
                    name => statFields.Contains(name) &&
                        !randomizedAttributeFields.Contains(name));
            }
            else
            {
                var source = classSnapshots[placement.StatsFrom];
                AssertCells(source.Display, target.Display, name => statFields.Contains(name));
                AssertCells(source.Start, target.Start, name => statFields.Contains(name));
            }
        }
        if (placement.RandomizeEquipment)
        {
            if (placement.Equipment != null)
            {
                var original = classSnapshots[placement.Slot];
                AssertCell(
                    target.Display,
                    "equip_Wep_Right",
                    placement.Equipment.PickupWeapon);
                AssertCell(
                    target.Display,
                    "equip_Wep_Left",
                    placement.Equipment.PickupOffhand);
                if (placement.Equipment.PickupSpecial.HasValue)
                {
                    AssertCell(
                        target.Display,
                        "equip_Subwep_Right",
                        placement.Equipment.PickupSpecial.Value);
                }
                if (placement.Equipment.PreserveVanillaArmor)
                {
                    AssertCells(
                        original.Display,
                        target.Display,
                        IsArmorField);
                    AssertCells(
                        original.Start,
                        target.Start,
                        IsArmorField);
                }
                else
                {
                    AssertStartingArmor(target.Display, placement.Equipment);
                    AssertStartingArmor(target.Start, placement.Equipment);
                }
                AssertCells(
                    original.Display,
                    target.Display,
                    name => IsEquipmentField(name) &&
                        name is not "equip_Wep_Right" and
                            not "equip_Wep_Left" and
                            not "equip_Subwep_Right" &&
                        !IsArmorField(name));
                AssertCells(
                    original.Start,
                    target.Start,
                    name => IsEquipmentField(name) && !IsArmorField(name));
            }
            else
            {
                var source = classSnapshots[placement.EquipmentFrom];
                AssertCells(source.Display, target.Display, IsEquipmentField);
                AssertCells(source.Start, target.Start, IsEquipmentField);
            }
        }
    }

    if (placements.Any(placement => placement.RandomizeEquipment))
    {
        var lotSnapshots = itemLotParam.Rows
            .Where(row => startingLotDefinitions.Values
                .SelectMany(roles => roles.Values)
                .Any(id => id == row.ID))
            .ToDictionary(row => row.ID, RowCells);
        foreach (var placement in placements.Where(entry => entry.RandomizeEquipment))
        {
            foreach (var role in startingLotDefinitions[placement.Slot])
            {
                if (!role.Value.HasValue)
                    continue;
                var targetRow = itemLotParam.Rows.Single(row => row.ID == role.Value.Value);
                if (placement.Equipment != null)
                {
                    var itemId = role.Key switch
                    {
                        "weapon" => placement.Equipment.PickupWeapon,
                        "offhand" => placement.Equipment.PickupOffhand,
                        "special" => placement.Equipment.PickupSpecial
                            ?? throw new InvalidDataException(
                                $"Class {placement.Slot} did not receive a special pickup."),
                        _ => throw new InvalidDataException($"Unknown lot role: {role.Key}"),
                    };
                    var candidate = catalog.StartingEquipmentPools.Weapons
                        .SingleOrDefault(item => item.Id == itemId)
                        ?? throw new InvalidDataException(
                            $"Pickup {itemId} is not in the valid weapon pool.");
                    if (role.Key == "weapon" && !candidate.IsPrimaryWeapon)
                        throw new InvalidDataException(
                            $"The first pickup for class {placement.Slot} is not a primary weapon.");
                    SetCell(targetRow, "lotItemId01", itemId);
                    AssertCell(targetRow, "lotItemId01", itemId);
                }
                else
                {
                    var sourceRowId = startingLotDefinitions[placement.EquipmentFrom][role.Key]
                        ?? throw new InvalidDataException(
                            $"Class {placement.EquipmentFrom} has no {role.Key} lot.");
                    CopyCells(
                        lotSnapshots[sourceRowId],
                        targetRow,
                        name => !name.Contains("FlagId", StringComparison.OrdinalIgnoreCase));
                    AssertCells(
                        lotSnapshots[sourceRowId],
                        targetRow,
                        name => !name.Contains("FlagId", StringComparison.OrdinalIgnoreCase));
                }
            }
        }
    }

    ApplyRowMappings(
        itemLotParam,
        giftPlacements,
        IsItemLotPayloadField,
        "NPC gift");
    ApplyRowMappings(
        itemLotParam,
        enemyDropPlacements.Concat(worldItemPlacements).ToList(),
        IsItemLotPayloadField,
        "world item and enemy drop");
    ApplyRowMappings(
        shopParam,
        shopPlacements,
        name => name.Equals("equipId", StringComparison.Ordinal),
        "shop");
    var recoveryFlagRemaps = ApplyItemAssignments(
        itemLotParam, shopParam, charaParam, itemAssignments);
    LimitRepeatedEnemyEquipmentDrops(itemLotParam, shopParam, catalog, itemAssignments);
    var guaranteedEnemyDropRowIds = guaranteedEnemyDrops
        ? catalog.EnemyDropLots.Select(lot => lot.RowId).Distinct().ToList()
        : new List<int>();
    ApplyGuaranteedEnemyDropRates(itemLotParam, guaranteedEnemyDropRowIds);

    charaFile.Bytes = charaParam.Write();
    itemLotFile.Bytes = itemLotParam.Write();
    shopFile.Bytes = shopParam.Write();
    npcFile.Bytes = npcParam.Write();
    thinkFile.Bytes = thinkParam.Write();
    if (progressiveScaling)
        spEffectFile.Bytes = spEffectParam.Write();
    var outputRelative = "mod/param/GameParam/GameParam.parambnd.dcx";
    var outputPath = Path.Combine(
        outputDirectory, outputRelative.Replace('/', Path.DirectorySeparatorChar));
    Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
    binder.Write(outputPath);

    // Verify the binder and every PARAM that may have changed.
    var verification = BND3.Read(outputPath);
    var verifiedCharaFile = verification.Files.Single(file =>
        file.Name.EndsWith("CharaInitParam.param", StringComparison.OrdinalIgnoreCase));
    var verifiedLotFile = verification.Files.Single(file =>
        file.Name.EndsWith("ItemLotParam.param", StringComparison.OrdinalIgnoreCase));
    var verifiedShopFile = verification.Files.Single(file =>
        file.Name.EndsWith("ShopLineupParam.param", StringComparison.OrdinalIgnoreCase));
    var verifiedNpcFile = verification.Files.Single(file =>
        file.Name.EndsWith("NpcParam.param", StringComparison.OrdinalIgnoreCase));
    var verifiedThinkFile = verification.Files.Single(file =>
        file.Name.EndsWith("NpcThinkParam.param", StringComparison.OrdinalIgnoreCase));
    var verifiedSpEffectFile = verification.Files.Single(file =>
        file.Name.EndsWith("SpEffectParam.param", StringComparison.OrdinalIgnoreCase));
    if (infiniteSpells)
    {
        var verifiedMagicFile = verification.Files.Single(file =>
            file.Name.EndsWith("Magic.param", StringComparison.OrdinalIgnoreCase));
        var verifiedMagic = PARAM.Read(verifiedMagicFile.Bytes);
        ApplyCompatibleParamdef(verifiedMagic, paramdefs);
        if (verifiedMagic.Rows.Count != magicParam.Rows.Count)
            throw new InvalidDataException("Invalid magic PARAM round-trip.");
        foreach (var row in verifiedMagic.Rows.Where(row => infiniteSpellRowIds.Contains(row.ID)))
            AssertCell(row, "maxQuantity", -1);
    }
    if (removeEquipmentRequirements)
    {
        var verifiedWeaponFile = verification.Files.Single(file =>
            file.Name.EndsWith("EquipParamWeapon.param", StringComparison.OrdinalIgnoreCase));
        var verifiedWeapons = PARAM.Read(verifiedWeaponFile.Bytes);
        ApplyCompatibleParamdef(verifiedWeapons, paramdefs);
        if (verifiedWeapons.Rows.Count != weaponParam.Rows.Count)
            throw new InvalidDataException("Invalid weapon PARAM round-trip.");
        foreach (var row in verifiedWeapons.Rows)
            foreach (var field in requirementFields)
                AssertCell(row, field, 0);
    }
    var verifiedChara = PARAM.Read(verifiedCharaFile.Bytes);
    var verifiedLots = PARAM.Read(verifiedLotFile.Bytes);
    var verifiedShops = PARAM.Read(verifiedShopFile.Bytes);
    var verifiedNpcs = PARAM.Read(verifiedNpcFile.Bytes);
    var verifiedThinks = PARAM.Read(verifiedThinkFile.Bytes);
    var verifiedSpEffects = PARAM.Read(verifiedSpEffectFile.Bytes);
    ApplyCompatibleParamdef(verifiedChara, paramdefs);
    ApplyCompatibleParamdef(verifiedLots, paramdefs);
    ApplyCompatibleParamdef(verifiedShops, paramdefs);
    ApplyCompatibleParamdef(verifiedNpcs, paramdefs);
    ApplyCompatibleParamdef(verifiedThinks, paramdefs);
    ApplyCompatibleParamdef(verifiedSpEffects, paramdefs);
    if (verifiedChara.Rows.Count != charaParam.Rows.Count ||
        verifiedLots.Rows.Count != itemLotParam.Rows.Count ||
        verifiedShops.Rows.Count != shopParam.Rows.Count ||
        verifiedNpcs.Rows.Count != npcParam.Rows.Count ||
        verifiedThinks.Rows.Count != thinkParam.Rows.Count ||
        (progressiveScaling && verifiedSpEffects.Rows.Count != spEffectParam.Rows.Count) ||
        !verifiedCharaFile.Bytes.SequenceEqual(charaFile.Bytes) ||
        !verifiedLotFile.Bytes.SequenceEqual(itemLotFile.Bytes) ||
        !verifiedShopFile.Bytes.SequenceEqual(shopFile.Bytes) ||
        !verifiedNpcFile.Bytes.SequenceEqual(npcFile.Bytes) ||
        !verifiedThinkFile.Bytes.SequenceEqual(thinkFile.Bytes) ||
        (progressiveScaling &&
         !verifiedSpEffectFile.Bytes.SequenceEqual(spEffectFile.Bytes)))
        throw new InvalidDataException("Invalid GameParam round-trip.");
    foreach (var placement in fashionPlacements)
    {
        var row = verifiedChara.Rows.Single(entry => entry.ID == placement.CharaInitId);
        AssertCell(row, "equip_Helm", placement.Helm);
        AssertCell(row, "equip_Armer", placement.Armor);
        AssertCell(row, "equip_Gaunt", placement.Gauntlets);
        AssertCell(row, "equip_Leg", placement.Legs);
        AssertCells(
            fashionSnapshots[placement.CharaInitId],
            row,
            name => !IsArmorField(name) &&
                !name.StartsWith("pad", StringComparison.OrdinalIgnoreCase));
    }
    foreach (var assignment in itemAssignments)
    {
        if (assignment.TargetKind == "lot")
        {
            var row = verifiedLots.Rows.Single(entry => entry.ID == assignment.RowId);
            var suffix = assignment.TargetSlot!.Value.ToString("00");
            AssertCell(row, $"lotItemId{suffix}", assignment.ItemId);
            AssertCell(row, $"lotItemCategory{suffix}", assignment.ItemCategory);
            AssertCell(row, $"lotItemNum{suffix}", assignment.ItemQuantity);
        }
        else if (assignment.TargetKind == "startingGift")
        {
            var row = verifiedChara.Rows.Single(entry => entry.ID == assignment.RowId);
            AssertCell(row, "item_01", assignment.EquipType == 3 ? assignment.ItemId : 0);
            AssertCell(row, "itemNum_01", assignment.EquipType == 3 ? assignment.ItemQuantity : 0);
            AssertCell(row, "equip_Accessory01", assignment.EquipType == 2 ? assignment.ItemId : 0);
        }
        else
        {
            var row = verifiedShops.Rows.Single(entry => entry.ID == assignment.RowId);
            AssertCell(row, "equipId", assignment.ItemId);
            AssertCell(row, "equipType", assignment.EquipType);
            AssertCell(row, "sellQuantity", assignment.ShopQuantity!.Value);
            if (assignment.ShopQuantity != -1 && GetCellInt(row, "eventFlag", -1) < 0)
                throw new InvalidDataException(
                    $"Shop row {assignment.RowId} has no stock event flag.");
        }
    }
    AssertGuaranteedEnemyDropRates(verifiedLots, guaranteedEnemyDropRowIds);
    foreach (var placement in enemyPlacements.Where(value => value.ScaledNpcParamId.HasValue))
    {
        var scaled = verifiedNpcs.Rows.Single(row => row.ID == placement.ScaledNpcParamId);
        var source = verifiedNpcs.Rows.Single(row => row.ID == placement.SourceNpcParamId);
        var target = verifiedNpcs.Rows.Single(row => row.ID == placement.TargetNpcParamId);
        if (!placement.Scaling.Equals("vanilla", StringComparison.Ordinal))
        {
            AssertCell(scaled, "hp", GetAreaScaledHp(placement, source));
            foreach (var cell in scaled.Cells.Where(cell =>
                         cell.Def.InternalName.StartsWith(
                             "spEffectID", StringComparison.Ordinal) &&
                         (!placement.PortableBossSanitization ||
                          IsNpcAreaScalingSpEffectField(
                              cell.Def.InternalName))))
            {
                var sourceEffect = GetCellInt(source, cell.Def.InternalName);
                AssertCell(
                    scaled,
                    cell.Def.InternalName,
                    placement.RemoveSkeletonRevival && sourceEffect == 5451 ? 0 : sourceEffect);
            }
        }
        if (placement.RemoveSkeletonRevival && scaled.Cells.Any(cell =>
                IsNpcSpEffectField(cell.Def.InternalName) && Convert.ToInt32(cell.Value) == 5451))
            throw new InvalidDataException($"Skeleton revival effect remained on {placement.SlotId}.");
        if (HasEarlyBossPoiseOverride(placement))
        {
            AssertCell(
                scaled,
                "superArmorDurability",
                GetEarlyBossPoise(placement, target, source));
        }
        AssertCell(scaled, "nameId", GetCellInt(target, "nameId"));
        AssertCell(
            scaled,
            "teamType",
            placement.InitialTeamType ?? GetCellInt(source, "teamType"));
        var expectedDropSource = placement.UseReplacementDrops ? target : source;
        AssertCells(RowCells(expectedDropSource), scaled, IsNpcItemLotField);
        if (placement.PortableBossSanitization)
            AssertCells(
                RowCells(target),
                scaled,
                name => IsNpcSpEffectField(name) &&
                    !IsNpcAreaScalingSpEffectField(name));
        if (placement.MakeTangible)
        {
            AssertCell(scaled, "isGhost", 0);
            AssertCell(scaled, "isChangeWanderGhost", 0);
            AssertCell(scaled, "ghostModelId", -1);
        }
    }
    foreach (var placement in enemyPlacements.Where(value =>
                 value.BaseThinkParamId.HasValue))
    {
        var customized = verifiedThinks.Rows.Single(row =>
            row.ID == placement.TargetThinkParamId);
        var source = verifiedThinks.Rows.Single(row =>
            row.ID == placement.BaseThinkParamId);
        AssertCell(
            customized,
            "battleGoalID",
            GetCellInt(source, "battleGoalID"));
        if (placement.PreserveDestinationPerception)
        {
            var destination = verifiedThinks.Rows.Single(row =>
                row.ID == placement.DestinationThinkParamId);
            var perceptionFields = new HashSet<string>(StringComparer.Ordinal)
            {
                "BattleStartDist", "eye_dist", "ear_dist", "nose_dist",
                "maxBackhomeDist", "backhomeDist", "backhomeBattleDist",
                "SightTargetForgetTime", "SoundTargetForgetTime",
                "eye_angX", "eye_angY", "ear_angX", "ear_angY",
            };
            AssertCells(
                RowCells(destination),
                customized,
                name => perceptionFields.Contains(name));
        }
    }
    if (progressiveScaling)
    {
        for (var milestone = 0; milestone < ProgressiveMilestoneCount; milestone++)
        {
            var effectId = ProgressiveEffectIdBase + milestone;
            var effect = verifiedSpEffects.Rows.SingleOrDefault(row => row.ID == effectId)
                ?? throw new InvalidDataException(
                    $"Progressive scaling effect {effectId} did not persist.");
            var targetRate = 1.0 + 0.1 * (milestone + 1);
            var previousRate = 1.0 + 0.1 * milestone;
            var stepRate = (float)(targetRate / previousRate);
            foreach (var field in new[]
                     {
                         "maxHpRate", "physicsAttackRate", "magicAttackRate",
                         "fireAttackRate", "thunderAttackRate",
                     })
            {
                if (Math.Abs(GetCellFloat(effect, field) - stepRate) > 0.0001)
                    throw new InvalidDataException(
                        $"Progressive scaling effect {effectId} has an invalid {field}.");
            }
        }
    }
    AssertHash(sourcePath, sourceRecord.Sha256, "Source GameParam changed");

    return new GameParamPatchResult(
        new PatchedFile(
            relativeSource,
            outputRelative,
            sourceRecord.Sha256,
            HashFile(outputPath)),
        recoveryFlagRemaps);
}

static void AddProgressiveSpEffectRows(PARAM spEffectParam)
{
    var existingIds = spEffectParam.Rows.Select(row => row.ID).ToHashSet();
    if (Enumerable.Range(0, ProgressiveMilestoneCount)
        .Any(offset => existingIds.Contains(ProgressiveEffectIdBase + offset)))
    {
        throw new InvalidDataException(
            "The reserved progressive SpEffectParam ID range is already in use.");
    }
    var rates = new[]
    {
        "maxHpRate", "physicsAttackRate", "magicAttackRate",
        "fireAttackRate", "thunderAttackRate",
    };

    for (var milestone = 0; milestone < ProgressiveMilestoneCount; milestone++)
    {
        var newId = ProgressiveEffectIdBase + milestone;
        var row = new PARAM.Row(
            newId,
            $"DSR Randomizer Progressive Scaling {milestone + 1}",
            spEffectParam.AppliedParamdef);
        // Row 0 is a special all-zero sentinel in vanilla DSR, not a neutral
        // effect template. A newly constructed row uses the PARAMDEF defaults,
        // including neutral 1.0 HP and attack multipliers.
        var targetRate = 1.0 + 0.1 * (milestone + 1);
        var previousRate = 1.0 + 0.1 * milestone;
        var stepRate = (float)(targetRate / previousRate);
        SetCellFloat(row, "effectEndurance", -1f);
        SetCellFloat(row, "conditionHp", -1f);
        SetCellFloat(row, "motionInterval", 0f);
        SetCell(row, "bCurrHPIndependeMaxHP", 0);
        foreach (var field in rates)
            SetCellFloat(row, field, stepRate);
        spEffectParam.Rows.Add(row);
    }
    spEffectParam.Rows.Sort((left, right) => left.ID.CompareTo(right.ID));
}

static int GetAreaScaledHp(PatchPlacement placement, PARAM.Row areaRow) =>
    placement.NativeHealthFactor.HasValue
        ? (int)Math.Clamp(
            Math.Round(GetCellInt(areaRow, "hp") *
                Math.Clamp(placement.NativeHealthFactor.Value, 0.5f, 2.0f)),
            1, int.MaxValue)
        : GetCellInt(areaRow, "hp");

static void AddScaledNpcRows(PARAM npcParam, List<PatchPlacement> placements)
{
    if (placements.Count == 0)
        return;
    var existingIds = npcParam.Rows.Select(row => row.ID).ToHashSet();
    var originalRows = npcParam.Rows.ToDictionary(row => row.ID);
    var combatFields = new HashSet<string>(StringComparer.Ordinal)
    {
        "hp", "mp", "getSoul", "stamina", "staminaRecoverBaseVel",
        "def_phys", "def_slash", "def_blow", "def_thrust",
        "def_mag", "def_fire", "def_thunder", "defFlickPower",
        "resist_poison", "resist_desease", "resist_blood", "resist_curse",
        "physGuardCutRate", "magGuardCutRate", "fireGuardCutRate",
        "thunGuardCutRate", "slashGuardCutRate", "blowGuardCutRate",
        "thrustGuardCutRate",
    };
    foreach (var cell in npcParam.Rows[0].Cells.Where(cell =>
                 cell.Def.InternalName.StartsWith(
                     "spEffectID", StringComparison.Ordinal)))
    {
        // NPC SpEffects can contain hidden HP, defense, and attack multipliers.
        // Regular replacements inherit these from their destination; portable
        // bosses filter them below to avoid carrying arena-boss effects across.
        combatFields.Add(cell.Def.InternalName);
    }

    foreach (var placement in placements)
    {
        var newId = placement.ScaledNpcParamId!.Value;
        if (!existingIds.Add(newId))
            throw new InvalidDataException($"Duplicate scaled NpcParam ID: {newId}.");
        if (!originalRows.TryGetValue(placement.TargetNpcParamId, out var target))
            throw new InvalidDataException(
                $"Target NpcParam row not found: {placement.TargetNpcParamId}.");
        if (!originalRows.TryGetValue(placement.SourceNpcParamId, out var source))
            throw new InvalidDataException(
                $"Source NpcParam row not found: {placement.SourceNpcParamId}.");

        var scaled = new PARAM.Row(
            newId,
            $"DSR Randomizer {placement.MapId} {placement.SlotId}",
            npcParam.AppliedParamdef);
        CopyCells(RowCells(target), scaled, _ => true);
        if (!placement.Scaling.Equals("vanilla", StringComparison.Ordinal))
        {
            bool InheritCombatField(string name) =>
                combatFields.Contains(name) &&
                !(placement.PortableBossSanitization &&
                  IsNpcSpEffectField(name) &&
                  !IsNpcAreaScalingSpEffectField(name));
            CopyCells(RowCells(source), scaled, InheritCombatField);
            AssertCells(RowCells(source), scaled, InheritCombatField);
            if (placement.NativeHealthFactor.HasValue)
            {
                SetCell(scaled, "hp", GetAreaScaledHp(placement, source));
                // Preserve relative resistance to each physical damage type
                // without importing the source area's absolute defenses.
                var nativePhysical = GetCellInt(target, "def_phys");
                if (nativePhysical > 0)
                    foreach (var field in new[] { "def_slash", "def_blow", "def_thrust" })
                    {
                        var ratio = Math.Clamp(
                            (double)GetCellInt(target, field) / nativePhysical, 0.5, 2.0);
                        SetCell(scaled, field, (int)Math.Clamp(
                            Math.Round(GetCellInt(source, field) * ratio), 0, ushort.MaxValue));
                    }
            }
        }
        if (placement.RemoveSkeletonRevival)
        {
            foreach (var cell in scaled.Cells.Where(cell =>
                         IsNpcSpEffectField(cell.Def.InternalName) && Convert.ToInt32(cell.Value) == 5451))
                SetCell(scaled, cell.Def.InternalName, 0);
        }
        if (HasEarlyBossPoiseOverride(placement))
        {
            // Early arenas can leave a transplanted boss staggered by every
            // light hit. Keep the randomized boss's own poise, with a modest
            // floor based on the arena's vanilla poise (25-40).
            SetCell(
                scaled,
                "superArmorDurability",
                GetEarlyBossPoise(placement, target, source));
        }
        // By default, drops belong to the randomized location. The optional
        // replacement-drop setting instead keeps a regular enemy's native
        // ItemLot references when global enemy-drop randomization is off.
        var dropSource = placement.UseReplacementDrops ? target : source;
        CopyCells(RowCells(dropSource), scaled, IsNpcItemLotField);
        AssertCells(RowCells(dropSource), scaled, IsNpcItemLotField);
        if (placement.MakeTangible)
        {
            // Disable both collision phasing and the wandering-ghost model
            // transition. The latter can make a combat-active replacement
            // completely invisible outside New Londo.
            SetCell(scaled, "isGhost", 0);
            SetCell(scaled, "isChangeWanderGhost", 0);
            SetCell(scaled, "ghostModelId", -1);
        }
        // A replacement may use a neutral/friendly PARAM team in its vanilla
        // arena (Gwyndolin is the important example). Preserve the destination
        // encounter's allegiance unless a passive slot explicitly overrides it.
        SetCell(
            scaled,
            "teamType",
            placement.InitialTeamType ?? GetCellInt(source, "teamType"));
        AssertCells(
            RowCells(target),
            scaled,
            name =>
                !(combatFields.Contains(name) &&
                  !(placement.PortableBossSanitization &&
                    IsNpcSpEffectField(name) &&
                    !IsNpcAreaScalingSpEffectField(name))) &&
                !(HasEarlyBossPoiseOverride(placement) &&
                  name == "superArmorDurability") &&
                name != "teamType" &&
                !IsNpcItemLotField(name) &&
                !(placement.MakeTangible &&
                  name is "isGhost" or "isChangeWanderGhost" or "ghostModelId"));
        if (placement.PortableBossSanitization)
        {
            // Preserve model-specific effects, but not the replacement's
            // level multiplier. Keeping a late-game boss's 7008-7014 effect
            // made early replacements retain up to 2.5x HP and 3x defense.
            AssertCells(
                RowCells(target),
                scaled,
                name => IsNpcSpEffectField(name) &&
                    !IsNpcAreaScalingSpEffectField(name));
        }
        if (HasEarlyBossPoiseOverride(placement))
        {
            AssertCell(
                scaled,
                "superArmorDurability",
                GetEarlyBossPoise(placement, target, source));
        }
        AssertCell(
            scaled,
            "teamType",
            placement.InitialTeamType ?? GetCellInt(source, "teamType"));
        if (placement.MakeTangible)
        {
            AssertCell(scaled, "isGhost", 0);
            AssertCell(scaled, "isChangeWanderGhost", 0);
            AssertCell(scaled, "ghostModelId", -1);
        }
        npcParam.Rows.Add(scaled);
    }
    npcParam.Rows.Sort((left, right) => left.ID.CompareTo(right.ID));
}

static void AddCustomThinkRows(PARAM thinkParam, List<PatchPlacement> placements)
{
    if (placements.Count == 0)
        return;
    var existingIds = thinkParam.Rows.Select(row => row.ID).ToHashSet();
    var originalRows = thinkParam.Rows.ToDictionary(row => row.ID);
    foreach (var group in placements.GroupBy(placement =>
                 placement.TargetThinkParamId))
    {
        var placement = group.First();
        if (group.Any(candidate =>
                candidate.BaseThinkParamId != placement.BaseThinkParamId ||
                candidate.DestinationThinkParamId !=
                    placement.DestinationThinkParamId ||
                candidate.PreserveDestinationPerception !=
                    placement.PreserveDestinationPerception))
        {
            throw new InvalidDataException(
                $"Conflicting custom NpcThinkParam definition: {group.Key}.");
        }
        var newId = placement.TargetThinkParamId;
        if (!existingIds.Add(newId))
            throw new InvalidDataException(
                $"Duplicate custom NpcThinkParam ID: {newId}.");
        if (!placement.BaseThinkParamId.HasValue ||
            !originalRows.TryGetValue(placement.BaseThinkParamId.Value, out var source))
        {
            throw new InvalidDataException(
                $"Source NpcThinkParam row not found: {placement.BaseThinkParamId}.");
        }

        var customized = new PARAM.Row(
            newId,
            $"DSR Randomizer AI {placement.MapId} {placement.SlotId}",
            thinkParam.AppliedParamdef);
        CopyCells(RowCells(source), customized, _ => true);
        if (placement.PreserveDestinationPerception)
        {
            if (!placement.DestinationThinkParamId.HasValue ||
                !originalRows.TryGetValue(
                    placement.DestinationThinkParamId.Value, out var destination))
            {
                throw new InvalidDataException(
                    $"Destination NpcThinkParam row not found: " +
                    $"{placement.DestinationThinkParamId}.");
            }
            var perceptionFields = new HashSet<string>(StringComparer.Ordinal)
            {
                // Sight, hearing and smell, together with the destination's
                // pursuit/leash distances, govern how far a replacement can
                // detect and follow the player through adjacent passages.
                "BattleStartDist", "eye_dist", "ear_dist", "nose_dist",
                "maxBackhomeDist", "backhomeDist", "backhomeBattleDist",
                "SightTargetForgetTime", "SoundTargetForgetTime",
                "eye_angX", "eye_angY", "ear_angX", "ear_angY",
            };
            CopyCells(
                RowCells(destination),
                customized,
                name => perceptionFields.Contains(name));
            AssertCells(
                RowCells(destination),
                customized,
                name => perceptionFields.Contains(name));
        }
        AssertCell(
            customized,
            "battleGoalID",
            GetCellInt(source, "battleGoalID"));
        thinkParam.Rows.Add(customized);
    }
    thinkParam.Rows.Sort((left, right) => left.ID.CompareTo(right.ID));
}

static void SetCell(PARAM.Row row, string name, int value)
{
    var cell = row.Cells.Single(entry =>
        entry.Def.InternalName.Equals(name, StringComparison.Ordinal));
    cell.Value = Convert.ChangeType(value, cell.Value.GetType());
}

static void SetCellFloat(PARAM.Row row, string name, float value)
{
    var cell = row.Cells.Single(entry =>
        entry.Def.InternalName.Equals(name, StringComparison.Ordinal));
    cell.Value = Convert.ChangeType(value, cell.Value.GetType());
}

static bool IsArmorField(string name) =>
    name is "equip_Helm" or "equip_Armer" or "equip_Gaunt" or "equip_Leg";

static void ValidateStartingEquipmentPools(
    StartingEquipmentPools pools,
    RandomStartingEquipment equipment,
    HashSet<int> vanillaWeaponIds,
    HashSet<int> vanillaArmorIds)
{
    static void Require(List<ItemCandidate> pool, int id, string slot)
    {
        if (!pool.Any(item => item.Id == id))
            throw new InvalidDataException(
                $"Item {id} is not in the valid {slot} pool.");
    }
    if (!equipment.PreserveVanillaArmor)
    {
        Require(pools.Helms, equipment.Helm, "helmet");
        Require(pools.Armors, equipment.Armor, "chest armor");
        Require(pools.Gauntlets, equipment.Gauntlets, "gauntlets");
        Require(pools.Legs, equipment.Legs, "leg armor");
    }
    foreach (var id in new[]
             {
                 equipment.PickupWeapon,
                 equipment.PickupOffhand,
                 equipment.PickupSpecial ?? -1,
             })
    {
        if (id > 0 && id % 1_000 != 0)
            throw new InvalidDataException(
                $"Reinforced weapon {id} cannot be used as a starting pickup.");
        if (vanillaWeaponIds.Contains(id))
            throw new InvalidDataException(
                $"Vanilla starting weapon {id} appeared in the randomized pool.");
    }
    foreach (var id in equipment.PreserveVanillaArmor
                 ? Array.Empty<int>()
                 : new[]
                 {
                     equipment.Helm,
                     equipment.Armor,
                     equipment.Gauntlets,
                     equipment.Legs,
                 })
    {
        if (vanillaArmorIds.Contains(id))
            throw new InvalidDataException(
                $"Vanilla starting armor {id} appeared in the randomized pool.");
    }
}

static void SetStartingArmor(
    PARAM.Row row,
    RandomStartingEquipment equipment)
{
    SetCell(row, "equip_Helm", equipment.Helm);
    SetCell(row, "equip_Armer", equipment.Armor);
    SetCell(row, "equip_Gaunt", equipment.Gauntlets);
    SetCell(row, "equip_Leg", equipment.Legs);
}

static void AssertStartingArmor(
    PARAM.Row row,
    RandomStartingEquipment equipment)
{
    AssertCell(row, "equip_Helm", equipment.Helm);
    AssertCell(row, "equip_Armer", equipment.Armor);
    AssertCell(row, "equip_Gaunt", equipment.Gauntlets);
    AssertCell(row, "equip_Leg", equipment.Legs);
}

static void AssertCell(PARAM.Row row, string name, int expected)
{
    var actual = GetCellInt(row, name);
    if (actual != expected)
        throw new InvalidDataException(
            $"Validation failed for {row.ID}:{name}; expected {expected}, got {actual}.");
}

static bool IsEquipmentField(string name) =>
    name.StartsWith("equip_", StringComparison.Ordinal) ||
    name.StartsWith("item_", StringComparison.Ordinal) ||
    name.StartsWith("itemNum_", StringComparison.Ordinal) ||
    name is "arrowNum" or "boltNum" or "subArrowNum" or "subBoltNum";

static bool IsNpcItemLotField(string name) =>
    name.StartsWith("itemLotId_", StringComparison.OrdinalIgnoreCase);

static bool IsItemLotPayloadField(string name) =>
    !name.Contains("FlagId", StringComparison.OrdinalIgnoreCase) &&
    (name.StartsWith("lotItem", StringComparison.Ordinal) ||
     name.StartsWith("cumulateLotPoint", StringComparison.Ordinal));

static void ApplyGuaranteedEnemyDropRates(PARAM itemLotParam, List<int> rowIds)
{
    const int guaranteedTotal = 1_000;
    foreach (var rowId in rowIds)
    {
        var row = itemLotParam.Rows.SingleOrDefault(entry => entry.ID == rowId)
            ?? throw new InvalidDataException(
                $"Enemy Item Lot row {rowId} is missing.");
        var occupiedSlots = Enumerable.Range(1, 8)
            .Where(slot =>
                GetCellInt(row, $"lotItemId{slot:00}", 0) > 0)
            .ToList();
        if (occupiedSlots.Count == 0)
            continue;

        var weights = occupiedSlots
            .Select(slot => Math.Max(
                0,
                GetCellInt(row, $"lotItemBasePoint{slot:00}", 0)))
            .ToArray();
        if (weights.Sum() == 0)
            Array.Fill(weights, 1);
        var weightTotal = weights.Sum();
        var allocations = weights
            .Select(weight => (int)((long)guaranteedTotal * weight / weightTotal))
            .ToArray();
        var remainderOrder = weights
            .Select((weight, index) => new
            {
                Index = index,
                Remainder = (long)guaranteedTotal * weight % weightTotal,
            })
            .OrderByDescending(entry => entry.Remainder)
            .ThenBy(entry => entry.Index)
            .ToList();
        var remaining = guaranteedTotal - allocations.Sum();
        for (var index = 0; index < remaining; index++)
            allocations[remainderOrder[index].Index]++;

        for (var slot = 1; slot <= 8; slot++)
        {
            var occupiedIndex = occupiedSlots.IndexOf(slot);
            SetCell(
                row,
                $"lotItemBasePoint{slot:00}",
                occupiedIndex >= 0 ? allocations[occupiedIndex] : 0);
            SetCell(row, $"cumulateLotPoint{slot:00}", 0);
        }
    }
}

static void AssertGuaranteedEnemyDropRates(PARAM itemLotParam, List<int> rowIds)
{
    const int guaranteedTotal = 1_000;
    foreach (var rowId in rowIds)
    {
        var row = itemLotParam.Rows.Single(entry => entry.ID == rowId);
        var occupiedSlots = Enumerable.Range(1, 8)
            .Where(slot =>
                GetCellInt(row, $"lotItemId{slot:00}", 0) > 0)
            .ToList();
        if (occupiedSlots.Count == 0)
            continue;
        var occupiedTotal = occupiedSlots.Sum(slot =>
            GetCellInt(row, $"lotItemBasePoint{slot:00}", 0));
        var emptyPoints = Enumerable.Range(1, 8)
            .Where(slot => !occupiedSlots.Contains(slot))
            .Sum(slot => GetCellInt(row, $"lotItemBasePoint{slot:00}", 0));
        var cumulativePoints = Enumerable.Range(1, 8)
            .Sum(slot => GetCellInt(row, $"cumulateLotPoint{slot:00}", 0));
        if (occupiedTotal != guaranteedTotal ||
            emptyPoints != 0 ||
            cumulativePoints != 0)
        {
            throw new InvalidDataException(
                $"Enemy Item Lot {rowId} does not have a guaranteed drop rate.");
        }
    }
}

static int GetCellInt(PARAM.Row row, string name, int fallback = -1)
{
    var cell = row.Cells.SingleOrDefault(entry =>
        entry.Def.InternalName.Equals(name, StringComparison.OrdinalIgnoreCase));
    return cell == null ? fallback : Convert.ToInt32(cell.Value);
}

static float GetCellFloat(PARAM.Row row, string name, float fallback = -1)
{
    var cell = row.Cells.SingleOrDefault(entry =>
        entry.Def.InternalName.Equals(name, StringComparison.OrdinalIgnoreCase));
    return cell == null ? fallback : Convert.ToSingle(cell.Value);
}

static void ApplyRowMappings(
    PARAM param,
    List<RowPlacement> placements,
    Func<string, bool> include,
    string category)
{
    if (placements.Count == 0)
        return;
    var relevantIds = placements
        .SelectMany(placement => new[] { placement.RowId, placement.SourceRowId })
        .ToHashSet();
    var rows = param.Rows
        .Where(row => relevantIds.Contains(row.ID))
        .ToDictionary(row => row.ID);
    if (rows.Count != relevantIds.Count)
        throw new InvalidDataException($"Rows are missing from the {category} category.");
    var snapshots = rows.ToDictionary(pair => pair.Key, pair => RowCells(pair.Value));
    foreach (var placement in placements)
        CopyCells(snapshots[placement.SourceRowId], rows[placement.RowId], include);
    foreach (var placement in placements)
        AssertCells(snapshots[placement.SourceRowId], rows[placement.RowId], include);
}

static void CopyCells(
    IReadOnlyDictionary<string, object> source,
    PARAM.Row target,
    Func<string, bool> include)
{
    foreach (var targetCell in target.Cells)
    {
        var name = targetCell.Def.InternalName;
        if (include(name))
            targetCell.Value = source[name];
    }
}

static void AssertCells(
    IReadOnlyDictionary<string, object> expected,
    PARAM.Row actual,
    Func<string, bool> include)
{
    foreach (var cell in actual.Cells.Where(cell => include(cell.Def.InternalName)))
    {
        var expectedValue = expected[cell.Def.InternalName];
        if (!Equals(cell.Value, expectedValue))
            throw new InvalidDataException(
                $"Validation failed for {actual.ID}:{cell.Def.InternalName}.");
    }
}

static ActivationReport InstallPackage(
    string gameDirectory,
    string packageDirectory,
    JsonSerializerOptions jsonOptions)
{
    EnsureGameClosed();
    var patchManifestPath = Path.Combine(packageDirectory, "patch-manifest.json");
    if (!File.Exists(patchManifestPath))
        throw new FileNotFoundException("Patch manifest not found.", patchManifestPath);

    var patchReport = JsonSerializer.Deserialize<PatchReport>(
        File.ReadAllText(patchManifestPath), jsonOptions)
        ?? throw new InvalidDataException("Invalid patch manifest.");
    var patchFiles = GetPatchFiles(patchReport);
    if (patchFiles.Count == 0)
        throw new InvalidOperationException("The package contains no changed files.");

    var activationPath = Path.Combine(packageDirectory, "activation-manifest.json");
    if (File.Exists(activationPath))
    {
        var previous = JsonSerializer.Deserialize<ActivationReport>(
            File.ReadAllText(activationPath), jsonOptions);
        if (previous?.Active == true)
            throw new InvalidOperationException(
                "This package is already active. Restore it before installing it again.");
    }

    var backupRoot = Path.Combine(packageDirectory, "backup");
    Directory.CreateDirectory(backupRoot);

    // Validate everything before the first write.
    foreach (var file in patchFiles)
    {
        var sourcePath = ResolveGamePath(gameDirectory, file.Source);
        var patchPath = ResolvePackagePath(packageDirectory, file.Output);
        if (!File.Exists(sourcePath))
            throw new FileNotFoundException("Game file not found.", sourcePath);
        if (!File.Exists(patchPath))
            throw new FileNotFoundException("Package file not found.", patchPath);
        AssertHash(sourcePath, file.SourceSha256, $"{file.Source} is not vanilla");
        AssertHash(patchPath, file.OutputSha256, $"Patch {file.Source} is corrupted");
    }

    var installed = new List<ActivationFile>();
    try
    {
        foreach (var file in patchFiles)
        {
            var sourcePath = ResolveGamePath(gameDirectory, file.Source);
            var patchPath = ResolvePackagePath(packageDirectory, file.Output);
            var backupPath = Path.Combine(
                backupRoot, file.Source.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(backupPath)!);
            if (File.Exists(backupPath))
                AssertHash(backupPath, file.SourceSha256, $"Invalid backup for {file.Source}");
            else
                File.Copy(sourcePath, backupPath, false);

            AtomicCopy(patchPath, sourcePath);
            AssertHash(sourcePath, file.OutputSha256, $"Failed to install {file.Source}");
            installed.Add(new ActivationFile(
                file.Source,
                Path.GetRelativePath(packageDirectory, backupPath).Replace('\\', '/'),
                file.SourceSha256,
                file.OutputSha256));
        }
    }
    catch
    {
        foreach (var file in installed)
        {
            var sourcePath = ResolveGamePath(gameDirectory, file.RelativePath);
            var backupPath = ResolvePackagePath(packageDirectory, file.Backup);
            AtomicCopy(backupPath, sourcePath);
        }
        throw;
    }

    var report = new ActivationReport(
        1,
        true,
        DateTimeOffset.UtcNow,
        null,
        installed);
    File.WriteAllText(
        activationPath,
        JsonSerializer.Serialize(report, jsonOptions) + Environment.NewLine);
    return report;
}

static ActivationReport RestorePackage(
    string gameDirectory,
    string packageDirectory,
    JsonSerializerOptions jsonOptions)
{
    EnsureGameClosed();
    var activationPath = Path.Combine(packageDirectory, "activation-manifest.json");
    if (!File.Exists(activationPath))
        throw new FileNotFoundException("Activation manifest not found.", activationPath);
    var activation = JsonSerializer.Deserialize<ActivationReport>(
        File.ReadAllText(activationPath), jsonOptions)
        ?? throw new InvalidDataException("Invalid activation manifest.");
    if (!activation.Active)
        throw new InvalidOperationException("This package is already inactive.");

    // Never restore over files changed by another tool after installation.
    foreach (var file in activation.Files)
    {
        var installedPath = ResolveGamePath(gameDirectory, file.RelativePath);
        var backupPath = ResolvePackagePath(packageDirectory, file.Backup);
        AssertHash(installedPath, file.PatchSha256, $"Active file {file.RelativePath} changed");
        AssertHash(backupPath, file.SourceSha256, $"Backup {file.RelativePath} is corrupted");
    }
    foreach (var file in activation.Files)
    {
        var installedPath = ResolveGamePath(gameDirectory, file.RelativePath);
        var backupPath = ResolvePackagePath(packageDirectory, file.Backup);
        AtomicCopy(backupPath, installedPath);
        AssertHash(installedPath, file.SourceSha256, $"Failed to restore {file.RelativePath}");
    }

    var restored = activation with
    {
        Active = false,
        RestoredAt = DateTimeOffset.UtcNow,
    };
    File.WriteAllText(
        activationPath,
        JsonSerializer.Serialize(restored, jsonOptions) + Environment.NewLine);
    return restored;
}

static void EnsureGameClosed()
{
    if (Process.GetProcessesByName("DarkSoulsRemastered").Length > 0)
        throw new InvalidOperationException(
            "Close Dark Souls Remastered before installing or restoring the mod.");
}

static List<PatchedFile> GetPatchFiles(PatchReport report)
{
    var files = report.PatchedMaps.Select(map => new PatchedFile(
        map.Source, map.Output, map.SourceSha256, map.OutputSha256)).ToList();
    files.AddRange(report.LuaBundles ?? new List<PatchedFile>());
    files.AddRange(report.Events ?? new List<PatchedFile>());
    if (report.FfxBundle != null)
        files.Add(report.FfxBundle);
    if (report.GameParam != null)
        files.Add(report.GameParam);
    return files;
}

static string ResolveGamePath(string gameDirectory, string relativePath)
{
    var resolved = Path.GetFullPath(Path.Combine(
        gameDirectory, relativePath.Replace('/', Path.DirectorySeparatorChar)));
    var relative = Path.GetRelativePath(gameDirectory, resolved);
    if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
        throw new InvalidDataException("A path outside the game installation was detected.");
    return resolved;
}

static string ResolvePackagePath(string packageDirectory, string relativePath)
{
    var resolved = Path.GetFullPath(Path.Combine(
        packageDirectory,
        relativePath.Replace('/', Path.DirectorySeparatorChar)));
    var relative = Path.GetRelativePath(packageDirectory, resolved);
    if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
        throw new InvalidDataException("A path outside the package was detected.");
    return resolved;
}

static void AssertHash(string filePath, string expected, string message)
{
    if (!File.Exists(filePath) ||
        !HashFile(filePath).Equals(expected, StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException($"{message}: {filePath}");
}

static void AtomicCopy(string sourcePath, string destinationPath)
{
    var temporaryPath = destinationPath + ".dsr-randomizer.tmp";
    File.Copy(sourcePath, temporaryPath, true);
    File.Move(temporaryPath, destinationPath, true);
}

static EnemyPartSnapshot SnapshotEnemy(MSB1.Part.EnemyBase enemy) => new(
    enemy.ModelName,
    enemy.NPCParamID,
    enemy.ThinkParamID,
    enemy.TalkID,
    enemy.CharaInitID,
    enemy.CollisionName,
    enemy.Position.X,
    enemy.Position.Y,
    enemy.Position.Z,
    enemy.Rotation.X,
    enemy.Rotation.Y,
    enemy.Rotation.Z,
    enemy.Scale.X,
    enemy.Scale.Y,
    enemy.Scale.Z,
    enemy.EntityID,
    string.Join("\u001f", enemy.MovePointNames),
    enemy.InitAnimID,
    enemy.DamageAnimID,
    enemy.PointMoveType,
    enemy.PlatoonID);

static void AssertSpawnUnchanged(
    EnemyPartSnapshot original,
    MSB1.Part.EnemyBase verified,
    string mapId,
    float? expectedX = null,
    float? expectedY = null,
    float? expectedZ = null,
    float? expectedRotationY = null,
    string? expectedCollisionName = null,
    int? expectedEntityId = null)
{
    if (verified.Position.X != (expectedX ?? original.PositionX) ||
        verified.Position.Y != (expectedY ?? original.PositionY) ||
        verified.Position.Z != (expectedZ ?? original.PositionZ) ||
        verified.Rotation.X != original.RotationX ||
        verified.Rotation.Y != (expectedRotationY ?? original.RotationY) ||
        verified.Rotation.Z != original.RotationZ ||
        verified.Scale.X != original.ScaleX ||
        verified.Scale.Y != original.ScaleY ||
        verified.Scale.Z != original.ScaleZ ||
        verified.EntityID != (expectedEntityId ?? original.EntityId) ||
        verified.TalkID != original.TalkId ||
        verified.CharaInitID != original.CharaInitId ||
        verified.CollisionName !=
            (expectedCollisionName ?? original.CollisionName) ||
        string.Join("\u001f", verified.MovePointNames) != original.MovePoints ||
        verified.PointMoveType != original.PointMoveType ||
        verified.PlatoonID != original.PlatoonId)
    {
        throw new InvalidDataException(
            $"Spawn metadata changed unexpectedly in {mapId}: {verified.Name}.");
    }
}

static HashSet<int> ReadEventModelLockedEntities(string eventPath)
{
    var result = new HashSet<int>();
    var emevd = EMEVD.Read(eventPath);
    foreach (var instruction in emevd.Events.SelectMany(entry => entry.Instructions))
    {
        var modelSpecific =
            (instruction.Bank == 2003 && instruction.ID == 18) ||
            (instruction.Bank == 2004 && instruction.ID is 9 or 17 or 41);
        if (!modelSpecific || instruction.ArgData.Length < 4)
            continue;
        var entityId = BitConverter.ToInt32(instruction.ArgData, 0);
        if (entityId >= 0)
            result.Add(entityId);
    }
    return result;
}

static Dictionary<int, int> ApplyItemAssignments(
    PARAM itemLotParam,
    PARAM shopParam,
    PARAM charaParam,
    List<ItemAssignment> assignments)
{
    if (assignments.Count == 0)
        return new Dictionary<int, int>();
    var duplicateTarget = assignments
        .GroupBy(entry => (entry.TargetKind, entry.RowId, entry.TargetSlot))
        .FirstOrDefault(group => group.Count() > 1);
    if (duplicateTarget != null)
        throw new InvalidDataException(
            $"Duplicate randomized item target: {duplicateTarget.Key}.");
    var originalItemLotFlags = itemLotParam.Rows.ToDictionary(
        row => row.ID,
        row => GetCellInt(row, "getItemFlagId", -1));
    var recoveryItemIdentities = itemLotParam.Rows
        .Where(row => row.ID is >= 4000 and <= 4070)
        .SelectMany(row => Enumerable.Range(1, 8).Select(slot =>
            (Category: GetCellInt(row, $"lotItemCategory{slot:00}"),
             ItemId: GetCellInt(row, $"lotItemId{slot:00}"))))
        .Where(item => item.ItemId > 0)
        .ToHashSet();
    var stockFlags = shopParam.Rows
        .Select(row => GetCellInt(row, "eventFlag", -1))
        .Where(flag => flag >= 0)
        .ToHashSet();
    int StockFlagFor(PARAM.Row row)
    {
        var candidate = 19_000_000 + row.ID * 10;
        while (stockFlags.Contains(candidate))
            candidate += 10;
        stockFlags.Add(candidate);
        return candidate;
    }
    foreach (var assignment in assignments)
    {
        if (assignment.TargetKind == "lot")
        {
            if (!assignment.TargetSlot.HasValue ||
                assignment.TargetSlot.Value is < 1 or > 8)
                throw new InvalidDataException("Item-lot assignment has an invalid slot.");
            var row = itemLotParam.Rows.SingleOrDefault(row => row.ID == assignment.RowId)
                ?? throw new InvalidDataException(
                    $"Item-lot row {assignment.RowId} is missing.");
            var suffix = assignment.TargetSlot.Value.ToString("00");
            SetCell(row, $"lotItemId{suffix}", assignment.ItemId);
            SetCell(row, $"lotItemCategory{suffix}", assignment.ItemCategory);
            SetCell(row, $"lotItemNum{suffix}", assignment.ItemQuantity);
            AssertCell(row, $"lotItemId{suffix}", assignment.ItemId);
            AssertCell(row, $"lotItemCategory{suffix}", assignment.ItemCategory);
            AssertCell(row, $"lotItemNum{suffix}", assignment.ItemQuantity);
        }
        else if (assignment.TargetKind == "startingGift")
        {
            if (assignment.RowId is < 2401 or > 2408 ||
                assignment.EquipType is not (2 or 3) ||
                assignment.ItemQuantity is < 1 or > 99)
                throw new InvalidDataException("Invalid starting-gift assignment.");
            var row = charaParam.Rows.Single(row => row.ID == assignment.RowId);
            SetCell(row, "item_01", assignment.EquipType == 3 ? assignment.ItemId : 0);
            SetCell(row, "itemNum_01", assignment.EquipType == 3 ? assignment.ItemQuantity : 0);
            SetCell(row, "equip_Accessory01", assignment.EquipType == 2 ? assignment.ItemId : 0);
        }
        else if (assignment.TargetKind == "shop")
        {
            var row = shopParam.Rows.SingleOrDefault(row => row.ID == assignment.RowId)
                ?? throw new InvalidDataException(
                    $"Shop row {assignment.RowId} is missing.");
            SetCell(row, "equipId", assignment.ItemId);
            SetCell(row, "equipType", assignment.EquipType);
            SetCell(
                row,
                "sellQuantity",
                assignment.ShopQuantity
                    ?? throw new InvalidDataException(
                        "Shop assignment has no purchase limit."));
            var existingStockFlag = GetCellInt(row, "eventFlag", -1);
            SetCell(
                row,
                "eventFlag",
                assignment.ShopQuantity == -1
                    ? -1
                    : existingStockFlag >= 0 ? existingStockFlag : StockFlagFor(row));
            AssertCell(row, "equipId", assignment.ItemId);
            AssertCell(row, "equipType", assignment.EquipType);
            AssertCell(row, "sellQuantity", assignment.ShopQuantity.Value);
        }
        else
        {
            throw new InvalidDataException(
                $"Unknown randomized item target kind: {assignment.TargetKind}.");
        }
    }
    // Keep every lot's original acquisition flag. For ground loot this is the
    // persistent "already picked up" state; clearing or moving it lets the
    // pickup return after a death-triggered map reload. The Firelink recovery
    // event is redirected when a recoverable item itself moves.
    var recoveryFlagRemaps = new Dictionary<int, int>();
    foreach (var assignment in assignments.Where(assignment =>
                 assignment.SourceTargetKind == "lot" &&
                 assignment.TargetKind != "startingGift" &&
                 recoveryItemIdentities.Contains(
                     (assignment.ItemCategory, assignment.ItemId))))
    {
        var sourceFlag = originalItemLotFlags.GetValueOrDefault(
            assignment.SourceRowId, -1);
        if (sourceFlag < 0)
            continue;
        var targetFlag = assignment.TargetKind == "lot"
            ? originalItemLotFlags.GetValueOrDefault(assignment.RowId, -1)
            : GetCellInt(
                shopParam.Rows.Single(row => row.ID == assignment.RowId),
                "eventFlag", -1);
        if (targetFlag < 0 || targetFlag == sourceFlag)
            continue;
        if (recoveryFlagRemaps.TryGetValue(sourceFlag, out var existing) &&
            existing != targetFlag)
        {
            throw new InvalidDataException(
                $"Recovery flag {sourceFlag} was assigned to multiple locations.");
        }
        recoveryFlagRemaps[sourceFlag] = targetFlag;
    }
    return recoveryFlagRemaps;
}

static void LimitRepeatedEnemyEquipmentDrops(
    PARAM itemLotParam,
    PARAM shopParam,
    GameCatalog catalog,
    List<ItemAssignment> assignments)
{
    // Per-slot acquisition flags suppress repeat equipment without suppressing
    // the consumables or other equipment in the same enemy drop table.
    var excluded = catalog.WorldItemLots.Select(lot => lot.RowId)
        .Concat(catalog.Gifts.Select(lot => lot.RowId))
        .Concat(catalog.BossRewardLots.Select(lot => lot.RowId))
        .Concat(catalog.LordSoulLots.Select(lot => lot.RowId))
        .ToHashSet();
    var eligible = catalog.EnemyDropLots.Select(lot => lot.RowId)
        .Where(id => id >= 20_000_000 && !excluded.Contains(id)).ToHashSet();
    var usedFlags = itemLotParam.Rows.Select(row => GetCellInt(row, "getItemFlagId", -1))
        .Concat(itemLotParam.Rows.SelectMany(row => Enumerable.Range(1, 8)
            .Select(slot => GetCellInt(row, $"getItemFlagId{slot:00}", 0))))
        .Concat(shopParam.Rows.Select(row => GetCellInt(row, "eventFlag", -1)))
        .Where(flag => flag > 0).ToHashSet();
    var flagsByItem = new Dictionary<(int, int), int>();
    var nextFlag = 19_500_000;
    var rows = itemLotParam.Rows.ToDictionary(row => row.ID);
    foreach (var item in assignments.Where(a => a.TargetKind == "lot" &&
                 eligible.Contains(a.RowId) && a.TargetSlot.HasValue &&
                 a.EquipType is 0 or 1 or 2)
             .OrderBy(a => a.RowId).ThenBy(a => a.TargetSlot))
    {
        var row = rows[item.RowId];
        // Keep vanilla one-time rewards and any existing per-slot flags intact.
        if (GetCellInt(row, "getItemFlagId", -1) > 0) continue;
        var field = $"getItemFlagId{item.TargetSlot:00}";
        if (GetCellInt(row, field, 0) != 0) continue;
        var key = (item.ItemCategory, item.ItemId);
        if (!flagsByItem.TryGetValue(key, out var flag))
        {
            while (usedFlags.Contains(nextFlag)) nextFlag++;
            flag = nextFlag++;
            usedFlags.Add(flag);
            flagsByItem.Add(key, flag);
        }
        SetCell(row, field, flag);
    }
}

static HashSet<int> ReadEventAwardItemLots(string eventPath)
{
    var result = new HashSet<int>();
    var emevd = EMEVD.Read(eventPath);
    foreach (var instruction in emevd.Events
                 .SelectMany(entry => entry.Instructions)
                 .Where(instruction =>
                     instruction.Bank == 2003 &&
                     instruction.ID == 36 &&
                     instruction.ArgData.Length >= 4))
    {
        var itemLotId = BitConverter.ToInt32(instruction.ArgData, 0);
        if (itemLotId > 0)
            result.Add(itemLotId);
    }
    return result;
}

static EnemySlotRecord ToSlot(
    string mapId,
    MSB1.Part.EnemyBase enemy,
    bool dummy,
    EnemyMetadataLookup metadata,
    HashSet<int> eventModelLockedEntities)
{
    metadata.Npcs.TryGetValue(enemy.NPCParamID, out var npc);
    metadata.Thinks.TryGetValue(enemy.ThinkParamID, out var think);
    var movePoints = enemy.MovePointNames
        .Where(name => !string.IsNullOrWhiteSpace(name))
        .ToArray();
    var riskFlags = new List<string>();
    if (dummy) riskFlags.Add("dummy");
    if (enemy.EntityID >= 0) riskFlags.Add("entity-id");
    var eventModelLocked = eventModelLockedEntities.Contains(enemy.EntityID);
    if (eventModelLocked) riskFlags.Add("model-specific-event");
    if (enemy.TalkID > 0) riskFlags.Add("talk");
    if (enemy.CharaInitID >= 0) riskFlags.Add("character-init");
    if (movePoints.Length > 0) riskFlags.Add("patrol");
    if (npc == null) riskFlags.Add("missing-npc-param");
    if (think == null) riskFlags.Add("missing-think-param");
    if (npc?.TeamType >= 2) riskFlags.Add("friendly-or-neutral");
    if (enemy.ModelName == "c0000") riskFlags.Add("human-npc");
    var safeCandidate =
        !dummy &&
        enemy.TalkID <= 0 &&
        enemy.CharaInitID < 0 &&
        movePoints.Length == 0 &&
        enemy.ModelName != "c0000" &&
        enemy.NPCParamID >= 0 &&
        enemy.ThinkParamID >= 0 &&
        npc?.TeamType == 0 &&
        think != null &&
        enemy.ModelName.StartsWith('c');

    return new EnemySlotRecord(
        $"{mapId}:{enemy.Name}",
        mapId,
        enemy.Name,
        enemy.ModelName,
        enemy.EntityID,
        enemy.NPCParamID,
        enemy.ThinkParamID,
        enemy.TalkID,
        enemy.CharaInitID,
        enemy.CollisionName,
        new VectorRecord(enemy.Position.X, enemy.Position.Y, enemy.Position.Z),
        new VectorRecord(enemy.Rotation.X, enemy.Rotation.Y, enemy.Rotation.Z),
        movePoints,
        dummy,
        enemy.EntityID >= 0,
        eventModelLocked,
        riskFlags.ToArray(),
        safeCandidate,
        npc?.TeamType ?? -1,
        npc?.NpcType ?? -1,
        npc?.MoveType ?? -1,
        npc?.HitHeight ?? -1,
        npc?.HitRadius ?? -1,
        npc?.HitYOffset ?? 0,
        npc?.BaseHp ?? -1,
        npc?.SoulReward ?? -1,
        think?.BattleStartDistance ?? -1,
        think?.EyeDistance ?? -1,
        think?.EarDistance ?? -1,
        think?.DisablePathMove ?? false,
        think?.BattleGoalId ?? -1);
}

static SourceFile DescribeSource(string filePath, string root)
{
    var info = new FileInfo(filePath);
    using var stream = File.OpenRead(filePath);
    var hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    return new SourceFile(
        Path.GetRelativePath(root, filePath).Replace('\\', '/'),
        info.Length,
        info.LastWriteTimeUtc,
        hash);
}

static string HashFile(string filePath)
{
    using var stream = File.OpenRead(filePath);
    return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
}

static Dictionary<string, string> CreateMapNames() => new()
{
    ["m10_00_00_00"] = "Depths",
    ["m10_01_00_00"] = "Undead Burg / Undead Parish",
    ["m10_02_00_00"] = "Firelink Shrine",
    ["m11_00_00_00"] = "Painted World of Ariamis",
    ["m12_00_00_00"] = "Darkroot Garden / Darkroot Basin",
    ["m12_00_00_01"] = "Darkroot Garden / Darkroot Basin",
    ["m12_01_00_00"] = "Oolacile / Royal Wood",
    ["m13_00_00_00"] = "The Catacombs",
    ["m13_01_00_00"] = "Tomb of the Giants",
    ["m13_02_00_00"] = "Great Hollow / Ash Lake",
    ["m14_00_00_00"] = "Blighttown / Quelaag's Domain",
    ["m14_01_00_00"] = "Demon Ruins / Lost Izalith",
    ["m15_00_00_00"] = "Sen's Fortress",
    ["m15_01_00_00"] = "Anor Londo",
    ["m16_00_00_00"] = "New Londo Ruins / Valley of Drakes",
    ["m17_00_00_00"] = "The Duke's Archives / Crystal Cave",
    ["m18_00_00_00"] = "Kiln of the First Flame",
    ["m18_01_00_00"] = "Undead Asylum",
};

record GameCatalog(
    int SchemaVersion,
    DateTimeOffset GeneratedAt,
    string Game,
    string Mode,
    List<SourceFile> SourceFiles,
    List<MapRecord> Maps,
    List<EnemySlotRecord> EnemySlots,
    List<ChestRecord> Chests,
    List<EnemyArchetypeRecord> EnemyArchetypes,
    List<EnemySlotRecord> BossSlots,
    List<BinderEntryRecord> GameParamEntries,
    List<StartingClassRecord> StartingClasses,
    List<StartingItemLotRecord> StartingItemLots,
    List<ItemLotRecord> Gifts,
    List<ItemLotRecord> EnemyDropLots,
    List<ItemLotRecord> LordSoulLots,
    List<ItemLotRecord> BossRewardLots,
    List<WorldItemLotRecord> WorldItemLots,
    List<ShopEntryRecord> ShopEntries,
    StartingEquipmentPools StartingEquipmentPools,
    Dictionary<string, string> BossNames,
    List<int> AiGoalIds,
    List<ScanError> Errors,
    List<string> IgnoredFiles);

record SourceFile(string Path, long Size, DateTime LastWriteTimeUtc, string Sha256);
record LuaBundleSource(
    SourceFile Record,
    BND3 Binder,
    LUAINFO Info,
    LUAGNL Globals);
record LuaAiEntry(
    List<BinderFile> Scripts,
    List<LUAINFO.Goal> Goals,
    List<string> Globals);
record MapRecord(string Id, string Name, int Enemies, int DummyEnemies);
record VectorRecord(float X, float Y, float Z);
record ChestRecord(
    string Id,
    string MapId,
    string Name,
    int EntityId,
    VectorRecord Position,
    VectorRecord Rotation,
    int ItemLotId,
    bool Eligible);

record EnemySlotRecord(
    string Id,
    string MapId,
    string Name,
    string ModelName,
    int EntityId,
    int NpcParamId,
    int ThinkParamId,
    int TalkId,
    int CharaInitId,
    string? CollisionName,
    VectorRecord Position,
    VectorRecord Rotation,
    string[] MovePoints,
    bool Dummy,
    bool HasEntityId,
    bool EventModelLocked,
    string[] RiskFlags,
    bool SafeCandidate,
    int TeamType,
    int NpcType,
    int MoveType,
    float HitHeight,
    float HitRadius,
    float HitYOffset,
    int BaseHp,
    int SoulReward,
    float BattleStartDistance,
    float EyeDistance,
    float EarDistance,
    bool DisablePathMove,
    int BattleGoalId);

record EnemyArchetypeRecord(
    string Id,
    string ModelName,
    int NpcParamId,
    int ThinkParamId,
    int CharaInitId,
    int TeamType,
    int NpcType,
    int MoveType,
    float HitHeight,
    float HitRadius,
    int BaseHp,
    int SoulReward,
    float BattleStartDistance,
    float EyeDistance,
    float EarDistance,
    bool DisablePathMove,
    int BattleGoalId,
    int SlotCount,
    string[] Maps,
    int SafeSlotCount);
record NpcMetadata(
    int TeamType,
    int NpcType,
    int MoveType,
    float HitHeight,
    float HitRadius,
    float HitYOffset,
    int BaseHp,
    int SoulReward);
record ThinkMetadata(
    float BattleStartDistance,
    float EyeDistance,
    float EarDistance,
    bool DisablePathMove,
    int BattleGoalId);
record EnemyMetadataLookup(
    Dictionary<int, NpcMetadata> Npcs,
    Dictionary<int, ThinkMetadata> Thinks);
record EnemyPartSnapshot(
    string ModelName,
    int NpcParamId,
    int ThinkParamId,
    int TalkId,
    int CharaInitId,
    string? CollisionName,
    float PositionX,
    float PositionY,
    float PositionZ,
    float RotationX,
    float RotationY,
    float RotationZ,
    float ScaleX,
    float ScaleY,
    float ScaleZ,
    int EntityId,
    string MovePoints,
    int InitAnimId,
    int DamageAnimId,
    byte PointMoveType,
    ushort PlatoonId);

record BinderEntryRecord(int Id, string Name, int Size, string Sha256);
record StartingClassRecord(
    string Id,
    string Name,
    int DisplayRowId,
    int StartRowId,
    Dictionary<string, object> Display,
    Dictionary<string, object> Start);
record StartingItemLotRecord(
    string ClassId,
    string Role,
    int RowId,
    Dictionary<string, object> Cells);
record StartingData(
    List<StartingClassRecord> Classes,
    List<StartingItemLotRecord> ItemLots);
record ParamRowRecord(int RowId, string Name);
record ItemLotRecord(int RowId, string Name, List<ItemLotEntryRecord> Entries);
record ItemLotEntryRecord(
    int Slot,
    int ItemId,
    int Category,
    int Quantity,
    int EquipType,
    string Name,
    int MagicId);
record ItemNameLookup(
    Dictionary<int, string> Goods,
    Dictionary<int, string> Weapons,
    Dictionary<int, string> Armor,
    Dictionary<int, string> Accessories,
    Dictionary<int, string> Magic)
{
    public string GetName(int category, int itemId)
    {
        var names = category switch
        {
            0 => Weapons,
            0x10000000 => Armor,
            0x20000000 => Accessories,
            0x40000000 => Goods,
            _ => null,
        };
        return names?.GetValueOrDefault(itemId)
            ?? $"Unknown item (category {category}, ID {itemId})";
    }

    public string GetShopName(int equipType, int itemId)
    {
        var names = equipType switch
        {
            0 => Weapons,
            1 => Armor,
            2 => Accessories,
            3 => Goods,
            4 => Magic,
            _ => null,
        };
        return names?.GetValueOrDefault(itemId)
            ?? $"Shop item (type {equipType}, ID {itemId})";
    }
}
record WorldItemLotRecord(
    int RowId,
    string Name,
    string MapId,
    bool ProtectedProgression,
    List<ItemLotEntryRecord> Entries);
record ShopEntryRecord(
    int RowId,
    string Name,
    int EquipId,
    int EquipType,
    int EventFlag,
    int MagicGoodsId);
record ItemCandidate(
    int Id,
    string Name,
    int Strength = 0,
    int Dexterity = 0,
    int Intelligence = 0,
    int Faith = 0,
    bool IsPrimaryWeapon = false);
record StartingEquipmentPools(
    List<ItemCandidate> Weapons,
    List<ItemCandidate> Helms,
    List<ItemCandidate> Armors,
    List<ItemCandidate> Gauntlets,
    List<ItemCandidate> Legs);
record RandomizerParamData(
    List<ItemLotRecord> Gifts,
    List<ItemLotRecord> EnemyDropLots,
    List<ItemLotRecord> LordSoulLots,
    List<ItemLotRecord> BossRewardLots,
    List<WorldItemLotRecord> WorldItemLots,
    List<ShopEntryRecord> ShopEntries,
    StartingEquipmentPools StartingEquipmentPools);
record ScanError(string Path, string Stage, string Message);
record PatchPlacement(
    string SlotId,
    string MapId,
    string? SourceSlotId,
    string TargetModelName,
    int TargetNpcParamId,
    int TargetThinkParamId,
    int TargetBattleGoalId,
    int SourceNpcParamId,
    int? ScaledNpcParamId,
    int EntityId,
    float? GroundX,
    float? GroundY,
    float? GroundZ,
    float? GroundRotationY,
    string? TargetCollisionName,
    int? BaseThinkParamId,
    int? DestinationThinkParamId,
    bool PreserveDestinationPerception,
    bool PassiveUntilAttacked,
    bool HoldAiUntilAttacked,
    bool ForceCombatActivation,
    bool PortableBossSanitization,
    bool UseReplacementDrops,
    bool PreserveBedOfChaosFloor,
    int? InitialTeamType,
    bool LinkedEnemyGroup,
    bool MakeTangible,
    bool RemoveSkeletonRevival,
    bool PreventInvisibility,
    string Scaling,
    float? NativeHealthFactor,
    int? ActivationRegionId,
    int? ActivationWarpRegionId,
    int? CombatRegionId,
    int? CombatPauseFlagId,
    int? CombatReentryFlagId,
    bool StaticBridgeDragon,
    bool DisableEntity,
    bool KillDisabledEntity,
    bool SyntheticEnemy,
    bool PortableHydraGroup,
    int? AwardItemLotId,
    bool ChestMimic)
{
    public int EffectiveNpcParamId => ScaledNpcParamId ?? TargetNpcParamId;
}
record StartingPlacement(
    string Slot,
    string StatsFrom,
    string EquipmentFrom,
    bool RandomizeStats,
    bool RandomizeEquipment,
    RandomStartingStats? Stats,
    RandomStartingEquipment? Equipment);
record RandomStartingStats(
    int BaseVit,
    int BaseWil,
    int BaseEnd,
    int BaseStr,
    int BaseDex,
    int BaseMag,
    int BaseFai,
    int BaseLuc);
record FashionPlacement(
    int CharaInitId,
    int Helm,
    int Armor,
    int Gauntlets,
    int Legs);
record RandomStartingEquipment(
    int PickupWeapon,
    int PickupOffhand,
    int? PickupSpecial,
    int Helm,
    int Armor,
    int Gauntlets,
    int Legs,
    bool PreserveVanillaArmor);
record RowPlacement(int RowId, int SourceRowId);
record ItemAssignment(
    string TargetKind,
    int RowId,
    int? TargetSlot,
    int SourceRowId,
    int? SourceSlot,
    string SourceTargetKind,
    int ItemId,
    int ItemCategory,
    int EquipType,
    int ItemQuantity,
    int? ShopQuantity);
record PatchedMap(
    string MapId,
    string Source,
    string Output,
    int ChangedSlots,
    string SourceSha256,
    string OutputSha256);
record PatchedFile(
    string Source,
    string Output,
    string SourceSha256,
    string OutputSha256);
record GameParamPatchResult(
    PatchedFile File,
    Dictionary<int, int> RecoveryFlagRemaps);
record PatchReport(
    int SchemaVersion,
    DateTimeOffset GeneratedAt,
    string OutputDirectory,
    int ChangedSlots,
    List<PatchedMap> PatchedMaps,
    List<PatchedFile> LuaBundles,
    List<PatchedFile> Events,
    PatchedFile? FfxBundle,
    PatchedFile? GameParam);
record ActivationFile(
    string RelativePath,
    string Backup,
    string SourceSha256,
    string PatchSha256);
record ActivationReport(
    int SchemaVersion,
    bool Active,
    DateTimeOffset InstalledAt,
    DateTimeOffset? RestoredAt,
    List<ActivationFile> Files);
