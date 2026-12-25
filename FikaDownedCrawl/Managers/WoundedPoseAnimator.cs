using System;
using System.Collections.Generic;
using EFT;
using Fika.Core.Main.Players;
using UnityEngine;

namespace FikaDownedCrawl.Managers;

/// <summary>
/// Applies our Blender 4.2 LTS Warzone DBNO animations (Collapse -> Seated Idle <-> Seated Foot+Hand Scoot)
/// to Tarkov's real PMC skeleton directly inside Player.LateUpdate Postfix (AFTER EFT's Animator & IK finish!).
///
/// Uses live geometric vector alignment (Quaternion.FromToRotation on live child-parent vectors + Pelvis/Chest
/// orthonormal basis lock + hard floor-contact clamp) so:
///   - ZERO dependence on Tarkov's 3dsMax Biped local bone axes
///   - ZERO distortion from rifle-holding or prone Animator stances
///   - ZERO limbs sinking below the ground!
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
        public int LastFrameUpdated = -1;

        public Transform Pelvis;
        public Transform Spine1;
        public Transform Spine2;
        public Transform Spine3;
        public Transform Neck;
        public Transform Head;

        public Transform LUpperArm;
        public Transform LForearm;
        public Transform LHand;

        public Transform RUpperArm;
        public Transform RForearm;
        public Transform RHand;

        public Transform LThigh;
        public Transform LCalf;
        public Transform LFoot;
        public Transform LToe;

        public Transform RThigh;
        public Transform RCalf;
        public Transform RFoot;
        public Transform RToe;
    }

    private static readonly Dictionary<string, PlayerAnimState> States = new();
    private static readonly BlenderClipPlayer.SampledPose PoseA = new();
    private static readonly BlenderClipPlayer.SampledPose PoseB = new();
    private static readonly BlenderClipPlayer.SampledPose FinalPose = new();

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
                st.HasLastPos = false;
            }
        }
    }

    public static float GetLocalDragPhase(string profileId)
    {
        if (!string.IsNullOrEmpty(profileId) && States.TryGetValue(profileId, out var s))
        {
            return s.CrawlTime * Mathf.PI;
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

    /// <summary>
    /// Invoked from Player.LateUpdate Postfix (after EFT Animator, ProceduralWeaponAnimation, and IK finish)
    /// so nothing in EFT can overwrite or twist the Blender pose!
    /// </summary>
    public static void ApplyAfterPlayerLateUpdate(FikaPlayer player)
    {
        if (!ModConfig.Enabled.Value || !ModConfig.WarzoneWoundedPose.Value || player == null || player.IsAI)
        {
            return;
        }

        string profileId = player.ProfileId;
        if (string.IsNullOrEmpty(profileId))
        {
            return;
        }

        BlenderClipPlayer.EnsureLoaded();
        if (!BlenderClipPlayer.IsLoaded)
        {
            return;
        }

        if (!States.TryGetValue(profileId, out var state))
        {
            if (!player.Downed)
            {
                return;
            }

            state = new PlayerAnimState();
            States[profileId] = state;
        }

        // Prevent double-advancing timers if called twice in the same Unity frame
        int frame = Time.frameCount;
        float dt = (state.LastFrameUpdated == frame) ? 0f : Mathf.Clamp(Time.deltaTime, 0.001f, 0.1f);
        state.LastFrameUpdated = frame;

        if (!player.Downed)
        {
            if (state.Blend <= 0.005f)
            {
                state.CollapseTime = 0f;
                state.CollapseDone = false;
                state.MoveBlend = 0f;
                state.HasLastPos = false;
                return;
            }

            state.Blend = Mathf.MoveTowards(state.Blend, 0f, dt * 4.0f);
            if (state.Blend <= 0.005f)
            {
                return;
            }
        }
        else
        {
            state.Blend = Mathf.MoveTowards(state.Blend, 1f, dt * 5.0f);
        }

        if (state.Pelvis == null)
        {
            ResolveBones(player, state);
            if (state.Pelvis == null)
            {
                return;
            }
        }

        var rootTf = player.Transform?.Original ?? player.transform;
        if (rootTf == null)
        {
            return;
        }

        // Measure actual horizontal movement to blend smoothly between Seated Idle <-> Seated Foot+Hand Scoot
        if (dt > 0f && player.Downed)
        {
            Vector3 pos = rootTf.position;
            float horizSpeed = 0f;
            if (state.HasLastPos)
            {
                Vector3 d = pos - state.LastPos;
                d.y = 0f;
                horizSpeed = d.magnitude / dt;
            }

            state.LastPos = pos;
            state.HasLastPos = true;

            float targetMove = Mathf.Clamp01(horizSpeed / 0.18f);
            if (player.IsYourPlayer)
            {
                float ih = Input.GetAxisRaw("Horizontal");
                float iv = Input.GetAxisRaw("Vertical");
                if (Mathf.Abs(ih) > 0.05f || Mathf.Abs(iv) > 0.05f)
                {
                    targetMove = 1.0f;
                }
            }

            state.MoveBlend = Mathf.Lerp(state.MoveBlend, targetMove, dt * 7.0f);

            if (!state.CollapseDone)
            {
                state.CollapseTime += dt;
                if (state.CollapseTime >= BlenderClipPlayer.CollapseClip.Duration || state.MoveBlend > 0.35f)
                {
                    state.CollapseDone = true;
                }
            }

            state.IdleTime += dt;
            state.CrawlTime += dt * (0.85f + 0.50f * state.MoveBlend);
        }

        // Sample Blender geometric pose (Collapse -> Seated Idle <-> Seated Scoot)
        if (!state.CollapseDone)
        {
            float remain = BlenderClipPlayer.CollapseClip.Duration - state.CollapseTime;
            BlenderClipPlayer.SampleClip(BlenderClipPlayer.CollapseClip, state.CollapseTime, FinalPose);
            if (remain < 0.22f)
            {
                float t = 1f - Mathf.Clamp01(remain / 0.22f);
                BlenderClipPlayer.SampleClip(BlenderClipPlayer.IdleClip, state.IdleTime, PoseB);
                BlenderClipPlayer.BlendPoses(FinalPose, PoseB, t, FinalPose);
            }
        }
        else if (state.MoveBlend <= 0.01f)
        {
            BlenderClipPlayer.SampleClip(BlenderClipPlayer.IdleClip, state.IdleTime, FinalPose);
        }
        else if (state.MoveBlend >= 0.99f)
        {
            BlenderClipPlayer.SampleClip(BlenderClipPlayer.CrawlClip, state.CrawlTime, FinalPose);
        }
        else
        {
            BlenderClipPlayer.SampleClip(BlenderClipPlayer.IdleClip, state.IdleTime, PoseA);
            BlenderClipPlayer.SampleClip(BlenderClipPlayer.CrawlClip, state.CrawlTime, PoseB);
            BlenderClipPlayer.BlendPoses(PoseA, PoseB, state.MoveBlend, FinalPose);
        }

        ApplyGeometricPose(player, state, rootTf, FinalPose, state.Blend);
    }

    private static void ApplyGeometricPose(
        FikaPlayer player,
        PlayerAnimState s,
        Transform rootTf,
        BlenderClipPlayer.SampledPose pose,
        float blend)
    {
        // Pure yaw-only grounded character frame (immune to Tarkov's prone root pitch!)
        Quaternion rootYaw = Quaternion.Euler(0f, rootTf.eulerAngles.y, 0f);
        float groundY = rootTf.position.y;
        Vector3 groundOrigin = new Vector3(rootTf.position.x, groundY, rootTf.position.z);

        // 1. Place Pelvis at exact Blender height above ground (Seated Idle/Scoot: ~0.15m..0.19m above floor)
        Vector3 targetPelvisWorld = groundOrigin + rootYaw * pose.PelvisPos;
        s.Pelvis.position = Vector3.Lerp(s.Pelvis.position, targetPelvisWorld, blend);

        // 2. Align Pelvis orthonormal basis (Up = Pelvis->Spine1, Right = LThigh->RThigh)
        if (s.Spine1 != null && s.LThigh != null && s.RThigh != null)
        {
            Vector3 curUp = s.Spine1.position - s.Pelvis.position;
            Vector3 curRight = s.RThigh.position - s.LThigh.position;
            AlignBasis(s.Pelvis, curRight, curUp, rootYaw * pose.PelvisRight, rootYaw * pose.PelvisUp, blend);
        }

        // 3. Align Spine chain top-down
        AlignBoneToChildDir(s.Spine1, s.Spine2, rootYaw * pose.Dirs[BlenderClipPlayer.IdxSpine1], blend);
        AlignBoneToChildDir(s.Spine2, s.Spine3, rootYaw * pose.Dirs[BlenderClipPlayer.IdxSpine2], blend);
        AlignBoneToChildDir(s.Spine3, s.Neck, rootYaw * pose.Dirs[BlenderClipPlayer.IdxSpine3], blend);

        // Lock Chest twist so shoulders face cleanly forward-twisted like Blender (never backwards!)
        if (s.Spine3 != null && s.Neck != null && s.LUpperArm != null && s.RUpperArm != null)
        {
            Vector3 curChestUp = s.Neck.position - s.Spine3.position;
            Vector3 curChestRight = s.RUpperArm.position - s.LUpperArm.position;
            AlignBasis(s.Spine3, curChestRight, curChestUp, rootYaw * pose.ChestRight, rootYaw * pose.ChestUp, blend);
        }

        // 4. Neck & Head (3rd-person only — leave local player's head free for 1st-person look)
        if (!player.IsYourPlayer)
        {
            AlignBoneToChildDir(s.Neck, s.Head, rootYaw * pose.Dirs[BlenderClipPlayer.IdxNeck], blend);
        }

        // 5. Left Arm (tightly clutching the abdomen wound!)
        AlignBoneToChildDir(s.LUpperArm, s.LForearm, rootYaw * pose.Dirs[BlenderClipPlayer.IdxLUpperArm], blend);
        AlignBoneToChildDir(s.LForearm, s.LHand, rootYaw * pose.Dirs[BlenderClipPlayer.IdxLForearm], blend);

        // 6. Right Arm (braced flat on the ground beside/behind right hip, stepping with scoot!)
        AlignBoneToChildDir(s.RUpperArm, s.RForearm, rootYaw * pose.Dirs[BlenderClipPlayer.IdxRUpperArm], blend);
        AlignBoneToChildDir(s.RForearm, s.RHand, rootYaw * pose.Dirs[BlenderClipPlayer.IdxRForearm], blend);

        // 7. Left Leg & Right Leg (knees bent UP, boots stepping & pushing/pulling cleanly on ground!)
        AlignBoneToChildDir(s.LThigh, s.LCalf, rootYaw * pose.Dirs[BlenderClipPlayer.IdxLThigh], blend);
        AlignBoneToChildDir(s.LCalf, s.LFoot, rootYaw * pose.Dirs[BlenderClipPlayer.IdxLCalf], blend);
        AlignBoneToChildDir(s.LFoot, s.LToe, rootYaw * pose.Dirs[BlenderClipPlayer.IdxLFoot], blend);

        AlignBoneToChildDir(s.RThigh, s.RCalf, rootYaw * pose.Dirs[BlenderClipPlayer.IdxRThigh], blend);
        AlignBoneToChildDir(s.RCalf, s.RFoot, rootYaw * pose.Dirs[BlenderClipPlayer.IdxRCalf], blend);
        AlignBoneToChildDir(s.RFoot, s.RToe, rootYaw * pose.Dirs[BlenderClipPlayer.IdxRFoot], blend);

        // 8. Hard floor-contact safety clamp: NEVER let pelvis, boots, knees, or right hand sink below groundY!
        float lowestY = s.Pelvis.position.y - 0.11f;
        if (s.LFoot != null) lowestY = Mathf.Min(lowestY, s.LFoot.position.y - 0.05f);
        if (s.RFoot != null) lowestY = Mathf.Min(lowestY, s.RFoot.position.y - 0.05f);
        if (s.RHand != null) lowestY = Mathf.Min(lowestY, s.RHand.position.y - 0.03f);

        if (lowestY < groundY)
        {
            s.Pelvis.position += Vector3.up * (groundY - lowestY);
        }
    }

    private static void AlignBasis(
        Transform boneTf,
        Vector3 curRight,
        Vector3 curUp,
        Vector3 tgtRight,
        Vector3 tgtUp,
        float blend)
    {
        if (boneTf == null || curRight.sqrMagnitude < 1e-6f || curUp.sqrMagnitude < 1e-6f)
        {
            return;
        }

        Vector3 cU = curUp.normalized;
        Vector3 cF = Vector3.Cross(curRight.normalized, cU); // Unity LH: Right x Up = Forward
        if (cF.sqrMagnitude < 1e-6f)
        {
            return;
        }

        cF.Normalize();

        Vector3 tU = tgtUp.normalized;
        Vector3 tF = Vector3.Cross(tgtRight.normalized, tU);
        if (tF.sqrMagnitude < 1e-6f)
        {
            return;
        }

        tF.Normalize();

        Quaternion curBasis = Quaternion.LookRotation(cF, cU);
        Quaternion tgtBasis = Quaternion.LookRotation(tF, tU);
        Quaternion delta = tgtBasis * Quaternion.Inverse(curBasis);
        Quaternion targetRot = delta * boneTf.rotation;

        boneTf.rotation = blend >= 0.999f ? targetRot : Quaternion.Slerp(boneTf.rotation, targetRot, blend);
    }

    private static void AlignBoneToChildDir(Transform boneTf, Transform childTf, Vector3 worldTargetDir, float blend)
    {
        if (boneTf == null || childTf == null || worldTargetDir.sqrMagnitude < 1e-6f)
        {
            return;
        }

        Vector3 curDir = childTf.position - boneTf.position;
        if (curDir.sqrMagnitude < 1e-6f)
        {
            return;
        }

        curDir.Normalize();
        Vector3 tgtDir = worldTargetDir.normalized;

        Quaternion align = Quaternion.FromToRotation(curDir, tgtDir);
        Quaternion targetRot = align * boneTf.rotation;

        boneTf.rotation = blend >= 0.999f ? targetRot : Quaternion.Slerp(boneTf.rotation, targetRot, blend);
    }

    private static void ResolveBones(FikaPlayer player, PlayerAnimState s)
    {
        var pb = player.PlayerBones;
        if (pb == null)
        {
            return;
        }

        s.Pelvis = pb.Pelvis?.Original;
        s.Spine1 = pb.Spine1;
        s.Spine2 = pb.Ribcage?.Original;
        s.Spine3 = pb.Spine3?.Original;
        s.Neck = pb.Neck;
        s.Head = pb.Head?.Original;

        var upperarms = pb.Upperarms;
        var forearms = pb.Forearms;

        s.LUpperArm = upperarms != null && upperarms.Length > 0 ? upperarms[0] : null;
        s.LForearm = forearms != null && forearms.Length > 0 ? forearms[0] : null;
        s.LHand = pb.LeftPalm;

        s.RUpperArm = upperarms != null && upperarms.Length > 1 ? upperarms[1] : null;
        s.RForearm = forearms != null && forearms.Length > 1 ? forearms[1] : null;
        s.RHand = pb.RightPalm;

        s.LThigh = pb.LeftThigh1?.Original;
        s.LCalf = pb.LeftThigh2?.Original;
        s.LFoot = FindChildByNameOrKeyword(s.LCalf, "Base HumanLFoot", "Foot");
        s.LToe = FindChildByNameOrKeyword(s.LFoot, "Base HumanLToe", "Toe");

        s.RThigh = pb.RightThigh1?.Original;
        s.RCalf = pb.RightThigh2?.Original;
        s.RFoot = FindChildByNameOrKeyword(s.RCalf, "Base HumanRFoot", "Foot");
        s.RToe = FindChildByNameOrKeyword(s.RFoot, "Base HumanRToe", "Toe");
    }

    private static Transform FindChildByNameOrKeyword(Transform parent, string expectedName, string keyword)
    {
        if (parent == null)
        {
            return null;
        }

        var named = parent.Find(expectedName);
        if (named != null)
        {
            return named;
        }

        for (int i = 0; i < parent.childCount; i++)
        {
            var child = parent.GetChild(i);
            if (child != null && child.name.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return child;
            }
        }

        return parent.childCount > 0 ? parent.GetChild(0) : null;
    }
}
