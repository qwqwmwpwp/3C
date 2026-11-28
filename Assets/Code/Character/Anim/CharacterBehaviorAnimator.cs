using UnityEngine;

namespace ThreeC.CharacterBehavior
{
    /// <summary>接收控制器发布的运动、表现状态和轨迹，在引擎求值前提交人形动画。</summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(100)]
    [AddComponentMenu("人形动画/动画宿主")]
    public sealed class CharacterBehaviorAnimator : MonoBehaviour
    {
        [SerializeField, Tooltip("播放角色动画的动画器。留空时使用当前对象上的动画器。")]
        private Animator animator;
        [SerializeField, Min(0f), InspectorName("斜坡模型最大下沉（米）"), Tooltip("仅作用于独立的模型子节点。零表示关闭。")]
        internal float modelDropLimit;
        [SerializeField, InspectorName("模型绑定")] private CharacterModelBindings modelBindings = new CharacterModelBindings();
        [SerializeField, InspectorName("动画配置来源"), Tooltip("3C 角色指定行为驱动器；独立宿主可直接指定动画表现资产。")]
        private Object configurationProvider;
        private CharacterAnimationConfig AnimationConfig => configurationProvider &&
            configurationProvider is ICharacterAnimationConfigSource source ? source.AnimationConfig : null;
        [SerializeField, InspectorName("后台规划")] private bool useWorkerThreads = true;
        [SerializeField, Min(0f), InspectorName("步行换跑速度（米/秒）")] private float walkSpeed = 3.5f;
        [SerializeField, Range(0f, 90f), InspectorName("足部可行走坡度")] private float walkableSlope = 45f;
        private CharacterAnimationMovement latestFrame;
        private CharacterAnimationContext context;
        private readonly CharacterPresentationInbox inbox = new CharacterPresentationInbox();
        internal CharacterActionIngress Actions => inbox.Actions;
        /// <summary>当前绑定中最近一次地面许可的修订，供预测生产者标记不可变结果。</summary>
        public long GroundIntentRevision => inbox.GroundIntents.Latest.Revision;
        private bool paused, suppliedClock, waitingForMotionEpoch;
        private double lastMotionTime = double.NegativeInfinity, lastContextTime = double.NegativeInfinity;
        private long lastMotionNumber;
        private int stateVersion, simulationVersion;
        /// <summary>当前输入有效期凭据。异步来源在开始读取前保存，提交结果时原样传回。</summary>
        public long InputVersion { get; private set; }
        private double suppliedTime, localOrigin, pauseStart;
        private double ClockTime => suppliedClock ? suppliedTime : (paused ? pauseStart : Time.timeAsDouble) - localOrigin;
        /// <summary>以秒为单位的宿主动画时钟。播放事件中返回当前实际求值区间的截止时刻，供定时动作与轨迹采样共用。</summary>
        public double AnimationTime => pipeline?.EvaluationTime ?? ClockTime;

        /// <summary>源帧末统一通知主线程输入源，把本帧最后一次发布写入待封存批次。</summary>
        public event System.Action PreparingPresentation;
        /// <summary>在读侧启动与提交前通知外部来源核对模拟的启停和代次。</summary>
        public event System.Action CheckingContinuity;
        /// <summary>已结束的声部真实求值后发布，订阅者追加的普通输入进入当前写侧。</summary>
        public event System.Action PlaybackSettled;

        // 在主线程发布已真实结算的回执，后续请求从下一批开始仲裁。
        internal void PublishPlaybackSettled() => PlaybackSettled?.Invoke();

        /// <summary>重建流水线时递增，输入源可为新绑定恢复当前已批准的持续状态。</summary>
        public int BindingVersion { get; private set; }
        /// <summary>有效配置和播放管线已经装配，可接收动作与固定步。</summary>
        public bool IsBound => isActiveAndEnabled && pipeline != null;

