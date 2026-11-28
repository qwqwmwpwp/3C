using UnityEngine;

namespace ThreeC.CharacterBehavior
{
    // 固定四个攻击状态的序列化编号，供路线、动画与公开观测共用。
    public enum CharacterAttackMove
    {
        [InspectorName("无")] None = 0,
        [InspectorName("轻击一")] LightOne = 1,
        [InspectorName("轻击二")] LightTwo = 2,
        [InspectorName("重击")] Heavy = 3,
        [InspectorName("技能二")] SkillTwo = 4
    }

    // 维护一次招式的独立时钟，并向时间线报告下个阶段边界。
    internal sealed class CharacterAttackExecution
    {
        private readonly float entryEnd, activeEnd;
        internal CharacterForwardMotion ForwardMotion; // 时间线复制其值，后续交还只更新当前招式。
        internal double Elapsed { get; private set; }
        internal float Duration { get; }
        internal CharacterAttackPresentation Presentation { get; }
        internal bool IsComplete => Elapsed >= Duration;
        internal float Progress => Mathf.Clamp01((float)(Elapsed / Duration));
        internal double NextBoundary => Elapsed < entryEnd ? entryEnd : Elapsed < activeEnd ? activeEnd :
            Elapsed < Duration ? Duration : double.PositiveInfinity;
        internal CharacterBehaviorPhase Phase => Elapsed < entryEnd ? CharacterBehaviorPhase.Startup :
            Elapsed < activeEnd || activeEnd == Duration ? CharacterBehaviorPhase.Active : CharacterBehaviorPhase.Recovery;

        // 进入招式时按本实例的时钟和朝向锁定前移及阶段边界。
        internal CharacterAttackExecution(CharacterAttackDefinition definition, CharacterBehaviorContext context)
        {
            ForwardMotion = new CharacterForwardMotion(definition.FrozenForward, CharacterBehaviorId.Attack, context.SimulationTime, context.Facing);
            entryEnd = definition.EntryBlendSeconds;
            activeEnd = entryEnd + definition.ActiveSeconds;
            Duration = definition.Duration;
            Presentation = definition.CapturePresentation(context.Settings.AttackMoveBlendSeconds);
        }

        // 将当前执行时钟的阶段边界投影到角色时间轴，供真实马达和预测按值采样。
        internal CharacterAttackMovementWindow CaptureMovement(double time, CharacterBehaviorPhase phases) =>
            new CharacterAttackMovementWindow(phases, time + (entryEnd - Elapsed),
                time + (activeEnd - Elapsed), time + (Duration - Elapsed));

        // 将区间末时刻对齐到实际跨过的阶段或接续边界。
        internal void Advance(float seconds, double boundary)
        {
            double end = Elapsed + seconds;
            if (seconds >= (float)(boundary - Elapsed)) end = System.Math.Max(end, boundary);
            Elapsed = boundary == Duration ? System.Math.Min(end, boundary) : end;
        }

        // 复制纯值时钟，预测副本独立推进。
        internal CharacterAttackExecution CopyForPrediction() => (CharacterAttackExecution)MemberwiseClone();
    }

    // 保存本步最终执行状态及其动画时钟、实例号和预输入观测。
    public readonly struct CharacterAttackState
    {
        public int StateId { get; }
        public string Name { get; }
        public long InstanceId { get; }
        public CharacterBehaviorPhase Phase { get; }
        public float StartProgress { get; }
        public float Progress { get; }
        public float Duration { get; }
        internal CharacterAttackPresentation Presentation { get; }
        internal double StartedAt { get; }
        internal double? RecoveryMoveAt { get; }
        public double ElapsedSeconds { get; }
        public int BufferedStateId { get; }
        public float LinkAtSeconds { get; }
        public string BufferResult { get; }

        // 将运行实例此刻的时钟及本状态的动画交接参数冻结成公开观测。
        internal CharacterAttackState(int id, string name, long instance, CharacterAttackExecution execution, float start, double startedAt,
            double? recoveryMoveAt, in CharacterAttackPending pending, string result)
        {
            StateId = id;
            Name = name;
            InstanceId = instance;
            Phase = execution.Phase;
            StartProgress = start;
            Progress = execution.Progress;
            Duration = execution.Duration;
            Presentation = execution.Presentation;
            StartedAt = startedAt;
            RecoveryMoveAt = recoveryMoveAt;
            ElapsedSeconds = execution.Elapsed;
            BufferedStateId = pending.Target.Id;
            LinkAtSeconds = (float)pending.At;
            BufferResult = result;
        }
    }

    // 携带获准候选的目标编号、冻结的动作参数。
    internal readonly struct CharacterAttackTarget
    {
        internal readonly int Id;
        internal readonly string Name;
        internal readonly CharacterAttackDefinition Definition;

        // 锁定目标身份和定义，后续编辑不会改写已受理的请求。
        internal CharacterAttackTarget(int id, string name, CharacterAttackDefinition frozenDefinition)
        {
            Id = id;
            Name = name;
            Definition = frozenDefinition;
        }

        // 为另一个流程复制待执行目标定义。
        internal CharacterAttackTarget Snapshot() => Id == 0 ? default : new CharacterAttackTarget(
            Id, Name, Definition.Snapshot());
    }

    // 保存一个已接受输入的执行时刻、有效期及请求身份。
    internal struct CharacterAttackPending
    {
        internal CharacterAttackTarget Target;
        internal double At, Expires;
        internal long Request;
    }

    // 将已经选定的首招随外层行为准入申请交给攻击状态机。
    internal sealed class CharacterAttackStart : CharacterBehaviorStart
    {
        internal readonly CharacterAttackTarget Target;

        // 保存攻击准入时的角色上下文、报价和目标。
        internal CharacterAttackStart(CharacterBehaviorContext context, float cost, CharacterAttackTarget target)
            : base(context, cost) => Target = target;
    }
}
