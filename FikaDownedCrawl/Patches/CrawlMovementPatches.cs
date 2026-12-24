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
/// Enables very slow wounded crawling while downed, locks out standing/sprinting,
/// keeps ObservedPlayer alive & animating (with Warzone wounded bone pose layered in LateUpdate),
/// and attaches an interactive revive sphere collider to the crawling torso so teammates can press [F] -> Revive.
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

            if (!__instance.IsYourPlayer || FikaBackendUtils.IsHeadless)
            {
                return;
            }

            var mc = __instance.MovementContext;
            var scc = __instance.CharacterController?.TryCast<SimpleCharacterController>();

            if (downed && ModConfig.AllowDownedCrawl.Value)
            {
                if (scc != null)
                {
                    scc.IsMoveIgnored = false;
                }

                if (mc != null)
                {
                    mc.IsAxesIgnored = false;
                    mc.IsInPronePose = true;
                    float crawlSpeed = ModConfig.DownedCrawlSpeed.Value;
                    mc.AddStateSpeedLimit(crawlSpeed, Player.ESpeedLimit.HealthCondition);
                    mc.SetCharacterMovementSpeed(crawlSpeed, true);
                    mc.UpdateSpeedLimit();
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
                }
            }
            else if (!downed)
            {
                WoundedPoseAnimator.ResetPlayer(__instance);

                if (mc != null)
                {
                    mc.RemoveStateSpeedLimit(Player.ESpeedLimit.HealthCondition);
                    mc.SetCharacterMovementSpeed(1f, true);
                    mc.UpdateSpeedLimit();
                }

                __instance.ActiveHealthController?.SetDamageCoeff(1f);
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

            if (!downed)
            {
                WoundedPoseAnimator.ResetPlayer(__instance);
            }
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
    /// keeps ObservedPlayer & its Animator alive so teammates see the Warzone wounded crawl,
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
            DownedStateManager.SetPlayerDowned(__instance, false, broadcastNetwork: false);
        }
    }
}
