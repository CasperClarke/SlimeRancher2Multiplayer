using SR2MP.Packets.Utils;

namespace SR2MP.Packets.Sanctuary;

/// <summary>Every room's decoration theme and every owned theme, sent on join.</summary>
internal sealed class InitialSanctuaryPacket : IPacket
{
    internal sealed class Room : INetObject
    {
        public string RoomId = string.Empty;
        public string ThemeId = string.Empty;

        public void Serialise(PacketWriter writer)
        {
            writer.WriteString(RoomId);
            writer.WriteString(ThemeId);
        }

        public void Deserialise(PacketReader reader)
        {
            RoomId = reader.ReadString() ?? string.Empty;
            ThemeId = reader.ReadString() ?? string.Empty;
        }
    }

    public List<Room> Rooms = new();
    public List<string> OwnedThemes = new();

    public PacketType Type => PacketType.InitialSanctuary;
    public PacketReliability Reliability => PacketReliability.Reliable;
    public NetworkChannel Channel => NetworkChannel.WorldState;

    public void Serialise(PacketWriter writer)
    {
        writer.WriteList(Rooms, PacketWriterDels.NetObject<Room>.Writer);
        writer.WriteList(OwnedThemes, (w, value) => w.WriteString(value));
    }

    public void Deserialise(PacketReader reader)
    {
        Rooms = reader.ReadList(PacketReaderDels.NetObject<Room>.Reader) ?? new List<Room>();
        OwnedThemes = reader.ReadList(r => r.ReadString() ?? string.Empty) ?? new List<string>();
    }
}
