using System.Collections.Generic;
using EFT;
using Fika.Core.Main.Components;
using Fika.Core.Main.Players;
using UnityEngine;

namespace FikaDownedCrawl.Managers;

/// <summary>
/// Plays back our Blender 4.2 LTS Warzone DBNO keyframe clips (Collapse -> Seated Idle <-> Seated Foot+Hand Scoot)
/// on Tarkov's real 20-bone PMC skeleton in LateUpdate (post-Animator).
///
/// Retargeting math (100% immune to Tarkov's 3dsMax Biped local bone axes):
///   1. While any human PMC is standing upright at raid start, we capture each bone's exact standing rest
///      orientation in character-root space: restCharRot[b] = Inverse(rootYawRot) * bone.rotation
///      plus standing pelvis height (~0.96m).
///   2. When downed, we sample the Blender character-space delta quaternion delta[b] + pelvisOffset,
///      and apply top-down:
///         bone.rotation = Slerp(bone.rotation, rootYawRot * (delta[b] * restCharRot[b]), blend)
///         pelvis.position = Lerp(pelvis.position, groundPos + rootYawRot * (restPelvis + pelvisOffset), blend)
/// </summary>
public static class WoundedPoseAnimator
{
    private sealed class PlayerAnimState
    {
        public float Blend;
        public float CollapseTime;
        public bool CollapseDone;
        public float IdleTime;
        public float CrawlTime;
        public float MoveBlend; // 0 = Seated Idle, 1 = Seated Foot+Hand Scoot
        public Vector3 LastPos;
        public bool HasLastPos;

        public Transform[] Bones;
        public Quaternion[] RestCharRots;
        public float RestPelvisHeight;
        public bool HasRestPose;
    }

    private static readonly Dictionary<string, PlayerAnimState> States = new();

    // Shared PMC standing rest-pose template captured from the first standing human PMC in raid
    // (all Tarkov PMCs share the identical skeleton.bundle rig, so this serves as a flawless fallback!)
    private static Quaternion[] _sharedRestCharRots;
    private static float _sharedRestPelvisHeight = 0.96f;

    // Reusable scratch buffers (zero GC per frame)
    private static readonly Quaternion[] SampleA = new Quaternion[BlenderClipPlayer.BoneCount];
    private static readonly Quaternion[] SampleB = new Quaternion[BlenderClipPlayer.BoneCount];
    private static readonly Quaternion[] FinalDeltas = new Quaternion[BlenderClipPlayer.BoneCount];

    public static void ClearAll()
    {
        States.Clear();
    }

    public static void ResetPlayer(FikaPlayer player)
    {
        if (player != null && !string.IsNullOrEmpty(player.ProfileId))
        {
            if (States.TryGetValue(player.ProfileId, out var st))
            {
                st.Blend = 0f;
                st.CollapseTime = 0f;
                st.CollapseDone = false;
                st.MoveBlend = 0f;
            }
        }
    }

    public static float GetLocalDragPhase(string profileId)
    {
        if (!string.IsNullOrEmpty(profileId) && States.TryGetValue(profileId, out var s))
        {
            return s.CrawlTime * Mathf.PI; // 2.0s cycle -> 2*pi rad
        }

        return 0f;
    }

    public static float GetLocalCrawlFactor(string profileId)
    {
        if (!string.IsNullOrEmpty(profileId) && States.TryGetValue(profileId, out var s))
        {
            return s.MoveBlend;
        }

        return 0f;
    }

