using System;
using UnityEngine;

namespace ThreeC.CharacterBehavior
{
    // 按动作用途调整脚部接触与步频的评分权重。
    [Serializable]
    internal sealed class GroundMatchWeights
    {
        // 保留本次装配的用途系数，避免后台评分读取正在编辑的共享资产。
        internal GroundMatchWeights Snapshot() => (GroundMatchWeights)MemberwiseClone();

        [Min(0f)] public float Contact = 1f, Pace = 1f, StopDistance = 1f;
    }

    // 保存脚部接触与步频的尺度和各动作用途的评分权重。
    [Serializable]
    internal sealed class GroundMatchTuning
    {
        [Min(0.001f)] public float ContactScale = 1f, PaceScale = 0.7071068f, StopDistanceScale = 0.5f;
        public GroundMatchWeights Start = new GroundMatchWeights(), Cycle = new GroundMatchWeights(),
            Turn = new GroundMatchWeights(), Stop = new GroundMatchWeights(), Transition = new GroundMatchWeights();

        // 固定模块的尺度和各用途权重，直到角色下一次装配。
        internal GroundMatchTuning Snapshot()
        {
            var copy = (GroundMatchTuning)MemberwiseClone();
            copy.Start = Start?.Snapshot();
            copy.Cycle = Cycle?.Snapshot();
            copy.Turn = Turn?.Snapshot();
            copy.Stop = Stop?.Snapshot();
            copy.Transition = Transition?.Snapshot();
            return copy;
        }

        // 固定整次查询的特征系数，同一组系数用于入点与续播。
        internal GroundMatchCost Profile(GroundMotionUse use)
        {
            var weights = use switch
            {
                GroundMotionUse.Start => Start, GroundMotionUse.Turn => Turn,
                GroundMotionUse.Stop => Stop, GroundMotionUse.Transition => Transition, _ => Cycle
            };
            return new GroundMatchCost
            {
                Contact = Factor(weights?.Contact, ContactScale, 1f),
                Pace = Factor(weights?.Pace, PaceScale, 0.7071068f),
                StopDistance = Factor(weights?.StopDistance, StopDistanceScale, 0.5f)
            };
        }

        // 将特征尺度转为平方误差乘数，并恢复无效序列化尺度。
        private static float Factor(float? weight, float scale, float fallback)
        {
            if (!(scale >= 0.001f) || float.IsInfinity(scale)) scale = fallback;
            return InputMath.NonNegative(weight ?? 1f, 1f) / (scale * scale);
        }
    }

    // 保存同一候选的姿势、轨迹、入场偏好及编辑器的特征分组诊断。
    internal struct GroundMatchCost
    {
        public float Contact, Pace, Entry, Features, StopDistance;
        internal bool MissingHistory, MissingPath;
#if UNITY_EDITOR
        internal GroundFeatureScoreBreakdown FeatureBreakdown;
        internal int MissingPathChannel;
        internal float MissingPathTime;
#endif
        public float Total => Contact + Pace + Entry + Features + StopDistance;
    }
}
