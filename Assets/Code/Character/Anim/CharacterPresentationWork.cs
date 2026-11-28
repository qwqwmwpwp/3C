using UnityEngine;

namespace ThreeC.CharacterBehavior
{
    // 隔离单个角色封存后参与规划的输入、试选结果和固定步前缀。
    internal struct CharacterPresentationWork
    {
        internal CharacterPresentationInput Input { get; private set; }
        internal CharacterPlaybackObservation Observed;
        internal bool Pending { get; private set; }
        internal int CoveredSteps { get; private set; }
        internal int SourceFrame { get; }
        internal CharacterPlaybackFrameStep SourceTime { get; }
        internal bool StepsConsumed { get; private set; }
        internal bool DeferSelection;
        private int stateVersion, simulationVersion;
        private Avatar avatar;

        // 固定本批次可消费的固定步前缀与采集时的角色、模型代次。
        internal CharacterPresentationWork(in CharacterPresentationInput input, int steps, int sourceFrame,
            in CharacterPlaybackFrameStep sourceTime, int state, int simulation, Avatar avatar)
        {
            this = default;
            Input = input;
            SourceFrame = sourceFrame;
            SourceTime = sourceTime;
            CoveredSteps = steps;
            stateVersion = state;
            simulationVersion = simulation;
            this.avatar = avatar;
            Pending = true;
        }

        // 判断批次是否仍属于当前角色状态和模型。
        internal bool Matches(int state, int simulation, Avatar currentAvatar) =>
            Pending && stateVersion == state && simulationVersion == simulation && avatar == currentAvatar;

        // 标记该前缀已经开始交接，撤批或重选不能重复推进。
        internal void ClaimSteps() => StepsConsumed = true;

        // 标记批次已进入最终下发，保留输入直至播放和 IK 完成交接。
        internal void BeginApply() => Pending = false;
    }
}
