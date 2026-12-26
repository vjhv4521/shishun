using System;
using System.IO;
using System.Linq;
using Haven.Framework.Editor;
using Haven.Framework.Bootstrap;
using Haven.Framework.HotUpdate;
using HybridCLR.Editor;
using SurvivalEngine;
using TMPro;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.TextCore.LowLevel;
using Object = UnityEngine.Object;

namespace Haven.Camp.Editor
{
    // 在编辑器中布置营地管事、任务资源和演示场景。
    public static class CampQuestEditor
    {
        public const string ScenePath = "Assets/Scenes/WorldGenMap.unity"; // 场景资源路径
        private const string Art = "Assets/Art/all/SurvivalEngine/"; // 美术资源目录
        private const string RootName = "[Haven Camp Quests]"; // 根对象名
        private static readonly Vector3 StewardOffset = new Vector3(-3f, 0f, -1f); // 管事相对偏移

        // 准备场景依赖，放置管事并保存修改。
        [MenuItem("Haven/Camp Quests/1. Prepare WorldGenMap")]
        public static void SetupScene()
        {
            if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            EnsureTmp();
            var font = EnsureFont(); // 字体资源
            var scene = EditorSceneManager.OpenScene(ScenePath);
            var existingInstaller = Object.FindAnyObjectByType<CampQuestInstaller>(); // 已有安装器
            // 已有安装器时复用现有场景并校验依赖，避免同一场景重复安装服务。
            if (existingInstaller)
            {
                EnsureSceneBootstrap(existingInstaller.gameObject);
                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
                ValidateScene();
                return;
            }
            var player = Object.FindAnyObjectByType<PlayerCharacter>();
            if (!player || !Object.FindAnyObjectByType<TheGame>()) throw new InvalidOperationException("WorldGenMap needs its player and Managers prefab.");
            var root = new GameObject(RootName); // 根节点
            EnsureSceneBootstrap(root);
            var npcPrefab = CreateStewardPrefab(font); // 管事模板
            var npc = (GameObject)PrefabUtility.InstantiatePrefab(npcPrefab, root.transform); // 非玩家角色
            PositionSteward(npc.transform, player.transform);
            var panelObject = new GameObject("Camp Quest UI", typeof(RectTransform)); // 面板对象
            panelObject.transform.SetParent(root.transform, false);
            panelObject.AddComponent<CampQuestPanel>().Configure(font);
            var installer = root.AddComponent<CampQuestInstaller>(); // 安装器
            installer.Configure(npc.transform, AssetDatabase.LoadAssetAtPath<TextAsset>("Assets/Hotfix/Content/CampQuestCatalog.json"));
            AddSupplies(root.transform, player.transform.position, "wood", 5, 2);
            AddSupplies(root.transform, player.transform.position, "rock", 4, -2);
            root.AddComponent<CampQuestSmokeRunner>();
            EditorSceneManager.MarkSceneDirty(scene);
            if (!EditorSceneManager.SaveScene(scene)) throw new IOException("Could not save the camp quest scene.");
            AssetDatabase.SaveAssets();
            ValidateScene();
        }

