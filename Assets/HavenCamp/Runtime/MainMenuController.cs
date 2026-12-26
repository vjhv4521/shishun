using System.Collections;
using Haven.Framework.Bootstrap;
using Haven.Framework.Core;
using Haven.Framework.Scenes;
using Haven.Framework.Services;
using Haven.Networking;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Haven.Camp.UI
{
    // 管理单机、开房与加入房间三种启动路径。
    [DisallowMultipleComponent]
    public sealed class MainMenuController : MonoBehaviour
    {
        // 标识进入游戏前需要完成的联机动作。
        private enum LaunchMode
        {
            None, // 未选择
            Host, // 开房模式
            Client // 客户端模式
        }

        // 主页面。
        [Header("Pages")]
        [SerializeField] private GameObject mainPanel;
        [SerializeField] private GameObject modePanel; // 模式选择页
        [SerializeField] private GameObject multiplayerPanel; // 多人页面

        // 开始按钮。
        [Header("Controls")]
        [SerializeField] private Button startButton;
        [SerializeField] private Button quitButton; // 退出按钮
        [SerializeField] private Button singlePlayerButton; // 单机入口
        [SerializeField] private Button multiplayerButton; // 多人按钮
        [SerializeField] private Button createRoomButton; // 建房按钮
        [SerializeField] private Button joinRoomButton; // 加入房间按钮
        [SerializeField] private Button modeBackButton; // 模式页返回按钮
        [SerializeField] private Button multiplayerBackButton; // 联机页返回按钮
        [SerializeField] private TMP_InputField addressInput; // 地址输入框
        [SerializeField] private TMP_Text statusLabel; // 状态文字

        // 单人场景。
        [Header("Scenes")]
        [SerializeField] private string singlePlayerScene = "WorldGenMap";
        [SerializeField] private string multiplayerScene = "FrameworkDemo"; // 多人场景
        [SerializeField, Min(5f)] private float frameworkStartupTimeout = 30f; // 框架启动等待上限

        private Button[] _actionButtons; // 操作按钮集合
        private HavenNetworkSettings _networkSettings; // 网络设置
        private bool _busy; // 是否正在处理请求
        private bool _sceneLoaded; // 场景是否已加载

        // 准备菜单及默认页面。
        private void Awake()
        {
            _networkSettings = Resources.Load<HavenNetworkSettings>(HavenNetworkSettings.DefaultResourceName);
            if (_networkSettings)
            {
                singlePlayerScene = _networkSettings.SinglePlayerSceneName;
                multiplayerScene = _networkSettings.MultiplayerSceneName;
            }
            _actionButtons = new[]
            {
                startButton,
                quitButton,
                singlePlayerButton,
                multiplayerButton,
                createRoomButton,
                joinRoomButton,
                modeBackButton,
                multiplayerBackButton
            };

            startButton.onClick.AddListener(ShowModeSelection);
            quitButton.onClick.AddListener(QuitGame);
            // 将每个按钮关联到对应的页面跳转或启动流程。
            singlePlayerButton.onClick.AddListener(StartSinglePlayer);
            multiplayerButton.onClick.AddListener(ShowMultiplayerSelection);
            createRoomButton.onClick.AddListener(CreateRoom);
            joinRoomButton.onClick.AddListener(JoinRoom);
            modeBackButton.onClick.AddListener(ShowMain);
            multiplayerBackButton.onClick.AddListener(ShowModeSelection);

            var defaultHost = _networkSettings ? _networkSettings.DefaultHost : "127.0.0.1"; // 默认主机
            var defaultPort = _networkSettings ? _networkSettings.Port : (ushort)7770; // 默认端口
            addressInput.text = $"{defaultHost}:{defaultPort}";
            ShowMain();
        }

        // 释放菜单使用的监听和引用。
        private void OnDestroy()
        {
            if (startButton)
                startButton.onClick.RemoveListener(ShowModeSelection);
            if (quitButton)
                quitButton.onClick.RemoveListener(QuitGame);
            if (singlePlayerButton)
                singlePlayerButton.onClick.RemoveListener(StartSinglePlayer);
            if (multiplayerButton)
                multiplayerButton.onClick.RemoveListener(ShowMultiplayerSelection);
            if (createRoomButton)
                createRoomButton.onClick.RemoveListener(CreateRoom);
            if (joinRoomButton)
                joinRoomButton.onClick.RemoveListener(JoinRoom);
            if (modeBackButton)
                modeBackButton.onClick.RemoveListener(ShowMain);
            if (multiplayerBackButton)
                multiplayerBackButton.onClick.RemoveListener(ShowModeSelection);
        }

        // 根据输入与当前启动状态处理页面变化。
        private void Update()
        {
            var keyboard = Keyboard.current; // 键盘
            if (_busy || !mainPanel || !modePanel || !multiplayerPanel || keyboard == null || !keyboard.escapeKey.wasPressedThisFrame)
                return;
            if (multiplayerPanel.activeSelf)
                ShowModeSelection();
            else if (modePanel.activeSelf)
                ShowMain();
        }

        // 返回主界面。
        private void ShowMain()
        {
            SetPage(mainPanel);
            SetStatus(string.Empty, false);
        }

        // 显示单机与多人模式选择。
        private void ShowModeSelection()
        {
            SetPage(modePanel);
            SetStatus("请选择游戏模式", false);
        }

        // 展示开房和加入房间的入口。
        private void ShowMultiplayerSelection()
        {
            SetPage(multiplayerPanel);
            SetStatus("局域网直连（无大厅列表）：创建房间，或输入房主地址加入", false);
            addressInput.Select();
        }

        // 选择本地进度并进入游戏。
        private void StartSinglePlayer()
        {
            if (!_busy)
                StartCoroutine(LoadGame(singlePlayerScene, LaunchMode.None, default));
        }

        // 以房主身份启动联机流程。
        private void CreateRoom()
        {
            if (_busy)
                return;
            var port = _networkSettings ? _networkSettings.Port : (ushort)7770; // 连接端口
            SetStatus("正在启动本机 Host；进入后会显示可分享的局域网地址", false);
            StartCoroutine(LoadGame(multiplayerScene, LaunchMode.Host, new NetworkEndpoint("127.0.0.1", port)));
        }

        // 使用输入的联机信息进入已有房间。
        private void JoinRoom()
        {
            if (_busy)
                return;
            var port = _networkSettings ? _networkSettings.Port : (ushort)7770; // 连接端口
            // 端点解析失败时留在菜单，避免加载场景后才发现地址无效。
            if (!NetworkEndpoint.TryParse(addressInput.text, port, out var endpoint))
            {
                SetStatus("地址格式无效，请输入 IP 或 IP:端口", true);
                addressInput.Select();
                return;
            }

            StartCoroutine(LoadGame(multiplayerScene, LaunchMode.Client, endpoint));
        }

        // 按启动方式协调服务就绪、联机和场景切换。
        // sceneName（场景名称）、launchMode（启动方式）、endpoint（连接地址）。
        private IEnumerator LoadGame(string sceneName, LaunchMode launchMode, NetworkEndpoint endpoint)
        {
            SetBusy(true);
            SetStatus(launchMode == LaunchMode.Host ? "正在创建本机房间；进入后将显示可分享地址…" : launchMode == LaunchMode.Client ? "正在加入房间并校验版本…" : "正在进入游戏…", false);
            DontDestroyOnLoad(gameObject);

            var transition = SceneTransitionService.LoadScene(sceneName); // 场景切换请求
            yield return transition;
            if (!transition.Succeeded)
            {
                FailLaunch(transition.Error ?? $"无法加载场景：{sceneName}");
                yield break;
            }

            _sceneLoaded = true;
            yield return null;
            var bootstrap = GameBootstrap.Instance; // 框架入口
            if (!bootstrap)
            {
                FailLaunch("框架启动器不存在，无法进入游戏。");
                yield break;
            }

            bootstrap.RestartForCurrentScene();
            var deadline = Time.realtimeSinceStartup + frameworkStartupTimeout; // 等待截止时刻
            // 等待框架退出启动阶段，避免界面在依赖未就绪时直接开房。
            while (bootstrap.State == BootstrapState.Starting && Time.realtimeSinceStartup < deadline)
                yield return null;

            if (bootstrap.State != BootstrapState.Running)
            {
                FailLaunch(bootstrap.LastError?.Message ?? "框架启动超时，请查看日志。");
                yield break;
            }

            // 单机分支无需连接，框架就绪后即可撤销启动界面。
            if (launchMode == LaunchMode.None)
            {
                Destroy(gameObject);
                yield break;
            }

            FrameworkResult result = default;
            var completed = false;
            // 房主启动本地服务，加入者只建立到目标地址的连接。
            if (launchMode == LaunchMode.Host)
            {
                if (!bootstrap.Context.Services.TryResolve<INetworkHostService>(out var hostService))
                {
                    FailLaunch("当前场景未安装房间服务。");
                    yield break;
                }
                yield return hostService.StartHost(endpoint, value =>
                {
                    result = value;
                    completed = true;
                });
            }
            else
            {
                // 加入方只需要客户端连接服务，连接目标来自前面解析的地址。
                if (!bootstrap.Context.Services.TryResolve<INetworkService>(out var networkService))
                {
                    FailLaunch("当前场景未安装联机服务。");
                    yield break;
                }
                yield return networkService.Connect(endpoint, value =>
                {
                    result = value;
                    completed = true;
                });
            }

            // 协程结束还必须收到成功回调，不能仅凭返回就进入房间。
            if (!completed || !result.Succeeded)
            {
                FailLaunch(result.Error?.Message ?? "连接没有完成，请在联机场景中重试。");
                yield break;
            }

            Destroy(gameObject);
        }

        // 只激活选中的菜单页。
        // activePage 为当前页面。
        private void SetPage(GameObject activePage)
        {
            mainPanel.SetActive(activePage == mainPanel);
            modePanel.SetActive(activePage == modePanel);
            multiplayerPanel.SetActive(activePage == multiplayerPanel);
        }

        // 切换操作可用性，防止连续点击并发启动。
        // value 表示是否暂时禁用操作。
        private void SetBusy(bool value)
        {
            _busy = value;
            // 统一控制页面中的操作按钮，阻止并发启动。
            foreach (var button in _actionButtons)
            {
                if (button)
                    button.interactable = !value;
            }
            if (addressInput)
                addressInput.interactable = !value;
        }

        // 显示当前操作的进度或原因。
        // message（消息内容）、isError（是否显示错误）。
        private void SetStatus(string message, bool isError)
        {
            statusLabel.text = message;
            statusLabel.color = isError ? new Color(1f, 0.48f, 0.38f) : new Color(0.82f, 0.91f, 0.82f);
            statusLabel.gameObject.SetActive(!string.IsNullOrEmpty(message));
        }

        // 启动失败时恢复可操作状态并提示玩家。
        // message 为消息内容。
        private void FailLaunch(string message)
        {
            Debug.LogError($"[Haven Menu] {message}");
            // 已经切走场景时销毁原菜单，仍在原页时恢复按钮并展示故障。
            if (_sceneLoaded)
            {
                Destroy(gameObject);
                return;
            }

            SetBusy(false);
            SetStatus(message, true);
        }

        // 退出应用或结束编辑器播放。
        private static void QuitGame()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }
    }
}
