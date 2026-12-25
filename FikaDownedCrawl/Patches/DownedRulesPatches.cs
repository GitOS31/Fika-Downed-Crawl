using System.Reflection;
using EFT;
using EFT.Ballistics;
using EFT.UI;
using Fika.Core.Main.ClientClasses;
using Fika.Core.Main.Players;
using FikaDownedCrawl.Managers;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace FikaDownedCrawl.Patches;

/// <summary>
/// Enforces DBNO rules, enables Fika's Revive interaction even when server ReviveConfig.Enabled is false,
/// and routes bullet/explosion/melee hits on downed players into real DBNO health so downed players can be finished off.
/// </summary>
public static class DownedRulesPatches
{
    private static readonly FieldInfo FikaPlayerField = AccessTools.Field(typeof(ClientHealthController), "_fikaPlayer");
    private static readonly FieldInfo BledOutField = AccessTools.Field(typeof(ClientHealthController), "_bledOut");
    private static readonly FieldInfo RevivesField = AccessTools.Field(typeof(ClientHealthController), "_revives");
    private static readonly MethodInfo CanBeRevivedMethod = AccessTools.Method(typeof(ClientHealthController), "CanBeRevivedByOtherPlayer");
    private static readonly MethodInfo CanBeDownedGetter = AccessTools.PropertyGetter(typeof(ClientHealthController), "CanBeDowned");
    private static readonly MethodInfo CheckInstantKillMethod = AccessTools.Method(typeof(ClientHealthController), "CheckIfDamageShouldInstantKill");
    private static readonly MethodInfo LatestDamageInfoGetter = AccessTools.PropertyGetter(typeof(FikaPlayer), "LatestDamageInfo");

    private static readonly Type ReviveType = AccessTools.TypeByName("Fika.Core.Main.Components.ReviveInteractable");
    private static readonly MethodInfo ReviveGetActionsMethod = AccessTools.Method(ReviveType, "GetActions", [typeof(GamePlayerOwner)]);

    private static float _lastLocalBulletShotTime = -999f;

    /// <summary>
    /// CRITICAL FIX: Fika only enables its own InteractionContextHelper_GetAvailableActions_Patch when the
    /// Fika server has ReviveConfig.Enabled = true. By hooking InteractionContextHelper.GetAvailableActions here,
    /// teammates ALWAYS get the "[F] Revive <Name>" interaction prompt without needing server config changes!
    /// </summary>
    public sealed class InteractionContextHelperReviveActionsPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(
                typeof(InteractionContextHelper),
                nameof(InteractionContextHelper.GetAvailableActions),
                [typeof(GamePlayerOwner), typeof(IInteractive)]
            );

