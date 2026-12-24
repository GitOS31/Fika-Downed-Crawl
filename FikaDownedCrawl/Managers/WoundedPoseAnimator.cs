using System.Collections.Generic;
using EFT;
using Fika.Core.Main.Components;
using Fika.Core.Main.Players;
using UnityEngine;

namespace FikaDownedCrawl.Managers;

/// <summary>
/// Applies a procedural Warzone-style DBNO / Wounded posture and one-arm crawl animation
/// in LateUpdate (post-Animator) to all downed human players (both local body and ObservedPlayer teammates):
/// - Body rolled slightly onto left hip with upper chest propped off the ground (not flat tactical prone)
/// - Left arm folded tightly across abdomen/chest clutching the wound with subtle pain tremor
/// - Right arm braced on the ground when stationary, or executing a heavy one-arm reach-and-drag pull when crawling
/// - Asymmetric injured legs dragging behind + heavy ragged breathing on chest/neck/head
/// </summary>
public static class WoundedPoseAnimator
{
    private sealed class PoseState
    {
        public float Blend;
        public float BreathPhase;
        public float DragPhase;
        public Vector3 LastPos;
        public bool HasLastPos;
        public float SmoothedCrawlFactor;
    }

    private static readonly Dictionary<string, PoseState> States = new();

    public static void ClearAll()
    {
        States.Clear();
    }

    public static void ResetPlayer(FikaPlayer player)
    {
        if (player != null && !string.IsNullOrEmpty(player.ProfileId))
        {
            States.Remove(player.ProfileId);
        }
    }

    public static float GetLocalDragPhase(string profileId)
    {
        if (!string.IsNullOrEmpty(profileId) && States.TryGetValue(profileId, out var s))
        {
            return s.DragPhase;
        }

        return 0f;
    }

    public static float GetLocalCrawlFactor(string profileId)
    {
        if (!string.IsNullOrEmpty(profileId) && States.TryGetValue(profileId, out var s))
        {
            return s.SmoothedCrawlFactor;
        }

        return 0f;
    }

