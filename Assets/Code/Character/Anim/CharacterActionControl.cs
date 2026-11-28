namespace ThreeC.CharacterBehavior
{
    // 保存单次动作的可控区间；受理时在副本上预判，回放时才将结果应用到实际时钟。
    internal struct CharacterActionControl
    {
        internal CharacterPlaybackClock Clock;
        internal double EarlyStop;
        internal bool Scheduled, Closed;

        // 新受理的句柄允许在进入播放预约之前安排淡出和撤销。
        internal CharacterActionControl(CharacterPlaybackClock clock)
        {
            Clock = clock;
            EarlyStop = double.PositiveInfinity;
            Scheduled = true;
            Closed = false;
        }

        // 应用一条命令，分别报告需要重排的预约与实际播放的显式截止点。
        internal bool Change(double at, float? fade, bool release, double now, out bool reschedule, out double? stop)
        {
            reschedule = false;
            stop = null;
            if (Closed || double.IsNaN(at) || double.IsInfinity(at)) return false;
            if (fade.HasValue)
            {
                float seconds = fade.Value;
                if (!(seconds >= 0f) || float.IsInfinity(seconds)) return false;
                if (!release)
                {
                    if (at >= Clock.FadeAt) return false;
                    Clock.FadeOut(at, seconds);
                    return true;
                }
                if (!Clock.TryRelease(at, seconds)) return false;
                at = Clock.ReleaseEnd;
            }
            if (Scheduled && at <= Clock.Start)
            {
                if (at >= EarlyStop) return release;
                EarlyStop = at;
                reschedule = true;
                Closed = at <= now;
                return true;
            }
            if (at >= Clock.StopAt) return release;
            stop = at;
            Clock.Cancel(at);
            return true;
        }
    }
}
