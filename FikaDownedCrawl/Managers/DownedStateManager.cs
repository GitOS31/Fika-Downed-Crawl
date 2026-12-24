using System.Collections.Concurrent;
using EFT;
using Fika.Core.Main.Components;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using Fika.Core.Modding;
using Fika.Core.Modding.Events;
using Fika.Core.Networking;
using Fika.Core.Networking.LiteNetLib;
using FikaDownedCrawl.Networking;
using UnityEngine;

namespace FikaDownedCrawl.Managers;

public sealed class DownedRecord
{
    public string ProfileId;
    public int NetId;
    public float DownedAt;
    public float GraceUntil;
    public bool GraceExpiredApplied;
}

public static class DownedStateManager
{
    private static readonly ConcurrentDictionary<string, DownedRecord> DownedByProfileId = new();
    private static DownedCrawlController _controller;

    public static void Initialize()
    {
        FikaEventDispatcher.SubscribeEvent<FikaNetworkManagerCreatedEvent>(OnNetworkManagerCreated);
        FikaEventDispatcher.SubscribeEvent<FikaNetworkManagerDestroyedEvent>(OnNetworkManagerDestroyed);
        FikaEventDispatcher.SubscribeEvent<GameWorldStartedEvent>(OnGameWorldStarted);
        FikaEventDispatcher.SubscribeEvent<FikaGameEndedEvent>(OnGameEnded);
    }

    public static void Shutdown()
    {
        FikaEventDispatcher.UnsubscribeEvent<FikaNetworkManagerCreatedEvent>(OnNetworkManagerCreated);
        FikaEventDispatcher.UnsubscribeEvent<FikaNetworkManagerDestroyedEvent>(OnNetworkManagerDestroyed);
        FikaEventDispatcher.UnsubscribeEvent<GameWorldStartedEvent>(OnGameWorldStarted);
        FikaEventDispatcher.UnsubscribeEvent<FikaGameEndedEvent>(OnGameEnded);
        ClearAll();
    }

    public static void ClearAll()
    {
        DownedByProfileId.Clear();
    }

    private static void OnNetworkManagerCreated(FikaNetworkManagerCreatedEvent e)
    {
        if (e?.Manager == null)
        {
            return;
        }

        // Register custom packet on BOTH server and client (Fika modding rule #4)
        if (FikaBackendUtils.IsServer)
        {
            e.Manager.RegisterPacket<DownedGraceSyncPacket, NetPeer>(OnGracePacketServer);
        }
        else
        {
            e.Manager.RegisterPacket<DownedGraceSyncPacket>(OnGracePacketClient);
        }
    }

    private static void OnNetworkManagerDestroyed(FikaNetworkManagerDestroyedEvent e)
    {
        ClearAll();
    }

    private static void OnGameEnded(FikaGameEndedEvent e)
    {
        // Also reset on FikaGameEndedEvent for map-to-map transit safety
        ClearAll();
    }

    private static void OnGameWorldStarted(GameWorldStartedEvent e)
    {
        ClearAll();
        if (e?.GameWorld == null)
        {
            return;
        }

        if (_controller == null)
        {
            _controller = e.GameWorld.gameObject.AddComponent<DownedCrawlController>();
        }
    }

    public static void SetPlayerDowned(FikaPlayer player, bool downed, bool broadcastNetwork)
    {
        if (player == null || player.IsAI || string.IsNullOrEmpty(player.ProfileId))
        {
            return;
        }

        float graceSec = Mathf.Max(0f, ModConfig.AiGracePeriodSeconds.Value);
        ApplyDownedStateInternal(player.ProfileId, player.NetId, downed, graceSec);

        if (broadcastNetwork)
        {
            SendGraceSyncPacket(player.NetId, downed, graceSec);
        }
    }

