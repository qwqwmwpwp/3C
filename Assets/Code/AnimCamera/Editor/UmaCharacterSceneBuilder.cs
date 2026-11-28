using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ThreeC.AnimationCamera.Editor
{
    // 在用户另存时复制镜头模板、重定向角色与镜头绑定，并隔离打开场景的编辑。
    internal static class UmaCharacterSceneBuilder
    {
        // 将当前预览所选动作作为完整镜头场景的初始动作，失败时清理本次未完成的副本。
        internal static string Save(string template, string destination, GameObject characterPrefab, AnimationClip[] clips,
            int selectedClip, CameraTimelineAsset cameraTimeline, string lookAtPath, bool loopClip, bool inPlace, string motionRootPath)
        {
            if (!destination.StartsWith("Assets/Scenes/", StringComparison.OrdinalIgnoreCase) ||
                !destination.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("请在 Assets/Scenes 下选择 .unity 场景文件。");
            if (System.IO.File.Exists(destination) || !string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(destination)))
                throw new ArgumentException("此名称已被使用，请选择新的场景名称。");
            Scene previousActive = SceneManager.GetActiveScene();
            Scene created = default;
            bool copied = false, saved = false;
            try
            {
                if (!AssetDatabase.CopyAsset(template, destination)) throw new InvalidOperationException("无法复制原演出场景。");
                copied = true;
                created = EditorSceneManager.OpenScene(destination, OpenSceneMode.Additive);
                if (!SceneManager.SetActiveScene(created)) throw new InvalidOperationException("无法激活镜头场景副本。");
                AnimationCameraPlayer cameraPlayer = FindSingleComponent<AnimationCameraPlayer>(created);
                Transform anchor = FindNamedTransform(created, "Performance Anchor");
                Transform oldRoot = FindNamedTransform(created, "UmaViewer Demo Model");
                if (cameraPlayer == null || anchor == null || oldRoot == null || anchor.IsChildOf(oldRoot))
                    throw new InvalidOperationException("原演出场景需要唯一 Camera Player、Performance Anchor 和 UmaViewer Demo Model；请先核对模板结构。");
                UmaViewerModelSample oldSample = oldRoot.GetComponentInChildren<UmaViewerModelSample>(true);
                Transform oldModel = oldSample != null && oldSample.modelRoot != null ? oldSample.modelRoot.transform : oldRoot;

                GameObject instance = (GameObject)PrefabUtility.InstantiatePrefab(characterPrefab, created);
                if (instance == null) throw new InvalidOperationException("无法实例化所选角色 prefab。");
                instance.transform.SetParent(anchor, false); // 保留导出根节点的局部位置、旋转、缩放及层级。
                UmaCharacterPlayback playback = instance.AddComponent<UmaCharacterPlayback>();
                playback.player = cameraPlayer;
                playback.modelRoot = instance;
                playback.clips = (AnimationClip[])clips.Clone();
                playback.selectedClip = selectedClip;
                playback.loopClip = loopClip;
                playback.inPlace = inPlace;
                playback.motionRoot = inPlace && !string.IsNullOrEmpty(motionRootPath) ? instance.transform.Find(motionRootPath) : null;
                if (!playback.SampleAt(0f)) throw new InvalidOperationException("所选动作无法在真实角色上采样，未生成测试场景。");

                Transform lookAt = !string.IsNullOrEmpty(lookAtPath) ? instance.transform.Find(lookAtPath) : FindPreferredLookAt(instance.transform);
                if (lookAt == null)
                {
                    if (!TryGetBounds(instance, out Bounds bounds)) throw new InvalidOperationException("无法从真实模型计算注视参考点。");
                    GameObject reference = new GameObject("Uma Look-at (Mesh Bounds Center)");
                    SceneManager.MoveGameObjectToScene(reference, created);
                    reference.transform.SetParent(instance.transform, false);
                    reference.transform.position = bounds.center;
                    lookAt = reference.transform;
                }

                List<string> notices = new List<string>();
                RetargetBindings(cameraPlayer, oldRoot, oldModel, instance.transform, anchor, lookAt, notices);
                cameraPlayer.anchor = anchor;
                cameraPlayer.lookAtTarget = lookAt;
                cameraPlayer.timeline = cameraTimeline;
                ValidateNamedTargets(cameraPlayer);
                foreach (GameObject sceneRoot in created.GetRootGameObjects())
                    foreach (UmaViewerModelSample obsolete in sceneRoot.GetComponentsInChildren<UmaViewerModelSample>(true))
                        UnityEngine.Object.DestroyImmediate(obsolete);
                UnityEngine.Object.DestroyImmediate(oldRoot.gameObject);

                if (!playback.SampleAt(0f) || !cameraPlayer.TryEvaluateAt(0f, out _)) // 与运行时一致，先采角色再采镜头。
                    throw new InvalidOperationException("替换角色后镜头绑定无效，请核对命名目标与镜头轨道。");
                cameraPlayer.Seek(0f);
                string scaleNotice = GetScaleNotice(instance);
                if (!string.IsNullOrEmpty(scaleNotice)) notices.Add(scaleNotice);
                playback.RestoreModel(); // 保存场景前还原初始姿态，供后续切换动作时重置。
                EditorSceneManager.MarkSceneDirty(created);
                saved = EditorSceneManager.SaveScene(created, destination);
                if (!saved) throw new InvalidOperationException("场景保存失败。");
                EditorGUIUtility.PingObject(AssetDatabase.LoadAssetAtPath<SceneAsset>(destination));
                return "已保存 " + destination + (notices.Count > 0 ? "\n" + string.Join("\n", notices) : "");
            }
            finally
            {
                if (previousActive.IsValid() && previousActive.isLoaded) SceneManager.SetActiveScene(previousActive);
                if (created.IsValid() && created.isLoaded && !EditorSceneManager.CloseScene(created, true))
                    throw new InvalidOperationException("无法关闭本次创建的场景副本：" + destination);
                if (copied && !saved && !AssetDatabase.DeleteAsset(destination))
                    throw new InvalidOperationException("无法清理未完成的场景副本：" + destination);
            }
        }

        // 查找场景中唯一的指定类型组件。
        private static T FindSingleComponent<T>(Scene scene) where T : Component
        {
            T found = null;
            foreach (GameObject root in scene.GetRootGameObjects())
                foreach (T candidate in root.GetComponentsInChildren<T>(true))
                {
                    if (found != null) return null;
                    found = candidate;
                }
            return found;
        }

        // 查找场景中唯一的命名节点。
        private static Transform FindNamedTransform(Scene scene, string name)
        {
            Transform found = null;
            foreach (GameObject root in scene.GetRootGameObjects())
                foreach (Transform candidate in root.GetComponentsInChildren<Transform>(true))
                    if (candidate.name == name)
                    {
                        if (found != null) return null;
                        found = candidate;
                    }
            return found;
        }

        // 按蒙皮骨骼名称寻找胸部或头部注视目标。
        internal static Transform FindPreferredLookAt(Transform root)
        {
            List<Transform> nodes = new List<Transform>();
            foreach (SkinnedMeshRenderer skin in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                foreach (Transform bone in skin.bones)
                    if (bone != null && !nodes.Contains(bone)) nodes.Add(bone);
            string[] preferences = { "Chest", "UpperChest", "Spine2", "Spine_02", "Spine02", "Head" };
            for (int preference = 0; preference < preferences.Length; preference++)
                for (int i = 0; i < nodes.Count; i++)
                    if (string.Equals(nodes[i].name, preferences[preference], StringComparison.OrdinalIgnoreCase)) return nodes[i];
            for (int i = 0; i < nodes.Count; i++)
                if (nodes[i].name.IndexOf("chest", StringComparison.OrdinalIgnoreCase) >= 0) return nodes[i];
            for (int i = 0; i < nodes.Count; i++)
                if (nodes[i].name.IndexOf("head", StringComparison.OrdinalIgnoreCase) >= 0) return nodes[i];
            return null;
        }

        // 将模板中指向演示模型的命名目标映射到新模型。
        private static void RetargetBindings(AnimationCameraPlayer player, Transform oldRoot, Transform oldModel,
            Transform newRoot, Transform anchor, Transform lookAt, List<string> notices)
        {
            if (IsWithin(player.anchor, oldRoot)) player.anchor = anchor;
            if (IsWithin(player.lookAtTarget, oldRoot)) player.lookAtTarget = lookAt;
            if (player.targetBindings == null) return;
            Transform[] newNodes = newRoot.GetComponentsInChildren<Transform>(true);
            foreach (CameraTargetBinding binding in player.targetBindings)
            {
                if (binding == null || !IsWithin(binding.target, oldRoot)) continue;
                Transform previous = binding.target;
                Transform replacement = previous == oldRoot || previous == oldModel ? newRoot : null;
                if (replacement == null && IsWithin(previous, oldModel))
                    replacement = newRoot.Find(AnimationUtility.CalculateTransformPath(previous, oldModel));
                if (replacement == null)
                {
                    for (int i = 0; i < newNodes.Length; i++)
                    {
                        if (newNodes[i].name != previous.name) continue;
                        if (replacement != null) { replacement = null; break; }
                        replacement = newNodes[i];
                    }
                }
                if (replacement == null)
                {
                    replacement = lookAt;
                    notices.Add("命名目标 '" + binding.id + "' 未找到同路径/同名骨骼，已改为所选 Look-at；请在新场景检查该绑定。");
                }
                binding.target = replacement;
            }
        }

        // 检查目标是否在指定模型层级内。
        private static bool IsWithin(Transform target, Transform root)
        {
            return target != null && (target == root || target.IsChildOf(root));
        }

        // 检查时间轴使用的目标是否有唯一有效绑定。
        private static void ValidateNamedTargets(AnimationCameraPlayer player)
        {
            List<CameraVectorKey>[] tracks = { player.timeline.positionKeys, player.timeline.lookAtKeys };
            foreach (List<CameraVectorKey> track in tracks)
                foreach (CameraVectorKey key in track)
                {
                    if (key.reference != CameraVectorReference.Target) continue;
                    int matches = 0;
                    if (player.targetBindings != null)
                        foreach (CameraTargetBinding binding in player.targetBindings)
                            if (binding != null && binding.id == key.targetId && binding.target != null) matches++;
                    if (matches != 1) throw new InvalidOperationException("镜头时间轴需要唯一命名目标 '" + key.targetId + "'，请先在原模板中配置该绑定或选择已有兼容时间轴。");
                }
        }

        // 合并角色可用的网格包围盒以定位画面和注视点。
        internal static bool TryGetBounds(GameObject model, out Bounds bounds)
        {
            bounds = default;
            bool found = false;
            foreach (Renderer renderer in model.GetComponentsInChildren<Renderer>(true))
            {
                if (!(renderer is SkinnedMeshRenderer) && !(renderer is MeshRenderer)) continue;
                Bounds candidate = renderer.bounds;
                if (!IsFinite(candidate.center) || !IsFinite(candidate.size) || candidate.size.sqrMagnitude <= 0f) continue;
                if (found) bounds.Encapsulate(candidate);
                else { bounds = candidate; found = true; }
            }
            return found;
        }

        // 比较角色尺寸与模板地面的适用比例。
        private static string GetScaleNotice(GameObject model)
        {
            if (!TryGetBounds(model, out Bounds bounds)) return "模型包围盒不可用；请在新场景手动核对比例。";
            if (bounds.size.y < 0.5f || bounds.size.y > 3f)
                return "模型高度约 " + bounds.size.y.ToString("0.###") + " Unity 单位，与模板地面/镜头可能不匹配；未改源网格、比例或地面，请在新场景核对。";
            return null;
        }

        // 检查包围盒分量是否为有限值。
        private static bool IsFinite(Vector3 value)
        {
            return !float.IsNaN(value.x) && !float.IsInfinity(value.x) && !float.IsNaN(value.y)
                && !float.IsInfinity(value.y) && !float.IsNaN(value.z) && !float.IsInfinity(value.z);
        }
    }
}
