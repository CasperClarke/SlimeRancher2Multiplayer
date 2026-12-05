using SR2MP.Packets.Utils;

namespace SR2MP.Packets.Player;

/// <summary>One vacpack slot. ItemId is the item's reference id, empty for an empty slot.</summary>
internal sealed class InventorySlot : INetObject
{
    public string ItemId { get; set; } = string.Empty;
    public int Count { get; set; }
    public bool Radiant { get; set; }
    public float[] Emotions { get; set; } = new float[4];

    public void Serialise(PacketWriter writer)
    {
        writer.WriteString(ItemId);
        writer.WriteInt(Count);
        writer.WriteBool(Radiant);

        for (var i = 0; i < 4; i++)
            writer.WriteFloat(Emotions != null && Emotions.Length > i ? Emotions[i] : 0f);
    }

    public void Deserialise(PacketReader reader)
    {
        ItemId = reader.ReadString() ?? string.Empty;
        Count = reader.ReadInt();
        Radiant = reader.ReadBool();

        Emotions = new float[4];
        for (var i = 0; i < 4; i++)
            Emotions[i] = reader.ReadFloat();
    }
}

/// <summary>
/// A client's vacpack contents, sent to the host whenever they change (and again every so often).
/// Revision goes up by one with every change, so the host never keeps an older copy over a newer one.
/// </summary>
internal sealed class PlayerInventoryPacket : IPacket
{
    public int Revision;
    public List<InventorySlot> Slots = new();

    public PacketType Type => PacketType.PlayerInventory;
    public PacketReliability Reliability => PacketReliability.Reliable;
    public NetworkChannel Channel => NetworkChannel.WorldState;

    public void Serialise(PacketWriter writer)
    {
        writer.WriteInt(Revision);
        writer.WriteList(Slots, PacketWriterDels.NetObject<InventorySlot>.Writer);
    }

    public void Deserialise(PacketReader reader)
    {
        Revision = reader.ReadInt();
        Slots = reader.ReadList(PacketReaderDels.NetObject<InventorySlot>.Reader) ?? new List<InventorySlot>();
    }
}

/// <summary>
/// The vacpack the host stored for a joining client. HasData is false the first time
/// a player joins a world, in which case they keep what they arrived with.
/// </summary>
internal sealed class InitialPlayerInventoryPacket : IPacket
{
    public bool HasData;
    public int Revision;

    // The host's save, so the joining player can tell which world a copy they kept belongs to.
    public string SaveKey = string.Empty;
    public List<InventorySlot> Slots = new();

    public PacketType Type => PacketType.InitialPlayerInventory;
    public PacketReliability Reliability => PacketReliability.Reliable;
    public NetworkChannel Channel => NetworkChannel.WorldState;

    public void Serialise(PacketWriter writer)
    {
        writer.WriteBool(HasData);
        writer.WriteInt(Revision);
        writer.WriteString(SaveKey);
        writer.WriteList(Slots, PacketWriterDels.NetObject<InventorySlot>.Writer);
    }

    public void Deserialise(PacketReader reader)
    {
        HasData = reader.ReadBool();
        Revision = reader.ReadInt();
        SaveKey = reader.ReadString() ?? string.Empty;
        Slots = reader.ReadList(PacketReaderDels.NetObject<InventorySlot>.Reader) ?? new List<InventorySlot>();
    }
}