        // 确保场景存在负责启动服务的组件。
        // root 为根节点。
        private static void EnsureSceneBootstrap(GameObject root)
        {
            var bootstrap = root.GetComponent<GameBootstrap>() ?? root.AddComponent<GameBootstrap>(); // 框架入口
            var serialized = new SerializedObject(bootstrap); // 序列化对象
            // The legacy Load/New buttons reload this scene. Its services must be rebuilt with it.
            serialized.FindProperty("persistAcrossScenes").boolValue = false;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        // 重新定位已有管事，便于调整地图后恢复交互入口。
        [MenuItem("Haven/Camp Quests/4. Reposition Steward")]
        public static void RepositionSteward()
        {
            if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            var scene = EditorSceneManager.OpenScene(ScenePath);
            var player = Object.FindAnyObjectByType<PlayerCharacter>();
            var steward = Object.FindAnyObjectByType<CampQuestSteward>(); // 营地管事
            if (!player || !steward) throw new InvalidOperationException("WorldGenMap needs its player and camp steward.");
            var previous = steward.transform.position;
            PositionSteward(steward.transform, player.transform);
            EditorSceneManager.MarkSceneDirty(scene);
            if (!EditorSceneManager.SaveScene(scene)) throw new IOException("Could not save the repositioned camp steward.");
            ValidateScene();
            Debug.Log($"[Haven Camp] Steward moved from {previous} to {steward.transform.position}.");
        }

        // 把平面位置投到地面，避免人物悬空。
        // steward（营地管事）、player（玩家对象）。
        private static void PositionSteward(Transform steward, Transform player)
        {
            // The former +X/+Z position overlaps the nearby TreePine in WorldGenMap.
            var destination = Grounded(player.position + StewardOffset); // 目标位置
            var nearbyTree = Object.FindObjectsByType<Transform>(FindObjectsSortMode.None)
                .FirstOrDefault(candidate => candidate.name.StartsWith("Tree", StringComparison.Ordinal) &&
                    new Vector2(candidate.position.x - destination.x, candidate.position.z - destination.z).sqrMagnitude < 2.5f * 2.5f);
            if (nearbyTree) throw new InvalidOperationException("Steward destination is too close to " + nearbyTree.name);
            steward.position = destination;
            var towardPlayer = player.position - destination; // 指向玩家的方向
            towardPlayer.y = 0;
            if (towardPlayer.sqrMagnitude > 0.01f) steward.rotation = Quaternion.LookRotation(towardPlayer);
        }

        // Batch-only smoke entry; test flags isolate the save slot in CampQuestSmokeRunner.
        // 从编辑器进入营地冒烟检查流程。
        public static void PlaySmoke()
        {
            SetupScene();
            if (!Application.isBatchMode || !Environment.GetCommandLineArgs().Contains("-campQuestSmoke"))
                throw new InvalidOperationException("PlaySmoke requires -batchmode -campQuestSmoke.");
            var settings = AssetDatabase.LoadAssetAtPath<HotUpdateSettings>("Assets/Resources/HavenHotUpdateSettings.asset");
            if (settings.PlayMode != HotUpdatePlayMode.EditorDirect) throw new InvalidOperationException("Use EditorDirect for the editor smoke check.");
            EditorApplication.isPlaying = true;
        }

        // 检查场景中委托所需的资源和对象是否齐全。
        [MenuItem("Haven/Camp Quests/2. Validate Scene")]
        public static void ValidateScene()
        {
            if (!Object.FindAnyObjectByType<CampQuestInstaller>() || !Object.FindAnyObjectByType<CampQuestSteward>() ||
                !Object.FindAnyObjectByType<CampQuestPanel>()) throw new InvalidOperationException("Camp scene is missing its installer, steward or panel.");
            // 确认委托使用的物资和奖励在游戏数据中存在。
            foreach (var id in new[] { "wood", "rock", "bread" })
                if (!Resources.LoadAll<ItemData>("Items").Any(item => item.id == id)) throw new InvalidOperationException("Missing item: " + id);
            // 从各场景根节点检查实际层次。
            foreach (var sceneRoot in EditorSceneManager.GetActiveScene().GetRootGameObjects())
                // 同时检查子节点配置。
                foreach (var transform in sceneRoot.GetComponentsInChildren<Transform>(true))
                    if (GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(transform.gameObject) > 0)
                        throw new InvalidOperationException("Missing script on " + transform.name);
            Debug.Log("[Haven Camp] Scene configuration validated.");
        }

        // 构建可独立运行的营地演示客户端。
        [MenuItem("Haven/Build/Windows Camp Quest Demo")]
        public static void BuildDemo()
        {
            SetupScene();
            CampQuestAdapterChecks.Run();
            var settings = AssetDatabase.LoadAssetAtPath<HotUpdateSettings>("Assets/Resources/HavenHotUpdateSettings.asset");
            var serialized = new SerializedObject(settings); // 序列化对象
            var previousMode = serialized.FindProperty("playMode").enumValueIndex; // 原模式
            var previousBackend = PlayerSettings.GetScriptingBackend(NamedBuildTarget.Standalone); // 原脚本后端
            var previousHybrid = SettingsUtil.Enable; // 原热更开关
            var previousSubtarget = EditorUserBuildSettings.standaloneBuildSubtarget; // 原构建子目标
            try
            {
                if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.StandaloneWindows64)
                    throw new BuildFailedException("Switch the active build target to Windows x64 before building the camp demo.");
                // CompilePlayerScripts inherits this setting, even when BuildPlayer later specifies Player.
                // A lingering Dedicated Server target otherwise compiles hotfix DLLs against the wrong .NET profile.
                EditorUserBuildSettings.standaloneBuildSubtarget = StandaloneBuildSubtarget.Player;
                SettingsUtil.Enable = true;
                PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, ScriptingImplementation.IL2CPP);
                HavenFrameworkSetup.GenerateAllAndPrepareAssets();
                HavenContentBuilder.BuildBaselineForPlayer(false);
                serialized.Update();
                serialized.FindProperty("playMode").enumValueIndex = (int)HotUpdatePlayMode.Offline;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                AssetDatabase.SaveAssets();
                var output = "Build/WindowsCampQuest/HavenCamp.exe"; // 演示程序输出路径
                Directory.CreateDirectory(Path.GetDirectoryName(output));
                var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                {
                    scenes = new[] { ScenePath }, locationPathName = output,
                    target = BuildTarget.StandaloneWindows64, targetGroup = BuildTargetGroup.Standalone,
                    subtarget = (int)StandaloneBuildSubtarget.Player,
                    options = BuildOptions.Development | BuildOptions.AllowDebugging
                });
                if (report.summary.result != BuildResult.Succeeded)
                    throw new BuildFailedException("Camp quest demo build failed: " + report.summary.totalErrors);
                Debug.Log("[Haven Camp] Offline Windows demo built: " + Path.GetFullPath(output));
            }
            finally
            {
                // 无论构建是否成功，都恢复编辑器原来的资源模式和脚本后端。
                serialized.Update();
                serialized.FindProperty("playMode").enumValueIndex = previousMode;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                AssetDatabase.SaveAssets();
                SettingsUtil.Enable = previousHybrid;
                PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, previousBackend);
                EditorUserBuildSettings.standaloneBuildSubtarget = previousSubtarget;
            }
        }

        // 确保文本组件所需的基础资源可用。
        private static void EnsureTmp()
        {
            const string settingsPath = "Assets/TextMesh Pro/Resources/TMP Settings.asset"; // 配置路径
            if (!AssetDatabase.LoadAssetAtPath<TMP_Settings>(settingsPath) || !Shader.Find("TextMeshPro/Distance Field"))
                throw new InvalidOperationException("Import Window > TextMeshPro > Import TMP Essential Resources before preparing the camp scene.");
            // Remove only the temporary settings created during initial camp setup; keep one resource by this name.
            const string temporarySettings = "Assets/HavenCamp/Resources/TMP Settings.asset"; // 临时配置
            if (AssetDatabase.LoadAssetAtPath<TMP_Settings>(temporarySettings)) AssetDatabase.DeleteAsset(temporarySettings);
        }

        // 准备能显示中文的字体资源。
        private static TMP_FontAsset EnsureFont()
        {
            const string assetPath = "Assets/HavenCamp/Fonts/HavenChinese.asset"; // 工程资源路径
            var existing = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(assetPath); // 已有对象
            if (existing) return existing;
            var source = AssetDatabase.LoadAssetAtPath<Font>("Assets/HavenCamp/Fonts/NotoSansCJKsc-Regular.otf");
            if (!source) throw new FileNotFoundException("Noto Chinese font has not been imported.");
            var font = TMP_FontAsset.CreateFontAsset(source, 60, 6, GlyphRenderMode.SDFAA, 2048, 2048, AtlasPopulationMode.Dynamic, true);
            font.name = "HavenChinese";
            AssetDatabase.CreateAsset(font, assetPath);
            AssetDatabase.AddObjectToAsset(font.material, font);
            // 将字体图集作为依赖一起保存。
            foreach (var texture in font.atlasTextures) AssetDatabase.AddObjectToAsset(texture, font);
            TMP_Settings.defaultFontAsset = font;
            EditorUtility.SetDirty(TMP_Settings.instance);
            EditorUtility.SetDirty(font);
            AssetDatabase.SaveAssets();
            return font;
        }

        // 组装带交互与标识的管事预制体。
        // font 为字体资源。
        private static GameObject CreateStewardPrefab(TMP_FontAsset font)
        {
            const string path = "Assets/HavenCamp/Prefabs/CampSteward.prefab";
            Directory.CreateDirectory("Assets/HavenCamp/Prefabs");
            var root = new GameObject("营地管事"); // 根节点
            var playerPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(Art + "Prefabs/PlayerCharacterGirl.prefab"); // 玩家预制体
            var source = playerPrefab.GetComponentInChildren<Animator>(true);
            if (!source) throw new InvalidOperationException("Player model has no animator.");
            var model = Object.Instantiate(source.gameObject, root.transform); // 管事角色模型
            model.name = "Steward Visual";
            model.transform.localPosition = Vector3.zero;
            // 移除模型原有行为，防止管事复制玩家控制逻辑。
            foreach (var script in model.GetComponentsInChildren<MonoBehaviour>(true)) Object.DestroyImmediate(script);
            // 清除原模型碰撞体，避免重复响应交互。
            foreach (var collider in model.GetComponentsInChildren<Collider>(true)) Object.DestroyImmediate(collider);
            // 移除来源模型的刚体，避免独立物理模拟。
            foreach (var body in model.GetComponentsInChildren<Rigidbody>(true)) Object.DestroyImmediate(body);
            var animator = model.GetComponent<Animator>(); // 动画控制器
            animator.applyRootMotion = false;
            var capsule = root.AddComponent<CapsuleCollider>(); // 胶囊碰撞体
            capsule.center = new Vector3(0, 0.85f, 0);
            capsule.height = 1.7f;
            capsule.radius = 0.35f;
            var selectable = root.AddComponent<Selectable>(); // 可交互对象
            selectable.type = SelectableType.Interact;
            selectable.use_range = 2.5f;
            selectable.actions = Array.Empty<SAction>();
            selectable.groups = Array.Empty<GroupData>();
            selectable.always_run_scripts = true;
            root.AddComponent<CampQuestSteward>();
            var labelObject = new GameObject("Steward name"); // 文字节点
            labelObject.transform.SetParent(root.transform, false);
            labelObject.transform.localPosition = new Vector3(0, 2.3f, 0);
            var label = labelObject.AddComponent<TextMeshPro>(); // 显示标签
            label.font = font;
            label.text = "营地管事";
            label.fontSize = 3;
            label.alignment = TextAlignmentOptions.Center;
            label.color = new Color(1f, 0.88f, 0.55f);
            label.rectTransform.sizeDelta = new Vector2(5, 1);
            labelObject.AddComponent<CampQuestNameplate>();
            var prefab = PrefabUtility.SaveAsPrefabAsset(root, path); // 预制体
            Object.DestroyImmediate(root);
            return prefab;
        }

        // 向场景补充可用于完成委托的物资。
        // root（根节点）、origin（参考原点）、id（唯一标识）、count（数量）、side（侧向偏移）。
        private static void AddSupplies(Transform root, Vector3 origin, string id, int count, float side)
        {
            var data = Resources.LoadAll<ItemData>("Items").Single(item => item.id == id);
            // 按设定数量逐个计算物资落点。
            for (var index = 0; index < count; index++)
            {
                var item = (GameObject)PrefabUtility.InstantiatePrefab(data.item_prefab.gameObject, root);
                item.name = "Camp supply " + id + " " + index;
                item.transform.position = Grounded(origin + new Vector3(side, 0, 3f + index * 1.25f));
                item.GetComponent<Item>().quantity = 2;
                item.GetComponent<UniqueID>().unique_id = "haven-camp-supply-" + id + "-" + index;
            }
        }

        // 通过地面检测确定放置点高度。
        // point 为目标点。
        private static Vector3 Grounded(Vector3 point)
        {
            if (NavMesh.SamplePosition(point, out var hit, 12f, NavMesh.AllAreas)) return hit.position;
            if (Physics.Raycast(point + Vector3.up * 20, Vector3.down, out var floor, 50f, 1 << 9)) return floor.point;
            throw new InvalidOperationException("Could not find walkable ground near the camp spawn.");
        }
    }
}