    public static void LateUpdateAll()
    {
        if (!ModConfig.Enabled.Value || !ModConfig.WarzoneWoundedPose.Value)
        {
            return;
        }

        BlenderClipPlayer.EnsureLoaded();
        if (!BlenderClipPlayer.IsLoaded)
        {
            return;
        }

        if (!CoopHandler.TryGetCoopHandler(out var coop) || coop?.Players == null)
        {
            return;
        }

        float dt = Time.deltaTime;
        if (dt <= 0f || dt > 0.25f)
        {
            dt = 0.016f;
        }

        foreach (var kvp in coop.Players)
        {
            var player = kvp.Value;
            if (player == null || player.IsAI || string.IsNullOrEmpty(player.ProfileId))
            {
                continue;
            }

            if (!States.TryGetValue(player.ProfileId, out var state))
            {
                state = new PlayerAnimState();
                States[player.ProfileId] = state;
            }

            // Ensure bone array is resolved
            if (state.Bones == null || state.Bones[0] == null)
            {
                ResolveBones(player, state);
                if (state.Bones == null || state.Bones[0] == null)
                {
                    continue;
                }
            }

            // While standing upright and NOT downed, capture exact Tarkov standing rest pose once!
            if (!player.Downed)
            {
                if (!state.HasRestPose)
                {
                    TryCaptureStandingRestPose(player, state);
                }

                if (state.Blend > 0.005f)
                {
                    state.Blend = Mathf.MoveTowards(state.Blend, 0f, dt * 3.5f);
                    ApplyBlendedClipToPlayer(player, state);
                }
                else
                {
                    state.CollapseTime = 0f;
                    state.CollapseDone = false;
                    state.MoveBlend = 0f;
                    state.HasLastPos = false;
                }

                continue;
            }

            // Player IS DOWNED! Ensure we have rest-pose rotations (fall back to shared PMC template if needed)
            if (!state.HasRestPose && _sharedRestCharRots != null)
            {
                state.RestCharRots = _sharedRestCharRots;
                state.RestPelvisHeight = _sharedRestPelvisHeight;
                state.HasRestPose = true;
            }

            if (!state.HasRestPose)
            {
                continue;
            }

            // Smoothly blend into the Blender animation
            state.Blend = Mathf.MoveTowards(state.Blend, 1f, dt * 5.0f);

            // Detect real horizontal movement speed (seated scoot vs seated idle)
            var rootTf = player.Transform?.Original ?? player.transform;
            Vector3 pos = rootTf != null ? rootTf.position : Vector3.zero;
            float horizSpeed = 0f;
            if (state.HasLastPos)
            {
                Vector3 d = pos - state.LastPos;
                d.y = 0f;
                horizSpeed = d.magnitude / dt;
            }

            state.LastPos = pos;
            state.HasLastPos = true;

            float targetMove = Mathf.Clamp01(horizSpeed / 0.22f);
            if (player.IsYourPlayer)
            {
                float ih = Input.GetAxisRaw("Horizontal");
                float iv = Input.GetAxisRaw("Vertical");
                if (Mathf.Abs(ih) > 0.05f || Mathf.Abs(iv) > 0.05f)
                {
                    targetMove = Mathf.Max(targetMove, 1.0f);
                }
            }

            state.MoveBlend = Mathf.Lerp(state.MoveBlend, targetMove, dt * 6.5f);

            // Advance Collapse -> Idle <-> Seated Foot+Hand Scoot timers
            if (!state.CollapseDone)
            {
                state.CollapseTime += dt;
                if (state.CollapseTime >= BlenderClipPlayer.CollapseClip.Duration || state.MoveBlend > 0.45f)
                {
                    state.CollapseDone = true;
                }
            }

            state.IdleTime += dt;
            state.CrawlTime += dt * (0.75f + 0.55f * state.MoveBlend);

            ApplyBlendedClipToPlayer(player, state);
        }
    }

    private static void ApplyBlendedClipToPlayer(FikaPlayer player, PlayerAnimState state)
    {
        var rootTf = player.Transform?.Original ?? player.transform;
        if (rootTf == null)
        {
            return;
        }

        Vector3 pelvisOffset;

        if (!state.CollapseDone)
        {
            // Play Collapse one-shot, cross-fading smoothly into Idle in the last 0.20s
            float remain = BlenderClipPlayer.CollapseClip.Duration - state.CollapseTime;
            BlenderClipPlayer.SampleClip(BlenderClipPlayer.CollapseClip, state.CollapseTime, out pelvisOffset, FinalDeltas);

            if (remain < 0.20f)
            {
                float t = 1f - Mathf.Clamp01(remain / 0.20f);
                BlenderClipPlayer.SampleClip(BlenderClipPlayer.IdleClip, state.IdleTime, out var idlePos, SampleB);
                pelvisOffset = Vector3.Lerp(pelvisOffset, idlePos, t);
                for (int b = 0; b < BlenderClipPlayer.BoneCount; b++)
                {
                    FinalDeltas[b] = Quaternion.Slerp(FinalDeltas[b], SampleB[b], t);
                }
            }
        }
        else if (state.MoveBlend <= 0.01f)
        {
            BlenderClipPlayer.SampleClip(BlenderClipPlayer.IdleClip, state.IdleTime, out pelvisOffset, FinalDeltas);
        }
        else if (state.MoveBlend >= 0.99f)
        {
            BlenderClipPlayer.SampleClip(BlenderClipPlayer.CrawlClip, state.CrawlTime, out pelvisOffset, FinalDeltas);
        }
        else
        {
            // Smooth cross-fade between Seated Idle and Seated Foot+Hand Scoot!
            BlenderClipPlayer.SampleClip(BlenderClipPlayer.IdleClip, state.IdleTime, out var posA, SampleA);
            BlenderClipPlayer.SampleClip(BlenderClipPlayer.CrawlClip, state.CrawlTime, out var posB, SampleB);
            pelvisOffset = Vector3.Lerp(posA, posB, state.MoveBlend);
            for (int b = 0; b < BlenderClipPlayer.BoneCount; b++)
            {
                FinalDeltas[b] = Quaternion.Slerp(SampleA[b], SampleB[b], state.MoveBlend);
            }
        }

        // Pure yaw-only character frame (grounded at player's feet!)
        Quaternion rootYawRot = Quaternion.Euler(0f, rootTf.eulerAngles.y, 0f);
        float blend = state.Blend;

        // 1. Place Pelvis at exact seated height above ground (rootTf.position.y is ground level)
        Transform pelvisTf = state.Bones[0];
        if (pelvisTf != null)
        {
            Vector3 desiredLocalPelvis = new Vector3(0f, state.RestPelvisHeight, 0f) + pelvisOffset;
            Vector3 desiredWorldPelvis = rootTf.position + rootYawRot * desiredLocalPelvis;
            pelvisTf.position = Vector3.Lerp(pelvisTf.position, desiredWorldPelvis, blend);
        }

        // 2. Apply exact character-space Blender bone rotations top-down (parent before child!)
        bool isLocalPlayer = player.IsYourPlayer;
        for (int b = 0; b < BlenderClipPlayer.BoneCount; b++)
        {
            // Leave local player's Neck (4) and Head (5) to the 1st-person camera/mouse-look
            if (isLocalPlayer && (b == 4 || b == 5))
            {
                continue;
            }

            Transform boneTf = state.Bones[b];
            if (boneTf == null)
            {
                continue;
            }

            Quaternion targetWorldRot = rootYawRot * (FinalDeltas[b] * state.RestCharRots[b]);
            boneTf.rotation = Quaternion.Slerp(boneTf.rotation, targetWorldRot, blend);
        }
    }

