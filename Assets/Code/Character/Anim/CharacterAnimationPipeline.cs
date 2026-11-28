using UnityEngine;

namespace ThreeC.CharacterBehavior
{
    /// <summary>只编排观测、语义选择、仲裁、资源解析与播放，统一播放图的生命周期与资源缓存失效。</summary>
    internal sealed class CharacterAnimationPipeline
    {
        private readonly Animator animator;
        private readonly CharacterBehaviorAnimator logContext;
        private readonly CharacterAnimationMotionObserver observer;
        private readonly CharacterAnimationModules modules;
        private CharacterAnimationPlaybackPlan committedPlan;
        public CharacterPosePipeline Pose => modules.Pose;
        private CharacterStrategySession Strategy => modules.Strategy;
        private readonly CharacterAnimationStepHistory steps;
        private CharacterPresentationWork batch;
        private readonly CharacterPresentationJob planning;
        private long deliveredEndVersion;
        private int stateVersion;
        internal double? EvaluationTime => modules.Composer.EvaluatingAt;
        private bool animatorUnavailable;
        private bool clearMotionSources, resetPlaybackTime;
        private int graphGeneration;
        private int? advancedSourceFrame;
#if UNITY_EDITOR
        private readonly CharacterAnimationDebugTrace debugTrace = new CharacterAnimationDebugTrace();
#endif

        // 从最近运动步恢复轨迹，并用当前表现状态初始化步态。
        public CharacterAnimationPipeline(Animator animator, CharacterAnimationConfiguration configuration,
            CharacterBehaviorAnimator logContext, CharacterAnimationMovement latestFrame, CharacterAnimationContext context,
            int currentStateVersion, int simulationVersion, bool requirePlayable)
        {
            this.animator = animator;
            this.logContext = logContext;
            observer = new CharacterAnimationMotionObserver(logContext.transform, configuration.IkTeleportDistance);
            modules = new CharacterAnimationModules(animator, logContext, configuration, requirePlayable);
            deliveredEndVersion = modules.Composer.PublishedEndVersion;
            planning = new CharacterPresentationJob(Plan, AbortFrame, modules.Composer.FinishPlan);
            steps = new CharacterAnimationStepHistory(modules);
            stateVersion = currentStateVersion;
            observer.Reset(latestFrame, simulationVersion);
            SynchronizeResources();
            Strategy.Detail?.ObserveContext(context);
        }

        // 核对当前播放库与模块影响，旧批次可在校验期间继续完成规划。
        internal AnimationModuleChanges PrepareModules(CharacterAnimationConfiguration config, bool refreshContents) =>
            modules.Prepare(config, refreshContents);

        // 交接旧配置下的固定步后重新装配模块。
        internal void Reconfigure(CharacterAnimationConfiguration config, AnimationModuleChanges changes, CharacterAnimationContext context, double time)
        {
            Join();
            if (batch.Pending) Discard(CharacterPlaybackEndSource.Rebind);
            steps.Consume(steps.Count, batch.Input);
            modules.Composer.SetTime(time);
            graphGeneration++;
            if (changes.GroundChanged) committedPlan = committedPlan.WithoutGround();
            Strategy.MarkBoundary(changes.GroundChanged ? "地面库或规则重新装配" : null);
            modules.Reconfigure(config, changes, context);
            observer.ConfigureTeleport(config.IkTeleportDistance);
        }

        // 只向当前行为代次提供运动观测。
        public CharacterAnimationMotion ReadMotion(CharacterAnimationMovement latestFrame, int currentStateVersion,
            int simulationVersion, bool simulating) => currentStateVersion == stateVersion
            ? observer.Read(latestFrame, simulationVersion, simulating) : default;

        // 在源帧记录实际位置与固定步投影，此入口只访问主线程独占的观测器。
        internal bool SampleMotion(CharacterAnimationMovement frame, int simulationVersion, bool simulating,
            out CharacterAnimationMotion motion, out bool resetPose)
        {
            bool received = observer.Receive(frame, simulationVersion, simulating, out resetPose);
            motion = observer.Read(frame, simulationVersion, simulating);
            return received;
        }

        // 读侧按接受顺序交接当前地面连续性内的实测固定步。
        internal void ReplayMotion(CharacterAnimationMovement frame, CharacterAnimationMotion motion, double time) =>
            steps.Add(frame, motion, time);

