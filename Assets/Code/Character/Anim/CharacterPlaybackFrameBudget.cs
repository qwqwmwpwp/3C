using System;
using System.Collections.Generic;

namespace ThreeC.CharacterBehavior
{
    // 同一个求值区间的角色截止、帧时间和 Animator 时间；各层、素材和 IK 使用同一份。
    internal readonly struct CharacterPlaybackFrameStep
    {
        internal readonly double End, Fraction;
        internal readonly float FrameDelta, GraphDelta;

        // 按本区间在剩余角色时间中的比例分配两种步长。
        internal CharacterPlaybackFrameStep(double end, double fraction, double frame, double graph)
        {
            End = end;
            Fraction = fraction;
            FrameDelta = (float)frame;
            GraphDelta = (float)graph;
        }
    }

    // 只登记通过最终提交核验的源帧，实际图求值后才扣减对应时段。
    internal sealed class CharacterPlaybackFrameBudget
    {
        // Graph 包含源帧记录的 Animator 倍率，跨帧结算时仍使用各帧自己的换算。
        private struct Frame
        {
            internal double Start, End, Delta, Graph;

            // 只取截止点之前的份额，角色时间静止的渲染帧在其时间点消费一次。
            internal readonly double Through(double at) => at >= End ? 1d : at <= Start ? 0d : (at - Start) / (End - Start);
        }

        private readonly List<Frame> pending = new List<Frame>();
        private int? frameNumber;
        private double evaluatedAt, target;

        // 只读试算已有余量与候选源帧的总步长，重采不会在真实预算表留下记录。
        internal CharacterPlaybackFrameStep Preview(int frame, in CharacterPlaybackFrameStep source)
        {
            if (frameNumber == frame) return Remaining;
            var remaining = SumThrough(target);
            return new CharacterPlaybackFrameStep(source.End, 1d, remaining.Frame + source.FrameDelta, remaining.Graph + source.GraphDelta);
        }

        // 最终核验后只登记一次源帧；已进入原生图的区间仍由实际求值分段扣减。
        internal void Register(int frame, in CharacterPlaybackFrameStep source)
        {
            if (frameNumber == frame) return;
            if (!frameNumber.HasValue) evaluatedAt = target = source.End - source.FrameDelta;
            pending.Add(new Frame { Start = target, End = source.End, Delta = source.FrameDelta, Graph = source.GraphDelta });
            frameNumber = frame;
            target = source.End;
        }

        // 找到下一个尚未结清的帧截止，零角色步长帧随同一时间点结算。
        internal double NextFrameEnd
        {
            get
            {
                foreach (var frame in pending)
                    if (frame.End > evaluatedAt) return frame.End;
                return target;
            }
        }

        // 查询到指定角色时刻的预算；同一候选重复查询不推进实际时钟。
        internal CharacterPlaybackFrameStep Until(double at)
        {
            double end = Math.Max(evaluatedAt, Math.Min(at, target));
            double fraction = end >= target ? 1d : (end - evaluatedAt) / (target - evaluatedAt);
            var remaining = SumThrough(end);
            return new CharacterPlaybackFrameStep(end, fraction, remaining.Frame, remaining.Graph);
        }

        // 按每个已登记的源帧换算到指定截止时刻，预览与实际求值共用同一累加精度。
        private (double Frame, double Graph) SumThrough(double end)
        {
            double dt = 0d, graph = 0d;
            foreach (var frame in pending)
            {
                double share = frame.Through(end);
                dt += share * frame.Delta;
                graph += share * frame.Graph;
                if (share < 1d) break;
            }
            return (dt, graph);
        }

        internal CharacterPlaybackFrameStep Remaining => Until(target);

        // 原生图已经返回后确认这一段的截止与余时；延后重入从这一位置继续。
        internal void Commit(in CharacterPlaybackFrameStep step)
        {
            evaluatedAt = step.End;
            int complete = 0;
            foreach (var frame in pending)
            {
                if (frame.End > evaluatedAt) break;
                complete++;
            }
            if (complete > 0) pending.RemoveRange(0, complete);
            if (pending.Count == 0) return;
            var first = pending[0];
            double remainder = 1d - first.Through(evaluatedAt);
            first.Start = Math.Max(first.Start, evaluatedAt);
            first.Delta *= remainder;
            first.Graph *= remainder;
            pending[0] = first;
        }

        // 新角色代次从下一次采集建立独立的渲染时间基准。
        internal void Reset()
        {
            frameNumber = null;
            evaluatedAt = target = 0d;
            pending.Clear();
        }
    }
}
