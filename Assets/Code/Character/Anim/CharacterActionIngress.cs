using System;
using System.Collections.Generic;

namespace ThreeC.CharacterBehavior
{
    // 维护宿主生命周期内的动作编号、待交付命令及主线程已公布的持续动作归属。
    internal sealed class CharacterActionIngress
    {
        private readonly Dictionary<string, long> latest = new Dictionary<string, long>(StringComparer.Ordinal);
        private readonly Dictionary<string, (long instance, bool held)> active = new Dictionary<string, (long, bool)>(StringComparer.Ordinal);
        private readonly List<CharacterActionCommand> pending = new List<CharacterActionCommand>();
        private int firstPending;
        private long nextSequence;
        internal long PublishedEndVersion { get; private set; }
#if UNITY_EDITOR
        internal CharacterPlaybackHistory History { get; set; }
#endif

        // 在受理时分配动作键内编号，角色重绑与撤批均不复用已发出的编号。
        private long NextInstance(string key)
        {
            latest.TryGetValue(key, out long previous);
            return previous == long.MaxValue ? 0 : previous + 1;
        }

        // 登记此命令对后续调用的影响，并将它写入动作与运动共用的提交序列。
        private void Queue(in CharacterActionCommand command, Func<CharacterActionCommand, long> enqueue)
        {
            long replaced = enqueue(command);
            if (replaced != 0 && pending.Count > firstPending && pending[pending.Count - 1].Sequence == replaced)
                pending[pending.Count - 1] = command;
            else pending.Add(command);
        }

        // 为可用素材同步返回待播回执，实际预约随该帧封包交付。
        internal CharacterActionPlayback PlayOnce(in CharacterOneShotRequest request, double start,
            Func<CharacterActionCommand, long> enqueue, CharacterActionResources resources)
        {
            if (!resources.TryClock(request, start, out var clock, out int clip)) return null;
            long instance = NextInstance(request.Key);
            if (instance == 0) return null;
            latest[request.Key] = instance;
            var playback = new CharacterActionPlayback(request.Key, instance, clock, clip, this);
            var semantic = new CharacterAnimationRequest(request.Key, instance, request.Weight);
            Queue(new CharacterActionCommand(++nextSequence, CharacterActionOperation.PlayOnce, semantic, start, playback), enqueue);
#if UNITY_EDITOR
            History?.Record(playback);
#endif
            return playback;
        }

        // 为外部持续请求分配可立即更新或撤回的实例号。
        internal CharacterAnimationRequest Hold(string key, float weight, double now, Func<CharacterActionCommand, long> enqueue,
            CharacterActionResources resources)
        {
            if (string.IsNullOrWhiteSpace(key)) return default;
            var request = new CharacterAnimationRequest(key, NextInstance(key), weight);
            return Submit(request, now, enqueue, resources) ? request : default;
        }

        // 用已发布的动作资源受理持续请求，同实例更新沿用原入点。
        internal bool Submit(CharacterAnimationRequest request, double now, Func<CharacterActionCommand, long> enqueue,
            CharacterActionResources resources)
        {
            string key = request.SemanticKey;
            if (request.InstanceId <= 0 || !resources.CanSubmit(key)) return false;
            latest.TryGetValue(key, out long previous);
            bool update = request.InstanceId <= previous;
            if (update && !HasAction(key, request.InstanceId, heldOnly: true)) return false;
            if (!update) latest[key] = request.InstanceId;
            var operation = update ? CharacterActionOperation.Update : CharacterActionOperation.Hold;
            Queue(new CharacterActionCommand(++nextSequence, operation, request, now), enqueue);
            return true;
        }

        // 读取已交付的动作归属并叠加未交付的持续申请与撤回。
        internal bool HasAction(string key, long instanceId, bool heldOnly = false)
        {
            if (key == null || instanceId <= 0) return false;
            active.TryGetValue(key, out var current);
            for (int i = firstPending; i < pending.Count; i++)
            {
                var command = pending[i];
                if (command.Request.SemanticKey != key) continue;
                if (command.Operation == CharacterActionOperation.Hold) current = (command.Request.InstanceId, true);
                else if (command.Operation == CharacterActionOperation.Withdraw && command.Request.InstanceId == current.instance) current = default;
            }
            return current.instance == instanceId && (!heldOnly || current.held);
        }