        // 预览表现覆盖，将产生的基线变化留在原顺序槽位等候最终仲裁。
        internal CharacterAnimationRequest? ReceiveContext(in CharacterAnimationContext context)
        {
            int generation = graphGeneration;
            var before = Strategy.Instance.GetIntent();
            if (generation != graphGeneration) return null;
            Strategy.Detail?.ObserveContext(context);
            var after = Strategy.Instance.GetIntent();
            return generation == graphGeneration && (before.SemanticKey != after.SemanticKey || before.InstanceId != after.InstanceId)
                ? after : (CharacterAnimationRequest?)null;
        }

        // 核验源帧后按原时刻登记基线优先级变化，与同帧动作命令保持顺序。
        internal void ApplyBaseline(in CharacterAnimationRequest request, double time) => modules.Composer.ChangeBaseline(request, time);

        // 在源帧末读取图步长，推迟求值时沿用这一份时间预算。
        internal float ReadGraphDelta(float deltaTime) => modules.Player.ReadGraphDelta(deltaTime);

        // 将封存的输入与上一次实际播放观测组成规划批次，处理停用和资源缺失。
        public bool Capture(CharacterAnimationMovement latestFrame, CharacterAnimationMotion motion,
            CharacterAnimationContext context, int currentStateVersion, int simulationVersion, bool simulating,
            int sourceFrame, float deltaTime, float graphDelta, double now, AnimationTrajectoryPublication forecast, AnimationGroundIntent groundIntent)
        {
            Join();
            if (batch.Pending) Discard();
            if (clearMotionSources)
            {
                // 外控可从片段事件重入，等到下一次采集再修改可播放图和 IK 作业。
                clearMotionSources = false;
                modules.Player.ClearMotionSources(resetPlaybackTime);
                resetPlaybackTime = false;
                Pose.ClearPose();
            }
#if UNITY_EDITOR
            debugTrace.CaptureSimulation(simulationVersion);
#endif
            if (animator == null || !animator.isActiveAndEnabled)
            {
                SynchronizeResources(force: !animator && !animatorUnavailable);
                int generationBeforeSteps = graphGeneration;
                steps.Consume(steps.Count, batch.Input);
                if (generationBeforeSteps != graphGeneration) return false;
                // Animator 停用时仍接收固定步，恢复时重发播放状态并重建步态相位。
                if (!animatorUnavailable)
                {
                    committedPlan = default;
                    Strategy.InvalidateMotion();
                    Pose.Invalidate();
                    modules.Player.CloseGraph();
                }
                else Strategy.Detail?.InvalidateMotion();
                animatorUnavailable = true;

#if UNITY_EDITOR
                Strategy.MarkBoundary("Animator 停用");
                debugTrace.SetStatus(CharacterAnimationDebugStatus.AnimatorUnavailable);
#endif
                return false;
            }
            animatorUnavailable = false;
            modules.Player.SetPaused(!simulating);
            bool ready = SynchronizeResources();
            if (!simulating || !ready)
            {
                int generationBeforeSteps = graphGeneration;
                steps.Consume(steps.Count, batch.Input);
                if (generationBeforeSteps != graphGeneration) return false;
                Strategy.Detail?.InvalidateMotion();
                if (ready && !simulating) Pose.SetFrozen(true);
                if (!ready) Pose.Invalidate();

#if UNITY_EDITOR
                Strategy.MarkBoundary(simulating ? "播放资源不可用" : "角色模拟暂停");
                if (!simulating)
                    debugTrace.SetStatus(CharacterAnimationDebugStatus.Paused);
#endif
                return false;
            }
            int generation = graphGeneration;
            int count = steps.Count;
            var feet = motion.IsValid ? Pose.ReadFeet(motion) : default;
            Strategy.Detail?.Capture(Pose, feet);
            var seen = modules.Playback.Capture(committedPlan.FullBody, feet);
            var input = new CharacterPresentationInput(latestFrame, context, motion, forecast, seen, feet,
                deltaTime, now, Pose.ReadStrategyBones(motion), Strategy.Setup, groundIntent, Pose.OrientationLookAhead);
            if (generation != graphGeneration || !steps.CaptureTrajectories(forecast, count)) return false;
            if (generation != graphGeneration) return false;
            if (!animator || !animator.isActiveAndEnabled || modules.Player.NeedsRebind)
            {
                steps.Clear();
                return false;
            }
            modules.Composer.SetTime(now);
            var sourceTime = new CharacterPlaybackFrameStep(now, 1d, deltaTime, graphDelta);
            modules.Resources.CaptureWeights(modules.Player.PreviewFrame(sourceFrame, sourceTime));
            modules.Composer.RetireChangedClips(modules.Resources);
            batch = new CharacterPresentationWork(input, count, sourceFrame, sourceTime, currentStateVersion, simulationVersion, animator.avatar);
            return true;
        }

