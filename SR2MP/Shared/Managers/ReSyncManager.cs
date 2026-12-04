using System.Net;
using Il2CppMonomiPark.SlimeRancher.DataModel;
using Il2CppMonomiPark.SlimeRancher.Economy;
using Il2CppMonomiPark.SlimeRancher.Event;
using Il2CppMonomiPark.SlimeRancher.Pedia;
using Il2CppMonomiPark.SlimeRancher.Weather;
using SR2MP.Components.UI;
using SR2MP.Packets;
using SR2MP.Packets.Ammo;
using SR2MP.Packets.Economy;
using SR2MP.Packets.Gadget;
using SR2MP.Packets.Internal;
using SR2MP.Packets.Loading;
using SR2MP.Packets.Sanctuary;
using SR2MP.Packets.TreasurePod;
using SR2MP.Packets.Utils;
using SR2MP.Packets.World;
using SR2MP.Shared.Utils;

namespace SR2MP.Shared.Managers;

internal sealed class ReSyncManager
{
    private readonly Dictionary<string, DateTime> cooldowns = new();
    private static readonly TimeSpan CooldownDuration = TimeSpan.FromMinutes(2);

    private DateTime lastSynchronizeAll = DateTime.MinValue;
    private static readonly TimeSpan SynchronizeAllCooldown = TimeSpan.FromSeconds(5);

    public bool CanResync(IPEndPoint endPoint)
    {
        var key = endPoint.ToString();
        return !cooldowns.TryGetValue(key, out var last) || (DateTime.UtcNow - last) >= CooldownDuration;
    }

    public void MarkResynced(IPEndPoint endPoint)
    {
        cooldowns[endPoint.ToString()] = DateTime.UtcNow;
    }

    // Joins and resyncs asked for while the host is loading a zone. Actor spawns and destroys are
    // held back during a load (but already passed on to the other players), so a snapshot taken
    // now would miss them: the asking player would keep things that are gone and lack new ones.
    private static readonly List<(string PlayerId, IPEndPoint EndPoint)> PendingSyncs = new();
    private static float pendingSyncsSince;
    private const float MaxPendingSyncSeconds = 60f;

    internal static void ClearPendingSyncs() => PendingSyncs.Clear();

    /// <summary>
    /// Sends the snapshots that waited for a zone load. Called every frame on the main thread.
    /// </summary>
    internal static void RunPendingSyncs()
    {
        if (PendingSyncs.Count == 0)
            return;

        if (NetworkActorManager.IsSceneLoadingNow
            && UnityEngine.Time.realtimeSinceStartup - pendingSyncsSince < MaxPendingSyncSeconds)
            return;

        var waiting = PendingSyncs.ToArray();
        PendingSyncs.Clear();

        if (!Main.Server.IsRunning)
            return;

        NetworkActorManager.RunDeferredWorldChanges(true);

        foreach (var (playerId, endPoint) in waiting)
        {
            try
            {
                if (Main.Server.ClientManager.TryGetClient(endPoint, out _))
                    SendWorldTo(playerId, endPoint);
            }
            catch (Exception ex)
            {
                SrLogger.LogError($"Could not send the world to {playerId}: {ex}");
            }
        }
    }

    public static void SynchronizeClient(string playerId, IPEndPoint endPoint)
    {
        if (NetworkActorManager.IsSceneLoadingNow)
        {
            if (PendingSyncs.Count == 0)
                pendingSyncsSince = UnityEngine.Time.realtimeSinceStartup;

            PendingSyncs.RemoveAll(p => p.EndPoint.Equals(endPoint));
            PendingSyncs.Add((playerId, endPoint));
            return;
        }

        // Anything still held back from a load that just ended goes in first.
        NetworkActorManager.RunDeferredWorldChanges(true);
        SendWorldTo(playerId, endPoint);
    }

