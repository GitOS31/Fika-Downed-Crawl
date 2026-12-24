using System.Reflection;
using FikaDownedCrawl.Managers;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace FikaDownedCrawl.Patches;

/// <summary>
/// Prevents AI NPCs (Scavs, PMCs, Bosses, Rogues, Raiders, etc.) from spotting or targeting
/// a downed human player during the configured grace period (default: 15 seconds).
/// Uses ONLY unique-body IL2CPP methods (no shared native bodies -> zero NullReferenceException spam).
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

    public sealed class EnemyInfoCheckLookEnemyPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(typeof(EnemyInfo), nameof(EnemyInfo.CheckLookEnemy));

        [PatchPrefix]
        public static bool Prefix(EnemyInfo __instance)
        {
            if (__instance != null && DownedStateManager.IsUnderAiGracePeriod(__instance.Person))
            {
                __instance.SetVisible(false);
                return false;
            }

            return true;
        }
    }
}