        // 只撤回写侧仍保留的指定实例，迟到的旧请求不能覆盖新归属。
        internal bool Withdraw(string key, long instanceId, double now, Func<CharacterActionCommand, long> enqueue)
        {
            if (!HasAction(key, instanceId, heldOnly: true)) return false;
            var request = new CharacterAnimationRequest(key, instanceId);
            Queue(new CharacterActionCommand(++nextSequence, CharacterActionOperation.Withdraw, request, now), enqueue);
            return true;
        }

        // 在真实已交付时钟的副本上顺序预判结束命令，读批仍看到其封存时的时钟。
        internal bool EndPlayback(CharacterActionPlayback playback, double at, float? fade, double now, bool releaseAtEnd,
            Func<CharacterActionCommand, long> enqueue)
        {
            if (playback?.CommandOwner != this) return false;
            var control = playback.Control;
            for (int i = firstPending; i < pending.Count; i++)
            {
                var command = pending[i];
                if (command.Operation == CharacterActionOperation.EndPlayback && command.Playback == playback)
                    control.Change(command.At, command.Fade, command.Release, command.Time, out _, out _);
            }
            if (!control.Change(at, fade, releaseAtEnd, now, out _, out _)) return false;
            Queue(new CharacterActionCommand(++nextSequence, CharacterActionOperation.EndPlayback, default, now,
                playback, at, fade, releaseAtEnd), enqueue);
            return true;
        }

        // 顺序交付只推进队首；跨批撤回可单独摘除，已交付前缀在合适时一次回收。
        internal bool Consume(long sequence)
        {
            for (int index = firstPending; index < pending.Count; index++)
            {
                if (pending[index].Sequence > sequence) return false;
                if (pending[index].Sequence != sequence) continue;
                if (index != firstPending) pending.RemoveAt(index);
                else
                {
                    pending[firstPending++] = default;
                    if (firstPending == pending.Count || firstPending >= 64 && firstPending >= pending.Count / 2)
                    {
                        pending.RemoveRange(0, firstPending);
                        firstPending = 0;
                    }
                }
                return true;
            }
            return false;
        }

        // 只撤销按旧模块规则受理的新申请和权重更新，同素材换规则也须重新申请。
        internal void DiscardModuleRequests(HashSet<string> changedKeys)
        {
            if (changedKeys.Count == 0) return;
            int kept = firstPending;
            for (int i = firstPending; i < pending.Count; i++)
            {
                var command = pending[i];
                if (command.Operation == CharacterActionOperation.EndPlayback || command.Operation == CharacterActionOperation.Withdraw ||
                    !changedKeys.Contains(command.Request.SemanticKey))
                {
                    pending[kept++] = command;
                    continue;
                }
                if (command.Operation == CharacterActionOperation.PlayOnce)
                    Close(command.Playback, CharacterPlaybackEndSource.ModuleRemoved);
            }
            pending.RemoveRange(kept, pending.Count - kept);
        }

        // 记录读批真正交给组合器的动作归属和持续更新资格。
        internal void Activated(string key, long instanceId, bool held) => active[key] = (instanceId, held);

        // 只结束仍由该实例占用的动作归属。
        internal void Ended(string key, long instanceId)
        {
            if (active.TryGetValue(key, out var current) && current.instance == instanceId) active.Remove(key);
        }

        // 对未起播预约及失效素材按实际起播事实结算唯一回执。
        internal void Close(CharacterActionPlayback playback, CharacterPlaybackEndSource source)
        {
            if (playback.QueueEnd(playback.HasStarted ? CharacterActionPlaybackStatus.Interrupted : CharacterActionPlaybackStatus.Withdrawn, source))
                PublishEnd(playback);
        }

        // 同时公布读批结束与尚未交付即失效的回执，按真实结束边沿递增版本。
        internal void PublishEnd(CharacterActionPlayback playback, CharacterPlaybackEndSource discarded = CharacterPlaybackEndSource.None)
        {
            if (!playback.PublishEnd(discarded)) return;
            playback.CommandOwner = null;
            PublishedEndVersion++;
#if UNITY_EDITOR
            History?.Record(playback);
#endif
        }
    }
}
