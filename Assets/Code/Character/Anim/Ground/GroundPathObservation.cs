using System;
using System.Text;
using UnityEngine;

namespace ThreeC.CharacterBehavior
{
    // 按单库和本轮用途冻结实测轨迹，将查询统一到起点的右、前坐标系中。
    internal sealed class GroundPathObservation
    {
        private readonly GroundPathChannel[] channels;
        private readonly int[] slots;
        private readonly GroundPathSample[] samples;
        // 同一时刻只读取一次，水平位移、速度与朝向分别记录可用性。
        private struct Availability
        {
            internal bool Read, Controlled, Position, Velocity, Facing;

            // 按当前通道要求的物理量选择有效位。
            internal bool Has(GroundPathKind kind) => kind == GroundPathKind.Position ? Position :
                kind == GroundPathKind.Velocity ? Velocity : Facing;
        }

        private readonly Availability[] availability;
        private readonly bool[] covered;
        private bool hasComparableCandidate;
        private GroundMotionUse use;
        private bool enabled, hasOrigin;

        // 相同时刻的速度、位移和朝向共享一次角色样本读取。
        internal GroundPathObservation(GroundPathChannel[] channels)
        {
            this.channels = channels;
            slots = new int[channels.Length];
            covered = new bool[channels.Length];
            for (int i = 0; i < slots.Length; i++)
            {
                slots[i] = i;
                for (int j = 0; j < i; j++)
                    if (channels[j].Time == channels[i].Time) { slots[i] = j; break; }
            }
            samples = new GroundPathSample[channels.Length];
            availability = new Availability[channels.Length];
        }

        // 必需样本缺失则拒绝本库，辅助样本缺失则从本轮所有候选和续播中一致省略。
        internal bool Prepare(in AnimationMotionPath path, GroundMotionUse use, GroundFeatureGroups groups, out string issue)
        {
            this.use = use;
            enabled = (groups & GroundFeatureGroups.Trajectory) != 0;
            issue = null;
            if (!enabled) return true;
            Array.Clear(availability, 0, availability.Length);
            hasOrigin = path.TrySample(0f, out var origin) && !origin.ExternallyControlled;
            Vector3 facing = origin.Rotation * Vector3.forward;
            hasOrigin &= facing.x * facing.x + facing.z * facing.z > 0.000001f;
            float yaw = Mathf.Atan2(facing.x, facing.z) * Mathf.Rad2Deg;
            for (int i = 0; i < channels.Length; i++)
            {
                var c = channels[i];
                if (!c.Applies(use)) continue;
                int slot = slots[i];
                if (!availability[slot].Read)
                {
                    var point = origin;
                    bool usable = hasOrigin && (c.Time == 0f || path.TrySample(c.Time, out point)) && !point.ExternallyControlled;
                    availability[slot] = usable ? Project(point, origin, yaw, out samples[slot]) : new Availability { Read = true };
                }
                if (availability[slot].Has(c.Kind) || c.Optional) continue;
                issue = $"缺少必需轨迹 #{i} · {c.Kind} @ {c.Time:F3}s · {MissingReason(path, i)}";
                return false;
            }
            return true;
        }

        // 除了来源缺样，也明确区分合法世界样本无法建立水平坐标的情况。
        private string MissingReason(in AnimationMotionPath path, int index)
        {
            if (!hasOrigin) return path.Failure(0f) ?? "起点朝向无法投影到水平面";
            var c = channels[index];
            if (!availability[slots[index]].Controlled) return path.Failure(c.Time) ?? "运动样本不可用";
            return c.Kind == GroundPathKind.Facing ? "目标朝向无法投影到水平面" :
                c.Kind == GroundPathKind.Velocity ? "局部水平速度无效" : "局部水平位移无效";
        }

        // 在有效起点坐标系中分别投影样本的三种物理量，竖直朝向只使该时刻偏航缺样。
        private static Availability Project(in AnimationTrajectorySample point, in AnimationTrajectorySample origin,
            float yaw, out GroundPathSample sample)
        {
            sample = default;
            Vector3 d = point.Position - origin.Position;
            Vector3 f = point.Rotation * Vector3.forward;
            sample.Position = GroundMotionPath.Rotate(new Vector2(d.x, d.z), -yaw);
            sample.Velocity = GroundMotionPath.Rotate(new Vector2(point.Velocity.x, point.Velocity.z), -yaw);
            bool facing = f.x * f.x + f.z * f.z > 0.000001f;
            if (facing) sample.Yaw = Mathf.DeltaAngle(yaw, Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg);
            return new Availability {
                Read = true, Controlled = true, Facing = facing,
                Position = sample.Position.sqrMagnitude < float.PositiveInfinity,
                Velocity = sample.Velocity.sqrMagnitude < float.PositiveInfinity
            };
        }

