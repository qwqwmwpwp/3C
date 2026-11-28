using System;
using System.Text;
using UnityEngine;

namespace ThreeC.CharacterBehavior
{
    // 定义骨骼姿态的三个采样量。
    internal enum GroundFeatureKind { Position, Velocity, Heading }
    // 选择模型根、参考骨局部或仅以参考骨为原点的模型坐标。
    internal enum GroundFeatureSpace { Model, Bone, BoneOriginModelAxes }
    // 允许候选规则选择同一烘焙布局中的特征子集。
    [Flags] internal enum GroundFeatureGroups { Feet = 1, Body = 2, Hands = 4, Trajectory = 8, All = 15 }

    // 描述当前或历史骨骼的采样时刻、空间和误差系数。
    [Serializable] internal struct GroundFeatureChannel
    {
        public GroundFeatureKind Kind;
        public HumanBodyBones Bone, Reference;
        public GroundFeatureSpace Space;
        public GroundFeatureGroups Group;
        [Tooltip("动作时钟秒，零为当前，负值为过去。")] public float Time;
        [Min(0f)] public float Weight;
        [Min(0.0001f)] public float Scale;

        // 烘焙与运行时共用同一空间变换；速度源取位置，再在同一空间中差分。
        internal Vector3 Value(Vector3 position, Quaternion rotation, Vector3 origin, Quaternion basis) =>
            Quaternion.Inverse(basis) * (Kind == GroundFeatureKind.Heading ? rotation * Vector3.forward : position - origin);
    }

    // 按查询的动作用途选择轨迹通道，编号对应 GroundMotionUse 从 Cycle 起的顺序。
    [Flags] internal enum GroundPathUses { Cycle = 1, Start = 2, Turn = 4, Stop = 8, Transition = 16, All = 31 }

    // 指定入点水平坐标系内要比较的物理量。
    internal enum GroundPathKind { Position, Velocity, Facing }

    // 定义各动作用途在真实时间轴上所需的轨迹分量、可选性和归一化尺度。
    [Serializable] internal struct GroundPathChannel
    {
        public GroundPathUses Uses;
        public GroundPathKind Kind;
        [Tooltip("相对查询起点的秒数，负值为运动历史。")] public float Time;
        [Tooltip("缺少角色样本时全轮省略此通道。")] public bool Optional;
        [Min(0f)] public float Weight;
        [Min(0.0001f)] public float Scale;

        // 判断此通道是否参与指定用途的搜索。
        internal bool Applies(GroundMotionUse use) => Weight > 0f && use >= GroundMotionUse.Cycle &&
            use <= GroundMotionUse.Transition && ((int)Uses & (1 << ((int)use - 1))) != 0;
    }

    // 定义当前动作库烘焙与角色采样共享的有序特征布局。
    [CreateAssetMenu(menuName = "3C/地面匹配特征布局")]
    public sealed class GroundFeatureSchema : ScriptableObject
    {
#if UNITY_EDITOR
        // 标记已装配的角色搜索范围，使编辑器修改在下一批次重新生效。
        private void OnValidate() => GroundSearchLibraries.InvalidateBindings();
#endif
        [SerializeField, InspectorName("匹配通道")] internal GroundFeatureChannel[] Channels;
        [SerializeField, InspectorName("运动轨迹通道")] internal GroundPathChannel[] PathChannels;
    }

    // 将布局编译为纯值定义，检查指纹和所有可搜索轨道，共享整次查询的有效维度。
    internal sealed class GroundFeatureLayout
    {
        internal const int Version = 2, MaximumChannels = 32;
        internal readonly GroundFeatureChannel[] Channels;
        internal readonly string Fingerprint;
        internal readonly GroundPathChannel[] PathChannels;
        internal readonly uint Available;
        internal readonly string Status;
        internal readonly bool Active;

        // 轨道为空时仅编译烘焙配方，运行时要求每条有效轨道使用兼容布局。
        internal GroundFeatureLayout(GroundFeatureSchema schema, CharacterMotionTrack[] tracks = null)
        {
            Channels = schema && schema.Channels != null ? (GroundFeatureChannel[])schema.Channels.Clone() : Array.Empty<GroundFeatureChannel>();
            PathChannels = schema && schema.PathChannels != null ? (GroundPathChannel[])schema.PathChannels.Clone() : Array.Empty<GroundPathChannel>();
            if (Channels.Length == 0 && PathChannels.Length == 0) { Status = "动作库必须指定至少含一个通道的地面匹配特征布局"; return; }
            string issue = Validate();
            if (issue != null) { Status = issue; return; }
            var signature = new StringBuilder("ground-features/").Append(Version);
            for (int i = 0; i < Channels.Length; i++)
            {
                var c = Channels[i];
                signature.Append(FormattableString.Invariant($"/{(int)c.Kind},{(int)c.Bone},{(int)c.Reference},{(int)c.Space},{c.Time:R}"));
            }
            Fingerprint = Hash128.Compute(signature.ToString()).ToString();
            uint mask = Channels.Length == 32 ? uint.MaxValue : (1u << Channels.Length) - 1u;
            if (tracks != null)
            {
                foreach (var track in tracks)
                {
                    if (track == null || !track.ReadyForSearch) continue;
                    if (track.FeatureFingerprint != Fingerprint || track.FeatureValues?.Length != (long)Channels.Length * track.Poses.Length)
                    { Status = "布局与已烘焙采样不同，请重新烘焙动作库"; return; }
                    mask &= track.FeatureMask;
                }
            }
            Available = mask;
            Active = mask != 0 || Array.Exists(PathChannels, c => c.Weight > 0f);
            Status = !Active ? "没有全库共用的有效特征通道" :
                $"特征布局 v{Version} · {Channels.Length} 个骨骼通道，掩码 {mask:X} · {PathChannels.Length} 个轨迹通道";
        }

        // 骨骼依据姿势历史容量校验，轨迹时刻由运动源实际覆盖范围决定。
        private string Validate()
        {
            if (Channels.Length > MaximumChannels) return "骨骼通道超过 32 项";
            foreach (var c in Channels)
            {
                if (c.Group == 0 || (c.Group & ~GroundFeatureGroups.All) != 0 ||
                    !Enum.IsDefined(typeof(GroundFeatureKind), c.Kind) || !Enum.IsDefined(typeof(GroundFeatureSpace), c.Space) ||
                    !ValidCost(c.Weight, c.Scale)) return "骨骼特征类型、权重或尺度无效";
                if (!(c.Time >= -0.3f && c.Time <= 0f) || !BoneValid(c.Bone) ||
                    c.Space != GroundFeatureSpace.Model && !BoneValid(c.Reference)) return "骨骼或历史采样时刻无效";
            }
            foreach (var c in PathChannels)
                if (c.Uses == 0 || (c.Uses & ~GroundPathUses.All) != 0 || !Enum.IsDefined(typeof(GroundPathKind), c.Kind) ||
                    float.IsNaN(c.Time) || float.IsInfinity(c.Time) || !ValidCost(c.Weight, c.Scale))
                    return "运动轨迹用途、分量、采样时刻、权重或尺度无效";
            return null;
        }

        // 保证每个生效通道的归一化平方误差有定义。
        private static bool ValidCost(float weight, float scale) => weight >= 0f && weight < float.PositiveInfinity &&
            scale >= 0.0001f && scale < float.PositiveInfinity;

        // 限定为 Animator 可以查询的人形骨骼编号。
        private static bool BoneValid(HumanBodyBones bone) => (int)bone >= 0 && bone < HumanBodyBones.LastBone;
    }
}