    private static void SendWorldTo(string playerId, IPEndPoint endPoint)
    {
        var money = SceneContext.Instance.PlayerState.GetCurrency(
            GameContext.Instance.LookupDirector._currencyList[0].Cast<ICurrency>());
        var rainbowMoney = SceneContext.Instance.PlayerState.GetCurrency(
            GameContext.Instance.LookupDirector._currencyList[1].Cast<ICurrency>());

        var approvePacket = new ConnectionApprovePacket
        {
            InitialJoin = false,
            PlayerId = playerId,
            OtherPlayers = Array.ConvertAll(PlayerManager.GetAllPlayers().ToArray(),
                p => (p.PlayerId, p.Username)),
            Money = money,
            RainbowMoney = rainbowMoney,
            AllowCheats = Main.AllowCheats,
            Currencies = CurrencySnapshot.Collect()
        };
        Main.Server.SendToClient(approvePacket, endPoint);

        Step("Plots", () => SendPlotsPacket(endPoint));
        Step("GordoSlimes", () => SendGordoSlimesPacket(endPoint));
        Step("Switches", () => SendSwitchesPacket(endPoint));
        Step("Refinery", () => SendRefineryPacket(endPoint));
        Step("Pedia", () => SendPediaPacket(endPoint));
        Step("Map", () => SendMapPacket(endPoint));
        Step("AccessDoors", () => SendAccessDoorsPacket(endPoint));
        Step("ResourceNodes", () => SendResourceNodesPacket(endPoint));
        Step("TreasurePods", () => SendTreasurePodsPacket(endPoint));
        Step("Upgrades", () => SendUpgradesPacket(endPoint));
        Step("DroneResources", () => SendDroneResourcesPacket(endPoint));
        Step("RanchSimulation", () => SendRanchSimulationPackets(endPoint));
        Step("RadiantSlimes", () => SendRadiantSlimesPacket(endPoint));
        Step("Actors", () => SendActorsPacket(endPoint, PlayerIdGenerator.GetPlayerIDNumber(playerId)));
        Step("GadgetLinks", () => SendGadgetLinksPacket(endPoint));
        Step("TeleporterLinks", () => SendTeleporterLinksPacket(endPoint));
        Step("RingtailStatueSync", () =>
        {
            foreach (var statueLink in Patches.Slime.Ringtail.RingtailStatueSync.CreateInitialPackets())
                Main.Server.SendToClient(statueLink, endPoint);
        });
        Step("Prices", () => SendPricesPacket(endPoint));
        Step("Weather", () => SendWeatherPacket(endPoint));
        Step("PuzzleSlots", () => SendPuzzleSlotsPacket(endPoint));
        Step("PlortDepositors", () => SendPlortDepositorsPacket(endPoint));
        Step("PrismaBarriers", () => SendPrismaBarriersPacket(endPoint));
        Step("Sanctuary", () => SendSanctuaryPacket(endPoint));
        Step("Blueprints", () => SendBlueprintsPacket(endPoint));
        Step("ShopPurchases", () => SendShopPurchasesPacket(endPoint));
        Step("NavigationMarkerSync", () => Main.Server.SendToClient(Patches.Map.NavigationMarkerSync.CreatePacket(), endPoint));
        Step("StabilizingFieldSync", () => Main.Server.SendToClient(Patches.Labyrinth.StabilizingFieldSync.CreateInitialPacket(), endPoint));
        Step("PrismaDisruption", () => SendPrismaDisruptionPacket(endPoint));
        Step("CosmeticsSync", () => Main.Server.SendToClient(Patches.World.CosmeticsSync.CreateInitialPacket(), endPoint));
        Step("CaretakerSync", () => Main.Server.SendToClient(Patches.Sanctuary.CaretakerSync.CreatePacket(), endPoint));
        Step("RewardProgressSync", () => Main.Server.SendToClient(Patches.Economy.RewardProgressSync.CreateInitialPacket(), endPoint));
        Step("PhaseSiteSync", () => Main.Server.SendToClient(Patches.World.PhaseSiteSync.CreatePacket(), endPoint));
        Step("ZoneOwnership", () =>
        {
            foreach (var zoneState in Patches.World.ZoneOwnership.CreateRemotePackets())
                Main.Server.SendToClient(zoneState, endPoint);
        });
        Step("HostZone", () => Main.Server.SendToClient(Patches.World.ZoneOwnership.CreateLocalPacket(true), endPoint));
        Step("GingerSync", () => Main.Server.SendToClient(Patches.World.GingerSync.CreateInitialPacket(), endPoint));
        Step("InitialObjectSync", () => Main.Server.SendToClient(Patches.World.InitialObjectSync.CreatePacket(), endPoint));
        Step("DroneCloud", () => SendDroneCloudPacket(endPoint));
        Step("Components", () => SendComponentsPacket(endPoint));
        Step("Conversations", () => SendConversationsPacket(endPoint));
        Step("EventsRaised", () => SendEventsRaisedPacket(endPoint));
        Step("Tornados", () => SendTornadosPacket(endPoint));
        Step("SanctuaryDetails", () => SendSanctuaryPackets(endPoint));
        Step("PlayerCosmeticsManager", () => PlayerCosmeticsManager.SendSnapshotTo(playerId, endPoint));

        SrLogger.LogMessage($"Player {playerId} resynced!", $"Player {playerId} ({endPoint}) resynced!");

        // One part of the world that could not be sent (a game object gone in the meantime) used to
        // stop everything after it, so the player played on with half a world. Now only that part
        // is missing, and the log says which.
        void Step(string what, Action send)
        {
            try
            {
                send();
            }
            catch (Exception ex)
            {
                SrLogger.LogError($"Could not send the {what} to {playerId}, the rest of the world is still sent: {ex}");
            }
        }
    }

    public void RequestResync()
    {
        if (Main.Client.IsConnected)
        {
            var resyncPacket = new ResyncRequestPacket();
            Main.Client.SendPacket(resyncPacket);
            MultiplayerUI.Instance.RegisterSystemMessage("Resync requested...",
                $"SYSTEM_RESYNC_REQUEST_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}",
                MultiplayerUI.SystemMessageNormal);
        }
    }

    public void LogResyncRequest(string playerId, IPEndPoint endPoint)
    {
        SrLogger.LogMessage($"Player {playerId} requested a resync", $"Player {playerId} ({endPoint}) requested a resync");
    }

