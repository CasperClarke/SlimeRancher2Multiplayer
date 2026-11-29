using SR2MP.Packets.Utils;

namespace SR2MP.Packets.Economy;

internal enum RewardClaimKind : byte
{
    // Client -> host: "my deposit completed this reward", with how many times it had been given out.
    Claim = 0,

    // Host -> clients: the reward was given to this player (the host itself or a client).
    Granted = 1,

    // Host -> client on join: how many times each reward has been given out this session.
    Counts = 2
}

/// <summary>
/// Late-game rewards are given out by asking the host, so a reward completed by two players at the
/// same moment is paid out once. Each claim names how many times the reward had been given out as
/// the claimant saw it; the host accepts only a claim that is still current.
/// </summary>
internal sealed class RewardClaimPacket : IPacket
{
    public struct Entry
    {
        public string RewardId;
        public int Count;
    }

    public RewardClaimKind Kind;
    public string RewardId = string.Empty;
    public int Count;
    public string WinnerId = string.Empty;
    public List<Entry> Counts = new();

    public PacketType Type => PacketType.RewardClaim;
    public PacketReliability Reliability => PacketReliability.ReliableOrdered;
    public NetworkChannel Channel => NetworkChannel.WorldState;

    public void Serialise(PacketWriter writer)
    {
        writer.WriteByte((byte)Kind);

        if (Kind == RewardClaimKind.Counts)
        {
            writer.WriteList(Counts, static (w, e) =>
            {
                w.WriteString(e.RewardId);
                w.WritePackedInt(e.Count);
            });
            return;
        }

        writer.WriteString(RewardId);
        writer.WritePackedInt(Count);
        if (Kind == RewardClaimKind.Granted)
            writer.WriteString(WinnerId);
    }

    public void Deserialise(PacketReader reader)
    {
        Kind = (RewardClaimKind)reader.ReadByte();

        if (Kind == RewardClaimKind.Counts)
        {
            Counts = reader.ReadList(static r => new Entry
            {
                RewardId = r.ReadString() ?? string.Empty,
                Count = r.ReadPackedInt()
            }) ?? new List<Entry>();
            return;
        }

        RewardId = reader.ReadString() ?? string.Empty;
        Count = reader.ReadPackedInt();
        if (Kind == RewardClaimKind.Granted)
            WinnerId = reader.ReadString() ?? string.Empty;
    }
}