        private readonly CharacterAnimationConfigurationSelection moduleSelection = new CharacterAnimationConfigurationSelection();
        private CharacterAnimationPipeline pipeline;
#if UNITY_EDITOR
        public CharacterPlaybackHistory PlaybackHistory { get; } = new CharacterPlaybackHistory();
#endif

        /// <summary>最后一个有效固定步的运动信息；暂停、停用或等待生命周期恢复后的新步时无效。</summary>
        public CharacterAnimationMotion Motion => isActiveAndEnabled && pipeline != null
            ? pipeline.ReadMotion(latestFrame, stateVersion, simulationVersion, !paused)
            : default;

        // 缓存显式指定或与宿主同对象的动画器。
        private void Awake() => animator = animator ? animator : GetComponent<Animator>();

        // 为当前角色或编辑器预演绑定独立的模块快照。
        internal CharacterAnimationConfiguration Configuration() =>
            BindConfiguration(AnimationConfig, moduleSelection.Current?.Assembly);

        // 使用此模型的骨骼、步态门槛和脚部坡度参数完成装配。
        private CharacterAnimationConfiguration BindConfiguration(CharacterAnimationConfig source, AnimationModuleAssembly assembly)
            => CharacterAnimationConfiguration.ForModel(source, modelBindings, assembly, walkSpeed, walkableSlope);

        /// <summary>替换此角色的模块集合。可传单个模块、嵌套组合或空集合。校验失败时保留当前装配；
        /// 变更在下一次动画采集前生效，传入相同模块会重新读取其配置及匹配数据。
        /// 切换播放库或重新烘焙播放索引和遮罩后，需重新启用此组件以重建播放图。</summary>
        public bool SetAnimationModules(params AnimationModule[] roots) => moduleSelection.Replace(roots, AnimationConfig, this);

        /// <summary>启用或停用一个模块或子组合。停用一个组合时，其他分支仍引用的子模块会保留。</summary>
        public bool SetAnimationModuleEnabled(AnimationModule module, bool enabled) =>
            moduleSelection.SetEnabled(module, enabled, AnimationConfig, this);

        /// <summary>发布一个已求解运动步。步号为零时自动编号，显式步号须匹配当前连续性。独立提交渲染状态的来源可关闭同步状态发布。</summary>
        public bool SubmitMotion(in CharacterAnimationMovement movement, double? at = null, bool publishContext = true)
        {
            double time = at ?? ClockTime;
            if (!IsBound || paused || !movement.IsValid || !Finite(time) || time < lastMotionTime) return false;
            if (waitingForMotionEpoch && movement.FrameNumber != 0) return false;
            var frame = movement;
            if (frame.FrameNumber == 0)
            {
                if (lastMotionNumber == long.MaxValue) return false;
                frame.FrameNumber = lastMotionNumber + 1;
                frame.SimulationVersion = simulationVersion;
                if (latestFrame.Context.MoveApproved && !frame.Context.MoveApproved)
                    frame.Context.MoveEnded = true;
            }
            if (frame.SimulationVersion != simulationVersion || frame.FrameNumber <= lastMotionNumber) return false;
            lastMotionNumber = frame.FrameNumber;
            frame.SettledTime = time;
            latestFrame = frame;
            lastMotionTime = time;
            if (!SampleLatestMotion(time)) return false;
            if (publishContext) ApplyContext(frame.Context, time);
            return true;
        }

        // 采集最新步或直接位姿变化；重复读同一步只检查跳跃，独立动作继续由原队列处理。
        private bool SampleLatestMotion(double time)
        {
            if (!IsBound || paused) return false;
            var frame = latestFrame;
            long version = InputVersion;
            bool received = pipeline.SampleMotion(frame, simulationVersion, true, out var motion, out bool resetPose);
            if (!IsBound || version != InputVersion || frame.FrameNumber != latestFrame.FrameNumber) return false;
            if (resetPose) inbox.ResetGround(pipeline, resetObserver: false);
            if (!IsBound || version != InputVersion || frame.FrameNumber != latestFrame.FrameNumber) return false;
            if (received) inbox.Write.AddMotion(frame, motion, time);
            return true;
        }