    public void SynchronizeAll()
    {
        var now = DateTime.UtcNow;
        if ((now - lastSynchronizeAll) < SynchronizeAllCooldown)
        {
            SynchronizeAllCooldownMessage();
            return;
        }
        lastSynchronizeAll = now;

        var clients = Main.Server.ClientManager.GetAllClients().ToList();

        if (NetworkActorManager.IsSceneLoadingNow)
        {
            // Same as a single resync asked for during a load: sent when the load is done.
            foreach (var client in clients)
                SynchronizeClient(client.PlayerId, client.EndPoint);
            return;
        }

        NetworkActorManager.RunDeferredWorldChanges(true);

        var gordoSlimesPacket       = CreateGordoSlimesPacket();
        var switchesPacket          = CreateSwitchesPacket();
        var plotsPacket             = CreatePlotsPacket();
        var upgradesPacket          = CreateUpgradesPacket();
        var refineryPacket          = CreateRefineryPacket();
        var pediaPacket             = CreatePediaPacket();
        var mapPacket               = CreateMapPacket();
        var accessDoorsPacket       = CreateAccessDoorsPacket();
        var resourceNodesPacket     = CreateResourceNodesPacket();
        var treasurePodsPacket      = CreateTreasurePodsPacket();
        var pricesPacket            = CreatePricesPacket();
        var puzzleSlotsPacket       = CreatePuzzleSlotsPacket();
        var plortDepositorsPacket   = CreatePlortDepositorsPacket();
        var prismaBarriersPacket    = CreatePrismaBarriersPacket();
        var sanctuaryPacket         = CreateSanctuaryPacket();
        var blueprintsPacket        = CreateBlueprintsPacket();
        var shopPurchasesPacket     = CreateShopPurchasesPacket();
        var navigationMarkerPacket  = Patches.Map.NavigationMarkerSync.CreatePacket();
        var stabilizingFieldsPacket = Patches.Labyrinth.StabilizingFieldSync.CreateInitialPacket();
        var disruptionPacket        = NetworkPrismaManager.CreatePacket();
        var cosmeticsPacket         = Patches.World.CosmeticsSync.CreateInitialPacket();
        var caretakerPacket         = Patches.Sanctuary.CaretakerSync.CreatePacket();
        var rewardProgressPacket    = Patches.Economy.RewardProgressSync.CreateInitialPacket();
        var phaseSitesPacket        = Patches.World.PhaseSiteSync.CreatePacket();
        var zoneStatePackets        = Patches.World.ZoneOwnership.CreateRemotePackets();
        var hostZonePacket          = Patches.World.ZoneOwnership.CreateLocalPacket(true);
        var gingerPacket            = Patches.World.GingerSync.CreateInitialPacket();
        var initialObjectsPacket    = Patches.World.InitialObjectSync.CreatePacket();
        var componentsPacket        = CreateComponentsPacket();
        var eventsRaisedPacket      = CreateEventsRaisedPacket();

        var money = SceneContext.Instance.PlayerState.GetCurrency(
            GameContext.Instance.LookupDirector._currencyList[0].Cast<ICurrency>());
        var rainbowMoney = SceneContext.Instance.PlayerState.GetCurrency(
            GameContext.Instance.LookupDirector._currencyList[1].Cast<ICurrency>());
        var currencies = CurrencySnapshot.Collect();

        SrLogger.LogMessage("Resyncing all players...");

        foreach (var client in clients)
        {
            var approvePacket = new ConnectionApprovePacket
            {
                InitialJoin = false,
                PlayerId = client.PlayerId,
                OtherPlayers = Array.ConvertAll(PlayerManager.GetAllPlayers().ToArray(),
                    p => (p.PlayerId, p.Username)),
                Money = money,
                RainbowMoney = rainbowMoney,
                AllowCheats = Main.AllowCheats,
                Currencies = currencies
            };
            Main.Server.SendToClient(approvePacket,         client.EndPoint);

            Main.Server.SendToClient(gordoSlimesPacket,     client.EndPoint);
            Main.Server.SendToClient(switchesPacket,        client.EndPoint);
            Main.Server.SendToClient(plotsPacket,           client.EndPoint);
            Main.Server.SendToClient(upgradesPacket,        client.EndPoint);
            Main.Server.SendToClient(refineryPacket,        client.EndPoint);
            Main.Server.SendToClient(pediaPacket,           client.EndPoint);
            Main.Server.SendToClient(mapPacket,             client.EndPoint);
            Main.Server.SendToClient(accessDoorsPacket,     client.EndPoint);
            Main.Server.SendToClient(resourceNodesPacket,   client.EndPoint);
            Main.Server.SendToClient(treasurePodsPacket,    client.EndPoint);
            Main.Server.SendToClient(pricesPacket,          client.EndPoint);
            Main.Server.SendToClient(puzzleSlotsPacket,     client.EndPoint);
            Main.Server.SendToClient(plortDepositorsPacket, client.EndPoint);
            Main.Server.SendToClient(prismaBarriersPacket,  client.EndPoint);
            Main.Server.SendToClient(sanctuaryPacket,       client.EndPoint);
            Main.Server.SendToClient(blueprintsPacket,      client.EndPoint);
            Main.Server.SendToClient(shopPurchasesPacket,   client.EndPoint);
            Main.Server.SendToClient(navigationMarkerPacket, client.EndPoint);
            Main.Server.SendToClient(stabilizingFieldsPacket, client.EndPoint);
            if (disruptionPacket != null)
                Main.Server.SendToClient(disruptionPacket,  client.EndPoint);
            Main.Server.SendToClient(cosmeticsPacket,       client.EndPoint);
            Main.Server.SendToClient(caretakerPacket,       client.EndPoint);
            Main.Server.SendToClient(rewardProgressPacket,  client.EndPoint);
            Main.Server.SendToClient(phaseSitesPacket,      client.EndPoint);
            foreach (var zoneState in zoneStatePackets)
                Main.Server.SendToClient(zoneState,         client.EndPoint);
            Main.Server.SendToClient(hostZonePacket,        client.EndPoint);
            Main.Server.SendToClient(gingerPacket,          client.EndPoint);
            Main.Server.SendToClient(initialObjectsPacket,  client.EndPoint);
            Main.Server.SendToClient(componentsPacket,      client.EndPoint);
            Main.Server.SendToClient(eventsRaisedPacket,  client.EndPoint);

            SendConversationsPacket(client.EndPoint);
            SendWeatherPacket(client.EndPoint);
            SendDroneResourcesPacket(client.EndPoint);
            SendRanchSimulationPackets(client.EndPoint);
            SendRadiantSlimesPacket(client.EndPoint);
            SendActorsPacket(client.EndPoint, PlayerIdGenerator.GetPlayerIDNumber(client.PlayerId));
            SendGadgetLinksPacket(client.EndPoint);
            SendTeleporterLinksPacket(client.EndPoint);
            foreach (var statueLink in Patches.Slime.Ringtail.RingtailStatueSync.CreateInitialPackets())
                Main.Server.SendToClient(statueLink, client.EndPoint);
            SendDroneCloudPacket(client.EndPoint);
            SendTornadosPacket(client.EndPoint);
            SendSanctuaryPackets(client.EndPoint);
            PlayerCosmeticsManager.SendSnapshotTo(client.PlayerId, client.EndPoint);
        }

        SrLogger.LogMessage($"Resynced {clients.Count} players!");

        var chatPacket = new ChatMessagePacket
        {
            Username = "SYSTEM",
            Message = "The server issued a resync for all players.",
            MessageID = $"SYSTEM_RESYNC_ALL_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}",
            MessageType = MultiplayerUI.SystemMessageConnect
        };
        Main.Server.SendToAll(chatPacket);
    }

