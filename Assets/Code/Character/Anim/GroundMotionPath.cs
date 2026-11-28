using UnityEngine;

namespace ThreeC.CharacterBehavior
{
    // 表示以查询起点水平朝向为坐标轴的位移、速度和偏航。
    internal struct GroundPathSample
    {
        internal Vector2 Position, Velocity;
        internal float Yaw;
    }

    // 在素材逻辑时间轴上采样参考路径及其切向速度。
    internal static class GroundMotionPath
    {
        // 播放表现读取已走过的路径，非循环素材在末帧保持终点。
        public static GroundPathKey Relative(CharacterMotionTrack track, float time, float horizon)
        {
            var sample = RelativeSample(track, time, time + horizon);
            return new GroundPathKey { Position = sample.Position, Yaw = sample.Yaw };
        }

        // 检查实际倍率下的评分时刻，所有非循环轨道只覆盖首帧至末帧的闭区间。
        internal static bool Covers(CharacterMotionTrack track, float time, float offset, float rate)
        {
            float end = time + offset * rate;
            return !float.IsNaN(end) && !float.IsInfinity(end) &&
                (track.IsLoop || end >= 0f && end <= track.Seconds);
        }

        // 按本次真实倍率取得入点坐标中的指标，速度单位为米每播放秒。
        internal static bool TrySample(CharacterMotionTrack track, float time, float offset, float rate, out GroundPathSample sample)
        {
            sample = default;
            if (!Covers(track, time, offset, rate)) return false;
            sample = RelativeSample(track, time, time + offset * rate);
            sample.Velocity *= rate;
            return true;
        }

        // 累计指定素材时间段的水平路程，片段跨周期旋转不改变路程。
        internal static float Travel(CharacterMotionTrack track, float time, float end)
        {
            if (!track.IsLoop) end = Mathf.Min(end, track.Seconds);
            if (end <= time) return 0f;
            if (track.PathSource == GroundPathSource.Straight) return track.Distance(time, end - time);
            var keys = track.PathSource == GroundPathSource.RootMotion ? track.RootPath : track.ReferencePath;
            float remainder = end - time;
            float start = track.IsLoop ? Mathf.Repeat(time, track.Seconds) : time;
            float first = Mathf.Min(remainder, track.Seconds - start);
            float distance = SegmentTravel(keys, start, start + first);
            remainder -= first;
            if (!track.IsLoop || remainder <= 0f) return distance;
            float cycles = Mathf.Floor(remainder / track.Seconds);
            if (cycles > 0f) distance += cycles * SegmentTravel(keys, 0f, track.Seconds);
            return distance + SegmentTravel(keys, 0f, Mathf.Repeat(remainder, track.Seconds));
        }

        // 对时间区间与每个线性路径段的重叠部分累计真实弧长。
        private static float SegmentTravel(GroundPathKey[] keys, float start, float end)
        {
            float distance = 0f;
            for (int i = 1; i < keys.Length && keys[i - 1].Seconds < end; i++)
            {
                var a = keys[i - 1];
                var b = keys[i];
                float overlap = Mathf.Min(b.Seconds, end) - Mathf.Max(a.Seconds, start);
                if (overlap > 0f) distance += (b.Position - a.Position).magnitude * overlap / (b.Seconds - a.Seconds);
            }
            return distance;
        }

        // 在同一基准下求两个采样点的相对变换以及末点瞬时速度。
        private static GroundPathSample RelativeSample(CharacterMotionTrack track, float time, float end)
        {
            var start = Absolute(track, time);
            var finish = Absolute(track, end);
            return new GroundPathSample {
                Position = Rotate(finish.Position - start.Position, -start.Yaw),
                Velocity = Rotate(finish.Velocity, -start.Yaw), Yaw = finish.Yaw - start.Yaw
            };
        }

        // 计算片段起点坐标中的路径，负周期使用每周期根变换的逆。
        private static GroundPathSample Absolute(CharacterMotionTrack track, float seconds)
        {
            float t = track.IsLoop ? seconds : Mathf.Clamp(seconds, 0f, track.Seconds);
            if (track.PathSource == GroundPathSource.Straight)
            {
                float distance = track.IsStop ? track.Distance(0f, t) : track.ReferenceSpeed * t;
                float speed = track.IsStop ? track.ReferenceSpeed * Mathf.Clamp01(1f - t / track.BrakeSeconds) : track.ReferenceSpeed;
                return new GroundPathSample { Position = Vector2.up * distance, Velocity = Vector2.up * speed };
            }
            var keys = track.PathSource == GroundPathSource.RootMotion ? track.RootPath : track.ReferencePath;
            int cycles = track.IsLoop ? Mathf.FloorToInt(t / track.Seconds) : 0;
            var result = Sample(keys, track.IsLoop ? Mathf.Repeat(t, track.Seconds) : t);
            if (cycles == 0) return result;
            var cycle = Sample(keys, track.Seconds);
            if (cycles < 0)
            {
                cycle.Yaw = -cycle.Yaw;
                cycle.Position = Rotate(-cycle.Position, cycle.Yaw);
            }
            long count = System.Math.Abs((long)cycles);
            while (count > 0)
            {
                if ((count & 1) != 0) result = Compose(cycle, result);
                cycle = Compose(cycle, cycle);
                count >>= 1;
            }
            return result;
        }

        // 用前一周期的终点刚体变换衔接下一周期，速度只旋转坐标轴。
        private static GroundPathSample Compose(GroundPathSample parent, GroundPathSample local) =>
            new GroundPathSample {
                Position = parent.Position + Rotate(local.Position, parent.Yaw), Yaw = parent.Yaw + local.Yaw,
                Velocity = Rotate(local.Velocity, parent.Yaw)
            };

        // 按 Unity 绕世界上轴正向旋转水平向量。
        internal static Vector2 Rotate(Vector2 v, float yaw)
        {
            float angle = yaw * Mathf.Deg2Rad;
            float c = Mathf.Cos(angle), s = Mathf.Sin(angle);
            return new Vector2(c * v.x + s * v.y, -s * v.x + c * v.y);
        }

        // 在线性路径段内插值姿态，并直接取该段的米每素材秒速度。
        private static GroundPathSample Sample(GroundPathKey[] keys, float time)
        {
            int low = 0, high = keys.Length - 1;
            while (high - low > 1)
            {
                int mid = (low + high) / 2;
                if (keys[mid].Seconds <= time) low = mid;
                else high = mid;
            }
            var a = keys[low];
            var b = keys[high];
            float weight = Mathf.InverseLerp(a.Seconds, b.Seconds, time);
            return new GroundPathSample {
                Position = Vector2.Lerp(a.Position, b.Position, weight), Yaw = Mathf.Lerp(a.Yaw, b.Yaw, weight),
                Velocity = (b.Position - a.Position) / (b.Seconds - a.Seconds)
            };
        }
    }
}
