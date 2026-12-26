using System;
using System.Collections.Generic;
using Haven.Framework.CampQuests;
using Haven.Framework.Bootstrap;
using Haven.Framework.Core;
using Haven.Framework.Services;
using SurvivalEngine;
using UnityEngine;

namespace Haven.Camp
{
    // 在委托服务与世界数据之间协调本地提交和联机回执。
    public sealed class CampQuestWorldBridge : ICampQuestWorldBridge, IDisposable
    {
        public const string SaveKey = "haven.campQuests.v1"; // 存档键
        private readonly Transform _steward; // 营地管事
        private PlayerData _observedSave; // 上次观察的存档
        private string _sessionId; // 会话标识
        private bool _disposed; // 是否已释放
        private bool _committing; // 是否正在提交
        private string _pendingSave; // 等待确认的进度
        private string _pendingRequestId; // 待确认请求编号
        private bool _pendingAccepted; // 在途请求是否被接受
        private IDisposable _commandSubscription; // 命令监听凭据
        private IDisposable _snapshotSubscription; // 快照监听凭据

        // 保存场景依赖并连接联机状态通知。
        // steward 为营地管事。
        public CampQuestWorldBridge(Transform steward) { _steward = steward; }
        // 是否就绪。
        public bool IsReady => !_disposed && _steward && TheGame.Get() && PlayerCharacter.GetFirst() &&
            PlayerCharacter.GetFirst().Inventory;

        // 采集角色距离、物资和环境，供候选筛选与交付判断。
        public CampQuestWorldState Capture()
        {
            if (!IsReady) throw new InvalidOperationException("Camp world is not ready.");
            var data = PlayerData.Get(); // 世界存档数据
            // 存档引用发生变化时重新标识会话，防止旧请求写入新进度。
            if (!ReferenceEquals(data, _observedSave))
            {
                _observedSave = data;
                _sessionId = Guid.NewGuid().ToString("N");
            }
            var player = PlayerCharacter.GetFirst();
            var inventory = player.Inventory; // 物品容器
            var state = new CampQuestWorldState
            {
                sessionId = _sessionId, day = Math.Max(1, data.day), hour = Mathf.Repeat(data.day_time, 24f),
                wood = Count(inventory, "wood"), rock = Count(inventory, "rock"), bread = Count(inventory, "bread"),
                alive = !player.IsDead(), distance = Vector3.Distance(player.transform.position, _steward.position)
            };
            // 只统计当前场景中的有效建造物，火坑和木墙会改变委托候选。
            foreach (var construction in Construction.GetAll())
            {
                if (!construction || !construction.data || !construction.IsBuilt() ||
                    Vector3.SqrMagnitude(construction.transform.position - _steward.position) > 625f) continue;
                if (construction.data.id == "firepit") state.hasFirepit = true;
                if (construction.data.id == "wall_wood") state.wallCount++;
            }
            return state;
        }

        // 读取当前世界对应的委托进度。
        public string ReadSave()
        {
            if (_pendingSave != null)
                return _pendingSave;
            return PlayerData.Get().unique_strings.TryGetValue(SaveKey, out var json) ? json : null;
        }

