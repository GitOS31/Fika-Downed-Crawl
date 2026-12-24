using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;
using UnityEngine;

namespace FikaDownedCrawl.Managers;

/// <summary>
/// Loads and samples the Blender-authored 20-bone Warzone DBNO animation clips
/// (Collapse, Seated Idle, Seated Foot+Hand Scoot) embedded inside FikaDownedCrawl.dll.
/// Zero per-frame heap allocations during sampling.
/// </summary>
public static class BlenderClipPlayer
{
    public const int BoneCount = 20;

    // Ordered strictly parent-before-child so top-down world rotation application is exact
    public static readonly string[] BoneNames =
    [
        "Pelvis",
        "Spine1",
        "Spine2",
        "Spine3",
        "Neck",
        "Head",
        "L_Clavicle",
        "L_UpperArm",
        "L_Forearm",
        "L_Hand",
        "R_Clavicle",
        "R_UpperArm",
        "R_Forearm",
        "R_Hand",
        "L_Thigh",
        "L_Calf",
        "L_Foot",
        "R_Thigh",
        "R_Calf",
        "R_Foot",
    ];

    public sealed class BakedFrame
    {
        public Vector3 PelvisOffset;
        public Quaternion[] BoneDeltas; // length == BoneCount
    }

    public sealed class BakedClip
    {
        public float Fps;
        public bool Loop;
        public float Duration;
        public BakedFrame[] Frames;
    }

    public static BakedClip CollapseClip { get; private set; }
    public static BakedClip IdleClip { get; private set; }
    public static BakedClip CrawlClip { get; private set; }
    public static bool IsLoaded { get; private set; }

    private const string ResourceName = "FikaDownedCrawl.Assets.warzone_downed_clips.json";

    public static void EnsureLoaded()
    {
        if (IsLoaded)
        {
            return;
        }

        try
        {
            var asm = Assembly.GetExecutingAssembly();
            using var stream = asm.GetManifestResourceStream(ResourceName);
            if (stream == null)
            {
                Plugin.LogSource?.LogError($"[FikaDownedCrawl] Embedded animation resource not found: {ResourceName}");
                return;
            }

            using var reader = new StreamReader(stream);
            string json = reader.ReadToEnd();
            using var doc = JsonDocument.Parse(json);

            if (!doc.RootElement.TryGetProperty("clips", out var clipsObj))
            {
                Plugin.LogSource?.LogError("[FikaDownedCrawl] Invalid warzone_downed_clips.json: missing 'clips'.");
                return;
            }

            CollapseClip = ParseClip(clipsObj.GetProperty("collapse"));
            IdleClip = ParseClip(clipsObj.GetProperty("idle"));
            CrawlClip = ParseClip(clipsObj.GetProperty("crawl"));
            IsLoaded = CollapseClip != null && IdleClip != null && CrawlClip != null;

            Plugin.LogSource?.LogInfo(
                $"[FikaDownedCrawl] Loaded Blender Warzone DBNO clips (Collapse={CollapseClip?.Frames.Length}f, Idle={IdleClip?.Frames.Length}f, Scoot/Crawl={CrawlClip?.Frames.Length}f)."
            );
        }
        catch (Exception ex)
        {
            Plugin.LogSource?.LogError($"[FikaDownedCrawl] Failed to load Blender animation clips: {ex}");
        }
    }

    private static BakedClip ParseClip(JsonElement clipEl)
    {
        float fps = clipEl.GetProperty("fps").GetSingle();
        bool loop = clipEl.GetProperty("loop").GetBoolean();
        var framesEl = clipEl.GetProperty("frames");
        int count = framesEl.GetArrayLength();
        var frames = new BakedFrame[count];

        int idx = 0;
        foreach (var fEl in framesEl.EnumerateArray())
        {
            var po = fEl.GetProperty("pelvisOffset");
            var pelvisOffset = new Vector3(
                po[0].GetSingle(),
                po[1].GetSingle(),
                po[2].GetSingle()
            );

            var bonesEl = fEl.GetProperty("bones");
            var deltas = new Quaternion[BoneCount];
            for (int b = 0; b < BoneCount; b++)
            {
                if (bonesEl.TryGetProperty(BoneNames[b], out var qEl))
                {
                    var q = new Quaternion(
                        qEl[0].GetSingle(),
                        qEl[1].GetSingle(),
                        qEl[2].GetSingle(),
                        qEl[3].GetSingle()
                    );
                    deltas[b] = Quaternion.Normalize(q);
                }
                else
                {
                    deltas[b] = Quaternion.identity;
                }
            }

            frames[idx++] = new BakedFrame
            {
                PelvisOffset = pelvisOffset,
                BoneDeltas = deltas,
            };
        }

        return new BakedClip
        {
            Fps = fps > 0f ? fps : 30f,
            Loop = loop,
            Duration = count > 1 ? (count - 1) / (fps > 0f ? fps : 30f) : 0.1f,
            Frames = frames,
        };
    }

    public static void SampleClip(BakedClip clip, float timeSeconds, out Vector3 pelvisOffset, Quaternion[] outDeltas)
    {
        if (clip == null || clip.Frames == null || clip.Frames.Length == 0)
        {
            pelvisOffset = Vector3.zero;
            for (int i = 0; i < BoneCount; i++)
            {
                outDeltas[i] = Quaternion.identity;
            }

            return;
        }

        int lastIdx = clip.Frames.Length - 1;
        float exactFrame = timeSeconds * clip.Fps;

        if (clip.Loop && lastIdx > 0)
        {
            exactFrame %= lastIdx;
            if (exactFrame < 0f)
            {
                exactFrame += lastIdx;
            }
        }
        else
        {
            exactFrame = Mathf.Clamp(exactFrame, 0f, lastIdx);
        }

        int i0 = Mathf.FloorToInt(exactFrame);
        int i1 = Mathf.Min(i0 + 1, lastIdx);
        float frac = exactFrame - i0;

        var f0 = clip.Frames[i0];
        var f1 = clip.Frames[i1];

        pelvisOffset = Vector3.Lerp(f0.PelvisOffset, f1.PelvisOffset, frac);
        for (int b = 0; b < BoneCount; b++)
        {
            outDeltas[b] = Quaternion.Slerp(f0.BoneDeltas[b], f1.BoneDeltas[b], frac);
        }
    }
}
