using UnityEngine;

namespace ThreeC.CharacterBehavior
{
    // 一个角色的地面基础姿态策略，独立拥有步态、匹配历史和收步试选结果。
    internal sealed class GroundLocomotionStrategy : ICharacterBasePoseStrategy, ICharacterDetailedPose
    {
        private Animator animator;
        private CharacterBasePoseSetup setup;
        private CharacterAnimationIntentConverter intent;
        private CharacterAnimationIntentConverter selectedIntent;
        private double lastExternalTime = double.NegativeInfinity;
        private bool needsOrdinaryBaseline;
        private CharacterMotionMatcher matcher;
        private CharacterLocomotionPoseSelector poses;
        private CharacterPresentationInput input;
        private CharacterPlaybackObservation seen;
        private CharacterAnimationPlaybackPlan previous;
        private CharacterAnimationComposer composer;
        private CharacterPoseCandidate candidate;
        private GroundMatchHistory trialHistory;
        public CharacterAnimationPlaybackPlan Plan { get; private set; }
        public CharacterAnimationComposition Owners { get; private set; }
        public CharacterAnimationMotion PoseMotion => input.Motion;

        // 主线程完成地面配置、搜索索引和动作变体绑定。
        public void Bind(Animator animator, CharacterAnimationResourceCatalog resources, CharacterAnimationConfiguration config,
            CharacterBasePoseSetup setup)
        {
            this.animator = animator;
            this.setup = setup;
            intent = new CharacterAnimationIntentConverter(config);
            matcher = new CharacterMotionMatcher(animator, resources, config);
            matcher.Mode = config.Modules.Match ? config.MatchMode : CharacterMatchMode.Rules;
            poses = new CharacterLocomotionPoseSelector(resources, config);
            intent.ResetGait(default);
        }

        // 按固定步推进地面意图和动作移动变体。
        public void AdvanceStep(in CharacterBasePoseInput step)
        {
            if (step.RawMotion.ExternallyControlled)
            {
                lastExternalTime = step.Frame.SettledTime;
                needsOrdinaryBaseline = true;
                intent.InvalidateMotion(external: true);
                ClearMatch();
                return;
            }
            if (needsOrdinaryBaseline && step.RawMotion.IsValid)
            {
                lastExternalTime = step.Frame.SettledTime;
                needsOrdinaryBaseline = false;
            }
            intent.ObserveActionVariantMotion(step.RawMotion);
            intent.Receive(step.RawMotion, step.Frame);
        }

        // 提供当前地面或运动覆盖的语义实例。
        public CharacterAnimationRequest GetIntent() => intent.Current;

        // 独立准备新的地面语义；同一观测可多次试选而不会重放固定步或动作。
        public CharacterAnimationRequest GroundIntent(in CharacterPresentationInput frame)
        {
            selectedIntent = intent.PreviewGround(frame, needsOrdinaryBaseline ? double.PositiveInfinity : lastExternalTime);
            return selectedIntent.Current;
        }

        // 判断本步是否需要最终发布的轨迹来确定步态。
        public bool NeedsForecast(in CharacterAnimationMotion motion, in CharacterAnimationMovement frame) =>
            !motion.ExternallyControlled && intent.MayUsePredictedGait(motion, frame);

        // 资源重装配时把仍获准的覆盖交给新策略实例。
        public void ResumeContext(ICharacterDetailedPose previous, in CharacterAnimationContext context) =>
            intent.ResumeContext((previous as GroundLocomotionStrategy)?.intent, context);

        // 在地面固定步之间响应当前上下文更新。
        public void ObserveContext(in CharacterAnimationContext context) => intent.ObserveMotionOverride(context);

        // 主线程冻结素材时长。
        public void BindClips() => poses.BindClips();

        // 在主线程采集可用于各地面库的骨骼特征和可用性事实。
        public void Capture(CharacterPosePipeline pose, in CharacterFootObservation feet)
        {
            matcher.CaptureCompatibility();
            matcher.Features = pose.ReadFeatures(feet);
        }

