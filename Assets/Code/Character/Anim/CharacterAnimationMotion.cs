using UnityEngine;

namespace ThreeC.CharacterBehavior
{
    /// <summary>提供已提交固定步的三维运动、地面投影及动画表现轨迹。</summary>
    public readonly struct CharacterAnimationMotion
    {
        /// <summary>是否来自当前模拟连续性内的有效已提交固定步；默认值与暂停观测无效。</summary>
        public bool IsValid { get; }
        public long FrameNumber { get; }
        /// <summary>本步提交时的模拟连续性代次；跨代次的速度和方向不可用于检测反向。</summary>
        public int SimulationVersion { get; }
        internal Vector3 WorldVelocity { get; }
        internal Vector3 WorldExpectedVelocity { get; }
        internal Vector3 WorldAcceleration { get; }
        internal Vector3 WorldFacing { get; }
        internal Vector3 WorldExpectedFacing { get; }
        /// <summary>实际与期望世界平面速度，单位米/秒。</summary>
        public Vector3 ActualVelocity { get; }
        public Vector3 ExpectedVelocity { get; }
        public float ActualSpeed => ActualVelocity.magnitude;
        internal float? RetainedStrideSpeed { get; } // 瞬移步只保留最近一次可信步频所用的速度。
        public float ExpectedSpeed => ExpectedVelocity.magnitude;
        /// <summary>是否有连续且可用于差分的两步已提交平面速度。</summary>
        public bool HasAcceleration { get; }
        /// <summary>前一个已提交固定步的世界平面速度，单位米/秒；加速度无效时为零。</summary>
        public Vector3 PreviousActualVelocity { get; }
        /// <summary>世界平面速度的变化率，单位米/秒²；不可差分时为零。</summary>
        public Vector3 ActualAcceleration { get; }
        /// <summary>角色相对实际移动方向：x 向右，y 向前；静止时为零。</summary>
        public Vector2 LocalMoveDirection { get; }
        /// <summary>求解后的实际世界平面朝向及本步期望朝向。</summary>
        public Vector3 Facing { get; }
        public Vector3 ExpectedFacing { get; }
        /// <summary>实际朝向至期望朝向的有符号角，单位度。</summary>
        public float FacingDeltaDegrees { get; }
        /// <summary>沿期望方向损失的速度比例，0 为畅通，1 为完全受阻。</summary>
        public float Obstruction { get; }
        public bool IsBlocked => Obstruction >= 0.5f && (CollisionFlags & UnityEngine.CollisionFlags.Sides) != 0;
        public CollisionFlags CollisionFlags { get; }
        public bool ExternallyControlled { get; } // 该固定步的实测运动含外力或外部接管。
        public CharacterGroundTrajectory Trajectory { get; }
        public AnimationMotionPath Path { get; }
        internal Vector3? OrientationVelocity { get; }
        private readonly bool suppressStride;

        // 以原始位移求世界三维运动，另按既有平面规则形成地面步态所需观测。
        internal CharacterAnimationMotion(in CharacterAnimationMovement frame, in CharacterGroundTrajectory trajectory,
            Vector3 previousVelocity = default, float velocitySampleInterval = 0f)
        {
            Path = default;
            OrientationVelocity = null;
            suppressStride = frame.SuppressForecastProjection;
            RetainedStrideSpeed = null;
            IsValid = frame.FrameNumber > 0 && frame.DeltaTime > 0.000001f;
            FrameNumber = frame.FrameNumber;
            SimulationVersion = frame.SimulationVersion;
            float inverseTime = frame.DeltaTime > 0.000001f ? 1f / frame.DeltaTime : 0f;
            WorldVelocity = frame.ActualDisplacement * inverseTime;
            WorldExpectedVelocity = frame.ExpectedDisplacement * inverseTime;
            WorldFacing = frame.Facing.sqrMagnitude > 0.000001f ? frame.Facing.normalized : Vector3.forward;
            WorldExpectedFacing = frame.ExpectedFacing?.normalized ??
                (WorldExpectedVelocity.sqrMagnitude > 0.000001f ? WorldExpectedVelocity.normalized : WorldFacing);
            ActualVelocity = Vector3.ProjectOnPlane(frame.ActualDisplacement, Vector3.up) * inverseTime;
            ExpectedVelocity = Vector3.ProjectOnPlane(frame.ExpectedDisplacement, Vector3.up) * inverseTime;
            HasAcceleration = IsValid && !frame.ExternallyControlled && velocitySampleInterval > 0f;
            WorldAcceleration = HasAcceleration ? (WorldVelocity - previousVelocity) / velocitySampleInterval : default;
            PreviousActualVelocity = HasAcceleration ? Vector3.ProjectOnPlane(previousVelocity, Vector3.up) : default;
            ActualAcceleration = HasAcceleration ? (ActualVelocity - PreviousActualVelocity) / velocitySampleInterval : default;
            Vector3 forward = Vector3.ProjectOnPlane(frame.Facing, Vector3.up).normalized;
            if (forward.sqrMagnitude < 0.000001f)
                forward = Vector3.forward;
            Vector3 right = Vector3.Cross(Vector3.up, forward);
            Vector3 direction = ActualVelocity.normalized;
            LocalMoveDirection = new Vector2(Vector3.Dot(direction, right), Vector3.Dot(direction, forward));
            Facing = forward;
            ExpectedFacing = frame.ExpectedFacing.HasValue
                ? Vector3.ProjectOnPlane(frame.ExpectedFacing.Value, Vector3.up).normalized
                : ExpectedVelocity.sqrMagnitude > 0.000001f ? ExpectedVelocity.normalized : forward;
            FacingDeltaDegrees = Vector3.SignedAngle(Facing, ExpectedFacing, Vector3.up);
            float expectedSpeed = ExpectedVelocity.magnitude;
            Obstruction = expectedSpeed > 0.000001f
                ? 1f - Mathf.Clamp01(Vector3.Dot(ActualVelocity, ExpectedVelocity / expectedSpeed) / expectedSpeed) : 0f;
            CollisionFlags = frame.Contacts;
            ExternallyControlled = frame.ExternallyControlled;
            Trajectory = trajectory;
        }

        // 封存各表现能力独立使用的前瞻量，播放图求值期间只读取已经采集的速度。
        internal CharacterAnimationMotion WithPath(in AnimationMotionPath path, bool sampleStride = true, float orientationSeconds = 0f)
        {
            var stride = Trajectory;
            Vector3? orientation = null;
            bool readStride = sampleStride && !suppressStride;
            var origin = default(AnimationTrajectorySample);
            bool controlled = IsValid && !ExternallyControlled && !path.FutureInvalid && (readStride || orientationSeconds > 0f) &&
                path.TrySample(0f, out origin) && !origin.ExternallyControlled;
            if (controlled && readStride && path.TrySample(CharacterGroundTrajectory.LookAheadSeconds, out var next) &&
                !next.ExternallyControlled)
                stride = stride.WithVelocity(next.Velocity);
            else if (stride.IsValid && (path.FutureInvalid || readStride && path.HasFutureSource))
                stride = stride.WithVelocity(ActualVelocity);
            if (controlled && orientationSeconds > 0f && !IsBlocked &&
                path.TrySample(orientationSeconds, out var visual) && !visual.ExternallyControlled)
                orientation = Vector3.ProjectOnPlane(visual.Position - origin.Position, Vector3.up) / orientationSeconds;
            return new CharacterAnimationMotion(this, stride, path, orientation);
        }

        // 保留固定步事实，只替换冻结路径和本次采集的步频、朝向观测。
        private CharacterAnimationMotion(in CharacterAnimationMotion source, in CharacterGroundTrajectory trajectory,
            in AnimationMotionPath path, Vector3? orientationVelocity)
        {
            this = source;
            Trajectory = trajectory;
            Path = path;
            OrientationVelocity = orientationVelocity;
        }

        // 在连续性边界保留上次可信步频，丢弃旧代次的轨迹与速度差分。
        internal CharacterAnimationMotion(float? retainedSpeed, in CharacterGroundTrajectory trajectory)
        {
            this = default;
            RetainedStrideSpeed = retainedSpeed;
            Trajectory = trajectory;
            Path = default(AnimationMotionPath).WithoutFuture();
        }
    }

