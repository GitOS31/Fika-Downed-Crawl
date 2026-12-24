# Fika Downed Crawl (DBNO + Prone Crawl + 15s AI Grace)

Standalone BepInEx 6 (IL2CPP) addon for **Fika (SP-Tushonka / SPT 5.0)** that upgrades Fika's co-op downed & revive mechanics:

- **Non-Headshot Knockdown (Online Human Players Only):** Any lethal hit that is **not** a headshot downs you instead of killing you instantly. PvE AI bots are never downed and always die normally.
- **Slow Prone Crawling & Animation:** Instead of being frozen in place as a static ragdoll, downed players stay locked in prone posture and can crawl slowly to cover (`WASD`) using Tarkov's native first-person and third-person prone crawling animation (with subtle wounded camera sway and clear vision).
- **Teammate Revive on Live Crawling Body:** Teammates see you crawling across the floor and can walk up and press **`[F] -> Revive`** directly on your moving body, synced over Fika.
- **15-Second AI NPC Grace Period:** When a player goes down, enemy AI NPCs (Scavs, AI PMCs, Bosses, Raiders, Rogues, Black Division) wait **15 seconds** (configurable via `F1`) before targeting or shooting the downed player — giving you time to crawl into cover or get revived.
- **In-Game `F1` Configuration:** Customize crawl speed, camera sway, grace period duration, headshot/grenade instant kill, revive time, bleedout timer, HUD, and solo-testing mode.

## Installation
1. Requires **SP-Tushonka (SPT 5.0)** and **Fika (`Fika.Core`)**.
2. Extract `FikaDownedCrawl-v1.0.0.zip` into your SPT root folder (e.g., `C:\SPT\`) so `FikaDownedCrawl.dll` lands in `BepInEx\plugins\FikaDownedCrawl\`.
3. Install on **both Host and all Co-op Clients** so Fika packet sync and live crawling work seamlessly for everyone.

## Build from Source
```powershell
.\build-and-deploy.ps1
```
