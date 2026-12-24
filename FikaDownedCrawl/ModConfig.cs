using BepInEx.Configuration;
using UnityEngine;

namespace FikaDownedCrawl;

public static class ModConfig
{
    public static ConfigEntry<bool> Enabled { get; private set; }
    public static ConfigEntry<bool> HeadshotInstantKill { get; private set; }
    public static ConfigEntry<bool> GrenadeInstantKill { get; private set; }
    public static ConfigEntry<int> MaxRevivesPerRaid { get; private set; }
    public static ConfigEntry<float> ReviveDurationSeconds { get; private set; }
    public static ConfigEntry<float> BleedoutDurationSeconds { get; private set; }
    public static ConfigEntry<float> DownedMaxHealth { get; private set; }
    public static ConfigEntry<bool> DownedHeadshotInstantFinish { get; private set; }
    public static ConfigEntry<KeyCode> GiveUpKey { get; private set; }

    public static ConfigEntry<bool> AllowDownedCrawl { get; private set; }
    public static ConfigEntry<float> DownedCrawlSpeed { get; private set; }
    public static ConfigEntry<bool> WarzoneWoundedPose { get; private set; }
    public static ConfigEntry<float> CrawlCameraSwayIntensity { get; private set; }
    public static ConfigEntry<bool> KeepClearVisionWhileCrawling { get; private set; }

    public static ConfigEntry<float> AiGracePeriodSeconds { get; private set; }
    public static ConfigEntry<bool> AllowAiFinishAfterGrace { get; private set; }

    public static ConfigEntry<bool> AllowSoloTesting { get; private set; }
    public static ConfigEntry<bool> ShowDownedHud { get; private set; }
    public static ConfigEntry<bool> ShowTeammateReviveMarker { get; private set; }

    public static void Init(ConfigFile config)
    {
        const string general = "1. General & Downed Rules";
        const string crawl = "2. Crawling & Warzone Wounded Pose";
        const string ai = "3. AI Grace Period";
        const string ui = "4. HUD & Testing";

        Enabled = config.Bind(
            general,
            "Enabled",
            true,
            "Enable Fika Downed Crawl (DBNO for human co-op players only; never applies to AI bots)."
        );

        HeadshotInstantKill = config.Bind(
            general,
            "Headshot Instant Kill",
            true,
            "If true, lethal headshots kill immediately instead of entering downed state."
        );

        GrenadeInstantKill = config.Bind(
            general,
            "Grenade Instant Kill",
            false,
            "If true, lethal grenade blasts kill immediately. False means only headshots instant-kill."
        );

        MaxRevivesPerRaid = config.Bind(
            general,
            "Max Revives Per Raid",
            0,
            new ConfigDescription("Maximum times a player can be revived per raid (0 = unlimited).", new AcceptableValueRange<int>(0, 20))
        );

        ReviveDurationSeconds = config.Bind(
            general,
            "Revive Duration (Seconds)",
            5.0f,
            new ConfigDescription("Time a teammate must hold interact to revive a downed player.", new AcceptableValueRange<float>(1.0f, 30.0f))
        );

        BleedoutDurationSeconds = config.Bind(
            general,
            "Bleedout Duration (Seconds)",
            60.0f,
            new ConfigDescription("Seconds before a downed player bleeds out and dies if not revived.", new AcceptableValueRange<float>(15.0f, 300.0f))
        );

        DownedMaxHealth = config.Bind(
            general,
            "Downed Health Pool",
            100.0f,
            new ConfigDescription("Hit points a downed player has before being finished off by shots/explosions (Warzone-style DBNO HP).", new AcceptableValueRange<float>(20.0f, 300.0f))
        );

        DownedHeadshotInstantFinish = config.Bind(
            general,
            "Headshot Instant Finish While Downed",
            true,
            "If true, a headshot against an already downed player finishes them off immediately."
        );

        GiveUpKey = config.Bind(
            general,
            "Give Up Key",
            KeyCode.Backspace,
            "Hold this key for 3 seconds while downed to give up and die immediately."
        );

        AllowDownedCrawl = config.Bind(
            crawl,
            "Allow Downed Crawling",
            true,
            "Allow downed human players to crawl very slowly while downed."
        );

        DownedCrawlSpeed = config.Bind(
            crawl,
            "Downed Crawl Speed",
            0.16f,
            new ConfigDescription("Maximum movement speed while crawling downed (very slow wounded crawl).", new AcceptableValueRange<float>(0.05f, 0.45f))
        );

        WarzoneWoundedPose = config.Bind(
            crawl,
            "Warzone Wounded Animation",
            true,
            "Procedural Warzone-style wounded DBNO posture (clutching wound with left arm, propped-up sideways torso, one-arm injured drag crawl)."
        );

        CrawlCameraSwayIntensity = config.Bind(
            crawl,
            "Crawl Camera Sway",
            6.5f,
            new ConfigDescription("Wounded camera tilt & one-arm drag heave intensity (degrees) while downed.", new AcceptableValueRange<float>(0.0f, 15.0f))
        );

        KeepClearVisionWhileCrawling = config.Bind(
            crawl,
            "Keep Clear Vision While Crawling",
            true,
            "Disables Fika's pitch-black DeathFade while downed so you can see cover (replaces it with a pulsing wounded blood vignette)."
        );

        AiGracePeriodSeconds = config.Bind(
            ai,
            "AI Grace Period (Seconds)",
            15.0f,
            new ConfigDescription("Seconds enemy AI NPCs wait before targeting and shooting a newly downed player.", new AcceptableValueRange<float>(0.0f, 60.0f))
        );

        AllowAiFinishAfterGrace = config.Bind(
            ai,
            "Allow AI To Finish After Grace",
            true,
            "After the AI grace period expires, AI NPCs can re-acquire, shoot, and finish off a downed player."
        );

        AllowSoloTesting = config.Bind(
            ui,
            "Allow Downed State In Solo Raid (Testing)",
            false,
            "If enabled, lets you enter the downed state even in a solo Fika raid to test crawling, wounded animation, and the 15s AI grace."
        );

        ShowDownedHud = config.Bind(
            ui,
            "Show Downed HUD",
            true,
            "Display Downed HP bar, bleedout timer, 15s NPC grace countdown, and pulsing wounded blood vignette."
        );

        ShowTeammateReviveMarker = config.Bind(
            ui,
            "Show Teammate Revive Marker",
            true,
            "Show a floating [+] REVIVE marker above downed teammates so you can spot and revive them easily."
        );
    }
}