        /// <summary>提交当前已批准的表现状态，时间使用调用方与动画共用的时钟。</summary>
        public bool PublishContext(in CharacterAnimationContext value, long inputVersion, double? at = null)
        {
            if (!CanPublish(inputVersion)) return false;
            return ApplyContext(value, at ?? ClockTime);
        }

        // 相同时刻的多个已批准边沿按调用顺序处理，迟到的上一时刻不能倒写。
        private bool ApplyContext(in CharacterAnimationContext value, double time)
        {
            if (!Finite(time) || time < lastContextTime) return false;
            lastContextTime = time;
            context = value;
            inbox.Write.AddContext(value, time);
            return true;
        }

        // 在对应时钟及绑定有效时登记地面许可，返回当前修订供预测发布者保留。
        public long PublishGroundIntent(in CharacterAnimationContext value, bool blocked, long inputVersion, double at) =>
            CanPublish(inputVersion) && Finite(at) && at <= ClockTime ? inbox.GroundIntents.Publish(value, blocked, at) : 0;

        /// <summary>在开始推演或读取外部快照之前，保存本次任务的预测发布凭据。</summary>
        public AnimationTrajectoryTicket CaptureTrajectoryTicket() => inbox.Trajectories.Capture(InputVersion, GroundIntentRevision);

        /// <summary>用原任务凭据发布递增快照。原预测失去可信度时传 invalidatePrevious，正常刷新供下一批使用。</summary>
        public bool PublishTrajectory(in AnimationTrajectoryPublication publication, in AnimationTrajectoryTicket ticket, bool invalidatePrevious = false) =>
            CanPublish(ticket.InputVersion) && inbox.Trajectories.Publish(ticket, GroundIntentRevision, publication, invalidatePrevious);

        // 只允许当前有效期的生产者向运行中的宿主发布数据。
        private bool CanPublish(long version) => IsBound && !paused && !waitingForMotionEpoch && version == InputVersion;

        /// <summary>绑定外部时钟。更换来源或代次且回拨时中断旧动作并清空播放预算，同代次倒序时刻直接忽略。</summary>
        public void SetClock(double time, int continuityVersion, bool running = true)
        {
            if (!Finite(time) || suppliedClock && (continuityVersion < simulationVersion ||
                continuityVersion == simulationVersion && time < suppliedTime)) return;
            bool newSource = !suppliedClock;
            bool rewind = (newSource || continuityVersion != simulationVersion) && time < ClockTime;
            bool frozen = suppliedClock && paused && !running && continuityVersion == simulationVersion;
            suppliedClock = true;
            if (!frozen) suppliedTime = time;
            SetContinuity(continuityVersion, !running, newSource, rewind);
        }

        // 拒绝无法排序、无法用于轨迹和播放采样的时间戳。
        private static bool Finite(double time) => !double.IsNaN(time) && !double.IsInfinity(time);

        /// <summary>解除外部时钟并从当前角色时刻继续使用 Unity 缩放时间。</summary>
        public void UseUnityClock()
        {
            if (!suppliedClock) return;
            double time = AnimationTime;
            bool rewind = time < ClockTime;
            localOrigin = Time.timeAsDouble - time;
            suppliedClock = false;
            SetContinuity(simulationVersion + 1, false, rewind: rewind);
        }

        /// <summary>冻结或恢复动画时间。使用内置时钟时暂停区间不会计入素材进度。</summary>
        public void SetPaused(bool value)
        {
            if (paused == value) return;
            if (!suppliedClock)
            {
                if (value) pauseStart = Time.timeAsDouble;
                else localOrigin += Time.timeAsDouble - pauseStart;
            }
            SetContinuity(suppliedClock ? simulationVersion : simulationVersion + 1, value);
        }

