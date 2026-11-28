using SR2MP.Packets.Utils;

namespace SR2MP.Packets.World;

/// <summary>Which phase sites currently hold a phasing resource. The host decides.</summary>
internal sealed class PhaseSitesPacket : IPacket
{
    public List<string> OccupiedSites = new();

    public PacketType Type => PacketType.PhaseSites;
    public PacketReliability Reliability => PacketReliability.Reliable;
    public NetworkChannel Channel => NetworkChannel.WorldState;

    public void Serialise(PacketWriter writer)
        => writer.WriteList(OccupiedSites, PacketWriterDels.String);

    public void Deserialise(PacketReader reader)
        => OccupiedSites = (reader.ReadList(PacketReaderDels.String) ?? new List<string?>())
            .Where(s => !string.IsNullOrEmpty(s))
            .Select(s => s!)
            .ToList();
}

/// <summary>The host moved a phasing resource from one site to another; the client replays the same move.</summary>
internal sealed class PhaseMovePacket : IPacket
{
    public string FromSite = string.Empty;
    public string ToSite = string.Empty;

    public PacketType Type => PacketType.PhaseMove;
    public PacketReliability Reliability => PacketReliability.Reliable;
    public NetworkChannel Channel => NetworkChannel.WorldState;

    public void Serialise(PacketWriter writer)
    {
        writer.WriteString(FromSite);
        writer.WriteString(ToSite);
    }

    public void Deserialise(PacketReader reader)
    {
        FromSite = reader.ReadString() ?? string.Empty;
        ToSite = reader.ReadString() ?? string.Empty;
    }
}
