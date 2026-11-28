using System;
using UnityEngine;

namespace ThreeC.CharacterBehavior
{
    // 指定前移增量由加速度跟随或在当前物理切片内直接执行。
    internal enum CharacterForwardDriveMode
    {
        [InspectorName("加速度跟随")] Accelerated = 0,
        [InspectorName("按曲线位移")] CurveDisplacement = 1
    }

    // 供调用状态配置前移窗口、距离和累计曲线，并在主线程冻结为只读数值。
    [Serializable]
    internal sealed class CharacterForwardMotionSettings
    {
        [SerializeField, InspectorName("驱动方式")] private CharacterForwardDriveMode driveMode;
        [SerializeField, Min(0f), InspectorName("开始时间（秒）")] private float startSeconds;
        [SerializeField, Min(0f), InspectorName("结束时间（秒）")] private float endSeconds;
        [SerializeField, Min(0f), InspectorName("前移距离（米）"), Tooltip("零表示关闭。")] private float distance;
        [SerializeField, InspectorName("累计位移曲线"), Tooltip("纵轴为相对起点的有符号位移除以净前移距离。下降段会后退，允许越过 1 后收回。")]
        private AnimationCurve curve = AnimationCurve.Linear(0f, 0f, 1f, 1f);
        [NonSerialized] private CharacterForwardProfile cached;

        // 作者编辑曲线或窗口后，下一次捕获采用新值，已进入的实例保留旧值。
        internal void Invalidate() => cached = null;

        // 核对当前状态的窗口，只对启用且有效的前移生成预测线程可共享的数据。
        internal CharacterForwardProfile Capture(float duration, out string problem)
        {
            problem = null;
            if (distance == 0f) return null;
            if (!(distance > 0f && Finite(distance) && startSeconds >= 0f &&
                endSeconds > startSeconds && Finite(endSeconds) && endSeconds <= duration))
            {
                problem = "距离须为有限正数，窗口须满足 0 ≤ 开始 < 结束 ≤ 状态总时长。";
                return null;
            }
            if (cached != null) return cached;
            var keys = curve?.keys;
            if (keys == null || keys.Length < 2 || keys[0].time != 0f || keys[0].value != 0f ||
                keys[keys.Length - 1].time != 1f || keys[keys.Length - 1].value != 1f)
            {
                problem = "累计位移曲线须从 (0, 0) 开始，在 (1, 1) 结束。";
                return null;
            }

            for (int i = 1; i < keys.Length; i++)
            {
                var left = keys[i - 1];
                var right = keys[i];
                if (!(right.time > left.time) || !Finite(right.value) || !Finite(left.outTangent) || !Finite(right.inTangent) ||
                    !ValidWeight(left.outWeight, left.weightedMode, WeightedMode.Out) ||
                    !ValidWeight(right.inWeight, right.weightedMode, WeightedMode.In))
                {
                    problem = "曲线须连续，关键帧时间须递增，位移、切线和权重须有效。";
                    return null;
                }
            }
            cached = new CharacterForwardProfile(startSeconds, endSeconds, distance, keys, driveMode);
            return cached;
        }

        // 拒绝无法换算为物理速度的非有限曲线值。
        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        // 只检查关键帧此次实际启用的加权切线手柄。
        private static bool ValidWeight(float weight, WeightedMode mode, WeightedMode side) =>
            (mode & side) == 0 || (weight >= 0f && weight <= 1f);
    }

    // 保存窗口、距离和按时间排序的累计曲线，供实走和后台预测独立采样。
    internal sealed class CharacterForwardProfile
    {
        internal readonly float StartSeconds, EndSeconds, Distance;
        internal readonly CharacterForwardDriveMode DriveMode;
        private readonly Keyframe[] keys;

        // 接管作者曲线返回的独立关键帧数组，采样期间只读时间、数值和切线。
        internal CharacterForwardProfile(float start, float end, float distance, Keyframe[] keys, CharacterForwardDriveMode driveMode)
        {
            StartSeconds = start;
            EndSeconds = end;
            Distance = distance;
            this.keys = keys;
            DriveMode = driveMode;
        }

