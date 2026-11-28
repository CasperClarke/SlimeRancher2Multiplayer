using SR2MP.Packets.Utils;

namespace SR2MP.Packets.Economy;

internal enum RewardProgressChange : byte
{
    SetItem = 0,
    ClearItem = 1,
    ClearReward = 2
}

/// <summary>Progress handed in toward a late-game reward.</summary>
internal sealed class RewardProgressPacket : IPacket
{
    public RewardProgressChange Change;
    public string RewardId = string.Empty;
    public string ItemId = string.Empty;
    public int Count;

    public PacketType Type => PacketType.RewardProgress;
    public PacketReliability Reliability => PacketReliability.Reliable;
    public NetworkChannel Channel => NetworkChannel.WorldState;

    public void Serialise(PacketWriter writer)
    {
        writer.WriteByte((byte)Change);
        writer.WriteString(RewardId);
        writer.WriteString(ItemId);
        writer.WriteInt(Count);
    }

    public void Deserialise(PacketReader reader)
    {
        Change = (RewardProgressChange)reader.ReadByte();
        RewardId = reader.ReadString() ?? string.Empty;
        ItemId = reader.ReadString() ?? string.Empty;
        Count = reader.ReadInt();
    }
}

internal sealed class RewardItemCount : INetObject
{
    public string ItemId = string.Empty;
    public int Count;

    public void Serialise(PacketWriter writer)
    {
        writer.WriteString(ItemId);
        writer.WriteInt(Count);
    }

    public void Deserialise(PacketReader reader)
    {
        ItemId = reader.ReadString() ?? string.Empty;
        Count = reader.ReadInt();
    }
}

internal sealed class RewardProgressState : INetObject
{
    public string RewardId = string.Empty;
    public List<RewardItemCount> Items = new();

    public void Serialise(PacketWriter writer)
    {
        writer.WriteString(RewardId);
        writer.WriteList(Items, PacketWriterDels.NetObject<RewardItemCount>.Writer);
    }

    public void Deserialise(PacketReader reader)
    {
        RewardId = reader.ReadString() ?? string.Empty;
        Items = reader.ReadList(PacketReaderDels.NetObject<RewardItemCount>.Reader) ?? new List<RewardItemCount>();
    }
}

internal sealed class InitialRewardProgressPacket : IPacket
{
    public List<RewardProgressState> Rewards = new();

    public PacketType Type => PacketType.InitialRewardProgress;
    public PacketReliability Reliability => PacketReliability.Reliable;
    public NetworkChannel Channel => NetworkChannel.WorldState;

    public void Serialise(PacketWriter writer)
        => writer.WriteList(Rewards, PacketWriterDels.NetObject<RewardProgressState>.Writer);

    public void Deserialise(PacketReader reader)
        => Rewards = reader.ReadList(PacketReaderDels.NetObject<RewardProgressState>.Reader) ?? new List<RewardProgressState>();
}