        // 每次扫描独立汇总候选侧覆盖，联合库共享同一张覆盖表。
        internal void BeginScan()
        {
            Array.Clear(covered, 0, covered.Length);
            hasComparableCandidate = false;
        }

        // 只有通过骨姿、必需路径与基本门槛的入点才影响辅助通道的全范围覆盖。
        internal void ObserveCoverage(CharacterMotionTrack track, float time, float rate)
        {
            for (int i = 0; i < channels.Length; i++)
            {
                var c = channels[i];
                if (c.Applies(use) && !c.Optional && availability[slots[i]].Has(c.Kind) &&
                    !GroundMotionPath.Covers(track, time, c.Time, rate)) return;
            }
            hasComparableCandidate = true;
            for (int i = 0; i < channels.Length; i++)
            {
                var c = channels[i];
                if (c.Optional && c.Applies(use) && availability[slots[i]].Has(c.Kind))
                    covered[i] |= GroundMotionPath.Covers(track, time, c.Time, rate);
            }
        }

        // 全轮都没有入点能提供的辅助分量才允许降级，这张掩码随获胜范围进入续播比较。
        internal bool[] CommonOmissions()
        {
            if (!hasComparableCandidate) return null;
            bool[] omitted = null;
            for (int i = 0; i < channels.Length; i++)
            {
                var c = channels[i];
                if (covered[i] || !c.Optional || !c.Applies(use) || !availability[slots[i]].Has(c.Kind)) continue;
                omitted ??= new bool[channels.Length];
                omitted[i] = true;
            }
            return omitted;
        }

        // 在冻结的相同时刻和有效分量上对比任一实际入点或续播相位。
        internal void Score(CharacterMotionTrack track, float time, float rate, bool[] omitted, ref GroundMatchCost cost)
        {
            if (!enabled) return;
            float previous = float.NaN;
            GroundPathSample candidate = default;
            for (int i = 0; i < channels.Length; i++)
            {
                var c = channels[i];
                if (!c.Applies(use) || !availability[slots[i]].Has(c.Kind) || omitted != null && omitted[i]) continue;
                if (c.Time != previous && !GroundMotionPath.TrySample(track, time, c.Time, rate, out candidate))
                {
                    cost.MissingPath = true;
                    cost.Features = float.PositiveInfinity;
#if UNITY_EDITOR
                    cost.MissingPathChannel = i;
                    cost.MissingPathTime = c.Time;
#endif
                    return;
                }
                previous = c.Time;
                var observed = samples[slots[i]];
                float angle = Mathf.DeltaAngle(candidate.Yaw, observed.Yaw);
                float error = c.Kind == GroundPathKind.Position ? (candidate.Position - observed.Position).sqrMagnitude :
                    c.Kind == GroundPathKind.Velocity ? (candidate.Velocity - observed.Velocity).sqrMagnitude : angle * angle;
                float contribution = error * c.Weight / (c.Scale * c.Scale);
                cost.Features += contribution;
#if UNITY_EDITOR
                cost.FeatureBreakdown.AddPath(c.Kind, contribution);
#endif
            }
        }

#if UNITY_EDITOR
        // 仅在匹配诊断录制时列出本次真正要求的分量、时间和辅助缺样。
        internal string Describe(in AnimationMotionPath path, bool[] omitted)
        {
            if (!enabled) return "本规则未选择轨迹通道";
            var result = new StringBuilder();
            for (int i = 0; i < channels.Length; i++)
            {
                var c = channels[i];
                if (!c.Applies(use)) continue;
                if (result.Length > 0) result.Append("，");
                result.Append($"#{i} {c.Kind}@{c.Time:F3}s");
                if (omitted != null && omitted[i]) result.Append("（全范围候选均缺此辅助样本）");
                else if (!availability[slots[i]].Has(c.Kind)) result.Append($"（辅助缺样：{MissingReason(path, i)}）");
            }
            return result.Length == 0 ? "此用途未配置轨迹分量" : result.ToString();
        }
#endif
    }
}
