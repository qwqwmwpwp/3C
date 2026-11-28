namespace ThreeC.CharacterBehavior
{
    /// <summary>由纯裁决输入维持的举盾示例。共存、限速及打断规则由创建方决定。</summary>
    public sealed class CharacterGuardBehavior : CharacterBehavior
    {
        // 持续按住举盾键时允许申请持物。
        protected override CharacterBehaviorRejectReason CheckRequest(CharacterBehaviorContext context) =>
            context.Input.GuardHeld ? CharacterBehaviorRejectReason.None : CharacterBehaviorRejectReason.StateCondition;

        // 松开举盾键时归还持物许可。
        public override bool ShouldContinue(CharacterBehaviorContext context) => context.Input.GuardHeld;
    }
}