    public void SendCooldownMessage(IPEndPoint endPoint)
    {
        var chatPacket = new ChatMessagePacket
        {
            Username = "SYSTEM",
            Message = "Resync is on cooldown. Please wait before requesting another resync.",
            MessageID = $"SYSTEM_RESYNC_COOLDOWN_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}",
            MessageType = MultiplayerUI.SystemMessageDisconnect
        };
        Main.Server.SendToClient(chatPacket, endPoint);
    }

    public void SendSuccessMessage(IPEndPoint endPoint)
    {
        var chatPacket = new ChatMessagePacket
        {
            Username = "SYSTEM",
            Message = "Your client has been resynced.",
            MessageID = $"SYSTEM_RESYNC_DONE_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}",
            MessageType = MultiplayerUI.SystemMessageConnect
        };
        Main.Server.SendToClient(chatPacket, endPoint);
    }

    private static void SynchronizeAllCooldownMessage()
    {
        var chatPacket = new ChatMessagePacket
        {
            Username = "SYSTEM",
            Message = "Resync all is on cooldown. Please wait before resyncing all players.",
            MessageID = $"SYSTEM_RESYNCALL_COOLDOWN_{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}",
            MessageType = MultiplayerUI.SystemMessageDisconnect
        };
        MultiplayerUI.Instance.RegisterSystemMessage(chatPacket.Message, chatPacket.MessageID, chatPacket.MessageType);
    }

    private static void SendUpgradesPacket(IPEndPoint client)
        => Main.Server.SendToClient(CreateUpgradesPacket(), client);

    private static InitialUpgradesPacket CreateUpgradesPacket()
    {
        var upgrades = new Dictionary<byte, sbyte>();

        foreach (var upgrade in GameContext.Instance.LookupDirector._upgradeDefinitions.items)
        {
            upgrades.Add((byte)upgrade._uniqueId,
                (sbyte)SceneContext.Instance.PlayerState._model.upgradeModel.GetUpgradeLevel(upgrade));
        }

        return new InitialUpgradesPacket { Upgrades = upgrades };
    }

    private static void SendRefineryPacket(IPEndPoint client)
        => Main.Server.SendToClient(CreateRefineryPacket(), client);

    private static InitialRefineryPacket CreateRefineryPacket()
    {
        var refineryItems = new Dictionary<int, ushort>();

        foreach (var item in SceneContext.Instance.GadgetDirector._model._itemCounts)
        {
            var itemId = NetworkActorManager.GetPersistentID(item.Key);
            var count = (ushort)item.Value;
            refineryItems.Add(itemId, count);
        }

        return new InitialRefineryPacket { Items = refineryItems };
    }

    private static void SendWeatherPacket(IPEndPoint client)
    {
        var weatherRegistry = SceneContext.Instance ? SceneContext.Instance.WeatherRegistry : null;
        if (!weatherRegistry)
            weatherRegistry = Resources.FindObjectsOfTypeAll<WeatherRegistry>().FirstOrDefault();

        if (!weatherRegistry || weatherRegistry!._zones == null)
        {
            SrLogger.LogError("WeatherRegistry not found!");
            return;
        }

        var packet = WeatherPacket.CreateFromRegistry(weatherRegistry, PacketType.InitialWeather);
        Main.Server.SendToClient(packet, client);
    }

