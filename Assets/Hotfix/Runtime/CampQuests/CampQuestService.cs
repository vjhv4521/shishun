using System;
using System.Collections;
using System.Linq;
using Haven.Framework.CampQuests;
using Haven.Framework.Core;
using UnityEngine;

namespace Haven.Hotfix.CampQuests
{
    // 管理委托从生成、接取到交付或放弃的状态变化。
    public sealed class CampQuestService : ICampQuestService
    {
        private readonly CampQuestCatalog _catalog; // 委托目录
        private readonly ICampQuestWorldBridge _world; // 世界状态
        private readonly ICampQuestGenerator _generator; // 生成器
        private readonly IEventBus _events; // 事件总线
        private CampQuestSave _save = new CampQuestSave(); // 委托进度
        private string _session; // 当前会话
        private string _lastLoadedJson; // 最近载入的存档文本
        private string _loadError; // 加载故障
        private bool _busy; // 是否正在处理请求
        private bool _disposed; // 是否已释放
        private int _generation; // 区分新旧异步请求的序号

        // 关联本地目录、世界桥接、生成服务和事件总线。
        // catalog（委托目录）、world（世界状态）、generator（生成器）、events（事件总线）。
        public CampQuestService(CampQuestCatalog catalog, ICampQuestWorldBridge world,
            ICampQuestGenerator generator, IEventBus events)
        {
            CampQuestRules.ValidateCatalog(catalog);
            _catalog = catalog;
            _world = world;
            _generator = generator;
            _events = events;
        }

        // 汇总当前进度和交互条件供界面刷新。
        public CampQuestView GetView()
        {
            var state = Refresh(); // 当前世界条件
            return new CampQuestView
            {
                World = state, Active = Copy(_save.active), Offer = Copy(_save.offer), Busy = _busy,
                Error = _loadError, CompletedToday = _save.completedItems.Length,
                ContributedWood = _save.contributedWood, ContributedRock = _save.contributedRock
            };
        }

        // 复用有效建议，必要时请求生成并对过期结果和失败做处理。
        // preference（玩家偏好）、message（消息内容）、completed（接收处理结果的回调）。
        public IEnumerator Propose(string preference, string message, Action<FrameworkResult> completed)
        {
            var state = Refresh(); // 当前世界条件
            var check = CanInteract(state); // 检查结果
            if (!check.Succeeded) { completed?.Invoke(check); yield break; }
            if (_busy) { completed?.Invoke(Fail("BUSY", "管事正在整理委托，请稍候。")); yield break; }
            // 已有进行中的任务或未确认的建议时复用当前状态。
            if (_save.active != null || _save.offer != null) { completed?.Invoke(FrameworkResult.Success()); yield break; }
            message = (message ?? string.Empty).Trim();
            if (message.Length > 120 || !new[] { "easy", "urgent", "more" }.Contains(preference))
            { completed?.Invoke(Fail("INPUT", "请选择任务偏好，输入不超过 120 字。")); yield break; }
            var candidates = CampQuestRules.Candidates(_catalog, state, _save.completedItems, preference);
            if (candidates.Length == 0) { completed?.Invoke(Fail("DAILY_LIMIT", "今天的木材和石料委托已经完成，明天再来吧。")); yield break; }
            var request = new CampQuestRequest
            {
                requestId = Guid.NewGuid().ToString("N"), catalogVersion = _catalog.version,
                context = state, preference = preference, playerMessage = message,
                completedItems = (string[])_save.completedItems.Clone(), candidates = candidates
            };
            _busy = true;
            var generation = ++_generation; // 区分新旧异步请求的序号
            FrameworkResult<CampQuestProposal> result = default;
            Exception exception = null; // 捕获的异常
            try
            {
                yield return SafeCoroutine.Run(_generator.Generate(request, value => result = value), value => exception = value);
                var current = Refresh();
                // 生成是异步的，返回后要重新确认操作仍属于当前会话。
                if (_disposed || generation != _generation || current == null || current.sessionId != state.sessionId ||
                    !current.alive || current.day != state.day)
                { completed?.Invoke(Fail("STALE", "游戏状态已变化，请重新询问。")); yield break; }

                var proposal = result.Succeeded && exception == null && CampQuestRules.ValidProposal(result.Value, request)
                    ? result.Value : new CampQuestProposal
                    {
                        requestId = request.requestId, candidateId = candidates[0].id,
                        dialogue = candidates[0].fallbackDialogue, source = "local-fallback"
                    };
                var selected = candidates.First(q => q.id == proposal.candidateId); // 选中项
                // 等待期间世界条件可能改变，提交前再检查候选资格。
                if (!CampQuestRules.Eligible(selected, current))
                { completed?.Invoke(Fail("STALE", "营地需求已改变，请重新询问。")); yield break; }
                var next = CloneSave();
                next.offer = new CampQuestRecord
                {
                    questId = request.requestId, offeredDay = current.day, definition = selected,
                    dialogue = proposal.dialogue.Trim(), source = proposal.source
                };
                completed?.Invoke(Commit(next, null, proposal.source == "deepseek" ? "管事为你准备了一项委托。" : "已使用营地本地委托。"));
            }
            finally
            {
                if (generation == _generation) _busy = false;
            }
        }

