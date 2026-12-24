using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using FikaDownedCrawl.Managers;
using Il2CppInterop.Runtime.Injection;
using SPTushonka.Reflection.Patching;

namespace FikaDownedCrawl;

[BepInDependency("com.fika.core", BepInDependency.DependencyFlags.HardDependency)]
[BepInPlugin("com.gitos31.fikadownedcrawl", "Fika Downed Crawl", "3.0.0")]
public sealed class Plugin : BasePlugin
{
    internal static ManualLogSource LogSource { get; private set; }

    public override void Load()
    {
        LogSource = Log;
        ModConfig.Init(Config);

        // Required for custom Unity MonoBehaviours in IL2CPP (SPT 5.0)
        ClassInjector.RegisterTypeInIl2Cpp<DownedCrawlController>();

        // Preload Blender Warzone DBNO keyframe clips embedded in DLL
        BlenderClipPlayer.EnsureLoaded();

        DownedStateManager.Initialize();

        new PatchManager(this, true).EnablePatches();
        ModulePatch.Summarise("FikaDownedCrawl");

        LogSource.LogInfo("[FikaDownedCrawl] Loaded! Non-headshot DBNO, slow prone crawl, teammate revive & 15s AI grace enabled for Fika.");
    }

    public override bool Unload()
    {
        DownedStateManager.Shutdown();
        return true;
    }
}
