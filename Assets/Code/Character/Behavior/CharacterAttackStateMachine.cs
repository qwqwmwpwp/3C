using System;
using System.Collections.Generic;
using ThreeC.Player;

namespace ThreeC.CharacterBehavior
{
    // 维护一个角色的攻击状态机、接续和跨招冷却，并按共享阶段规则限制普通移动。
    internal sealed class CharacterAttackStateMachine
    {
        internal const float Tolerance = 0.000001f;
        private readonly CharacterAttackLookup table;
        private readonly ICharacterAttackEvents events;
        private double skillReadyAt; // 本角色技能二的下一次可用时刻。
        private readonly HashSet<int> enteredAtInstant = new HashSet<int>();
        private readonly HashSet<int> processedTimeLinks = new HashSet<int>(); // 本状态实例已到达过阈值的路线下标。
        private double instant = double.NaN;
        private CharacterAttackExecution current;
        private int id;
        private string stateName, bufferResult;
        private long instance;
        private float startProgress;
        private double startedAt;
        private double? recoveryMoveAt;
        private bool movingOpening, firstStep, moveStarted, recoveryAtStepStart;
        private CharacterAttackPending pending;
        internal CharacterAttackState State => current == null ? default :
            new CharacterAttackState(id, stateName, instance, current, startProgress, startedAt, recoveryMoveAt, pending, bufferResult);
        internal bool HasState => current != null;
        internal CharacterForwardMotion ForwardMotion => current?.ForwardMotion ?? default;
        internal bool MoveStarted => moveStarted;
        internal CharacterBehaviorPhase Phase => current?.Phase ?? CharacterBehaviorPhase.Active;
        internal bool IsComplete => current == null || current.IsComplete;
        internal double NextBoundaryDelay => current == null ? double.PositiveInfinity :
            NextEndpoint(current.NextBoundary) - current.Elapsed;

        // 绑定本角色的状态表和行为事件接收者。
        internal CharacterAttackStateMachine(CharacterAttackLookup table, ICharacterAttackEvents events)
        {
            this.table = table;
            this.events = events;
        }

        // 冻结当前招式时钟上的共享禁行阶段，尚未执行的预输入不参与当前裁决。
        internal CharacterAttackMovementWindow CaptureMovement(double time) =>
            current?.CaptureMovement(time, table.BlockedMovementPhases) ?? default;

        // 只在收招区间起点已有普通移动许可时记录首次交接，接招会建立独立时刻。
        internal void RecordRecoveryMove(double time)
        {
            if (recoveryMoveAt.HasValue || !recoveryAtStepStart) return;
            double at = Math.Max(time, current.Presentation.RecoveryAt(startedAt));
            recoveryMoveAt = at;
            current.ForwardMotion.ReleaseAt(current.Presentation.MoveReleaseEnd(startedAt, at));
        }

        // 按本批按键的原始顺序解析首个可进入的攻击状态。
        internal CharacterAttackTarget SelectOpening(CharacterBehaviorContext context, out CharacterBehaviorRejectReason reason)
        {
            reason = CharacterBehaviorRejectReason.NoRoute;
            var presses = context.Input.AttackPresses;
            bool moving = IsMoving(context);
            for (int i = 0; i < presses.Count; i++)
            {
                var target = SelectOpener(presses[i], moving, context.SimulationTime, out var failure);
                if (target.Id != 0) { reason = default; return target; }
                if (i == 0) reason = failure;
            }
            return default;
        }

        // 按表顺序匹配一个按键的首招条件，并返回首个可准入目标或有效拒绝原因。
        private CharacterAttackTarget SelectOpener(AttackButton button, bool moving, double time,
            out CharacterBehaviorRejectReason reason)
        {
            reason = CharacterBehaviorRejectReason.NoRoute;
            if (button == AttackButton.None) return default;
            foreach (var opener in table.Openers)
            {
                if (opener.Button != button) continue;
                var failure = CharacterBehaviorRejectReason.StateCondition;
                if (AllowsOpening(opener.OpeningCondition, moving))
                {
                    var target = table.Resolve(opener.To, time, this, out failure);
                    if (target.Id != 0) { reason = default; return target; }
                }
                if (reason == CharacterBehaviorRejectReason.NoRoute) reason = failure;
            }
            return default;
        }

