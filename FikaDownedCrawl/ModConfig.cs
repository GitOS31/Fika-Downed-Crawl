using BepInEx.Configuration;

namespace FikaDownedCrawl;

public static class ModConfig
{
    public static ConfigEntry<bool> Enabled { get; private set; }
    public static ConfigEntry<bool> HeadshotInstantKill { get; private set; }
    public static ConfigEntry<bool> GrenadeInstantKill { get; private set; }
    public static ConfigEntry<int> MaxRevivesPerRaid { get; private set; }
    public static ConfigEntry<float> ReviveDurationSeconds { get; private set; }
    public static ConfigEntry<float> BleedoutDurationSeconds { get; private set; }

    public static ConfigEntry<bool> AllowDownedCrawl { get; private set; }
    public static ConfigEntry<float> DownedCrawlSpeed { get; private set; }
    public static ConfigEntry<float> CrawlCameraSwayIntensity { get; private set; }
    public static ConfigEntry<bool> KeepClearVisionWhileCrawling { get; private set; }

    public static ConfigEntry<float> AiGracePeriodSeconds { get; private set; }
    public static ConfigEntry<bool> AllowAiFinishAfterGrace { get; private set; }

    public static ConfigEntry<bool> AllowSoloTesting { get; private set; }
    public static ConfigEntry<bool> ShowDownedHud { get; private set; }

    public static void Init(ConfigFile config)
    {
        const string general = "1. General & Downed Rules";
        const string crawl = "2. Crawling & Animation";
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
            90.0f,
            new ConfigDescription("Seconds before a downed player bleeds out if not revived.", new AcceptableValueRange<float>(15.0f, 300.0f))
        );

        AllowDownedCrawl = config.Bind(
            crawl,
            "Allow Downed Crawling",
            true,
            "Allow downed human players to crawl slowly in prone posture with prone crawl animations."
        );

        DownedCrawlSpeed = config.Bind(
            crawl,
            "Downed Crawl Speed",
            0.18f,
            new ConfigDescription("Maximum movement speed while crawling downed (very slow wounded crawl).", new AcceptableValueRange<float>(0.05f, 0.50f))
        );

        CrawlCameraSwayIntensity = config.Bind(
            crawl,
            "Crawl Camera Sway",
            4.0f,
            new ConfigDescription("Subtle wounded camera roll/sway angle (degrees) while crawling.", new AcceptableValueRange<float>(0.0f, 12.0f))
        );

        KeepClearVisionWhileCrawling = config.Bind(
            crawl,
            "Keep Clear Vision While Crawling",
            true,
            "Disables Fika's full-black DeathFade while crawling so you can see cover (replaces it with a subtle wounded red border)."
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
            "After the AI grace period expires, AI NPCs can re-acquire and finish off a downed player."
        );

        AllowSoloTesting = config.Bind(
            ui,
            "Allow Downed State In Solo Raid (Testing)",
            false,
            "If enabled, lets you enter the downed state even in a solo Fika raid to test crawling and the 15s AI grace period."
        );

        ShowDownedHud = config.Bind(
            ui,
            "Show Downed HUD",
            true,
            "Display NPC protection countdown, crawl prompt, and downed vignette while downed."
        );
    }
}
