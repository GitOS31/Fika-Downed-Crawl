using System.Reflection;
using EFT;
using EFT.CameraControl;
using Fika.Core.Main.Components;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using HarmonyLib;
using UnityEngine;

namespace FikaDownedCrawl.Managers;

/// <summary>
/// Attached to GameWorld on raid start.
/// - Enforces slow wounded crawl, real bleedout/give-up death, and post-15s AI vulnerability.
/// - Drives WoundedPoseAnimator in LateUpdate for Warzone-style DBNO posture + 1st-person wounded drag camera.
/// - Renders Warzone-style Downed HUD (Downed HP bar, Bleedout timer, 15s NPC Grace bar, blood vignette,
///   Give Up hold bar) and floating [+] REVIVE markers above downed teammates.
/// </summary>
public sealed class DownedCrawlController : MonoBehaviour
{
    // Required for IL2CPP MonoBehaviour instantiation (Fika modding rule #10)
    public DownedCrawlController(IntPtr pointer) : base(pointer)
    {
    }

    private static readonly FieldInfo BleedoutComponentField = AccessTools.Field(typeof(FikaPlayer), "_bleedout");
    private static readonly Type BleedoutType = AccessTools.TypeByName("Fika.Core.Main.Components.Bleedout");
    private static readonly FieldInfo ShouldBleedField = AccessTools.Field(BleedoutType, "_shouldBleed");

    private float _currentRoll;
    private float _currentPitchOffset;
    private float _giveUpHoldSeconds;
    private Vector3 _lastLocalPos;
    private bool _hasLastLocalPos;
    private Texture2D _solidTex;
    private GUIStyle _titleStyle;
    private GUIStyle _subStyle;
    private GUIStyle _markerStyle;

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

    private void LateUpdate()
    {
        if (!ModConfig.Enabled.Value || FikaBackendUtils.IsHeadless)
        {
            return;
        }

        // Note: WoundedPoseAnimator.ApplyAfterPlayerLateUpdate is now called directly inside
        // Player.LateUpdate & ObservedPlayer.LateUpdate Postfixes so EFT Animator/IK cannot overwrite it!
        // Layer Warzone-style 1st-person wounded camera tilt & scoot heave
        UpdateLocalWoundedCamera();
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
                    // Ensure downed remote player is visible & targetable by Host AI after 15s grace expires
                    observed.NetworkHealthController.IsAlive = true;
                    DownedStateManager.EnsurePlayerVisibleToBots(observed);
                    record.GraceExpiredApplied = true;
                    Plugin.LogSource?.LogInfo(
                        $"[FikaDownedCrawl] AI grace expired for remote player {observed.Profile?.Nickname} — NPCs can now engage & finish."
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
            _giveUpHoldSeconds = 0f;
            _hasLastLocalPos = false;
            return;
        }

        bool isFinishing = DownedStateManager.IsFinishing(myPlayer.ProfileId);

        // 0. Keep IsAlive = true & DamageCoeff = 0 while downed (unless finishing)
        //    so WASD movement, Fika position sync, and Host BotSpawner never stall!
        if (!isFinishing && myPlayer.ActiveHealthController != null)
        {
            myPlayer.ActiveHealthController.SetDamageCoeff(0f);
            if (!myPlayer.ActiveHealthController.IsAlive)
            {
                myPlayer.ActiveHealthController.IsAlive = true;
            }
        }

        // 1. Keep prone pose active, unfrozen, and drive smooth grounded WASD seated scoot movement
        if (ModConfig.AllowDownedCrawl.Value && !isFinishing)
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

            // Guaranteed grounded WASD scoot driver:
            // EFT's native prone move can stall while downed/empty-hands or under stamina/fracture penalties.
            // Measure native movement this frame; if below target scoot speed, drive CharacterController.Move directly
            // with full wall/ground collision (Fika's ClientPacketSender replicates Transform.position automatically!).
            var rootTf = myPlayer.Transform?.Original ?? myPlayer.transform;
            if (rootTf != null)
            {
                float dt = Mathf.Clamp(Time.deltaTime, 0.001f, 0.05f);
                Vector3 curPos = rootTf.position;
                float nativeMoved = 0f;
                if (_hasLastLocalPos)
                {
                    Vector3 delta = curPos - _lastLocalPos;
                    delta.y = 0f;
                    nativeMoved = delta.magnitude;
                }

                float h = Input.GetAxisRaw("Horizontal");
                float v = Input.GetAxisRaw("Vertical");
                bool wantsMove = Mathf.Abs(h) > 0.05f || Mathf.Abs(v) > 0.05f;
                if (wantsMove && myPlayer.CharacterController != null && !IsLocalPlayerBeingRevived(myPlayer))
                {
                    float yaw = mc != null ? mc.Yaw : rootTf.eulerAngles.y;
                    Vector3 inputDir = new Vector3(h, 0f, v).normalized;
                    Vector3 worldDir = Quaternion.Euler(0f, yaw, 0f) * inputDir;
                    float scootSpeed = Mathf.Clamp(ModConfig.DownedCrawlSpeed.Value * 3.8f, 0.30f, 1.40f);
                    float desiredStep = scootSpeed * dt;

                    if (nativeMoved < desiredStep * 0.6f)
                    {
                        float extraStep = desiredStep - nativeMoved;
                        Vector3 motion = worldDir * extraStep + Vector3.down * (1.5f * dt);
                        myPlayer.CharacterController.Move(motion, dt);
                    }
                }

                _lastLocalPos = rootTf.position;
                _hasLastLocalPos = true;
            }
        }

