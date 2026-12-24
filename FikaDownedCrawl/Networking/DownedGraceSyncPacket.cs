using Fika.Core.Networking.LiteNetLib.Utils;

namespace FikaDownedCrawl.Networking;

/// <summary>
/// Synchronizes downed state & AI grace period duration across Fika Host and Clients.
/// Follows Fika SPT 5.0 modding guidelines: uses INetSerializable from Fika.Core.Networking.LiteNetLib.Utils.
/// </summary>
public struct DownedGraceSyncPacket : INetSerializable
{
    public int PlayerNetId;
    public bool IsDowned;
    public float GraceSeconds;

    public readonly void Serialize(NetDataWriter writer)
    {
        writer.Put(PlayerNetId);
        writer.Put(IsDowned);
        writer.Put(GraceSeconds);
    }

    public void Deserialize(NetDataReader reader)
    {
        PlayerNetId = reader.GetInt();
        IsDowned = reader.GetBool();
        GraceSeconds = reader.GetFloat();
    }
}
