using UnityEditor;
using UnityEngine;

namespace ThreeC.CharacterBehavior
{
    // 独立模块编辑逻辑候选规则和权重，角色配置显示各搜索库的评分路径。
    [CustomEditor(typeof(MotionMatchModule))]
    internal sealed class GroundMatchModuleInspector : Editor
    {
        // 编辑共享模块并提示角色绑定的查看位置。
        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();
            EditorGUILayout.HelpBox("在角色的动画表现配置中查看各搜索库的有效评分参数、联合评分限制和回退原因。", MessageType.Info);
        }

        // 在角色上下文中核对显式搜索库和回退原因，并绘制相应评分字段。
        internal static void DrawForCharacter(MotionMatchModule match, CharacterAnimationConfig config)
        {
            EditorGUILayout.LabelField("地面匹配", EditorStyles.boldLabel);
            using (new EditorGUI.DisabledScope(true))
                EditorGUILayout.ObjectField("共享匹配模块", match, typeof(MotionMatchModule), false);
            var library = config.PlaybackLibrary;
            if (!library) return;
            using var module = new SerializedObject(match);
            string playbackIssue = library.ValidatePlayback();
            bool configured = match.MatchingEnabled;
            var libraries = new GroundSearchLibraries(library, config.GroundBindings, snapshotSamples: false);
            if (libraries.BindingIssue != null) EditorGUILayout.HelpBox(libraries.BindingIssue, MessageType.Error);
            foreach (string issue in libraries.GroupBindingIssues()) EditorGUILayout.HelpBox(issue, MessageType.Warning);
            bool usable = false;
            if (!configured)
                EditorGUILayout.HelpBox("当前使用常规步态规则，匹配评分未启用。", MessageType.Info);
            if (playbackIssue != null)
                EditorGUILayout.HelpBox(playbackIssue, MessageType.Warning);
            for (int i = 0; i < libraries.Databases.Length; i++)
            {
                var layout = libraries.Layouts[i];
                usable |= libraries.TrackCounts[i] > 0;
                DrawLibrary(libraries.Databases[i], libraries.Names[i], libraries.Issues[i], layout, libraries.TrackCounts[i],
                    configured && playbackIssue == null);
            }
            if (configured && !usable)
                EditorGUILayout.HelpBox(libraries.Databases.Length == 0 ? GroundSearchLibraries.NoDeclaredLibraries :
                    "没有可播放的候选轨道，地面匹配将回退到常规步态。", MessageType.Warning);
            foreach (string issue in CharacterSearchLibraryAudit.IncompatiblePairs(libraries))
                EditorGUILayout.HelpBox(issue, MessageType.Info);
            foreach (string issue in CharacterSearchLibraryAudit.RuleIssues(match.candidates, libraries))
                EditorGUILayout.HelpBox(issue, MessageType.Warning);
            using (new EditorGUI.DisabledScope(!configured || !usable || playbackIssue != null))
                EditorGUILayout.PropertyField(module.FindProperty("costs"), new GUIContent("共享模块的接触、步频与刹停距离参数"), true);
            module.ApplyModifiedProperties();
        }

        // 展示指定来源库的可用轨道数、评分配置和退化原因。
        private static void DrawLibrary(CharacterMotionDatabase source, string name, string issue, GroundFeatureLayout layout,
            int trackCount, bool scoringEnabled)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(true))
                    EditorGUILayout.ObjectField(name, source, typeof(CharacterMotionDatabase), false);
                if (source && GUILayout.Button("定位", GUILayout.ExpandWidth(false))) EditorGUIUtility.PingObject(source);
            }
            if (issue != null) EditorGUILayout.HelpBox(issue, MessageType.Warning);
            if (trackCount == 0) return;
            var schema = source.Groups ? source.Groups.Schema : null;
            if (schema)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    using (new EditorGUI.DisabledScope(true))
                        EditorGUILayout.ObjectField("动作库特征布局", schema, typeof(GroundFeatureSchema), false);
                    if (GUILayout.Button("定位", GUILayout.ExpandWidth(false))) EditorGUIUtility.PingObject(schema);
                }
            }
            EditorGUILayout.HelpBox($"{trackCount} 条可播放轨道 · {layout.Status}。通道使用布局的权重和尺度，接触、步频与刹停距离使用模块中的用途权重和尺度。", MessageType.Info);
            DrawChannels(layout, scoringEnabled);
        }

        // 展示烘焙库共用的布局维度以及运行时评分直接读取的通道权重和尺度。
        private static void DrawChannels(GroundFeatureLayout layout, bool scoringEnabled)
        {
            EditorGUILayout.LabelField("布局评分通道", EditorStyles.boldLabel);
            for (int i = 0; i < layout.Channels.Length; i++)
            {
                var channel = layout.Channels[i];
                bool available = (layout.Available & (1u << i)) != 0;
                string status = !available ? "库未覆盖" : channel.Weight <= 0f ? "权重为零" :
                    scoringEnabled ? "可参与评分" : "匹配未启用";
                string name = $"{channel.Bone} {channel.Kind}";
                string label = $"{i + 1}. {name} ({channel.Time:G4} s)";
                EditorGUILayout.LabelField(label, $"Weight {channel.Weight:G6}    Scale {channel.Scale:G6}    {status}");
            }
            for (int i = 0; i < layout.PathChannels.Length; i++)
            {
                var c = layout.PathChannels[i];
                string requirement = c.Optional ? "辅助" : "必需";
                EditorGUILayout.LabelField($"轨迹 #{i} {c.Kind} @ {c.Time:G4}s",
                    $"{c.Uses} · {requirement} · Weight {c.Weight:G6}    Scale {c.Scale:G6}");
            }
        }
    }
}