        // 确认本次建议并持久化为进行中的委托。
        public FrameworkResult Accept()
        {
            var state = Refresh(); // 当前世界条件
            var check = CanInteract(state); // 检查结果
            if (!check.Succeeded) return check;
            if (_busy || _save.active != null || _save.offer == null) return Fail("NO_OFFER", "当前没有可接取的委托。");
            // 接取前再检查当日记录，防止旧建议绕过完成限制。
            if (_save.completedItems.Contains(_save.offer.definition.itemId) || !CampQuestRules.Eligible(_save.offer.definition, state))
            {
                var invalid = CloneSave(); // 无效项
                invalid.offer = null;
                var cleared = Commit(invalid, null, "营地需求已变化。"); // 清理结果
                return cleared.Succeeded ? Fail("STALE", "营地需求已变化，请重新询问。") : cleared;
            }
            var next = CloneSave();
            next.active = next.offer;
            next.offer = null;
            return Commit(next, null, "已接取委托。交付物资时请回到管事身边。");
        }

        // 核对材料和交互状态，把扣除与发奖放在同一提交中。
        public FrameworkResult Deliver()
        {
            var state = Refresh(); // 当前世界条件
            var check = CanInteract(state); // 检查结果
            if (!check.Succeeded) return check;
            if (_busy || _save.active == null) return Fail("NO_ACTIVE", "没有需要交付的委托。");
            var definition = _save.active.definition; // 委托定义
            // 同日按物资去重，换一条同类建议也不能再次结算。
            if (_save.completedItems.Contains(definition.itemId)) return Fail("DAILY_LIMIT", "今天已经交付过这类物资。");
            if ((definition.itemId == "wood" ? state.wood : state.rock) < definition.quantity)
                return Fail("MATERIALS", "随身物资不足，请继续采集。");
            var next = CloneSave();
            next.completedItems = next.completedItems.Concat(new[] { definition.itemId }).ToArray();
            next.lastCompletedQuestId = next.active.questId;
            next.active = null;
            if (definition.itemId == "wood") next.contributedWood += definition.quantity;
            else next.contributedRock += definition.quantity;
            return Commit(next, definition, $"委托完成！获得面包 ×{definition.rewardQuantity}。物资已计入营地储备。");
        }

        // 清理活动委托，放弃不消耗交付物资。
        public FrameworkResult Abandon()
        {
            var state = Refresh(); // 当前世界条件
            var check = CanInteract(state); // 检查结果
            if (!check.Succeeded) return check;
            if (_busy) return Fail("BUSY", "请等待本次询问结束。");
            var next = CloneSave();
            next.active = null;
            next.offer = null;
            return Commit(next, null, "已放弃这项委托，没有扣除任何材料。");
        }

        // 撤销在途任务并释放生成器。
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _generation++;
            _busy = false;
            _generator.Cancel();
        }