    // Sanctuary rooms (themes, pre-placed gadgets) and sprinkle canisters. Sent after the actors,
    // which the pre-placed gadgets refer to. Each part on its own: one that cannot be read is left
    // out rather than breaking the join.
    private static void SendSanctuaryPackets(IPEndPoint client)
    {
        try
        {
            Main.Server.SendToClient(NetworkSanctuaryManager.CreateInitialPacket(), client);
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Could not send the sanctuary rooms: {ex.Message}");
        }

        try
        {
            Main.Server.SendToClient(NetworkSprinkleCanisterManager.CreateInitialPacket(), client);
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Could not send the sprinkle canisters: {ex.Message}");
        }
    }

    // The world's record of rare glowing slimes, before the actors that may spawn and draw from it.
    private static void SendRadiantSlimesPacket(IPEndPoint client)
    {
        try
        {
            NetworkRadiantManager.SendInitial(client);
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Could not send the glowing slime record: {ex.Message}");
        }
    }

    // How far each ranch area has been simulated in the host's world (and who simulates it), and
    // the growth of every garden and resource spawner in the host's save. World state, so it goes
    // before the actors. Each part on its own: one that cannot be read is left out.
    private static void SendRanchSimulationPackets(IPEndPoint client)
    {
        try
        {
            Main.Server.SendToClient(NetworkRanchCellManager.CreateSnapshot(), client);
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Could not send the ranch area times: {ex.Message}");
        }

        try
        {
            Main.Server.SendToClient(NetworkGardenManager.CreateInitialPacket(), client);
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Could not send the resource spawners: {ex.Message}");
        }

        try
        {
            Main.Server.SendToClient(NetworkGardenManager.CreateOwnershipSnapshot(), client);
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Could not send who grows each garden: {ex.Message}");
        }
    }

    private static void SendPediaPacket(IPEndPoint client)
        => Main.Server.SendToClient(CreatePediaPacket(), client);

    private static InitialPediaPacket CreatePediaPacket()
    {
        var unlocked = SceneContext.Instance.PediaDirector._pediaModel.unlocked;

        var unlockedArray = Il2CppSystem.Linq.Enumerable
            .ToArray(unlocked.Cast<CppCollections.IEnumerable<PediaEntry>>());

        // An entry that is not a PediaEntry or has no id would only be skipped on the other side.
        var unlockedIDs = unlockedArray
            .Select(entry => entry.TryCast<PediaEntry>()?.PersistenceId)
            .Where(id => !string.IsNullOrEmpty(id))
            .ToList();

        return new InitialPediaPacket { Entries = unlockedIDs };
    }

    private static void SendMapPacket(IPEndPoint client)
        => Main.Server.SendToClient(CreateMapPacket(), client);

    private static InitialMapPacket CreateMapPacket()
    {
        // Saves from older versions can have a zone's map areas revealed without the zone. This
        // normally happened when the server started; anything found now also goes to the players
        // already here (the joiner gets it in this packet).
        foreach (var zone in SR2MP.Shared.Utils.MapEvents.RepairZonesFromRevealedAreas())
        {
            try
            {
                Main.Server.SendToAll(new MapUnlockPacket { NodeID = zone, EventKey = SR2MP.Shared.Utils.MapEvents.ZoneEventKey });
            }
            catch (Exception ex)
            {
                SrLogger.LogDebug($"Could not share repaired zone {zone}: {ex.Message}");
            }
        }

        if (!SceneContext.Instance.eventDirector._model.table.TryGetValue(MapEventKey, out var maps))
        {
            maps = new CppCollections.Dictionary<string, EventRecordModel.Entry>();
            SceneContext.Instance.eventDirector._model.table[MapEventKey] = maps;
        }

        var mapsList = new List<string?>();

        foreach (var map in maps)
            mapsList.Add(map.Key);

        return new InitialMapPacket
        {
            UnlockedNodes = mapsList,
            UnlockedZones = SR2MP.Shared.Utils.MapEvents.Keys(SR2MP.Shared.Utils.MapEvents.ZoneEventKey)
        };
    }

    private static void SendEventsRaisedPacket(IPEndPoint client)
        => Main.Server.SendToClient(CreateEventsRaisedPacket(), client);

    private static InitialEventsRaisedPacket CreateEventsRaisedPacket()
        => new() { Entries = NetworkEventManager.GetRaisedEvents() };

    private static void SendAccessDoorsPacket(IPEndPoint client)
        => Main.Server.SendToClient(CreateAccessDoorsPacket(), client);

    private static InitialAccessDoorsPacket CreateAccessDoorsPacket()
    {
        var accessDoorsList = new List<InitialAccessDoorsPacket.Door>();

        foreach (var door in GameState.doors)
        {
            accessDoorsList.Add(new InitialAccessDoorsPacket.Door
            {
                ID = door.Key,
                State = door.Value.state
            });
        }

        return new InitialAccessDoorsPacket { Doors = accessDoorsList };
    }
    
    private static void SendResourceNodesPacket(IPEndPoint client)
        => Main.Server.SendToClient(CreateResourceNodesPacket(), client);
    
    private static InitialResourceNodesPacket CreateResourceNodesPacket()
    {
        var nodesList = new List<ResourceNodePlacement>();

        var spawners = Il2CppSystem.Linq.Enumerable
            .ToArray(GameState.AllResourceNodes()
                .Cast<Il2CppSystem.Collections.Generic.IEnumerable<ResourceNodeSpawnerModel>>());

        foreach (var spawner in spawners)
        {
            if (spawner == null)
                continue;

            nodesList.Add(ResourceNodeManager.CreatePlacement(spawner));
        }

        return new InitialResourceNodesPacket { Nodes = nodesList };
    }

