using System;
using System.Collections.Generic;
using System.Linq;
using Haven.Camp.UI;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Haven.Camp.Editor
{
    // 生成切换场景期间显示进度的加载页。
    public static class LoadingSceneBuilder
    {
        public const string ScenePath = "Assets/Scenes/Loading.unity"; // 场景资源路径
        private const string MainMenuScenePath = "Assets/Scenes/MainMenu.unity"; // 主菜单场景路径
        private const string BackgroundPath = "Assets/Art/淘宝ui素材/RuntimeSprites/Auth/UI_Auth_TitleStart_Background.png"; // 背景图路径
        private const string ContrastPath = "Assets/Art/淘宝ui素材/RuntimeSprites/Auth/UI_Auth_TitleStart_Contrast.png"; // 对比层资源路径
        private const string FontPath = "Assets/HavenCamp/Fonts/HavenChinese.asset"; // 字体路径
        private const string LatinFontPath = "Assets/TextMesh Pro/Resources/Fonts & Materials/LiberationSans SDF.asset"; // 西文字体路径

        // 加载页缺失时才创建，保留现有场景。
        [InitializeOnLoadMethod]
        private static void EnsureLoadingSceneExists()
        {
            if (Application.isBatchMode)
                return;

            EditorApplication.delayCall += () =>
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling ||
                    AssetDatabase.LoadAssetAtPath<SceneAsset>(ScenePath))
                    return;
                CreateOrRefresh();
            };
        }

        // 重建界面层次并连接进度显示组件。
        [MenuItem("Haven/Loading Scene/Create or Refresh")]
        public static void CreateOrRefresh()
        {
            var background = LoadRequired<Sprite>(BackgroundPath); // 背景
            var contrast = LoadRequired<Sprite>(ContrastPath); // 对比层
            var font = LoadRequired<TMP_FontAsset>(FontPath); // 字体资源
            var latinFont = LoadRequired<TMP_FontAsset>(LatinFontPath); // 西文字体

            var previousScene = SceneManager.GetActiveScene(); // 原场景
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            try
            {
                SceneManager.SetActiveScene(scene);
                var canvas = CreateCanvas(); // 画布
                CreateFullScreenImage(canvas.transform, "Forest Background", background, Color.white);
                CreateFullScreenImage(canvas.transform, "Contrast Overlay", contrast, new Color(1f, 1f, 1f, 0.78f));

                CreateText(canvas.transform, "Game Title", "PROJECT HAVEN", latinFont, 52f, FontStyles.Bold,
                    new Color(0.93f, 0.94f, 0.82f), new Vector2(0f, 245f), new Vector2(760f, 90f));
                CreateText(canvas.transform, "Loading Title", "正在前往避难所", font, 34f, FontStyles.Bold,
                    new Color(0.72f, 0.95f, 0.59f), new Vector2(0f, 155f), new Vector2(760f, 70f));
                CreateText(canvas.transform, "Loading Hint", "世界正在生成，请稍候", font, 18f, FontStyles.Normal,
                    new Color(0.76f, 0.82f, 0.75f), new Vector2(0f, 105f), new Vector2(700f, 44f));

                var track = CreateImage(canvas.transform, "Progress Track", new Color(0.015f, 0.025f, 0.04f, 0.9f),
                    new Vector2(0f, -160f), new Vector2(720f, 24f));
                var fill = CreateImage(track.transform, "Progress Fill", new Color(0.55f, 0.9f, 0.38f, 1f), Vector2.zero, Vector2.zero); // 进度填充
                Stretch(fill.rectTransform, new Vector2(3f, 3f), new Vector2(-3f, -3f));
                fill.type = Image.Type.Filled;
                fill.fillMethod = Image.FillMethod.Horizontal;
                fill.fillOrigin = 0;
                fill.fillAmount = 0f;

                var status = CreateText(canvas.transform, "Loading Status", "正在准备…", font, 18f, FontStyles.Normal,
                    new Color(0.88f, 0.91f, 0.82f), new Vector2(0f, -215f), new Vector2(760f, 48f));
                var percent = CreateText(canvas.transform, "Loading Percent", "0%", latinFont, 18f, FontStyles.Bold,
                    new Color(0.72f, 0.95f, 0.59f), new Vector2(0f, -260f), new Vector2(220f, 42f));

                var controller = canvas.gameObject.AddComponent<LoadingSceneController>();
                // 将进度条与两种文字显示交给同一个加载控制器。
                controller.Configure(fill, status, percent);

                EditorSceneManager.MarkSceneDirty(scene);
                if (!EditorSceneManager.SaveScene(scene, ScenePath))
                    throw new InvalidOperationException($"Could not save {ScenePath}.");
            }
            finally
            {
                if (previousScene.IsValid() && previousScene.isLoaded)
                    SceneManager.SetActiveScene(previousScene);
                EditorSceneManager.CloseScene(scene, true);
            }

            RegisterBuildScene();
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            Debug.Log($"[Haven] Loading scene is ready: {ScenePath}");
        }

        // 核对加载场景及其依赖。
        [MenuItem("Haven/Loading Scene/Validate")]
        public static void Validate()
        {
            if (!AssetDatabase.LoadAssetAtPath<SceneAsset>(ScenePath))
                throw new InvalidOperationException("Loading scene does not exist.");
            var scenes = EditorBuildSettings.scenes.Where(item => item.enabled).Select(item => item.path).ToArray(); // 场景列表
            if (!scenes.Contains(ScenePath) || Array.IndexOf(scenes, ScenePath) <= Array.IndexOf(scenes, MainMenuScenePath))
                throw new InvalidOperationException("Loading scene must be enabled after MainMenu in Build Settings.");
            Debug.Log("[Haven] Loading scene validation passed.");
        }

        // 为批处理构建准备加载页。
        public static void SetupLoadingSceneBatch()
        {
            CreateOrRefresh();
            Validate();
        }

        // 创建随屏幕缩放的画布。
        private static Canvas CreateCanvas()
        {
            var root = new GameObject("Loading Canvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            var canvas = root.GetComponent<Canvas>(); // 画布
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            var scaler = root.GetComponent<CanvasScaler>(); // 画布缩放器
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;
            return canvas;
        }

        // 将背景铺满父容器。
        // parent（父节点）、name（界面节点名称）、sprite（图像资源）、color（控件颜色）。
        private static void CreateFullScreenImage(Transform parent, string name, Sprite sprite, Color color)
        {
            var image = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image)).GetComponent<Image>(); // 图像
            image.transform.SetParent(parent, false);
            Stretch(image.rectTransform, Vector2.zero, Vector2.zero);
            image.sprite = sprite;
            image.color = color;
            image.preserveAspect = false;
            image.raycastTarget = false;
        }

        // 创建可配置颜色和位置的图像节点。
        // parent（父节点）、name（界面节点名称）、color（控件颜色）、position（控件锚点位置）、size（大小）。
        private static Image CreateImage(Transform parent, string name, Color color, Vector2 position, Vector2 size)
        {
            var image = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image)).GetComponent<Image>(); // 图像
            image.transform.SetParent(parent, false);
            image.rectTransform.anchorMin = image.rectTransform.anchorMax = new Vector2(0.5f, 0.5f);
            image.rectTransform.anchoredPosition = position;
            image.rectTransform.sizeDelta = size;
            image.color = color;
            image.raycastTarget = false;
            return image;
        }

        // 创建加载提示或进度文字。
        // parent（父节点）、name（界面节点名称）、value（控件显示文字）、font（字体资源）、size（文字大小）。
        // style（显示样式）、color（控件颜色）、position（控件锚点位置）、dimensions（宽高）。
        private static TextMeshProUGUI CreateText(Transform parent, string name, string value, TMP_FontAsset font,
            float size, FontStyles style, Color color, Vector2 position, Vector2 dimensions)
        {
            var text = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
            text.transform.SetParent(parent, false);
            text.rectTransform.anchorMin = text.rectTransform.anchorMax = new Vector2(0.5f, 0.5f);
            text.rectTransform.anchoredPosition = position;
            text.rectTransform.sizeDelta = dimensions;
            text.text = value;
            text.font = font;
            text.fontSize = size;
            text.fontStyle = style;
            text.color = color;
            text.alignment = TextAlignmentOptions.Center;
            text.enableWordWrapping = false;
            text.raycastTarget = false;
            return text;
        }

        // 将加载页登记到构建列表。
        private static void RegisterBuildScene()
        {
            var priority = new[] { MainMenuScenePath, ScenePath }; // 优先级
            var remaining = EditorBuildSettings.scenes.Where(item => !priority.Contains(item.path)).ToList(); // 剩余量
            var scenes = new List<EditorBuildSettingsScene>(); // 场景列表
            scenes.AddRange(priority.Select(path => new EditorBuildSettingsScene(path, true)));
            scenes.AddRange(remaining);
            EditorBuildSettings.scenes = scenes.ToArray();
        }

        // 按路径读取必需资源，缺失时指出问题。
        // path 为路径。
        private static T LoadRequired<T>(string path) where T : UnityEngine.Object
        {
            var asset = AssetDatabase.LoadAssetAtPath<T>(path); // 资源对象
            if (!asset)
                throw new InvalidOperationException($"Required loading scene asset is missing: {path}");
            return asset;
        }

        // 将锚点拉到父容器四角并消除边距。
        // rect（布局矩形）、insetMin（左下边距）、insetMax（右上边距）。
        private static void Stretch(RectTransform rect, Vector2 insetMin, Vector2 insetMax)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = insetMin;
            rect.offsetMax = insetMax;
        }
    }
}