        // 从首招进入时的实际地速判断本次整个连招的移动起手分类。
        private static bool IsMoving(CharacterBehaviorContext context) => context.GroundVelocity.sqrMagnitude > 0.0025f;

        // 判断路线条件是否接受本次首招的地速分类。
        private static bool AllowsOpening(CharacterComboOpeningCondition condition, bool moving) => condition == CharacterComboOpeningCondition.Any ||
            condition == (moving ? CharacterComboOpeningCondition.Moving : CharacterComboOpeningCondition.Standing);

        // 所有路径共用同一套定义、冷却及状态专属准入检查。
        internal CharacterBehaviorRejectReason CheckAdmission(CharacterAttackDefinition definition, double time)
        {
            if (!definition.IsUsable) return CharacterBehaviorRejectReason.InvalidConfiguration;
            return definition.CheckEntry(time, skillReadyAt);
        }

        // 打开已批准的攻击许可，锁定本次连招的首招分类。
        internal void StartAttack(CharacterBehaviorContext context, CharacterAttackTarget target)
        {
            movingOpening = IsMoving(context);
            bufferResult = null;
            enteredAtInstant.Clear();
            Enter(target, context);
            firstStep = true;
        }

        // 创建并进入目标实例，统一更新状态身份、动画交接和从进入时刻起算的冷却。
        private void Enter(CharacterAttackTarget target, CharacterBehaviorContext context)
        {
            processedTimeLinks.Clear();
            current = new CharacterAttackExecution(target.Definition, context);
            id = target.Id;
            stateName = target.Name;
            instance++;
            startProgress = current.Progress;
            startedAt = context.SimulationTime;
            recoveryMoveAt = null;
            recoveryAtStepStart = false;
            moveStarted = true;
            BeginInstant(context.SimulationTime);
            enteredAtInstant.Add(id);
            target.Definition.OnEntered(context.SimulationTime, ref skillReadyAt);
        }

        // 同一角色时刻最多进入每个目标一次，避免零耗时自环及多状态环。
        private void BeginInstant(double at)
        {
            if (at == instant) return;
            instant = at;
            enteredAtInstant.Clear();
        }

        // 按列表顺序选择窗口内可在计划时刻进入的同键接续。
        private CharacterAttackTarget SelectInput(ReadOnlySpan<CharacterAttackLink> links, AttackButton button,
            CharacterBehaviorContext context, out double at, out double expires, out CharacterBehaviorRejectReason reason)
        {
            at = expires = 0d;
            reason = CharacterBehaviorRejectReason.NoRoute;
            if (button == AttackButton.None) return default;
            foreach (var link in links)
            {
                if (link.Trigger != CharacterAttackTrigger.Input || link.Button != button) continue;
                CharacterBehaviorRejectReason failure = default;
                if (!AllowsOpening(link.OpeningCondition, movingOpening))
                    failure = CharacterBehaviorRejectReason.StateCondition;
                else if (!link.HasValidWindow)
                    failure = CharacterBehaviorRejectReason.InvalidConfiguration;
                else
                {
                    link.GetInputWindow(current.Duration, out double earliest, out float open, out float close);
                    expires = close;
                    at = Math.Max(open, current.Elapsed);
                    if (current.Elapsed + Tolerance < earliest || current.Elapsed > expires + Tolerance)
                        failure = CharacterBehaviorRejectReason.OutsideWindow;
                }
                if (failure == default)
                {
                    var target = table.Resolve(link.To, context.SimulationTime + (at - current.Elapsed), this, out failure);
                    if (target.Id != 0) { reason = default; return target; }
                }
                if (reason == CharacterBehaviorRejectReason.NoRoute) reason = failure;
            }
            return default;
        }

