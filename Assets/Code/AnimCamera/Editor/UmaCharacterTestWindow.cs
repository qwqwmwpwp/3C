using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace ThreeC.AnimationCamera.Editor
{
    /// <summary>预览导入角色的身体动作，并按需将角色和时间轴另存为完整镜头场景。</summary>
    public sealed class UmaCharacterTestWindow : EditorWindow
    {
        private const string CharacterArtFolder = "Assets/Art/AnimCamera";
        private const string TemplateScene = "Assets/Scenes/动画相机测试.unity";
        private const string DefaultTimeline = "Assets/Data/AnimCamera/示例镜头时间轴.asset";

        [SerializeField] private GameObject characterPrefab;
        [SerializeField] private AnimationClip[] clips = Array.Empty<AnimationClip>();
        [SerializeField] private CameraTimelineAsset cameraTimeline;
        [SerializeField] private string lookAtPath = "";
        [SerializeField] private bool loopClip = true;
        [SerializeField] private bool inPlace;
        [SerializeField] private string motionRootPath = "";
        private SerializedObject serializedWindow;
        private Vector2 scroll;
        private bool validationDirty = true;
        private readonly UmaCharacterPreview preview = new UmaCharacterPreview();
        private string characterError;
        private string validationError;
        private string validationSummary;
        private string result;

        // 打开可重复使用的角色动作预览窗口。
        [MenuItem("Tools/3C/Uma 角色测试")]
        private static void Open()
        {
            GetWindow<UmaCharacterTestWindow>("Uma 角色测试");
        }

        // 初始化窗口，并在角色未选时尝试填入默认资源。
        private void OnEnable()
        {
            minSize = new Vector2(430f, 390f);
            if (cameraTimeline == null)
                cameraTimeline = AssetDatabase.LoadAssetAtPath<CameraTimelineAsset>(DefaultTimeline);
            FillMissingSelection();
            serializedWindow = new SerializedObject(this);
            validationDirty = true;
        }

        // 资源变化时为等待导入的窗口重新寻找角色，并刷新验证结果。
        private void OnProjectChange()
        {
            FillMissingSelection();
            validationDirty = true;
            Repaint();
        }

        // 窗口关闭或脚本重载时释放预览资源。
        private void OnDisable() => preview.Close();

        // 编辑器推进播放中的预览并通知窗口重绘。
        private void Update()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) preview.Close();
            else if (preview.Tick()) Repaint();
        }

        // 编辑角色与镜头输入，独立显示动作预览及完整场景保存操作。
        private void OnGUI()
        {
            scroll = EditorGUILayout.BeginScrollView(scroll);
            EditorGUILayout.HelpBox("导入 UmaViewer 导出的角色后，可在窗口预览身体动作。需要完整镜头时，可另存到 Assets/Scenes。", MessageType.Info);
            bool busy = EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating;
            using (new EditorGUI.DisabledScope(busy))
            {
                if (GUILayout.Button("导入角色 unitypackage…"))
                {
                    string package = EditorUtility.OpenFilePanel("选择 UmaViewer 导出的角色", "", "unitypackage");
                    if (!string.IsNullOrEmpty(package)) AssetDatabase.ImportPackage(package, true);
                }

                EditorGUI.BeginChangeCheck();
                GameObject nextPrefab = (GameObject)EditorGUILayout.ObjectField(new GUIContent("Character.prefab", "选择已导入的真实角色 prefab 资产，不能使用场景实例。"), characterPrefab, typeof(GameObject), false);
                if (nextPrefab != characterPrefab)
                {
                    characterPrefab = nextPrefab;
                    clips = CollectClips(characterPrefab);
                    lookAtPath = "";
                    motionRootPath = "";
                }

                using (new EditorGUI.DisabledScope(characterPrefab == null))
                    if (GUILayout.Button("从角色同目录的 Animations 收集动作"))
                    {
                        clips = CollectClips(characterPrefab);
                        validationDirty = true;
                    }

                serializedWindow.Update();
                EditorGUILayout.PropertyField(serializedWindow.FindProperty("clips"), new GUIContent("身体动作 Clips", "在预览区可选择初始动作，保存后仍可通过播放组件切换。"), true);
                if (serializedWindow.ApplyModifiedProperties()) validationDirty = true;
                cameraTimeline = (CameraTimelineAsset)EditorGUILayout.ObjectField("镜头时间轴", cameraTimeline, typeof(CameraTimelineAsset), false);
                lookAtPath = EditorGUILayout.TextField(new GUIContent("注视骨骼路径", "相对 Character 根的路径；留空按 Chest/Spine2/Head 名称查找，找不到时使用网格包围盒中心参考点。"), lookAtPath);
                loopClip = EditorGUILayout.Toggle("循环身体动作", loopClip);
                inPlace = EditorGUILayout.Toggle(new GUIContent("原地动作", "默认关闭，保留源动作完整位移。开启后仅锁水平位移，保留高度和旋转。"), inPlace);
                if (inPlace)
                    motionRootPath = EditorGUILayout.TextField(new GUIContent("运动根节点路径", "可选 Hip/运动骨骼的相对路径。留空仅锁角色根节点的水平位移。"), motionRootPath);
                if (EditorGUI.EndChangeCheck())
                {
                    validationDirty = true;
                    result = null;
                }

                if (validationDirty)
                {
                    validationError = ValidateInputs(out validationSummary);
                    if (characterError != null) preview.Close();
                    validationDirty = false;
                }
                EditorGUILayout.HelpBox(validationError ?? validationSummary, validationError != null ? MessageType.Warning : MessageType.Info);
                using (new EditorGUI.DisabledScope(characterError != null))
                    if (!preview.IsOpen && GUILayout.Button("预览角色动作")) preview.Open();
                if (preview.IsOpen && !busy && characterError == null)
                {
                    try { preview.Draw(characterPrefab, clips, loopClip, inPlace, motionRootPath); }
                    catch (ExitGUIException) { throw; }
                    catch (Exception error) { preview.Close(); result = "预览失败：" + error.Message; }
                }
                using (new EditorGUI.DisabledScope(validationError != null))
                    if (GUILayout.Button("另存完整镜头场景…")) SaveSceneCopy();
            }

            if (busy) EditorGUILayout.HelpBox("请在编辑模式且脚本编译、资源导入完成后操作。", MessageType.Info);
            if (!string.IsNullOrEmpty(result)) EditorGUILayout.HelpBox(result, MessageType.Info);
            EditorGUILayout.EndScrollView();
        }

        // 仅在角色尚未选择时查找默认角色，并填补空的动作列表。
        private void FillMissingSelection()
        {
            if (characterPrefab != null)
                return;

            characterPrefab = FindImportedCharacter();
            if (characterPrefab != null && (clips == null || clips.Length == 0))
                clips = CollectClips(characterPrefab);
        }

        // 在导入目录中查找唯一可自动选择的角色资源。
        private static GameObject FindImportedCharacter()
        {
            if (!AssetDatabase.IsValidFolder(CharacterArtFolder)) return null;
            string[] candidates = AssetDatabase.FindAssets("Character t:Prefab", new[] { CharacterArtFolder });
            GameObject found = null;
            for (int i = 0; i < candidates.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(candidates[i]);
                if (!string.Equals(Path.GetFileName(path), "Character.prefab", StringComparison.OrdinalIgnoreCase)) continue;
                if (found != null) return null; // 存在多个角色时，由用户明确选择目标。
                found = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            }
            return found;
        }

        private static AnimationClip[] CollectClips(GameObject prefab)
        {
            if (prefab == null) return Array.Empty<AnimationClip>();
            string directory = Path.GetDirectoryName(AssetDatabase.GetAssetPath(prefab))?.Replace('\\', '/');
            if (string.IsNullOrEmpty(directory)) return Array.Empty<AnimationClip>();
            string animationFolder = directory + "/Animations";
            if (!AssetDatabase.IsValidFolder(animationFolder)) return Array.Empty<AnimationClip>();
            string[] guids = AssetDatabase.FindAssets("t:AnimationClip", new[] { animationFolder });
            List<AnimationClip> found = new List<AnimationClip>();
            for (int i = 0; i < guids.Length; i++)
            {
                string path = AssetDatabase.GUIDToAssetPath(guids[i]);
                if (!path.EndsWith(".anim", StringComparison.OrdinalIgnoreCase)) continue;
                AnimationClip clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
                if (clip != null && !found.Contains(clip)) found.Add(clip);
            }
            found.Sort((left, right) => string.CompareOrdinal(AssetDatabase.GetAssetPath(left), AssetDatabase.GetAssetPath(right)));
            return found.ToArray();
        }

        // 分别检查角色动作和镜头模板，保持动作预览可独立使用。
        private string ValidateInputs(out string summary)
        {
            characterError = ValidateCharacter(out summary);
            if (characterError != null) return characterError;
            if (!string.IsNullOrEmpty(lookAtPath) && !characterPrefab.transform.Find(lookAtPath)) return "注视骨骼路径不存在：" + lookAtPath;
            if (cameraTimeline == null || !EditorUtility.IsPersistent(cameraTimeline)) return "请选择已保存的镜头时间轴资产。";
            if (!cameraTimeline.TryValidate(out string timelineError)) return "镜头时间轴无效：" + timelineError;
            if (AssetDatabase.LoadAssetAtPath<SceneAsset>(TemplateScene) == null) return "未找到镜头模板：" + TemplateScene;
            var root = characterPrefab.transform;
            var target = string.IsNullOrEmpty(lookAtPath) ? UmaCharacterSceneBuilder.FindPreferredLookAt(root) : root.Find(lookAtPath);
            summary += "\n镜头注视点：" + (target ? AnimationUtility.CalculateTransformPath(target, root) : "网格包围盒中心");
            return null;
        }

        // 核对角色蒙皮、动作绑定和原地运动骨骼，供预览与场景生成共用。
        private string ValidateCharacter(out string summary)
        {
            summary = null;
            if (characterPrefab == null)
                return "尚未选择真实角色资源。请导入源项目导出的角色 unitypackage，再选择其中的 Character.prefab。";
            string assetPath = AssetDatabase.GetAssetPath(characterPrefab);
            if (!assetPath.StartsWith("Assets/", StringComparison.Ordinal) || !assetPath.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)
                || !PrefabUtility.IsPartOfPrefabAsset(characterPrefab) || characterPrefab.transform.parent != null
                || AssetDatabase.LoadAssetAtPath<GameObject>(assetPath) != characterPrefab)
                return "请选择 Character.prefab 根资产，不能选择场景实例、FBX 或 prefab 子节点。";

            Component[] components = characterPrefab.GetComponentsInChildren<Component>(true);
            for (int i = 0; i < components.Length; i++)
            {
                Component component = components[i];
                if (component == null) return "角色 prefab 存在 Missing Script，请从源导出器重新导出。";
                if (!(component is Transform) && !(component is SkinnedMeshRenderer) && !(component is MeshRenderer)
                    && !(component is MeshFilter) && !(component is Animator) && !(component is Animation))
                    return "角色 prefab 含有不支持的组件 " + component.GetType().Name + "；请使用不带源脚本的原生角色导出。";
            }

            Transform root = characterPrefab.transform;
            Transform[] nodes = characterPrefab.GetComponentsInChildren<Transform>(true);
            Dictionary<string, Transform> paths = new Dictionary<string, Transform>(StringComparer.Ordinal);
            for (int i = 0; i < nodes.Length; i++)
            {
                string path = AnimationUtility.CalculateTransformPath(nodes[i], root);
                if (paths.ContainsKey(path) || (nodes[i] != root && nodes[i].name.Contains("/")))
                    return "角色层级存在重复或含斜杠的节点名，动作路径无法唯一匹配：" + path;
                paths.Add(path, nodes[i]);
            }

            SkinnedMeshRenderer[] skins = characterPrefab.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            HashSet<Transform> bones = new HashSet<Transform>();
            int validSkins = 0;
            for (int i = 0; i < skins.Length; i++)
            {
                Mesh mesh = skins[i].sharedMesh;
                if (mesh == null || mesh.vertexCount == 0) return "角色存在空蒙皮网格，请重新导出真实模型。";
                Transform[] skinBones = skins[i].bones;
                if (skinBones == null || skinBones.Length == 0 || mesh.bindposes.Length == 0)
                    return "蒙皮网格缺少骨骼或 bindposes：" + skins[i].name;
                if (mesh.bindposes.Length != skinBones.Length) return "蒙皮网格 bindposes 与骨骼数量不一致：" + skins[i].name;
                for (int bone = 0; bone < skinBones.Length; bone++)
                {
                    Transform node = skinBones[bone];
                    if (node == null || (node != root && !node.IsChildOf(root))) return "蒙皮网格含有空骨骼或角色外部骨骼：" + skins[i].name;
                    bones.Add(node);
                }
                if (skins[i].rootBone != null && skins[i].rootBone != root && !skins[i].rootBone.IsChildOf(root))
                    return "蒙皮根骨骼引用了角色层级之外的对象。";
                validSkins++;
            }
            if (validSkins == 0) return "角色必须包含实际 SkinnedMeshRenderer、非空网格和内部骨骼；不能使用占位模型。";
            if (clips == null || clips.Length == 0) return "请至少选择一个已导入的身体动作 .anim。";
            for (int i = 0; i < clips.Length; i++)
            {
                string clipError = ValidateClip(clips[i], paths, bones);
                if (clipError != null) return "动作 " + i + "：" + clipError;
            }

            if (inPlace && !string.IsNullOrEmpty(motionRootPath) && !paths.ContainsKey(motionRootPath)) return "Motion Root 路径不存在于所选 prefab：" + motionRootPath;
            summary = $"{validSkins} 个蒙皮网格，{bones.Count} 根骨骼，{clips.Length} 个已匹配的身体动作。";
            return null;
        }

        private static string ValidateClip(AnimationClip clip, Dictionary<string, Transform> paths, HashSet<Transform> bones)
        {
            if (clip == null) return "未指定动作。";
            string path = AssetDatabase.GetAssetPath(clip);
            if (!path.EndsWith(".anim", StringComparison.OrdinalIgnoreCase) || !EditorUtility.IsPersistent(clip)) return "请选择已导入的 .anim 资产。";
            if (clip.isHumanMotion) return clip.name + " 是 Humanoid；需要原始 Transform 路径的 Generic 或 Legacy 动作。";
            if (float.IsNaN(clip.length) || float.IsInfinity(clip.length) || clip.length <= 0f) return clip.name + " 长度无效。";
            if (AnimationUtility.GetObjectReferenceCurveBindings(clip).Length != 0) return clip.name + " 含对象引用曲线，需要仅含 Transform/BlendShape 的身体动作。";
            EditorCurveBinding[] bindings = AnimationUtility.GetCurveBindings(clip);
            int boneCurves = 0;
            for (int i = 0; i < bindings.Length; i++)
            {
                EditorCurveBinding binding = bindings[i];
                if (!paths.TryGetValue(binding.path, out Transform node)) return clip.name + " 找不到绑定节点：" + binding.path;
                if (binding.type == typeof(Transform) && IsTransformProperty(binding.propertyName))
                {
                    if (bones.Contains(node)) boneCurves++;
                    continue;
                }
                if (binding.type == typeof(SkinnedMeshRenderer) && binding.propertyName.StartsWith("blendShape.", StringComparison.Ordinal))
                {
                    SkinnedMeshRenderer skin = node.GetComponent<SkinnedMeshRenderer>();
                    if (skin != null && skin.sharedMesh != null && skin.sharedMesh.GetBlendShapeIndex(binding.propertyName.Substring(11)) >= 0) continue;
                    return clip.name + " 找不到 BlendShape：" + binding.path + "/" + binding.propertyName;
                }
                return clip.name + " 含不支持的绑定：" + binding.type?.Name + " / " + binding.propertyName
                    + "。仅支持 Transform TRS 与 BlendShape；Animator 原生 root-motion 不能由此采样入口播放。";
            }
            return boneCurves > 0 ? null : clip.name + " 未包含匹配到实际蒙皮骨骼的 Transform 动画。";
        }

        private static bool IsTransformProperty(string property)
        {
            if (string.IsNullOrEmpty(property) || property.Length < 3 || property[property.Length - 2] != '.') return false;
            char axis = property[property.Length - 1];
            string prefix = property.Substring(0, property.Length - 2);
            if (prefix == "m_LocalRotation") return axis == 'x' || axis == 'y' || axis == 'z' || axis == 'w';
            return (axis == 'x' || axis == 'y' || axis == 'z') && (prefix == "m_LocalPosition" || prefix == "m_LocalScale"
                || prefix == "localEulerAnglesRaw" || prefix == "localEulerAnglesBaked" || prefix == "localEulerAngles");
        }

        // 保存前重新核对输入，只有在用户选定新文件名后才复制完整镜头场景。
        private void SaveSceneCopy()
        {
            validationError = ValidateInputs(out validationSummary);
            if (validationError != null) return;
            string destination = EditorUtility.SaveFilePanelInProject("另存完整镜头场景", "Uma角色镜头", "unity",
                "请在 Assets/Scenes 或其子目录选择新的场景名称。", "Assets/Scenes");
            if (string.IsNullOrEmpty(destination)) return;
            try
            {
                result = UmaCharacterSceneBuilder.Save(TemplateScene, destination, characterPrefab, clips,
                    preview.InitialClipIndex(clips), cameraTimeline, lookAtPath, loopClip, inPlace, motionRootPath);
            }
            catch (Exception error) { result = error.Message; }
        }
    }
}