    private static void SendPuzzleSlotsPacket(IPEndPoint client)
        => Main.Server.SendToClient(CreatePuzzleSlotsPacket(), client);

    private static InitialPuzzleSlotsPacket CreatePuzzleSlotsPacket()
    {
        var slotsList = new List<InitialPuzzleSlotsPacket.Slot>();

        foreach (var slot in GameState.slots)
        {
            slotsList.Add(new InitialPuzzleSlotsPacket.Slot
            {
                ID = slot.Key,
                Filled = slot.Value.filled
            });
        }

        foreach (var pending in NetworkPuzzleSlotManager.PendingSlotStates)
        {
            if (GameState.slots.ContainsKey(pending.Key))
                continue;

            slotsList.Add(new InitialPuzzleSlotsPacket.Slot
            {
                ID = pending.Key,
                Filled = pending.Value
            });
        }

        return new InitialPuzzleSlotsPacket { Slots = slotsList };
    }

    private static void SendPlortDepositorsPacket(IPEndPoint client)
        => Main.Server.SendToClient(CreatePlortDepositorsPacket(), client);

    private static InitialPlortDepositorsPacket CreatePlortDepositorsPacket()
    {
        var depositorsList = new List<InitialPlortDepositorsPacket.Depositor>();

        foreach (var depositor in GameState.depositors)
        {
            depositorsList.Add(new InitialPlortDepositorsPacket.Depositor
            {
                ID = depositor.Key,
                AmountDeposited = depositor.Value.AmountDeposited
            });
        }

        foreach (var pending in NetworkPlortDepositorManager.PendingDepositorStates)
        {
            if (GameState.depositors.ContainsKey(pending.Key))
                continue;

            depositorsList.Add(new InitialPlortDepositorsPacket.Depositor
            {
                ID = pending.Key,
                AmountDeposited = pending.Value
            });
        }

        return new InitialPlortDepositorsPacket { Depositors = depositorsList };
    }

    private static void SendPrismaBarriersPacket(IPEndPoint client)
        => Main.Server.SendToClient(CreatePrismaBarriersPacket(), client);

    // The host's Labyrinth disruption forecast; the joiner's own save rolled a different one.
    private static void SendPrismaDisruptionPacket(IPEndPoint client)
    {
        var packet = NetworkPrismaManager.CreatePacket();
        if (packet != null)
            Main.Server.SendToClient(packet, client);
    }

    private static InitialPrismaBarriersPacket CreatePrismaBarriersPacket()
    {
        var barriersList = new List<InitialPrismaBarriersPacket.Barrier>();

        foreach (var barrier in GameState.AllPrismaBarriers())
        {
            barriersList.Add(new InitialPrismaBarriersPacket.Barrier
            {
                ID = barrier.Key,
                ActivationTime = barrier.Value.ActivationTime
            });
        }

        return new InitialPrismaBarriersPacket { Barriers = barriersList };
    }

    private static void SendBlueprintsPacket(IPEndPoint client)
        => Main.Server.SendToClient(CreateBlueprintsPacket(), client);

    private static InitialBlueprintsPacket CreateBlueprintsPacket()
    {
        try
        {
            return new InitialBlueprintsPacket { GadgetIds = Patches.Gadget.BlueprintSync.GetUnlocked() };
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Failed to collect blueprints for sync: {ex.Message}");
            return new InitialBlueprintsPacket();
        }
    }

    private static void SendShopPurchasesPacket(IPEndPoint client)
        => Main.Server.SendToClient(CreateShopPurchasesPacket(), client);

    private static InitialShopPurchasesPacket CreateShopPurchasesPacket()
    {
        try
        {
            return new InitialShopPurchasesPacket { Categories = Patches.Economy.ShopPurchaseSync.GetAll() };
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Failed to collect shop purchases for sync: {ex.Message}");
            return new InitialShopPurchasesPacket();
        }
    }

    private static void SendSanctuaryPacket(IPEndPoint client)
        => Main.Server.SendToClient(CreateSanctuaryPacket(), client);

    private static InitialSanctuaryPacket CreateSanctuaryPacket()
    {
        var packet = new InitialSanctuaryPacket();

        try
        {
            var inventory = Patches.Sanctuary.SanctuarySync.ThemeInventory;
            if (inventory != null)
            {
                foreach (var theme in inventory._ownedThemes)
                {
                    var themeId = Patches.Sanctuary.SanctuarySync.GetThemeId(theme);
                    if (!string.IsNullOrEmpty(themeId))
                        packet.OwnedThemes.Add(themeId);
                }
            }
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Failed to collect room themes for sync: {ex.Message}");
        }

        return packet;
    }

