using EFT;
using EFT.CameraControl;
using Fika.Core.Main.Components;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using UnityEngine;

namespace FikaDownedCrawl.Managers;

/// <summary>
/// Attached to GameWorld on raid start.
/// - Enforces prone-crawl posture, movement unfreeze, subtle wounded camera sway, and post-15s grace vulnerability for the local downed player.
/// - On Host (FikaServer), re-enables AI targeting on remote downed ObservedPlayers once the 15s AI grace period expires.
/// - Renders a clean, lightweight downed HUD showing the 15s NPC protection countdown and crawl hint.
/// </summary>
public sealed class DownedCrawlController : MonoBehaviour
{
    // Required for IL2CPP MonoBehaviour instantiation (Fika modding rule #10)
    public DownedCrawlController(IntPtr pointer) : base(pointer)
    {
    }

    private float _crawlPhase;
    private float _currentRoll;
    private Texture2D _solidTex;
    private GUIStyle _titleStyle;
    private GUIStyle _subStyle;

    private void Update()
    {
        if (!ModConfig.Enabled.Value)
        {
            return;
        }

        if (FikaBackendUtils.IsServer)
        {
            UpdateHostRemoteGraceTimers();
        }

        if (!FikaBackendUtils.IsHeadless)
        {
            UpdateLocalDownedCrawl();
        }
    }

    private void UpdateHostRemoteGraceTimers()
    {
        if (!ModConfig.AllowAiFinishAfterGrace.Value)
        {
            return;
        }

        if (!CoopHandler.TryGetCoopHandler(out var coop) || coop?.Players == null)
        {
            return;
        }

        float now = Time.time;
        foreach (var record in DownedStateManager.GetAllDownedRecords())
        {
            if (record.GraceExpiredApplied || now < record.GraceUntil)
            {
                continue;
            }

            if (coop.Players.TryGetValue(record.NetId, out var fikaPlayer) && fikaPlayer is ObservedPlayer observed)
            {
                if (observed.Downed && observed.NetworkHealthController != null)
                {
                    // Re-expose downed remote player to Host AI after 15s grace period expires
                    observed.NetworkHealthController.IsAlive = true;
                    record.GraceExpiredApplied = true;
                    Plugin.LogSource?.LogInfo(
                        $"[FikaDownedCrawl] AI grace expired for remote player {observed.Profile?.Nickname} — NPCs can now engage."
                    );
                }
            }
        }
    }

    private void UpdateLocalDownedCrawl()
    {
        var myPlayer = DownedStateManager.GetLocalPlayer();
        if (myPlayer == null)
        {
            return;
        }

        if (!myPlayer.Downed)
        {
            if (Mathf.Abs(_currentRoll) > 0.01f)
            {
                _currentRoll = Mathf.Lerp(_currentRoll, 0f, Time.deltaTime * 10f);
                ApplyCameraRoll(_currentRoll);
            }

            return;
        }

        // 1. Keep prone crawl active & movement unfrozen
        if (ModConfig.AllowDownedCrawl.Value)
        {
            var mc = myPlayer.MovementContext;
            if (mc != null)
            {
                if (!mc.IsInPronePose)
                {
                    mc.IsInPronePose = true;
                }

                mc.IsAxesIgnored = false;
            }

            var scc = myPlayer.CharacterController?.TryCast<SimpleCharacterController>();
            if (scc != null && scc.IsMoveIgnored)
            {
                scc.IsMoveIgnored = false;
            }
        }

        // 2. Keep screen readable while crawling (prevent Fika's full-black DeathFade)
        if (ModConfig.KeepClearVisionWhileCrawling.Value)
        {
            var emptyFx = CameraManager.Instance?.EffectsController?.TryCast<EmptyEffectController>();
            var deathFade = emptyFx?.DeathFade;
            if (deathFade != null && (deathFade.IsEnabled || deathFade._fadeValue > 0.05f))
            {
                deathFade.DisableEffect();
                deathFade._fadeValue = 0f;
                deathFade._closeEyesValue = 0f;
                deathFade.IsEnabled = false;
            }
        }

        // 3. Enforce 15s AI grace protection, then allow AI finish after grace expires
        if (DownedStateManager.TryGetRecord(myPlayer.ProfileId, out var record))
        {
            var ahc = myPlayer.ActiveHealthController;
            if (ahc != null)
            {
                if (Time.time < record.GraceUntil)
                {
                    ahc.SetDamageCoeff(0f);
                }
                else if (ModConfig.AllowAiFinishAfterGrace.Value && !record.GraceExpiredApplied)
                {
                    ahc.SetDamageCoeff(1f);
                    record.GraceExpiredApplied = true;
                    Plugin.LogSource?.LogInfo("[FikaDownedCrawl] Local AI grace expired — enemies can now finish you.");
                }
            }
        }

        // 4. Subtle wounded crawl camera sway when moving in prone
        float h = Input.GetAxisRaw("Horizontal");
        float v = Input.GetAxisRaw("Vertical");
        bool isCrawling = ModConfig.AllowDownedCrawl.Value && (Mathf.Abs(h) > 0.05f || Mathf.Abs(v) > 0.05f);
        float targetRoll = 0f;

        if (isCrawling && ModConfig.CrawlCameraSwayIntensity.Value > 0.01f)
        {
            _crawlPhase += Time.deltaTime * 3.8f;
            targetRoll = Mathf.Sin(_crawlPhase) * ModConfig.CrawlCameraSwayIntensity.Value;
        }
        else if (ModConfig.CrawlCameraSwayIntensity.Value > 0.01f)
        {
            // Gentle injured breathing tilt while stationary on the ground
            _crawlPhase += Time.deltaTime * 1.1f;
            targetRoll = Mathf.Sin(_crawlPhase) * (ModConfig.CrawlCameraSwayIntensity.Value * 0.25f);
        }

        _currentRoll = Mathf.Lerp(_currentRoll, targetRoll, Time.deltaTime * 6f);
        ApplyCameraRoll(_currentRoll);
    }

