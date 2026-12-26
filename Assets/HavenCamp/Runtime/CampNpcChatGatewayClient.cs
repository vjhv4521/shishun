using System;
using System.Collections;
using System.Text;
using Haven.Framework.CampQuests;
using Haven.Framework.Core;
using UnityEngine;
using UnityEngine.Networking;

namespace Haven.Camp
{
    // 把营地对话请求转换为网关通信。
    public sealed class CampNpcChatGatewayClient : ICampNpcChatGenerator
    {
        private UnityWebRequest _active; // 在途网络请求

        // 发送上下文并解析答复，失败交由聊天服务选择本地回复。
        // payload（消息载荷）、completed（接收处理结果的回调）。
        public IEnumerator Generate(CampNpcChatRequest payload, Action<FrameworkResult<CampNpcChatResponse>> completed)
        {
            using var request = new UnityWebRequest(CampQuestGatewayClient.GatewayBaseUrl + "/api/v1/camp-npc/chat", UnityWebRequest.kHttpVerbPOST);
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
                // 传输失败与正文解析失败分开处理，界面可据此选择回退。
                if (request.result != UnityWebRequest.Result.Success)
                {
                    completed(Failure("GATEWAY_UNAVAILABLE"));
                    yield break;
                }
                CampNpcChatResponse response = null;
                try { response = JsonUtility.FromJson<CampNpcChatResponse>(request.downloadHandler.text); }
                // 无法解析网关答复时保留失败路径，由上层提供本地回复。
                catch (Exception) { /* Invalid responses use the local dialogue in the hotfix service. */ }
                completed(response == null ? Failure("INVALID_JSON") : FrameworkResult<CampNpcChatResponse>.Success(response));
            }
            finally
            {
                // 旧请求收尾时不能抹掉后来开始的请求。
                if (ReferenceEquals(_active, request)) _active = null;
            }
        }

        // 中止尚未结束的对话请求。
        public void Cancel()
        {
            var request = _active; // 网关通信请求
            _active = null;
            if (request == null) return;
            request.Abort();
            request.Dispose();
        }

        // 释放客户端前停止在途请求。
        public void Dispose() { Cancel(); }

        // 将网关故障封装为聊天服务可识别的失败结果。
        // code 为诊断代码。
        private static FrameworkResult<CampNpcChatResponse> Failure(string code) =>
            FrameworkResult<CampNpcChatResponse>.Failure(new FrameworkError(code, "营地正在使用本地对白。", "CampChatGateway", true));
    }
}
