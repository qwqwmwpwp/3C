using System;
using System.Collections.Generic;
using UnityEngine;

namespace ThreeC.CharacterBehavior
{
    // 保存单个源帧的有序输入，以及交给下一渲染帧的时钟、观测与代次。
    internal sealed class CharacterPresentationFrame
    {
        // 区分使用独立存储但共享提交顺序的输入。
        private enum Kind
        {
            Motion,
            Context,
            Action
        }

        // 对大体积运动值和动作值分别复用列表，以索引保存跨类型的公开调用顺序。
        private readonly struct Entry
        {
            internal readonly Kind Type;
            internal readonly int Index;
            internal readonly double Time;

            // 记住本项的类型、数据位置与源时刻。
            internal Entry(Kind type, int index, double time)
            {
                Type = type;
                Index = index;
                Time = time;
            }
        }

        // 保存固定步当时已测量的运动和轨迹。
        private readonly struct MotionStep
        {
            internal readonly CharacterAnimationMovement Frame;
            internal readonly CharacterAnimationMotion Motion;

            // 固定这一步的采样，规划时不会再读取当前模型位置。
            internal MotionStep(in CharacterAnimationMovement frame, in CharacterAnimationMotion motion)
            {
                Frame = frame;
                Motion = motion;
            }
        }

        private readonly List<Entry> order = new List<Entry>();
        private readonly List<MotionStep> steps = new List<MotionStep>();
        private readonly List<CharacterAnimationContext> contexts = new List<CharacterAnimationContext>();
        private readonly List<CharacterActionCommand> actions = new List<CharacterActionCommand>();
        private readonly List<CharacterAnimationRequest?> baselines = new List<CharacterAnimationRequest?>();
        private int commitCursor, invalidatedSteps;
        private bool hasBaselineChange, canRecapturePose, needsPoseRecapture;
        private bool HasArbitrationChanges => actions.Count > 0 || hasBaselineChange;

        internal int SourceFrame { get; private set; } = -1;
        internal long InputVersion { get; private set; }
        internal int BindingVersion, State, Simulation;
        internal bool Simulating;
        internal float DeltaTime, GraphDelta;
        internal double Time;
        internal CharacterAnimationMovement LatestFrame;
        internal CharacterAnimationMotion Motion;
        internal CharacterAnimationContext Context;
        internal AnimationGroundIntent GroundIntent;
        internal AnimationTrajectoryPublication Trajectory;

        private Animator animator;
        private Avatar avatar;
        private RuntimeAnimatorController controller;
        private bool animatorAvailable;

        // 保存源帧实际装配，运行时替换 Avatar、控制器或启停动画器都会使该批作废。
        internal void CaptureBinding(Animator value)
        {
            animator = value;
            avatar = value ? value.avatar : null;
            controller = value ? value.runtimeAnimatorController : null;
            animatorAvailable = value && value.isActiveAndEnabled;
        }

        // 按真实资源引用和可用状态核对写侧封存时的播放绑定。
        internal bool BindingMatches(Animator value) => ReferenceEquals(animator, value) &&
            ReferenceEquals(avatar, value ? value.avatar : null) &&
            ReferenceEquals(controller, value ? value.runtimeAnimatorController : null) &&
            animatorAvailable == (value && value.isActiveAndEnabled);

        // 放弃绑定已变化的输入，并按是否仍有可用动画器结算未交付的动作。
        internal bool ValidateBinding(Animator value, CharacterActionIngress ingress, CharacterAnimationPipeline pipeline)
        {
            if (BindingMatches(value)) return true;
            var reason = value && value.isActiveAndEnabled
                ? CharacterPlaybackEndSource.Rebind : CharacterPlaybackEndSource.ResourceUnavailable;
            Clear(ingress, reason, pipeline);
            return false;
        }

        // 只切断此次重置之前的运动观测，保留本帧所有独立动作和上下文事件。
        internal void InvalidateMotion(in AnimationTrajectoryPublication withdrawn)
        {
            invalidatedSteps = steps.Count;
            if (canRecapturePose) needsPoseRecapture = true;
            Motion = default;
            Trajectory = withdrawn;
            GroundIntent = new AnimationGroundIntent(GroundIntent);
            LatestFrame = default;
        }

        // 将实测固定步排在同一帧已受理输入之后。
        internal void AddMotion(in CharacterAnimationMovement frame, in CharacterAnimationMotion motion, double time)
        {
            order.Add(new Entry(Kind.Motion, steps.Count, time));
            steps.Add(new MotionStep(frame, motion));
        }

