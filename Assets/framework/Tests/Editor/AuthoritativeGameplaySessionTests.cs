using System;
using Haven.Framework.Services;
using Haven.Networking;
using NUnit.Framework;
using UnityEngine;

namespace Haven.Framework.Tests
{
    // 检查权威玩法对重复请求、距离和私有数据的处理。
    public sealed class AuthoritativeGameplaySessionTests
    {
        // 同一采集请求只能结算一次。
        [Test]
        public void Collect_IsServerAuthoritativeAndRejectsDuplicateRequest()
        {
            var session = new AuthoritativeGameplaySession();
            var position = new Vector3(3f, 1f, 0f); // 三维世界坐标

            var first = session.Collect(10, "collect-1", "wood_01", position, 1f);
            var duplicate = session.Collect(10, "collect-1", "wood_01", position, 2f); // 重复项

            Assert.IsTrue(first.Succeeded, first.Error?.ToString());
            Assert.IsFalse(duplicate.Succeeded);
            Assert.AreEqual(GameplayErrorCodes.DuplicateRequest, duplicate.Error.Code);
            Assert.AreEqual(1, Quantity(session.SnapshotFor(10, 2f), 10, GameplayItemIds.Wood));
            Assert.AreEqual(7, FindNode(session.SnapshotFor(10, 2f), "wood_01").Remaining);
        }

        // 按服务端位置核算采集距离。
        [Test]
        public void Collect_UsesServerPlayerPositionForRangeCheck()
        {
            var session = new AuthoritativeGameplaySession();

            var result = session.Collect(10, "too-far", "wood_01", new Vector3(20f, 1f, 20f), 1f);

            Assert.IsFalse(result.Succeeded);
            Assert.AreEqual(GameplayErrorCodes.OutOfRange, result.Error.Code);
            Assert.AreEqual(0, Quantity(session.SnapshotFor(10, 1f), 10, GameplayItemIds.Wood));
        }

        // 成功建造只扣一次材料。
        [Test]
        public void Build_DeductsServerInventoryAndRejectsDuplicate()
        {
            var session = new AuthoritativeGameplaySession();
            Gather(session, 10, GameplayItemIds.Wood, "wood_01", new Vector3(3f, 1f, 0f), 2, 1f);
            Gather(session, 10, GameplayItemIds.Stone, "stone_01", new Vector3(-3f, 1f, 0f), 1, 2f);

            var position = new Vector3(-1f, 1f, 0f); // 三维世界坐标
            var first = session.Build(10, "build-1", GameplayBuildingTypes.Firepit, position, 0f,
                new Vector3(-3f, 1f, 0f), 3f);
            // 保留相同请求编号再次尝试建造，确认背包不会被重复扣除。
            var duplicate = session.Build(10, "build-1", GameplayBuildingTypes.Firepit, position + Vector3.right, 0f,
                new Vector3(-3f, 1f, 0f), 4f);
            var overlapping = session.Build(10, "build-2", GameplayBuildingTypes.Firepit, position, 0f,
                new Vector3(-3f, 1f, 0f), 5f);

            Assert.IsTrue(first.Succeeded, first.Error?.ToString());
            Assert.IsFalse(duplicate.Succeeded);
            Assert.AreEqual(GameplayErrorCodes.DuplicateRequest, duplicate.Error.Code);
            Assert.IsFalse(overlapping.Succeeded);
            Assert.AreEqual(GameplayErrorCodes.InvalidPlacement, overlapping.Error.Code);
            var snapshot = session.SnapshotFor(10, 4f);
            Assert.AreEqual(1, snapshot.Buildings.Length);
            Assert.AreEqual(0, Quantity(snapshot, 10, GameplayItemIds.Wood));
            Assert.AreEqual(0, Quantity(snapshot, 10, GameplayItemIds.Stone));
        }

