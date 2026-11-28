#if UNITY_EDITOR
using System;
using ThreeC.Player;

namespace ThreeC.CharacterBehavior
{
    // 校验攻击状态表的招式参数、起手路线与接续路线。
    internal static class CharacterComboValidation
    {
        // 检查四个固定状态的参数与路线，不读取动画资源。
        internal static void CheckTable(CharacterAttackTable table, Action<string> report)
        {
            if (table == null) { report("缺少攻击状态表。"); return; }
            foreach (CharacterAttackMove move in Enum.GetValues(typeof(CharacterAttackMove)))
            {
                if (move == CharacterAttackMove.None) continue;
                var definition = table.Find((int)move);
                if (definition == null) { report($"状态 {move} 缺少配置。"); continue; }
                if (string.IsNullOrWhiteSpace(definition.Name)) report($"状态 {move} 缺少显示名称。");
                if (!definition.IsUsable) report($"状态 {move} 的三段时长或技能冷却无效。");
                if (!definition.HasValidAnimationDuration)
                    report($"状态 {move} 的动画持续时间必须是大于零的有限秒数。");
                if (definition.ForwardMotion != null)
                {
                    definition.ForwardMotion.Invalidate();
                    definition.ForwardMotion.Capture(definition.Duration, out string issue);
                    if (issue != null) report($"状态 {move} 的前移已停用：{issue}");
                }
                CheckLinks(table, definition.Links, definition.Name, report);
            }
            CheckOpeners(table, report);
        }

        // 逐条检查起手目标、移动条件、按键及其与前序起手的重叠。
        private static void CheckOpeners(CharacterAttackTable table, Action<string> report)
        {
            var openers = table.Openers;
            if (openers == null) return;
            for (int i = 0; i < openers.Length; i++)
            {
                var opener = openers[i];
                string prefix = $"起手 第 {i + 1} 条路线";
                CheckRoute(table, opener.To, opener.OpeningCondition, prefix, report);
                CheckButton(opener.Button, prefix, report);
                for (int j = 0; j < i; j++)
                {
                    var earlier = openers[j];
                    if (earlier.Button != opener.Button || !Overlaps(earlier.OpeningCondition, opener.OpeningCondition)) continue;
                    report($"{prefix} 与第 {j + 1} 条按键条件重叠，优先采用首条可准入路线。");
                    break;
                }
            }
        }

        // 逐条检查接续目标、触发方式和各类型所需的时间及输入配置。
        private static void CheckLinks(CharacterAttackTable table, CharacterAttackLink[] links, string source, Action<string> report)
        {
            if (links == null) return;
            for (int i = 0; i < links.Length; i++)
            {
                var link = links[i];
                string prefix = $"{source} 第 {i + 1} 条路线";
                CheckRoute(table, link.To, link.OpeningCondition, prefix, report);
                if (!Enum.IsDefined(typeof(CharacterAttackTrigger), link.Trigger))
                    report($"{prefix} 的触发方式无效。");
                if (link.Trigger == CharacterAttackTrigger.Time && !link.HasValidTime) report($"{prefix} 的触发进度无效。");
                if (link.Trigger != CharacterAttackTrigger.Input) continue;
                CheckButton(link.Button, prefix, report);
                if (!link.HasValidWindow) report($"{prefix} 的输入窗口无效。");
                for (int j = 0; j < i; j++)
                {
                    var earlier = links[j];
                    if (earlier.Trigger != CharacterAttackTrigger.Input || earlier.Button != link.Button ||
                        earlier.LinkStart != link.LinkStart || earlier.LinkEnd != link.LinkEnd || earlier.EarlySeconds != link.EarlySeconds ||
                        !Overlaps(earlier.OpeningCondition, link.OpeningCondition)) continue;
                    report($"{prefix} 与第 {j + 1} 条按键条件重叠，优先采用首条可准入路线。");
                    break;
                }
            }
        }

        // 检查路线引用的招式定义与起手移动条件是否有效。
        private static void CheckRoute(CharacterAttackTable table, CharacterAttackMove target,
            CharacterComboOpeningCondition opening, string prefix, Action<string> report)
        {
            if (table.Find((int)target) == null) report($"{prefix} 的目标 {target} 没有对应的状态配置。");
            if (!Enum.IsDefined(typeof(CharacterComboOpeningCondition), opening)) report($"{prefix} 的首招条件无效。");
        }

        // 检查按键路线是否配置了实际可识别的攻击按键。
        private static void CheckButton(AttackButton button, string prefix, Action<string> report)
        {
            if (!AttackButtonPresses.IsValid(button)) report($"{prefix} 缺少有效按键。");
        }

        // 判断两条路线是否接受相同的起手移动分类。
        private static bool Overlaps(CharacterComboOpeningCondition first, CharacterComboOpeningCondition second) =>
            first == second || first == CharacterComboOpeningCondition.Any || second == CharacterComboOpeningCondition.Any;
    }
}
#endif