        // 每个源帧只推进一次地面表现状态，在真实部位仲裁前准备移动接回。
        public void BeginFrame(in CharacterPresentationInput frame, bool advanceTime)
        {
            if (frame.Motion.ExternallyControlled) return;
            if (frame.Motion.IsValid)
            {
                if (advanceTime) intent.AdvancePresentation(frame.DeltaTime);
            }
            else
            {
                intent.ObserveActionVariantMotion(frame.Motion);
                intent.InvalidateMotion();
            }
            intent.PrepareLocomotionRelease(frame.Context, frame.Motion);
        }

        // 在每次试选中使用已冻结的地面轨迹，并按当前地面阶段准备部位观测。
        public void Prepare(in CharacterPresentationInput frame, in CharacterAnimationComposition owners,
            in CharacterPlaybackObservation observation, in CharacterAnimationPlaybackPlan last, CharacterAnimationComposer composer)
        {
            input = frame;
            Owners = owners;
            seen = observation.WithFootObservation(selectedIntent.Phase == CharacterLocomotionPhase.BrakeLeadIn || selectedIntent.Phase == CharacterLocomotionPhase.Stopping);
            previous = last;
            this.composer = composer;
        }

        // 从已提交历史试算地面片段和收步入点，将新历史附在本次候选上。
        public CharacterBasePoseSelection SelectPose(in CharacterBasePoseInput facts) => SelectGroundPose();

        // 只重算当前地面语义与匹配历史，已封存的动作仍沿用同一仲裁时钟。
        public CharacterBasePoseSelection SelectGroundPose()
        {
            var ground = selectedIntent;
            var owners = poses.SelectOwners(Owners, seen, previous, ground.UsesMovingActionVariant);
            var committed = matcher.SelectionHistory;
            try
            {
                candidate = poses.EvaluateCandidate(owners, ground, matcher, input, seen, previous);
                trialHistory = matcher.SelectionHistory;
            }
            finally { matcher.SelectionHistory = committed; }
            var next = ground.PreviewRelease(candidate.Release);
            if (next.SemanticKey != ground.Current.SemanticKey || next.InstanceId != ground.Current.InstanceId)
            {
                Owners = composer.Preview(next);
                owners = poses.SelectOwners(Owners, seen, previous, ground.UsesMovingActionVariant);
                candidate = new CharacterPoseCandidate(owners, candidate.Release, candidate.Match);
            }
            Plan = poses.Select(candidate, ground.UsesMovingActionVariant, seen, input.Motion, ground.StopEntryVelocity, previous);
            return new CharacterBasePoseSelection(setup.BoundHandle(Plan.FullBody.StateHash), Plan.FullBody.Start.Phase);
        }

        // 在真实播放求值后采用试选时暂存的收步决定和匹配历史。
        public void CommitSelection(in CharacterBasePoseSelection selection)
        {
            matcher.SelectionHistory = trialHistory;
            selectedIntent.ApplyRelease(candidate.Release);
        }

        // 仅断开运动采样与匹配历史，保留已批准的覆盖实例和动作移动变体。
        public void InvalidateMotion()
        {
            lastExternalTime = double.NegativeInfinity;
            needsOrdinaryBaseline = false;
            intent.InvalidateMotion();
            ClearMatch();
        }

        // 角色状态或时间域已重置，清空对应的步态和运动覆盖。
        public void Reset()
        {
            lastExternalTime = double.NegativeInfinity;
            needsOrdinaryBaseline = false;
            intent.ResetGait(default);
            intent.ObserveActionVariantMotion(default);
            ClearMatch();
        }

        // 丢弃旧姿态源的匹配历史与试选结果。
        private void ClearMatch()
        {
            matcher.Reset();
            trialHistory = default;
            candidate = default;
        }

#if UNITY_EDITOR
        // 向地面匹配诊断交付本帧候选和实际播放结果。
        public void Publish(in CharacterAnimationDebugSnapshot playback, double time, long step) =>
            matcher.Publish(candidate.Match, Plan, playback, time, input.Motion.IsValid ? input.Motion.FrameNumber : step);

        // 为本角色的匹配历史添加连续性边界。
        public void MarkBoundary(string reason) => CharacterMatchDebugCapture.MarkBoundary(animator, reason);

        // 输出当前地面实例持有的最近表达式和匹配诊断。
        public void AppendTrace(System.Text.StringBuilder trace)
        {
            intent.AppendDecisionTrace(trace);
            poses.AppendDecisionTrace(trace);
            matcher.AppendDecisionTrace(trace);
        }
#endif
    }
}
