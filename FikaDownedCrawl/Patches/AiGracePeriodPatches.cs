using System.Reflection;
using FikaDownedCrawl.Managers;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace FikaDownedCrawl.Patches;

/// <summary>
/// Prevents AI NPCs (Scavs, PMCs, Bosses, Rogues, Raiders, Black Division) from targeting
/// or shooting a downed human player during the configured grace period (default: 15 seconds).
/// Once the 15 seconds expire, bots immediately re-acquire and can engage normally.
/// </summary>
public static class AiGracePeriodPatches
{
    public sealed class EnemyInfoSetVisiblePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(typeof(EnemyInfo), nameof(EnemyInfo.SetVisible));

        [PatchPrefix]
        public static void Prefix(EnemyInfo __instance, ref bool value)
        {
            if (value && __instance != null && DownedStateManager.IsUnderAiGracePeriod(__instance.Person))
            {
                value = false;
            }
        }
    }

    public sealed class EnemyInfoSetCanShootPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(typeof(EnemyInfo), nameof(EnemyInfo.SetCanShoot));

        [PatchPrefix]
        public static void Prefix(EnemyInfo __instance, ref bool can)
        {
            if (can && __instance != null && DownedStateManager.IsUnderAiGracePeriod(__instance.Person))
            {
                can = false;
            }
        }
    }

    public sealed class EnemyInfoGetIsVisiblePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.PropertyGetter(typeof(EnemyInfo), nameof(EnemyInfo.IsVisible));

        [PatchPostfix]
        public static void Postfix(EnemyInfo __instance, ref bool __result)
        {
            if (__result && __instance != null && DownedStateManager.IsUnderAiGracePeriod(__instance.Person))
            {
                __result = false;
            }
        }
    }

    public sealed class EnemyInfoGetCanShootPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.PropertyGetter(typeof(EnemyInfo), nameof(EnemyInfo.CanShoot));

        [PatchPostfix]
        public static void Postfix(EnemyInfo __instance, ref bool __result)
        {
            if (__result && __instance != null && DownedStateManager.IsUnderAiGracePeriod(__instance.Person))
            {
                __result = false;
            }
        }
    }
}
