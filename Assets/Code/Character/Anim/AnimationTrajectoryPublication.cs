using UnityEngine;

namespace ThreeC.CharacterBehavior
{
    // 保存冻结轨迹上的世界空间姿态、速度和该时刻可观察的移动交还状态。
    public struct AnimationTrajectorySample
    {
        public Vector3 Position, Velocity;
        public Quaternion Rotation;
        public AnimationGait Gait;
        public bool ExternallyControlled, AnticipatesMovementReturn, IsLocomotion;

        // 精确端点保留自身归属，跨控制边界的插值含外部运动，不能作为普通移动样本。
        internal static AnimationTrajectorySample Between(in AnimationTrajectorySample a, in AnimationTrajectorySample b, float t)
        {
            if (t <= 0f) return a;
            if (t >= 1f) return b;
            var sample = a;
            sample.ExternallyControlled |= b.ExternallyControlled;
            if (sample.ExternallyControlled) sample.IsLocomotion = false;
            sample.Position = Vector3.Lerp(a.Position, b.Position, t);
            sample.Velocity = Vector3.Lerp(a.Velocity, b.Velocity, t);
            sample.Rotation = Quaternion.Slerp(a.Rotation, b.Rotation, t);
            return sample;
        }
    }

    // 发布后须保持不可变并允许后台只读查询。时间为来源模拟时钟秒，超出可信范围返回 false。
    public interface IAnimationTrajectorySnapshot
    {
        long Version { get; }
        bool Available { get; }

        // 在指定时刻及非负前瞻时间读取插值样本。
        bool TrySample(double now, float secondsAhead, out AnimationTrajectorySample sample);

        // 查找已知的最早移动交还时刻；未提供交还信息的来源返回 false。
        bool TryReturnToMovement(double now, out float secondsAhead, out AnimationTrajectorySample sample);
    }

    // 保存指定固定步的驱动状态，按相对步末的秒数计算世界样本，允许后台读取。
    public interface IAnimationStepProjection
    {
        // 从实测步末样本出发，超出来源可推算的范围时返回失败。
        bool TrySample(long frameNumber, float secondsAhead, in AnimationTrajectorySample origin, out AnimationTrajectorySample sample);
    }

    // 为受物理环境截断的预测提供可读的查询失败原因。
    public interface IAnimationTrajectoryLimits
    {
        // 区分动态接触后的截断与普通预测时域不足。
        string FailureAt(double time);
    }

    // 区分关闭预测、启用后暂时无可信样本，以及已发布的同一份不可变快照。
    public readonly struct AnimationTrajectoryPublication
    {
        public readonly bool Enabled;
        public readonly IAnimationTrajectorySnapshot Snapshot;
        internal readonly long GroundIntentRevision;
        internal readonly long PublicationRevision;

        // 启用后可用空快照撤回上一批结果；关闭后恢复运动步自身的地面投影。
        public AnimationTrajectoryPublication(bool enabled, IAnimationTrajectorySnapshot snapshot = null) : this(enabled, snapshot, 0) { }

        // 由验过来源凭据的宿主为不可变发布标记实际适用的地面意图。
        internal AnimationTrajectoryPublication(bool enabled, IAnimationTrajectorySnapshot snapshot, long groundIntentRevision, long revision = 0)
        {
            Enabled = enabled;
            Snapshot = enabled ? snapshot : null;
            GroundIntentRevision = groundIntentRevision;
            PublicationRevision = revision;
        }

        // 在源帧截止时撤回不符合最终意图的发布，等待生产者交付对应修订的快照。
        internal AnimationTrajectoryPublication ForGround(long revision) => Enabled && revision != GroundIntentRevision
            ? new AnimationTrajectoryPublication(true, null, revision, PublicationRevision) : this;
    }

    // 在推演开始时冻结宿主、输入代次、地面意图和撤回边界，供结果原样交还。
    public readonly struct AnimationTrajectoryTicket
    {
        internal readonly AnimationTrajectorySource Owner;
        internal readonly long InputVersion, GroundIntent, Epoch, Request;

        // 由宿主给本次生产任务签发只读凭据。
        internal AnimationTrajectoryTicket(AnimationTrajectorySource owner, long inputVersion, long groundIntent, long epoch, long request)
        {
            Owner = owner;
            InputVersion = inputVersion;
            GroundIntent = groundIntent;
            Epoch = epoch;
            Request = request;
        }
    }

    // 在主线程排序同一来源的预测，并使所有在撤回边界之前启动的任务失效。
    internal sealed class AnimationTrajectorySource
    {
        private AnimationTrajectoryPublication latest;
        private long epoch, revision, nextRequest, acceptedRequest;
        private long? highestVersion;
        internal long Revision => revision;

        // 捕获当前来源、绑定与意图身份，结果即使迟到也只能交给原任务所属的代次。
        internal AnimationTrajectoryTicket Capture(long inputVersion, long groundIntent) =>
            new AnimationTrajectoryTicket(this, inputVersion, groundIntent, epoch, ++nextRequest);

        // 核验生产凭据和快照版本；重复读取同一快照不会触发再次选姿。
        internal bool Publish(in AnimationTrajectoryTicket ticket, long groundIntent, in AnimationTrajectoryPublication publication, bool invalidatePrevious)
        {
            var snapshot = publication.Snapshot;
            long? version = snapshot?.Version;
            bool available = snapshot?.Available == true;
            if (ticket.Owner != this || ticket.GroundIntent != groundIntent || ticket.Epoch != epoch || ticket.Request < acceptedRequest) return false;
            if (version.HasValue && highestVersion.HasValue && (version.Value < highestVersion.Value ||
                version.Value == highestVersion.Value && !ReferenceEquals(snapshot, latest.Snapshot))) return false;
            if (version.HasValue) highestVersion = version;
            if (!available || invalidatePrevious) epoch++;
            if (!available) snapshot = null;
            acceptedRequest = ticket.Request;
            if (invalidatePrevious || latest.Enabled != publication.Enabled || latest.Snapshot != null && !available) revision++;
            latest = new AnimationTrajectoryPublication(publication.Enabled, snapshot, groundIntent, revision);
            return true;
        }

        // 只把对应当前许可的预测交给选姿，保留判别规划前后变化所需的发布序号。
        internal AnimationTrajectoryPublication Read(long groundIntent) => latest.ForGround(groundIntent);

        // 换源允许新来源从自己的版本开始；瞬移保留版本下限，拒绝重新包装的旧结果。
        internal void Reset(bool newSource)
        {
            epoch++;
            if (newSource) highestVersion = null;
            latest = new AnimationTrajectoryPublication(false, null, 0, ++revision);
        }
    }
}
