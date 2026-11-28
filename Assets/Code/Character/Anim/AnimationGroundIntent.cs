using UnityEngine;

namespace ThreeC.CharacterBehavior
{
    // 区分获准的普通移动、自然松键和由其他控制者撤回的地面许可。
    internal enum GroundIntentControl { Released, Moving, Blocked }

    // 冻结一次地面意图变化，供动画在真实裁决时刻之后选姿。
    internal readonly struct AnimationGroundIntent
    {
        internal readonly long Revision;
        internal readonly double Time;
        internal readonly int RenderFrame;
        internal readonly long DirectionRevision;
        internal readonly double DirectionTime;
        internal readonly GroundIntentControl Control;
        internal readonly CharacterAnimationContext Context;
        internal readonly Vector2 PreviousDirection;
        internal Vector2 Direction => Context.MoveDirection;
        internal AnimationGait Gait => Context.RequestedGait;
        internal bool IsBlocked => Revision > 0 && Control == GroundIntentControl.Blocked;

        // 空间连续性中断后只保留仍有效的裁决，旧方向不再构成可重放的转向边沿。
        internal AnimationGroundIntent(in AnimationGroundIntent baseline)
        {
            this = baseline;
            PreviousDirection = default;
        }

        // 记录裁决前后的方向、目标步态、准入和所属候选规则上下文。
        internal AnimationGroundIntent(long revision, double time, GroundIntentControl control,
            in CharacterAnimationContext context, in AnimationGroundIntent previous)
        {
            Revision = revision;
            Time = time;
            RenderFrame = UnityEngine.Time.frameCount;
            Control = control;
            Context = context;
            bool same = control == GroundIntentControl.Moving && previous.Control == control && previous.Direction.Equals(context.MoveDirection);
            PreviousDirection = same ? previous.PreviousDirection :
                previous.Control == GroundIntentControl.Moving ? previous.Direction : default;
            DirectionRevision = same ? previous.DirectionRevision : revision;
            DirectionTime = same ? previous.DirectionTime : time;
        }

        // 核对固定步执行的实际输入，以判断本次发布能否使用其未来投影。
        internal bool Matches(in CharacterAnimationMovement frame) => !IsBlocked &&
            frame.Context.MotionSource != AnimationMotionSource.Override && frame.Context.MotionSource != AnimationMotionSource.Other &&
            (Control == GroundIntentControl.Moving
                ? frame.Context.CanStartMoving && frame.Gait == Gait && frame.MoveDirection.Equals(Direction)
                : !frame.Context.ActionActive && !frame.Context.MoveApproved && frame.MoveDirection == Vector2.zero);
    }

    // 在主线程合并相同的已批准意图；固定步编号与渲染意图修订互相独立。
    internal sealed class AnimationGroundIntentSource
    {
        internal AnimationGroundIntent Latest { get; private set; }
        private long sequence;

        // 只在方向、步态或当前准入条件变化时生成新的修订，保持其首次生效时刻。
        internal long Publish(in CharacterAnimationContext context, bool blocked, double time)
        {
            var control = blocked ? GroundIntentControl.Blocked : context.CanStartMoving && context.MoveDirection != Vector2.zero
                ? GroundIntentControl.Moving : GroundIntentControl.Released;
            var old = Latest;
            if (old.Revision != 0 && (time < old.Time || old.Control == control && old.Direction.Equals(context.MoveDirection) &&
                old.Gait == context.RequestedGait && old.Context.States.SameSelection(context.States) &&
                old.Context.ReleasingToLocomotion == context.ReleasingToLocomotion)) return old.Revision;
            Latest = new AnimationGroundIntent(++sequence, time, control, context, old);
            return Latest.Revision;
        }

        // 断开代次或绑定后不再向新批提供旧许可。
        internal void Clear() => Latest = default;

        // 瞬移时保留当前控制许可，丢弃依赖旧地面姿势的换向边沿。
        internal void ResetDirection() => Latest = new AnimationGroundIntent(Latest);
    }
}
