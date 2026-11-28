namespace ThreeC.CharacterBehavior
{
    /// <summary>主线程一次行为裁决的结果。同一渲染帧内的先后转换按行为序号交付。</summary>
    public readonly struct CharacterBehaviorObservation
    {
        public CharacterBehaviorFrameResult Behavior { get; }
        public long FrameNumber => Behavior.FrameNumber;
        public float DeltaTime { get; }
        internal double Time { get; }
        internal CharacterInputSnapshot Input { get; }
        public int SimulationVersion { get; }

        // 保存本次裁决的输入、行为时间与连续性代次，供表现层同步选姿和重绑。
        internal CharacterBehaviorObservation(CharacterBehaviorFrameResult behavior, float deltaTime, int simulationVersion,
            double? time = null, CharacterInputSnapshot input = default)
        {
            Input = input;
            Behavior = behavior;
            DeltaTime = deltaTime;
            Time = time ?? behavior.StepStartTime + deltaTime;
            SimulationVersion = simulationVersion;
        }
    }
}
