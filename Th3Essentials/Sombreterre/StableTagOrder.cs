using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;

namespace Th3Essentials.Sombreterre;

/// <summary>
/// Keeps the entity and collectible tag numbers the same from one server start to the next.
/// <para>
/// The game numbers each tag in the order it is first registered, and registers most of them while it
/// builds the item, block and entity types on several threads at once (ModRegistryObjectTypeLoader). Which
/// thread comes first changes from one start to the next, so the numbers change too, and with them the
/// server data every client receives at connection (the tag lists and every type's tag bits). A client
/// that kept that data from its last connection cannot use it any more, although nothing else changed.
/// </para>
/// <para>
/// On every start this registers the tags of the last start first, in their order, before the game builds
/// its types (the game's own preloaded-tags assets work the same way). It then saves the order the
/// registry ended with. A tag new to this start (a mod was added) goes after the known ones. A tag that
/// is no longer used (a mod was removed) stays in the saved list: delete the file to start again from the
/// game's own order. The entity registry holds 256 tags at most.
/// </para>
/// </summary>
public sealed class StableTagOrderSystem : ModSystem
{
    internal const string OrderFile = "SombreterreGate-tag-order.json";

    private bool _enabled;
    private int _preRegisteredEntities;
    private int _preRegisteredCollectibles;

    public override bool ShouldLoad(EnumAppSide forSide) => forSide == EnumAppSide.Server;

    /// <summary>Before every other mod, so the known tags are registered before anyone else's.</summary>
    public override double ExecuteOrder() => -1;

    /// <summary>Runs in the Start phase, before ModRegistryObjectTypeLoader builds the types in AssetsLoaded.</summary>
    public override void Start(ICoreAPI api)
    {
        if (api is not ICoreServerAPI sapi)
            return;

        GateConfig config;
        try
        {
            // Read only: SombreterreGateSystem writes this file back with every field.
            config = sapi.LoadModConfig<GateConfig>(SombreterreGateSystem.ConfigFile) ?? new GateConfig();
        }
        catch (Exception e)
        {
            sapi.Logger.Error($"[SombreterreGate] Could not read {SombreterreGateSystem.ConfigFile}, tag order not kept: {e.Message}");
            return;
        }

        if (!config.StableTagOrder)
            return;

        _enabled = true;
        TagOrder? saved = StableTagOrder.Read(OrderPath(), sapi.Logger);
        if (saved == null)
        {
            sapi.Logger.Notification("[SombreterreGate] No tag order saved yet: the game's own order is kept and saved for next start.");
            return;
        }

        _preRegisteredEntities = StableTagOrder.PreRegister(sapi.EntityTagRegistry, saved.Entities, sapi.Logger);
        _preRegisteredCollectibles = StableTagOrder.PreRegister(sapi.CollectibleTagRegistry, saved.Collectibles, sapi.Logger);
    }

    /// <summary>The registries are locked by now (ServerMain locks them right before FinalizeAssets).</summary>
    public override void AssetsFinalize(ICoreAPI api)
    {
        if (!_enabled || api is not ICoreServerAPI sapi)
            return;

        string[]? entities = StableTagOrder.NamesInOrder(sapi.EntityTagRegistry);
        string[]? collectibles = StableTagOrder.NamesInOrder(sapi.CollectibleTagRegistry);
        if (entities == null || collectibles == null)
        {
            sapi.Logger.Warning("[SombreterreGate] Could not read the tag registries (game version changed?): tag order not saved.");
            return;
        }

        StableTagOrder.Write(OrderPath(), new TagOrder { Entities = entities, Collectibles = collectibles });
        sapi.Logger.Notification(
            $"[SombreterreGate] Tag order kept: {entities.Length} entity tags ({entities.Length - _preRegisteredEntities} new this start), " +
            $"{collectibles.Length} collectible tags ({collectibles.Length - _preRegisteredCollectibles} new this start).");
    }

    private static string OrderPath() => Path.Combine(GamePaths.DataPath, "ModData", OrderFile);
}

/// <summary>The saved order of each tag registry, from the first tag registered to the last.</summary>
public sealed class TagOrder
{
    public string[] Entities = Array.Empty<string>();
    public string[] Collectibles = Array.Empty<string>();
}

public static class StableTagOrder
{
    /// <summary>
    /// Registers the given tags in order and returns how many the registry now holds of them. Stops at the
    /// first error (registry full or locked), which it logs.
    /// </summary>
    public static int PreRegister<TTagSet>(Vintagestory.API.Datastructures.ITagRegistry<TTagSet> registry, string[] tags, ILogger logger)
    {
        var error = registry.TryRegister((ReadOnlySpan<string>)tags);
        if (error != Vintagestory.API.Datastructures.TagRegistryError.None)
            logger.Warning($"[SombreterreGate] {registry.debugName}: kept tag order only partly applied ({error}).");
        string[]? now = NamesInOrder(registry);
        return now == null ? 0 : tags.Count(t => now.Contains(t));
    }

    /// <summary>
    /// The registry's tags ordered by their number, or null if the registry is not one of the game's own.
    /// Reads the game's internal name-to-number map (ConcurrentTagRegistryFast.nameToTagBitOffset for
    /// entities, ConcurrentTagRegistry.nameToTagHandle for collectibles): the API has no way to list them.
    /// </summary>
    public static string[]? NamesInOrder(object registry)
    {
        var type = registry.GetType();
        var field = HarmonyLib.AccessTools.Field(type, "nameToTagBitOffset") ?? HarmonyLib.AccessTools.Field(type, "nameToTagHandle");
        if (field?.GetValue(registry) is not IDictionary<string, ushort> map)
            return null;
        return map.OrderBy(pair => pair.Value).Select(pair => pair.Key).ToArray();
    }

    public static TagOrder? Read(string path, ILogger logger)
    {
        if (!File.Exists(path))
            return null;
        try
        {
            var order = JsonConvert.DeserializeObject<TagOrder>(File.ReadAllText(path));
            if (order == null)
                return null;
            order.Entities ??= Array.Empty<string>();
            order.Collectibles ??= Array.Empty<string>();
            return order;
        }
        catch (Exception e)
        {
            logger.Warning($"[SombreterreGate] Could not read {path}, the game's own tag order is used: {e.Message}");
            return null;
        }
    }

    public static void Write(string path, TagOrder order)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonConvert.SerializeObject(order, Formatting.Indented));
        File.Move(temp, path, overwrite: true);
    }
}
