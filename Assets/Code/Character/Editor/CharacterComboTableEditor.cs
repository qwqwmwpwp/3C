using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace ThreeC.CharacterBehavior
{
    // 编辑四招各自的路线与三段秒数，可从对应角色的播放库读取片长。
    [CustomEditor(typeof(CharacterComboTable)), CanEditMultipleObjects]
    internal sealed class CharacterComboTableEditor : Editor
    {
        internal const string MixedValue = "多个值";
        internal const string SecondsFormat = "0.00#";

        private CharacterProfile sourceRole;
        private string clipIssue;

        // 使用序列化属性编辑原资产，支持撤销、多选与路线数组增删。
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            var table = serializedObject.FindProperty(nameof(CharacterComboTable.Data));
            Draw(table, nameof(CharacterAttackTable.BlockedMovementPhases), "禁止普通移动的阶段");
            Draw(table, nameof(CharacterAttackTable.DashInterruptPhases), "允许突进打断的阶段");
            Draw(table, nameof(CharacterAttackTable.Openers), "起手路线");
            sourceRole = (CharacterProfile)EditorGUILayout.ObjectField(new GUIContent("动画来源角色",
                "留空时使用唯一引用该表的角色配置；独立表或共用表可指定所需的角色配置。"), sourceRole, typeof(CharacterProfile), false);
            (CharacterAttackMove move, bool bake) request = default;
            DrawAttack(table, CharacterAttackMove.LightOne, "轻击一", ref request);
            DrawAttack(table, CharacterAttackMove.LightTwo, "轻击二", ref request);
            DrawAttack(table, CharacterAttackMove.Heavy, "重击", ref request);
            DrawAttack(table, CharacterAttackMove.SkillTwo, "技能二", ref request);
            serializedObject.ApplyModifiedProperties();
            if (request.move != CharacterAttackMove.None) clipIssue = ApplyClipData(request.move, request.bake);
            if (clipIssue != null) EditorGUILayout.HelpBox(clipIssue, MessageType.Warning);
        }

        // 在具名招式内编辑通用参数，只有技能字段具备冷却时间。
        private static void DrawAttack(SerializedProperty table, CharacterAttackMove move, string label,
            ref (CharacterAttackMove move, bool bake) request)
        {
            var slot = table.FindPropertyRelative(move.ToString());
            slot.isExpanded = EditorGUILayout.Foldout(slot.isExpanded, label, true);
            if (!slot.isExpanded) return;
            using (new EditorGUI.IndentLevelScope())
            {
                Draw(slot, nameof(CharacterAttackDefinition.Name), "显示名称");
                var animation = Draw(slot, nameof(CharacterAttackDefinition.AnimationDurationSeconds), "动画持续时间（秒）");
                if (GUILayout.Button("使用片段原长")) request = (move, false);
                if (!animation.hasMultipleDifferentValues && (!(animation.floatValue > 0f) || float.IsInfinity(animation.floatValue)))
                    EditorGUILayout.HelpBox("动画持续时间必须是大于零的有限秒数。", MessageType.Warning);
                Draw(slot, nameof(CharacterAttackDefinition.EntryBlendSeconds), "进入缓入（秒）");
                Draw(slot, nameof(CharacterAttackDefinition.ActiveSeconds), "主体持续（秒）");
                Draw(slot, nameof(CharacterAttackDefinition.RecoverySeconds), "后摇淡出（秒）");
                var (seconds, mixed, valid) = ReadDuration(slot);
                EditorGUILayout.LabelField("状态总时长（秒）", mixed ? MixedValue : valid ? seconds.ToString(SecondsFormat) : "时长无效");
                Draw(slot, nameof(CharacterAttackDefinition.ForwardMotion), "前移");
                if (GUILayout.Button("从绑定动画生成前移曲线")) request = (move, true);
                if (move == CharacterAttackMove.SkillTwo)
                    Draw(slot, nameof(CharacterSkillAttackSettings.CooldownSeconds), "技能冷却（秒）");
                Draw(slot, nameof(CharacterAttackDefinition.Links), "后续路线");
            }
        }

        // 从本次编辑的三段时长计算状态时钟，并识别多选差异和不可执行的时长。
        internal static (float seconds, bool mixed, bool valid) ReadDuration(SerializedProperty slot)
        {
            var entry = slot.FindPropertyRelative(nameof(CharacterAttackDefinition.EntryBlendSeconds));
            var active = slot.FindPropertyRelative(nameof(CharacterAttackDefinition.ActiveSeconds));
            var recovery = slot.FindPropertyRelative(nameof(CharacterAttackDefinition.RecoverySeconds));
            float seconds = entry.floatValue + active.floatValue + recovery.floatValue;
            bool mixed = entry.hasMultipleDifferentValues || active.hasMultipleDifferentValues || recovery.hasMultipleDifferentValues;
            bool valid = entry.floatValue >= 0f && active.floatValue > 0f && recovery.floatValue >= 0f && !float.IsInfinity(seconds);
            return (seconds, mixed, valid);
        }

        // 先解析并采样所有选中的攻击表，整组成功后再作为一次撤销操作写入。
        private string ApplyClipData(CharacterAttackMove move, bool bake)
        {
            var profiles = new List<CharacterProfile>();
            if (!sourceRole)
                foreach (string guid in AssetDatabase.FindAssets("t:CharacterProfile"))
                    profiles.Add(AssetDatabase.LoadAssetAtPath<CharacterProfile>(AssetDatabase.GUIDToAssetPath(guid)));

            var data = new (float seconds, float distance, AnimationCurve curve)[targets.Length];
            for (int i = 0; i < targets.Length; i++)
            {
                var table = (CharacterComboTable)targets[i];
                var role = sourceRole;
                if (!role)
                {
                    foreach (var candidate in profiles)
                    {
                        if (!candidate || candidate.AttackTable != table.Data) continue;
                        if (role) return $"{table.name} 由多个角色共用，请选择片长来源角色。";
                        role = candidate;
                    }
                    if (!role) return $"{table.name} 未绑定角色，请选择片长来源角色。";
                }
                if (!CharacterComboAnimationValidation.TryAttackClip(role, move, out var clip, out string issue))
                    return $"{role.name} / {issue}";
                var definition = table.Data?.Find((int)move);
                if (definition == null) return $"{table.name} 缺少所选招式。";
                data[i].seconds = clip.length;
                if (!bake) continue;

                // 曲线横轴采用招式实际播放秒数；三段状态由作者决定。
                if (!definition.IsUsable || !definition.HasValidAnimationDuration ||
                    definition.AnimationDurationSeconds > definition.Duration + 0.000001f)
                    return $"{table.name} 的完整播放区间超出有效状态时长，请先调整该招时序。";
                data[i].seconds = Mathf.Min(definition.Duration, definition.AnimationDurationSeconds);
                try
                {
                    data[i].curve = CharacterMotionPoseSampler.BakeForwardCurve(role.EffectivePlayback.BakedAvatar,
                        clip, out data[i].distance);
                }
                catch (Exception e) { return $"{role.name} / {e.Message}"; }
            }

            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(bake ? "生成攻击前移曲线" : "使用攻击片段原长");
            for (int i = 0; i < targets.Length; i++)
            {
                using var asset = new SerializedObject(targets[i]);
                var slot = asset.FindProperty(nameof(CharacterComboTable.Data)).FindPropertyRelative(move.ToString());
                if (bake)
                {
                    var motion = slot.FindPropertyRelative(nameof(CharacterAttackDefinition.ForwardMotion));
                    motion.FindPropertyRelative("startSeconds").floatValue = 0f;
                    motion.FindPropertyRelative("endSeconds").floatValue = data[i].seconds;
                    motion.FindPropertyRelative("distance").floatValue = data[i].distance;
                    motion.FindPropertyRelative("curve").animationCurveValue = data[i].curve;
                }
                else slot.FindPropertyRelative(nameof(CharacterAttackDefinition.AnimationDurationSeconds)).floatValue = data[i].seconds;
                asset.ApplyModifiedProperties();
            }
            Undo.CollapseUndoOperations(group);
            return null;
        }

        // 用中文标签绘制完整字段并返回本次编辑后的值。
        private static SerializedProperty Draw(SerializedProperty parent, string field, string label)
        {
            var value = parent.FindPropertyRelative(field);
            EditorGUILayout.PropertyField(value, new GUIContent(label), true);
            return value;
        }
    }

    // 在原生可排序的后续路线中展示触发生效的字段与状态时间。
    [CustomPropertyDrawer(typeof(CharacterAttackLink))]
    internal sealed class CharacterAttackLinkDrawer : PropertyDrawer
    {
        private const string LinkElementPath = "." + nameof(CharacterAttackDefinition.Links) + ".Array.data[";

        private static readonly GUIContent TriggerLabel = new GUIContent("触发方式");
        private static readonly GUIContent ToLabel = new GUIContent("目标招式");
        private static readonly GUIContent OpeningLabel = new GUIContent("起手移动条件");
        private static readonly GUIContent ButtonLabel = new GUIContent("按键");
        private static readonly GUIContent StartLabel = new GUIContent("开放接续进度（0～1）");
        private static readonly GUIContent EndLabel = new GUIContent("关闭输入进度（0～1）");
        private static readonly GUIContent EarlyLabel = new GUIContent("提前输入（秒）");
        private static readonly GUIContent TimeLabel = new GUIContent("定时触发进度（0～1）");

        // 按触发类型为可编辑字段与对应的秒数预留行高。
        public override float GetPropertyHeight(SerializedProperty property, GUIContent label)
        {
            float line = EditorGUIUtility.singleLineHeight;
            if (!property.isExpanded) return line;

            var trigger = property.FindPropertyRelative(nameof(CharacterAttackLink.Trigger));
            int extraRows = ReadTrigger(trigger) switch
            {
                CharacterAttackTrigger.Input => 6,
                CharacterAttackTrigger.Time => 2,
                CharacterAttackTrigger.Completed => 1,
                _ => trigger.hasMultipleDifferentValues ? 1 : 0
            };
            return line + (3 + extraRows) * (line + EditorGUIUtility.standardVerticalSpacing);
        }

        // 用原生属性编辑当前路线，混选触发类型时只画各类型共有的字段。
        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            using (new EditorGUI.PropertyScope(position, label, property))
            {
                position.height = EditorGUIUtility.singleLineHeight;
                string path = property.propertyPath;
                int index = path.LastIndexOf('[');
                string title = index >= 0 && int.TryParse(path.Substring(index + 1, path.Length - index - 2), out int number)
                    ? $"路线 {number + 1}" : "路线";
                bool expanded = property.isExpanded;
                property.isExpanded = EditorGUI.Foldout(position, property.isExpanded, title, true);
                if (!expanded || !property.isExpanded) return;

                using (new EditorGUI.IndentLevelScope())
                {
                    var triggerProperty = property.FindPropertyRelative(nameof(CharacterAttackLink.Trigger));
                    var trigger = ReadTrigger(triggerProperty);
                    using (var change = new EditorGUI.ChangeCheckScope())
                    {
                        EditorGUI.PropertyField(NextRow(ref position), triggerProperty, TriggerLabel);
                        // 触发类型改动后，下一次布局再按新类型分配行高。
                        if (change.changed) return;
                    }

                    DrawField(ref position, property, nameof(CharacterAttackLink.To), ToLabel);
                    DrawField(ref position, property, nameof(CharacterAttackLink.OpeningCondition), OpeningLabel);
                    switch (trigger)
                    {
                        case CharacterAttackTrigger.Input:
                            DrawInput(ref position, property);
                            break;
                        case CharacterAttackTrigger.Time:
                            DrawTime(ref position, property);
                            break;
                        case CharacterAttackTrigger.Completed:
                            DrawCompleted(ref position, property);
                            break;
                        case null:
                            EditorGUI.LabelField(NextRow(ref position), "路线时间（秒）", CharacterComboTableEditor.MixedValue);
                            break;
                    }
                }
            }
        }

        // 读取所有选中路线共有的触发类型。
        private static CharacterAttackTrigger? ReadTrigger(SerializedProperty property) =>
            property.hasMultipleDifferentValues ? null : (CharacterAttackTrigger)property.intValue;

        // 编辑按键窗口，并按运行时算法展示最早缓存时间和接续区间。
        private static void DrawInput(ref Rect position, SerializedProperty property)
        {
            DrawField(ref position, property, nameof(CharacterAttackLink.Button), ButtonLabel);
            var start = DrawField(ref position, property, nameof(CharacterAttackLink.LinkStart), StartLabel);
            var end = DrawField(ref position, property, nameof(CharacterAttackLink.LinkEnd), EndLabel);
            var early = DrawField(ref position, property, nameof(CharacterAttackLink.EarlySeconds), EarlyLabel);
            var link = new CharacterAttackLink
            {
                LinkStart = start.floatValue,
                LinkEnd = end.floatValue,
                EarlySeconds = early.floatValue
            };
            var (seconds, mixed, valid) = ReadOwnerDuration(property);
            string issue = TimingIssue(mixed, valid,
                start.hasMultipleDifferentValues || end.hasMultipleDifferentValues || early.hasMultipleDifferentValues,
                link.HasValidWindow, "窗口无效");
            string earliestText = issue;
            string windowText = issue;
            if (issue == null)
            {
                link.GetInputWindow(seconds, out var earliest, out float open, out float close);
                const string format = CharacterComboTableEditor.SecondsFormat;
                earliestText = earliest.ToString(format);
                windowText = $"{open.ToString(format)} ～ {close.ToString(format)}";
            }
            EditorGUI.LabelField(NextRow(ref position), "最早缓存（秒）", earliestText);
            EditorGUI.LabelField(NextRow(ref position), "实际接续窗口（秒）", windowText);
        }

        // 编辑定时进度，并按照状态时钟显示定时触发的秒数。
        private static void DrawTime(ref Rect position, SerializedProperty property)
        {
            var start = DrawField(ref position, property, nameof(CharacterAttackLink.LinkStart), TimeLabel);
            var link = new CharacterAttackLink { LinkStart = start.floatValue };
            var (seconds, mixed, valid) = ReadOwnerDuration(property);
            string issue = TimingIssue(mixed, valid, start.hasMultipleDifferentValues, link.HasValidTime, "进度无效");
            EditorGUI.LabelField(NextRow(ref position), "实际触发时间（秒）",
                issue ?? link.TriggerSeconds(seconds).ToString(CharacterComboTableEditor.SecondsFormat));
        }

        // 显示状态自然完成的秒数。
        private static void DrawCompleted(ref Rect position, SerializedProperty property)
        {
            var (seconds, mixed, valid) = ReadOwnerDuration(property);
            string issue = TimingIssue(mixed, valid, false, true, null);
            EditorGUI.LabelField(NextRow(ref position), "状态完成（秒）", issue ?? seconds.ToString(CharacterComboTableEditor.SecondsFormat));
        }

        // 从路线数组的持有招式读取三段时长，包括本帧尚未提交的字段编辑。
        private static (float seconds, bool mixed, bool valid) ReadOwnerDuration(SerializedProperty property)
        {
            string path = property.propertyPath;
            int end = path.LastIndexOf(LinkElementPath, StringComparison.Ordinal);
            if (end < 0) return default;

            var owner = property.serializedObject.FindProperty(path.Substring(0, end));
            return owner == null ? default : CharacterComboTableEditor.ReadDuration(owner);
        }

        // 为混选或无效的时间参数提供可读的状态。
        private static string TimingIssue(bool mixedDuration, bool validDuration, bool mixedRoute, bool validRoute, string invalidRoute)
        {
            if (mixedDuration || mixedRoute) return CharacterComboTableEditor.MixedValue;
            if (!validDuration) return "时长无效";
            return validRoute ? null : invalidRoute;
        }

        // 在路线下一行绘制一个可编辑的序列化字段。
        private static SerializedProperty DrawField(ref Rect position, SerializedProperty property, string field, GUIContent label)
        {
            var value = property.FindPropertyRelative(field);
            EditorGUI.PropertyField(NextRow(ref position), value, label);
            return value;
        }

        // 将绘制位置推进到下一行。
        private static Rect NextRow(ref Rect position)
        {
            position.y += position.height + EditorGUIUtility.standardVerticalSpacing;
            return position;
        }
    }
}