        // 任务奖励不可重复领取。
        [Test]
        public void QuestReward_CanOnlyBeClaimedOnce()
        {
            var session = new AuthoritativeGameplaySession();
            Gather(session, 10, GameplayItemIds.Wood, "wood_01", new Vector3(3f, 1f, 0f), 3, 1f);
            Gather(session, 20, GameplayItemIds.Stone, "stone_01", new Vector3(-3f, 1f, 0f), 2, 3f);
            Assert.IsTrue(session.Contribute(10, "wood-part-1", GameplayItemIds.Wood, 1, Vector3.zero, 4f).Succeeded);
            Assert.IsTrue(session.Contribute(10, "wood-part-2", GameplayItemIds.Wood, 2, Vector3.zero, 4.5f).Succeeded);
            Assert.IsTrue(session.Contribute(20, "stone-all", GameplayItemIds.Stone, 2, Vector3.zero, 5f).Succeeded);

            var first = session.ClaimReward(10, "claim-1", Vector3.zero, 8f);
            var second = session.ClaimReward(10, "claim-2", Vector3.zero, 9f);
            var teammate = session.ClaimReward(20, "claim-teammate", Vector3.zero, 9f); // 队友

            Assert.IsTrue(first.Succeeded, first.Error?.ToString());
            Assert.IsFalse(second.Succeeded);
            Assert.AreEqual(GameplayErrorCodes.RewardClaimed, second.Error.Code);
            Assert.IsTrue(teammate.Succeeded, teammate.Error?.ToString());
            Assert.AreEqual(10, Quantity(session.SnapshotFor(10, 9f), 10, GameplayItemIds.Coin));
            Assert.AreEqual(10, Quantity(session.SnapshotFor(20, 9f), 20, GameplayItemIds.Coin));
        }

        // 中途加入者看到既有世界但拥有独立进度。
        [Test]
        public void LateJoinSnapshot_ContainsExistingWorldAndFreshPlayerState()
        {
            var session = new AuthoritativeGameplaySession();
            Gather(session, 10, GameplayItemIds.Wood, "wood_01", new Vector3(3f, 1f, 0f), 2, 1f);
            Gather(session, 10, GameplayItemIds.Stone, "stone_01", new Vector3(-3f, 1f, 0f), 1, 2f);
            Assert.IsTrue(session.Build(10, "existing-building", GameplayBuildingTypes.Firepit,
                new Vector3(-1f, 1f, 0f), 0f, new Vector3(-3f, 1f, 0f), 3f).Succeeded);

            session.AddOrUpdatePlayer(20, Vector3.zero);
            var snapshot = session.SnapshotFor(20, 4f);

            Assert.AreEqual(20, snapshot.LocalPlayerId);
            Assert.AreEqual(2, snapshot.Players.Length);
            Assert.AreEqual(1, snapshot.Buildings.Length);
            Assert.AreEqual(0, Quantity(snapshot, 20, GameplayItemIds.Wood));
            Assert.AreEqual(6, FindNode(snapshot, "wood_01").Remaining);
            Assert.AreEqual(0, snapshot.Players[0].Inventory.Length, "Other players' inventories must remain private.");
        }

        // 重复的制作命令不能再次扣料。
        [Test]
        public void CraftAxe_DeductsMaterialsAndRejectsReplay()
        {
            var session = new AuthoritativeGameplaySession();
            Gather(session, 10, GameplayItemIds.Wood, "wood_01", new Vector3(3f, 1f, 0f), 2, 1f);
            Gather(session, 10, GameplayItemIds.Stone, "stone_01", new Vector3(-3f, 1f, 0f), 1, 2f);

            var first = session.CraftAxe(10, "axe-1", Vector3.zero, 3f);
            var replay = session.CraftAxe(10, "axe-1", Vector3.zero, 4f); // 重放结果

            Assert.IsTrue(first.Succeeded, first.Error?.ToString());
            Assert.AreEqual(GameplayErrorCodes.DuplicateRequest, replay.Error.Code);
            Assert.AreEqual(1, Quantity(session.SnapshotFor(10, 4f), 10, GameplayItemIds.Axe));
            Assert.AreEqual(0, Quantity(session.SnapshotFor(10, 4f), 10, GameplayItemIds.Wood));
        }

