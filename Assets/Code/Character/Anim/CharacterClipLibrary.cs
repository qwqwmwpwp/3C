using System;
using UnityEngine;

namespace ThreeC.CharacterBehavior
{
    // 保存单条按归一化相位或秒读取的素材曲线。
    [Serializable]
    internal sealed class CharacterClipCurve
    {
        public string Name;
        public AnimationCurve Curve;
        public bool InSeconds;

        public float Evaluate(float phase, float clipSeconds) =>
            Mathf.Clamp01(Curve.Evaluate(InSeconds ? phase * clipSeconds : phase));
    }

    // 保存同一片段的命名曲线，并按其时间基准读取。
    [Serializable]
    internal sealed class CharacterClipCurves
    {
        public AnimationClip Clip;
        public CharacterClipCurve[] Curves;

        public CharacterClipCurve Find(string name)
        {
            if (Curves != null)
                foreach (var curve in Curves)
                    if (curve != null && curve.Name == name && curve.Curve != null && curve.Curve.length > 0) return curve;
            return null;
        }

        // 按片段的循环设置换算相位，并只读取请求的曲线。
        public bool TryRead(string name, double time, out float value)
        {
            value = 0f;
            var curve = Find(name);
            if (curve == null || !Clip || Clip.length <= 0f) return false;
            float phase = (float)(time / Clip.length);
            phase = Clip.isLooping ? Mathf.Repeat(phase, 1f) : Mathf.Clamp01(phase);
            value = curve.Evaluate(phase, Clip.length);
            return true;
        }
    }

    // 保存可见片段的原始曲线与按动作规则筛选后的足部地面贡献。
    internal readonly struct CharacterCurveSample
    {
        public readonly float Value, Coverage; // 权重值以及具有该曲线的混合贡献比例。
        public readonly float GroundValue, AnimationOnlyWeight;
        public bool GroundBlocked => Mathf.Approximately(AnimationOnlyWeight, 1f);
        public float CoveredValue => Coverage > 0f ? Mathf.Clamp01(Value / Coverage) : 0f;

        // 分别保留原始曲线、地面曲线和禁止贴地的动作覆盖率。
        public CharacterCurveSample(float value, float coverage, float groundValue, float animationOnlyWeight)
        {
            Value = Mathf.Clamp01(value);
            Coverage = Mathf.Clamp01(coverage);
            GroundValue = Mathf.Clamp01(groundValue);
            AnimationOnlyWeight = Mathf.Clamp01(animationOnlyWeight);
        }

        // 使用与骨姿相同的层权重交接原始曲线和地面贡献。
        public static CharacterCurveSample Blend(in CharacterCurveSample from, in CharacterCurveSample to, float weight) =>
            new CharacterCurveSample(Mathf.Lerp(from.Value, to.Value, weight), Mathf.Lerp(from.Coverage, to.Coverage, weight),
                Mathf.Lerp(from.GroundValue, to.GroundValue, weight), Mathf.Lerp(from.AnimationOnlyWeight, to.AnimationOnlyWeight, weight));
    }

    // 保存烘焙播放状态与素材配方，并按当前素材计算可播放时长。
    [Serializable]
    internal sealed class CharacterClipState
    {
        public string Path;
        public AnimationClip Clip;
        public int Layer;
        public float Speed = 1f;
        [HideInInspector] public CharacterMotionBlend Blend;
        internal float? Seconds => !Clip ? (float?)null : Blend.Second ? Blend.Seconds : Clip.length;

        // 按当前片段、循环标记及播放速率核对一次播放资格并返回主素材身份。
        internal int OneShotClipId(out float seconds)
        {
            seconds = Seconds ?? 0f;
            return seconds > 0f && Speed > 0f && !(Blend.Second ? Blend.Loop : Clip.isLooping) ? Clip.GetInstanceID() : 0;
        }

        internal bool MatchesTrack(CharacterMotionTrack track, AnimationClip actual)
        {
            if (!actual || actual != track.Clip || (bool)Blend.Second != track.Mixed) return false;
            return !track.Mixed || Blend.Loop == track.Loop && Mathf.Approximately(Blend.Seconds, track.Seconds) &&
                Mathf.Approximately(Blend.FirstPhase, track.FirstPhase) && Mathf.Approximately(Blend.SecondPhase, track.SecondPhase);
        }
    }

    [Serializable]
    internal sealed class CharacterClipLayer
    {
        public AvatarMask Mask;
        public bool Additive;
        public float Weight;
        public string DefaultState;
    }

    // 保存数据组烘焙后的播放状态、上下身遮罩和命名曲线。
    [Serializable]
    internal sealed class CharacterClipLibrary
    {
        public CharacterClipLayer[] Layers;
        public CharacterClipState[] States;
        public CharacterClipCurves[] Clips;
        public bool HasBodyMasks()
        {
            if (Layers?.Length != 2 || Layers[0] == null || Layers[1] == null || Layers[0].Additive || Layers[1].Additive) return false;
            var legs = Layers[0].Mask;
            var arms = Layers[1].Mask;
            if (!legs || !arms || !legs.GetHumanoidBodyPartActive(AvatarMaskBodyPart.Root) ||
                !legs.GetHumanoidBodyPartActive(AvatarMaskBodyPart.LeftLeg) || !legs.GetHumanoidBodyPartActive(AvatarMaskBodyPart.RightLeg) ||
                !arms.GetHumanoidBodyPartActive(AvatarMaskBodyPart.LeftArm) || !arms.GetHumanoidBodyPartActive(AvatarMaskBodyPart.RightArm)) return false;
            for (var part = AvatarMaskBodyPart.Root; part < AvatarMaskBodyPart.LastBodyPart; part++)
                if (legs.GetHumanoidBodyPartActive(part) == arms.GetHumanoidBodyPartActive(part)) return false;
            return true;
        }
        public bool Ready => Layers?.Length == 2 && States?.Length > 0 && Clips?.Length > 0;
    }
}
