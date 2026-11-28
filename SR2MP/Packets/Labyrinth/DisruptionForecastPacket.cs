using SR2MP.Packets.Utils;

namespace SR2MP.Packets.Labyrinth;

internal sealed class DisruptionPatternData : INetObject
{
    public double EndTime;
    public List<double> StartTimes = new();
    public List<int> Levels = new();

    public void Serialise(PacketWriter writer)
    {
        writer.WriteDouble(EndTime);
        writer.WriteList(StartTimes, PacketWriterDels.Double);
        writer.WriteList(Levels, PacketWriterDels.Int);
    }

    public void Deserialise(PacketReader reader)
    {
        EndTime = reader.ReadDouble();
        StartTimes = reader.ReadList(PacketReaderDels.Double) ?? new List<double>();
        Levels = reader.ReadList(PacketReaderDels.Int) ?? new List<int>();
    }
}

internal sealed class DisruptionAreaForecast : INetObject
{
    public string AreaGuid = string.Empty;
    public bool ForecastUnlocked;
    public double LastCompletionTime;
    public List<DisruptionPatternData> Patterns = new();

    public void Serialise(PacketWriter writer)
    {
        writer.WriteString(AreaGuid);
        writer.WriteBool(ForecastUnlocked);
        writer.WriteDouble(LastCompletionTime);
        writer.WriteList(Patterns, PacketWriterDels.NetObject<DisruptionPatternData>.Writer);
    }

    public void Deserialise(PacketReader reader)
    {
        AreaGuid = reader.ReadString() ?? string.Empty;
        ForecastUnlocked = reader.ReadBool();
        LastCompletionTime = reader.ReadDouble();
        Patterns = reader.ReadList(PacketReaderDels.NetObject<DisruptionPatternData>.Reader) ?? new List<DisruptionPatternData>();
    }
}

/// <summary>
/// The host's schedule for a late-game area's timed changes. The game picks it at random,
/// so clients stop picking their own and use the host's. Sent on join and whenever the host's changes.
/// </summary>
internal sealed class DisruptionForecastPacket : IPacket
{
    public double ForecastedTime;
    public List<DisruptionAreaForecast> Areas = new();

    public PacketType Type => PacketType.DisruptionForecast;
    public PacketReliability Reliability => PacketReliability.Reliable;
    public NetworkChannel Channel => NetworkChannel.WorldState;

    public void Serialise(PacketWriter writer)
    {
        writer.WriteDouble(ForecastedTime);
        writer.WriteList(Areas, PacketWriterDels.NetObject<DisruptionAreaForecast>.Writer);
    }

    public void Deserialise(PacketReader reader)
    {
        ForecastedTime = reader.ReadDouble();
        Areas = reader.ReadList(PacketReaderDels.NetObject<DisruptionAreaForecast>.Reader) ?? new List<DisruptionAreaForecast>();
    }
}
