using System;

namespace ThreeC.CharacterBehavior
{
    // 冻结当前招式的绝对阶段边界和状态机共享的禁行阶段，区间左闭右开。
    internal readonly struct CharacterAttackMovementWindow
    {
        private readonly CharacterBehaviorPhase blocked;
        private readonly double startupEnd, activeEnd, recoveryEnd;
        internal bool HasRestriction => blocked != 0;

        // 保存已批准实例的阶段边界，仅识别状态机支持的阶段位。
        internal CharacterAttackMovementWindow(CharacterBehaviorPhase phases, double startupEnd, double activeEnd, double recoveryEnd)
        {
            blocked = phases & CharacterBehaviorPhase.Any;
            this.startupEnd = startupEnd;
            this.activeEnd = activeEnd;
            this.recoveryEnd = recoveryEnd;
        }

        // 查找从指定时刻起既有移动许可首次失效的时刻。
        internal double FirstBlockAtOrAfter(double time)
        {
            if (time < startupEnd && (blocked & CharacterBehaviorPhase.Startup) != 0) return time;
            if (time < activeEnd && (blocked & CharacterBehaviorPhase.Active) != 0)
                return Math.Max(time, startupEnd);
            if (time < recoveryEnd && activeEnd < recoveryEnd && (blocked & CharacterBehaviorPhase.Recovery) != 0)
                return Math.Max(time, activeEnd);
            return double.PositiveInfinity;
        }

        // 判断采样起点是否位于当前实例的禁行区间内。
        internal bool BlocksAt(double time) => HasRestriction && FirstBlockAtOrAfter(time) == time;

        // 在下一个许可发生变化的边界截取马达片段。
        internal double LimitEnd(double start, double limit)
        {
            if (!HasRestriction) return limit;
            if (start < startupEnd && BlocksAt(start) != BlocksAt(startupEnd)) return Math.Min(limit, startupEnd);
            if (start < activeEnd && BlocksAt(start) != BlocksAt(activeEnd)) return Math.Min(limit, activeEnd);
            if (start < recoveryEnd && BlocksAt(start)) return Math.Min(limit, recoveryEnd);
            return limit;
        }
    }
}
