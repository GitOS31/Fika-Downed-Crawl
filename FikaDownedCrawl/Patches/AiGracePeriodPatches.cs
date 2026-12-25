using System.Reflection;
using EFT;
using Fika.Core.Main.Players;
using FikaDownedCrawl.Managers;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace FikaDownedCrawl.Patches;

/// <summary>
/// 1. Prevents AI NPCs (Scavs, PMCs, Bosses, Rogues, Raiders, etc.) from spotting or targeting
///    a downed human player during the configured grace period (default: 15 seconds).
/// 2. Prevents BotSpawner / BotsController / BotsGroup from permanently deleting a downed human player
///    from AI target lists — which previously caused revived players to become permanently invisible to bots!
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

    /// <summary>
    /// CRITICAL FIX FOR PERMANENT BOT INVISIBILITY AFTER REVIVE:
    /// Never add a downed (or entering-downed) human player to BotSpawner._deletedPlayers!
    /// True deaths clear Downed/EnteringDowned first, so genuinely dead players are still removed normally.
    /// </summary>
    public sealed class BotSpawnerDeletePlayerPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(typeof(BotSpawner), nameof(BotSpawner.DeletePlayer), [typeof(Player)]);

        [PatchPrefix]
        public static bool Prefix(Player player)
        {
            if (!ModConfig.Enabled.Value || player == null || player.IsAI)
            {
                return true;
            }

            if (player is FikaPlayer fp && (fp.Downed || DownedStateManager.IsDownedOrEntering(fp.ProfileId)))
            {
                return false;
            }

            return true;
        }
    }

    /// <summary>
    /// Never destroy bot enemy tracking info for a downed (or entering-downed) human player.
    /// </summary>
    public sealed class BotsControllerDestroyInfoPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(typeof(BotsController), nameof(BotsController.DestroyInfo), [typeof(Player)]);

        [PatchPrefix]
        public static bool Prefix(Player player)
        {
            if (!ModConfig.Enabled.Value || player == null || player.IsAI)
            {
                return true;
            }

            if (player is FikaPlayer fp && (fp.Downed || DownedStateManager.IsDownedOrEntering(fp.ProfileId)))
            {
                return false;
            }

            return true;
        }
    }

    /// <summary>
    /// Never strip a downed (or entering-downed) human player from BotsGroup enemy dictionaries.
    /// During the 15s grace period EnemyInfo patches cleanly hide them; once revived or grace expires,
    /// every bot group immediately resumes targeting them!
    /// </summary>
    public sealed class BotsGroupRemoveInfoPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.Method(typeof(BotsGroup), nameof(BotsGroup.RemoveInfo), [typeof(IPlayer)]);

        [PatchPrefix]
        public static bool Prefix(IPlayer person)
        {
            if (!ModConfig.Enabled.Value || person == null || person.IsAI)
            {
                return true;
            }

            if (DownedStateManager.IsDownedOrEntering(person.ProfileId))
            {
                return false;
            }

            return true;
        }
    }
}