        // 要求两人共同贡献并隔离各自背包。
        [Test]
        public void SharedQuest_RequiresTwoContributorsAndProtectsPrivateInventory()
        {
            var session = new AuthoritativeGameplaySession();
            Gather(session, 10, GameplayItemIds.Wood, "wood_01", new Vector3(3f, 1f, 0f), 3, 1f);
            Gather(session, 10, GameplayItemIds.Stone, "stone_01", new Vector3(-3f, 1f, 0f), 2, 3f);
            Assert.IsTrue(session.Contribute(10, "wood-all", GameplayItemIds.Wood, 3, Vector3.zero, 5f).Succeeded);
            Assert.IsTrue(session.Contribute(10, "stone-part", GameplayItemIds.Stone, 1, Vector3.zero, 5.5f).Succeeded);
            Assert.IsFalse(session.SnapshotFor(10, 6f).SharedQuest.IsComplete);
            Assert.AreEqual(GameplayErrorCodes.QuestIncomplete,
                session.ClaimReward(10, "claim-early", Vector3.zero, 6f).Error.Code);

            Gather(session, 20, GameplayItemIds.Stone, "stone_01", new Vector3(-3f, 1f, 0f), 1, 7f);
            Assert.IsTrue(session.Contribute(20, "last-stone", GameplayItemIds.Stone, 1, Vector3.zero, 8f).Succeeded);
            var otherView = session.SnapshotFor(20, 8f); // 对方视图
            Assert.IsTrue(otherView.SharedQuest.IsComplete);
            Assert.AreEqual(0, otherView.Players[0].Inventory.Length);
            Assert.AreEqual(0, Quantity(otherView, 20, GameplayItemIds.Stone));
        }

        // 敌人死亡与复活由服务端推进。
        [Test]
        public void Enemy_DeathAndRespawnAreServerControlled()
        {
            var session = new AuthoritativeGameplaySession();
            var position = new Vector3(0f, 1f, 5f); // 三维世界坐标
            // 多次推进模拟以核对敌人状态变化。
            for (var index = 0; index < 4; index++)
                Assert.IsTrue(session.Attack(10, "hit-" + index, "raider_01", position, 1f + index * 0.5f).Succeeded);

            Assert.IsFalse(session.SnapshotFor(10, 3f).Enemies[0].IsAlive);
            Assert.IsFalse(session.Step(8.9f, 0.1f));
            Assert.IsTrue(session.Step(10.5f, 0.1f));
            Assert.IsTrue(session.SnapshotFor(10, 10.5f).Enemies[0].IsAlive);
            Assert.AreEqual(100, session.SnapshotFor(10, 10.5f).Enemies[0].Health);
        }

        // 离场玩家不再出现在后续快照。
        [Test]
        public void RemovePlayer_RemovesItFromFutureLateJoinSnapshots()
        {
            var session = new AuthoritativeGameplaySession();
            session.AddOrUpdatePlayer(10, Vector3.zero);
            session.AddOrUpdatePlayer(20, Vector3.right);

            Assert.IsTrue(session.RemovePlayer(10));

            var snapshot = session.SnapshotFor(20, 1f);
            Assert.AreEqual(1, snapshot.Players.Length);
            Assert.AreEqual(20, snapshot.Players[0].PlayerId);
        }

        // 准备指定数量的采集物资。
        // session（当前会话）、playerId（玩家编号）、itemId（物品标识）、nodeId（采集点编号）。
        // position（空间位置）、count（数量）、startTime（起始时刻）。
        private static void Gather(
            AuthoritativeGameplaySession session,
            int playerId,
            string itemId,
            string nodeId,
            Vector3 position,
            int count,
            float startTime)
        {
            // 按数量逐次采集，每次都使用独立请求。
            for (var index = 0; index < count; index++)
            {
                var result = session.Collect(playerId, $"{itemId}-{startTime}-{index}", nodeId, position,
                    startTime + index * 0.5f);
                Assert.IsTrue(result.Succeeded, result.Error?.ToString());
            }
        }

        // 读取断言需要的物品数量。
        // snapshot（状态快照）、playerId（玩家编号）、itemId（物品标识）。
        private static int Quantity(GameplaySnapshot snapshot, int playerId, string itemId)
        {
            // 在快照中锁定目标玩家。
            foreach (var player in snapshot.Players ?? Array.Empty<GameplayPlayerSnapshot>())
            {
                if (player.PlayerId != playerId)
                    continue;
                // 查询指定材料的结算数量。
                foreach (var item in player.Inventory ?? Array.Empty<GameplayInventoryItemSnapshot>())
                {
                    if (item.ItemId == itemId)
                        return item.Quantity;
                }
            }
            return 0;
        }

        // 按标识定位待采集的资源点。
        // snapshot（状态快照）、nodeId（采集点编号）。
        private static GameplayResourceNodeSnapshot FindNode(GameplaySnapshot snapshot, string nodeId)
        {
            // 定位供本例使用的采集点。
            foreach (var node in snapshot.ResourceNodes ?? Array.Empty<GameplayResourceNodeSnapshot>())
            {
                if (node.NodeId == nodeId)
                    return node;
            }
            Assert.Fail("Missing resource node: " + nodeId);
            return default;
        }
    }
}