        // 需要先交接动作的帧让工作线程推进固定步，将唯一一次候选选择放在实际仲裁之后。
        internal void Schedule(bool threaded, bool hasArbitrationChanges)
        {
            batch.DeferSelection = hasArbitrationChanges;
            planning.Schedule(threaded);
        }

        // 发布或复用可变模块前在主线程收回当前批次。
        internal void Join() => planning.Join();

        // 在片段事件触发暂停时等图退出本段求值，再冻结 Animator 和姿态缓存。
        internal void Freeze()
        {
            int generation = graphGeneration;
            modules.Player.AfterEvaluation(() =>
            {
                if (generation != graphGeneration || !animator || !animator.isActiveAndEnabled) return;
                modules.Player.SetPaused(true);
                Pose.SetFrozen(true);
            });
        }

        // 核对本批次的连续性、模型与播放图，暂停期间不提交旧候选。
        internal bool CanApply(int state, int simulation, bool simulating) =>
            simulating && animator && animator.isActiveAndEnabled && SynchronizeResources() && batch.Matches(state, simulation, animator.avatar);

        // 用同一份封存预测推进固定步并建立表现观测，仲裁已完整时即可试选。
        private void Plan()
        {
            using var sample = CharacterPresentationBatch.Planning.Auto();
            int generation = graphGeneration;
            modules.Composer.BeginPlan();
            batch.ClaimSteps();
            steps.Consume(batch.CoveredSteps, batch.Input, project: true);
            if (generation != graphGeneration || !batch.Pending) return;
            bool advanceTime = advancedSourceFrame != batch.SourceFrame;
            advancedSourceFrame = batch.SourceFrame;
            Strategy.Detail?.BeginFrame(batch.Input, advanceTime);
            if (generation != graphGeneration || !batch.Pending) return;
            batch.Observed = batch.Input.Observation;
            if (!batch.DeferSelection) SelectPose();
        }

        // 用当前仲裁、冻结观测和已提交的历史试选本批姿势。
        private void SelectPose()
        {
            Strategy.Select(batch.Input, batch.Observed, committedPlan, modules.Composer);
        }

        // 收回规划后只用最新获准的地面意图替换试选，其余时钟、回执和姿态按原批提交。
        internal void Apply(CharacterPresentationInbox inbox, CharacterAnimationMovement frame, CharacterAnimationMotion motion, double now)
        {
            if (!batch.Pending) return;
            try
            {
                modules.Composer.BeginPlan(); // 单次动作的完成回执随最终播放结果发布。
                ApplySelection(inbox, frame, motion, now);
                batch = default;
            }
            catch { AbortFrame(); throw; }
        }

