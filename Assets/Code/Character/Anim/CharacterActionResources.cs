using System;
using System.Collections.Generic;
using UnityEngine;

namespace ThreeC.CharacterBehavior
{
    // 保存主线程动作键到烘焙状态的独立索引，提交时直接核对当前模型绑定与原始素材。
    internal sealed class CharacterActionResources
    {
        private readonly CharacterClipPlayback clips;
        private readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>(StringComparer.Ordinal);

        // 保存动作默认入点、播放速率及接管区间，避免提交时再次查询播放图。
        private readonly struct Entry
        {
            internal readonly CharacterClipState State;
            internal readonly float Phase, Rate, LayerBlend, Transition;
            internal readonly CharacterActionHandoffSettings Handoff;

            // 复制已解析的绑定参数；接管配置由语义规则持有冻结副本。
            internal Entry(CharacterClipState state, in CharacterAnimationBinding binding, float rate, CharacterActionHandoffSettings handoff)
            {
                State = state;
                Phase = binding.Start;
                Rate = rate;
                LayerBlend = binding.LayerBlend;
                Transition = binding.Transition;
                Handoff = handoff;
            }
        }

        // 借用播放端同一套模型与播放库兼容性判断，受理不会更新图或选姿状态。
        internal CharacterActionResources(CharacterClipPlayback clips) => this.clips = clips;

        // 资源重绑开始时撤销上一装配公布的动作键。
        internal void Clear() => entries.Clear();

        // 装配变更时保存语义参数与状态引用，后续素材替换立即可见。
        internal void Publish(string key, CharacterClipState state, in CharacterAnimationBinding binding, float rate,
            CharacterActionHandoffSettings handoff) => entries[key] = new Entry(state, binding, rate, handoff);

        // 判断当前宿主是否接受这个键的持续请求。
        internal bool CanSubmit(string key) =>
            key != null && entries.TryGetValue(key, out var entry) && entry.State.Clip && clips.Available;

        // 核对单次动作仍绑定到相同的素材。
        internal int ClipId(string key) =>
            key != null && entries.TryGetValue(key, out var entry) && clips.Available ? entry.State.OneShotClipId(out _) : 0;

        // 将资源默认值与请求覆盖合并，冻结入点至末尾的素材时钟。
        internal bool TryClock(in CharacterOneShotRequest request, double start, out CharacterPlaybackClock clock, out int clip)
        {
            clock = default;
            clip = 0;
            if (request.Key == null || !entries.TryGetValue(request.Key, out var entry) || !clips.Available) return false;
            clip = entry.State.OneShotClipId(out float length);
            if (clip == 0) return false;
            float phase = request.StartPhase ?? entry.Phase;
            if (!(phase >= 0f && phase <= 1f)) return false;
            float duration = request.Duration ?? (length * (1f - phase) / entry.Rate);
            float fullDuration = phase < 1f ? duration / (1f - phase) : duration;
            var handoff = entry.Handoff;
            float transition = request.Transition ?? (handoff != null ? Mathf.Max(0f, handoff.FullFrom - phase) * fullDuration :
                Mathf.Max(entry.LayerBlend, entry.Transition * length));
            clock = new CharacterPlaybackClock(start, duration, transition, phase, handoff?.StartAtZero == true);
            if (handoff != null && clock.Valid)
                clock.FadeOut(start + Mathf.Max(0f, handoff.ReleaseFrom - phase) * fullDuration,
                    (1f - Mathf.Max(handoff.ReleaseFrom, phase)) * fullDuration);
            return clock.Valid;
        }
    }
}
