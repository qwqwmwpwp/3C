using UnityEngine;

namespace ThreeC.CharacterBehavior
{
    // 保存已经结算的步末世界姿态与时间，供动画查询历史时在两个真实物理步间插值。
    internal readonly struct AnimationMotionKey
    {
        internal readonly double Time;
        internal readonly AnimationTrajectorySample Sample;

        // 将物理步截止时间与该步的实测状态绑定。
        internal AnimationMotionKey(double time, in AnimationTrajectorySample sample)
        {
            Time = time;
            Sample = sample;
        }
    }

    // 以只追加的页存储最近 128 个固定步；封存的页范围可与后续主线程追加并行读取。
    internal readonly struct AnimationMotionHistory
    {
        private const int PageSize = 64;
        private readonly AnimationMotionKey[] current, previous, oldest;
        private readonly int written, count;
        internal bool Available => count != 0;
        internal AnimationMotionKey Latest => current[written - 1];

        // 只发布截止当前步的已写范围，每步只复制页引用和游标。
        private AnimationMotionHistory(AnimationMotionKey[] current, AnimationMotionKey[] previous, AnimationMotionKey[] oldest,
            int written, int count)
        {
            this.current = current;
            this.previous = previous;
            this.oldest = oldest;
            this.written = written;
            this.count = count;
        }

        // 单一写者按严格递增时间追加一次，保留旧查询仍可读取的不可变前缀。
        internal AnimationMotionHistory Append(in AnimationMotionKey key)
        {
            if (current == null || written == PageSize)
            {
                var next = new AnimationMotionKey[PageSize];
                next[0] = key;
                return new AnimationMotionHistory(next, current, previous, 1, Mathf.Min(count + 1, 2 * PageSize));
            }
            current[written] = key;
            return new AnimationMotionHistory(current, previous, oldest, written + 1, Mathf.Min(count + 1, 2 * PageSize));
        }

        // 以从最早可信点递增的下标定位页与槽。
        private AnimationMotionKey Read(int index)
        {
            int slot = written - count + index;
            if (slot >= 0) return current[slot];
            if (slot >= -PageSize) return previous[slot + PageSize];
            return oldest[slot + 2 * PageSize];
        }

        // 按真实时间二分定位左右步，历史不足时返回失败。
        internal bool TrySample(double time, out AnimationTrajectorySample sample)
        {
            sample = default;
            if (!Available || time < Read(0).Time - AnimationMotionPath.TimeTolerance ||
                time > Latest.Time + AnimationMotionPath.TimeTolerance) return false;
            if (time >= Latest.Time - AnimationMotionPath.TimeTolerance)
            {
                sample = Latest.Sample;
                return true;
            }
            int low = 0, high = count - 1;
            while (low < high)
            {
                int mid = low + (high - low) / 2;
                if (Read(mid).Time < time - AnimationMotionPath.TimeTolerance) low = mid + 1;
                else high = mid;
            }
            var next = Read(low);
            if (low == 0 || time >= next.Time - AnimationMotionPath.TimeTolerance)
            {
                sample = next.Sample;
                return true;
            }
            var prior = Read(low - 1);
            float t = (float)((time - prior.Time) / (next.Time - prior.Time));
            sample = AnimationTrajectorySample.Between(prior.Sample, next.Sample, t);
            return true;
        }
    }
}
