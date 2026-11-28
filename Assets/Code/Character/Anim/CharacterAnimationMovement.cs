using UnityEngine;

namespace ThreeC.CharacterBehavior
{
    /// <summary>一次运动结算的动画输入。位移和朝向保留完整世界三维坐标。</summary>
    public struct CharacterAnimationMovement
    {
        public long FrameNumber;
        public int SimulationVersion;
        public float DeltaTime;
        public Vector3 ActualDisplacement, ExpectedDisplacement, Facing;
        public Pose? WorldPose; // 物理步末世界位姿，省略时使用提交现场的宿主位置与本步朝向。
        public Vector3? SolvedVelocity; // 物理步末世界速度，省略时使用实测步均速度。
        public bool HasDynamicContact;
        public Vector3? ExpectedFacing; // 独立于位移的目标世界朝向；缺省时按期望平移方向推断。
        public Vector2 MoveDirection;
        public AnimationGait Gait;
        public CollisionFlags Contacts;
        public CharacterAnimationContext Context;
        public bool PreserveEntryGait;
        public CharacterGroundTrajectory Trajectory;
        public IAnimationStepProjection StepProjection;
        internal double SettledTime; // 由宿主写入已结算物理步的模拟时刻。
        public bool ExternallyControlled, AnticipatesMovementReturn;
        public bool SuppressForecastProjection; // 非地面步可禁止短窗步频投影，仍能按发布轨迹查询控制交还。

        // 供普通移动源一次填写移动许可、起步许可和位移归属。
        public bool MoveApproved
        {
            get => Context.MoveApproved;
            set
            {
                Context.MoveApproved = Context.CanStartMoving = value;
                Context.MotionSource = value ? AnimationMotionSource.Locomotion : AnimationMotionSource.None;
            }
        }

        // 只接受具有正时长和有限实测值的运动，步号可由宿主在提交时分配。
        public bool IsValid => DeltaTime > 0.000001f && Finite(DeltaTime) &&
            Finite((ActualDisplacement / DeltaTime).sqrMagnitude) && Finite((ExpectedDisplacement / DeltaTime).sqrMagnitude) &&
            Finite(Facing.sqrMagnitude) && Finite(MoveDirection.sqrMagnitude) &&
            (!ExpectedFacing.HasValue || ValidFacing(ExpectedFacing.Value)) &&
            (!SolvedVelocity.HasValue || Finite(SolvedVelocity.Value.sqrMagnitude)) &&
            (!WorldPose.HasValue || ValidPose(WorldPose.Value));

        // 世界位姿须有有限位置和可归一化的旋转。
        private static bool ValidPose(Pose pose)
        {
            float magnitude = Quaternion.Dot(pose.rotation, pose.rotation);
            return Finite(pose.position.sqrMagnitude) && Finite(magnitude) && magnitude > 0.000001f;
        }

        // 明确提交的目标朝向必须为有限且可归一化的三维方向。
        private static bool ValidFacing(Vector3 direction)
        {
            float magnitude = direction.sqrMagnitude;
            return Finite(direction) && Finite(magnitude) && magnitude > 0.000001f;
        }

        // 检查平面输入和时长能否参与本帧数值运算。
        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        // 检查世界空间向量的每一个分量。
        private static bool Finite(Vector3 value) => Finite(value.x) && Finite(value.y) && Finite(value.z);
    }
}
