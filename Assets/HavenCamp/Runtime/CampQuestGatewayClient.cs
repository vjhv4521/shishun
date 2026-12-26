using System;
using System.Collections;
using System.Text;
using Haven.Framework.CampQuests;
using Haven.Framework.Core;
using UnityEngine;
using UnityEngine.Networking;

namespace Haven.Camp
{
    // 通过网关获取候选委托的展示内容。
    public sealed class CampQuestGatewayClient : ICampQuestGenerator
    {
        private UnityWebRequest _active; // 在途网络请求
        // 网关根地址。
        internal static string GatewayBaseUrl
        {
            get
            {
                var configured = Environment.GetEnvironmentVariable("HAVEN_CAMP_GATEWAY_PORT"); // 已配置值
                return int.TryParse(configured, out var port) && port > 0 && port <= 65535
                    ? "http://127.0.0.1:" + port
                    : "http://127.0.0.1:5080";
            }
        }
        // 提交候选条件并解析建议，物资结算仍由游戏规则决定。
        // payload（消息载荷）、completed（接收处理结果的回调）。
        public IEnumerator Generate(CampQuestRequest payload, Action<FrameworkResult<CampQuestProposal>> completed)
        {
            using var request = new UnityWebRequest(GatewayBaseUrl + "/api/v1/camp-quests/propose", UnityWebRequest.kHttpVerbPOST); // 网关通信请求
            _active = request;
            request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(JsonUtility.ToJson(payload)));
            request.downloadHandler = new DownloadHandlerBuffer();
            request.timeout = 10;
            request.SetRequestHeader("Content-Type", "application/json");
            var token = Environment.GetEnvironmentVariable("HAVEN_GATEWAY_TOKEN"); // 请求令牌
            if (!string.IsNullOrWhiteSpace(token)) request.SetRequestHeader("X-Haven-Gateway-Token", token);
            try
            {
                yield return request.SendWebRequest();
                // 未取得有效响应就停止解析，由业务层决定是否采用本地候选。
                if (request.result != UnityWebRequest.Result.Success)
                {
                    completed(Failure("AI_GATEWAY_UNAVAILABLE"));
                    yield break;
                }
                CampQuestProposal proposal = null; // 候选建议
                try { proposal = JsonUtility.FromJson<CampQuestProposal>(request.downloadHandler.text); }
                // 格式异常交给委托服务处理，不能直接当作有效建议。
                catch (Exception) { /* Invalid output is reported below and handled by the deterministic fallback. */ }
                completed(proposal == null ? Failure("AI_INVALID_JSON") : FrameworkResult<CampQuestProposal>.Success(proposal));
            }
            finally
            {
                // 仅清空当前请求持有的引用，避免误取消后续请求。
                if (ReferenceEquals(_active, request)) _active = null;
            }
        }

        // 中止当前委托请求。
        public void Cancel()
        {
            var request = _active; // 网关通信请求
            _active = null;
            if (request == null) return;
            request.Abort();
            request.Dispose();
        }
        // 结束客户端生命周期并撤销请求。
        public void Dispose() { Cancel(); }
        // 统一封装委托生成失败信息。
        // code 为诊断代码。
        private static FrameworkResult<CampQuestProposal> Failure(string code) => FrameworkResult<CampQuestProposal>.Failure(
            new FrameworkError(code, "营地正在使用本地委托。", "CampGateway", true));
    }
}