        // 重新读取变化的存档，按会话和日期判断旧建议是否仍有效。
        private CampQuestWorldState Refresh()
        {
            if (_disposed || !_world.IsReady) return null;
            var state = _world.Capture(); // 当前世界条件
            var json = _world.ReadSave(); // 序列化文本
            // 同一个世界可能收到新的共享进度，按会话标识和存档内容共同判定。
            if (_session != state.sessionId || !string.Equals(_lastLoadedJson, json, StringComparison.Ordinal))
            {
                _generator.Cancel();
                _generation++;
                _busy = false;
                _session = state.sessionId;
                _lastLoadedJson = json;
                _loadError = null;
                try
                {
                    _save = string.IsNullOrEmpty(json) ? new CampQuestSave() : ReadState(json);
                    // 未知版本或不完整进度不能按新档处理，否则可能重复发奖。
                    if (_save == null || _save.version != 1 || _save.completedItems == null ||
                        _save.completedItems.Distinct().Count() != _save.completedItems.Length ||
                        _save.completedItems.Any(item => item != "wood" && item != "rock") ||
                        (_save.active != null && !CampQuestRules.ValidDefinition(_save.active.definition)) ||
                        (_save.offer != null && !CampQuestRules.ValidDefinition(_save.offer.definition)))
                        throw new InvalidOperationException("任务存档数据不兼容。");
                }
                // 存档异常时记录故障并阻止错误进度继续结算。
                catch (Exception exception)
                {
                    _save = new CampQuestSave();
                    _loadError = "任务存档无法读取，请使用新存档或恢复备份。";
                    GameLog.Error("CampQuests", _loadError, "CAMP_SAVE_INVALID", exception);
                }
            }
            // 跨日重置当天统计，保留已经接取的任务。
            if (_save.completionDay != state.day)
            {
                _save.completionDay = state.day;
                _save.completedItems = Array.Empty<string>();
            }
            if (_save.offer != null && _save.offer.offeredDay != state.day) _save.offer = null;
            return state;
        }

        // 检查角色状态和交互距离，拒绝不可执行的操作。
        // state 为当前世界条件。
        private FrameworkResult CanInteract(CampQuestWorldState state)
        {
            if (state == null) return Fail("NOT_READY", "营地任务尚未准备好。");
            if (_loadError != null) return Fail("SAVE_INVALID", _loadError);
            if (!state.alive) return Fail("DEAD", "当前无法与管事交互。");
            if (state.distance > 3f) return Fail("DISTANCE", "请走到营地管事 3 米以内。");
            return FrameworkResult.Success();
        }

        // 经世界桥接写入结果，再将变化通知订阅方。
        // next（下一状态）、exchange（物资交换）、message（消息内容）。
        private FrameworkResult Commit(CampQuestSave next, CampQuestDefinition exchange, string message)
        {
            var result = _world.Commit(_session, WriteState(next), exchange);
            // 只有世界层确认成功才更新服务缓存并广播变化。
            if (result.Succeeded)
            {
                _save = next;
                _lastLoadedJson = WriteState(next);
                _events.Publish(new CampQuestChanged(message));
            }
            return result;
        }

        // 复制进度供试算，失败时保留原任务。
        private CampQuestSave CloneSave() => ReadState(WriteState(_save));
        // 将当前委托状态编码为存档内容。
        // state 为委托存档状态。
        private static string WriteState(CampQuestSave state)
        {
            state.hasOffer = state.offer != null;
            state.hasActive = state.active != null;
            return JsonUtility.ToJson(state);
        }
        // 从存档恢复进度并识别无法使用的数据。
        // json 为序列化文本。
        private static CampQuestSave ReadState(string json)
        {
            var state = JsonUtility.FromJson<CampQuestSave>(json); // 当前世界条件
            if (state != null)
            {
                // 根据显式存在标记清除反序列化生成的空对象。
                if (!state.hasOffer) state.offer = null;
                if (!state.hasActive) state.active = null;
            }
            return state;
        }
        // 复制委托记录，隔离后续变更。
        // value 为待复制记录。
        private static CampQuestRecord Copy(CampQuestRecord value) => value == null ? null : JsonUtility.FromJson<CampQuestRecord>(JsonUtility.ToJson(value));
        // 将规则限制转换为明确的失败原因。
        // code（诊断代码）、message（消息内容）。
        private static FrameworkResult Fail(string code, string message) => FrameworkResult.Failure(new FrameworkError("CAMP_" + code, message, "CampQuests", true));
    }
}
