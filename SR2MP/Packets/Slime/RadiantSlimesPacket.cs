using SR2MP.Packets.Utils;

namespace SR2MP.Packets.Slime;

/// <summary>
/// The world's record of rare glowing slimes. Each game decides by drawing from a pool per slime
/// type when it spawns a slime, counts the ones players catch, and remembers the ones that were
/// lost so they can come back later. The host's copy is the one that is saved, so every change is
/// shared, and the whole record is sent on join.
/// </summary>
internal sealed class RadiantSlimesPacket : IPacket
{
    [Flags]
    public enum Parts : byte
    {
        None = 0,
        Bags = 1,       // Overwrite these slime types' spawn pools
        Collected = 2,  // Count these catches
        LostQueue = 4,  // Replace the list of lost slimes waiting to come back
        Totals = 8,     // Replace the catch counts (join only)
    }

    public struct Bag
    {
        public int TypeId;
        public int CurrentIndex;
        public int RadiantSpawnIndex;
        public int Size;
    }

    public struct Count
    {
        public int TypeId;
        public int Amount;
    }

    public struct Lost
    {
        public int TypeId;
        public double Time;
    }

    public Parts Contents;

    public List<Bag> Bags = new();

    // Collected: new catches to add. Totals: the full counts.
    public List<Count> Counts = new();
    public double LastCollectedTime;
    public bool SanctuaryBoost;

    public List<Lost> LostQueue = new();
    public double LastLostRespawnTime;

    public PacketType Type => PacketType.RadiantSlimes;
    public PacketReliability Reliability => PacketReliability.ReliableOrdered;
    public NetworkChannel Channel => NetworkChannel.WorldState;

    public void Serialise(PacketWriter writer)
    {
        writer.WriteByte((byte)Contents);

        if ((Contents & Parts.Bags) != 0)
        {
            writer.WriteList(Bags, static (w, b) =>
            {
                w.WritePackedInt(b.TypeId);
                w.WritePackedInt(b.CurrentIndex);
                w.WritePackedInt(b.RadiantSpawnIndex);
                w.WritePackedInt(b.Size);
            });
        }

        if ((Contents & (Parts.Collected | Parts.Totals)) != 0)
        {
            writer.WriteList(Counts, static (w, c) =>
            {
                w.WritePackedInt(c.TypeId);
                w.WritePackedInt(c.Amount);
            });
            writer.WriteDouble(LastCollectedTime);
            writer.WriteBool(SanctuaryBoost);
        }

        if ((Contents & Parts.LostQueue) != 0)
        {
            writer.WriteList(LostQueue, static (w, l) =>
            {
                w.WritePackedInt(l.TypeId);
                w.WriteDouble(l.Time);
            });
            writer.WriteDouble(LastLostRespawnTime);
        }
    }

    public void Deserialise(PacketReader reader)
    {
        Contents = (Parts)reader.ReadByte();

        if ((Contents & Parts.Bags) != 0)
        {
            Bags = reader.ReadList(static r => new Bag
            {
                TypeId = r.ReadPackedInt(),
                CurrentIndex = r.ReadPackedInt(),
                RadiantSpawnIndex = r.ReadPackedInt(),
                Size = r.ReadPackedInt()
            }) ?? new List<Bag>();
        }

        if ((Contents & (Parts.Collected | Parts.Totals)) != 0)
        {
            Counts = reader.ReadList(static r => new Count
            {
                TypeId = r.ReadPackedInt(),
                Amount = r.ReadPackedInt()
            }) ?? new List<Count>();
            LastCollectedTime = reader.ReadDouble();
            SanctuaryBoost = reader.ReadBool();
        }

        if ((Contents & Parts.LostQueue) != 0)
        {
            LostQueue = reader.ReadList(static r => new Lost
            {
                TypeId = r.ReadPackedInt(),
                Time = r.ReadDouble()
            }) ?? new List<Lost>();
            LastLostRespawnTime = reader.ReadDouble();
        }
    }
}
