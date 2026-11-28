using System;
using UnityEngine;

namespace ThreeC.CharacterBehavior
{
    // 从角色的表现映射和实际播放库解析攻击片段，供检查与时长编辑共用。
    internal static class CharacterComboAnimationValidation
    {
        // 核对角色的攻击表、动作键和最终装配的单次播放状态。
        internal static void Check(CharacterProfile role, Action<string> report)
        {
            var table = role.AttackTable;
            CharacterComboValidation.CheckTable(table, report);
            if (!TryBind(role, out var animation, out string issue))
            {
                report(issue);
                return;
            }

            var mappings = role.AnimationActions;
            foreach (CharacterAttackMove move in Enum.GetValues(typeof(CharacterAttackMove)))
                if (move != CharacterAttackMove.None && table?.Find((int)move) != null &&
                    string.IsNullOrWhiteSpace(mappings.FindAttackAction((int)move)))
                    report($"缺少状态 {(int)move} 的单次攻击动画映射。");

            foreach (var row in mappings.Mappings)
            {
                if (row == null || row.BehaviorId != CharacterBehaviorId.Attack) continue;
                if (!row.HasValidTrigger) report("攻击动画映射缺少有效的触发动作键。");
                if (row.IsAttackState && table?.Find(row.AttackStateId) == null)
                    report($"攻击动画映射引用了缺失的状态 {row.AttackStateId}。");
                if (row.IsAttackState)
                {
                    if (!TryClip(animation, row.EntryAction, out _, out issue)) report(issue);
                }
                else if (!string.IsNullOrWhiteSpace(row.EntryAction) && FindAction(animation, row.EntryAction) == null)
                    report($"攻击动画映射引用了缺失的动作 {row.EntryAction}。");
                if (!string.IsNullOrWhiteSpace(row.HoldAction) && FindAction(animation, row.HoldAction) == null)
                    report($"攻击动画映射引用了缺失的动作 {row.HoldAction}。");
            }
        }

        // 按运行时映射解析唯一的攻击片段，供编辑器读取片长和生成曲线。
        internal static bool TryAttackClip(CharacterProfile role, CharacterAttackMove move, out AnimationClip selected, out string issue)
        {
            selected = null;
            if (!TryBind(role, out var animation, out issue)) return false;
            foreach (var row in role.AnimationActions.Mappings)
            {
                if (row?.IsAttackState != true || row.AttackStateId != (int)move) continue;
                if (!TryClip(animation, row.EntryAction, out var clip, out issue)) return false;
                if (selected && selected != clip)
                {
                    issue = $"状态 {(int)move} 映射了多个不同片段，无法确定唯一素材。";
                    return false;
                }
                selected = clip;
            }
            if (!selected)
            {
                issue = $"缺少状态 {(int)move} 的单次攻击动画映射。";
                return false;
            }
            return true;
        }

        // 按角色真实的动画模块与播放库装配编辑器只读配置。
        private static bool TryBind(CharacterProfile role, out CharacterAnimationConfiguration animation, out string issue)
        {
            animation = null;
            issue = null;
            if (!role.AnimationActions || !role.AnimationConfig)
            {
                issue = "角色缺少行为动画映射或动画表现配置。";
                return false;
            }
            try { animation = role.AnimationConfig.Bind(new CharacterModelBindings()); }
            catch (ArgumentException error) { issue = error.Message; return false; }
            if (animation != null) return true;
            issue = "无法装配角色动画表现配置。";
            return false;
        }

        // 按运行时采用的首个动作键配置定位播放状态。
        private static CharacterAnimationActionSettings FindAction(CharacterAnimationConfiguration animation, string key) =>
            string.IsNullOrWhiteSpace(key) || animation.Actions == null ? null :
                Array.Find(animation.Actions, action => action != null && action.Key == key);

        // 查询播放库中可以正向播放的非循环单片段。
        private static bool TryClip(CharacterAnimationConfiguration animation, string key, out AnimationClip clip, out string issue)
        {
            clip = null;
            issue = null;
            var action = FindAction(animation, key);
            if (action == null)
            {
                issue = $"缺少攻击动作 {key}。";
                return false;
            }
            var states = animation.PlaybackLibrary ? animation.PlaybackLibrary.Playback?.States : null;
            var state = states == null ? null : Array.Find(states, item => item != null && item.Path == action.StateName);
            if (state == null || !state.Clip || state.Blend.Second || state.Clip.isLooping ||
                !(state.Clip.length > 0f) || !(state.Speed > 0f) || action.IsMotionOverride)
            {
                issue = $"动作 {key} 的播放库状态 {action.StateName} 需要可正向播放的非循环单片段。";
                return false;
            }
            clip = state.Clip;
            return true;
        }
    }
}
