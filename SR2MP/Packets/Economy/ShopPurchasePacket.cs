using SR2MP.Packets.Utils;

namespace SR2MP.Packets.Economy;

/// <summary>
/// Someone bought an item from a shop. Shop stock is picked from the (already synced) game time,
/// so only the purchase counts, which limit how many of an item can be bought, need mirroring.
/// </summary>
internal sealed class ShopPurchasePacket : IPacket
{
    public string CategoryId = string.Empty;
    public int Seed;
    public string ItemId = string.Empty;
    public int UnlockType;
    public int Count;

    public PacketType Type => PacketType.ShopPurchase;
    public PacketReliability Reliability => PacketReliability.Reliable;
    public NetworkChannel Channel => NetworkChannel.WorldState;

    public void Serialise(PacketWriter writer)
    {
        writer.WriteString(CategoryId);
        writer.WriteInt(Seed);
        writer.WriteString(ItemId);
        writer.WriteInt(UnlockType);
        writer.WriteInt(Count);
    }

    public void Deserialise(PacketReader reader)
    {
        CategoryId = reader.ReadString() ?? string.Empty;
        Seed = reader.ReadInt();
        ItemId = reader.ReadString() ?? string.Empty;
        UnlockType = reader.ReadInt();
        Count = reader.ReadInt();
    }
}

/// <summary>Every shop category's purchases since its last restock, sent on join.</summary>
internal sealed class InitialShopPurchasesPacket : IPacket
{
    internal sealed class Purchase : INetObject
    {
        public string ItemId = string.Empty;
        public int UnlockType;
        public int Count;

        public void Serialise(PacketWriter writer)
        {
            writer.WriteString(ItemId);
            writer.WriteInt(UnlockType);
            writer.WriteInt(Count);
        }

        public void Deserialise(PacketReader reader)
        {
            ItemId = reader.ReadString() ?? string.Empty;
            UnlockType = reader.ReadInt();
            Count = reader.ReadInt();
        }
    }

    internal sealed class Category : INetObject
    {
        public string CategoryId = string.Empty;
        public int Seed;
        public List<Purchase> Purchases = new();

        public void Serialise(PacketWriter writer)
        {
            writer.WriteString(CategoryId);
            writer.WriteInt(Seed);
            writer.WriteList(Purchases, PacketWriterDels.NetObject<Purchase>.Writer);
        }

        public void Deserialise(PacketReader reader)
        {
            CategoryId = reader.ReadString() ?? string.Empty;
            Seed = reader.ReadInt();
            Purchases = reader.ReadList(PacketReaderDels.NetObject<Purchase>.Reader) ?? new List<Purchase>();
        }
    }

    public List<Category> Categories = new();

    public PacketType Type => PacketType.InitialShopPurchases;
    public PacketReliability Reliability => PacketReliability.Reliable;
    public NetworkChannel Channel => NetworkChannel.WorldState;

    public void Serialise(PacketWriter writer)
        => writer.WriteList(Categories, PacketWriterDels.NetObject<Category>.Writer);

    public void Deserialise(PacketReader reader)
        => Categories = reader.ReadList(PacketReaderDels.NetObject<Category>.Reader) ?? new List<Category>();
}