        // 连续性变更时同步撤回旧运动、表现上下文和轨迹，保留仍可恢复的动作。
        private void SetContinuity(int version, bool freeze, bool newSource = false, bool rewind = false)
        {
            bool newEpoch = newSource || simulationVersion != version;
            if (!newEpoch && paused == freeze) return;
            if (newEpoch) waitingForMotionEpoch = false;
            simulationVersion = version;
            paused = freeze;
            var reason = rewind ? CharacterPlaybackEndSource.MotionBoundary :
                freeze ? CharacterPlaybackEndSource.Paused : CharacterPlaybackEndSource.BatchDiscarded;
            ClearInputs(newEpoch, reason, keepActions: !rewind);
            if (rewind) pipeline?.MotionBoundary(CharacterPlaybackEndSource.MotionBoundary, true, version);
            else pipeline?.ContinuityChanged(version);
            if (freeze) pipeline?.Freeze();
        }

        // 撤销所有在途快照；同源代次内的暂停和停用仍保留最后接受的序号和时间。
        private void ClearInputs(bool newEpoch, CharacterPlaybackEndSource source, bool keepActions = false)
        {
            inbox.Clear(source, keepActions ? pipeline : null);
            latestFrame = default;
            context = default;
            InputVersion++;
            if (!newEpoch) return;
            lastMotionNumber = 0;
            lastMotionTime = lastContextTime = double.NegativeInfinity;
        }

        /// <summary>用控制器实际采用的步行速度和最大坡度校准步态阈值及脚部探测。</summary>
        public void SetMovementCalibration(float speed, float slope)
        {
            speed = InputMath.NonNegative(speed, walkSpeed);
            slope = Mathf.Min(90f, InputMath.NonNegative(slope, walkableSlope));
            if (walkSpeed == speed && walkableSlope == slope) return;
            walkSpeed = speed;
            walkableSlope = slope;
            moduleSelection.RefreshContents = true;
        }

        // 从当前缩放引擎时刻开始独立计时，启用时立即装配以接收第一步运动。
        private void OnEnable()
        {
            InputVersion++;
            if (!suppliedClock) localOrigin = paused ? pauseStart : Time.timeAsDouble;
            CharacterPresentationBatch.Register(this);
            ApplyConfiguration(AnimationConfig, replace: true);
        }

        // 绑定成功后启动或重装配流水线，配置错误时等待有效配置或模块选择。
        private void ApplyConfiguration(CharacterAnimationConfig source, bool replace)
        {
            var selection = moduleSelection.Take(out bool selectionRequested, out bool refresh);
            CharacterAnimationConfiguration next;
            CharacterAnimationPipeline replacement = null;
            AnimationModuleChanges changes = null;
            try
            {
                if ((replace || selectionRequested) && selection != null)
                    selection = new CharacterModuleSelection(selection.Roots, selection.Excluded);
                next = BindConfiguration(source, selection?.Assembly);
                if (!replace && pipeline != null) changes = pipeline.PrepareModules(next, refresh);
                else
                {
                    if (pipeline != null)
                    {
                        string issue = next.PlaybackLibrary ? next.PlaybackLibrary.ValidatePlayback() : "缺少播放库。";
                        if (issue != null || !animator || animator.avatar != next.PlaybackLibrary.BakedAvatar)
                            throw new System.ArgumentException(issue ?? "角色 Avatar 与新的播放库不匹配。");
                        pipeline.Join();
                    }
                    replacement = new CharacterAnimationPipeline(animator, next, this, latestFrame, context, stateVersion, simulationVersion, pipeline != null);
                }
            }
            catch (System.ArgumentException error)
            {
                if (moduleSelection.Rejection?.Message != error.Message) Debug.LogError(error.Message, this);
                moduleSelection.Rejection = new CharacterConfigurationRejection(error.Message, source, selection, animator);
                return;
            }
            if (changes != null)
                pipeline.Reconfigure(next, changes, inbox.DeliveredContext, FrameCurrent(inbox.Read) ? inbox.Read.Time : ClockTime);
            else
            {
                inbox.Clear(CharacterPlaybackEndSource.Rebind);
                InputVersion++;
                StopPipeline(CharacterPlaybackEndSource.Rebind);
                pipeline = replacement;
                BindingVersion++;
            }
            moduleSelection.Accept(source, next, selection);
        }

