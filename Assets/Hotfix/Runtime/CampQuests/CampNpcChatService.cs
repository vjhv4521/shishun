using System;
using System.Collections;
using System.Collections.Generic;
using Haven.Framework.CampQuests;
using Haven.Framework.Core;

namespace Haven.Hotfix.CampQuests
{
    // 按存档会话管理管事对话，隔离延迟答复与新进度。
    public sealed class CampNpcChatService : ICampNpcChatService
    {
        private const int MaxHistory = 12; // 历史记录上限
        private readonly ICampQuestService _quests; // 委托服务
        private readonly ICampNpcChatGenerator _generator; // 生成器
        private readonly List<CampNpcChatTurn> _history = new List<CampNpcChatTurn>(); // 对话历史
        private string _session; // 当前会话
        private int _generation; // 区分新旧异步请求的序号
        private bool _disposed; // 是否已释放
        private bool _busy; // 是否正在处理请求

        // 注入委托视图和对话生成器。
        // quests（委托服务）、generator（生成器）。
        public CampNpcChatService(ICampQuestService quests, ICampNpcChatGenerator generator)
        {
            _quests = quests ?? throw new ArgumentNullException(nameof(quests));
            _generator = generator ?? throw new ArgumentNullException(nameof(generator));
        }

        public bool Busy => _busy; // 是否正在处理请求

        // 返回当前会话可供界面显示的对话历史。
        public CampNpcChatTurn[] GetHistory()
        {
            RefreshSession();
            var copy = new CampNpcChatTurn[_history.Count];
            // 复制每轮内容，界面修改不会写回内部历史。
            for (var index = 0; index < copy.Length; index++)
                copy[index] = new CampNpcChatTurn { role = _history[index].role, text = _history[index].text };
            return copy;
        }

        // 校验输入与交互条件，等待网关后再次确认会话是否有效。
        // message（消息内容）、completed（接收处理结果的回调）。
        public IEnumerator Send(string message, Action<FrameworkResult<CampNpcChatResponse>> completed)
        {
            var view = RefreshSession();
            // 角色死亡、世界不可用或距离过远时不发出请求。
            if (_disposed || view?.World == null || !view.World.alive || view.World.distance > 3f)
            {
                completed?.Invoke(Fail("NOT_READY", "请走到营地管事身边再聊。"));
                yield break;
            }
            message = (message ?? string.Empty).Trim();
            if (message.Length == 0 || message.Length > 120)
            {
                completed?.Invoke(Fail("INPUT", "请输入不超过 120 字的话。"));
                yield break;
            }
            // 上一轮尚未返回时不追加并发问题，保持消息顺序。
            if (_busy)
            {
                completed?.Invoke(Fail("BUSY", "管事正在回答，请稍候。"));
                yield break;
            }

            var active = view.Active?.definition; // 已接取的委托
            // 随请求发送世界状态和最近对话，回复只能影响聊天内容。
            var request = new CampNpcChatRequest
            {
                requestId = Guid.NewGuid().ToString("N"), playerMessage = message,
                context = view.World, activeQuestId = active?.id ?? string.Empty,
                activeHeld = view.Held, completedToday = view.CompletedToday,
                history = LastTurns(6)
            };
            var generation = ++_generation; // 区分新旧异步请求的序号
            _busy = true;
            FrameworkResult<CampNpcChatResponse> generated = default; // 生成结果
            Exception exception = null; // 捕获的异常
            try
            {
                yield return SafeCoroutine.Run(_generator.Generate(request, value => generated = value), value => exception = value);
                var current = RefreshSession();
                // 等待网络期间可能已经切档，旧代次回复不得进入新记录。
                if (_disposed || generation != _generation || current?.World == null ||
                    current.World.sessionId != request.context.sessionId || !current.World.alive || current.World.distance > 3f)
                {
                    completed?.Invoke(Fail("STALE", "场景或存档已变化，请重新与管事交谈。"));
                    yield break;
                }

                var response = generated.Succeeded && exception == null && ValidReply(generated.Value, request.requestId)
                    ? generated.Value
                    : new CampNpcChatResponse
                    {
                        requestId = request.requestId, reply = Fallback(current, message), source = "local-fallback"
                    };
                _history.Add(new CampNpcChatTurn { role = "player", text = message });
                _history.Add(new CampNpcChatTurn { role = "steward", text = response.reply.Trim() });
                // 只保留最近的对话，防止历史无限增长。
                if (_history.Count > MaxHistory) _history.RemoveRange(0, _history.Count - MaxHistory);
                completed?.Invoke(FrameworkResult<CampNpcChatResponse>.Success(response));
            }
            finally
            {
                // 新请求可能已经开始，只允许原代次解除忙碌状态。
                if (generation == _generation) _busy = false;
            }
        }

        // 重置对话并使之前发出的请求失效。
        public void Clear()
        {
            _generation++;
            _busy = false;
            _generator.Cancel();
            _history.Clear();
        }

        // 停止生成并释放对话服务。
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Clear();
        }

        // 存档身份变化时丢弃旧上下文。
        private CampQuestView RefreshSession()
        {
            if (_disposed) return null;
            var view = _quests.GetView();
            var session = view.World?.sessionId;
            // 每个存档维护独立的对话，切换后旧回答不应再显示。
            if (_session != session)
            {
                Clear();
                _session = session;
            }
            return view;
        }

        // 只取最近若干轮，限制传给网关的历史长度。
        // count 为截取的轮数上限。
        private CampNpcChatTurn[] LastTurns(int count)
        {
            var start = Math.Max(0, _history.Count - count); // 截取最近对话的起点
            var result = new CampNpcChatTurn[_history.Count - start];
            // 从截取起点依次复制最近的对话轮次。
            for (var index = 0; index < result.Length; index++)
                result[index] = new CampNpcChatTurn { role = _history[start + index].role, text = _history[start + index].text };
            return result;
        }

        // 排除空白或不符合显示约束的回答。
        // response（服务响应）、requestId（请求标识）。
        private static bool ValidReply(CampNpcChatResponse response, string requestId) => response != null &&
            response.requestId == requestId && response.source == "deepseek" &&
            !string.IsNullOrWhiteSpace(response.reply) && response.reply.Length <= 240 &&
            response.reply.IndexOf('<') < 0 && response.reply.IndexOf('>') < 0;

        // 根据本地世界状态组织无需在线服务的答复。
        // view（界面视图）、message（消息内容）。
        private static string Fallback(CampQuestView view, string message)
        {
            if (view.Active != null)
                return $"你接下的“{view.Active.definition.title}”还在。随身已有 {view.Held} 份所需物资，凑齐后带回来交给我就好。";
            if (message.Contains("面包") || message.Contains("吃"))
                return "营地能用面包换回急需的物资。先看看今天的委托，再量力去采集吧。";
            if (!view.World.hasFirepit)
                return "营地还没有篝火，天暗前先备些石料。物资交给我只算储备，篝火还得我们亲手搭。";
            if (view.World.hour >= 16 || view.World.hour < 6)
                return "夜里要守住火光，木料最好留些余量。你也别离营地太远。";
            return "营地还在慢慢站稳脚跟。木料、石料和口粮都要顾着，先做眼前能做的事吧。";
        }

        // 封装本次交流未能完成的原因。
        // code（诊断代码）、message（消息内容）。
        private static FrameworkResult<CampNpcChatResponse> Fail(string code, string message) =>
            FrameworkResult<CampNpcChatResponse>.Failure(new FrameworkError("CAMP_CHAT_" + code, message, "CampChat", true));
    }
}