    private static void TryCaptureStandingRestPose(FikaPlayer player, PlayerAnimState state)
    {
        var mc = player.MovementContext;
        if (mc != null && (mc.IsInPronePose || mc.PoseLevel < 0.85f))
        {
            return;
        }

        var rootTf = player.Transform?.Original ?? player.transform;
        var pelvisTf = state.Bones[0];
        if (rootTf == null || pelvisTf == null)
        {
            return;
        }

        float pelvisY = pelvisTf.position.y - rootTf.position.y;
        if (pelvisY < 0.72f || pelvisY > 1.25f)
        {
            return; // Not standing upright yet
        }

        Quaternion invRootYaw = Quaternion.Inverse(Quaternion.Euler(0f, rootTf.eulerAngles.y, 0f));
        var restRots = new Quaternion[BlenderClipPlayer.BoneCount];
        for (int b = 0; b < BlenderClipPlayer.BoneCount; b++)
        {
            var tf = state.Bones[b];
            restRots[b] = tf != null ? Quaternion.Normalize(invRootYaw * tf.rotation) : Quaternion.identity;
        }

        state.RestCharRots = restRots;
        state.RestPelvisHeight = pelvisY;
        state.HasRestPose = true;

        if (_sharedRestCharRots == null)
        {
            _sharedRestCharRots = restRots;
            _sharedRestPelvisHeight = pelvisY;
            Plugin.LogSource?.LogInfo($"[FikaDownedCrawl] Captured exact Tarkov PMC standing rest pose (PelvisH={pelvisY:F3}m).");
        }
    }

    private static void ResolveBones(FikaPlayer player, PlayerAnimState state)
    {
        var pb = player.PlayerBones;
        if (pb == null)
        {
            return;
        }

        var bones = new Transform[BlenderClipPlayer.BoneCount];
        bones[0] = pb.Pelvis?.Original;
        bones[1] = pb.Spine1;
        bones[2] = pb.Ribcage?.Original;
        bones[3] = pb.Spine3?.Original;
        bones[4] = pb.Neck;
        bones[5] = pb.Head?.Original;

        var shoulders = pb.Shoulders;
        var upperarms = pb.Upperarms;
        var forearms = pb.Forearms;

        bones[6] = pb.LeftShoulder?.Original ?? (shoulders != null && shoulders.Length > 0 ? shoulders[0] : null);
        bones[7] = upperarms != null && upperarms.Length > 0 ? upperarms[0] : null;
        bones[8] = forearms != null && forearms.Length > 0 ? forearms[0] : null;
        bones[9] = pb.LeftPalm;

        bones[10] = pb.RightShoulder?.Original ?? (shoulders != null && shoulders.Length > 1 ? shoulders[1] : null);
        bones[11] = upperarms != null && upperarms.Length > 1 ? upperarms[1] : null;
        bones[12] = forearms != null && forearms.Length > 1 ? forearms[1] : null;
        bones[13] = pb.RightPalm;

        bones[14] = pb.LeftThigh1?.Original;
        bones[15] = pb.LeftThigh2?.Original;
        bones[16] = FindFootChild(bones[15], "Base HumanLFoot");

        bones[17] = pb.RightThigh1?.Original;
        bones[18] = pb.RightThigh2?.Original;
        bones[19] = FindFootChild(bones[18], "Base HumanRFoot");

        state.Bones = bones;
    }

    private static Transform FindFootChild(Transform calf, string expectedName)
    {
        if (calf == null)
        {
            return null;
        }

        var named = calf.Find(expectedName);
        if (named != null)
        {
            return named;
        }

        for (int i = 0; i < calf.childCount; i++)
        {
            var child = calf.GetChild(i);
            if (child != null && child.name.IndexOf("Foot", System.StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return child;
            }
        }

        return calf.childCount > 0 ? calf.GetChild(0) : null;
    }
}
