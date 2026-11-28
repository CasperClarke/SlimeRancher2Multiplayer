using SR2MP.Packets.Utils;

namespace SR2MP.Packets.Internal;

internal sealed class ModSyncPacket : IPacket
{
    /// <summary>
    /// Reserved key in <see cref="Mods"/> that carries the client's own build of this mod, so the
    /// host can turn away a player whose build can't talk to it. Mod ids are string hashes, so this
    /// value won't clash in practice.
    /// </summary>
    public const uint SelfVersionKey = uint.MaxValue;

    /// <summary>
    /// This exact build: the version plus the compiled module's id, which changes with every build.
    /// Network messages change between builds, so only identical builds can play together.
    /// </summary>
    public static readonly string SelfBuild =
        $"{BuildInfo.Version} build {typeof(ModSyncPacket).Assembly.ManifestModule.ModuleVersionId.ToString("N").Substring(0, 8)}";

    public string PlayerId;
    public Dictionary<uint, ModData> Mods;

    public PacketType Type => PacketType.ModSyncAck;
    public PacketReliability Reliability => PacketReliability.Reliable;
    public NetworkChannel Channel => NetworkChannel.Important;

    public void Serialise(PacketWriter writer)
    {
        writer.WriteStringWithoutSize(PlayerId);
        writer.WriteDictionary(Mods, PacketWriterDels.UInt, PacketWriterDels.NetObject<ModData>.Writer);
    }

    public void Deserialise(PacketReader reader)
    {
        PlayerId = reader.ReadPooledStringOfSize(16)!;
        Mods = reader.ReadDictionary(PacketReaderDels.UInt, PacketReaderDels.NetObject<ModData>.Reader)!;
    }
}

internal sealed class ModData : INetObject
{
    public string Name;
    public string Version;

    public void Serialise(PacketWriter writer)
    {
        writer.WriteString(Name);
        writer.WriteString(Version);
    }

    public void Deserialise(PacketReader reader)
    {
        Name = reader.ReadPooledString()!;
        Version = reader.ReadPooledString()!;
    }
}