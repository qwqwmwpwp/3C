using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace ThreeC.CharacterBehavior
{
    // 读取源片段的命名曲线，并选取业务使用的播放曲线。
    internal static class CharacterClipLibraryBaker
    {
        // 导入曲线用归一化相位，动画资源自带的根 Animator 曲线以秒为时间。
        internal static CharacterClipCurves ReadCurves(AnimationClip clip)
        {
            var curves = new List<CharacterClipCurve>();
            var names = new HashSet<string>(StringComparer.Ordinal);
            var importer = AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(clip)) as ModelImporter;
            var source = importer == null ? null : Array.Find(importer.clipAnimations, item => item.name == clip.name);
            if (source != null)
            {
                foreach (var item in source.curves ?? Array.Empty<ClipAnimationInfoCurve>())
                    if (!string.IsNullOrWhiteSpace(item.name) && item.curve != null && names.Add(item.name))
                        curves.Add(new CharacterClipCurve { Name = item.name, Curve = item.curve });
            }
            foreach (var binding in AnimationUtility.GetCurveBindings(clip))
            {
                if (binding.path.Length != 0 || binding.type != typeof(Animator) || names.Contains(binding.propertyName)) continue;
                var native = AnimationUtility.GetEditorCurve(clip, binding);
                if (native != null && names.Add(binding.propertyName))
                    curves.Add(new CharacterClipCurve { Name = binding.propertyName, InSeconds = true, Curve = native });
            }
            return new CharacterClipCurves { Clip = clip, Curves = curves.ToArray() };
        }

        // 按动画曲线原名合并足部默认曲线与数据组声明。
        internal static HashSet<string> PlaybackCurveNames(CharacterMotionGroups groups)
        {
            var names = new HashSet<string>(StringComparer.Ordinal)
            {
                CharacterFootSampler.LeftCurve, CharacterFootSampler.RightCurve,
                CharacterFootSampler.LeftContactCurve, CharacterFootSampler.RightContactCurve
            };
            foreach (string name in groups?.AdditionalPlaybackCurves ?? Array.Empty<string>())
                if (!string.IsNullOrWhiteSpace(name)) names.Add(name);
            return names;
        }

        // 保留每个片段及其曲线顺序，报告整库未提供的游戏曲线。
        internal static CharacterClipCurves[] PublishCurves(CharacterMotionGroups groups,
            IEnumerable<CharacterClipCurves> sources, Action<string> warn)
        {
            var names = PlaybackCurveNames(groups);
            var missing = new HashSet<string>(names, StringComparer.Ordinal);
            var published = new List<CharacterClipCurves>();
            foreach (var source in sources)
            {
                var curves = Array.FindAll(source.Curves, curve => names.Contains(curve.Name));
                foreach (var curve in curves)
                    if (curve.Curve.length > 0) missing.Remove(curve.Name);
                published.Add(new CharacterClipCurves { Clip = source.Clip, Curves = curves });
            }
            foreach (string name in missing) warn(MissingCurveMessage(groups, name));
            return published.ToArray();
        }

        // 为烘焙和审计统一缺少整库曲线时的消息。
        internal static string MissingCurveMessage(CharacterMotionGroups groups, string name) =>
            $"{groups.name}：所有源片段均缺少游戏曲线 {name}。";
    }
}
