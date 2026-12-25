using System.Reflection;
using EFT;
using EFT.CameraControl;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using FikaDownedCrawl.Managers;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace FikaDownedCrawl.Patches;

/// <summary>
/// Enables slow wounded scoot movement while downed, locks out standing/sprinting,
/// keeps local & remote players' HealthController.IsAlive = true while downed (with SetDamageCoeff(0f))
/// so WASD movement, Fika sync, ObservedPlayer.LateUpdate, and Host AI BotSpawner NEVER break,
/// applies Blender Warzone wounded poses right after Player.LateUpdate & ObservedPlayer.LateUpdate,
/// and attaches an interactive revive sphere collider so teammates can press [F] -> Revive.
/// </summary>
public static class CrawlMovementPatches
{
    private const string ReviveZoneObjectName = "FikaDownedCrawl_ReviveZone";

    public sealed class FikaPlayerToggleDownedPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(typeof(FikaPlayer), nameof(FikaPlayer.ToggleDowned));

        [PatchPostfix]
        public static void Postfix(FikaPlayer __instance, bool downed)
        {
            if (!ModConfig.Enabled.Value || __instance == null || __instance.IsAI)
            {
                return;
            }

            DownedStateManager.SetPlayerDowned(__instance, downed, broadcastNetwork: __instance.IsYourPlayer);

            if (!downed && FikaBackendUtils.IsServer)
            {
                DownedStateManager.EnsurePlayerVisibleToBots(__instance);
            }

            if (!__instance.IsYourPlayer || FikaBackendUtils.IsHeadless)
            {
                return;
            }

            var mc = __instance.MovementContext;
            var scc = __instance.CharacterController?.TryCast<SimpleCharacterController>();
            var ahc = __instance.ActiveHealthController;

            if (downed)
            {
                // CRITICAL FIX for BOTH movement & post-revive bot visibility:
                // Keep IsAlive = true while SetDamageCoeff(0f) protects EFT HP (real DBNO damage goes through
                // DownedHp -> ForceKillDownedPlayer). This keeps EFT's PlayerOwner input, Fika state sync,
                // and Host BotSpawner alive while CoopHandler.AreAllHumanPlayersDead() still checks player.Downed!
                if (ahc != null)
                {
                    ahc.SetDamageCoeff(0f);
                    ahc.IsAlive = true;
                }

                if (ModConfig.AllowDownedCrawl.Value)
                {
                    if (scc != null)
                    {
                        scc.IsMoveIgnored = false;
                    }

                    if (mc != null)
                    {
                        mc.IsAxesIgnored = false;
                        mc.IsInPronePose = true;
                        mc.RemoveStateSpeedLimit(Player.ESpeedLimit.HealthCondition);
                        mc.SetCharacterMovementSpeed(0.35f, true);
                        mc.UpdateSpeedLimit();
                    }
                }

                if (ModConfig.KeepClearVisionWhileCrawling.Value)
                {
                    var emptyFx = CameraManager.Instance?.EffectsController?.TryCast<EmptyEffectController>();
                    var deathFade = emptyFx?.DeathFade;
                    if (deathFade != null)
                    {
                        deathFade.DisableEffect();
                        deathFade._fadeValue = 0f;
                        deathFade._closeEyesValue = 0f;
                        deathFade.IsEnabled = false;
                    }

                    emptyFx?._fastBlur?.Reset();
                }
            }
            else
            {
                WoundedPoseAnimator.ResetPlayer(__instance);

                if (scc != null)
                {
                    scc.IsMoveIgnored = false;
                }

                if (mc != null)
                {
                    mc.IsAxesIgnored = false;
                    mc.RemoveStateSpeedLimit(Player.ESpeedLimit.HealthCondition);
                    mc.SetCharacterMovementSpeed(1f, true);
                    mc.UpdateSpeedLimit();
                }

                if (ahc != null)
                {
                    ahc.SetDamageCoeff(1f);
                    ahc.IsAlive = true;
                }
            }
        }
    }

    public sealed class ObservedPlayerToggleDownedPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(typeof(ObservedPlayer), nameof(ObservedPlayer.ToggleDowned));

        [PatchPostfix]
        public static void Postfix(ObservedPlayer __instance, bool downed)
        {
            if (!ModConfig.Enabled.Value || __instance == null || __instance.IsAI)
            {
                return;
            }

            DownedStateManager.SetPlayerDowned(__instance, downed, broadcastNetwork: false);

            // CRITICAL FIX for BOTH remote animation & permanent bot invisibility:
            // ObservedPlayer.ToggleDowned(true) sets NetworkHealthController.IsAlive = false, which:
            //   1) Makes ObservedPlayer.LateUpdate() return early (freezing the skeleton!)
            //   2) Makes Host AI bots strip the remote player from BotsGroup / BotSpawner!
            // Keeping NetworkHealthController.IsAlive = true fixes both, while AiGracePeriodPatches
            // cleanly enforces the 15s NPC grace period!
            if (__instance.NetworkHealthController != null)
            {
                __instance.NetworkHealthController.IsAlive = true;
            }

            if (!downed)
            {
                WoundedPoseAnimator.ResetPlayer(__instance);
                if (FikaBackendUtils.IsServer)
                {
                    DownedStateManager.EnsurePlayerVisibleToBots(__instance);
                }
            }
        }
    }

    /// <summary>
    /// Applies Blender Warzone DBNO geometric skeleton pose IMMEDIATELY AFTER EFT's Player.LateUpdate
    /// (VisualPass, ProceduralWeaponAnimation, IK) finishes for the local FikaPlayer.
    /// </summary>
    public sealed class PlayerLateUpdateWoundedPosePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(typeof(Player), nameof(Player.LateUpdate));

        [PatchPostfix]
        public static void Postfix(Player __instance)
        {
            if (!ModConfig.Enabled.Value || FikaBackendUtils.IsHeadless || __instance == null || __instance.IsAI)
            {
                return;
            }

            if (__instance is FikaPlayer fp && __instance is not ObservedPlayer)
            {
                WoundedPoseAnimator.ApplyAfterPlayerLateUpdate(fp);
            }
        }
    }

    /// <summary>
    /// Applies Blender Warzone DBNO geometric skeleton pose IMMEDIATELY AFTER ObservedPlayer.LateUpdate
    /// (ObservedVisualPass, FBBIK) finishes for remote coop teammates.
    /// (ObservedPlayer overrides LateUpdate without calling base.LateUpdate!)
    /// </summary>
    public sealed class ObservedPlayerLateUpdateWoundedPosePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(typeof(ObservedPlayer), nameof(ObservedPlayer.LateUpdate));

        [PatchPostfix]
        public static void Postfix(ObservedPlayer __instance)
        {
            if (!ModConfig.Enabled.Value || FikaBackendUtils.IsHeadless || __instance == null || __instance.IsAI)
            {
                return;
            }

            WoundedPoseAnimator.ApplyAfterPlayerLateUpdate(__instance);
        }
    }

    /// <summary>
    /// Prevent standing up or crouching out of prone while downed.
    /// </summary>
    public sealed class LockPronePoseWhileDownedPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.PropertySetter(typeof(MovementContext), nameof(MovementContext.IsInPronePose));

        [PatchPrefix]
        public static bool Prefix(MovementContext __instance, ref bool value)
        {
            if (!ModConfig.Enabled.Value || !ModConfig.AllowDownedCrawl.Value)
            {
                return true;
            }

            var myPlayer = DownedStateManager.GetLocalPlayer();
            if (myPlayer != null && myPlayer.Downed && myPlayer.MovementContext == __instance && !value)
            {
                value = true;
                return false;
            }

            return true;
        }
    }

    /// <summary>
    /// Block sprinting while downed.
    /// </summary>
    public sealed class BlockSprintWhileDownedPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(typeof(Player), nameof(Player.EnableSprint));

        [PatchPrefix]
        public static bool Prefix(Player __instance, bool enable)
        {
            if (!ModConfig.Enabled.Value || !enable)
            {
                return true;
            }

            var myPlayer = DownedStateManager.GetLocalPlayer();
            return myPlayer == null || !myPlayer.Downed || __instance != myPlayer;
        }
    }

    /// <summary>
    /// Replaces Fika's static ragdoll ReviveInteractable.Init with a live crawling setup:
    /// keeps ObservedPlayer & its Animator alive so teammates see the Warzone wounded scoot,
    /// and attaches a generous Interactive sphere collider to the torso so teammates can press [F] -> Revive.
    /// </summary>
    public sealed class LiveCrawlReviveInteractableInitPatch : ModulePatch
    {
        private static readonly Type ReviveType = AccessTools.TypeByName("Fika.Core.Main.Components.ReviveInteractable");
        private static readonly FieldInfo ObservedPlayerField = AccessTools.Field(ReviveType, "_observedPlayer");

        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(ReviveType, "Init");

        [PatchPrefix]
        public static bool Prefix(MonoBehaviour __instance)
        {
            if (!ModConfig.Enabled.Value || !ModConfig.AllowDownedCrawl.Value)
            {
                return true;
            }

            var observed = ObservedPlayerField?.GetValue(__instance) as ObservedPlayer;
            if (observed == null || FikaBackendUtils.IsHeadless)
            {
                return false;
            }

            observed.enabled = true;
            if (observed.BodyAnimatorCommon != null)
            {
                observed.BodyAnimatorCommon.enabled = true;
            }

            // Attach interactive collider to pelvis/torso (child of observed, so GetComponentInParent<IInteractive>() finds ReviveInteractable)
            var anchor = observed.PlayerBones?.Pelvis?.Original ?? observed.Transform?.Original ?? observed.transform;
            var existing = anchor?.Find(ReviveZoneObjectName) ?? observed.transform.Find(ReviveZoneObjectName);
            if (existing != null)
            {
                UnityEngine.Object.Destroy(existing.gameObject);
            }

            var zoneGo = new GameObject(ReviveZoneObjectName);
            zoneGo.transform.SetParent(anchor, false);
            zoneGo.transform.localPosition = new Vector3(0f, 0.25f, 0f);

            int interactiveLayer = LayerMask.NameToLayer("Interactive");
            if (interactiveLayer < 0)
            {
                interactiveLayer = 22;
            }

            zoneGo.layer = interactiveLayer;

            var collider = zoneGo.AddComponent<SphereCollider>();
            collider.radius = 0.95f;
            collider.isTrigger = false;

            __instance.InvokeRepeating("AgonySFX", 3f, 7f);
            return false;
        }
    }

    /// <summary>
    /// Cleans up our live-crawl revive zone without running ragdoll teardown code.
    /// </summary>
    public sealed class LiveCrawlReviveInteractableRemovePatch : ModulePatch
    {
        private static readonly Type ReviveType = AccessTools.TypeByName("Fika.Core.Main.Components.ReviveInteractable");
        private static readonly FieldInfo ObservedPlayerField = AccessTools.Field(ReviveType, "_observedPlayer");

        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(ReviveType, "RemoveRagdoll");

        [PatchPrefix]
        public static bool Prefix(MonoBehaviour __instance)
        {
            if (!ModConfig.Enabled.Value || !ModConfig.AllowDownedCrawl.Value)
            {
                return true;
            }

            __instance.CancelInvoke("AgonySFX");

            var observed = ObservedPlayerField?.GetValue(__instance) as ObservedPlayer;
            if (observed != null)
            {
                var anchor = observed.PlayerBones?.Pelvis?.Original ?? observed.Transform?.Original ?? observed.transform;
                var zone = anchor?.Find(ReviveZoneObjectName) ?? observed.transform.Find(ReviveZoneObjectName);
                if (zone != null)
                {
                    UnityEngine.Object.Destroy(zone.gameObject);
                }

                WoundedPoseAnimator.ResetPlayer(observed);
                observed.enabled = true;
            }

            return false;
        }
    }

    /// <summary>
    /// Ensures our live-crawl revive zone and wounded pose are cleaned up if a downed ObservedPlayer dies.
    /// </summary>
    public sealed class ObservedPlayerOnDeadCleanupPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(typeof(ObservedPlayer), nameof(ObservedPlayer.OnDead));

        [PatchPrefix]
        public static void Prefix(ObservedPlayer __instance)
        {
            if (__instance == null || __instance.IsAI)
            {
                return;
            }

            var anchor = __instance.PlayerBones?.Pelvis?.Original ?? __instance.Transform?.Original ?? __instance.transform;
            var zone = anchor?.Find(ReviveZoneObjectName) ?? __instance.transform.Find(ReviveZoneObjectName);
            if (zone != null)
            {
                UnityEngine.Object.Destroy(zone.gameObject);
            }

            WoundedPoseAnimator.ResetPlayer(__instance);
            DownedStateManager.ClearEnteringDowned(__instance.ProfileId);
            DownedStateManager.SetPlayerDowned(__instance, false, broadcastNetwork: false);
        }
    }
}
