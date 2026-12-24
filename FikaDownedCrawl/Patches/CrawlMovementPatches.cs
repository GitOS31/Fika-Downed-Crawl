using System.Reflection;
using EFT;
using EFT.CameraControl;
using Fika.Core.Main.Components;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using FikaDownedCrawl.Managers;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace FikaDownedCrawl.Patches;

/// <summary>
/// Enables very slow prone crawling (with Tarkov's native prone crawl animation) while downed,
/// locks out standing/jumping/sprinting/shooting, and replaces Fika's static corpse ragdoll
/// on ObservedPlayer with a live prone-crawling teammate + moving ReviveInteractable zone.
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
                // Unfreeze WASD & character controller while staying locked in prone crawl
                if (scc != null)
                {
                    scc.IsMoveIgnored = false;
                }

                if (mc != null)
                {
                    mc.IsAxesIgnored = false;
                    mc.IsInPronePose = true;
                    mc.UpdateSpeedLimit();
                }

                // Clear pitch-black DeathFade so player can see where they are crawling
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
                // Revived! Restore full speed & damage handling
                if (mc != null)
                {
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
    /// Clamp movement speed to a very slow crawl speed while downed.
    /// </summary>
    public sealed class ClampDownedCrawlSpeedPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(typeof(MovementContext), nameof(MovementContext.ClampSpeed));

        [PatchPostfix]
        public static void Postfix(MovementContext __instance, ref float __result)
        {
            if (!ModConfig.Enabled.Value || !ModConfig.AllowDownedCrawl.Value)
            {
                return;
            }

            var myPlayer = DownedStateManager.GetLocalPlayer();
            if (myPlayer != null && myPlayer.Downed && myPlayer.MovementContext == __instance)
            {
                __result = Mathf.Min(__result, ModConfig.DownedCrawlSpeed.Value);
            }
        }
    }

    /// <summary>
    /// Block jumping while downed.
    /// </summary>
    public sealed class BlockJumpWhileDownedPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(typeof(MovementContext), nameof(MovementContext.OnJump));

        [PatchPrefix]
        public static bool Prefix(MovementContext __instance)
        {
            if (!ModConfig.Enabled.Value)
            {
                return true;
            }

            var myPlayer = DownedStateManager.GetLocalPlayer();
            return myPlayer == null || !myPlayer.Downed || myPlayer.MovementContext != __instance;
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
    /// Replaces Fika's static corpse-ragdoll ReviveInteractable.Init with a live crawling setup:
    /// keeps ObservedPlayer & its Animator enabled so teammates see the player crawling in prone,
    /// and attaches an interactive sphere collider to the crawling torso so teammates can press [F] -> Revive.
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

            // Keep ObservedPlayer & its prone-crawl animator alive and moving!
            observed.enabled = true;
            if (observed.BodyAnimatorCommon != null)
            {
                observed.BodyAnimatorCommon.enabled = true;
            }

            // Attach an interactive collider to the crawling body so GamePlayerOwner's raycast finds ReviveInteractable
            var pelvis = observed.PlayerBones?.Pelvis?.Original ?? observed.Transform?.Original ?? observed.transform;
            var existing = pelvis?.Find(ReviveZoneObjectName) ?? observed.transform.Find(ReviveZoneObjectName);
            if (existing != null)
            {
                UnityEngine.Object.Destroy(existing.gameObject);
            }

            var zoneGo = new GameObject(ReviveZoneObjectName);
            zoneGo.transform.SetParent(pelvis, false);
            zoneGo.transform.localPosition = new Vector3(0f, 0.25f, 0f);

            int interactiveLayer = LayerMask.NameToLayer("Interactive");
            if (interactiveLayer < 0)
            {
                interactiveLayer = 22; // Standard EFT Interactive layer fallback
            }

            zoneGo.layer = interactiveLayer;

            var collider = zoneGo.AddComponent<SphereCollider>();
            collider.radius = 0.85f;
            collider.isTrigger = false;

            // Keep Fika's wounded agony sound loop active while downed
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
                var pelvis = observed.PlayerBones?.Pelvis?.Original ?? observed.Transform?.Original ?? observed.transform;
                var zone = pelvis?.Find(ReviveZoneObjectName) ?? observed.transform.Find(ReviveZoneObjectName);
                if (zone != null)
                {
                    UnityEngine.Object.Destroy(zone.gameObject);
                }

                observed.enabled = true;
            }

            return false;
        }
    }
}