    private static void ApplyCameraRoll(float rollDegrees)
    {
        var cam = Camera.main;
        if (cam == null)
        {
            return;
        }

        var euler = cam.transform.localEulerAngles;
        cam.transform.localEulerAngles = new Vector3(euler.x, euler.y, rollDegrees);
    }

    private void OnGUI()
    {
        if (FikaBackendUtils.IsHeadless || !ModConfig.Enabled.Value || !ModConfig.ShowDownedHud.Value)
        {
            return;
        }

        var myPlayer = DownedStateManager.GetLocalPlayer();
        if (myPlayer == null || !myPlayer.Downed)
        {
            return;
        }

        EnsureGuiResources();

        float w = Screen.width;
        float h = Screen.height;

        // Subtle pulsing wounded red vignette border (keeps center view clear for crawling)
        float pulse = 0.16f + 0.08f * Mathf.Sin(Time.time * 3.0f);
        GUI.color = new Color(0.55f, 0.02f, 0.02f, pulse);
        float border = Mathf.Max(22f, h * 0.035f);
        GUI.DrawTexture(new Rect(0, 0, w, border), _solidTex);
        GUI.DrawTexture(new Rect(0, h - border, w, border), _solidTex);
        GUI.DrawTexture(new Rect(0, border, border, h - border * 2f), _solidTex);
        GUI.DrawTexture(new Rect(w - border, border, border, h - border * 2f), _solidTex);

        // Status banner near bottom center
        float boxW = 460f;
        float boxH = 74f;
        float boxX = (w - boxW) * 0.5f;
        float boxY = h - 140f;

        GUI.color = new Color(0.06f, 0.06f, 0.08f, 0.78f);
        GUI.DrawTexture(new Rect(boxX, boxY, boxW, boxH), _solidTex);

        float graceRemaining = 0f;
        float graceTotal = Mathf.Max(0.1f, ModConfig.AiGracePeriodSeconds.Value);
        if (DownedStateManager.TryGetRecord(myPlayer.ProfileId, out var rec))
        {
            graceRemaining = Mathf.Max(0f, rec.GraceUntil - Time.time);
        }

        if (graceRemaining > 0.01f)
        {
            float frac = Mathf.Clamp01(graceRemaining / graceTotal);
            GUI.color = new Color(0.95f, 0.72f, 0.18f, 0.92f);
            GUI.DrawTexture(new Rect(boxX + 12f, boxY + boxH - 12f, (boxW - 24f) * frac, 5f), _solidTex);

            GUI.color = Color.white;
            GUI.Label(
                new Rect(boxX, boxY + 8f, boxW, 28f),
                $"DOWNED — NPC GRACE PERIOD: {graceRemaining:F1}s",
                _titleStyle
            );
            GUI.Label(
                new Rect(boxX, boxY + 34f, boxW, 24f),
                ModConfig.AllowDownedCrawl.Value
                    ? "Crawl slowly to cover (WASD) — Wait for teammate revive"
                    : "Wait for a teammate to revive you",
                _subStyle
            );
        }
        else
        {
            GUI.color = new Color(0.85f, 0.18f, 0.18f, 0.92f);
            GUI.DrawTexture(new Rect(boxX + 12f, boxY + boxH - 12f, boxW - 24f, 5f), _solidTex);

            GUI.color = Color.white;
            GUI.Label(
                new Rect(boxX, boxY + 8f, boxW, 28f),
                "DOWNED — ENEMIES CAN TARGET YOU",
                _titleStyle
            );
            GUI.Label(
                new Rect(boxX, boxY + 34f, boxW, 24f),
                ModConfig.AllowDownedCrawl.Value
                    ? "Keep crawling to cover (WASD) — Wait for teammate revive"
                    : "Wait for a teammate to revive you",
                _subStyle
            );
        }

        GUI.color = Color.white;
    }

    private void EnsureGuiResources()
    {
        if (_solidTex == null)
        {
            _solidTex = new Texture2D(1, 1);
            _solidTex.SetPixel(0, 0, Color.white);
            _solidTex.Apply();
        }

        if (_titleStyle == null)
        {
            _titleStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 16,
                fontStyle = FontStyle.Bold,
            };
            _titleStyle.normal.textColor = new Color(1f, 0.92f, 0.8f, 1f);
        }

        if (_subStyle == null)
        {
            _subStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 13,
                fontStyle = FontStyle.Normal,
            };
            _subStyle.normal.textColor = new Color(0.85f, 0.85f, 0.88f, 0.95f);
        }
    }

    private void OnDestroy()
    {
        if (_solidTex != null)
        {
            Destroy(_solidTex);
            _solidTex = null;
        }
    }
}
