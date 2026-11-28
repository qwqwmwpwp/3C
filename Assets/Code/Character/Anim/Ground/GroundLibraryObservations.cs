using System;

namespace ThreeC.CharacterBehavior
{
    // 按库冻结姿态和本次用途对应的运动样本，供普通入场、交还预搜及续播共用。
    internal sealed class GroundLibraryObservations
    {
        private readonly GroundFeatureLayout[] layouts;
        private readonly GroundPathObservation[] paths;
        internal GroundFeatureQuery[] Features;

        // 为各库装配独立的查询缓冲，避免按姿势候选分配内存。
        internal GroundLibraryObservations(GroundSearchLibraries libraries)
        {
            layouts = libraries?.Layouts ?? Array.Empty<GroundFeatureLayout>();
            paths = new GroundPathObservation[layouts.Length];
            for (int i = 0; i < layouts.Length; i++)
                if (layouts[i]?.Active == true) paths[i] = new GroundPathObservation(layouts[i].PathChannels);
        }

        // 检查角色骨骼和当前用途的必需轨迹采样，保留首个缺失通道的原因。
        internal bool TryRead(int index, in AnimationMotionPath source, GroundMotionUse use, GroundFeatureGroups groups,
            out GroundPathObservation path, out GroundFeatureQuery features, out string issue, out int channel)
        {
            path = paths[index];
            features = Features != null && index < Features.Length ? Features[index] : default;
            channel = -1;
            if (path == null) { issue = "没有可用评分布局"; return false; }
            if (!features.Active) { issue = "尚未采集所需骨骼通道"; return false; }
            channel = features.MissingChannel(groups);
            if (channel >= 0)
            {
                var c = layouts[index].Channels[channel];
                issue = $"缺少 {c.Bone} {c.Kind} @ {c.Time:F3}s，骨骼通道";
                return false;
            }
            return path.Prepare(source, use, groups, out issue);
        }
    }
}
