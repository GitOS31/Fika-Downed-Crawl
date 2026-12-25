using System;
using System.IO;
using System.Reflection;
using System.Text.Json;
using UnityEngine;

namespace FikaDownedCrawl.Managers;

/// <summary>
/// Loads and samples Blender-authored geometric 3D bone direction vectors + Pelvis/Chest bases
/// (Collapse, Seated Idle, Seated Foot+Hand Scoot) embedded inside FikaDownedCrawl.dll.
/// Because we export pure 3D target directions rather than bone-local Euler/Quaternions,
/// Tarkov's 3dsMax Biped local bone axes and rifle-holding stances NEVER distort the pose!
/// </summary>
public static class BlenderClipPlayer
{
    public const int DirCount = 18;

    public const int IdxPelvis = 0;
    public const int IdxSpine1 = 1;
    public const int IdxSpine2 = 2;
    public const int IdxSpine3 = 3;
    public const int IdxNeck = 4;
    public const int IdxHead = 5;
    public const int IdxLUpperArm = 6;
    public const int IdxLForearm = 7;
    public const int IdxLHand = 8;
    public const int IdxRUpperArm = 9;
    public const int IdxRForearm = 10;
    public const int IdxRHand = 11;
    public const int IdxLThigh = 12;
    public const int IdxLCalf = 13;
    public const int IdxLFoot = 14;
    public const int IdxRThigh = 15;
    public const int IdxRCalf = 16;
    public const int IdxRFoot = 17;

    public static readonly string[] DirBoneNames =
    [
        "Pelvis", "Spine1", "Spine2", "Spine3", "Neck", "Head",
        "L_UpperArm", "L_Forearm", "L_Hand",
        "R_UpperArm", "R_Forearm", "R_Hand",
        "L_Thigh", "L_Calf", "L_Foot",
        "R_Thigh", "R_Calf", "R_Foot",
    ];

    public sealed class BakedFrame
    {
        public Vector3 PelvisPos;
        public Vector3 PelvisUp;
        public Vector3 PelvisRight;
        public Vector3 ChestUp;
        public Vector3 ChestRight;
        public Vector3[] Dirs; // length == DirCount
    }

    public sealed class SampledPose
    {
        public Vector3 PelvisPos;
        public Vector3 PelvisUp;
        public Vector3 PelvisRight;
        public Vector3 ChestUp;
        public Vector3 ChestRight;
        public readonly Vector3[] Dirs = new Vector3[DirCount];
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
                $"[FikaDownedCrawl] Loaded Blender geometric clips v3 (Collapse={CollapseClip?.Frames.Length}f, Idle={IdleClip?.Frames.Length}f, Scoot={CrawlClip?.Frames.Length}f)."
            );
        }
        catch (Exception ex)
        {
            Plugin.LogSource?.LogError($"[FikaDownedCrawl] Failed to load Blender animation clips: {ex}");
        }
    }

    private static Vector3 ReadVec3(JsonElement el) =>
        new(el[0].GetSingle(), el[1].GetSingle(), el[2].GetSingle());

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
            var dirsEl = fEl.GetProperty("dirs");
            var dirs = new Vector3[DirCount];
            for (int b = 0; b < DirCount; b++)
            {
                dirs[b] = dirsEl.TryGetProperty(DirBoneNames[b], out var vEl)
                    ? ReadVec3(vEl).normalized
                    : Vector3.up;
            }

            frames[idx++] = new BakedFrame
            {
                PelvisPos = ReadVec3(fEl.GetProperty("pelvisPos")),
                PelvisUp = ReadVec3(fEl.GetProperty("pelvisUp")).normalized,
                PelvisRight = ReadVec3(fEl.GetProperty("pelvisRight")).normalized,
                ChestUp = ReadVec3(fEl.GetProperty("chestUp")).normalized,
                ChestRight = ReadVec3(fEl.GetProperty("chestRight")).normalized,
                Dirs = dirs,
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

    public static void SampleClip(BakedClip clip, float timeSeconds, SampledPose target)
    {
        if (clip == null || clip.Frames == null || clip.Frames.Length == 0)
        {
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

        target.PelvisPos = Vector3.Lerp(f0.PelvisPos, f1.PelvisPos, frac);
        target.PelvisUp = Vector3.Slerp(f0.PelvisUp, f1.PelvisUp, frac).normalized;
        target.PelvisRight = Vector3.Slerp(f0.PelvisRight, f1.PelvisRight, frac).normalized;
        target.ChestUp = Vector3.Slerp(f0.ChestUp, f1.ChestUp, frac).normalized;
        target.ChestRight = Vector3.Slerp(f0.ChestRight, f1.ChestRight, frac).normalized;

        for (int b = 0; b < DirCount; b++)
        {
            target.Dirs[b] = Vector3.Slerp(f0.Dirs[b], f1.Dirs[b], frac).normalized;
        }
    }

    public static void BlendPoses(SampledPose a, SampledPose b, float t, SampledPose output)
    {
        output.PelvisPos = Vector3.Lerp(a.PelvisPos, b.PelvisPos, t);
        output.PelvisUp = Vector3.Slerp(a.PelvisUp, b.PelvisUp, t).normalized;
        output.PelvisRight = Vector3.Slerp(a.PelvisRight, b.PelvisRight, t).normalized;
        output.ChestUp = Vector3.Slerp(a.ChestUp, b.ChestUp, t).normalized;
        output.ChestRight = Vector3.Slerp(a.ChestRight, b.ChestRight, t).normalized;

        for (int i = 0; i < DirCount; i++)
        {
            output.Dirs[i] = Vector3.Slerp(a.Dirs[i], b.Dirs[i], t).normalized;
        }
    }
}
