using UnityEngine;

namespace ThreeC.CharacterBehavior
{
    // 从一次地面求解的末状态和实际驱动参数，按相对步末的任意时刻推算运动。
    internal readonly struct CharacterGroundPrediction
    {
        internal readonly Vector3 Velocity, Facing;
        private readonly Vector3 target;
        private readonly float acceleration, turnRate, initialYawRate, fixedStep;
        private readonly CharacterGroundSteering steering;
        private readonly CharacterGroundBrake brake;

        // 锁定求解后的速度和朝向，制动参数取本步已消耗轻制动时间后的值。
        internal CharacterGroundPrediction(Vector3 velocity, Vector3 target, float acceleration, Vector3 facing,
            float turnRate, CharacterGroundSteering steering, float yawRate, float fixedStep, CharacterGroundBrake brake = default)
        {
            Velocity = velocity;
            Facing = facing;
            this.target = target;
            this.acceleration = acceleration;
            this.turnRate = turnRate;
            this.steering = steering;
            initialYawRate = yawRate;
            this.fixedStep = fixedStep;
            this.brake = brake;
        }

        // 在一个前瞻时刻返回世界速度、相对起点的世界位移与累计偏航角。
        internal bool TrySample(float seconds, out Vector3 velocity, out Vector3 travel, out float yaw)
        {
            velocity = Velocity;
            travel = Vector3.zero;
            yaw = 0f;
            if (!(seconds >= 0f && seconds < float.PositiveInfinity && fixedStep > 0f)) return false;
            if (brake.IsActive)
            {
                velocity = brake.Apply(Velocity, seconds);
                travel = brake.Travel(Velocity, seconds, fixedStep);
                return true;
            }
            if (!steering.Active)
            {
                velocity = Vector3.MoveTowards(Velocity, target, acceleration * seconds);
                travel = PredictTravel(seconds);
                float angle = CharacterGroundSteering.AngleTo(Facing, new Vector2(target.x, target.z));
                yaw = Mathf.Clamp(angle, -turnRate * seconds, turnRate * seconds);
                return true;
            }

            float yawRate = initialYawRate;
            float goal = steering.HeadingError(Facing);
            // 以求解器相同的整步更新速度和角速度，末段在前后两个整步之间插值。
            double elapsed = 0d;
            while (elapsed < seconds)
            {
                var next = steering.Velocity(velocity, target, fixedStep);
                float turn = steering.Turn(Mathf.DeltaAngle(yaw, goal), ref yawRate, fixedStep);
                if (next.Equals(velocity) && turn == 0f && yawRate == 0f)
                {
                    travel += velocity * (float)(seconds - elapsed);
                    return true;
                }
                float duration = Mathf.Min(fixedStep, (float)(seconds - elapsed));
                float t = duration / fixedStep;
                travel += next * duration;
                yaw += turn * t;
                velocity = Vector3.Lerp(velocity, next, t);
                elapsed += fixedStep;
            }
            return true;
        }

        // 以匀加速到目标再保持速度的规则积分给定时长内的世界位移。
        private Vector3 PredictTravel(float horizon)
        {
            if (acceleration <= 0f) return Velocity * horizon;
            float changing = Mathf.Min(horizon, (target - Velocity).magnitude / acceleration);
            Vector3 end = Vector3.MoveTowards(Velocity, target, acceleration * changing);
            return (Velocity + end) * (changing * 0.5f) + end * (horizon - changing);
        }
    }
}