        [PatchPrefix]
        public static bool Prefix(GamePlayerOwner owner, IInteractive interactive, ref AvailableInteractionState __result)
        {
            if (!ModConfig.Enabled.Value || interactive == null || ReviveType == null || ReviveGetActionsMethod == null)
            {
                return true;
            }

            object target = null;
            if (ReviveType.IsInstanceOfType(interactive))
            {
                target = interactive;
            }
            else if (interactive is Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase il2cppObj && il2cppObj.Pointer != IntPtr.Zero)
            {
                var pooled = Il2CppInterop.Runtime.Runtime.Il2CppObjectPool.Get<UnityEngine.Object>(il2cppObj.Pointer);
                if (pooled != null && ReviveType.IsInstanceOfType(pooled))
                {
                    target = pooled;
                }
            }

            if (target == null)
            {
                return true;
            }

            __result = ReviveGetActionsMethod.Invoke(target, [owner]) as AvailableInteractionState;
            return false;
        }
    }

    /// <summary>
    /// Mirrors Fika's DeadBodiesController_AddBody_Patch so downed players aren't added as dead corpses
    /// even when the Fika server has ReviveConfig.Enabled = false.
    /// </summary>
    public sealed class DeadBodiesControllerIgnoreDownedPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(typeof(DeadBodiesController), nameof(DeadBodiesController.AddBody), [typeof(IPlayer)]);

        [PatchPrefix]
        public static bool Prefix(IPlayer player)
        {
            if (!ModConfig.Enabled.Value)
            {
                return true;
            }

            if (player is FikaPlayer fp && fp.Downed)
            {
                return false;
            }

            return true;
        }
    }

    /// <summary>
    /// Guards ClientHealthController.Kill:
    /// 1. Because we keep ActiveHealthController.IsAlive = true while downed (so WASD movement & bots work cleanly),
    ///    block any stray re-entry into Kill() while already downed (unless ForceKillDownedPlayer set IsFinishing).
    /// 2. Right BEFORE ClientHealthController.Kill triggers NetworkSyncIsAlive to enter downed state,
    ///    mark the player as EnteringDowned so BotSpawner.DeletePlayer / BotsController.DestroyInfo ignore it!
    /// </summary>
    public sealed class ClientHealthControllerKillGuardPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(typeof(ClientHealthController), nameof(ClientHealthController.Kill), [typeof(EDamageType)]);

        [PatchPrefix]
        public static bool Prefix(ClientHealthController __instance)
        {
            if (!ModConfig.Enabled.Value || __instance == null)
            {
                return true;
            }

            var player = FikaPlayerField?.GetValue(__instance) as FikaPlayer;
            if (player == null || player.IsAI || !player.IsYourPlayer)
            {
                return true;
            }

            if (player.Downed)
            {
                // Already downed: only allow Kill() when ForceKillDownedPlayer explicitly finishes them
                return DownedStateManager.IsFinishing(player.ProfileId);
            }

            bool canBeDowned = CanBeDownedGetter != null && (bool)CanBeDownedGetter.Invoke(__instance, null);
            bool instantKill = CheckInstantKillMethod != null && (bool)CheckInstantKillMethod.Invoke(__instance, null);
            if (__instance.ReviveEnabled && canBeDowned && !instantKill)
            {
                DownedStateManager.MarkEnteringDowned(player.ProfileId);
            }

            return true;
        }
    }

    public sealed class ReviveEnabledPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.PropertyGetter(typeof(ClientHealthController), nameof(ClientHealthController.ReviveEnabled));

        [PatchPostfix]
        public static void Postfix(ref bool __result)
        {
            if (ModConfig.Enabled.Value)
            {
                __result = true;
            }
        }
    }

    public sealed class HeadshotOnlyInstantKillPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(typeof(ClientHealthController), "CheckIfDamageShouldInstantKill");

        [PatchPrefix]
        public static bool Prefix(ClientHealthController __instance, ref bool __result)
        {
            if (!ModConfig.Enabled.Value)
            {
                return true;
            }

            var player = FikaPlayerField?.GetValue(__instance) as FikaPlayer;
            if (player == null || player.IsAI)
            {
                return true;
            }

            // Headshot -> instant death
            if (ModConfig.HeadshotInstantKill.Value && player.LastDamagedBodyPart == EBodyPart.Head)
            {
                __result = true;
                return false;
            }

            // Optional grenade instant kill (default false: only headshots instant-kill)
            if (ModConfig.GrenadeInstantKill.Value && LatestDamageInfoGetter != null)
            {
                var dmgInfo = LatestDamageInfoGetter.Invoke(player, null);
                var dmgTypeProp = dmgInfo != null ? AccessTools.PropertyGetter(dmgInfo.GetType(), "DamageType") : null;
                if (dmgTypeProp != null)
                {
                    var dmgType = (EDamageType)dmgTypeProp.Invoke(dmgInfo, null);
                    if (dmgType == EDamageType.GrenadeFragment || dmgType == EDamageType.Explosion)
                    {
                        __result = true;
                        return false;
                    }
                }
            }

            __result = false;
            return false;
        }
    }

    public sealed class CanBeDownedPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.PropertyGetter(typeof(ClientHealthController), "CanBeDowned");

        [PatchPrefix]
        public static bool Prefix(ClientHealthController __instance, ref bool __result)
        {
            if (!ModConfig.Enabled.Value)
            {
                return true;
            }

            var player = FikaPlayerField?.GetValue(__instance) as FikaPlayer;
            if (player == null || player.IsAI)
            {
                __result = false;
                return false;
            }

            bool bledOut = BledOutField != null && (bool)BledOutField.GetValue(__instance);
            if (bledOut)
            {
                __result = false;
                return false;
            }

            int maxRevives = ModConfig.MaxRevivesPerRaid.Value;
            int revives = RevivesField != null ? (int)RevivesField.GetValue(__instance) : 0;
            if (maxRevives > 0 && revives >= maxRevives)
            {
                __result = false;
                return false;
            }

            bool hasTeammate = CanBeRevivedMethod != null && (bool)CanBeRevivedMethod.Invoke(__instance, null);
            __result = ModConfig.AllowSoloTesting.Value || hasTeammate;
            return false;
        }
    }

    public sealed class BleedoutTimePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.PropertyGetter(typeof(ClientHealthController), nameof(ClientHealthController.BleedoutTime));

        [PatchPostfix]
        public static void Postfix(ref float __result)
        {
            if (ModConfig.Enabled.Value)
            {
                __result = ModConfig.BleedoutDurationSeconds.Value;
            }
        }
    }

    public sealed class ReviveTimePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.PropertyGetter(ReviveType, "ReviveTime");

        [PatchPostfix]
        public static void Postfix(ref float __result)
        {
            if (ModConfig.Enabled.Value)
            {
                __result = ModConfig.ReviveDurationSeconds.Value;
            }
        }
    }

    /// <summary>
    /// CRITICAL FIX FOR IMMORTALITY (Remote shots & Host AI shots on downed teammates):
    /// Fika's ObservedPlayer.ApplyShot bails immediately when HealthController.IsAlive == false.
    /// When a downed ObservedPlayer is shot (by a player anytime, or by AI after the 15s grace period),
    /// play hit feedback and relay a DownedDamagePacket so they actually take DBNO HP damage and die!
    /// </summary>
    public sealed class ObservedPlayerApplyShotDownedPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(typeof(ObservedPlayer), nameof(ObservedPlayer.ApplyShot));

        [PatchPrefix]
        public static bool Prefix(
            ObservedPlayer __instance,
            DamageInfo damageInfo,
            EBodyPart bodyPartType,
            ref PlayerHitInfo __result)
        {
            if (!ModConfig.Enabled.Value || __instance == null || !__instance.Downed || __instance.IsAI)
            {
                return true;
            }

            var attacker = damageInfo.Player?.iPlayer;
            bool fromAi = attacker != null && attacker.IsAI;

            // AI bots cannot damage a downed player during the 15s grace period
            if (fromAi && DownedStateManager.IsUnderAiGracePeriod(__instance))
            {
                __result = null;
                return false;
            }

            try
            {
                __instance.ShotReactions(damageInfo, bodyPartType);
            }
            catch
            {
                // Ignore visual reaction errors
            }

            DownedStateManager.SendDownedDamagePacket(
                __instance.NetId,
                damageInfo.Damage,
                bodyPartType,
                damageInfo.DamageType,
                fromAi
            );

            __result = new PlayerHitInfo
            {
                PoV = __instance.PointOfView,
                Penetrated = damageInfo.Penetrated,
                Material = MaterialType.Body,
            };

            return false;
        }
    }

    /// <summary>
    /// CRITICAL FIX FOR IMMORTALITY (Local shots on the local downed player, e.g. Host AI shooting Host):
    /// Routes bullet hits into the Downed HP pool instead of being swallowed by IsAlive == false.
    /// </summary>
    public sealed class FikaPlayerApplyShotDownedPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(typeof(FikaPlayer), nameof(FikaPlayer.ApplyShot));

        [PatchPrefix]
        public static bool Prefix(
            FikaPlayer __instance,
            DamageInfo damageInfo,
            EBodyPart bodyPartType,
            ref PlayerHitInfo __result)
        {
            if (!ModConfig.Enabled.Value || __instance == null || !__instance.IsYourPlayer || !__instance.Downed || __instance.IsAI)
            {
                return true;
            }

            var attacker = damageInfo.Player?.iPlayer;
            bool fromAi = attacker != null && attacker.IsAI;

            if (fromAi && DownedStateManager.IsUnderAiGracePeriod(__instance))
            {
                __result = null;
                return false;
            }

            _lastLocalBulletShotTime = Time.time;
            DownedStateManager.ApplyDownedDamageToLocal(
                __instance,
                damageInfo.Damage,
                bodyPartType,
                damageInfo.DamageType,
                fromAi
            );

            __result = new PlayerHitInfo
            {
                PoV = __instance.PointOfView,
                Penetrated = damageInfo.Penetrated,
                Material = MaterialType.Body,
            };

            return false;
        }
    }

    /// <summary>
    /// Routes non-bullet damage (explosions, grenades, melee, fire, barbed wire) into the local downed player's DBNO HP pool.
    /// </summary>
    public sealed class FikaPlayerApplyDamageInfoDownedPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(typeof(FikaPlayer), nameof(FikaPlayer.ApplyDamageInfo));

        [PatchPrefix]
        public static bool Prefix(FikaPlayer __instance, DamageInfo damageInfo, EBodyPart bodyPartType)
        {
            if (!ModConfig.Enabled.Value || __instance == null || !__instance.IsYourPlayer || !__instance.Downed || __instance.IsAI)
            {
                return true;
            }

            // Avoid double-counting bullets already handled by FikaPlayerApplyShotDownedPatch in the same frame
            if ((damageInfo.DamageType == EDamageType.Bullet || damageInfo.DamageType == EDamageType.Sniper)
                && Time.time - _lastLocalBulletShotTime < 0.02f)
            {
                return false;
            }

            var attacker = damageInfo.Player?.iPlayer;
            bool fromAi = attacker != null && attacker.IsAI;

            if (fromAi && DownedStateManager.IsUnderAiGracePeriod(__instance))
            {
                return false;
            }

            DownedStateManager.ApplyDownedDamageToLocal(
                __instance,
                damageInfo.Damage,
                bodyPartType,
                damageInfo.DamageType,
                fromAi
            );

            return false;
        }
    }
}
