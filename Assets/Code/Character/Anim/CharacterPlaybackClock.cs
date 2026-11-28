using System;
using UnityEngine;

namespace ThreeC.CharacterBehavior
{
    // 单次播放的纯值时钟，起播、淡出与撤销均使用同一角色时间域的绝对时间。
    public struct CharacterPlaybackClock
    {
        public readonly double Start;
        internal readonly float Duration, BlendIn, StartPhase;
        internal readonly bool StartAtZero;
        private double requestedFadeAt;
        internal double FadeAt { get; private set; }
        internal float FadeSeconds { get; private set; }
        internal double StopAt { get; private set; }
        internal double ReleaseAt { get; private set; }
        internal double ReleaseEnd { get; private set; }
        public bool Valid => !double.IsNaN(Start) && !double.IsInfinity(Start) && Duration > 0f && StartPhase >= 0f && StartPhase <= 1f &&
            !float.IsInfinity(Duration) && BlendIn >= 0f && !float.IsInfinity(BlendIn) && !double.IsInfinity(NaturalEnd);
        internal double NaturalEnd => Start + Duration;
        public double End => Math.Min(NaturalEnd, StopAt);

        // 冻结动画持续时间与入场过渡；未收到停止命令的实例播放到素材末尾。
        public CharacterPlaybackClock(double start, float duration, float blendIn, float startPhase = 0f, bool startAtZero = false)
        {
            Start = start;
            Duration = duration;
            StartPhase = startPhase;
            StartAtZero = startAtZero;
            BlendIn = blendIn;
            requestedFadeAt = FadeAt = StopAt = ReleaseAt = ReleaseEnd = double.PositiveInfinity;
            FadeSeconds = 0f;
        }

        // 保存最早生效的淡出请求，重复交付不会重新开始过渡。
        public void FadeOut(double at, float seconds)
        {
            if (!(at < FadeAt) || double.IsInfinity(at) || !(seconds >= 0f) || float.IsInfinity(seconds)) return;
            requestedFadeAt = at;
            FadeAt = Math.Max(Start, at);
            FadeSeconds = Mathf.Max(0f, seconds);
        }

        // 冻结一次交还区间，保留更早的原淡出或截止点，实际撤回由宿主按该终点结算。
        internal bool TryRelease(double at, float seconds)
        {
            if (ReleaseAt != double.PositiveInfinity || double.IsNaN(at) || double.IsInfinity(at) ||
                !(seconds >= 0f) || float.IsInfinity(seconds) || at >= End) return false;
            bool resumeRelease = at <= Start && StartPhase > 0f && BlendIn == 0f;
            // 重绑到已经发生的交还时恢复原曲线；此后新发起的交还承接实际显示的曲线。
            if (resumeRelease) FadeAt = requestedFadeAt;
            ReleaseAt = resumeRelease ? at : Math.Max(Start, at);
            double fadeEnd = Math.Max(ReleaseAt, FadeAt + FadeSeconds);
            ReleaseEnd = Math.Min(Math.Min(ReleaseAt + seconds, fadeEnd), End);
            return true;
        }

        // 将本次实例的合法区间截断在最早生效的取消请求。
        public void Cancel(double at)
        {
            if (!double.IsNaN(at) && !double.IsInfinity(at)) StopAt = Math.Min(StopAt, Math.Max(Start, at));
        }

        // 纯查询指定绝对时刻的计划位置，可在重选或独立预测中重复调用。
        public CharacterPlaybackSample Sample(double at) => new CharacterPlaybackSample(this, at);
    }

    // 冻结一次规划的素材位置和权重，不持有图节点、业务状态或真实句柄。
    public readonly struct CharacterPlaybackSample
    {
        internal readonly CharacterPlaybackClock Clock;
        internal readonly double Time, Elapsed;
        public bool Valid => Clock.Valid;
        internal bool Releasing => Valid && Time >= Clock.ReleaseAt;
        internal bool Fading => Time >= Clock.FadeAt || Releasing;
        internal float RemainingEntry => Mathf.Max(0f, Clock.BlendIn - (float)Elapsed);
        public float Phase => !Valid ? 0f : Time >= Clock.NaturalEnd || Clock.StartPhase == 1f ? 1f :
            Mathf.Min(0.99999994f, (float)(Clock.StartPhase + (1d - Clock.StartPhase) * Elapsed / Clock.Duration));

        // 素材时间以起播为零点，停止请求之后的查询停在最后合法时刻。
        internal CharacterPlaybackSample(CharacterPlaybackClock clock, double at)
        {
            Clock = clock;
            Time = Math.Max(clock.Start, Math.Min(at, clock.End));
            Elapsed = Time - clock.Start;
        }

        // 把合法播放秒数换算成双精度素材秒数，取消端点不经单精度相位往返。
        internal double MaterialSeconds(float clipLength) => !Valid ? 0d : Time >= Clock.NaturalEnd ? clipLength :
            Math.Min(clipLength, (Clock.StartPhase + (1d - Clock.StartPhase) * Elapsed / Clock.Duration) * clipLength);

        // 从真实入场覆盖量过渡至满权重，淡出时从命令生效时的权重继续。
        internal float Weight(float entry, out float slope)
        {
            if (!Releasing || Clock.FadeAt + Clock.FadeSeconds <= Clock.ReleaseEnd)
                return OriginalWeight(Time, entry, out slope);
            float weight = OriginalWeight(Clock.ReleaseAt, entry, out float speed);
            speed = Mathf.Min(speed, 0f);
            float duration = (float)(Clock.ReleaseEnd - Clock.ReleaseAt);
            float carry = CharacterBlendCurve.LimitCarry(duration / 3f, weight, speed);
            return CharacterBlendCurve.Sample((float)(Time - Clock.ReleaseAt), duration, true, carry)
                .Apply(weight, speed, 0f, out slope);
        }

        // 在指定绝对时点采样原始进出曲线，保留交还起点之前的权重和切线。
        private float OriginalWeight(double at, float entry, out float slope)
        {
            float entering = Clock.BlendIn > 0f ? Mathf.Clamp01((float)(Math.Min(at, Clock.FadeAt) - Clock.Start) / Clock.BlendIn) : 1f;
            float weight = Mathf.Lerp(entry, 1f, Mathf.SmoothStep(0f, 1f, entering));
            if (at < Clock.FadeAt)
            {
                slope = Clock.BlendIn > 0f ? (1f - entry) * CharacterBlendCurve.SmoothSlope(entering) / Clock.BlendIn : 0f;
                return weight;
            }
            float fade = Clock.FadeSeconds > 0f ? Mathf.Clamp01((float)(at - Clock.FadeAt) / Clock.FadeSeconds) : 1f;
            slope = Clock.FadeSeconds > 0f ? -weight * CharacterBlendCurve.SmoothSlope(fade) / Clock.FadeSeconds : 0f;
            return weight * (1f - Mathf.SmoothStep(0f, 1f, fade));
        }
    }
}
