using System;
using System.Collections;
using Haven.Framework.Core;

namespace Haven.Framework.Services
{
    // 描述网络连接各阶段及失败状态。
    public enum NetworkState
    {
        Idle, // 空闲状态
        Starting, // 正在启动
        Connecting, // 正在连接
        Connected, // 连接成功
        Failed, // 失败回调
        Disconnected // 连接已断开
    }

    // 约束网络事件可以引发的阶段变化。
    public sealed class NetworkStateMachine
    {
        public NetworkState State { get; private set; } = NetworkState.Idle; // 当前状态

        // 仅在允许时应用目标状态。
        // next 为下一状态。
        public bool TryTransition(NetworkState next)
        {
            if (!CanTransition(State, next))
                return false;
            State = next;
            return true;
        }

        // 恢复初始连接状态。
        // state 为当前状态。
        public void Reset(NetworkState state = NetworkState.Idle)
        {
            State = state;
        }

        // 核对当前状态允许到达的后继状态。
        // current（当前值）、next（下一状态）。
        public static bool CanTransition(NetworkState current, NetworkState next)
        {
            if (current == next)
                return false;

            // 从当前阶段选择合法的下一步。
            switch (current)
            {
                case NetworkState.Idle:
                    return next == NetworkState.Starting || next == NetworkState.Disconnected;
                case NetworkState.Starting:
                    return next == NetworkState.Connecting || next == NetworkState.Failed || next == NetworkState.Disconnected;
                case NetworkState.Connecting:
                    return next == NetworkState.Connected || next == NetworkState.Failed || next == NetworkState.Disconnected;
                case NetworkState.Connected:
                    return next == NetworkState.Failed || next == NetworkState.Disconnected;
                case NetworkState.Failed:
                    return next == NetworkState.Starting || next == NetworkState.Disconnected || next == NetworkState.Idle;
                case NetworkState.Disconnected:
                    return next == NetworkState.Starting || next == NetworkState.Idle;
                default:
                    return false;
            }
        }
    }

    // 组合通信主机和端口。
    [Serializable]
    public readonly struct NetworkEndpoint
    {
        // 保存地址与端口。
        // host（目标主机地址）、port（连接端口）。
        public NetworkEndpoint(string host, ushort port)
        {
            Host = string.IsNullOrWhiteSpace(host) ? "127.0.0.1" : host.Trim();
            Port = port == 0 ? (ushort)7770 : port;
        }

        public string Host { get; } // 目标主机地址
        public ushort Port { get; } // 连接端口

        // 生成供界面显示的连接地址。
        public override string ToString()
        {
            return $"{Host}:{Port}";
        }

        // 拆分输入并校验地址、端口及默认值。
        // value（输入的主机与端口）、defaultPort（默认端口）、endpoint（解析得到的主机和端口）。
        public static bool TryParse(string value, ushort defaultPort, out NetworkEndpoint endpoint)
        {
            endpoint = default;
            if (string.IsNullOrWhiteSpace(value))
                return false;

            var normalized = value.Trim(); // 规范化结果
            if (normalized.Contains("://", StringComparison.Ordinal) ||
                normalized.IndexOfAny(new[] { '/', '\\', ' ', '\t', '\r', '\n' }) >= 0)
                return false;

            var host = normalized; // 目标主机地址
            var port = defaultPort == 0 ? (ushort)7770 : defaultPort; // 连接端口
            var separator = normalized.LastIndexOf(':'); // 分隔符
            // 显式端口优先，未提供端口时保留默认设置。
            if (separator >= 0)
            {
                host = normalized.Substring(0, separator);
                var portText = normalized.Substring(separator + 1); // 端口文本
                if (string.IsNullOrWhiteSpace(host) || !ushort.TryParse(portText, out port) || port == 0)
                    return false;
            }

            if (host.Length > 253 || host.StartsWith(".", StringComparison.Ordinal) || host.EndsWith(".", StringComparison.Ordinal))
                return false;
            // 逐字符核对主机部分是否包含非法内容。
            for (var index = 0; index < host.Length; index++)
            {
                var character = host[index]; // 待检查字符
                if (!char.IsLetterOrDigit(character) && character != '.' && character != '-')
                    return false;
            }

            endpoint = new NetworkEndpoint(host, port);
            return true;
        }
    }

