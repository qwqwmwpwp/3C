using UnityEngine;

namespace ThreeC.CharacterBehavior
{
    // 将状态机的招式交接与预输入结果发布到外层攻击行为的执行日志。
    internal interface ICharacterAttackEvents
    {
        // 分配一次接续请求的身份。
        long NewRequest();
        // 记录接续请求的受理、拒绝或执行结果。
        void Record(long request, CharacterBehaviorRequestStatus status, CharacterBehaviorRejectReason reason = default,
            CharacterBufferEvent buffer = default, double? at = null);
        // 完成旧招对应的行为执行记录。
        void EndMove();
        // 为新招建立行为执行记录。
        void StartMove(long request);
        // 撤销失败的交接并发布拒绝原因。
        void FailSwitch(long request, CharacterBufferEvent buffer, double at);
    }

    // 接入外层行为准入和生命周期，并将招式推进委托给角色独占的攻击状态机。
    internal sealed class CharacterAttackBehavior : CharacterBehavior, ICharacterAttackEvents
    {
        private readonly CharacterAttackStateMachine machine;
        internal CharacterAttackState State => machine.State;
        public override bool DefersCompletionAtEndpoint => true;
        public override float InputEndpointTolerance => CharacterAttackStateMachine.Tolerance;
        protected override object ExclusiveRuntimeStorage => machine;
        public override CharacterBehaviorPhase Phase => machine.Phase;
        public override bool IsComplete => machine.IsComplete;
        public override double NextBoundaryDelay => machine.NextBoundaryDelay;

        // 为本行为创建独立的状态机与接续缓存。
        internal CharacterAttackBehavior(CharacterAttackLookup table) => machine = new CharacterAttackStateMachine(table, this);

        // 为外层行为准入选定首招并锁定报价。
        internal override CharacterBehaviorStart PrepareStart(CharacterBehaviorContext context, out CharacterBehaviorRejectReason reason)
        {
            reason = CharacterBehaviorRejectReason.StateCondition;
            if (IsActive) return null;
            var target = machine.SelectOpening(context, out reason);
            return target.Id == 0 ? null : new CharacterAttackStart(context, GetStaminaCost(context), target);
        }

        // 当前状态退出后将攻击许可交还行为流程。
        public override bool ShouldContinue(CharacterBehaviorContext context) => machine.HasState;

        // 获准后启动已选首招并打开行为生命周期。
        internal override void StartPrepared(CharacterBehaviorStart request)
        {
            machine.StartAttack(request.Context, ((CharacterAttackStart)request).Target);
            base.Start(request.Context);
        }

        // 在外层释放攻击许可前，优先处理招式终点的接续。
        internal bool TryContinueAtEndpoint(CharacterBehaviorContext context) => machine.TryContinueAtEndpoint(context);

        // 推进招式时钟及路线，普通位移由移动行为计算。
        public override Vector2 Update(CharacterBehaviorContext context)
        {
            machine.Advance(context);
            return Vector2.zero;
        }

        // 将当前状态机的禁行区间交给调度器，与其他行为的移动约束一起裁决。
        internal CharacterAttackMovementWindow CaptureMovement(double time) => machine.CaptureMovement(time);

        // 记录收招时首次获准的普通移动，再发布本步招式观测和开始边沿。
        internal override void RecordOutcome(bool moveApproved, ref CharacterBehaviorStep step)
        {
            if (!machine.HasState) return;
            if (moveApproved && step.OrdinarySpeedLimit > 0f) machine.RecordRecoveryMove(step.StartSeconds);
            ReadOutcome(ref step);
            step.AttackMoveStarted = machine.MoveStarted;
        }

        // 发布招式观测，并将当前实例选用的通用前移功能交给运动指令。
        internal override void ReadOutcome(ref CharacterBehaviorStep step)
        {
            step.Attack = State;
            if (machine.HasState) step.ForwardMotion = machine.ForwardMotion;
        }

        // 将状态机的独立运行数据复制给预测副本。
        protected override void CopyRuntimeStateTo(CharacterBehavior target) =>
            machine.CopyTo(((CharacterAttackBehavior)target).machine);

        // 仅撤销失效输入留下的预输入。
        protected override void OnInputContinuityEnded() => machine.CancelBufferedInput();

        // 释放当前招式及其限制，跨招冷却由状态机继续保存。
        public override void End()
        {
            machine.End();
            base.End();
        }

        // 重置行为生命周期和本角色的跨招冷却。
        internal override void Reset()
        {
            base.Reset();
            machine.Reset();
        }

        // 为状态机接续分配外层请求号。
        long ICharacterAttackEvents.NewRequest() => Journal?.NewRequest() ?? 0;

        // 记录当前行为实例的接续决定。
        void ICharacterAttackEvents.Record(long request, CharacterBehaviorRequestStatus status,
            CharacterBehaviorRejectReason reason, CharacterBufferEvent buffer, double? at) =>
            Journal?.Record(RegisteredId, request, Execution.Instance, status, reason, buffer: buffer, at: at);

        // 在旧招阶段仍可读时结束旧执行记录。
        void ICharacterAttackEvents.EndMove() => Journal?.End(this, CharacterBehaviorEndReason.Completed);

        // 使用新招阶段创建接续后的执行记录。
        void ICharacterAttackEvents.StartMove(long request) => Journal?.Start(this, request);

        // 发布失败的接续并撤销外层活动标记。
        void ICharacterAttackEvents.FailSwitch(long request, CharacterBufferEvent buffer, double at)
        {
            IsActive = false;
            Journal?.Record(RegisteredId, request, Execution.Instance, CharacterBehaviorRequestStatus.Rejected,
                CharacterBehaviorRejectReason.InvalidConfiguration,
                buffer: buffer == CharacterBufferEvent.Executed ? CharacterBufferEvent.Cancelled : default, at: at);
        }
    }
}