        // 按键窗口合格且目标可准入时才覆盖一个预输入槽。
        private void ReadLinks(CharacterBehaviorContext context, bool allowNewOpening = false)
        {
            var presses = context.Input.AttackPresses;
            if (presses.Count == 0) return;
            var links = table.Links(id);
            for (int i = 0; i < presses.Count; i++)
            {
                var target = SelectInput(links, presses[i], context, out double at, out double expires, out var reason);
                // 终点处未成为接续的输入仍可作为新首招，交给外层裁决记录唯一结果。
                if (allowNewOpening && reason != default) continue;
                long request = events.NewRequest();
                if (reason != default)
                {
                    bufferResult = reason switch {
                        CharacterBehaviorRejectReason.NoRoute => "未覆盖：当前状态无此路线",
                        CharacterBehaviorRejectReason.OutsideWindow => "未覆盖：窗口外",
                        CharacterBehaviorRejectReason.Cooldown => "未覆盖：接续时仍在冷却",
                        CharacterBehaviorRejectReason.StateCondition => "未覆盖：状态条件不满足",
                        _ => "未覆盖：路线或目标配置无效"
                    };
                    events.Record(request, CharacterBehaviorRequestStatus.Rejected, reason);
                    continue;
                }
                bufferResult = pending.Target.Id == 0 ? "已预输入" : "后一次输入已覆盖";
                CloseBuffer(CharacterBufferEvent.Overwritten);
                pending = new CharacterAttackPending { Request = request, Target = target, At = at, Expires = expires };
                events.Record(request, CharacterBehaviorRequestStatus.Buffered, buffer: CharacterBufferEvent.Buffered);
            }
        }

        // 优先执行已完成招式的端点接续，无可进入的目标时把本批按键留作新请求。
        internal bool TryContinueAtEndpoint(CharacterBehaviorContext context)
        {
            startProgress = current.Progress;
            moveStarted = false;
            ReadLinks(context, allowNewOpening: true);
            if (!TrySwitch(context)) return false;
            // 本批按键已交给原招，新实例本步只接收持续输入。
            firstStep = true;
            return true;
        }

        // 释放尚未执行的预输入并记录其终止事件。
        private void CloseBuffer(CharacterBufferEvent change, CharacterBehaviorRejectReason reason = default, double? at = null)
        {
            if (pending.Target.Id == 0) return;
            events.Record(pending.Request, CharacterBehaviorRequestStatus.Rejected, reason, buffer: change, at: at);
            pending = default;
        }

        // 在状态报告的下个时刻与未到达的输入、时间路线之间取最近的边界。
        private double NextEndpoint(double next)
        {
            if (pending.Target.Id != 0 && pending.At > current.Elapsed) next = Math.Min(next, pending.At);
            var links = table.Links(id);
            if (links.IsEmpty) return next;
            for (int i = 0; i < links.Length; i++)
            {
                var link = links[i];
                if (link.Trigger != CharacterAttackTrigger.Time || processedTimeLinks.Contains(i) ||
                    !link.HasValidTime || !AllowsOpening(link.OpeningCondition, movingOpening)) continue;
                double time = link.TriggerSeconds(current.Duration);
                if (time > current.Elapsed) next = Math.Min(next, time);
            }
            return next;
        }

        // 优先执行已到时的预输入，再按表顺序匹配定时或完成路线。
        private bool TrySwitch(CharacterBehaviorContext context)
        {
            BeginInstant(context.SimulationTime);
            if (pending.Target.Id != 0 && pending.At <= current.Elapsed + Tolerance)
            {
                var reason = current.Elapsed > pending.Expires + Tolerance ? CharacterBehaviorRejectReason.OutsideWindow :
                    CheckAdmission(pending.Target.Definition, context.SimulationTime);
                if (reason == default)
                {
                    var accepted = pending;
                    pending = default;
                    Switch(accepted.Target, context, accepted.Request, CharacterBufferEvent.Executed);
                    return true;
                }
                CloseBuffer(CharacterBufferEvent.Expired, reason, context.SimulationTime);
            }
            var links = table.Links(id);
            for (int i = 0; i < links.Length; i++)
            {
                var link = links[i];
                if (!AllowsOpening(link.OpeningCondition, movingOpening)) continue;
                bool matches = link.Trigger switch {
                    CharacterAttackTrigger.Completed => current.IsComplete,
                    CharacterAttackTrigger.Time => ConsumeTimeLink(i, link),
                    _ => false
                };
                if (matches && TryAutomatic(link, context)) return true;
            }
            return false;
        }

