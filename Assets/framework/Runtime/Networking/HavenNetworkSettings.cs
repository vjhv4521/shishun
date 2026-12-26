using System;
using UnityEngine;

namespace Haven.Networking
{
    // 指定底层联机传输方式。
    public enum HavenTransportProtocol
    {
        TugboatUdp // 基于UDP的传输方式
    }

    // 集中保存连接、房间、场景和网关相关设置。
    [CreateAssetMenu(fileName = "HavenNetworkSettings", menuName = "Haven/Network Settings")]
    public sealed class HavenNetworkSettings : ScriptableObject
    {
        public const string DefaultResourceName = "HavenNetworkSettings"; // 默认配置资源名

        // 传输协议。
        [Header("FishNet")]
        [SerializeField] private HavenTransportProtocol transportProtocol = HavenTransportProtocol.TugboatUdp;
        [SerializeField] private string defaultHost = "127.0.0.1"; // 默认主机
        [SerializeField] private ushort port = 7770; // 连接端口
        [SerializeField, Range(2, 4)] private int maximumPlayers = 4; // 房间人数上限
        [SerializeField, Range(5, 16)] private int maximumConnections = 8; // 连接数上限
        [SerializeField, Range(2, 4)] private int minimumPlayers = 2; // 开局最低人数
        [SerializeField, Min(1)] private int protocolVersion = 4; // 协议版本
        [SerializeField, Min(1f)] private float connectTimeoutSeconds = 10f; // 连接超时秒数
        [SerializeField, Min(1f)] private float roomRequestTimeoutSeconds = 10f; // 房间请求超时秒数
        [SerializeField, Min(5f)] private float roomLoadTimeoutSeconds = 30f; // 房间加载超时秒数
        [SerializeField, Min(0.02f)] private float inputSendInterval = 0.05f; // 输入发送间隔
        [SerializeField, Min(0.1f)] private float playerMoveSpeed = 4f; // 玩家移动速度

        // 菜单场景名。
        [Header("Room scenes")]
        [SerializeField] private string menuSceneName = "MainMenu";
        [SerializeField] private string singlePlayerSceneName = "WorldGenMap"; // 单人场景名
        [SerializeField] private string multiplayerSceneName = "FrameworkDemo"; // 多人场景名

        // 网关根地址。
        [Header("Server-side AIGC gateway")]
        [SerializeField] private string gatewayBaseUrl = "http://127.0.0.1:5080";
        [SerializeField] private string gatewayTokenEnvironmentVariable = "HAVEN_GATEWAY_TOKEN"; // 网关凭据环境变量名
        [SerializeField, Min(3)] private int gatewayTimeoutSeconds = 20; // 网关超时秒数
        [SerializeField, Min(0.5f)] private float aiRequestCooldownSeconds = 2f; // 生成请求冷却秒数

        public HavenTransportProtocol TransportProtocol => transportProtocol; // 传输协议
        public string TransportDisplayName => "FishNet Tugboat (UDP)"; // 传输显示名
        public string DefaultHost => string.IsNullOrWhiteSpace(defaultHost) ? "127.0.0.1" : defaultHost.Trim(); // 默认主机
        public ushort Port => port == 0 ? (ushort)7770 : port; // 连接端口
        public int MaximumPlayers => Mathf.Clamp(maximumPlayers, 2, 4); // 房间人数上限
        public int MaximumConnections => Mathf.Clamp(Mathf.Max(maximumConnections, MaximumPlayers + 1), 5, 16); // 连接数上限
        public int MinimumPlayers => Mathf.Clamp(minimumPlayers, 2, MaximumPlayers); // 开局最低人数
        public int ProtocolVersion => Mathf.Max(1, protocolVersion); // 协议版本
        public float ConnectTimeoutSeconds => Mathf.Max(1f, connectTimeoutSeconds); // 连接超时秒数
        public float RoomRequestTimeoutSeconds => Mathf.Max(1f, roomRequestTimeoutSeconds); // 房间请求超时秒数
        public float RoomLoadTimeoutSeconds => Mathf.Max(5f, roomLoadTimeoutSeconds); // 房间加载超时秒数
        public float InputSendInterval => Mathf.Max(0.02f, inputSendInterval); // 输入发送间隔
        public float PlayerMoveSpeed => Mathf.Max(0.1f, playerMoveSpeed); // 玩家移动速度
        public string MenuSceneName => SceneNameOrDefault(menuSceneName, "MainMenu"); // 菜单场景名
        public string SinglePlayerSceneName => SceneNameOrDefault(singlePlayerSceneName, "WorldGenMap"); // 单人场景名
        public string MultiplayerSceneName => SceneNameOrDefault(multiplayerSceneName, "FrameworkDemo"); // 多人场景名
        // 网关根地址。
        public string GatewayBaseUrl => string.IsNullOrWhiteSpace(gatewayBaseUrl) ? "http://127.0.0.1:5080" : gatewayBaseUrl.TrimEnd('/');
        public int GatewayTimeoutSeconds => Mathf.Max(3, gatewayTimeoutSeconds); // 网关超时秒数
        public float AiRequestCooldownSeconds => Mathf.Max(0.5f, aiRequestCooldownSeconds); // 生成请求冷却秒数

        // 网关访问凭据。
        public string GatewayToken
        {
            get
            {
                if (string.IsNullOrWhiteSpace(gatewayTokenEnvironmentVariable))
                    return string.Empty;
                return Environment.GetEnvironmentVariable(gatewayTokenEnvironmentVariable) ?? string.Empty;
            }
        }

        // 创建缺少设置资源时使用的默认配置。
        public static HavenNetworkSettings CreateRuntimeDefault()
        {
            return CreateInstance<HavenNetworkSettings>();
        }

        // 场景名称为空时使用约定的备用值。
        // value（配置的场景名称）、fallback（备用来源）。
        private static string SceneNameOrDefault(string value, string fallback)
        {
            return string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
        }
    }
}