        // 保留同一时刻连续发布的各个上下文边沿。
        internal void AddContext(in CharacterAnimationContext context, double time)
        {
            if (order.Count > 0 && order[order.Count - 1].Type == Kind.Context &&
                context.RepeatsContinuousState(contexts[contexts.Count - 1])) return;
            order.Add(new Entry(Kind.Context, contexts.Count, time));
            contexts.Add(context);
        }

        // 仅在尾部同实例更新没有中间观察点时替换，返回被替换序号供受理侧同步。
        internal long AddAction(CharacterActionCommand command)
        {
            int last = actions.Count - 1;
            if (order.Count > 0 && order[order.Count - 1].Type == Kind.Action && command.ReplacesWeight(actions[last]))
            {
                long sequence = actions[last].Sequence;
                actions[last] = command;
                return sequence;
            }
            order.Add(new Entry(Kind.Action, actions.Count, 0d));
            actions.Add(command);
            return 0;
        }

        // 所有来源完成采集后标记批次的帧号和有效期。
        internal void Seal(int sourceFrame, long inputVersion)
        {
            SourceFrame = sourceFrame;
            InputVersion = inputVersion;
        }

        // 在 Update 预览运动和上下文，只记录稍后要交给组合器的基线边沿。
        private void Preview(CharacterAnimationPipeline pipeline)
        {
            for (int i = 0; i < order.Count; i++)
            {
                var entry = order[i];
                if (entry.Type == Kind.Motion && entry.Index >= invalidatedSteps)
                {
                    var step = steps[entry.Index];
                    pipeline.ReplayMotion(step.Frame, step.Motion, entry.Time);
                }
                else if (entry.Type == Kind.Context)
                {
                    var baseline = pipeline.ReceiveContext(contexts[entry.Index]);
                    if (SourceFrame < 0) return;
                    baselines.Add(baseline);
                    hasBaselineChange |= baseline.HasValue;
                }
            }
        }

        // 核验源帧并启动独占规划，失效或异常的预览不能登记真实动作。
        internal bool Plan(CharacterAnimationPipeline pipeline, CharacterBehaviorAnimator host, Animator animator, bool threaded)
        {
            pipeline.Join();
            if (!ValidateBinding(animator, host.Actions, pipeline)) return false;
            try
            {
                Preview(pipeline);
                if (!host.FrameCurrent(this)) return false;
                canRecapturePose = true;
                bool captured = Capture(pipeline);
                if (!host.FrameCurrent(this)) return false;
                if (needsPoseRecapture) return true;
                if (!captured)
                {
                    if (ValidateBinding(animator, host.Actions, pipeline))
                        Clear(host.Actions, Simulating ? CharacterPlaybackEndSource.BatchDiscarded : CharacterPlaybackEndSource.Paused, pipeline);
                    return false;
                }
                pipeline.Schedule(threaded, HasArbitrationChanges);
                return true;
            }
            catch
            {
                Clear(host.Actions, CharacterPlaybackEndSource.BatchDiscarded, pipeline);
                pipeline.AbortFrame();
                throw;
            }
        }

        // 显式重置接触打断过预览时，只以原源帧时钟和已清空的运动重建姿态，动作仍等最终核验。
        internal bool CanCommit(CharacterAnimationPipeline pipeline, CharacterBehaviorAnimator host, Animator animator)
        {
            if (!ValidateBinding(animator, host.Actions, pipeline)) return false;
            if (needsPoseRecapture)
            {
                needsPoseRecapture = false;
                if (!Capture(pipeline) || !host.FrameCurrent(this) || needsPoseRecapture) return false;
                pipeline.Schedule(false, HasArbitrationChanges);
            }
            return host.FrameCurrent(this) && pipeline.CanApply(State, Simulation, Simulating) &&
                host.FrameCurrent(this) && !host.HasPendingConfiguration && !needsPoseRecapture;
        }

        // 在最终代次和图核验之后一次性提交普通命令与基线，始终保留原时刻和相对顺序。
        internal void Commit(CharacterAnimationPipeline pipeline, ref CharacterAnimationContext deliveredContext)
        {
            canRecapturePose = false;
            while (commitCursor < order.Count)
            {
                var entry = order[commitCursor++];
                if (entry.Type == Kind.Action) pipeline.ApplyAction(actions[entry.Index]);
                else if (entry.Type == Kind.Context)
                {
                    deliveredContext = contexts[entry.Index];
                    var baseline = baselines[entry.Index];
                    if (baseline.HasValue) pipeline.ApplyBaseline(baseline.Value, entry.Time);
                }
            }
        }

