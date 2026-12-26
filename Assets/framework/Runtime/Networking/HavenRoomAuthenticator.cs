using System;
using FishNet.Authenticating;
using FishNet.Broadcast;
using FishNet.Connection;
using FishNet.Managing;
using FishNet.Transporting;
using UnityEngine;

namespace Haven.Networking
{
    // 在正式加入前核对连接所使用的协议及容量。
    [DisallowMultipleComponent]
    public sealed class HavenRoomAuthenticator : Authenticator
    {
        [SerializeField] private HavenNetworkSettings settings; // 运行设置

        public override event Action<NetworkConnection, bool> OnAuthenticationResult; // 认证结果通知
        public event Action<bool, string, string> OnClientAuthenticationResult; // 客户端认证结果通知

        public string LastClientErrorCode { get; private set; } = string.Empty; // 最近客户端错误码
        public string LastClientErrorMessage { get; private set; } = string.Empty; // 最近客户端错误信息

        // 注册握手消息及客户端连接回调。
        // networkManager 为网络管理器。
        public override void InitializeOnce(NetworkManager networkManager)
        {
            base.InitializeOnce(networkManager);
            if (!settings)
                settings = Resources.Load<HavenNetworkSettings>(HavenNetworkSettings.DefaultResourceName);
            if (!settings)
                settings = HavenNetworkSettings.CreateRuntimeDefault();

            NetworkManager.ClientManager.OnClientConnectionState += OnClientConnectionState;
            NetworkManager.ServerManager.RegisterBroadcast<RoomJoinRequest>(OnRoomJoinRequest, false);
            NetworkManager.ClientManager.RegisterBroadcast<RoomJoinResponse>(OnRoomJoinResponse);
        }

        // 注入接纳连接所需的运行配置。
        // networkSettings 为网络设置。
        public void Configure(HavenNetworkSettings networkSettings)
        {
            settings = networkSettings;
        }

        // 释放认证相关监听。
        private void OnDestroy()
        {
            if (!Initialized || !NetworkManager)
                return;
            NetworkManager.ClientManager.OnClientConnectionState -= OnClientConnectionState;
            NetworkManager.ServerManager.UnregisterBroadcast<RoomJoinRequest>(OnRoomJoinRequest);
            NetworkManager.ClientManager.UnregisterBroadcast<RoomJoinResponse>(OnRoomJoinResponse);
        }

        // 客户端建立连接后启动握手。
        // args 为网络事件参数。
        private void OnClientConnectionState(ClientConnectionStateArgs args)
        {
            if (args.ConnectionState != LocalConnectionState.Started)
                return;

            LastClientErrorCode = string.Empty;
            LastClientErrorMessage = string.Empty;
            NetworkManager.ClientManager.Broadcast(new RoomJoinRequest
            {
                ProtocolVersion = settings.ProtocolVersion
            });
        }

        // 服务端按接纳规则处理请求并反馈决定。
        // connection（网络连接）、request（请求数据）、channel（消息通道）。
        private void OnRoomJoinRequest(NetworkConnection connection, RoomJoinRequest request, Channel channel)
        {
            // 已完成握手的连接不能重复进行身份确认。
            if (connection.IsAuthenticated)
            {
                connection.Disconnect(true);
                return;
            }

            var decision = RoomAdmissionRules.Evaluate(
                request.ProtocolVersion,
                settings.ProtocolVersion,
                NetworkManager.ServerManager.Clients.Count,
                settings.MaximumPlayers);

            NetworkManager.ServerManager.Broadcast(connection, new RoomJoinResponse
            {
                Accepted = decision.Accepted,
                ErrorCode = decision.ErrorCode,
                ErrorMessage = decision.ErrorMessage
            }, false);
            OnAuthenticationResult?.Invoke(connection, decision.Accepted);
        }

        // 客户端接收握手结果并通知后续流程。
        // response（服务响应）、channel（消息通道）。
        private void OnRoomJoinResponse(RoomJoinResponse response, Channel channel)
        {
            LastClientErrorCode = response.ErrorCode ?? string.Empty;
            LastClientErrorMessage = response.ErrorMessage ?? string.Empty;
            OnClientAuthenticationResult?.Invoke(response.Accepted, LastClientErrorCode, LastClientErrorMessage);
        }

        // 携带连接方的协议声明。
        private struct RoomJoinRequest : IBroadcast
        {
            public int ProtocolVersion; // 协议版本
        }

        // 告知客户端能否继续加入。
        private struct RoomJoinResponse : IBroadcast
        {
            public bool Accepted; // 是否接受
            public string ErrorCode; // 错误码
            public string ErrorMessage; // 错误说明
        }
    }
}