        // 区分本地提交与联网请求，避免在结果确认前重复结算。
        // sessionId（会话标识）、saveJson（委托存档文本）、exchange（物资交换）。
        public FrameworkResult Commit(string sessionId, string saveJson, CampQuestDefinition exchange = null)
        {
            if (!IsReady || _committing) return Failure("NOT_READY", "当前不能保存营地委托。");
            var state = Capture();
            if (state.sessionId != sessionId || !state.alive || state.distance > 3f)
                return Failure("STALE", "请在当前存档中走到管事身边再试。");
            var data = PlayerData.Get(); // 世界存档数据
            var inventory = PlayerCharacter.GetFirst().Inventory; // 物品容器
            // 临时世界只提交请求，由权威端执行实际交换。
            if (PlayerData.IsTransientSession())
            {
                if (_pendingSave != null)
                    return Failure("BUSY", "上一项营地委托操作仍在等待房主确认。");
                var context = GameBootstrap.Instance?.Context;
                if (context == null || !context.Services.TryResolve<ISurvivalSessionService>(out var session))
                    return Failure("NOT_READY", "联机生存会话尚未准备完成。");
                var command = SurvivalCommand.Create(SurvivalCommandType.QuestAction);
                command.ActionId = exchange == null ? "save" : "deliver";
                command.TargetUid = saveJson ?? string.Empty;
                // 只有实际物资交换才需携带交付信息，单纯变更任务状态走保存路径。
                if (exchange != null)
                {
                    command.DataId = exchange.itemId;
                    command.Quantity = exchange.quantity;
                    command.SourceSlot = exchange.rewardQuantity;
                    command.TargetSlot = exchange.rewardId == "bread" ? 1 : 0;
                }
                // 请求没有送达就不能进入等待确认的状态。
                if (!session.Submit(command))
                    return Failure("NOT_READY", "房主未接受本次营地委托操作，请稍后重试。");
                _pendingSave = saveJson ?? string.Empty;
                _pendingRequestId = command.RequestId;
                _pendingAccepted = false;
                _commandSubscription ??= context.Events.Subscribe<SurvivalCommandCompleted>(OnCommandCompleted);
                _snapshotSubscription ??= context.Events.Subscribe<SurvivalSnapshotChanged>(OnSnapshotChanged);
                return FrameworkResult.Success();
            }
            var main = inventory.InventoryData; // 主背包
            var bag = inventory.BagData; // 随身袋
            var mainBefore = main.items; // 原主背包
            var bagBefore = bag?.items; // 原随身袋
            var hadSave = data.unique_strings.TryGetValue(SaveKey, out var previousSave); // 原先是否有进度
            _committing = true;
            var succeeded = false; // 是否执行成功
            try
            {
                // 先在副本试算主包和随身袋，任何一步失败都不提交库存。
                if (exchange != null)
                {
                    var plannedMain = Copy(main); // 试算后的主背包
                    var plannedBag = bag == null ? null : Copy(bag); // 试算后的随身袋
                    var planned = PlanExchange(plannedMain, plannedBag, exchange); // 试算结果
                    if (!planned.Succeeded) return planned;
                    main.items = plannedMain.items;
                    // 没有随身袋的角色只更新主背包。
                    if (bag != null) bag.items = plannedBag.items;
                }
                data.unique_strings[SaveKey] = saveJson;
                if (!TheGame.Get().Save(data.filename))
                    return Failure("SAVE_FAILED", "存档失败，本次材料和奖励未发生变化，请检查磁盘空间后重试。");
                succeeded = true;
                return FrameworkResult.Success();
            }
            // 提交异常时保留故障，并交由收尾逻辑还原旧进度。
            catch (Exception exception)
            {
                GameLog.Error("CampWorld", "Camp quest transaction failed.", "CAMP_COMMIT_FAILED", exception);
                return Failure("SAVE_FAILED", "交付未完成，已恢复材料和奖励。");
            }
            finally
            {
                // 持久化未成功时同时恢复背包和委托记录，防止重复得奖。
                if (!succeeded)
                {
                    main.items = mainBefore;
                    if (bag != null) bag.items = bagBefore;
                    if (hadSave) data.unique_strings[SaveKey] = previousSave;
                    else data.unique_strings.Remove(SaveKey);
                }
                _committing = false;
            }
        }

