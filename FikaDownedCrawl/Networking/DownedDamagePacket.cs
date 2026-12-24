using Fika.Core.Networking.LiteNetLib.Utils;

namespace FikaDownedCrawl.Networking;

/// <summary>
/// Relays bullet/explosion/melee damage dealt to a downed human player over Fika's network
/// so downed players are NEVER immortal and can be cleanly finished off (by players anytime,
/// or by AI bots after the 15-second grace period expires).
/// </summary>
public struct DownedDamagePacket : INetSerializable
{
    public int TargetNetId;
    public float Damage;
    public byte BodyPart;
    public int DamageType;
    public bool FromAi;

    public readonly void Serialize(NetDataWriter writer)
    {
        writer.Put(TargetNetId);
        writer.Put(Damage);
        writer.Put(BodyPart);
        writer.Put(DamageType);
        writer.Put(FromAi);
    }

    public void Deserialize(NetDataReader reader)
    {
        TargetNetId = reader.GetInt();
        Damage = reader.GetFloat();
        BodyPart = reader.GetByte();
        DamageType = reader.GetInt();
        FromAi = reader.GetBool();
    }
}
