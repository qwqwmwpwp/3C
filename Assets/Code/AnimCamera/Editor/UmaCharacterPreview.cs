using System;
using UnityEditor;
using UnityEngine;

namespace ThreeC.AnimationCamera.Editor
{
    // 在窗口专属的预览场景中播放角色动作，并持有可复用的模型、灯光与相机。
    internal sealed class UmaCharacterPreview
    {
        private PreviewRenderUtility renderer;
        private GameObject source;
        private UmaCharacterPlayback playback;
        private AnimationClip selectedAction;
        private AnimationClip[] choices = Array.Empty<AnimationClip>();
        private string[] names = Array.Empty<string>();
        private Bounds bounds;
        private float time;
        private bool playing, loop;
        private double lastUpdate;
        internal bool IsOpen { get; private set; }
        private int clipIndex;

        // 在当前动作列表中定位最近选择的片段，关闭预览后仍可用于保存。
        internal int InitialClipIndex(AnimationClip[] clips) =>
            Mathf.Max(0, Array.IndexOf(clips, selectedAction));

        // 打开预览区，资源在下一次绘制时按实际角色创建。
        internal void Open() => IsOpen = true;

        // 在关闭面板、切入播放模式或脚本重载时释放私有预览场景。
        internal void Close()
        {
            IsOpen = playing = false;
            try { renderer?.Cleanup(); }
            finally
            {
                renderer = null;
                playback = null;
                source = null;
                choices = Array.Empty<AnimationClip>();
                clipIndex = 0;
                time = 0f;
            }
        }

        // 按编辑器实时时钟推进选定的片段，非循环动作在末帧停下。
        internal bool Tick()
        {
            if (!playing || !playback || clipIndex >= choices.Length || !choices[clipIndex]) return false;
            double now = EditorApplication.timeSinceStartup;
            float duration = choices[clipIndex].length;
            time += (float)(now - lastUpdate);
            lastUpdate = now;
            if (time >= duration)
            {
                time = loop ? Mathf.Repeat(time, duration) : duration;
                playing = loop;
            }
            return true;
        }

        // 使用当前角色的真实播放组件采样，提供动作选择、进度和预览相机。
        internal void Draw(GameObject prefab, AnimationClip[] clips, bool loopClip, bool inPlace, string motionRoot)
        {
            if (renderer == null)
            {
                renderer = new PreviewRenderUtility();
                renderer.cameraFieldOfView = 32f;
                renderer.ambientColor = new Color(0.45f, 0.45f, 0.45f);
                renderer.lights[0].intensity = 1.2f;
                renderer.lights[0].transform.rotation = Quaternion.Euler(45f, 35f, 0f);
            }
            if (!playback || prefab != source)
            {
                if (playback) UnityEngine.Object.DestroyImmediate(playback.gameObject);
                var model = renderer.InstantiatePrefabInScene(prefab);
                playback = model.AddComponent<UmaCharacterPlayback>();
                playback.modelRoot = model;
                source = prefab;
                time = 0f;
                if (!UmaCharacterSceneBuilder.TryGetBounds(model, out bounds))
                    throw new InvalidOperationException("无法取得角色的预览包围盒。");
            }
            if (!SameClips(clips))
            {
                choices = (AnimationClip[])clips.Clone();
                names = Array.ConvertAll(choices, clip => clip.name);
                clipIndex = InitialClipIndex(choices);
                time = 0f;
            }
            playback.clips = choices;
            playback.loopClip = loop = loopClip;
            playback.inPlace = inPlace;
            playback.motionRoot = inPlace && !string.IsNullOrEmpty(motionRoot) ? playback.transform.Find(motionRoot) : null;
            int next = EditorGUILayout.Popup("预览及场景初始动作", clipIndex, names);
            if (next != clipIndex) { time = 0f; clipIndex = next; }
            selectedAction = choices[clipIndex];
            playback.selectedClip = clipIndex;
            float duration = selectedAction.length;
            time = EditorGUILayout.Slider("动作时间（秒）", time, 0f, duration);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(playing ? "暂停动作" : "播放动作"))
                {
                    playing = !playing;
                    if (playing && time >= duration) time = 0f;
                    lastUpdate = EditorApplication.timeSinceStartup;
                }
                if (GUILayout.Button("关闭动作预览")) { Close(); return; }
            }
            Rect area = GUILayoutUtility.GetAspectRect(16f / 9f);
            if (Event.current.type != EventType.Repaint || area.width < 1f || area.height < 1f) return;
            if (!playback.SampleAt(time)) throw new InvalidOperationException("所选角色动作采样失败。");
            DrawModel(area);
        }

        // 比较片段内容与顺序，保留重复预览时的动作索引和时间。
        private bool SameClips(AnimationClip[] clips)
        {
            if (choices.Length != clips.Length) return false;
            for (int i = 0; i < clips.Length; i++)
                if (choices[i] != clips[i]) return false;
            return true;
        }

        // 按导入模型的初始大小固定观察距离，让动作中的位移可直接观察。
        private void DrawModel(Rect area)
        {
            var camera = renderer.camera;
            float radius = Mathf.Max(0.05f, bounds.extents.magnitude);
            camera.transform.rotation = Quaternion.Euler(8f, 160f, 0f);
            camera.transform.position = bounds.center - camera.transform.forward * (radius * 4f);
            camera.nearClipPlane = radius * 0.02f;
            camera.farClipPlane = radius * 20f;
            renderer.BeginPreview(area, GUIStyle.none);
            Texture texture;
            try { renderer.Render(allowScriptableRenderPipeline: true); }
            finally { texture = renderer.EndPreview(); }
            GUI.DrawTexture(area, texture, ScaleMode.StretchToFill);
        }
    }
}