    private static void SendActorsPacket(IPEndPoint client, ushort playerIndex)
    {
        var actorsList = new List<InitialActorsPacket.ActorBase>();

        foreach (var (_, model) in ActorManager.Actors)
        {
            if (model.TryCast<GadgetModel>(out _))
                continue;
            
            if (NetworkDroneManager.IsDroneModel(model))
                continue;

            if (model.ident != null && model.ident.IsPlayer)
                continue;

            actorsList.Add(NetworkActorManager.CreateInitialActor(model));
        }

        foreach (var model in GameState.AllGadgets())
        {
            if (!model.TryCast<GadgetModel>(out var gadget))
                continue;

            actorsList.Add(NetworkActorManager.CreateInitialGadget(gadget));
        }

        var actorsPacket = new InitialActorsPacket
        {
            StartingActorID =
                NetworkActorManager.GetHighestActorIdInRange((long)playerIndex * ActorIdOffset,
                    ((long)playerIndex * ActorIdOffset) + ActorIdOffset) + 10,
            Actors = actorsList,
            WorldTime = GameState.world.worldTime
        };

        // Owners first: the client applies the actors as soon as they arrive and decides right
        // then which of them to take over.
        SendActorOwnersPacket(client);
        Main.Server.SendToClient(actorsPacket, client);
    }

    private static void SendActorOwnersPacket(IPEndPoint client)
    {
        try
        {
            var packet = new InitialActorOwnersPacket();
            var ownerIndices = new Dictionary<string, int>();

            foreach (var (actorId, owner) in ActorManager.CollectOwners())
            {
                // Owners who left don't count: their actors are up for grabs.
                if (owner != LocalID && !PlayerManager.CheckPlayerExists(owner))
                    continue;

                if (!ownerIndices.TryGetValue(owner, out var index))
                {
                    index = packet.Owners.Count;
                    packet.Owners.Add(owner);
                    ownerIndices[owner] = index;
                }

                packet.Actors.Add((actorId, index));
            }

            Main.Server.SendToClient(packet, client);
        }
        catch (Exception ex)
        {
            SrLogger.LogWarning($"Could not send actor owners: {ex.Message}");
        }
    }

    private static void SendGadgetLinksPacket(IPEndPoint client)
    {
        var packet = new InitialGadgetLinksPacket { Links = NetworkGadgetManager.GetAllGadgetLinks() };
        Main.Server.SendToClient(packet, client);
    }

    private static void SendTeleporterLinksPacket(IPEndPoint client)
    {
        var packet = new InitialTeleporterLinksPacket { Links = NetworkGadgetManager.GetAllTeleporterLinks() };
        Main.Server.SendToClient(packet, client);
    }

    private static void SendTornadosPacket(IPEndPoint client)
        => NetworkTornadoManager.SendTornadosTo(client);

    private static void SendDroneCloudPacket(IPEndPoint client)
    {
        var cloud = GameState.droneModel?.GetCloudModel();
        if (cloud?._amounts == null)
            return;

        var packet = new InitialDroneCloudPacket();

        foreach (var pair in cloud._amounts)
        {
            if (pair.Key != null)
                packet.Amounts[NetworkActorManager.GetPersistentID(pair.Key)] = pair.Value;
        }

        Main.Server.SendToClient(packet, client);
    }

    private static void SendDroneResourcesPacket(IPEndPoint client)
    {
        var packet = NetworkDroneManager.CreateInitialPacket();

        if (packet.Scenes.Count > 0)
            Main.Server.SendToClient(packet, client);
    }
    
    private static void SendComponentsPacket(IPEndPoint client)
        => Main.Server.SendToClient(CreateComponentsPacket(), client);

    private static InitialComponentsPacket CreateComponentsPacket()
    {
        var componentItems = new Dictionary<string, byte>();

        foreach (var item in GameState.PlayerModel.UpgradeComponentsModel._ownedComponents)
            componentItems.Add(item.Key._referenceId, (byte)item.Value);

        return new InitialComponentsPacket { Items = componentItems };
    }

    private static void SendConversationsPacket(IPEndPoint client)
        => Main.Server.SendToClient(
            new InitialConversationsPacket { ConversationNames = NetworkConversationManager.GetPlayedConversations() },
            client);

    private static void SendSwitchesPacket(IPEndPoint client)
        => Main.Server.SendToClient(CreateSwitchesPacket(), client);

    private static InitialSwitchesPacket CreateSwitchesPacket()
    {
        var switchesList = new List<InitialSwitchesPacket.Switch>();

        foreach (var switchKeyValuePair in GameState.switches)
        {
            switchesList.Add(new InitialSwitchesPacket.Switch
            {
                ID = switchKeyValuePair.key,
                State = switchKeyValuePair.value.state
            });
        }

        return new InitialSwitchesPacket { Switches = switchesList };
    }

    private static void SendGordoSlimesPacket(IPEndPoint client)
        => Main.Server.SendToClient(CreateGordoSlimesPacket(), client);

    private static InitialGordoSlimesPacket CreateGordoSlimesPacket()
    {
        var gordoSlimeList = new List<InitialGordoSlimesPacket.GordoSlime>();

        foreach (var gordoSlime in GameState.gordos)
        {
            var eatCount = gordoSlime.value.GordoEatenCount;
            if (eatCount == -1)
                eatCount = gordoSlime.value.targetCount;

            gordoSlimeList.Add(new InitialGordoSlimesPacket.GordoSlime
            {
                Id = gordoSlime.key,
                EatenCount = eatCount,
                RequiredEatCount = gordoSlime.value.targetCount,
                GordoSlimeType = NetworkActorManager.GetPersistentID(gordoSlime.value.identifiableType),
                WasSeen = gordoSlime.value.GordoSeen,
                Popped = gordoSlime.value.HasPopped()
            });
        }

        return new InitialGordoSlimesPacket { GordoSlimes = gordoSlimeList };
    }

    private static void SendPlotsPacket(IPEndPoint client)
        => Main.Server.SendToClient(CreatePlotsPacket(), client);

