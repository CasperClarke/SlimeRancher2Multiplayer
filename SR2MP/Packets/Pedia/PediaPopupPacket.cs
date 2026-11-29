using SR2MP.Packets.Utils;

namespace SR2MP.Packets.Pedia;

/// <summary>
/// Shows the notification for an already-unlocked Pedia entry. A pod unlocks its blueprint silently
/// and only shows this notification after its opening animation, so it is sent on its own.
/// </summary>
internal sealed class PediaPopupPacket : IPacket
{
    public string ID = string.Empty;

    public PacketType Type => PacketType.PediaPopup;
    public PacketReliability Reliability => PacketReliability.Reliable;
    public NetworkChannel Channel => NetworkChannel.WorldState;

    public void Serialise(PacketWriter writer) => writer.WriteString(ID);

    public void Deserialise(PacketReader reader) => ID = reader.ReadPooledString() ?? string.Empty;
}
