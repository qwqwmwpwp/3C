using System;
using ThreeC.Player;
using UnityEngine;

namespace ThreeC.CharacterBehavior
{
    // 汇总角色攻击状态的定义、起手入口和各状态的可选转移。
    [CreateAssetMenu(menuName = "3C/角色数据/02 攻击状态表", fileName = "02 攻击状态表")]
    public sealed class CharacterComboTable : ScriptableObject
    {
        [SerializeField, InspectorName("攻击状态总表")] internal CharacterAttackTable Data = new CharacterAttackTable();

#if UNITY_EDITOR
        // 编辑时核对四招的数值、起手与接续路线。
        private void OnValidate() => CharacterComboValidation.CheckTable(Data, problem => Debug.LogWarning($"{name} / {problem}", this));
#endif
    }

    // 持有四个具名攻击状态及其公共起手规则，状态身份由字段固定。
    [Serializable]
    internal sealed class CharacterAttackTable
    {
        [InspectorName("禁止普通移动的阶段")] public CharacterBehaviorPhase BlockedMovementPhases;
        [InspectorName("允许短突进打断的阶段")] public CharacterBehaviorPhase DashInterruptPhases =
            CharacterBehaviorPhase.Startup | CharacterBehaviorPhase.Recovery;
        [InspectorName("起手路线"), Tooltip("按列表顺序匹配按键与起手移动条件。")] public CharacterAttackOpener[] Openers = Array.Empty<CharacterAttackOpener>();

        [InspectorName("轻击一")] public CharacterAttackDefinition LightOne = new CharacterAttackDefinition { Name = "轻击一" };
        [InspectorName("轻击二")] public CharacterAttackDefinition LightTwo = new CharacterAttackDefinition { Name = "轻击二" };
        [InspectorName("重击")] public CharacterAttackDefinition Heavy = new CharacterAttackDefinition { Name = "重击" };
        [InspectorName("技能二")] public CharacterSkillAttackSettings SkillTwo = new CharacterSkillAttackSettings { Name = "技能二" };

        // 将路线和动画映射使用的稳定编号解析到对应的具名字段。
        internal CharacterAttackDefinition Find(int id) => (CharacterAttackMove)id switch {
            CharacterAttackMove.LightOne => LightOne,
            CharacterAttackMove.LightTwo => LightTwo,
            CharacterAttackMove.Heavy => Heavy,
            CharacterAttackMove.SkillTwo => SkillTwo,
            _ => null
        };

        // 冻结四招的执行参数与路线，预测线程只读取本次捕获的数据。
        internal CharacterAttackTable Snapshot()
        {
            var copy = (CharacterAttackTable)MemberwiseClone();
            copy.Openers = (CharacterAttackOpener[])Openers?.Clone();
            copy.LightOne = Freeze(LightOne);
            copy.LightTwo = Freeze(LightTwo);
            copy.Heavy = Freeze(Heavy);
            copy.SkillTwo = Freeze(SkillTwo);
            return copy;
        }

        // 保留具名字段的具体类型，并为该预测表复制可编辑的后续路线。
        private static T Freeze<T>(T source) where T : CharacterAttackDefinition
        {
            if (source == null) return null;
            var copy = (T)source.Snapshot();
            copy.Links = (CharacterAttackLink[])source.Links?.Clone();
            return copy;
        }
    }

    // 定义从非攻击状态按键进入首招的条件与目标。
    [Serializable]
    internal struct CharacterAttackOpener
    {
        [InspectorName("按键")] public AttackButton Button;
        [InspectorName("目标状态")] public CharacterAttackMove To;
        [InspectorName("起手移动条件")] public CharacterComboOpeningCondition OpeningCondition;
    }

    // 指定当前招式按键、到达进度或自然完成时的接续方式。
    internal enum CharacterAttackTrigger
    {
        [InspectorName("按键")] Input,
        [InspectorName("到达指定进度")] Time,
        [InspectorName("状态完成")] Completed
    }

    // 定义当前招式的一条接续路线及其输入窗口或触发时刻。
    [Serializable]
    internal struct CharacterAttackLink
    {
        [InspectorName("触发方式")] public CharacterAttackTrigger Trigger;
        [InspectorName("按键")] public AttackButton Button;
        [InspectorName("目标状态")] public CharacterAttackMove To;
        [InspectorName("首招移动条件")] public CharacterComboOpeningCondition OpeningCondition;
        [Range(0f, 1f), InspectorName("开放接续 / 定时转移进度"), Tooltip("按本招三段总时长换算归一化进度。")] public float LinkStart;
        [Range(0f, 1f), InspectorName("关闭输入进度")] public float LinkEnd;
        [Min(0f), InspectorName("提前输入（秒）"), Tooltip("在接续窗口开放前允许缓存按键的秒数。")] public float EarlySeconds;
        internal bool HasValidTime => LinkStart >= 0f && LinkStart <= 1f;
        internal bool HasValidWindow => HasValidTime && LinkStart <= LinkEnd && LinkEnd > 0f && LinkEnd <= 1f &&
            EarlySeconds >= 0f && !float.IsInfinity(EarlySeconds);

        // 将接续开放或定时触发进度换算为状态内秒数。
        internal float TriggerSeconds(float duration) => LinkStart * duration;

        // 换算输入窗口的最早受理、开放和关闭时刻，提前量按运行时时钟精度计算。
        internal void GetInputWindow(float duration, out double earliest, out float open, out float close)
        {
            open = TriggerSeconds(duration);
            close = LinkEnd * duration;
            earliest = Math.Max(0d, (double)open - EarlySeconds);
        }
    }

    // 以最初的首招分类限制本条路线。
    internal enum CharacterComboOpeningCondition
    {
        [InspectorName("不限")] Any,
        [InspectorName("移动起手")] Moving,
        [InspectorName("待机起手")] Standing
    }
}
