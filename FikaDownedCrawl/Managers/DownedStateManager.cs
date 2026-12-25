using System.Collections.Concurrent;
using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.CameraControl;
using Fika.Core.Main.ClientClasses;
using Fika.Core.Main.Components;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using Fika.Core.Modding;
using Fika.Core.Modding.Events;
using Fika.Core.Networking;
using Fika.Core.Networking.LiteNetLib;
using FikaDownedCrawl.Networking;
using HarmonyLib;
using UnityEngine;

namespace FikaDownedCrawl.Managers;

public sealed class DownedRecord
{
    public string ProfileId;
    public int NetId;
    public float DownedAt;
    public float GraceUntil;
    public float BleedoutTotal;
    public float BleedoutRemaining;
    public float DownedHp;
    public float DownedMaxHp;
    public float LastHitFlashTime;
    public bool GraceExpiredApplied;
    public bool IsFinishing;
}

public static class DownedStateManager
{
    private static readonly ConcurrentDictionary<string, DownedRecord> DownedByProfileId = new();
    private static readonly ConcurrentDictionary<string, float> EnteringDownedUntil = new();
    private static readonly FieldInfo BledOutField = AccessTools.Field(typeof(ClientHealthController), "_bledOut");
    private static readonly MethodInfo DownedSetter = AccessTools.PropertySetter(typeof(ClientHealthController), nameof(ClientHealthController.Downed));
    private static readonly MethodInfo PlayerDownedSetter = AccessTools.PropertySetter(typeof(FikaPlayer), nameof(FikaPlayer.Downed));
    private static readonly FieldInfo BleedoutComponentField = AccessTools.Field(typeof(FikaPlayer), "_bleedout");
    private static readonly Type BleedoutType = AccessTools.TypeByName("Fika.Core.Main.Components.Bleedout");
    private static readonly MethodInfo BleedoutHideUiMethod = AccessTools.Method(BleedoutType, "HideUI");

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
        EnteringDownedUntil.Clear();
        WoundedPoseAnimator.ClearAll();
    }

    public static void MarkEnteringDowned(string profileId)
    {
        if (!string.IsNullOrEmpty(profileId))
        {
            EnteringDownedUntil[profileId] = Time.time + 2.5f;
        }
    }

    public static void ClearEnteringDowned(string profileId)
    {
        if (!string.IsNullOrEmpty(profileId))
        {
            EnteringDownedUntil.TryRemove(profileId, out _);
        }
    }

    public static bool IsDownedOrEntering(string profileId)
    {
        if (string.IsNullOrEmpty(profileId))
        {
            return false;
        }

        if (DownedByProfileId.TryGetValue(profileId, out var rec) && !rec.IsFinishing)
        {
            return true;
        }

        return EnteringDownedUntil.TryGetValue(profileId, out float until) && Time.time < until;
    }

    public static bool IsFinishing(string profileId)
    {
        return !string.IsNullOrEmpty(profileId)
            && DownedByProfileId.TryGetValue(profileId, out var rec)
            && rec.IsFinishing;
    }

    /// <summary>
    /// Host-side safety guarantee: ensures a revived (or post-grace) human player is NOT stuck in
    /// BotSpawner._deletedPlayers and IS registered in BotSpawner._allPlayers / BotsController so AI bots
    /// immediately detect and engage them again.
    /// </summary>
    public static void EnsurePlayerVisibleToBots(FikaPlayer player)
    {
        if (!FikaBackendUtils.IsServer || player == null || player.IsAI || string.IsNullOrEmpty(player.ProfileId))
        {
            return;
        }

        try
        {
            var botGame = Singleton<IBotGame>.Instance;
            var bc = botGame?.BotsController;
            var spawner = bc?.BotSpawner;
            if (bc == null || spawner == null)
            {
                return;
            }

            string pid = player.ProfileId;
            bool wasDeleted = spawner._deletedPlayers != null && spawner._deletedPlayers.Remove(pid);

            bool inAllPlayers = false;
            if (spawner._allPlayers != null)
            {
                for (int i = 0; i < spawner._allPlayers.Count; i++)
                {
                    var p = spawner._allPlayers[i];
                    if (p != null && p.ProfileId == pid)
                    {
                        inAllPlayers = true;
                        break;
                    }
                }
            }

            if (wasDeleted || !inAllPlayers)
            {
                spawner._addedPlayers?.Remove(pid);
                spawner.AddPlayer(player);
                bc.AddActivePLayer(player);
                Plugin.LogSource?.LogInfo(
                    $"[FikaDownedCrawl] Re-registered player {player.Profile?.Nickname ?? pid} with BotSpawner/BotsController (wasDeleted={wasDeleted}, inAllPlayers={inAllPlayers})."
                );
            }
        }
        catch (Exception ex)
        {
            Plugin.LogSource?.LogWarning($"[FikaDownedCrawl] EnsurePlayerVisibleToBots warning: {ex.Message}");
        }
    }

    private static void OnNetworkManagerCreated(FikaNetworkManagerCreatedEvent e)
    {
        if (e?.Manager == null)
        {
            return;
        }

        // Register BOTH custom packets on BOTH server and client (Fika modding rule #4)
        if (FikaBackendUtils.IsServer)
        {
            e.Manager.RegisterPacket<DownedGraceSyncPacket, NetPeer>(OnGracePacketServer);
            e.Manager.RegisterPacket<DownedDamagePacket, NetPeer>(OnDownedDamagePacketServer);
        }
        else
        {
            e.Manager.RegisterPacket<DownedGraceSyncPacket>(OnGracePacketClient);
            e.Manager.RegisterPacket<DownedDamagePacket>(OnDownedDamagePacketClient);
        }
    }

    private static void OnNetworkManagerDestroyed(FikaNetworkManagerDestroyedEvent e)
    {
        ClearAll();
    }

    private static void OnGameEnded(FikaGameEndedEvent e)
    {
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
            float maxHp = Mathf.Max(20f, ModConfig.DownedMaxHealth.Value);
            float bleedout = Mathf.Max(10f, ModConfig.BleedoutDurationSeconds.Value);

            DownedByProfileId[profileId] = new DownedRecord
            {
                ProfileId = profileId,
                NetId = netId,
                DownedAt = now,
                GraceUntil = now + graceSeconds,
                BleedoutTotal = bleedout,
                BleedoutRemaining = bleedout,
                DownedHp = maxHp,
                DownedMaxHp = maxHp,
                LastHitFlashTime = -999f,
                GraceExpiredApplied = false,
                IsFinishing = false,
            };

            Plugin.LogSource?.LogInfo(
                $"[FikaDownedCrawl] Player {profileId} (NetId={netId}) DOWNED. DownedHP={maxHp:F0}, Bleedout={bleedout:F0}s, AI Grace={graceSeconds:F1}s."
            );
        }
        else
        {
            DownedByProfileId.TryRemove(profileId, out _);
            EnteringDownedUntil.TryRemove(profileId, out _);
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

        // broadcast: true -> FikaServer automatically relays to all other clients (Fika rule #5)
        netManager.SendData(ref packet, DeliveryMethod.ReliableOrdered, broadcast: true);
    }

    public static void SendDownedDamagePacket(int targetNetId, float damage, EBodyPart bodyPart, EDamageType damageType, bool fromAi)
    {
        var netManager = FikaGlobals.NetworkManager;
        if (netManager == null)
        {
            return;
        }

        var packet = new DownedDamagePacket
        {
            TargetNetId = targetNetId,
            Damage = damage,
            BodyPart = (byte)bodyPart,
            DamageType = (int)damageType,
            FromAi = fromAi,
        };

        netManager.SendData(ref packet, DeliveryMethod.ReliableOrdered, broadcast: true);
    }

    private static void OnGracePacketServer(DownedGraceSyncPacket packet, NetPeer senderPeer)
    {
        HandleGracePacket(packet);
    }

    private static void OnGracePacketClient(DownedGraceSyncPacket packet)
    {
        HandleGracePacket(packet);
    }

    private static void HandleGracePacket(DownedGraceSyncPacket packet)
    {
        if (!CoopHandler.TryGetCoopHandler(out var coop) || coop?.Players == null)
        {
            return;
        }

        if (coop.Players.TryGetValue(packet.PlayerNetId, out var fikaPlayer) && fikaPlayer != null)
        {
            if (!fikaPlayer.IsAI && !string.IsNullOrEmpty(fikaPlayer.ProfileId))
            {
                ApplyDownedStateInternal(fikaPlayer.ProfileId, packet.PlayerNetId, packet.IsDowned, packet.GraceSeconds);
            }
        }
    }

    private static void OnDownedDamagePacketServer(DownedDamagePacket packet, NetPeer senderPeer)
    {
        HandleDownedDamagePacket(packet);
    }

    private static void OnDownedDamagePacketClient(DownedDamagePacket packet)
    {
        HandleDownedDamagePacket(packet);
    }

    private static void HandleDownedDamagePacket(DownedDamagePacket packet)
    {
        var myPlayer = GetLocalPlayer();
        if (myPlayer == null || !myPlayer.Downed || myPlayer.NetId != packet.TargetNetId)
        {
            return;
        }

        ApplyDownedDamageToLocal(
            myPlayer,
            packet.Damage,
            (EBodyPart)packet.BodyPart,
            (EDamageType)packet.DamageType,
            packet.FromAi
        );
    }

    /// <summary>
    /// Applies real damage to the local downed player's DBNO HP pool and kills them cleanly at 0 HP.
    /// AI damage is blocked ONLY during the 15s AI grace period; human/player shots and explosions always count.
    /// </summary>
    public static void ApplyDownedDamageToLocal(FikaPlayer player, float rawDamage, EBodyPart bodyPart, EDamageType damageType, bool fromAi)
    {
        if (player == null || !player.IsYourPlayer || !player.Downed)
        {
            return;
        }

        if (!TryGetRecord(player.ProfileId, out var record) || record.IsFinishing)
        {
            return;
        }

        if (fromAi && Time.time < record.GraceUntil)
        {
            return;
        }

        float effectiveDamage = Mathf.Max(5f, rawDamage);
        if (bodyPart == EBodyPart.Head && ModConfig.DownedHeadshotInstantFinish.Value)
        {
            effectiveDamage = record.DownedMaxHp + 999f;
        }

        record.DownedHp = Mathf.Max(0f, record.DownedHp - effectiveDamage);
        record.LastHitFlashTime = Time.time;

        try
        {
            player.Speaker?.Play(EPhraseTrigger.OnBeingHurt, player.HealthStatus, true, null, (ETagFilter)0);
        }
        catch
        {
            // Ignore audio errors
        }

        Plugin.LogSource?.LogInfo(
            $"[FikaDownedCrawl] Local downed player took {effectiveDamage:F1} dmg ({bodyPart}, {damageType}, fromAI={fromAi}). DownedHP={record.DownedHp:F1}/{record.DownedMaxHp:F0}"
        );

        if (record.DownedHp <= 0.01f)
        {
            ForceKillDownedPlayer(player, damageType);
        }
    }

    /// <summary>
    /// Cleanly transitions a downed local player into true EFT/Fika death (death screen, ragdoll corpse, network DeathPacket).
    /// </summary>
    public static void ForceKillDownedPlayer(FikaPlayer player, EDamageType damageType)
    {
        if (player == null || !player.IsYourPlayer)
        {
            return;
        }

        if (TryGetRecord(player.ProfileId, out var record))
        {
            if (record.IsFinishing)
            {
                return;
            }

            record.IsFinishing = true;
            record.DownedHp = 0f;
        }

        try
        {
            var chc = player.ActiveHealthController?.TryCast<ClientHealthController>();
            var bleedout = BleedoutComponentField?.GetValue(player) as MonoBehaviour;
            if (bleedout != null)
            {
                BleedoutHideUiMethod?.Invoke(bleedout, null);
                UnityEngine.Object.Destroy(bleedout);
            }

            // Restore movement limit & clear downed tracking before triggering lethal kill
            player.MovementContext?.RemoveStateSpeedLimit(Player.ESpeedLimit.HealthCondition);
            WoundedPoseAnimator.ResetPlayer(player);
            ClearEnteringDowned(player.ProfileId);
            SetPlayerDowned(player, false, broadcastNetwork: true);

            // Reset DeathFade / camera tilt cleanly
            var emptyFx = CameraManager.Instance?.EffectsController?.TryCast<EmptyEffectController>();
            emptyFx?.DeathFade?.DisableEffect();

            if (chc != null)
            {
                // Setting _bledOut = true forces CanBeDowned -> false, and IsAlive = true lets ActiveHealthController.Kill execute!
                BledOutField?.SetValue(chc, true);
                DownedSetter?.Invoke(chc, [false]);
                PlayerDownedSetter?.Invoke(player, [false]);
                chc.SetDamageCoeff(1f);
                chc.UnpauseAllEffects();
                chc.IsAlive = true;

                var finalType = damageType == EDamageType.Undefined ? EDamageType.Bullet : damageType;
                Plugin.LogSource?.LogInfo($"[FikaDownedCrawl] Executing final kill on downed player ({finalType}).");
                chc.Kill(finalType);
            }
            else if (player.ActiveHealthController != null)
            {
                PlayerDownedSetter?.Invoke(player, [false]);
                player.ActiveHealthController.SetDamageCoeff(1f);
                player.ActiveHealthController.IsAlive = true;
                player.ActiveHealthController.Kill(damageType == EDamageType.Undefined ? EDamageType.Bullet : damageType);
            }
        }
        catch (Exception ex)
        {
            Plugin.LogSource?.LogError($"[FikaDownedCrawl] ForceKillDownedPlayer error: {ex}");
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
}
