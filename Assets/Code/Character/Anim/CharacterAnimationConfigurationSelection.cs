using System.Collections.Generic;
using UnityEngine;

namespace ThreeC.CharacterBehavior
{
    // 管理宿主的模块选择和资源版本，校验成功后才替换已安装的配置。
    internal sealed class CharacterAnimationConfigurationSelection
    {
        private CharacterModuleSelection installedSelection, pendingSelection;
        internal bool RefreshContents;
        private CharacterAnimationConfig configurationSource;
        internal CharacterConfigurationRejection Rejection;
        private int boundConfigRevision;
        internal CharacterAnimationConfiguration Bound;
        internal CharacterModuleSelection Current => pendingSelection ?? installedSelection;

        /// <summary>替换此角色的模块集合。可传单个模块、嵌套组合或空集合。校验失败时保留当前装配；
        /// 变更在下一次动画采集前生效，传入相同模块会重新读取其配置及匹配数据。
        /// 切换播放库或重新烘焙播放索引和遮罩后，需重新启用此组件以重建播放图。</summary>
        internal bool Replace(AnimationModule[] roots, CharacterAnimationConfig config, Object owner)
        {
            if (roots == null) return false;
            return SelectModules(new List<AnimationModule>(roots), new HashSet<AnimationModule>(), true, config, owner);
        }

        /// <summary>启用或停用一个模块或子组合。停用一个组合时，其他分支仍引用的子模块会保留。</summary>
        internal bool SetEnabled(AnimationModule module, bool enabled, CharacterAnimationConfig config, Object owner)
        {
            if (!module) return false;
            var selection = pendingSelection ?? installedSelection;
            var roots = selection == null ? new List<AnimationModule>() : new List<AnimationModule>(selection.Roots);
            if (selection == null && config && config.Modules) roots.Add(config.Modules);
            var excluded = selection == null ? new HashSet<AnimationModule>() : new HashSet<AnimationModule>(selection.Excluded);
            if (selection != null && enabled && selection.Assembly.Contains(module)) return true;
            if (!enabled && excluded.Contains(module)) return true;
            if (enabled)
            {
                excluded.Remove(module);
                if (!AnimationModuleAssembly.Includes(roots, excluded, module)) roots.Add(module);
            }
            else excluded.Add(module);
            return SelectModules(roots, excluded, false, config, owner);
        }

        // 验证本角色的新模块集合，在下一次动画采集前安装。
        private bool SelectModules(List<AnimationModule> roots, HashSet<AnimationModule> excluded, bool refreshContents,
            CharacterAnimationConfig source, Object owner)
        {
            if (Bound != null && source == configurationSource && source && source.PlaybackLibrary != Bound.PlaybackLibrary)
            {
                Debug.LogWarning(AnimationModuleChanges.PlaybackLibraryChanged, owner);
                return false;
            }
            try { pendingSelection = new CharacterModuleSelection(roots, excluded); }
            catch (System.ArgumentException error) { Debug.LogWarning(error.Message, owner); return false; }
            RefreshContents |= refreshContents;
            return true;
        }

        // 提取本次待安装选择，留存上一次已接受的配置。
        internal CharacterModuleSelection Take(out bool requested, out bool refresh)
        {
            requested = pendingSelection != null;
            var selection = pendingSelection ?? installedSelection;
            refresh = RefreshContents;
            pendingSelection = null;
            RefreshContents = false;
            return selection;
        }

        // 记录成功安装的来源、版本与模块选择。
        internal void Accept(CharacterAnimationConfig source, CharacterAnimationConfiguration next, CharacterModuleSelection selection)
        {
            installedSelection = selection;
            Bound = next;
            configurationSource = source;
            boundConfigRevision = source.Revision;
            Rejection = null;
        }

        // 核对当前角色搜索范围的绑定版本，供采集与延后提交共同使用。
        private bool GroundBindingsChanged => Bound?.SearchLibraries != null &&
            !Bound.SearchLibraries.Current(configurationSource ? configurationSource.GroundBindings : null);

        // 只有切换有效的配置来源才要求停止当前提交；同一装配的修订等待下一次处理。
        internal bool RequiresReplacement(CharacterAnimationConfig config) =>
            !ReferenceEquals(configurationSource, config) && (Rejection == null || !ReferenceEquals(Rejection.Source, config));

        // 核对选定的表现资产、版本和地面库绑定是否需要重新装配。
        private bool ConfigurationChanged(CharacterAnimationConfig source) => source != configurationSource || GroundBindingsChanged ||
            source && Bound != null && (source.Revision != boundConfigRevision || source.PoseStrategy != Bound.PoseStrategy);

        // 重试已经修复的配置，并区分重建播放图与刷新模块内容。
        internal bool ShouldApply(CharacterAnimationConfig source, Animator animator, bool bound, out bool replace)
        {
            if (Rejection != null && Rejection.Changed(source, animator))
            {
                if (ReferenceEquals(Rejection.Source, source)) pendingSelection ??= Rejection.Selection;
                RefreshContents = true;
                Rejection = null;
            }
            replace = !bound || !ReferenceEquals(configurationSource, source);
            if (!replace && ConfigurationChanged(source)) RefreshContents = true;
            return pendingSelection != null || (replace || RefreshContents) && Rejection == null;
        }
    }
}