        // 用同一源帧的时钟、轨迹和运动快照启动实际播放输入采集。
        private bool Capture(CharacterAnimationPipeline pipeline) =>
            pipeline.Capture(LatestFrame, Motion, Context, State, Simulation, Simulating, SourceFrame, DeltaTime, GraphDelta, Time, Trajectory, GroundIntent);

        // 只向存续的组合器结算旧实例的控制；其他未交付动作按边界原因撤回。
        internal void Clear(CharacterActionIngress ingress, CharacterPlaybackEndSource source, CharacterAnimationPipeline surviving = null)
        {
            if (commitCursor < order.Count) surviving?.Join();
            for (; commitCursor < order.Count; commitCursor++)
            {
                var entry = order[commitCursor];
                if (entry.Type != Kind.Action) continue;
                var command = actions[entry.Index];
                if (surviving != null && command.ControlsExistingAction) surviving.ApplyAction(command, retainingActions: true);
                else command.Discard(ingress, source);
            }
            order.Clear();
            steps.Clear();
            contexts.Clear();
            actions.Clear();
            baselines.Clear();
            hasBaselineChange = canRecapturePose = needsPoseRecapture = false;
            commitCursor = invalidatedSteps = 0;
            SourceFrame = -1;
            animator = null;
            avatar = null;
            controller = null;
            LatestFrame = default;
            Motion = default;
            Context = default;
            GroundIntent = default;
            Trajectory = default;
        }
    }

    // 为宿主维持独立的读写帧，提前写入的输入无法改变已经封存的批次。
    internal sealed class CharacterPresentationInbox
    {
        internal CharacterPresentationFrame Write { get; private set; } = new CharacterPresentationFrame();
        internal CharacterPresentationFrame Read { get; private set; } = new CharacterPresentationFrame();
        internal readonly CharacterActionIngress Actions = new CharacterActionIngress();
        internal readonly AnimationGroundIntentSource GroundIntents = new AnimationGroundIntentSource();
        internal readonly AnimationTrajectorySource Trajectories = new AnimationTrajectorySource();
        internal readonly Func<CharacterActionCommand, long> Enqueue;
        private CharacterAnimationContext deliveredContext;
        internal CharacterAnimationContext DeliveredContext => deliveredContext;

        // 立即撤回旧预测和两个缓冲中的地面观测，保留动作的顺序、时钟、回执及当前绑定。
        internal void ResetGround(CharacterAnimationPipeline pipeline, bool resetObserver)
        {
            Trajectories.Reset(newSource: false);
            GroundIntents.ResetDirection();
            var withdrawn = Trajectories.Read(GroundIntents.Latest.Revision);
            Read.InvalidateMotion(withdrawn);
            Write.InvalidateMotion(withdrawn);
            pipeline?.ResetPoseHistory(resetObserver);
        }

        // 缓存每个宿主唯一的入队委托，始终解析调用时的写侧。
        internal CharacterPresentationInbox() => Enqueue = AddAction;

        // 将请求放入当前可写的那一帧。
        private long AddAction(CharacterActionCommand command) => Write.AddAction(command);

        // 交接封存输入，软重配只能沿用组合器真正收到的上一个表现上下文。
        internal void Commit(CharacterAnimationPipeline pipeline) => Read.Commit(pipeline, ref deliveredContext);

        // 在统一截止点交换缓冲，将空出来的旧读侧交还给新输入。
        internal void Seal(int sourceFrame, long version, CharacterAnimationPipeline pipeline)
        {
            Read.Clear(Actions, CharacterPlaybackEndSource.BatchDiscarded, pipeline);
            Write.Seal(sourceFrame, version);
            var previous = Read;
            Read = Write;
            Write = previous;
        }

        // 按读批、写批顺序撤销旧输入，保留组合器的边界先交接工作并兑现已受理控制。
        internal void Clear(CharacterPlaybackEndSource source, CharacterAnimationPipeline surviving = null)
        {
            Read.Clear(Actions, source, surviving);
            Write.Clear(Actions, source, surviving);
            deliveredContext = default;
            GroundIntents.Clear();
            Trajectories.Reset(newSource: true);
        }
    }
}
