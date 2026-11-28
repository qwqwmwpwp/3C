using System.Collections.Generic;

namespace ThreeC.CharacterBehavior
{
    // 按提交顺序保存固定步；已交给策略的前缀不会因同帧重选或撤批而再次推进。
    internal sealed class CharacterAnimationStepHistory
    {
        private readonly CharacterAnimationModules modules;
        private readonly List<(CharacterAnimationMovement frame, CharacterAnimationMotion motion, double time,
            CharacterTrajectoryObservations trajectory)> steps =
            new List<(CharacterAnimationMovement, CharacterAnimationMotion, double, CharacterTrajectoryObservations)>();
        internal int Count => steps.Count;
        private int revision;
        private bool consuming;

        // 绑定当前角色的策略实例集合。
        internal CharacterAnimationStepHistory(CharacterAnimationModules modules) => this.modules = modules;

        // 记录一个真实运动步及其原始结算时刻。
        internal void Add(CharacterAnimationMovement frame, CharacterAnimationMotion motion, double time) =>
            steps.Add((frame, motion, time, default));

        // 丢弃旧代次尚未消费的固定步。
        internal void Clear()
        {
            revision++;
            steps.Clear();
        }

        // 在主线程用每个真实固定步自己的时刻预取当前策略声明的轨迹点。
        internal bool CaptureTrajectories(AnimationTrajectoryPublication forecast, int count)
        {
            int version = revision;
            var setup = modules.Strategy.Setup;
            for (int i = 0; i < count; i++)
            {
                var step = steps[i];
                step.trajectory = setup.CaptureTrajectory(step.motion.Path.At(step.time, forecast));
                if (version != revision) return false; // 外部轨迹源可在采样中重置角色或交接本前缀。
                steps[i] = step;
            }
            return true;
        }

        // 按源帧轨迹消费固定步前缀，策略抛错时该批次的余步也随它结束。
        internal void Consume(int count, in CharacterPresentationInput captured, bool project = false)
        {
            if (count == 0) return;
            if (consuming) { Clear(); return; } // 同步扩展在回调中硬切换时，旧前缀已经有人接手。
            int version = revision;
            int consumed = 0;
            var session = modules.Strategy;
            consuming = true;
            try
            {
                while (consumed < count && version == revision)
                {
                    var step = steps[consumed++];
                    if (step.frame.FrameNumber == 0 || version != revision) continue;
                    var motion = step.motion;
                    var trajectory = step.trajectory;
                    if (project)
                        motion = motion.WithPath(trajectory.Path, session.Detail?.NeedsForecast(motion, step.frame) == true);
                    if (version != revision) return;
                    var facts = new CharacterBasePoseInput(step.frame, step.frame.Context, motion, trajectory,
                        step.time, step.frame.DeltaTime, captured.Observation, default, captured.Bones);
                    session.Instance.AdvanceStep(facts);
                }
            }
            finally
            {
                consuming = false;
                if (version == revision)
                {
                    revision++;
                    steps.RemoveRange(0, count);
                }
            }
        }
    }
}
