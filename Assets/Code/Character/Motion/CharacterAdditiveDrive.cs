using UnityEngine;

namespace ThreeC.CharacterBehavior
{
    // 区分曲线施加的切向速度和基础运动；碰撞损速后只接回仍存在的贡献。
    internal struct CharacterAdditiveDrive
    {
        private Vector3 applied, submitted;
        private bool wasCurveDriven;
        internal bool HasVelocity => !applied.Equals(Vector3.zero);

        // 从上次提交和当前实速之差估计仍存在的附加速度，暂时分离以便基础马达独立推进。
        internal Vector3 Separate(ref Vector3 velocity, Vector3 plane)
        {
            Vector3 tangent = Vector3.ProjectOnPlane(applied, plane);
            if (wasCurveDriven)
            {
                // 斜撞墙面只损失法向分量，沿墙滑动的那部分仍归上一片的曲线。
                Vector3 loss = Vector3.ProjectOnPlane(submitted - velocity, plane);
                var remainder = CharacterMotorStep.RemainingContribution(tangent, loss);
                velocity -= remainder;
                return remainder;
            }
            float speed = tangent.magnitude;
            if (speed <= 0f) return Vector3.zero;
            Vector3 axis = tangent / speed;
            float lost = Vector3.Dot(submitted - velocity, axis);
            Vector3 surviving = axis * (speed - Mathf.Clamp(lost, 0f, speed));
            velocity -= surviving;
            return surviving;
        }

        // 将受地形约束的曲线速度按当前模式叠回基础马达，切换时释放上一招的直接驱动。
        internal void Apply(Vector2 displacement, float seconds, bool curveDriven, float acceleration, Vector3 previous, Vector3 plane,
            in CharacterSlopeContacts steep, bool stepped, ref Vector3 velocity)
        {
            Vector3 target = CharacterMotorStep.TargetVelocity(displacement, seconds);
            if (!stepped)
            {
                Vector3 unused = default;
                target = steep.Limit(target, ref unused);
                previous = steep.Limit(previous, ref unused);
            }
            target = Vector3.ProjectOnPlane(target, plane).normalized * target.magnitude;
            if (curveDriven)
                applied = target;
            else
            {
                if (wasCurveDriven) previous = Vector3.zero;
                applied = acceleration > 0f && !float.IsInfinity(acceleration)
                    ? Vector3.MoveTowards(previous, target, acceleration * seconds) : Vector3.zero;
            }
            wasCurveDriven = curveDriven;
            velocity += applied;
            submitted = velocity;
        }
    }
}
