using System;
using System.Collections;
using System.Text;
using Haven.Framework.Core;
using Haven.Framework.Services;
using UnityEngine;
using UnityEngine.Networking;

namespace Haven.Networking
{
    // 在服务端将游戏任务请求转发到模型网关。
    internal sealed class GatewayQuestClient
    {
        private readonly HavenNetworkSettings _settings; // 运行设置

        // 记录网关地址及通信配置。
        // settings 为运行设置。
        public GatewayQuestClient(HavenNetworkSettings settings)
        {
            _settings = settings;
        }

        // 提交任务上下文，限制等待时间并解析返回值。
        // requestId（请求标识）、npcId（交互角色编号）、playerMessage（玩家发言）。
        // completed（接收处理结果的回调）。
        public IEnumerator Generate(string requestId, string npcId, string playerMessage, Action<FrameworkResult<AiQuestResponse>> completed)
        {
            // 只发送生成任务所需的上下文与允许使用的物品范围。
            var payload = new GatewayRequest
            {
                requestId = requestId,
                npcId = npcId,
                playerMessage = playerMessage,
                context = new GatewayContext
                {
                    day = 1,
                    allowedTargets = new[] { "Wood", "Stone" },
                    allowedRewards = new[] { "Food" }
                }
            };

            var body = Encoding.UTF8.GetBytes(JsonUtility.ToJson(payload)); // 请求正文
            using var request = new UnityWebRequest($"{_settings.GatewayBaseUrl}/api/v1/quests/generate", UnityWebRequest.kHttpVerbPOST);
            request.uploadHandler = new UploadHandlerRaw(body);
            request.downloadHandler = new DownloadHandlerBuffer();
            request.timeout = _settings.GatewayTimeoutSeconds;
            request.SetRequestHeader("Content-Type", "application/json");
            request.SetRequestHeader("Accept", "application/json");

            var token = _settings.GatewayToken; // 请求令牌
            if (!string.IsNullOrWhiteSpace(token))
                request.SetRequestHeader("X-Haven-Gateway-Token", token);

            yield return request.SendWebRequest();

            if (request.result != UnityWebRequest.Result.Success)
            {
                completed?.Invoke(FrameworkResult<AiQuestResponse>.Failure(new FrameworkError(
                    "AI_GATEWAY_UNAVAILABLE",
                    $"AIGC gateway request failed with HTTP {request.responseCode}: {request.error}",
                    "AIGCGateway",
                    true)));
                yield break;
            }

            GatewayResponse response;
            try
            {
                response = JsonUtility.FromJson<GatewayResponse>(request.downloadHandler.text);
            }
            // 网关响应不可读取时保留失败原因，交给调用方回退。
            catch (Exception exception)
            {
                completed?.Invoke(FrameworkResult<AiQuestResponse>.Failure(new FrameworkError(
                    "AI_GATEWAY_INVALID_JSON",
                    "AIGC gateway returned invalid JSON.",
                    "AIGCGateway",
                    false,
                    exception)));
                yield break;
            }

            // 先构造候选答复，检查通过后才传给调用方。
            var candidate = new AiQuestResponse
            {
                RequestId = response.requestId,
                Dialogue = response.dialogue,
                QuestType = response.questType,
                TargetId = response.targetId,
                Count = response.count,
                RewardId = response.rewardId,
                Source = response.source == "local-fallback" ? AiQuestSource.LocalFallback : AiQuestSource.DeepSeek
            };
            completed?.Invoke(QuestResponseValidator.Validate(candidate));
        }

        // 适配网关的请求字段。
        [Serializable]
        private sealed class GatewayRequest
        {
            public string requestId; // 请求标识
            public string npcId; // 交互角色编号
            public string playerMessage; // 玩家发言
            public GatewayContext context; // 运行上下文
        }

        // 限制提供给生成器的世界信息。
        [Serializable]
        private sealed class GatewayContext
        {
            public int day; // 游戏日
            public string[] allowedTargets; // 允许的任务目标
            public string[] allowedRewards; // 允许的奖励
        }

        // 承接待校验的网关生成结果。
        [Serializable]
        private sealed class GatewayResponse
        {
            public string requestId; // 请求标识
            public string dialogue; // 管事对白
            public string questType; // 任务类别
            public string targetId; // 目标标识
            public int count; // 数量
            public string rewardId; // 奖励标识
            public string source; // 任务文案来源
        }
    }
}
