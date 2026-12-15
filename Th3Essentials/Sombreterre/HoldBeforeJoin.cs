using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Server;
using Vintagestory.Server;

namespace Th3Essentials.Sombreterre;

/// <summary>
/// From identification until the player's client has loaded the world, the game already has the player's
/// body in the world (ServerMain.FinalizePlayerIdentification spawns it at the join position), ticks it and
/// sends it to every client nearby. A launcher can now connect ahead and keep a player in the main menu at
/// that stage for as long as they like. Until the client is loaded (state Connected), this:
/// <list type="bullet">
/// <item>keeps the body away from every other client (PhysicsManager.PrepareEntitySpawns and
/// UpdateTrackedEntityState), so nobody sees it. The spectator mode would not hide it: the other clients
/// do not know this player yet, and only hide a spectator they know;</item>
/// <item>skips its server tick (EntityPlayer.OnGameTick), so nothing changes: no hunger, thirst or
/// health change, whatever mod would cause it.</item>
/// </list>
/// The player can do nothing meanwhile (their client is in the menu or still loading), the game already
/// refuses attacks on a player who is not playing, and its creatures ignore them. Nothing is saved: the
/// moment the client is loaded, the body is ticked again and sent to the clients nearby as usual.
/// </summary>
public static class HoldBeforeJoin
{
    private const string HarmonyId = "sombreterregate.holdbeforejoin";

    private static Harmony? _harmony;
    private static ILogger? _logger;

    /// <summary>Per player: server ticks skipped, and sends of the body withheld from other clients, while held.</summary>
    private static readonly ConcurrentDictionary<long, (long Ticks, long Withheld)> Counts = new();

    public static void Apply(ILogger logger)
    {
        if (_harmony != null) return;
        _logger = logger;
        _harmony = new Harmony(HarmonyId);
        _harmony.Patch(AccessTools.Method(typeof(PhysicsManager), "PrepareEntitySpawns"),
            postfix: new HarmonyMethod(typeof(HoldBeforeJoin), nameof(AfterPrepareEntitySpawns)));
        _harmony.Patch(AccessTools.Method(typeof(PhysicsManager), "UpdateTrackedEntityState"),
            postfix: new HarmonyMethod(typeof(HoldBeforeJoin), nameof(AfterUpdateTrackedEntityState)));
        _harmony.Patch(AccessTools.Method(typeof(EntityPlayer), nameof(EntityPlayer.OnGameTick)),
            prefix: new HarmonyMethod(typeof(HoldBeforeJoin), nameof(BeforePlayerTick)));
        logger.Notification("[SombreterreGate] Players are hidden and held until their client has loaded the world.");
    }

    /// <summary>The player's client has loaded the world: log what the hold did.</summary>
    public static void Report(IServerPlayer player)
    {
        var id = player.Entity?.EntityId ?? 0;
        if (!Counts.TryRemove(id, out var counts)) return;
        _logger?.Notification($"[SombreterreGate] {player.PlayerName} was held before joining: {counts.Ticks} server ticks of their body skipped, {counts.Withheld} sends of it withheld from other players.");
    }

    public static int PatchedMethods => _harmony?.GetPatchedMethods().Count() ?? 0;

    public static void Remove()
    {
        _harmony?.UnpatchAll(HarmonyId);
        Counts.Clear();
        _harmony = null;
    }

    /// <summary>True from identification until the client says it has loaded the world.</summary>
    public static bool Pending(EnumClientState state) => state is EnumClientState.Connecting or EnumClientState.Queued or EnumClientState.Admitted;

    private static bool Pending(Entity entity) =>
        entity is EntityPlayer { Player: IServerPlayer player } && Pending(player.ConnectionState);

    /// <summary>A body spawned this tick: only its own client gets it.</summary>
    private static void AfterPrepareEntitySpawns(Entity[] spawnsToSend, List<ConnectedClient> clientList)
    {
        try
        {
            foreach (var entity in spawnsToSend)
            {
                if (entity == null || !Pending(entity)) continue;
                foreach (var client in clientList)
                {
                    if (Owns(client, entity)) continue;
                    if (!client.EntitySpawnsToSend.Remove(entity)) continue;
                    client.TrackedEntities.Remove(entity.EntityId);
                    Count(entity.EntityId, 0, 1);
                }
            }
        }
        catch (Exception)
        {
            // Never break the server's entity sending: at worst the body shows, as it does without this mod.
        }
    }

    /// <summary>Who tracks a body is decided here every physics tick: the body was just added last to each client's list.</summary>
    private static void AfterUpdateTrackedEntityState(Entity entity, List<ConnectedClient> clients, int zeroBasedThreadNum)
    {
        try
        {
            if (!Pending(entity)) return;
            foreach (var client in clients)
            {
                if (Owns(client, entity)) continue;
                var list = client.threadedTrackedEntities?[zeroBasedThreadNum];
                if (list is not { Count: > 0 } || !ReferenceEquals(list[^1], entity)) continue;
                list.RemoveAt(list.Count - 1);
                Count(entity.EntityId, 0, 1);
            }
        }
        catch (Exception)
        {
            // As above.
        }
    }

    private static bool Owns(ConnectedClient client, Entity entity) => client.Player?.Entity?.EntityId == entity.EntityId;

    private static bool BeforePlayerTick(EntityPlayer __instance)
    {
        if (__instance.World?.Side != EnumAppSide.Server || !Pending(__instance)) return true;
        Count(__instance.EntityId, 1, 0);
        return false;
    }

    private static void Count(long entityId, long ticks, long withheld) =>
        Counts.AddOrUpdate(entityId, (ticks, withheld), (_, old) => (old.Ticks + ticks, old.Withheld + withheld));
}
