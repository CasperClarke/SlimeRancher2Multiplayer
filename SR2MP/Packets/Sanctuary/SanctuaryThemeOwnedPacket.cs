using SR2MP.Packets.Utils;

namespace SR2MP.Packets.Sanctuary;

/// <summary>A decoration theme was unlocked (or locked again).</summary>
internal sealed class SanctuaryThemeOwnedPacket : IPacket
{
    public string ThemeId = string.Empty;
    public bool Owned;

    public PacketType Type => PacketType.SanctuaryThemeOwned;
    public PacketReliability Reliability => PacketReliability.Reliable;
    public NetworkChannel Channel => NetworkChannel.WorldState;

    public void Serialise(PacketWriter writer)
    {
        writer.WriteString(ThemeId);
        writer.WriteBool(Owned);
    }

    public void Deserialise(PacketReader reader)
    {
        ThemeId = reader.ReadString() ?? string.Empty;
        Owned = reader.ReadBool();
    }
}
