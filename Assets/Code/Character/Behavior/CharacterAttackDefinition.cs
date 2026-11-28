using System;
using UnityEngine;

namespace ThreeC.CharacterBehavior
{
    // 保存一招的逻辑阶段、播放时长、转移路线及准入规则。
    [Serializable]
    internal class CharacterAttackDefinition
    {
        [InspectorName("显示名称")] public string Name;
        [InspectorName("后续路线"), Tooltip("同类候选按列表顺序选择。输入按路线自己的窗口受理。")] public CharacterAttackLink[] Links = Array.Empty<CharacterAttackLink>();
        [Min(0f), InspectorName("动画持续时间（秒）")] public float AnimationDurationSeconds = 1f;
        [Min(0f), InspectorName("进入缓入（秒）")] public float EntryBlendSeconds = 0.2f;
        [Min(0f), InspectorName("主体持续（秒）")] public float ActiveSeconds = 0.4f;
        [Min(0f), InspectorName("后摇淡出（秒）")] public float RecoverySeconds = 0.4f;
        [InspectorName("前移")] public CharacterForwardMotionSettings ForwardMotion = new CharacterForwardMotionSettings();
        internal CharacterForwardProfile FrozenForward { get; private set; }
        internal float Duration => EntryBlendSeconds + ActiveSeconds + RecoverySeconds;
        internal bool HasValidAnimationDuration => AnimationDurationSeconds > 0f && !float.IsInfinity(AnimationDurationSeconds);
        internal virtual bool IsUsable => EntryBlendSeconds >= 0f && ActiveSeconds > 0f && RecoverySeconds >= 0f &&
            !float.IsInfinity(Duration);
        // 将本招阶段与当前角色的移动交还时长冻结在同一表现时钟中。
        internal CharacterAttackPresentation CapturePresentation(float moveBlendSeconds) => new CharacterAttackPresentation(
            AnimationDurationSeconds, EntryBlendSeconds, ActiveSeconds, RecoverySeconds, moveBlendSeconds);

        // 锁定已获准招式的参数，后续路线仍由所属攻击表提供。
        internal CharacterAttackDefinition Snapshot()
        {
            var copy = (CharacterAttackDefinition)MemberwiseClone();
            copy.Links = null;
            // 预测表和已受理请求的二次快照只共享不可变样本，不触碰作者曲线。
            if (ForwardMotion != null) copy.FrozenForward = ForwardMotion.Capture(Duration, out _);
            copy.ForwardMotion = null;
            return copy;
        }

        // 检查本角色在预计进入时刻能否使用此招。
        internal virtual CharacterBehaviorRejectReason CheckEntry(double time, double skillReadyAt) => default;

        // 成功进入后按该招规则更新技能就绪时刻。
        internal virtual void OnEntered(double time, ref double readyAt) { }
    }

    // 维护技能二的冷却参数，按角色时钟锁定再次可用时刻。
    [Serializable]
    internal sealed class CharacterSkillAttackSettings : CharacterAttackDefinition
    {
        [Min(0f), InspectorName("技能冷却（秒）")] public float CooldownSeconds = 3f;
        internal override bool IsUsable => base.IsUsable && CooldownSeconds >= 0f && !float.IsInfinity(CooldownSeconds);

        // 在预输入计划时刻与实际进入时刻检查技能冷却。
        internal override CharacterBehaviorRejectReason CheckEntry(double time, double skillReadyAt) =>
            skillReadyAt > time + CharacterAttackStateMachine.Tolerance ? CharacterBehaviorRejectReason.Cooldown : default;

        // 从本次成功进入时刻开始计时。
        internal override void OnEntered(double time, ref double readyAt) => readyAt = time + CooldownSeconds;
    }
}
