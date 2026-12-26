using System;
using System.Collections;
using FishNet.Managing;
using FishNet.Object;
using Haven.Framework.Composition;
using Haven.Framework.Core;
using Haven.Framework.Demo;
using Haven.Framework.Services;
using UnityEngine;

namespace Haven.Networking
{
    // 向框架提供实际 FishNet 运行服务。
    [DisallowMultipleComponent]
    public sealed class FishNetRuntimeInstaller : MonoBehaviour, IFrameworkServiceInstaller
    {
        [SerializeField] private NetworkManager networkManager; // 网络管理器
        [SerializeField] private HavenNetworkSettings settings; // 运行设置
        [SerializeField] private NetworkObject playerPrefab; // 玩家预制体

        private FrameworkContext _context; // 运行上下文
        private FishNetNetworkService _service; // 服务实例
        private FishNetRoomService _roomService; // 房间服务
        private ICoopGameplayService _gameplayService; // 协作玩法服务

        public int Order => 100; // 初始化顺序
        public HavenNetworkSettings Settings => settings; // 运行设置

        // 准备传输、角色和房间服务并登记到容器。
        // context 为运行上下文。
        public IEnumerator Install(FrameworkContext context)
        {
            _context = context ?? throw new ArgumentNullException(nameof(context));
            if (!networkManager)
                networkManager = FindAnyObjectByType<NetworkManager>();
            if (!networkManager)
                throw new InvalidOperationException("FishNetRuntimeInstaller requires a FishNet NetworkManager in the startup scene.");

            if (!settings)
                settings = Resources.Load<HavenNetworkSettings>(HavenNetworkSettings.DefaultResourceName);
            if (!settings)
            {
                settings = HavenNetworkSettings.CreateRuntimeDefault();
                GameLog.Warning("FishNet", "HavenNetworkSettings asset was not found; using local development defaults.", "NETWORK_DEFAULT_SETTINGS");
            }

            if (settings.TransportProtocol != HavenTransportProtocol.TugboatUdp)
                throw new InvalidOperationException($"Unsupported Haven transport protocol: {settings.TransportProtocol}.");

            networkManager.TransportManager.Transport.SetPort(settings.Port);
            networkManager.TransportManager.Transport.SetMaximumClients(settings.MaximumConnections);
            var authenticator = networkManager.ServerManager.GetAuthenticator() as HavenRoomAuthenticator; // 连接认证器
            // 缺少认证组件时补齐实例，再绑定当前网络设置。
            if (!authenticator)
            {
                authenticator = networkManager.GetComponent<HavenRoomAuthenticator>();
                if (!authenticator)
                    authenticator = networkManager.gameObject.AddComponent<HavenRoomAuthenticator>();
                authenticator.Configure(settings);
                networkManager.ServerManager.SetAuthenticator(authenticator);
            }
            else
            {
                authenticator.Configure(settings);
            }

            FindAnyObjectByType<HavenDemoHud>()?.SetDefaultEndpoint(settings.DefaultHost, settings.Port);
            // 让主机、网络与生存会话共用同一个连接实例，保证玩家归属一致。
            _service = new FishNetNetworkService(context, networkManager, settings, authenticator);
            _roomService = new FishNetRoomService(context, networkManager, settings, this, playerPrefab);
            _gameplayService = new SurvivalCoopGameplayFacade(_service);
            context.Services.Register<INetworkService>(_service);
            context.Services.Register<INetworkHostService>(_service);
            context.Services.Register<ILLMService>(_service);
            context.Services.Register<IRoomService>(_roomService);
            context.Services.Register<ICoopGameplayService>(_gameplayService);
            context.Services.Register<ISurvivalSessionService>(_service);

#if (UNITY_SERVER || HAVEN_SERVER_BUILD) && !UNITY_EDITOR
            // Dedicated players have no local client or menu to start the transport.
            // Install all room/gameplay handlers before accepting connections.
            // 专用服务器没有本地菜单，安装完命令处理器后直接开始接受连接。
            if (!networkManager.ServerManager.StartConnection())
                throw new InvalidOperationException($"Dedicated Server could not listen on UDP port {settings.Port}.");
            GameLog.Info("FishNet", $"Dedicated Server listening on UDP port {settings.Port}.");
#endif

            yield break;
        }

        // 按依赖关系移除并释放联网服务。
        public void Uninstall()
        {
            if (_context != null)
            {
                _context.Services.Remove<ISurvivalSessionService>(false);
                _context.Services.Remove<ICoopGameplayService>(false);
                _context.Services.Remove<IRoomService>(false);
                _context.Services.Remove<ILLMService>(false);
                _context.Services.Remove<INetworkHostService>(false);
                _context.Services.Remove<INetworkService>(false);
            }
            if (_gameplayService is IDisposable disposableGameplay)
                disposableGameplay.Dispose();
            _roomService?.Dispose();
            _service?.Dispose();
            _gameplayService = null;
            _roomService = null;
            _service = null;
            _context = null;
        }

        // 把帧推进交给需要持续运行的联网逻辑。
        private void Update()
        {
        }

        // 关联预先配置的网络管理组件。
        // manager（网络管理器）、networkSettings（网络设置）、networkPlayerPrefab（网络角色模板）。
        public void Configure(NetworkManager manager, HavenNetworkSettings networkSettings, NetworkObject networkPlayerPrefab)
        {
            networkManager = manager;
            settings = networkSettings;
            playerPrefab = networkPlayerPrefab;
        }
    }
}