        // 仅换源会中止使用旧装配的本次提交；普通模块刷新在下一次 Update 生效。
        internal bool HasPendingConfiguration => moduleSelection.RequiresReplacement(AnimationConfig);

        // 校验绑定与生命周期，再由此角色独占上一源帧的输入进行规划。
        private void Update()
        {
            using var capture = CharacterPresentationBatch.Capture.Auto();
            var source = AnimationConfig;
            if (moduleSelection.ShouldApply(source, animator, pipeline != null, out bool replace))
                ApplyConfiguration(source, replace);
            CheckingContinuity?.Invoke();
            var current = pipeline;
            var frame = inbox.Read;
            if (current == null || !FrameCurrent(frame) || frame.SourceFrame != unchecked(Time.frameCount - 1)) return;
            if (frame.Plan(current, this, animator, useWorkerThreads)) CharacterPresentationBatch.Queue(this);
        }

        // 在所有 LateUpdate 与预测提交之后，允许来源发布本帧普通输入并采集无新步时的位移。
        internal void PrepareSourceFrame()
        {
            if (!IsBound) return;
            PreparingPresentation?.Invoke();
            if (IsBound) SampleLatestMotion(ClockTime);
        }

        // 来源采集或封存抛错时，向当前仍绑定的流水线兑现旧实例控制并撤回本批新请求。
        internal void AbortSourceFrame() =>
            inbox.Write.Clear(Actions, CharacterPlaybackEndSource.BatchDiscarded, this && IsBound ? pipeline : null);

        // 所有角色的发布回调都结束后，冻结源帧时钟、最新观测、轨迹和绑定身份。
        internal void SealSourceFrame()
        {
            if (!IsBound) return;
            var frame = inbox.Write;
            frame.State = stateVersion;
            frame.Simulation = simulationVersion;
            frame.BindingVersion = BindingVersion;
            frame.Simulating = !paused;
            frame.CaptureBinding(animator);
            frame.DeltaTime = Time.deltaTime;
            frame.GraphDelta = pipeline.ReadGraphDelta(frame.DeltaTime);
            frame.Time = ClockTime;
            frame.LatestFrame = latestFrame;
            frame.Motion = Motion;
            frame.Context = context;
            frame.GroundIntent = inbox.GroundIntents.Latest;
            frame.Trajectory = inbox.Trajectories.Read(frame.GroundIntent.Revision);
            pipeline.Pose.Ik.SealRequests();
            inbox.Seal(Time.frameCount, InputVersion, pipeline);
        }

        // 硬边界、重绑或停用均使已封存的读取资格立即失效。
        internal bool FrameCurrent(CharacterPresentationFrame frame) => IsBound && frame.SourceFrame >= 0 &&
            frame.InputVersion == InputVersion && frame.State == stateVersion && frame.Simulation == simulationVersion &&
            frame.BindingVersion == BindingVersion && frame.Simulating == !paused;