        // 计算任意窗口进度的累计比例，窗口两端准确返回零和一。
        internal float Evaluate(double progress)
        {
            if (progress <= 0d) return 0f;
            if (progress >= 1d) return 1f;
            int left = 0, right = keys.Length - 1;
            while (right - left > 1)
            {
                int mid = left + (right - left) / 2;
                if (keys[mid].time <= progress) left = mid;
                else right = mid;
            }
            var a = keys[left];
            var b = keys[right];
            double span = (double)b.time - a.time;
            double t = (progress - a.time) / span;
            if (t == 0d) return a.value;
            bool weightedOut = (a.weightedMode & WeightedMode.Out) != 0;
            bool weightedIn = (b.weightedMode & WeightedMode.In) != 0;
            double w0 = weightedOut ? a.outWeight : 1d / 3d;
            double w1 = weightedIn ? b.inWeight : 1d / 3d;
            // 普通 Hermite 段的时间轴为线性；加权段先反解贝塞尔曲线的时间坐标。
            if (weightedOut || weightedIn)
            {
                double low = 0d, high = 1d;
                for (int i = 0; i < 28; i++)
                {
                    double mid = (low + high) * 0.5d;
                    if (Cubic(0d, w0, 1d - w1, 1d, mid) < t) low = mid;
                    else high = mid;
                }
                t = (low + high) * 0.5d;
            }
            return (float)Cubic(a.value, a.value + span * w0 * a.outTangent,
                b.value - span * w1 * b.inTangent, b.value, t);
        }

        // 按四个控制点求三次贝塞尔曲线的一个坐标，保留正向超调和负向回摆。
        private static double Cubic(double a, double b, double c, double d, double t)
        {
            double s = 1d - t;
            return s * s * (s * a + 3d * t * b) + t * t * (3d * s * c + t * d);
        }
    }

    // 保存一次前移的实际时间窗和世界方向，为任意物理切片追加期望位移。
    internal struct CharacterForwardMotion
    {
        private readonly CharacterForwardProfile profile;
        private readonly CharacterBehaviorId source;
        private readonly Vector2 travel;
        private readonly double begin, end;
        private double stopAt;
        internal bool DrivesDisplacement => profile?.DriveMode == CharacterForwardDriveMode.CurveDisplacement;

        // 以本次状态进入时刻和朝向锁定前移，未配置的状态贡献零位移。
        internal CharacterForwardMotion(CharacterForwardProfile profile, CharacterBehaviorId source, double entered, Vector2 facing)
        {
            this = default;
            if (profile == null || !InputMath.TryNormalizeDirection(facing, out var direction)) return;
            this.profile = profile;
            this.source = source;
            begin = entered + profile.StartSeconds;
            end = stopAt = entered + profile.EndSeconds;
            travel = direction * profile.Distance;
        }

        // 仅截短直接驱动的有效区间，保留原始窗口以维持素材相位。
        internal void ReleaseAt(double deadline)
        {
            if (DrivesDisplacement) stopAt = Math.Min(stopAt, deadline);
        }

        // 在下一个窗口端点切开采样，使窗口边缘速度按实际生效时长换算。
        internal double LimitEnd(double start, double limit)
        {
            if (profile == null || stopAt <= begin) return limit;
            if (start < begin) return Math.Min(limit, begin);
            return start < stopAt ? Math.Min(limit, stopAt) : limit;
        }

        // 用相邻累计值的差向本段通用运动参数追加位移，重复读取相同区间不推进状态。
        internal void Accumulate(double start, double stop, ref CharacterMotionContribution motion)
        {
            stop = Math.Min(stop, stopAt);
            if (profile == null || stop <= begin || stop <= start) return;
            double duration = end - begin;
            float difference = profile.Evaluate((stop - begin) / duration) - profile.Evaluate((start - begin) / duration);
            motion.Add(source, travel * difference);
        }
    }

    // 汇总同一时间段各功能追加的世界水平位移及其行为来源。
    internal struct CharacterMotionContribution
    {
        internal Vector2 Displacement;
        internal CharacterBehaviorId Source;

        // 仅登记实际贡献位移的来源，同一段内的增量按世界方向相加。
        internal void Add(CharacterBehaviorId source, Vector2 displacement)
        {
            if (displacement.Equals(Vector2.zero)) return;
            Displacement += displacement;
            Source = Displacement.Equals(Vector2.zero) ? CharacterBehaviorId.None : source;
        }
    }
}