    /// <summary>仅负责固定步采样和观测有效期；不选择走跑动作，也不依赖动画资源。</summary>
    internal sealed class CharacterAnimationMotionObserver
    {
        private float teleportDistanceSquared;
        private long lastFrameNumber;
        private int simulationVersion;
        private CharacterAnimationMotion motion;
        private float previousStepDuration;
        private readonly Transform owner;
        private AnimationMotionHistory history;
        private int sampleRevision;
        private Vector3 lastPosition;
        private Vector3? pendingTransformJump; // 显式步末位姿已报告跳跃，等待同一步的宿主 Transform 到达。
        private bool discardNextStep, jumpAwaitingCommit;

        // 记录角色位置来源，并按配置初始化瞬移阈值。
        public CharacterAnimationMotionObserver(Transform owner, float teleportDistance)
        {
            this.owner = owner;
            ConfigureTeleport(teleportDistance);
        }

        // 显式装配时更新瞬移门槛并保留最近一次物理观测。
        internal void ConfigureTeleport(float distance) => teleportDistanceSquared = distance > 0f ? distance * distance : 0f;

        // 重建时保留同代次最新的制动事实，下一真实固定步重新建立轨迹和速度历史。
        public void Reset(CharacterAnimationMovement latestFrame, int currentSimulationVersion)
        {
            sampleRevision++;
            lastFrameNumber = latestFrame.FrameNumber;
            simulationVersion = currentSimulationVersion;
            ClearSamples();
            if (latestFrame.FrameNumber > 0 && latestFrame.SimulationVersion == currentSimulationVersion)
                motion = new CharacterAnimationMotion(null, latestFrame.Trajectory);
            lastPosition = owner.position;
            discardNextStep = jumpAwaitingCommit = false;
        }