    private static InitialLandPlotsPacket.GardenData GardenData(LandPlotModel plot)
    {
        var data = new InitialLandPlotsPacket.GardenData
        {
            Crop = plot.resourceGrowerDefinition == null
                ? NetworkGardenPlanting.ClearCrop
                : NetworkActorManager.GetPersistentID(plot.resourceGrowerDefinition._primaryResourceType!)
        };

        // Unity's own null check: after the ranch unloads, gameObj is a destroyed object that is
        // not null to C#, and reading it threw and lost every plot for the joining player.
        var spawner = plot.gameObj ? plot.gameObj.GetComponentInChildren<SpawnResource>() : null;
        var growth = spawner ? spawner!._model : null;
        if (growth != null)
        {
            data.NextSpawnTime = growth.nextSpawnTime;
            data.StoredWater = growth.storedWater;
            data.NextSpawnRipens = growth.nextSpawnRipens;
        }

        return data;
    }

    private static InitialLandPlotsPacket CreatePlotsPacket()
    {
        var landPlotsList = new List<InitialLandPlotsPacket.BasePlot>();

        foreach (var (id, plot) in GameState.landPlots)
        {
            INetObject? data = plot.typeId switch
            {
                LandPlot.Id.GARDEN => GardenData(plot),
                LandPlot.Id.POND => new InitialLandPlotsPacket.CoopPondData
                {
                    CollectorAmmo = SerializeAmmo(plot.siloAmmo, PlortCollectorAmmo)
                },
                LandPlot.Id.COOP => new InitialLandPlotsPacket.CoopPondData
                {
                    CollectorAmmo = SerializeAmmo(plot.siloAmmo, CoopAmmo)
                },
                LandPlot.Id.INCINERATOR => new InitialLandPlotsPacket.IncineratorData
                {
                    AshLevel = plot.ashUnits,
                    PlortCollectorAmmo = SerializeAmmo(plot.siloAmmo, PlortCollectorAmmo)
                },
                LandPlot.Id.SILO => new InitialLandPlotsPacket.SiloData
                {
                    SelectedSlots = plot.siloStorageIndices.ToList().ConvertAll(val => (byte)val),
                    Ammo = SerializeAmmo(plot.siloAmmo, SiloAmmo)
                },
                LandPlot.Id.CORRAL => new InitialLandPlotsPacket.CorralData
                {
                    AutoFeederSpeed = (byte)plot.feederCycleSpeed,
                    PlortCollectorAmmo = SerializeAmmo(plot.siloAmmo, PlortCollectorAmmo),
                    AutoFeederAmmo = SerializeAmmo(plot.siloAmmo, FeederAmmo),
                    NextFeedingTime = plot.nextFeedingTime,
                    RemainingFeedOperations = plot.remainingFeedOperations,
                    CollectorNextTime = plot.collectorNextTime
                },
                _ => null
            };

            landPlotsList.Add(new InitialLandPlotsPacket.BasePlot
            {
                ID = id,
                Type = plot.typeId,
                Upgrades = plot.upgrades,
                Data = data
            });
        }

        return new InitialLandPlotsPacket { LandPlots = landPlotsList };
    }

    private static void SendPricesPacket(IPEndPoint client)
        => Main.Server.SendToClient(CreatePricesPacket(), client);

    private static MarketPricePacket CreatePricesPacket()
        => new MarketPricePacket { Prices = MarketPricesArray! };

    private static void SendTreasurePodsPacket(IPEndPoint client)
        => Main.Server.SendToClient(CreateTreasurePodsPacket(), client);

    private static InitialTreasurePodsPacket CreateTreasurePodsPacket()
    {
        var treasurePods = new List<InitialTreasurePodsPacket.Pod>();

        foreach (var treasurePod in GameState.pods)
        {
            treasurePods.Add(new InitialTreasurePodsPacket.Pod
            {
                ID = treasurePod.key,
                State = treasurePod.value.state
            });
        }

        foreach (var pending in NetworkTreasurePodManager.PendingPodStates)
        {
            if (GameState.pods.ContainsKey(pending.Key))
                continue;

            treasurePods.Add(new InitialTreasurePodsPacket.Pod
            {
                ID = pending.Key,
                State = pending.Value
            });
        }

        return new InitialTreasurePodsPacket { TreasurePods = treasurePods };
    }
    
    private static NetworkAmmo SerializeAmmo(
        CppCollections.Dictionary<string, AmmoModel> siloAmmo,
        string ammoKey)
    {
        if (!siloAmmo.ContainsKey(ammoKey))
            return new NetworkAmmo { AmmoSlots = new Dictionary<int, NetworkAmmoSlot>() };

        var slots = siloAmmo[ammoKey].Slots;
        var ammoSlots = new Dictionary<int, NetworkAmmoSlot>();

        for (var i = 0; i < slots.Count; i++)
        {
            var slot = slots[i];

            if (slot == null)
                continue;

            if (slot.Definition == null || slot.Definition.name == null)
                continue;

            ammoSlots[i] = new NetworkAmmoSlot
            {
                Count = slot.Count,
                MaxCount = slot.MaxCount,
                Identifiable = NetworkActorManager.GetPersistentID(slot._id),
                SlotDefinition = NetworkAmmoManager.GetId(slot.Definition)
            };
        }

        return new NetworkAmmo { AmmoSlots = ammoSlots };
    }
}