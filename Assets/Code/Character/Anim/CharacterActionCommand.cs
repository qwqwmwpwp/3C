namespace ThreeC.CharacterBehavior
{
    // 区分新的持续实例与对已有实例的权重更新，避免在跨帧交接中复活动作。
    internal enum CharacterActionOperation
    {
        PlayOnce,
        Hold,
        Update,
        Withdraw,
        EndPlayback
    }

    // 记录一次已受理的动作及其角色时刻，读批只重放自己的命令。
    internal readonly struct CharacterActionCommand
    {
        internal readonly long Sequence;
        internal readonly CharacterActionOperation Operation;
        internal readonly CharacterAnimationRequest Request;
        internal readonly CharacterActionPlayback Playback;
        internal readonly double Time, At;
        internal readonly float? Fade;
        internal readonly bool Release;
        internal bool ControlsExistingAction => Operation == CharacterActionOperation.Update ||
            Operation == CharacterActionOperation.Withdraw || Operation == CharacterActionOperation.EndPlayback;

        // 连续更新只取同一持续实例的末值，按较晚时刻一次处理期间到期的预约。
        internal bool ReplacesWeight(in CharacterActionCommand previous) =>
            Operation == CharacterActionOperation.Update && previous.Operation == CharacterActionOperation.Update &&
            Request.SemanticKey == previous.Request.SemanticKey && Request.InstanceId == previous.Request.InstanceId && Time >= previous.Time;

        // 冻结该命令涉及的语义实例、播放参数与受理时刻。
        internal CharacterActionCommand(long sequence, CharacterActionOperation operation, CharacterAnimationRequest request,
            double time, CharacterActionPlayback playback = null, double at = 0d, float? fade = null, bool release = false)
        {
            Sequence = sequence;
            Operation = operation;
            Request = request;
            Time = time;
            Playback = playback;
            At = at;
            Fade = fade;
            Release = release;
        }

        // 在当前读批的原始位置交付命令，资源失效的预约按真实原因退出。
        internal void Apply(CharacterAnimationComposer composer, CharacterAnimationResourceCatalog resources, bool retainingActions = false)
        {
            if (!composer.Actions.Consume(Sequence)) return;
            switch (Operation)
            {
                case CharacterActionOperation.PlayOnce:
                    if (resources.ActionResources.ClipId(Request.SemanticKey) == Playback.ClipId)
                        composer.Schedule(Request, Playback);
                    else composer.Actions.Close(Playback, CharacterPlaybackEndSource.ResourceUnavailable);
                    break;
                case CharacterActionOperation.Hold:
                case CharacterActionOperation.Update:
                    if (retainingActions) composer.UpdateExisting(Request);
                    else if (resources.ActionResources.CanSubmit(Request.SemanticKey))
                        composer.Submit(Request, Time, Operation == CharacterActionOperation.Hold);
                    break;
                case CharacterActionOperation.Withdraw:
                    composer.Withdraw(Request.SemanticKey, Request.InstanceId, Time);
                    break;
                case CharacterActionOperation.EndPlayback:
                    composer.EndPlayback(Playback, At, Fade, Release, Time);
                    break;
            }
        }

        // 放弃尚未交付的写入；只有这个命令新建的单次句柄需要补发终态。
        internal void Discard(CharacterActionIngress actions, CharacterPlaybackEndSource source)
        {
            if (actions.Consume(Sequence) && Operation == CharacterActionOperation.PlayOnce)
                actions.Close(Playback, source);
        }
    }
}
