using SR2MP.Packets.Utils;

namespace SR2MP.Packets.World;

/// <summary>
/// Research drone logs one player has read. Each player keeps their own: a client tells the host
/// which logs they read, the host stores that for them with its save (never in its own world, so
/// the host only sees logs they read themselves), and sends the list back when they join.
/// </summary>
internal sealed class ResearchDronesPacket : IPacket
{
    // Host -> client on join. Always sent, so the client knows when it may start reporting.
    public bool Initial;
    public List<string> ReadIds = new();

    public PacketType Type => PacketType.ResearchDrones;
    public PacketReliability Reliability => PacketReliability.ReliableOrdered;
    public NetworkChannel Channel => NetworkChannel.WorldState;

    public void Serialise(PacketWriter writer)
    {
        writer.WriteBool(Initial);
        writer.WriteList(ReadIds, static (w, id) => w.WriteString(id));
    }

    public void Deserialise(PacketReader reader)
    {
        Initial = reader.ReadBool();
        ReadIds = reader.ReadList(static r => r.ReadString() ?? string.Empty) ?? new List<string>();
    }
}
