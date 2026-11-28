using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ThreeC.CharacterBehavior
{
    // 在播放模式的场景视图中绘制所选角色的实时预测、打断尾段与终点姿态。
    [InitializeOnLoad]
    internal static class CharacterForecastSceneView
    {
        private static readonly CharacterForecastTrail trail = new CharacterForecastTrail();
        private static CharacterBehaviorDriver driver;
        private static CharacterBehaviorAnimator binding;
        private static Animator model;
        private static CharacterForecastGhost ghost;
        private static bool transitioning;
        private static double nextPaint;

        // 注册场景视图绘制和播放模式资源的生命周期回调。
        static CharacterForecastSceneView()
        {
            SceneView.duringSceneGui += Draw;
            Selection.selectionChanged += SelectOwner;
            Undo.undoRedoPerformed += RefreshGhost;
            EditorApplication.projectChanged += RefreshGhost;
            EditorApplication.hierarchyChanged += SelectOwner;
            EditorApplication.update += Update;
            EditorApplication.playModeStateChanged += ModeChanged;
            EditorSceneManager.sceneClosing += SceneClosing;
            AssemblyReloadEvents.beforeAssemblyReload += Release;
            EditorApplication.quitting += Release;
            EditorApplication.delayCall += SelectOwner;
        }

        // 切换模式时释放旧场景的资源，进入播放模式后重新确定所选角色。
        private static void ModeChanged(PlayModeStateChange mode)
        {
            transitioning = mode == PlayModeStateChange.ExitingEditMode || mode == PlayModeStateChange.ExitingPlayMode;
            Release();
            if (mode == PlayModeStateChange.EnteredPlayMode) SelectOwner();
        }

        private static void SceneClosing(Scene closing, bool removing)
        {
            if (driver && driver.gameObject.scene == closing) Release();
        }

        // 解除轨迹订阅并释放当前角色的终点姿态资源。
        private static void Release()
        {
            trail.Dispose();
            ghost?.Dispose();
            ghost = null;
            model = null;
            binding = null;
            driver = null;
        }

        // 在播放模式下将调试显示绑定到所选场景对象所属的角色。
        private static void SelectOwner()
        {
            if (transitioning || !Application.isPlaying) return;
            var selected = Selection.activeGameObject;
            var next = selected && !EditorUtility.IsPersistent(selected) ? selected.GetComponentInParent<CharacterBehaviorDriver>(true) : null;
            if (ReferenceEquals(next, driver)) return;
            Release();
            driver = next;
            if (next) binding = next.GetComponent<CharacterBehaviorAnimator>();
            SceneView.RepaintAll();
        }

        // 资源变更或撤销后重建终点姿态使用的模型副本。
        private static void RefreshGhost()
        {
            ghost?.Dispose();
            ghost = null;
            if (driver) SceneView.RepaintAll();
        }

        // 维持运行时轨迹订阅，并定期请求已开启 Gizmos 的场景视图重绘。
        private static void Update()
        {
            if (transitioning || !Application.isPlaying) return;
            if (!driver)
            {
                if (!ReferenceEquals(driver, null)) Release();
                return;
            }
            double clock = EditorApplication.timeSinceStartup;
            if (SceneView.sceneViews.Count == 0)
            {
                ghost?.Dispose();
                ghost = null;
                trail.Dispose();
                return;
            }
            trail.Bind(driver, TeleportDistance());
            if (!driver.ForecastSettings.Enabled || clock < nextPaint) return;
            nextPaint = clock + 1d / 30d;
            if (EditorApplication.isPaused) return;
            foreach (SceneView view in SceneView.sceneViews)
                if (view && view.drawGizmos) view.Repaint();
        }

        // 使用角色当前动画配置的瞬移距离判断预测历史是否连续。
        private static float TeleportDistance()
        {
            if (binding) return binding.PreviewTeleportDistance();
            var profile = driver.Profile;
            return profile && profile.AnimationConfig ? profile.AnimationConfig.IkTeleportDistance
                : CharacterAnimationConfig.DefaultTeleportDistance;
        }

        // 按角色时钟绘制运行时预测和对应的终点姿态。
        private static void Draw(SceneView view)
        {
            if (Event.current.type != EventType.Repaint || !view.drawGizmos || transitioning || !Application.isPlaying ||
                !driver || !driver.isActiveAndEnabled || !driver.ForecastSettings.Enabled ||
                !StageUtility.GetCurrentStageHandle().Contains(driver.gameObject)) return;
            double now = driver.CharacterTime;
            var path = driver.MovementForecast;
            trail.Bind(driver, TeleportDistance());
            double end = path == null ? now : CharacterForecastTrail.End(path, now);
            trail.Draw(path, now, end, driver.transform.position);
            if (path == null || end < now || !path.TrySample(end, 0f, out var endpoint)) return;
            if (!binding) binding = driver.GetComponent<CharacterBehaviorAnimator>();
            var currentModel = binding ? binding.PreviewAnimator : null;
            if (model != currentModel) { ghost?.Dispose(); ghost = null; model = currentModel; }
            if (!model) return;
            ghost ??= new CharacterForecastGhost(driver, binding);
            ghost.Draw(endpoint, now);
        }
    }
}