        // 在所有 Update 之后交接已规划的读批；其他角色和片段回调继续写入新批次。
        internal void FinishPresentation()
        {
            var current = pipeline;
            if (current == null) return;
            var frame = inbox.Read;
            try
            {
                current.Join();
                CheckingContinuity?.Invoke();
                if (FrameCurrent(frame)) SampleLatestMotion(ClockTime);
                if (!FrameCurrent(frame) || HasPendingConfiguration || !frame.CanCommit(current, this, animator))
                {
                    bool replacing = HasPendingConfiguration;
                    frame.Clear(Actions, replacing ? CharacterPlaybackEndSource.Rebind : CharacterPlaybackEndSource.BatchDiscarded,
                        replacing ? null : current);
                    current.Discard();
                    return;
                }
                inbox.Commit(current);
                if (FrameCurrent(frame)) current.Apply(inbox, latestFrame, Motion, ClockTime);
            }
            catch
            {
                frame.Clear(Actions, CharacterPlaybackEndSource.BatchDiscarded, current);
                current.AbortFrame();
                throw;
            }
        }

        /// <summary>申请有独立时钟的单次播放，返回可查询真实开始和终态的回执。</summary>
        public CharacterActionPlayback PlayOnce(in CharacterOneShotRequest request, double? at = null) =>
            IsBound && !paused ? Actions.PlayOnce(request, at ?? ClockTime, inbox.Enqueue, pipeline.ActionResources) : null;

        /// <summary>在指定时点开始淡出这一播放实例。</summary>
        public bool FadeOut(CharacterActionPlayback playback, double at, float seconds) =>
            IsBound && Actions.EndPlayback(playback, at, seconds, ClockTime, false, inbox.Enqueue);

        /// <summary>从指定时点连续降低覆盖权重，并在时限内释放此播放实例。</summary>
        public bool Release(CharacterActionPlayback playback, double at, float seconds) =>
            IsBound && Actions.EndPlayback(playback, at, seconds, ClockTime, true, inbox.Enqueue);

        /// <summary>在指定时点取消这一播放实例。</summary>
        public bool Cancel(CharacterActionPlayback playback, double? at = null) =>
            IsBound && Actions.EndPlayback(playback, at ?? ClockTime, null, ClockTime, false, inbox.Enqueue);

        /// <summary>为持续动作分配实例号并提交，返回的请求可更新权重或用于撤回。</summary>
        public CharacterAnimationRequest Hold(string key, float weight = 1f) =>
            IsBound && !paused ? Actions.Hold(key, weight, ClockTime, inbox.Enqueue, pipeline.ActionResources) : default;

        /// <summary>提交或更新给定实例号的持续动作。</summary>
        public bool SubmitAction(CharacterAnimationRequest request) =>
            IsBound && !paused && Actions.Submit(request, ClockTime, inbox.Enqueue, pipeline.ActionResources);

        /// <summary>查询本宿主是否仍持有指定持续动作实例。</summary>
        public bool HasAction(string key, long instanceId) => IsBound && Actions.HasAction(key, instanceId);

        /// <summary>按键和实例号撤回持续需求，旧实例的迟到撤销不会影响新实例。</summary>
        public bool WithdrawAction(string semanticKey, long instanceId) =>
            IsBound && Actions.Withdraw(semanticKey, instanceId, ClockTime, inbox.Enqueue);

        /// <summary>启用指定部位的目标来源。实例号在同部位同来源内单调递增；场景目标须独立于角色。
        /// 可选动作键将来源限制到同编号的获选动作。不同场景目标提供者可使用各自固定的 providerKey 并独立编号。
        /// 优先级越大越优先，同级保持当前目标。</summary>
        public bool SubmitIkTarget(CharacterIkLimb limb, CharacterIkSource source, long instanceId,
            Transform target = null, int priority = 10, string actionKey = null, string providerKey = null) =>
            pipeline != null && pipeline.Pose.Ik.Submit(limb, source, instanceId, target, priority, actionKey, providerKey);

        /// <summary>只撤销相同来源的当前实例；随后恢复该来源的 Inspector 默认设置。</summary>
        public bool WithdrawIkTarget(CharacterIkLimb limb, CharacterIkSource source, long instanceId, string providerKey = null) =>
            pipeline != null && pipeline.Pose.Ik.Withdraw(limb, source, instanceId, providerKey);

