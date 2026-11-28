using UnityEngine;

namespace ThreeC.CharacterBehavior
{
    /// <summary>为步频与停步提供同一固定步的短时速度和制动观测，距离均取世界水平面。</summary>
    public readonly struct CharacterGroundTrajectory
    {
        public const float LookAheadSeconds = 0.06f;
        public bool IsValid { get; }
        public Vector3 FutureVelocity { get; }

        public bool IsBraking { get; }
        /// <summary>本固定步提交后，是否仍保有轻制动时间。</summary>
        public bool IsBrakeLeadIn { get; }
        /// <summary>本固定步中发生侧面接触，并且求解后沿预计行进方向损失至少一半速度。</summary>
        public bool IsBrakeObstructed { get; }
        public float InitialStopDistance { get; }
        public float InitialStopSeconds { get; }
        public float ActualStopTravel { get; }
        /// <summary>主制动累计的实际平面位移；跨阶段的一步按主制动占用时间计入。</summary>
        public float MainBrakeTravel { get; }
        public float RemainingStopDistance { get; }
        public float RemainingStopSeconds { get; }

        // 保留实测制动信息，用短时观测更新步频速度。
        internal CharacterGroundTrajectory WithVelocity(Vector3 velocity)
            => new CharacterGroundTrajectory(velocity, IsBraking, IsBrakeLeadIn, IsBrakeObstructed, InitialStopDistance,
                InitialStopSeconds, ActualStopTravel, MainBrakeTravel, RemainingStopDistance, RemainingStopSeconds);

        /// <summary>供运动来源提交自身预测。距离为世界水平米，时长为秒；普通移动可只填写未来速度。</summary>
        public CharacterGroundTrajectory(Vector3 futureVelocity, bool braking = false, bool leadIn = false, bool obstructed = false,
            float initialDistance = 0f, float initialSeconds = 0f, float travel = 0f, float mainTravel = 0f,
            float remainingDistance = 0f, float remainingSeconds = 0f)
        {
            IsValid = true;
            FutureVelocity = Vector3.ProjectOnPlane(futureVelocity, Vector3.up);
            IsBraking = braking;
            IsBrakeLeadIn = leadIn;
            IsBrakeObstructed = obstructed;
            InitialStopDistance = initialDistance;
            InitialStopSeconds = initialSeconds;
            ActualStopTravel = travel;
            MainBrakeTravel = mainTravel;
            RemainingStopDistance = remainingDistance;
            RemainingStopSeconds = remainingSeconds;
        }
    }
}