        // 2. Keep screen readable while crawling (prevent Fika's pitch-black DeathFade & FastBlur)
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

            emptyFx?._fastBlur?.Reset();
        }

        // 3. Bleedout timer, Give Up key, and 15s AI grace transition
        if (DownedStateManager.TryGetRecord(myPlayer.ProfileId, out var record) && !record.IsFinishing)
        {
            bool isBeingRevived = IsLocalPlayerBeingRevived(myPlayer);

            // Count down bleedout timer (paused while a teammate is actively reviving you)
            if (!isBeingRevived)
            {
                record.BleedoutRemaining = Mathf.Max(0f, record.BleedoutRemaining - Time.unscaledDeltaTime);
                if (record.BleedoutRemaining <= 0f)
                {
                    Plugin.LogSource?.LogInfo("[FikaDownedCrawl] Local player bled out — executing final death.");
                    DownedStateManager.ForceKillDownedPlayer(myPlayer, EDamageType.LightBleeding);
                    return;
                }

                // Hold GiveUpKey (default Backspace) for 3 seconds to give up immediately
                if (Input.GetKey(ModConfig.GiveUpKey.Value))
                {
                    _giveUpHoldSeconds += Time.unscaledDeltaTime;
                    if (_giveUpHoldSeconds >= 3.0f)
                    {
                        _giveUpHoldSeconds = 0f;
                        Plugin.LogSource?.LogInfo("[FikaDownedCrawl] Player gave up — executing final death.");
                        DownedStateManager.ForceKillDownedPlayer(myPlayer, EDamageType.LightBleeding);
                        return;
                    }
                }
                else
                {
                    _giveUpHoldSeconds = 0f;
                }
            }
            else
            {
                _giveUpHoldSeconds = 0f;
            }

            // Transition local player out of 15s AI grace cleanly:
            // Set IsAlive = true so Host AI bots immediately re-acquire & shoot the downed Host player
            // (SetDamageCoeff(0f) keeps EFT's normal health passive while our ApplyShot/ApplyDamageInfo patches drain DownedHp -> ForceKillDownedPlayer!)
            if (Time.time >= record.GraceUntil && ModConfig.AllowAiFinishAfterGrace.Value && !record.GraceExpiredApplied)
            {
                record.GraceExpiredApplied = true;
                var ahc = myPlayer.ActiveHealthController;
                if (ahc != null)
                {
                    ahc.SetDamageCoeff(0f);
                    ahc.IsAlive = true;
                }

                if (FikaBackendUtils.IsServer)
                {
                    DownedStateManager.EnsurePlayerVisibleToBots(myPlayer);
                }

                Plugin.LogSource?.LogInfo("[FikaDownedCrawl] Local AI grace expired — NPCs can now target & finish you.");
            }
        }
    }

    private static bool IsLocalPlayerBeingRevived(FikaPlayer player)
    {
        try
        {
            var bleedout = BleedoutComponentField?.GetValue(player) as MonoBehaviour;
            if (bleedout != null && ShouldBleedField != null)
            {
                return !(bool)ShouldBleedField.GetValue(bleedout);
            }
        }
        catch
        {
            // Ignore reflection fallback
        }

        return false;
    }

    private void UpdateLocalWoundedCamera()
    {
        var myPlayer = DownedStateManager.GetLocalPlayer();
        var cam = Camera.main;
        if (cam == null)
        {
            return;
        }

        if (myPlayer == null || !myPlayer.Downed)
        {
            if (Mathf.Abs(_currentRoll) > 0.01f || Mathf.Abs(_currentPitchOffset) > 0.01f)
            {
                _currentRoll = Mathf.Lerp(_currentRoll, 0f, Time.deltaTime * 10f);
                _currentPitchOffset = Mathf.Lerp(_currentPitchOffset, 0f, Time.deltaTime * 10f);
                ApplyCameraOffsets(cam, _currentRoll, _currentPitchOffset);
            }

            return;
        }

        float intensity = ModConfig.CrawlCameraSwayIntensity.Value;
        float dragPhase = WoundedPoseAnimator.GetLocalDragPhase(myPlayer.ProfileId);
        float crawlFactor = WoundedPoseAnimator.GetLocalCrawlFactor(myPlayer.ProfileId);

        // Warzone-style injured sideways lean + labored breathing + one-arm pull heave when crawling
        float baseTilt = ModConfig.WarzoneWoundedPose.Value ? -Mathf.Min(intensity * 1.15f, 10f) : 0f;
        float breathRoll = Mathf.Sin(Time.time * 2.2f) * (intensity * 0.22f);
        float crawlHeaveRoll = Mathf.Sin(dragPhase) * (intensity * 0.95f) * crawlFactor;
        float targetRoll = baseTilt + breathRoll + crawlHeaveRoll;

        // Subtle forward dip each time the wounded right arm pulls the body forward
        float targetPitch = (Mathf.Cos(dragPhase) * 2.6f * crawlFactor) + (Mathf.Sin(Time.time * 2.2f) * 0.6f);

        // Brief hit flinch kick if shot while downed
        if (DownedStateManager.TryGetRecord(myPlayer.ProfileId, out var rec))
        {
            float sinceHit = Time.time - rec.LastHitFlashTime;
            if (sinceHit >= 0f && sinceHit < 0.25f)
            {
                float kick = (1f - sinceHit / 0.25f) * 6f;
                targetRoll += Mathf.Sin(sinceHit * 45f) * kick;
            }
        }

        _currentRoll = Mathf.Lerp(_currentRoll, targetRoll, Time.deltaTime * 7f);
        _currentPitchOffset = Mathf.Lerp(_currentPitchOffset, targetPitch, Time.deltaTime * 7f);
        ApplyCameraOffsets(cam, _currentRoll, _currentPitchOffset);
    }

    private static void ApplyCameraOffsets(Camera cam, float rollDegrees, float pitchOffsetDegrees)
    {
        var euler = cam.transform.localEulerAngles;
        cam.transform.localEulerAngles = new Vector3(euler.x + pitchOffsetDegrees * 0.15f, euler.y, rollDegrees);
    }

    private void OnGUI()
    {
        if (FikaBackendUtils.IsHeadless || !ModConfig.Enabled.Value)
        {
            return;
        }

        EnsureGuiResources();

        if (ModConfig.ShowTeammateReviveMarker.Value)
        {
            DrawDownedTeammateMarkers();
        }

        if (!ModConfig.ShowDownedHud.Value)
        {
            return;
        }

        var myPlayer = DownedStateManager.GetLocalPlayer();
        if (myPlayer == null || !myPlayer.Downed)
        {
            return;
        }

        DrawLocalDownedHud(myPlayer);
    }

    private void DrawDownedTeammateMarkers()
    {
        var cam = Camera.main;
        if (cam == null || !CoopHandler.TryGetCoopHandler(out var coop) || coop?.Players == null)
        {
            return;
        }

        var myPlayer = coop.MyPlayer;
        Vector3 myPos = myPlayer != null ? myPlayer.Transform.position : cam.transform.position;

        foreach (var kvp in coop.Players)
        {
            if (kvp.Value is not ObservedPlayer observed || observed.IsAI || !observed.Downed)
            {
                continue;
            }

            Vector3 worldPos = (observed.PlayerBones?.Spine3?.Original != null
                ? observed.PlayerBones.Spine3.Original.position
                : observed.Transform.position) + Vector3.up * 0.65f;

            Vector3 screenPos = cam.WorldToScreenPoint(worldPos);
            if (screenPos.z <= 0.1f)
            {
                continue;
            }

            float dist = Vector3.Distance(myPos, worldPos);
            if (dist > 45f)
            {
                continue;
            }

            float sx = screenPos.x;
            float sy = Screen.height - screenPos.y;
            string name = observed.Profile?.Nickname ?? "Teammate";
            string text = dist <= 3.5f
                ? $"[+] REVIVE {name} — Press [F]"
                : $"[+] DOWNED: {name} ({dist:F0}m)";

            float boxW = 240f;
            float boxH = 26f;
            float pulse = 0.78f + 0.22f * Mathf.Sin(Time.time * 4.5f);

            GUI.color = new Color(0.55f, 0.08f, 0.08f, 0.82f * pulse);
            GUI.DrawTexture(new Rect(sx - boxW * 0.5f, sy - boxH * 0.5f, boxW, boxH), _solidTex);

            GUI.color = Color.white;
            GUI.Label(new Rect(sx - boxW * 0.5f, sy - boxH * 0.5f, boxW, boxH), text, _markerStyle);
        }

        GUI.color = Color.white;
    }

    private void DrawLocalDownedHud(FikaPlayer myPlayer)
    {
        float w = Screen.width;
        float h = Screen.height;

        DownedStateManager.TryGetRecord(myPlayer.ProfileId, out var rec);
        float hp = rec != null ? rec.DownedHp : ModConfig.DownedMaxHealth.Value;
        float maxHp = rec != null ? Mathf.Max(1f, rec.DownedMaxHp) : ModConfig.DownedMaxHealth.Value;
        float bleedLeft = rec != null ? rec.BleedoutRemaining : ModConfig.BleedoutDurationSeconds.Value;
        float graceRemaining = rec != null ? Mathf.Max(0f, rec.GraceUntil - Time.time) : 0f;
        float graceTotal = Mathf.Max(0.1f, ModConfig.AiGracePeriodSeconds.Value);
        bool isReviving = IsLocalPlayerBeingRevived(myPlayer);

        // Pulsing crimson wounded vignette + bright hit flash when damaged while downed
        float hitFlash = 0f;
        if (rec != null)
        {
            float sinceHit = Time.time - rec.LastHitFlashTime;
            if (sinceHit >= 0f && sinceHit < 0.4f)
            {
                hitFlash = (1f - sinceHit / 0.4f) * 0.45f;
            }
        }

        float pulse = 0.18f + 0.09f * Mathf.Sin(Time.time * 3.2f) + hitFlash;
        GUI.color = new Color(0.60f, 0.02f, 0.02f, Mathf.Clamp01(pulse));
        float border = Mathf.Max(26f, h * 0.042f);
        GUI.DrawTexture(new Rect(0, 0, w, border), _solidTex);
        GUI.DrawTexture(new Rect(0, h - border, w, border), _solidTex);
        GUI.DrawTexture(new Rect(0, border, border, h - border * 2f), _solidTex);
        GUI.DrawTexture(new Rect(w - border, border, border, h - border * 2f), _solidTex);

        // Warzone-style bottom-center status panel
        float boxW = 480f;
        float boxH = 112f;
        float boxX = (w - boxW) * 0.5f;
        float boxY = h - 170f;

        GUI.color = new Color(0.05f, 0.05f, 0.07f, 0.82f);
        GUI.DrawTexture(new Rect(boxX, boxY, boxW, boxH), _solidTex);

        // Header
        GUI.color = Color.white;
        string header = isReviving
            ? "BEING REVIVED BY TEAMMATE..."
            : graceRemaining > 0.01f
                ? $"DOWNED — NPC GRACE: {graceRemaining:F1}s  |  BLEEDOUT: {bleedLeft:F0}s"
                : $"DOWNED — ENEMIES CAN FINISH YOU  |  BLEEDOUT: {bleedLeft:F0}s";
        GUI.Label(new Rect(boxX, boxY + 8f, boxW, 24f), header, _titleStyle);

        // Downed HP bar (red)
        float barX = boxX + 16f;
        float barW = boxW - 32f;
        float hpBarY = boxY + 38f;
        GUI.color = new Color(0.22f, 0.06f, 0.06f, 0.95f);
        GUI.DrawTexture(new Rect(barX, hpBarY, barW, 14f), _solidTex);

        float hpFrac = Mathf.Clamp01(hp / maxHp);
        GUI.color = new Color(0.88f, 0.14f, 0.14f, 0.96f);
        GUI.DrawTexture(new Rect(barX, hpBarY, barW * hpFrac, 14f), _solidTex);

        GUI.color = Color.white;
        GUI.Label(new Rect(barX, hpBarY - 2f, barW, 18f), $"DOWNED HP: {hp:F0} / {maxHp:F0}", _markerStyle);

        // Grace / Give-Up progress bar
        float subBarY = boxY + 60f;
        if (_giveUpHoldSeconds > 0.01f)
        {
            float giveFrac = Mathf.Clamp01(_giveUpHoldSeconds / 3.0f);
            GUI.color = new Color(0.95f, 0.30f, 0.15f, 0.95f);
            GUI.DrawTexture(new Rect(barX, subBarY, barW * giveFrac, 6f), _solidTex);
        }
        else if (graceRemaining > 0.01f)
        {
            float graceFrac = Mathf.Clamp01(graceRemaining / graceTotal);
            GUI.color = new Color(0.95f, 0.72f, 0.18f, 0.92f);
            GUI.DrawTexture(new Rect(barX, subBarY, barW * graceFrac, 6f), _solidTex);
        }
        else
        {
            GUI.color = new Color(0.75f, 0.15f, 0.15f, 0.85f);
            GUI.DrawTexture(new Rect(barX, subBarY, barW, 6f), _solidTex);
        }

        // Hints
        GUI.color = Color.white;
        string hint = _giveUpHoldSeconds > 0.01f
            ? $"GIVING UP... ({3.0f - _giveUpHoldSeconds:F1}s)"
            : $"[WASD] Crawl slowly to cover  •  Hold [{ModConfig.GiveUpKey.Value}] (3s) to Give Up";
        GUI.Label(new Rect(boxX, boxY + 74f, boxW, 24f), hint, _subStyle);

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
                fontSize = 15,
                fontStyle = FontStyle.Bold,
            };
            _titleStyle.normal.textColor = new Color(1f, 0.92f, 0.82f, 1f);
        }

        if (_subStyle == null)
        {
            _subStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 12,
                fontStyle = FontStyle.Normal,
            };
            _subStyle.normal.textColor = new Color(0.86f, 0.86f, 0.90f, 0.95f);
        }

        if (_markerStyle == null)
        {
            _markerStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 12,
                fontStyle = FontStyle.Bold,
            };
            _markerStyle.normal.textColor = Color.white;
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