        /// <summary>明确瞬移或参考系突变时清除接触、惯性和差分历史，保留已提交的目标请求。</summary>
        public void ResetIkContacts() => inbox.ResetGround(pipeline, resetObserver: true);

        /// <summary>清空动作、运动与时间历史。使用外部编号的来源须通过 SetClock 发布新的连续性代次。</summary>
        public void ResetAnimationState()
        {
            stateVersion++;
            waitingForMotionEpoch = suppliedClock;
            if (!suppliedClock)
            {
                simulationVersion++;
                localOrigin = paused ? pauseStart : Time.timeAsDouble;
            }
            ClearInputs(!suppliedClock, CharacterPlaybackEndSource.StateReset);
            pipeline?.Reset(stateVersion, simulationVersion);
        }

        /// <summary>发生瞬移或更换控制器时断开运动连续性并中断动作。只有继续使用同一时间域时才可显式保留动作。</summary>
        public void NotifyMotionBoundary(bool cancelActions = true)
        {
            ClearInputs(!suppliedClock, CharacterPlaybackEndSource.MotionBoundary, keepActions: !cancelActions);
            waitingForMotionEpoch = suppliedClock;
            if (!suppliedClock) simulationVersion++;
            pipeline?.MotionBoundary(CharacterPlaybackEndSource.MotionBoundary, cancelActions, simulationVersion);
        }

#if UNITY_EDITOR
        // 接回规划工作后，从组件菜单读取本角色各阶段最近一次已求值的分支。
        [ContextMenu("诊断/打印动画判定程序")]
        private void PrintDecisionTrace()
        {
            if (pipeline == null) { Debug.Log("当前角色尚未安装动画判定程序。", this); return; }
            pipeline.Join();
            Debug.Log(pipeline.ReadDecisionTrace(), this);
        }

        internal CharacterAnimationConfiguration ActiveConfiguration => pipeline != null ? moduleSelection.Bound : null;

        // 读取当前运行配置或编辑器所选资产的瞬移重置阈值。
        internal float PreviewTeleportDistance()
        {
            if (ActiveConfiguration != null) return ActiveConfiguration.IkTeleportDistance;
            var source = AnimationConfig;
            return source ? source.IkTeleportDistance : CharacterAnimationConfig.DefaultTeleportDistance;
        }

        internal Animator PreviewAnimator => animator ? animator : GetComponent<Animator>();

        // 读取动画流水线已发布的当前播放状态。
        internal CharacterAnimationDebugSnapshot ReadRuntimeDebug()
        {
            if (!isActiveAndEnabled) return new CharacterAnimationDebugSnapshot(CharacterAnimationDebugStatus.Inactive);
            if (pipeline != null) return pipeline.ReadDebug(stateVersion, simulationVersion, !paused);
            return moduleSelection.Rejection != null
                ? new CharacterAnimationDebugSnapshot(CharacterAnimationDebugStatus.ResourceUnavailable, moduleSelection.Rejection.Message)
                : new CharacterAnimationDebugSnapshot(CharacterAnimationDebugStatus.Inactive);
        }
#endif

        // 停用时结束回执、撤销在途发布凭据，仍在同一外部代次时保留输入去重基准。
        private void OnDisable()
        {
            CharacterPresentationBatch.Unregister(this);
            StopPipeline(CharacterPlaybackEndSource.ComponentDisabled);
            if (!suppliedClock) simulationVersion++;
            ClearInputs(!suppliedClock, CharacterPlaybackEndSource.ComponentDisabled);
            stateVersion++;
        }

        // 销毁当前流水线并结束关联的动画回执。
        private void StopPipeline(CharacterPlaybackEndSource source)
        {
            if (pipeline == null) return;
            var previous = pipeline;
            pipeline = null;
            moduleSelection.Bound = null;
            previous.Release(source);
        }
    }
}