        // 核对单次动作回执并重新选择，完成播放下发后发布最终结果。
        private void ApplySelection(CharacterPresentationInbox inbox, in CharacterAnimationMovement frame, in CharacterAnimationMotion measured, double now)
        {
            int generation = graphGeneration;
            // 片段和终态监听者都可能重置、暂停、换模或拆图，继续选姿前须保留原绑定。
            bool Current()
            {
                if (generation != graphGeneration) return false;
                if (!animator) { SynchronizeResources(force: true); return false; }
                if (!animator.isActiveAndEnabled || logContext.HasPendingConfiguration)
                {
                    Discard(CharacterPlaybackEndSource.Rebind);
                    return false;
                }
                if (!modules.Player.NeedsRebind) return true;
                SynchronizeResources();
                return false;
            }

            var intent = Strategy.Instance.GetIntent();
            if (!Current()) return;
            modules.Player.RegisterFrame(batch.SourceFrame, batch.SourceTime);
            // 只消费已经到达本批截止时刻的预约，尚未生效的请求留给后续批次。
            var settled = modules.Player.DrainRetired(
                modules.Composer, intent, batch.Input.Time, Pose, batch.Input.Motion, Current, ref committedPlan);
            if (!Current()) return;
            bool changed = settled.NeedsSelection;
            if (settled.PublishedEndVersion != deliveredEndVersion)
            {
                deliveredEndVersion = settled.PublishedEndVersion;
                logContext.PublishPlaybackSettled();
                if (!Current()) return;
            }
            var step = modules.Player.Remaining;
            if (changed)
            {
                modules.Resources.RefreshWeights(step);
                batch.Observed = modules.Playback.Capture(committedPlan.FullBody, batch.Input.Feet);
            }
            var latest = inbox.GroundIntents.Latest;
            var published = inbox.Trajectories.Read(latest.Revision);
            bool revised = latest.Revision > batch.Input.GroundIntent.Revision && latest.Time <= now;
            bool lostControl = measured.ExternallyControlled && !batch.Input.Motion.ExternallyControlled;
            if (Strategy.Detail != null && (revised || lostControl || published.PublicationRevision != batch.Input.PublicationRevision))
            {
                var input = new CharacterPresentationInput(batch.Input, latest, frame, measured, now, published, Pose.OrientationLookAhead);
                if (!Current()) return;
                Strategy.SelectGround(input, batch.Observed, committedPlan, modules.Composer);
                if (!Current()) return;
            }
            else if (changed || batch.DeferSelection)
            {
                SelectPose();
                if (!Current()) return;
            }
            // 扩展在试选查询中同步撤回预测时，用已结算历史作最后一次地面裁决，避免反复调用被撤回的来源。
            if (Strategy.Detail != null && (published.PublicationRevision != inbox.Trajectories.Revision ||
                latest.Revision != inbox.GroundIntents.Latest.Revision))
            {
                var measuredOnly = new AnimationTrajectoryPublication(true, null, 0, inbox.Trajectories.Revision);
                var input = new CharacterPresentationInput(batch.Input, inbox.GroundIntents.Latest, frame, measured, now, measuredOnly, 0f);
                Strategy.SelectGround(input, batch.Observed, committedPlan, modules.Composer);
                if (!Current()) return;
            }
            var strategy = Strategy;
            var plan = strategy.Plan;
            var motion = strategy.PoseMotion;
            var selection = strategy.Owners.WithPlaybackWeights(plan);
            batch.BeginApply();
            var emission = modules.Player.ApplyPlan(plan, step);
            modules.Composer.PublishReceipts();
            if (!Current()) return;
            modules.Composer.Commit(selection);
            modules.Player.PublishOneShotStarts(plan, emission, modules.Composer);
            committedPlan = plan;
            Pose.Prepare(selection, motion, plan, step); // 目标许可与当前片段混合、分层遮罩同步。
            bool evaluated = modules.Player.EvaluatePose(plan, step, modules.Composer, batch.Input.Time);
            if (!evaluated || !Current() || clearMotionSources) return; // 片段事件已切换到新的运动或模型基线。
            strategy.Commit(modules.Player);
#if UNITY_EDITOR
            var playback = debugTrace.Publish(plan, emission, modules.Player.CaptureDebugMix(), Pose.RootDebug);
            strategy.Detail?.Publish(playback, batch.Input.Time, batch.Input.Frame.FrameNumber);
#endif
        }

        // 撤销本帧回执，已结算意图仍以固定步观测完成交接。
        internal void Discard(CharacterPlaybackEndSource source = CharacterPlaybackEndSource.BatchDiscarded)
        {
            try
            {
                if (!batch.Pending || batch.StepsConsumed) return;
                batch.ClaimSteps();
                steps.Consume(batch.CoveredSteps, batch.Input, project: true);
            }
            finally
            {
                batch = default;
                modules.Composer.PublishReceipts(source);
            }
        }

        // 接入或规划失败时丢弃该源帧剩余的固定步，防止随后用另一帧的预测重放。
        internal void AbortFrame()
        {
            steps.Clear();
            batch = default;
            modules.Composer.PublishReceipts(CharacterPlaybackEndSource.BatchDiscarded);
        }

        internal CharacterActionResources ActionResources => modules.Resources.ActionResources;

        // 读侧取得前一帧后才将命令交给该角色的动作仲裁。
        internal void ApplyAction(in CharacterActionCommand command, bool retainingActions = false) =>
            command.Apply(modules.Composer, modules.Resources, retainingActions);

        // 丢弃旧地面计划和步前缀，自动检测保留观测器已建立的新基线；独立动作按原时钟交接。
        internal void ResetPoseHistory(bool resetObserver)
        {
            Join();
            Strategy.MarkBoundary("地面运动观测不连续");
            graphGeneration++;
            steps.Clear();
            batch = default;
            modules.Composer.PublishReceipts();
            var baseline = committedPlan.FullBody.Demand;
            if (Strategy.Detail == null || baseline.IsLocomotion || baseline.Key == CharacterLocomotionKeys.IdleKey)
                committedPlan = committedPlan.WithoutGround();
            if (resetObserver) observer.InvalidatePosition();
            modules.Player.AfterEvaluation(ClearPoseHistory);
        }

