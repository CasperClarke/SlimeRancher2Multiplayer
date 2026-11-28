using SR2MP.Packets.Utils;

namespace SR2MP.Packets.Gadget;

/// <summary>A gadget blueprint was unlocked, e.g. as a character's gift.</summary>
internal sealed class BlueprintUnlockPacket : IPacket
{
    public string GadgetId = string.Empty;

    public PacketType Type => PacketType.BlueprintUnlock;
    public PacketReliability Reliability => PacketReliability.Reliable;
    public NetworkChannel Channel => NetworkChannel.WorldState;

    public void Serialise(PacketWriter writer) => writer.WriteString(GadgetId);

    public void Deserialise(PacketReader reader) => GadgetId = reader.ReadString() ?? string.Empty;
}

/// <summary>Every unlocked gadget blueprint, sent on join.</summary>
internal sealed class InitialBlueprintsPacket : IPacket
{
    public List<string> GadgetIds = new();

    public PacketType Type => PacketType.InitialBlueprints;
    public PacketReliability Reliability => PacketReliability.Reliable;
    public NetworkChannel Channel => NetworkChannel.WorldState;

    public void Serialise(PacketWriter writer) => writer.WriteList(GadgetIds, (w, value) => w.WriteString(value));

    public void Deserialise(PacketReader reader)
        => GadgetIds = reader.ReadList(r => r.ReadString() ?? string.Empty) ?? new List<string>();
}
