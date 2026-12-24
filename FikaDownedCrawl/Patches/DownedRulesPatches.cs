using System.Reflection;
using EFT;
using Fika.Core.Main.ClientClasses;
using Fika.Core.Main.Players;
using FikaDownedCrawl.Managers;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace FikaDownedCrawl.Patches;

/// <summary>
/// Enforces user-configured DBNO rules on human Fika players (ClientHealthController only runs
/// on human players, so PvE AI bots are never downed):
/// - Always enabled when mod is enabled
/// - Instant kill ONLY on headshots (unless GrenadeInstantKill is also toggled on)
/// - Configurable max revives, revive duration, bleedout timer, and solo testing toggle
/// - Allows lethal execution after the 15s AI grace period expires
/// </summary>
public static class DownedRulesPatches
{
    private static readonly FieldInfo FikaPlayerField = AccessTools.Field(typeof(ClientHealthController), "_fikaPlayer");
    private static readonly FieldInfo BledOutField = AccessTools.Field(typeof(ClientHealthController), "_bledOut");
    private static readonly FieldInfo RevivesField = AccessTools.Field(typeof(ClientHealthController), "_revives");
    private static readonly MethodInfo CanBeRevivedMethod = AccessTools.Method(typeof(ClientHealthController), "CanBeRevivedByOtherPlayer");
    private static readonly MethodInfo DownedSetter = AccessTools.PropertySetter(typeof(ClientHealthController), nameof(ClientHealthController.Downed));
    private static readonly MethodInfo LatestDamageInfoGetter = AccessTools.PropertyGetter(typeof(FikaPlayer), "LatestDamageInfo");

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

            // Any non-headshot lethal damage enters downed state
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
        private static readonly Type ReviveType = AccessTools.TypeByName("Fika.Core.Main.Components.ReviveInteractable");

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
    /// If a downed player takes lethal damage AFTER the 15s AI grace period expires,
    /// allow the kill to finish them off cleanly instead of being stuck invincible.
    /// </summary>
    public sealed class AllowFinishKillAfterGracePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(typeof(ClientHealthController), nameof(ClientHealthController.Kill));

        [PatchPrefix]
        public static void Prefix(ClientHealthController __instance)
        {
            if (!ModConfig.Enabled.Value || !ModConfig.AllowAiFinishAfterGrace.Value)
            {
                return;
            }

            var player = FikaPlayerField?.GetValue(__instance) as FikaPlayer;
            if (player == null || !__instance.Downed)
            {
                return;
            }

            if (DownedStateManager.IsGraceExpiredFor(player.ProfileId))
            {
                BledOutField?.SetValue(__instance, true);
                DownedSetter?.Invoke(__instance, [false]);
                DownedStateManager.SetPlayerDowned(player, false, broadcastNetwork: true);
            }
        }
    }
}
