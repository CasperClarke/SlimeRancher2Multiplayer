using SR2MP.Packets.Utils;

namespace SR2MP.Packets.World;

/// <summary>A ranch colour scheme being applied to part of the ranch, or bought.</summary>
internal sealed class RanchPalettePacket : IPacket
{
    /// <summary>Empty when this is only an ownership change.</summary>
    public string TargetId = string.Empty;
    public string PaletteId = string.Empty;

    public PacketType Type => PacketType.RanchPalette;
    public PacketReliability Reliability => PacketReliability.Reliable;
    public NetworkChannel Channel => NetworkChannel.WorldState;

    public void Serialise(PacketWriter writer)
    {
        writer.WriteString(TargetId);
        writer.WriteString(PaletteId);
    }

    public void Deserialise(PacketReader reader)
    {
        TargetId = reader.ReadString() ?? string.Empty;
        PaletteId = reader.ReadString() ?? string.Empty;
    }
}

internal enum SlimeAppearanceChange : byte
{
    Unlocked = 0,
    Chosen = 1,
    StyleDiscovered = 2
}

/// <summary>A slime appearance being unlocked, picked, or discovered.</summary>
internal sealed class SlimeAppearancePacket : IPacket
{
    public SlimeAppearanceChange Change;
    public string SlimeId = string.Empty;
    public int SaveSet;

    public PacketType Type => PacketType.SlimeAppearance;
    public PacketReliability Reliability => PacketReliability.Reliable;
    public NetworkChannel Channel => NetworkChannel.WorldState;

    public void Serialise(PacketWriter writer)
    {
        writer.WriteByte((byte)Change);
        writer.WriteString(SlimeId);
        writer.WriteInt(SaveSet);
    }

    public void Deserialise(PacketReader reader)
    {
        Change = (SlimeAppearanceChange)reader.ReadByte();
        SlimeId = reader.ReadString() ?? string.Empty;
        SaveSet = reader.ReadInt();
    }
}

internal sealed class AppliedPalette : INetObject
{
    public string TargetId = string.Empty;
    public string PaletteId = string.Empty;

    public void Serialise(PacketWriter writer)
    {
        writer.WriteString(TargetId);
        writer.WriteString(PaletteId);
    }

    public void Deserialise(PacketReader reader)
    {
        TargetId = reader.ReadString() ?? string.Empty;
        PaletteId = reader.ReadString() ?? string.Empty;
    }
}

internal sealed class SlimeAppearanceState : INetObject
{
    public string SlimeId = string.Empty;
    public List<int> UnlockedSets = new();
    public bool HasChosen;
    public int ChosenSet;

    public void Serialise(PacketWriter writer)
    {
        writer.WriteString(SlimeId);
        writer.WriteList(UnlockedSets, PacketWriterDels.Int);
        writer.WriteBool(HasChosen);
        writer.WriteInt(ChosenSet);
    }

    public void Deserialise(PacketReader reader)
    {
        SlimeId = reader.ReadString() ?? string.Empty;
        UnlockedSets = reader.ReadList(PacketReaderDels.Int) ?? new List<int>();
        HasChosen = reader.ReadBool();
        ChosenSet = reader.ReadInt();
    }
}

/// <summary>Ranch colours, owned colour schemes and slime appearances, on join.</summary>
internal sealed class InitialCosmeticsPacket : IPacket
{
    public List<AppliedPalette> AppliedPalettes = new();
    public List<string> OwnedPalettes = new();
    public List<SlimeAppearanceState> Appearances = new();
    public List<string> DiscoveredStyles = new();

    public PacketType Type => PacketType.InitialCosmetics;
    public PacketReliability Reliability => PacketReliability.Reliable;
    public NetworkChannel Channel => NetworkChannel.WorldState;

    public void Serialise(PacketWriter writer)
    {
        writer.WriteList(AppliedPalettes, PacketWriterDels.NetObject<AppliedPalette>.Writer);
        writer.WriteList(OwnedPalettes, PacketWriterDels.String);
        writer.WriteList(Appearances, PacketWriterDels.NetObject<SlimeAppearanceState>.Writer);
        writer.WriteList(DiscoveredStyles, PacketWriterDels.String);
    }

    public void Deserialise(PacketReader reader)
    {
        AppliedPalettes = reader.ReadList(PacketReaderDels.NetObject<AppliedPalette>.Reader) ?? new List<AppliedPalette>();
        OwnedPalettes = (reader.ReadList(PacketReaderDels.String) ?? new List<string?>()).Where(s => s != null).Select(s => s!).ToList();
        Appearances = reader.ReadList(PacketReaderDels.NetObject<SlimeAppearanceState>.Reader) ?? new List<SlimeAppearanceState>();
        DiscoveredStyles = (reader.ReadList(PacketReaderDels.String) ?? new List<string?>()).Where(s => s != null).Select(s => s!).ToList();
    }
}