    // 通知订阅者连接状态发生变化。
    public readonly struct NetworkStateChanged
    {
        // 保存状态转换所需的信息。
        // previous（变化前的值）、current（当前值）、reason（原因说明）。
        public NetworkStateChanged(NetworkState previous, NetworkState current, string reason = null)
        {
            Previous = previous;
            Current = current;
            Reason = reason ?? string.Empty;
        }

        public NetworkState Previous { get; } // 变化前的值
        public NetworkState Current { get; } // 当前连接状态
        public string Reason { get; } // 原因说明
    }

    // 记录联网人数的变化。
    public readonly struct NetworkPeerCountChanged
    {
        // 封装最新连接数量。
        // count 为当前连接人数。
        public NetworkPeerCountChanged(int count)
        {
            Count = Math.Max(0, count);
        }

        public int Count { get; } // 当前连接人数
    }

    // 定义与底层传输实现无关的连接操作。
    public interface INetworkService
    {
        NetworkState State { get; } // 当前状态
        bool IsConnected { get; } // 是否已连接
        int ConnectedPeerCount { get; } // 已连接节点数
        NetworkEndpoint ConnectedEndpoint { get; } // 当前连接端点
        FrameworkError LastError { get; } // 最近错误
        // 异步建立到指定端点的连接。
        // endpoint（解析得到的主机和端口）、completed（接收处理结果的回调）。
        IEnumerator Connect(NetworkEndpoint endpoint, Action<FrameworkResult> completed);
        // 关闭客户端连接。
        void Disconnect();
    }

    // 定义本机承载房间的启动和停止操作。
    public interface INetworkHostService
    {
        bool IsHosting { get; } // 是否承载房间
        NetworkEndpoint ShareEndpoint { get; } // 供其他设备连接的地址
        int MaximumPlayers { get; } // 房间人数上限
        // 在本机启动主机。
        // endpoint（解析得到的主机和端口）、completed（接收处理结果的回调）。
        IEnumerator StartHost(NetworkEndpoint endpoint, Action<FrameworkResult> completed);
        // 停止本机承载的网络会话。
        void StopHost();
    }

    // 区分在线生成与本地回退的任务。
    public enum AiQuestSource
    {
        DeepSeek, // 模型服务
        LocalFallback // 本地回退
    }

    // 表示一次带玩家输入的任务请求。
    [Serializable]
    public struct AiQuestRequest
    {
        public string NpcId; // 交互角色编号
        public string PlayerMessage; // 玩家发言

        // 保存生成任务所需的请求字段。
        // npcId（交互角色编号）、playerMessage（玩家发言）。
        public AiQuestRequest(string npcId, string playerMessage)
        {
            NpcId = npcId ?? string.Empty;
            PlayerMessage = playerMessage ?? string.Empty;
        }
    }

    // 承接任务内容及来源。
    [Serializable]
    public struct AiQuestResponse
    {
        public string RequestId; // 请求标识
        public string Dialogue; // 管事对白
        public string QuestType; // 任务类别
        public string TargetId; // 目标标识
        public int Count; // 当前连接人数
        public string RewardId; // 奖励标识
        public AiQuestSource Source; // 数据来源
    }

    // 表示任务成功生成的通知。
    public readonly struct AiQuestCompleted
    {
        // 携带生成结果供订阅方读取。
        // response 为服务响应。
        public AiQuestCompleted(AiQuestResponse response)
        {
            Response = response;
        }

        public AiQuestResponse Response { get; } // 服务响应
    }

    // 表示任务生成失败的通知。
    public readonly struct AiQuestFailed
    {
        // 保留请求失败原因。
        // error 为失败原因。
        public AiQuestFailed(FrameworkError error)
        {
            Error = error;
        }

        public FrameworkError Error { get; } // 失败原因
    }

    // 抽象任务生成的异步入口。
    public interface ILLMService
    {
        // 提交任务需求并通过回调返回处理结果。
        // request（请求数据）、completed（接收处理结果的回调）。
        IEnumerator RequestQuest(AiQuestRequest request, Action<FrameworkResult<AiQuestResponse>> completed);
    }
}
