using System;
using UnityEngine;

namespace ThreeC.CharacterBehavior
{
    // 将固定步实测历史和一个冻结的未来来源映射到同一模拟时钟，所有样本均使用世界坐标。
    public readonly struct AnimationMotionPath
    {
        internal const double TimeTolerance = 0.000001d;
        private readonly AnimationMotionHistory history;
        private readonly long frame;
        private readonly IAnimationStepProjection projection;
        private readonly AnimationTrajectoryPublication publication;
        private readonly double sourceTime;
        private readonly bool futureInvalid, contactLimited;
        public double Time { get; }
        public bool Valid => TrySample(0f, out var sample) && !sample.ExternallyControlled;
        public IAnimationTrajectorySnapshot Snapshot => futureInvalid ? null : publication.Snapshot;
        internal bool FutureInvalid => futureInvalid;
        internal bool HasPublication => publication.Enabled;
        internal bool HasFutureSource => publication.Enabled || projection != null;

        // 固定步采样完毕后保留当时的历史、驱动投影以及侧面接触事实。
        internal AnimationMotionPath(in AnimationMotionHistory history, in CharacterAnimationMovement movement)
        {
            this.history = history;
            frame = movement.FrameNumber;
            projection = movement.StepProjection;
            contactLimited = movement.HasDynamicContact || (movement.Contacts & CollisionFlags.Sides) != 0;
            Time = sourceTime = movement.SettledTime;
            publication = default;
            futureInvalid = false;
        }

        // 创建同一固定步观测的新时钟视图，保留未来来源的原始查询起点和截止规则。
        private AnimationMotionPath(in AnimationMotionPath source, double time, double sourceTime,
            in AnimationTrajectoryPublication publication, bool futureInvalid)
        {
            this = source;
            Time = time;
            this.sourceTime = sourceTime;
            this.publication = publication;
            this.futureInvalid = futureInvalid;
        }

        // 封存本次规划时钟和发布状态，关闭发布才采用固定步投影。
        internal AnimationMotionPath At(double time, in AnimationTrajectoryPublication published) =>
            new AnimationMotionPath(this, time, time, published, futureInvalid);

        // 将查询零点移动到未来交还时刻，仍使用原来源、实测边界和时钟。
        public AnimationMotionPath Shifted(float seconds) =>
            new AnimationMotionPath(this, Time + seconds, sourceTime, publication, futureInvalid);

        // 回到当前视图最近一个真实固定步的截止时间。
        internal AnimationMotionPath AtSettledTime() =>
            new AnimationMotionPath(this, history.Available ? history.Latest.Time : Time, sourceTime, publication, futureInvalid);

        // 输入修订过期时只读已结算的历史，下一可信步或发布需重新建立视图。
        internal AnimationMotionPath WithoutFuture() =>
            new AnimationMotionPath(this, Time, sourceTime, default, true);

        // 按相对秒数查询：先按绝对时刻划分已结算与未来，再在选定的冻结来源中取值。
        public bool TrySample(float offset, out AnimationTrajectorySample sample)
        {
            sample = default;
            double time = Time + offset;
            if (double.IsNaN(time) || double.IsInfinity(time)) return false;
            if (history.Available && time <= history.Latest.Time + TimeTolerance)
                return history.TrySample(time, out sample) && Usable(sample);
            if (futureInvalid || (!history.Available && time < sourceTime - TimeTolerance)) return false;
            if (publication.Enabled)
            {
                var snapshot = publication.Snapshot;
                if (snapshot == null || !snapshot.Available) return false;
                double start = Math.Min(time, sourceTime);
                return snapshot.TrySample(start, (float)(time - start), out sample) && Usable(sample);
            }
            if (!history.Available || projection == null || contactLimited) return false;
            var origin = history.Latest;
            return projection.TrySample(frame, (float)(time - origin.Time), origin.Sample, out sample) && Usable(sample);
        }

        // 轨迹来源提供有效的世界位置、速度及可归一化的旋转时才交付样本。
        private static bool Usable(in AnimationTrajectorySample sample)
        {
            float rotation = Quaternion.Dot(sample.Rotation, sample.Rotation);
            return sample.Position.sqrMagnitude < float.PositiveInfinity && sample.Velocity.sqrMagnitude < float.PositiveInfinity &&
                rotation > 0.000001f && rotation < float.PositiveInfinity;
        }

        // 在冻结的发布轨迹中确定预计交还时刻，并核实该点实际可读且普通移动已获准。
        public bool TryReturnToMovement(out float ahead, out AnimationTrajectorySample sample)
        {
            ahead = 0f;
            sample = default;
            var snapshot = Snapshot;
            if (snapshot == null || !snapshot.Available || !snapshot.TryReturnToMovement(Time, out float offset, out _) ||
                !(offset >= 0f) || !TrySample(offset, out sample) || sample.ExternallyControlled || !sample.IsLocomotion)
                return false;
            ahead = offset;
            return true;
        }

        // 说明指定时刻不能用于受控地面匹配的原因，供逐库诊断。
        public string Failure(float offset)
        {
            double time = Time + offset;
            if (double.IsNaN(time) || double.IsInfinity(time)) return "采样时刻无效";
            if (TrySample(offset, out var sample)) return sample.ExternallyControlled ? "该时刻由外部接管" : null;
            if (history.Available && time <= history.Latest.Time + TimeTolerance) return "连续的实测运动历史不足";
            if (futureInvalid) return "意图或运动连续性已改变，原预测失效";
            if (!history.Available && time < sourceTime - TimeTolerance) return "缺少已结算的运动历史";
            if (publication.Enabled)
            {
                if (Snapshot == null || !Snapshot.Available) return "启用的预测尚未发布或已撤回";
                return (Snapshot as IAnimationTrajectoryLimits)?.FailureAt(time) ?? "预测时刻超出可信范围或样本无效";
            }
            if (contactLimited) return "接触边界截断固定步投影";
            return projection == null ? "没有可用的固定步投影" : "超出固定步投影范围或样本无效";
        }
    }
}