        // 阈值首次到达时先消费该定时路线；冷却、专属条件或防环检查拒绝后均不再重试。
        private bool ConsumeTimeLink(int index, CharacterAttackLink link)
        {
            if (!link.HasValidTime || processedTimeLinks.Contains(index)) return false;
            bool reached = current.Progress >= link.LinkStart ||
                current.Elapsed >= link.TriggerSeconds(current.Duration);
            return reached && processedTimeLinks.Add(index);
        }

        // 检查同刻防环和目标准入，再进入定时或完成路线指定的招式。
        private bool TryAutomatic(CharacterAttackLink link, CharacterBehaviorContext context)
        {
            if (enteredAtInstant.Contains((int)link.To)) return false;
            var target = table.Resolve(link.To, context.SimulationTime, this, out _);
            if (target.Id == 0) return false;
            Switch(target, context, events.NewRequest(), default);
            return true;
        }

        // 交接时先终结旧实例并清理其缓存，再进入新状态并发布对应执行号。
        private void Switch(CharacterAttackTarget target, CharacterBehaviorContext context, long request, CharacterBufferEvent buffer)
        {
            CloseBuffer(CharacterBufferEvent.Cancelled, at: context.SimulationTime);
            events.EndMove();
            try
            {
                ClearCurrent();
                Enter(target, context);
                events.StartMove(request);
            }
            catch
            {
                ClearCurrent();
                events.FailSwitch(request, buffer, context.SimulationTime);
                throw;
            }
            events.Record(request, CharacterBehaviorRequestStatus.Started, buffer: buffer, at: context.SimulationTime);
        }

        // 正时长区间只推进当前招式，在零时长端点裁决同刻的全部接续。
        internal void Advance(CharacterBehaviorContext context)
        {
            if (current == null) return;
            moveStarted = firstStep;
            recoveryAtStepStart = current.Phase == CharacterBehaviorPhase.Recovery;
            startProgress = current.Progress;
            if (!firstStep) ReadLinks(context);
            firstStep = false;
            if (context.DeltaTime > 0f)
                current.Advance(context.DeltaTime, NextEndpoint(current.NextBoundary));
            else
            {
                // 自动路线可连续发生；同一时刻进入过的目标由 TrySwitch 排除。
                while (TrySwitch(context)) { }
            }
        }

        // 将活动实例、缓存、冷却、定时路线消费记录及零时刻防环状态独立复制到预测流程。
        internal void CopyTo(CharacterAttackStateMachine copy)
        {
            copy.current = current?.CopyForPrediction();
            copy.id = id;
            copy.stateName = stateName;
            copy.instance = instance;
            copy.startProgress = startProgress;
            copy.startedAt = startedAt;
            copy.recoveryMoveAt = recoveryMoveAt;
            copy.recoveryAtStepStart = recoveryAtStepStart;
            copy.firstStep = firstStep;
            copy.movingOpening = movingOpening;
            copy.moveStarted = moveStarted;
            copy.bufferResult = bufferResult;
            copy.pending = pending;
            copy.pending.Target = pending.Target.Snapshot();
            copy.skillReadyAt = skillReadyAt;
            copy.instant = instant;
            copy.enteredAtInstant.Clear();
            copy.enteredAtInstant.UnionWith(enteredAtInstant);
            copy.processedTimeLinks.Clear();
            copy.processedTimeLinks.UnionWith(processedTimeLinks);
        }

        // 输入连续性中断时只撤销未执行的接续。
        internal void CancelBufferedInput() => CloseBuffer(CharacterBufferEvent.Cancelled);

        // 释放当前招式的时钟、身份和定时路线记录。
        private void ClearCurrent()
        {
            current = null;
            id = 0;
            stateName = null;
            firstStep = moveStarted = false;
            processedTimeLinks.Clear();
        }

        // 在自然结束、外部接管或被打断时退出活动状态并保留跨许可冷却。
        internal void End()
        {
            CloseBuffer(CharacterBufferEvent.Cancelled);
            ClearCurrent();
        }

        // 角色重置时释放本代缓存和冷却，招式实例序号继续单调增长。
        internal void Reset()
        {
            skillReadyAt = 0d;
            enteredAtInstant.Clear();
            instant = double.NaN;
            pending = default;
            bufferResult = null;
        }
    }
}