    private static void ApplyDownedStateInternal(string profileId, int netId, bool downed, float graceSeconds)
    {
        if (downed)
        {
            float now = Time.time;
            DownedByProfileId[profileId] = new DownedRecord
            {
                ProfileId = profileId,
                NetId = netId,
                DownedAt = now,
                GraceUntil = now + graceSeconds,
                GraceExpiredApplied = false,
            };

            Plugin.LogSource?.LogInfo(
                $"[FikaDownedCrawl] Player {profileId} (NetId={netId}) DOWNED. AI grace period: {graceSeconds:F1}s."
            );
        }
        else
        {
            DownedByProfileId.TryRemove(profileId, out _);
        }
    }

    private static void SendGraceSyncPacket(int playerNetId, bool isDowned, float graceSeconds)
    {
        var netManager = FikaGlobals.NetworkManager;
        if (netManager == null)
        {
            return;
        }

        var packet = new DownedGraceSyncPacket
        {
            PlayerNetId = playerNetId,
            IsDowned = isDowned,
            GraceSeconds = graceSeconds,
        };

        // broadcast: true -> FikaServer automatically relays to all other clients and invokes local callback
        netManager.SendData(ref packet, DeliveryMethod.ReliableOrdered, broadcast: true);
    }

    private static void OnGracePacketServer(DownedGraceSyncPacket packet, NetPeer senderPeer)
    {
        // Never re-send here because sender used broadcast: true (Fika modding rule #5)
        HandleGracePacket(packet);
    }

    private static void OnGracePacketClient(DownedGraceSyncPacket packet)
    {
        HandleGracePacket(packet);
    }

    private static void HandleGracePacket(DownedGraceSyncPacket packet)
    {
        if (!CoopHandler.TryGetCoopHandler(out var coop) || coop == null)
        {
            return;
        }

        if (coop.Players != null && coop.Players.TryGetValue(packet.PlayerNetId, out var fikaPlayer) && fikaPlayer != null)
        {
            if (!fikaPlayer.IsAI && !string.IsNullOrEmpty(fikaPlayer.ProfileId))
            {
                ApplyDownedStateInternal(fikaPlayer.ProfileId, packet.PlayerNetId, packet.IsDowned, packet.GraceSeconds);
            }
        }
    }

    public static bool IsUnderAiGracePeriod(IPlayer person)
    {
        if (!ModConfig.Enabled.Value || person == null || person.IsAI)
        {
            return false;
        }

        var profileId = person.ProfileId;
        if (string.IsNullOrEmpty(profileId))
        {
            return false;
        }

        if (!DownedByProfileId.TryGetValue(profileId, out var record))
        {
            return false;
        }

        return Time.time < record.GraceUntil;
    }

    public static bool IsGraceExpiredFor(string profileId)
    {
        if (string.IsNullOrEmpty(profileId))
        {
            return true;
        }

        if (!DownedByProfileId.TryGetValue(profileId, out var record))
        {
            return true;
        }

        return Time.time >= record.GraceUntil;
    }

    public static bool TryGetRecord(string profileId, out DownedRecord record)
    {
        if (string.IsNullOrEmpty(profileId))
        {
            record = null;
            return false;
        }

        return DownedByProfileId.TryGetValue(profileId, out record);
    }

    public static IEnumerable<DownedRecord> GetAllDownedRecords() => DownedByProfileId.Values;

    public static bool IsLocalPlayerDowned()
    {
        if (FikaBackendUtils.IsHeadless)
        {
            return false;
        }

        if (CoopHandler.TryGetCoopHandler(out var coop) && coop?.MyPlayer != null)
        {
            return coop.MyPlayer.Downed;
        }

        return false;
    }

    public static FikaPlayer GetLocalPlayer()
    {
        if (FikaBackendUtils.IsHeadless)
        {
            return null;
        }

        if (CoopHandler.TryGetCoopHandler(out var coop))
        {
            return coop?.MyPlayer;
        }

        return null;
    }

    public static bool IsHumanPlayer(Player player)
    {
        return player != null && !player.IsAI;
    }
}