    /// <summary>
    /// Called every LateUpdate after Unity's Animator evaluates, so our Warzone wounded skeleton offsets
    /// layer cleanly on top of EFT's skeleton for every downed human player.
    /// </summary>
    public static void LateUpdateAll()
    {
        if (!ModConfig.Enabled.Value || !ModConfig.WarzoneWoundedPose.Value)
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

            if (!player.Downed)
            {
                if (States.TryGetValue(player.ProfileId, out var fading))
                {
                    fading.Blend = Mathf.MoveTowards(fading.Blend, 0f, dt * 3.2f);
                    if (fading.Blend <= 0.005f)
                    {
                        States.Remove(player.ProfileId);
                    }
                    else
                    {
                        ApplySkeletonPose(player, fading);
                    }
                }

                continue;
            }

            if (!States.TryGetValue(player.ProfileId, out var state))
            {
                state = new PoseState
                {
                    Blend = 0f,
                    BreathPhase = UnityEngine.Random.Range(0f, 6.28f),
                    DragPhase = 0f,
                    HasLastPos = false,
                };
                States[player.ProfileId] = state;
            }

            state.Blend = Mathf.MoveTowards(state.Blend, 1f, dt * 2.4f);

            // Detect real horizontal crawling speed
            var pos = player.Transform != null ? player.Transform.position : player.transform.position;
            float horizSpeed = 0f;
            if (state.HasLastPos)
            {
                var delta = pos - state.LastPos;
                delta.y = 0f;
                horizSpeed = delta.magnitude / dt;
            }

            state.LastPos = pos;
            state.HasLastPos = true;

            float targetCrawl = Mathf.Clamp01(horizSpeed / 0.35f);
            if (player.IsYourPlayer)
            {
                float ih = Input.GetAxisRaw("Horizontal");
                float iv = Input.GetAxisRaw("Vertical");
                if (Mathf.Abs(ih) > 0.05f || Mathf.Abs(iv) > 0.05f)
                {
                    targetCrawl = Mathf.Max(targetCrawl, 0.85f);
                }
            }

            state.SmoothedCrawlFactor = Mathf.Lerp(state.SmoothedCrawlFactor, targetCrawl, dt * 6f);
            state.BreathPhase += dt * (2.3f + state.SmoothedCrawlFactor * 1.4f);

            if (state.SmoothedCrawlFactor > 0.08f)
            {
                state.DragPhase += dt * (2.4f + state.SmoothedCrawlFactor * 2.2f);
            }

            ApplySkeletonPose(player, state);
        }
    }

    private static void ApplySkeletonPose(FikaPlayer player, PoseState state)
    {
        var bones = player.PlayerBones;
        if (bones == null)
        {
            return;
        }

        var rootTf = player.Transform?.Original ?? player.transform;
        if (rootTf == null)
        {
            return;
        }

        Vector3 right = rootTf.right;
        Vector3 up = rootTf.up;
        Vector3 forward = rootTf.forward;

        float b = state.Blend;
        float crawl = state.SmoothedCrawlFactor;
        float breath = Mathf.Sin(state.BreathPhase);
        float breathSharp = Mathf.Pow(0.5f + 0.5f * breath, 2f) - 0.5f;
        float pullSin = Mathf.Sin(state.DragPhase);
        float pullCos = Mathf.Cos(state.DragPhase);
        float tremor = Mathf.Sin(Time.time * 13.5f) * 1.4f;

        // 1. Pelvis: roll body onto left hip (~24 deg) so soldier is slumped sideways like Warzone DBNO
        var pelvis = bones.Pelvis?.Original;
        if (pelvis != null)
        {
            float hipRoll = (-24f + pullSin * 6f * crawl) * b;
            pelvis.Rotate(forward, hipRoll, Space.World);
        }

        // 2. Spine1 + Ribcage + Spine3: prop upper chest upward off ground & twist into injured hunch + ragged breathing
        float heavePitch = (-22f + breathSharp * 4.5f + pullCos * 6f * crawl) * b;
        float torsoYaw = (16f + pullSin * 11f * crawl) * b;
        float torsoRoll = (-8f + pullCos * 5f * crawl) * b;

        if (bones.Spine1 != null)
        {
            bones.Spine1.Rotate(right, heavePitch * 0.40f, Space.World);
            bones.Spine1.Rotate(up, torsoYaw * 0.45f, Space.World);
            bones.Spine1.Rotate(forward, torsoRoll * 0.50f, Space.World);
        }

        var ribcage = bones.Ribcage?.Original;
        if (ribcage != null)
        {
            ribcage.Rotate(right, heavePitch * 0.35f, Space.World);
            ribcage.Rotate(up, torsoYaw * 0.35f, Space.World);
        }

        var spine3 = bones.Spine3?.Original;
        if (spine3 != null)
        {
            spine3.Rotate(right, heavePitch * 0.25f, Space.World);
            spine3.Rotate(up, torsoYaw * 0.20f, Space.World);
            spine3.Rotate(forward, torsoRoll * 0.50f, Space.World);
        }

        // 3. Neck & Head (3rd-person only — leave local player's head alone so 1st-person aim/camera stays smooth)
        if (!player.IsYourPlayer)
        {
            if (bones.Neck != null)
            {
                bones.Neck.Rotate(right, (14f - pullCos * 6f * crawl + breath * 2.5f) * b, Space.World);
                bones.Neck.Rotate(forward, (-12f + tremor * 0.4f) * b, Space.World);
            }

            var head = bones.Head?.Original;
            if (head != null)
            {
                head.Rotate(right, (10f + breath * 2f) * b, Space.World);
                head.Rotate(forward, -10f * b, Space.World);
            }
        }

        // 4. Arms: Left arm clutches stomach/chest wound; Right arm braces ground & performs Warzone one-arm drag!
        var upperarms = bones.Upperarms;
        var forearms = bones.Forearms;

        if (upperarms != null && upperarms.Length >= 2)
        {
            // LEFT UPPER ARM: pulled tightly across gut/chest clutching the wound
            var leftUpper = upperarms[0];
            if (leftUpper != null)
            {
                leftUpper.Rotate(up, (46f + tremor) * b, Space.World);
                leftUpper.Rotate(right, (30f + breath * 3f) * b, Space.World);
                leftUpper.Rotate(forward, -16f * b, Space.World);
            }

            // RIGHT UPPER ARM: braced forward-down when idle; heavy reach-and-pull drag when crawling
            var rightUpper = upperarms[1];
            if (rightUpper != null)
            {
                float dragReach = Mathf.Lerp(12f, -38f * pullSin + 10f, crawl);
                float dragOut = Mathf.Lerp(-24f, -18f + 16f * pullCos, crawl);
                rightUpper.Rotate(right, dragReach * b, Space.World);
                rightUpper.Rotate(up, dragOut * b, Space.World);
                rightUpper.Rotate(forward, (18f + 10f * pullCos * crawl) * b, Space.World);
            }
        }

        if (forearms != null && forearms.Length >= 2)
        {
            // LEFT FOREARM: bent sharply across abdomen gripping the wound
            var leftFore = forearms[0];
            if (leftFore != null)
            {
                leftFore.Rotate(up, (66f + tremor * 1.2f) * b, Space.World);
                leftFore.Rotate(right, 22f * b, Space.World);
            }

            // RIGHT FOREARM: extends during reach, bends hard during drag pull
            var rightFore = forearms[1];
            if (rightFore != null)
            {
                float elbowBend = Mathf.Lerp(-36f, -22f - 34f * Mathf.Clamp01(pullSin), crawl);
                rightFore.Rotate(up, elbowBend * b, Space.World);
                rightFore.Rotate(right, (14f - 14f * pullCos * crawl) * b, Space.World);
            }
        }

        // 5. Legs: asymmetric wounded leg splay / limp drag behind
        var leftThigh = bones.LeftThigh1?.Original;
        if (leftThigh != null)
        {
            leftThigh.Rotate(right, (-18f + 7f * pullSin * crawl) * b, Space.World);
            leftThigh.Rotate(forward, -14f * b, Space.World);
        }

        var leftCalf = bones.LeftThigh2?.Original;
        if (leftCalf != null)
        {
            leftCalf.Rotate(right, (28f - 8f * pullSin * crawl) * b, Space.World);
        }

        var rightThigh = bones.RightThigh1?.Original;
        if (rightThigh != null)
        {
            rightThigh.Rotate(right, (8f - 6f * pullSin * crawl) * b, Space.World);
            rightThigh.Rotate(forward, 12f * b, Space.World);
        }
    }
}
