using SR2MP.Packets.Utils;

namespace SR2MP.Packets.World;

/// <summary>Which zones a player currently has loaded, so only one machine runs each zone's resets.</summary>
internal sealed class ZoneLoadStatePacket : IPacket
{
    public string PlayerId = string.Empty;
    public bool IsHost;
    public bool WantsReply;
    public List<string> Zones = new();

    public PacketType Type => PacketType.ZoneLoadState;
    public PacketReliability Reliability => PacketReliability.Reliable;
    public NetworkChannel Channel => NetworkChannel.WorldState;

    public void Serialise(PacketWriter writer)
    {
        writer.WriteString(PlayerId);
        writer.WriteBool(IsHost);
        writer.WriteBool(WantsReply);
        writer.WriteList(Zones, PacketWriterDels.String);
    }

    public void Deserialise(PacketReader reader)
    {
        PlayerId = reader.ReadString() ?? string.Empty;
        IsHost = reader.ReadBool();
        WantsReply = reader.ReadBool();
        Zones = (reader.ReadList(PacketReaderDels.String) ?? new List<string?>())
            .Where(s => !string.IsNullOrEmpty(s))
            .Select(s => s!)
            .ToList();
    }
}

internal sealed class GingerPatchEntry : INetObject
{
    public string PatchId = string.Empty;
    public long ActorId;

    public void Serialise(PacketWriter writer)
    {
        writer.WriteString(PatchId);
        writer.WriteLong(ActorId);
    }

    public void Deserialise(PacketReader reader)
    {
        PatchId = reader.ReadString() ?? string.Empty;
        ActorId = reader.ReadLong();
    }
}

/// <summary>
/// The result of a ginger reset: every patch in the reset zone, and which of them now hold ginger.
/// The receiver shows the patch and attaches the already-synced ginger actor to it.
/// </summary>
internal sealed class GingerPatchesPacket : IPacket
{
    public List<string> Patches = new();
    public List<GingerPatchEntry> Grown = new();

    public PacketType Type => PacketType.GingerPatches;
    public PacketReliability Reliability => PacketReliability.Reliable;
    public NetworkChannel Channel => NetworkChannel.WorldState;

    public void Serialise(PacketWriter writer)
    {
        writer.WriteList(Patches, PacketWriterDels.String);
        writer.WriteList(Grown, PacketWriterDels.NetObject<GingerPatchEntry>.Writer);
    }

    public void Deserialise(PacketReader reader)
    {
        Patches = (reader.ReadList(PacketReaderDels.String) ?? new List<string?>())
            .Where(s => !string.IsNullOrEmpty(s))
            .Select(s => s!)
            .ToList();
        Grown = reader.ReadList(PacketReaderDels.NetObject<GingerPatchEntry>.Reader) ?? new List<GingerPatchEntry>();
    }
}