        // 清空匹配、步态及最终骨骼修正的跨帧采样。
        private void ClearPoseHistory()
        {
            Strategy.InvalidateMotion();
            Pose.ClearPose();
        }

        // 交接暂停或时间轴换代之前的工作，下一步重新建立运动基线。
        internal void ContinuityChanged(int simulationVersion, CharacterPlaybackEndSource source = CharacterPlaybackEndSource.BatchDiscarded)
        {
            Join();
            graphGeneration++;
            Discard(source);
            steps.Clear();
            observer.Reset(default, simulationVersion);
            Strategy.Instance.Reset();
            modules.Player.AfterEvaluation(Pose.ClearStrategyObservations);
        }

        // 外控边界停止旧动作并丢弃运动历史，保留绑定、播放图和显式 IK 目标。
        internal void MotionBoundary(CharacterPlaybackEndSource source, bool cancelActions, int simulationVersion)
        {
            ContinuityChanged(simulationVersion, source);
            if (cancelActions) modules.Composer.Reset(source);
            committedPlan = default;
            clearMotionSources = true;
            resetPlaybackTime |= cancelActions;
#if UNITY_EDITOR
            Strategy.MarkBoundary("运动连续性已切换");
            debugTrace.Clear();
#endif
        }

        // 清空两个时间域的观察历史，等待新代次的动作与位移。
        public void Reset(int currentStateVersion, int simulationVersion)
        {
            Join();
            graphGeneration++;
            Discard(CharacterPlaybackEndSource.StateReset);
            steps.Clear();
            stateVersion = currentStateVersion;
            observer.Reset(default, simulationVersion);
            Strategy.Instance.Reset();
            modules.Composer.Reset(CharacterPlaybackEndSource.StateReset);
            committedPlan = default;
            Pose.Ik.ClearRequests();
            modules.Player.AfterEvaluation(() => { Pose.Invalidate(); modules.Player.ResetPlayback(); });
#if UNITY_EDITOR
            Strategy.MarkBoundary("角色状态重置");
            debugTrace.Clear();
#endif
        }

        // Animator 的 Avatar 或控制器占用变化时重新验证资源与播放可用状态。
        private bool SynchronizeResources(bool force = false)
        {
            if (modules.Player.Evaluating) return modules.Resources.Ready;
            if (force || modules.Player.NeedsRebind)
            {
                graphGeneration++;
                Strategy.InvalidateMotion();
                // 资源重绑时保留持续需求及实例编号，清除上一次播放和姿态历史。
                committedPlan = default;
                Pose.Invalidate();
                modules.RefreshPlayback();
                Discard(modules.Resources.Ready ? CharacterPlaybackEndSource.Rebind : CharacterPlaybackEndSource.ResourceUnavailable);
#if UNITY_EDITOR
                Strategy.MarkBoundary("播放图或模型重绑");
                debugTrace.Clear();
#endif
            }
#if UNITY_EDITOR
            if (!modules.Resources.Ready)
                debugTrace.SetStatus(CharacterAnimationDebugStatus.ResourceUnavailable, modules.Resources.ValidationError);
#endif
            return modules.Resources.Ready;
        }

        // 销毁播放图并释放该角色最后一次诊断结果。
        public void Release(CharacterPlaybackEndSource source)
        {
            Join();
#if UNITY_EDITOR
            Strategy.MarkBoundary("角色播放图释放");
#endif
            Discard(source);
            steps.Clear();
            Strategy.Instance.Reset();
            graphGeneration++;
            modules.Player.AfterEvaluation(() => { Pose.Dispose(); modules.Player.Release(); });
            modules.Composer.Reset(source);
        }

#if UNITY_EDITOR
        // 读取当前动画实例已发布的播放结果。
        public CharacterAnimationDebugSnapshot ReadDebug(int currentStateVersion, int simulationVersion, bool simulating) =>
            debugTrace.Read(animator, modules.Player, stateVersion, currentStateVersion, simulationVersion, simulating);
        // 在调用方接回规划后读取本角色当前判定的诊断。
        internal string ReadDecisionTrace() => modules.ReadDecisionTrace();
#endif
    }
}
