using System.Net;
using SR2MP.Handlers.Internal;
using SR2MP.Packets.Sanctuary;
using SR2MP.Packets.Utils;
using SR2MP.Patches.Sanctuary;

namespace SR2MP.Handlers.Sanctuary;

[PacketHandler((byte)PacketType.SanctuaryTheme)]
internal sealed class SanctuaryThemeHandler : BasePacketHandler<SanctuaryThemePacket>
{
    protected override bool Handle(SanctuaryThemePacket packet, IPEndPoint? _)
    {
        if (string.IsNullOrEmpty(packet.RoomId))
            return false;

        HandlingPacket = true;

        try
        {
            SanctuarySync.ApplyRoomTheme(packet.RoomId, packet.ThemeId);
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Failed to apply room theme: {ex.Message}");
        }
        finally
        {
            HandlingPacket = false;
        }

        return true;
    }
}

[PacketHandler((byte)PacketType.SanctuaryThemeOwned)]
internal sealed class SanctuaryThemeOwnedHandler : BasePacketHandler<SanctuaryThemeOwnedPacket>
{
    protected override bool Handle(SanctuaryThemeOwnedPacket packet, IPEndPoint? _)
    {
        var theme = SanctuarySync.FindTheme(packet.ThemeId);
        var inventory = SanctuarySync.ThemeInventory;

        if (!theme || inventory == null)
            return true;

        HandlingPacket = true;

        try
        {
            if (packet.Owned)
                inventory.SetThemeOwned(theme);
            else
                inventory.SetThemeUnowned(theme);
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Failed to apply room theme unlock: {ex.Message}");
        }
        finally
        {
            HandlingPacket = false;
        }

        return true;
    }
}

[PacketHandler((byte)PacketType.InitialSanctuary, HandlerType.Client)]
internal sealed class InitialSanctuaryHandler : BasePacketHandler<InitialSanctuaryPacket>
{
    protected override bool Handle(InitialSanctuaryPacket packet, IPEndPoint? _)
    {
        HandlingPacket = true;

        try
        {
            ApplyOwnedThemes(packet.OwnedThemes);

            foreach (var room in packet.Rooms)
            {
                try
                {
                    SanctuarySync.ApplyRoomTheme(room.RoomId, room.ThemeId);
                }
                catch (Exception ex)
                {
                    SrLogger.LogDebug($"Failed to apply initial room theme: {ex.Message}");
                }
            }
        }
        finally
        {
            HandlingPacket = false;
        }

        return false;
    }

    private static void ApplyOwnedThemes(List<string> ownedThemeIds)
    {
        var inventory = SanctuarySync.ThemeInventory;
        if (inventory == null)
            return;

        try
        {
            var owned = new HashSet<string>(ownedThemeIds);

            var currentlyOwned = new List<Il2CppMonomiPark.SlimeRancher.UI.Themes.ThemeDefinition>();
            foreach (var theme in inventory._ownedThemes)
                currentlyOwned.Add(theme);

            foreach (var theme in currentlyOwned)
            {
                if (theme && !owned.Contains(SanctuarySync.GetThemeId(theme)))
                    inventory.SetThemeUnowned(theme);
            }

            foreach (var themeId in owned)
            {
                var theme = SanctuarySync.FindTheme(themeId);
                if (theme && !inventory.IsThemeOwned(theme))
                    inventory.SetThemeOwned(theme);
            }
        }
        catch (Exception ex)
        {
            SrLogger.LogDebug($"Failed to apply initial room theme unlocks: {ex.Message}");
        }
    }
}
