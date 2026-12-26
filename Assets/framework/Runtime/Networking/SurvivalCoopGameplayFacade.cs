using System;
using System.Collections;
using System.Collections.Generic;
using Haven.Framework.Core;
using Haven.Framework.Services;
using UnityEngine;

namespace Haven.Networking
{
    // 将通用协作玩法接口转换为生存引擎能处理的命令。
    internal sealed class SurvivalCoopGameplayFacade : ICoopGameplayService
    {
        private readonly ISurvivalSessionService _survival; // 生存会话

        // 保存生存会话入口，操作结果以该会话为准。
        // survival 为生存会话。
        public SurvivalCoopGameplayFacade(ISurvivalSessionService survival)
        {
            _survival = survival ?? throw new ArgumentNullException(nameof(survival));
        }

        public GameplaySnapshot Current => Convert(_survival.Current); // 转换后的协作视图

        // 请求生存快照并转换为协作视图。
        // completed 为接收处理结果的回调。
        public IEnumerator Refresh(Action<FrameworkResult<GameplaySnapshot>> completed)
        {
            FrameworkResult<SurvivalSnapshot> result = default;
            yield return _survival.Refresh(value => result = value);
            completed?.Invoke(result.Succeeded
                ? FrameworkResult<GameplaySnapshot>.Success(Convert(result.Value))
                : FrameworkResult<GameplaySnapshot>.Failure(result.Error));
        }

        // 把采集点编号作为交互目标。
        // resourceNodeId（资源点编号）、completed（接收处理结果的回调）。
        public IEnumerator Collect(string resourceNodeId, Action<FrameworkResult<GameplaySnapshot>> completed)
        {
            var command = SurvivalCommand.Create(SurvivalCommandType.Interact);
            command.TargetUid = resourceNodeId;
            yield return SubmitAndRefresh(command, completed);
        }

        // 用斧头物品编号构造制作命令。
        // completed 为接收处理结果的回调。
        public IEnumerator CraftAxe(Action<FrameworkResult<GameplaySnapshot>> completed)
        {
            var command = SurvivalCommand.Create(SurvivalCommandType.Craft);
            command.DataId = GameplayItemIds.Axe;
            yield return SubmitAndRefresh(command, completed);
        }

        // 把贡献物资及数量编码为任务动作。
        // itemId（物品标识）、quantity（物资数量）、completed（接收处理结果的回调）。
        public IEnumerator Contribute(string itemId, int quantity, Action<FrameworkResult<GameplaySnapshot>> completed)
        {
            var command = SurvivalCommand.Create(SurvivalCommandType.QuestAction);
            command.DataId = itemId;
            command.Quantity = quantity;
            yield return SubmitAndRefresh(command, completed);
        }

        // 把水平角转换成绕竖轴的旋转，与落点一起提交。
        // buildingType（建筑类别）、requestedPosition（候选世界坐标）、yaw（绕竖轴的角度（度））。
        // completed（接收处理结果的回调）。
        public IEnumerator Build(string buildingType, Vector3 requestedPosition, float yaw,
            Action<FrameworkResult<GameplaySnapshot>> completed)
        {
            var command = SurvivalCommand.Create(SurvivalCommandType.Build);
            command.DataId = buildingType;
            command.Position = requestedPosition;
            command.Rotation = Quaternion.Euler(0f, yaw, 0f);
            yield return SubmitAndRefresh(command, completed);
        }

        // 用敌人的唯一标识提交攻击。
        // enemyId（敌人编号）、completed（接收处理结果的回调）。
        public IEnumerator Attack(string enemyId, Action<FrameworkResult<GameplaySnapshot>> completed)
        {
            var command = SurvivalCommand.Create(SurvivalCommandType.Attack);
            command.TargetUid = enemyId;
            yield return SubmitAndRefresh(command, completed);
        }

        // 用领取动作请求本次任务回报。
        // completed 为接收处理结果的回调。
        public IEnumerator ClaimQuestReward(Action<FrameworkResult<GameplaySnapshot>> completed)
        {
            var command = SurvivalCommand.Create(SurvivalCommandType.QuestAction);
            command.ActionId = "claim";
            yield return SubmitAndRefresh(command, completed);
        }

        // 先检查命令是否送出，再请求更新后的状态。
        // command（操作命令）、completed（接收处理结果的回调）。
        private IEnumerator SubmitAndRefresh(SurvivalCommand command,
            Action<FrameworkResult<GameplaySnapshot>> completed)
        {
            // 命令未被接收时直接结束，不把原快照当作操作成功的依据。
            if (!_survival.Submit(command))
            {
                completed?.Invoke(FrameworkResult<GameplaySnapshot>.Failure(new FrameworkError(
                    GameplayErrorCodes.NotConnected, "生存会话尚未准备完成。", "SurvivalSession", true)));
                yield break;
            }
            yield return null;
            yield return Refresh(completed);
        }

        // 把生存状态映射到展示层需要的协作数据。
        // snapshot 为状态快照。
        private static GameplaySnapshot Convert(SurvivalSnapshot snapshot)
        {
            if (!snapshot.HasState)
                return GameplaySnapshot.Empty;
            var totals = new Dictionary<string, int>(StringComparer.Ordinal); // 汇总数量
            // 按物品类别汇总本机背包中分散的堆叠。
            foreach (var slot in snapshot.PrivateInventory ?? Array.Empty<SurvivalInventorySlotSnapshot>())
            {
                if (string.IsNullOrEmpty(slot.ItemId))
                    continue;
                totals.TryGetValue(slot.ItemId, out var value);
                totals[slot.ItemId] = value + slot.Quantity;
            }
            var items = new GameplayInventoryItemSnapshot[totals.Count]; // 条目集合
            var index = 0; // 索引
            // 将合计数量转为协作玩法的库存列表。
            foreach (var pair in totals)
                items[index++] = new GameplayInventoryItemSnapshot { ItemId = pair.Key, Quantity = pair.Value };

            var players = new GameplayPlayerSnapshot[snapshot.Players?.Length ?? 0]; // 玩家集合
            // 逐个映射公开角色，只给本机视图附上私人库存。
            for (var playerIndex = 0; playerIndex < players.Length; playerIndex++)
            {
                var source = snapshot.Players[playerIndex];
                players[playerIndex] = new GameplayPlayerSnapshot
                {
                    PlayerId = source.PlayerId,
                    Position = source.Position,
                    Inventory = source.PlayerId == snapshot.LocalPlayerId ? items : Array.Empty<GameplayInventoryItemSnapshot>()
                };
            }
            return new GameplaySnapshot
            {
                Revision = snapshot.Revision,
                LocalPlayerId = snapshot.LocalPlayerId,
                Players = players,
                ResourceNodes = Array.Empty<GameplayResourceNodeSnapshot>(),
                Buildings = Array.Empty<GameplayBuildingSnapshot>(),
                Enemies = Array.Empty<GameplayEnemySnapshot>()
            };
        }
    }
}