        // 显式瞬移时舍弃当前及下一步的速度差分，并等待新的固定步位置。
        public void InvalidatePosition()
        {
            sampleRevision++;
            pendingTransformJump = null;
            lastPosition = owner.position;
            DropMotion(motion.Trajectory);
            discardNextStep = true; // 外部可显式通知小于自动检测距离的瞬移。
            jumpAwaitingCommit = true;
        }

        // 瞬移打断轨迹和速度差分，保留步频及制动表现。
        private void DropMotion(in CharacterGroundTrajectory trajectory)
        {
            history = default;
            motion = new CharacterAnimationMotion(motion.IsValid ? motion.ActualSpeed : motion.RetainedStrideSpeed, trajectory);
            previousStepDuration = 0f;
        }

        // 清除用于固定步速度差分的上一份样本。
        private void ClearSamples()
        {
            history = default;
            motion = default;
            previousStepDuration = 0f;
            pendingTransformJump = null;
        }

        // 每次检查宿主位置，只有新固定步才采集显式世界位姿、轨迹和速度。
        public bool Receive(CharacterAnimationMovement frame, int currentSimulationVersion, bool simulating, out bool resetPose)
        {
            int revision = ++sampleRevision;
            SynchronizeVersion(currentSimulationVersion);
            Vector3 position = owner.position;
            bool transformJump = teleportDistanceSquared > 0f && (position - lastPosition).sqrMagnitude > teleportDistanceSquared;
            resetPose = transformJump && (!pendingTransformJump.HasValue || pendingTransformJump.Value != position);
            if (transformJump) pendingTransformJump = null;
            lastPosition = position;
            if (!simulating || frame.SimulationVersion != simulationVersion)
            {
                ClearSamples();
                return false;
            }
            if (frame.FrameNumber == lastFrameNumber)
            {
                if (resetPose)
                {
                    DropMotion(motion.Trajectory);
                    jumpAwaitingCommit = true;
                }
                return false;
            }

            bool jumped = teleportDistanceSquared > 0f && (frame.ActualDisplacement.sqrMagnitude > teleportDistanceSquared ||
                history.Available && frame.WorldPose.HasValue &&
                (frame.WorldPose.Value.position - history.Latest.Sample.Position).sqrMagnitude > teleportDistanceSquared);
            // 显式位姿先于模型变换抵达时，后者跟到同一位置不会再撤一次预测。
            pendingTransformJump = jumped && !jumpAwaitingCommit && frame.WorldPose.HasValue &&
                (position - frame.WorldPose.Value.position).sqrMagnitude > teleportDistanceSquared ? frame.WorldPose.Value.position : (Vector3?)null;
            bool consecutive = frame.FrameNumber == lastFrameNumber + 1;
            bool gap = lastFrameNumber != 0 && (!consecutive || history.Available && frame.SettledTime <= history.Latest.Time);
            if (gap)
            {
                history = default;
                previousStepDuration = 0f;
            }
            lastFrameNumber = frame.FrameNumber;
            bool skip = resetPose || jumped || discardNextStep;
            resetPose |= gap || jumped && !jumpAwaitingCommit;
            discardNextStep = jumpAwaitingCommit = false;
            if (skip)
            {
                DropMotion(frame.Trajectory);
                return frame.FrameNumber > 0; // 继续交付本步行为边沿，位移交给下一次正常采样。
            }
            float interval = consecutive && previousStepDuration > 0f ? (previousStepDuration + frame.DeltaTime) * 0.5f : 0f;
            var settled = new CharacterAnimationMotion(frame, frame.Trajectory, motion.WorldVelocity, interval);
            if (!settled.IsValid)
            {
                ClearSamples();
                return false;
            }
            Vector3 up = owner.up;
            if (Vector3.Cross(settled.WorldFacing, up).sqrMagnitude < 0.000001f) up = owner.right;
            var sample = new AnimationTrajectorySample
            {
                Position = frame.WorldPose?.position ?? position,
                Velocity = frame.SolvedVelocity ?? settled.WorldVelocity,
                Rotation = frame.WorldPose.HasValue ? Quaternion.Normalize(frame.WorldPose.Value.rotation) : Quaternion.LookRotation(settled.WorldFacing, up),
                Gait = frame.Gait,
                ExternallyControlled = frame.ExternallyControlled,
                AnticipatesMovementReturn = frame.AnticipatesMovementReturn,
                IsLocomotion = !frame.ExternallyControlled && frame.MoveApproved && frame.Context.MotionSource != AnimationMotionSource.Override
            };
            history = history.Append(new AnimationMotionKey(frame.SettledTime, sample));
            var path = new AnimationMotionPath(history, frame);
            var next = settled.WithPath(path);
            if (sampleRevision != revision)
            {
                resetPose = false;
                return false;
            }
            motion = next;
            previousStepDuration = motion.ExternallyControlled ? 0f : frame.DeltaTime;
            return motion.IsValid;
        }

        // 只交付当前代次和步号对应的采样，重复读取沿用该步原始表现轨迹。
        public CharacterAnimationMotion Read(CharacterAnimationMovement latestFrame,
            int currentSimulationVersion, bool simulating)
        {
            return simulating && currentSimulationVersion == simulationVersion && latestFrame.SimulationVersion == simulationVersion &&
                latestFrame.FrameNumber == lastFrameNumber ? motion : default;
        }

        // 切换模拟代次时清除所有有界历史和上一速度样本。
        private void SynchronizeVersion(int currentSimulationVersion)
        {
            if (simulationVersion == currentSimulationVersion)
                return;
            simulationVersion = currentSimulationVersion;
            discardNextStep = jumpAwaitingCommit = false;
            ClearSamples();
        }
    }
}