        // 先在背包副本上模拟扣料和发奖，确认能容纳奖励。
        // main（主背包）、bag（随身袋）、quest（委托定义）。
        public static FrameworkResult PlanExchange(InventoryData main, InventoryData bag, CampQuestDefinition quest)
        {
            if (main == null || quest == null || quest.quantity <= 0 || quest.rewardQuantity <= 0 || quest.rewardQuantity > 2 ||
                (quest.itemId != "wood" && quest.itemId != "rock") || quest.rewardId != "bread")
                return Failure("ITEM_CONFIG", "任务物品配置无效。");
            var reward = ItemData.Get(quest.rewardId); // 奖励物品
            if (reward == null || ItemData.Get(quest.itemId) == null) return Failure("ITEM_CONFIG", "任务物品配置缺失。");
            // 两个容器合计不足时直接拒绝，避免扣掉部分材料。
            if (main.CountItem(quest.itemId) + (bag?.CountItem(quest.itemId) ?? 0) < quest.quantity)
                return Failure("MATERIALS", "随身物资不足。");
            var fromMain = Math.Min(main.CountItem(quest.itemId), quest.quantity); // 从主背包取出的数量
            main.RemoveItem(quest.itemId, fromMain);
            bag?.RemoveItem(quest.itemId, quest.quantity - fromMain);
            // Plan on copies: split rewards across partially filled stacks and the carried bag.
            // 逐份试放奖励，任一份无法容纳都不能提交部分结果。
            for (var index = 0; index < quest.rewardQuantity; index++)
            {
                var target = main.CanTakeItem(reward.id, 1) ? main : bag != null && bag.CanTakeItem(reward.id, 1) ? bag : null;
                if (target == null || target.AddItem(reward.id, 1, reward.durability, Guid.NewGuid().ToString("N")) < 0)
                    return Failure("CAPACITY", "交付后仍没有空间放入口粮，请先整理背包。");
            }
            return FrameworkResult.Success();
        }

        // 复制交换需要的数据，隔离试算与原始库存。
        // source 为原始物品容器。
        public static InventoryData Copy(InventoryData source)
        {
            var copy = new InventoryData(source.type, source.uid) { size = source.size };
            // 逐格复制物品状态，避免试算修改原始引用。
            foreach (var pair in source.items)
            {
                var value = pair.Value;
                copy.items[pair.Key] = value == null ? null : new InventoryItemData(value.item_id, value.quantity, value.durability, value.uid);
            }
            return copy;
        }

        // 注销命令和快照监听，释放桥接状态。
        public void Dispose()
        {
            _disposed = true;
            _commandSubscription?.Dispose();
            _snapshotSubscription?.Dispose();
            _commandSubscription = null;
            _snapshotSubscription = null;
            _pendingSave = null;
        }

        // 按请求标识处理权威端返回的结算结果。
        // result 为服务端操作回执。
        private void OnCommandCompleted(SurvivalCommandCompleted result)
        {
            // 其他动作的回执不能解除本次交付的等待。
            if (result.RequestId != _pendingRequestId)
                return;
            if (!result.Succeeded)
                ClearPending();
            else
                _pendingAccepted = true;
        }

        // 在同步后的世界状态上重新核对委托。
        // changed 为包含最新快照的事件。
        private void OnSnapshotChanged(SurvivalSnapshotChanged changed)
        {
            // 成功回执只代表服务器接受操作，等新快照到达后才结束等待。
            if (_pendingAccepted && changed.Snapshot.HasState)
                ClearPending();
        }

        // 清空等待中的请求信息，允许下一次提交。
        private void ClearPending()
        {
            _pendingSave = null;
            _pendingRequestId = null;
            _pendingAccepted = false;
        }
        // 按物品标识累计可用数量。
        // inventory（物品容器）、item（物品）。
        private static int Count(PlayerCharacterInventory inventory, string item) =>
            inventory.InventoryData.CountItem(item) + (inventory.BagData?.CountItem(item) ?? 0);
        // 把无法提交的原因返回委托层。
        // code（诊断代码）、message（消息内容）。
        private static FrameworkResult Failure(string code, string message) => FrameworkResult.Failure(new FrameworkError("CAMP_" + code, message, "CampWorld", true));
    }
}
