namespace ThreeC.CharacterBehavior
{
    // 冻结动画采集时的运动、状态、骨姿与发布轨迹，供试选及同帧重选共用。
    internal readonly struct CharacterPresentationInput
    {
        internal readonly CharacterAnimationMovement Frame;
        internal readonly CharacterAnimationContext Context;
        internal readonly CharacterAnimationMotion Motion;
        internal readonly CharacterPlaybackObservation Observation;
        internal readonly CharacterFootObservation Feet;
        internal readonly double Time;
        internal readonly float DeltaTime;
        internal readonly CharacterBoneObservations Bones;
        internal readonly CharacterTrajectoryObservations Trajectory;
        internal readonly AnimationGroundIntent GroundIntent;
        internal readonly bool RevisedGroundIntent;
        internal readonly bool LateSelection;
        internal readonly long PublicationRevision;
        internal readonly double GroundTime;

        // 以源帧时钟冻结实测与可信预测；旧求解的方向尚未跟上时只保留实测历史。
        internal CharacterPresentationInput(CharacterAnimationMovement frame, CharacterAnimationContext context,
            CharacterAnimationMotion motion, AnimationTrajectoryPublication published, CharacterPlaybackObservation observation,
            CharacterFootObservation feet, float dt, double now, CharacterBoneObservations bones, CharacterBasePoseSetup setup,
            in AnimationGroundIntent groundIntent, float orientationSeconds)
        {
            Frame = frame;
            Context = context;
            GroundIntent = groundIntent;
            GroundTime = now;
            LateSelection = false;
            PublicationRevision = published.PublicationRevision;
            bool awaitingStep = groundIntent.Revision > 0 && !groundIntent.Matches(frame);
            RevisedGroundIntent = awaitingStep && (published.Snapshot == null || !published.Snapshot.Available);
            Bones = bones;
            var path = motion.Path.At(now, published);
            if (RevisedGroundIntent) path = path.AtSettledTime().WithoutFuture();
            Motion = motion.WithPath(path, orientationSeconds: orientationSeconds);
            Observation = observation;
            Feet = feet;
            DeltaTime = dt;
            Time = now;
            Trajectory = setup.CaptureTrajectory(path);
        }

        // 提交前重建地面视图，采用当前有效发布；许可变化或撤回时仅以最新实测和可靠脚姿准备动作。
        internal CharacterPresentationInput(in CharacterPresentationInput captured, in AnimationGroundIntent groundIntent,
            in CharacterAnimationMovement frame, in CharacterAnimationMotion motion, double now,
            in AnimationTrajectoryPublication published, float orientationSeconds)
        {
            this = captured;
            Frame = frame;
            GroundIntent = groundIntent;
            LateSelection = true;
            PublicationRevision = published.PublicationRevision;
            GroundTime = now;
            if (groundIntent.Revision != 0) Context = groundIntent.Context;
            bool changedIntent = captured.GroundIntent.Revision != groundIntent.Revision;
            bool hasVerifiedFuture = published.Snapshot != null && published.Snapshot.Available;
            RevisedGroundIntent = changedIntent || groundIntent.Revision != 0 && !groundIntent.Matches(frame);
            bool measuredOnly = motion.ExternallyControlled || !hasVerifiedFuture && (RevisedGroundIntent || published.Enabled);
            var path = measuredOnly ? motion.Path.AtSettledTime().WithoutFuture() : motion.Path.At(now, published);
            Motion = motion.WithPath(path, orientationSeconds: orientationSeconds);
            Trajectory = default;
        }
    }
}
