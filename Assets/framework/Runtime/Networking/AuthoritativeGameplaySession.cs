using System;
using System.Collections.Generic;
using Haven.Framework.Core;
using Haven.Framework.Services;
using UnityEngine;

namespace Haven.Networking
{
    // 维护服务端认可的玩家、资源、建筑、敌人及共享任务状态。
    internal sealed class AuthoritativeGameplaySession
    {
        private const float CollectDistance = 3.25f; // 采集距离上限
        private const float BuildDistance = 5f; // 建造距离上限
        private const float AttackDistance = 3.5f; // 攻击距离上限
        private const float BuildingSeparation = 1.5f; // 建筑最小间距
        private const float WorldExtent = 30f; // 世界边界范围
        private const float CollectCooldown = 0.35f; // 采集冷却
        private const float BuildCooldown = 0.5f; // 建造冷却
        private const float AttackCooldown = 0.4f; // 攻击冷却
        private const float ClaimCooldown = 0.5f; // 领奖冷却
        private const float CraftCooldown = 0.5f; // 制作冷却
        private const float ContributeCooldown = 0.2f; // 贡献冷却
        private const float ResourceRespawnSeconds = 12f; // 资源恢复秒数
        private const float EnemyRespawnSeconds = 8f; // 敌人复活秒数
        private const float EnemyMoveSpeed = 1.25f; // 敌人移动速度
        private const int RequestHistoryCapacity = 65536; // 请求记录容量
        private const int QuestWoodRequired = 3; // 任务所需木材
        private const int QuestStoneRequired = 2; // 任务所需石料
        private const int RequiredContributors = 2; // 所需贡献人数
        private const int QuestCoinReward = 10; // 任务金币回报
        private const int MaximumBuildings = 24; // 建筑数量上限

        // 按玩家保留有限的命令记录，防止网络重放重复结算。
        private sealed class RequestHistory
        {
            private readonly HashSet<string> _ids = new HashSet<string>(StringComparer.Ordinal); // 标识集合

            // 拒绝已处理的标识并限制历史记录占用。
            // requestId 为请求标识。
            public bool TryAdd(string requestId)
            {
                // 历史记录达到容量上限后拒绝新增，不能靠清空历史使旧请求再次生效。
                if (_ids.Count >= RequestHistoryCapacity)
                    return false;
                if (!_ids.Add(requestId))
                    return false;
                return true;
            }
        }

        // 隔离个人库存、进度和各项操作冷却。
        private sealed class PlayerState
        {
            public int PlayerId; // 玩家编号
            public Vector3 Position; // 世界空间位置向量
            public readonly Dictionary<string, int> Inventory = new Dictionary<string, int>(StringComparer.Ordinal); // 物品容器
            public readonly RequestHistory Requests = new RequestHistory(); // 请求记录
            public int CollectedWood; // 已采木材
            public int BuiltCampfires; // 已建篝火数
            public int DefeatedEnemies; // 已击败敌人数
            public bool RewardClaimed; // 是否已经领奖
            public float NextCollectAt; // 下次可采集时刻
            public float NextBuildAt; // 下次可建造时刻
            public float NextAttackAt; // 下次可攻击时刻
            public float NextClaimAt; // 下次可领奖时刻
            public float NextCraftAt; // 下次可制作时刻
            public float NextContributeAt; // 下次可贡献时刻
            public int ContributedWood; // 已贡献木材
            public int ContributedStone; // 已贡献石料
        }

        // 记录采集点余量与下次恢复时间。
        private sealed class ResourceNodeState
        {
            public string NodeId; // 采集点编号
            public string ItemId; // 物品标识
            public Vector3 Position; // 世界空间位置向量
            public int Remaining; // 剩余量
            public int Capacity; // 容量上限
            public float RespawnAt; // 恢复时刻
        }

        // 保存已获准建造的对象和位置。
        private sealed class BuildingState
        {
            public string BuildingId; // 建筑编号
            public string BuildingType; // 建筑类别
            public int OwnerPlayerId; // 所属玩家编号
            public Vector3 Position; // 世界空间位置向量
            public float Yaw; // 绕竖轴的角度（度）
        }

        // 维护敌人的生命、位置与复活计时。
        private sealed class EnemyState
        {
            public string EnemyId; // 敌人编号
            public Vector3 SpawnPosition; // 出生坐标
            public Vector3 Position; // 世界空间位置向量
            public int Health; // 当前生命值
            public int MaximumHealth; // 生命值上限
            public int TargetPlayerId; // 目标玩家编号
            public bool IsAlive; // 是否存活
            public float RespawnAt; // 恢复时刻
        }

        private readonly Dictionary<int, PlayerState> _players = new Dictionary<int, PlayerState>(); // 玩家集合
        private readonly List<ResourceNodeState> _resourceNodes = new List<ResourceNodeState>(); // 采集点集合
        private readonly List<BuildingState> _buildings = new List<BuildingState>(); // 建筑集合
        private readonly List<EnemyState> _enemies = new List<EnemyState>(); // 敌人集合
        private readonly HashSet<int> _contributors = new HashSet<int>(); // 已贡献玩家集合
        private int _nextBuildingId = 1; // 下个建筑编号
        private long _revision = 1; // 状态修订号
        private int _contributedWood; // 已贡献木材
        private int _contributedStone; // 已贡献石料
        private string _questDialogue = "营地需要木材和石料。请与队友合作贡献物资。"; // 任务对白
        private string _questSource = "local-fallback"; // 任务来源

        public Func<Vector3, string, bool> ValidatePlacement { get; set; } // 放置检查回调

        // 更新共享任务展示信息，保留服务端的结算规则。
        // dialogue（管事对白）、source（任务文案来源）。
        public void SetQuestPresentation(string dialogue, string source)
        {
            if (string.IsNullOrWhiteSpace(dialogue) || dialogue.Length > 200)
                return;
            _questDialogue = dialogue.Trim();
            _questSource = source == "deepseek" ? "deepseek" : "local-fallback";
            _revision++;
        }

        // 建立本局共用的初始资源和敌人状态。
        public AuthoritativeGameplaySession()
        {
            _resourceNodes.Add(CreateNode("wood_01", GameplayItemIds.Wood, new Vector3(3f, 1f, 0f), 8));
            _resourceNodes.Add(CreateNode("wood_02", GameplayItemIds.Wood, new Vector3(0f, 1f, 3f), 8));
            _resourceNodes.Add(CreateNode("stone_01", GameplayItemIds.Stone, new Vector3(-3f, 1f, 0f), 8));
            _enemies.Add(new EnemyState
            {
                EnemyId = "raider_01",
                SpawnPosition = new Vector3(0f, 1f, 5f),
                Position = new Vector3(0f, 1f, 5f),
                Health = 100,
                MaximumHealth = 100,
                TargetPlayerId = -1,
                IsAlive = true
            });
        }

        // 按玩家编号刷新权威位置，首次出现时创建个人状态。
        // playerId（玩家编号）、position（世界空间位置向量）。
        public bool AddOrUpdatePlayer(int playerId, Vector3 position)
        {
            if (!_players.TryGetValue(playerId, out var player))
            {
                player = new PlayerState { PlayerId = playerId, Position = position };
                _players.Add(playerId, player);
                _revision++;
                return true;
            }

            if ((player.Position - position).sqrMagnitude <= 0.0001f)
                return false;
            player.Position = position;
            _revision++;
            return true;
        }

        // 移除离开的玩家，使后续快照不再包含该角色。
        // playerId 为玩家编号。
        public bool RemovePlayer(int playerId)
        {
            if (!_players.Remove(playerId))
                return false;
            // 清除敌人对离线玩家的追踪。
            foreach (var enemy in _enemies)
            {
                if (enemy.TargetPlayerId == playerId)
                    enemy.TargetPlayerId = -1;
            }
            _revision++;
            return true;
        }

        // 提供当前会话的玩家编号。
        public int[] PlayerIds()
        {
            var result = new int[_players.Count];
            _players.Keys.CopyTo(result, 0);
            return result;
        }

        // 为请求者生成当前世界视图。
        // playerId（玩家编号）、requestId（请求标识）、serverPosition（权威世界坐标）。
        public FrameworkResult<GameplaySnapshot> Refresh(int playerId, string requestId, Vector3 serverPosition)
        {
            var begin = BeginRequest(playerId, requestId, serverPosition, out var player);
            if (!begin.Succeeded)
                return FrameworkResult<GameplaySnapshot>.Failure(begin.Error);
            _revision++;
            return Success(playerId, 0f);
        }

        // 核对距离、余量和冷却后才增加库存并减少采集点存量。
        // playerId（玩家编号）、requestId（请求标识）、nodeId（采集点编号）、serverPosition（权威世界坐标）。
        // now（当前时刻）。
        public FrameworkResult<GameplaySnapshot> Collect(
            int playerId, string requestId, string nodeId, Vector3 serverPosition, float now)
        {
            var begin = BeginRequest(playerId, requestId, serverPosition, out var player);
            if (!begin.Succeeded)
                return FrameworkResult<GameplaySnapshot>.Failure(begin.Error);
            if (now < player.NextCollectAt)
                return Failure(GameplayErrorCodes.RateLimited, "采集操作过快，请稍后重试。", true);

            var node = _resourceNodes.Find(value => string.Equals(value.NodeId, nodeId, StringComparison.Ordinal)); // 资源节点
            if (node == null)
                return Failure(GameplayErrorCodes.NotFound, "资源节点不存在。", false);
            if (node.Remaining <= 0)
                return Failure(GameplayErrorCodes.Depleted, "资源节点尚未刷新。", true);
            // 距离以服务端角色位置为准，不采信客户端自行报告的采集范围。
            if (HorizontalDistance(serverPosition, node.Position) > CollectDistance)
                return Failure(GameplayErrorCodes.OutOfRange, "距离资源节点太远。", true);

            player.NextCollectAt = now + CollectCooldown;
            node.Remaining--;
            // 最后一份物资取走后才安排资源再生。
            if (node.Remaining == 0)
                node.RespawnAt = now + ResourceRespawnSeconds;
            AddItem(player, node.ItemId, 1);
            if (node.ItemId == GameplayItemIds.Wood)
                player.CollectedWood++;
            _revision++;
            return Success(playerId, now);
        }

        // 按配方核对材料，扣除后把斧头放入个人库存。
        // playerId（玩家编号）、requestId（请求标识）、serverPosition（权威世界坐标）、now（当前时刻）。
        public FrameworkResult<GameplaySnapshot> CraftAxe(
            int playerId, string requestId, Vector3 serverPosition, float now)
        {
            var begin = BeginRequest(playerId, requestId, serverPosition, out var player);
            if (!begin.Succeeded)
                return FrameworkResult<GameplaySnapshot>.Failure(begin.Error);
            if (now < player.NextCraftAt)
                return Failure(GameplayErrorCodes.RateLimited, "制作操作过快。", true);
            if (GetItem(player, GameplayItemIds.Wood) < 2 || GetItem(player, GameplayItemIds.Stone) < 1)
                return Failure(GameplayErrorCodes.InsufficientItems, "制作斧头需要 2 木和 1 石。", true);

            player.NextCraftAt = now + CraftCooldown;
            AddItem(player, GameplayItemIds.Wood, -2);
            AddItem(player, GameplayItemIds.Stone, -1);
            AddItem(player, GameplayItemIds.Axe, 1);
            _revision++;
            return Success(playerId, now);
        }

        // 将玩家物资计入共享目标，同时记录贡献者身份。
        // playerId（玩家编号）、requestId（请求标识）、itemId（物品标识）、quantity（物资数量）。
        // serverPosition（权威世界坐标）、now（当前时刻）。
        public FrameworkResult<GameplaySnapshot> Contribute(
            int playerId, string requestId, string itemId, int quantity, Vector3 serverPosition, float now)
        {
            var begin = BeginRequest(playerId, requestId, serverPosition, out var player);
            if (!begin.Succeeded)
                return FrameworkResult<GameplaySnapshot>.Failure(begin.Error);
            if (now < player.NextContributeAt)
                return Failure(GameplayErrorCodes.RateLimited, "贡献操作过快。", true);
            if (quantity < 1 || quantity > 10)
                return Failure(GameplayErrorCodes.InvalidQuantity, "单次贡献数量必须在 1 到 10 之间。", false);

            var remaining = itemId == GameplayItemIds.Wood
                ? QuestWoodRequired - _contributedWood
                : itemId == GameplayItemIds.Stone
                    ? QuestStoneRequired - _contributedStone
                    : -1;
            // 贡献不能超过任务缺口，避免吞掉额外物资。
            if (remaining <= 0 || quantity > remaining)
                return Failure(GameplayErrorCodes.InvalidQuantity, "该物资的委托需求已满或贡献数量超出剩余需求。", false);
            if (GetItem(player, itemId) < quantity)
                return Failure(GameplayErrorCodes.InsufficientItems, "背包物资不足。", true);
            // 先试算两种材料和参与人数，所有条件通过后才实际扣料。
            var willFinishWood = _contributedWood + (itemId == GameplayItemIds.Wood ? quantity : 0) >= QuestWoodRequired;
            var willFinishStone = _contributedStone + (itemId == GameplayItemIds.Stone ? quantity : 0) >= QuestStoneRequired; // 石料是否即将达标
            var contributorCountAfter = _contributors.Count + (_contributors.Contains(playerId) ? 0 : 1); // 本次提交后贡献人数
            // 最后一笔材料必须同时满足贡献人数条件，防止单人提前填满目标。
            if (willFinishWood && willFinishStone && contributorCountAfter < RequiredContributors)
                return Failure(GameplayErrorCodes.QuestIncomplete, "共享委托需要另一名玩家共同贡献。", true);

            player.NextContributeAt = now + ContributeCooldown;
            AddItem(player, itemId, -quantity);
            _contributors.Add(playerId);
            if (itemId == GameplayItemIds.Wood)
            {
                player.ContributedWood += quantity;
                _contributedWood += quantity;
            }
            else
            {
                player.ContributedStone += quantity;
                _contributedStone += quantity;
            }
            _revision++;
            return Success(playerId, now);
        }

        // 检查边界、距离、间距和成本，全部满足后才落地并扣料。
        // playerId（玩家编号）、requestId（请求标识）、buildingType（建筑类别）。
        // requestedPosition（候选世界坐标）、yaw（绕竖轴的角度（度））、serverPosition（权威世界坐标）。
        // now（当前时刻）。
        public FrameworkResult<GameplaySnapshot> Build(
            int playerId, string requestId, string buildingType, Vector3 requestedPosition, float yaw,
            Vector3 serverPosition, float now)
        {
            var begin = BeginRequest(playerId, requestId, serverPosition, out var player);
            if (!begin.Succeeded)
                return FrameworkResult<GameplaySnapshot>.Failure(begin.Error);
            if (now < player.NextBuildAt)
                return Failure(GameplayErrorCodes.RateLimited, "建造操作过快，请稍后重试。", true);
            buildingType = (buildingType ?? string.Empty).Trim().ToLowerInvariant();
            if (!TryGetRecipe(buildingType, out var woodCost, out var stoneCost))
                return Failure(GameplayErrorCodes.InvalidRequest, "未知建筑类型。", false);
            if (!IsFinite(requestedPosition) || !IsFinite(yaw) ||
                HorizontalDistance(serverPosition, requestedPosition) > BuildDistance)
                return Failure(GameplayErrorCodes.OutOfRange, "建造位置距离玩家太远。", true);
            if (Mathf.Abs(requestedPosition.x) > WorldExtent || Mathf.Abs(requestedPosition.z) > WorldExtent)
                return Failure(GameplayErrorCodes.InvalidPlacement, "建造位置超出服务器允许范围。", false);
            if (_buildings.Count >= MaximumBuildings)
                return Failure(GameplayErrorCodes.InvalidPlacement, "本局建筑已达数量上限。", false);
            // 逐个比较已有建筑的水平间距，排除相互覆盖的落点。
            foreach (var existing in _buildings)
            {
                if (HorizontalDistance(existing.Position, requestedPosition) < BuildingSeparation)
                    return Failure(GameplayErrorCodes.InvalidPlacement, "该位置与已有建筑重叠。", true);
            }
            if (GetItem(player, GameplayItemIds.Wood) < woodCost || GetItem(player, GameplayItemIds.Stone) < stoneCost)
                return Failure(GameplayErrorCodes.InsufficientItems, "建造材料不足。", true);
            // 场景碰撞检查也通过后才能真正扣除建材。
            if (ValidatePlacement != null && !ValidatePlacement(requestedPosition, buildingType))
                return Failure(GameplayErrorCodes.InvalidPlacement, "地面坡度过大或建造区域被物体占据。", true);

            player.NextBuildAt = now + BuildCooldown;
            AddItem(player, GameplayItemIds.Wood, -woodCost);
            AddItem(player, GameplayItemIds.Stone, -stoneCost);
            _buildings.Add(new BuildingState
            {
                BuildingId = $"building_{_nextBuildingId++:D4}",
                BuildingType = buildingType,
                OwnerPlayerId = playerId,
                Position = requestedPosition,
                Yaw = Mathf.Repeat(yaw, 360f)
            });
            if (buildingType == GameplayBuildingTypes.Firepit)
                player.BuiltCampfires++;
            _revision++;
            return Success(playerId, now);
        }

        // 核对目标与攻击间隔，结算伤害及击败收益。
        // playerId（玩家编号）、requestId（请求标识）、enemyId（敌人编号）、serverPosition（权威世界坐标）。
        // now（当前时刻）。
        public FrameworkResult<GameplaySnapshot> Attack(
            int playerId, string requestId, string enemyId, Vector3 serverPosition, float now)
        {
            var begin = BeginRequest(playerId, requestId, serverPosition, out var player);
            if (!begin.Succeeded)
                return FrameworkResult<GameplaySnapshot>.Failure(begin.Error);
            if (now < player.NextAttackAt)
                return Failure(GameplayErrorCodes.RateLimited, "攻击操作过快，请稍后重试。", true);

            var enemy = _enemies.Find(value => string.Equals(value.EnemyId, enemyId, StringComparison.Ordinal)); // 敌人
            if (enemy == null)
                return Failure(GameplayErrorCodes.NotFound, "敌人不存在。", false);
            if (!enemy.IsAlive)
                return Failure(GameplayErrorCodes.EnemyDefeated, "敌人已经被击败。", true);
            if (HorizontalDistance(serverPosition, enemy.Position) > AttackDistance)
                return Failure(GameplayErrorCodes.OutOfRange, "距离敌人太远。", true);

            player.NextAttackAt = now + AttackCooldown;
            enemy.Health = Math.Max(0, enemy.Health - 25);
            // 只在生命值归零时记入击败数并安排复活。
            if (enemy.Health == 0)
            {
                enemy.IsAlive = false;
                enemy.TargetPlayerId = -1;
                enemy.RespawnAt = now + EnemyRespawnSeconds;
                player.DefeatedEnemies++;
            }
            _revision++;
            return Success(playerId, now);
        }

        // 按个人领奖标记防止同一共享目标重复支付。
        // playerId（玩家编号）、requestId（请求标识）、serverPosition（权威世界坐标）、now（当前时刻）。
        public FrameworkResult<GameplaySnapshot> ClaimReward(
            int playerId, string requestId, Vector3 serverPosition, float now)
        {
            var begin = BeginRequest(playerId, requestId, serverPosition, out var player);
            if (!begin.Succeeded)
                return FrameworkResult<GameplaySnapshot>.Failure(begin.Error);
            if (now < player.NextClaimAt)
                return Failure(GameplayErrorCodes.RateLimited, "领奖操作过快，请稍后重试。", true);
            if (!IsSharedQuestComplete())
                return Failure(GameplayErrorCodes.QuestIncomplete, "任务目标尚未全部完成。", true);
            // 未参与贡献的玩家不能仅凭共享进度领奖。
            if (!_contributors.Contains(playerId))
                return Failure(GameplayErrorCodes.QuestIncomplete, "只有参与贡献的玩家可以领取共享奖励。", false);
            // 按个人记录拦截使用新请求编号重复领奖。
            if (player.RewardClaimed)
                return Failure(GameplayErrorCodes.RewardClaimed, "任务奖励已经领取。", false);

            player.NextClaimAt = now + ClaimCooldown;
            player.RewardClaimed = true;
            AddItem(player, GameplayItemIds.Coin, QuestCoinReward);
            _revision++;
            return Success(playerId, now);
        }

        // 按经过时间推进资源恢复、敌人移动和复活。
        // now（当前时刻）、deltaTime（帧间隔（秒））。
        public bool Step(float now, float deltaTime)
        {
            var changed = false; // 本帧是否发生需要同步的变化
            // 只恢复已耗尽且计时结束的节点。
            foreach (var node in _resourceNodes)
            {
                if (node.Remaining > 0 || node.RespawnAt <= 0f || now < node.RespawnAt)
                    continue;
                node.Remaining = node.Capacity;
                node.RespawnAt = 0f;
                changed = true;
            }

            // 死亡目标按时间复活，存活目标按帧间隔追踪玩家。
            foreach (var enemy in _enemies)
            {
                // 敌人倒下后停止追踪，在复活计时结束时重置状态。
                if (!enemy.IsAlive)
                {
                    if (enemy.RespawnAt <= 0f || now < enemy.RespawnAt)
                        continue;
                    enemy.IsAlive = true;
                    enemy.Health = enemy.MaximumHealth;
                    enemy.Position = enemy.SpawnPosition;
                    enemy.TargetPlayerId = -1;
                    enemy.RespawnAt = 0f;
                    changed = true;
                    continue;
                }

                var target = FindNearestPlayer(enemy.Position);
                var targetId = target?.PlayerId ?? -1; // 目标标识
                if (enemy.TargetPlayerId != targetId)
                {
                    enemy.TargetPlayerId = targetId;
                    changed = true;
                }
                // 没有有效目标或本帧没有时间增量时不移动。
                if (target == null || deltaTime <= 0f)
                    continue;

                var offset = target.Position - enemy.Position; // 相对偏移
                offset.y = 0f;
                // 靠近目标后停止追赶，避免越过目标反复折返。
                if (offset.sqrMagnitude <= 1.5f * 1.5f)
                    continue;
                var movement = Vector3.ClampMagnitude(offset, EnemyMoveSpeed * deltaTime); // 世界移动向量
                enemy.Position += movement;
                changed = true;
            }

            if (changed)
                _revision++;
            return changed;
        }

        // 组合公共世界与请求者私有数据，避免泄露他人的背包。
        // localPlayerId（本机玩家编号）、now（当前时刻）。
        public GameplaySnapshot SnapshotFor(int localPlayerId, float now)
        {
            var playerIds = new List<int>(_players.Keys); // 玩家编号集合
            playerIds.Sort();
            var players = new GameplayPlayerSnapshot[playerIds.Count]; // 玩家集合
            // 逐个组装玩家视图，按接收者身份筛选私人信息。
            for (var index = 0; index < playerIds.Count; index++)
            {
                var player = _players[playerIds[index]];
                players[index] = new GameplayPlayerSnapshot
                {
                    PlayerId = player.PlayerId,
                    Position = player.Position,
                    // 对方角色保留公开状态，但其私人物品列表对当前接收者为空。
                    Inventory = player.PlayerId == localPlayerId
                        ? new[]
                        {
                            Item(GameplayItemIds.Wood, GetItem(player, GameplayItemIds.Wood)),
                            Item(GameplayItemIds.Stone, GetItem(player, GameplayItemIds.Stone)),
                            Item(GameplayItemIds.Axe, GetItem(player, GameplayItemIds.Axe)),
                            Item(GameplayItemIds.Coin, GetItem(player, GameplayItemIds.Coin))
                        }
                        : Array.Empty<GameplayInventoryItemSnapshot>(),
                    Quest = new GameplayQuestSnapshot
                    {
                        QuestId = "camp_rebuild_01",
                        CollectedWood = player.CollectedWood,
                        RequiredWood = QuestWoodRequired,
                        BuiltCampfires = player.BuiltCampfires,
                        RequiredCampfires = 1,
                        DefeatedEnemies = player.DefeatedEnemies,
                        RequiredEnemies = 1,
                        RewardClaimed = player.PlayerId == localPlayerId && player.RewardClaimed
                    }
                };
            }

            var nodes = new GameplayResourceNodeSnapshot[_resourceNodes.Count]; // 节点集合
            // 将余量与复活时刻转换成客户端可显示的采集状态。
            for (var index = 0; index < nodes.Length; index++)
            {
                var node = _resourceNodes[index]; // 资源节点
                nodes[index] = new GameplayResourceNodeSnapshot
                {
                    NodeId = node.NodeId,
                    ItemId = node.ItemId,
                    Position = node.Position,
                    Remaining = node.Remaining,
                    Capacity = node.Capacity,
                    RespawnRemainingSeconds = node.Remaining > 0 ? 0f : Math.Max(0f, node.RespawnAt - now)
                };
            }

            var buildings = new GameplayBuildingSnapshot[_buildings.Count]; // 建筑集合
            // 逐个复制建筑归属和空间姿态。
            for (var index = 0; index < buildings.Length; index++)
            {
                var building = _buildings[index]; // 建筑
                buildings[index] = new GameplayBuildingSnapshot
                {
                    BuildingId = building.BuildingId,
                    BuildingType = building.BuildingType,
                    OwnerPlayerId = building.OwnerPlayerId,
                    Position = building.Position,
                    Yaw = building.Yaw
                };
            }

            var enemies = new GameplayEnemySnapshot[_enemies.Count]; // 敌人集合
            // 同步敌人的生命值与剩余复活时间。
            for (var index = 0; index < enemies.Length; index++)
            {
                var enemy = _enemies[index]; // 敌人
                enemies[index] = new GameplayEnemySnapshot
                {
                    EnemyId = enemy.EnemyId,
                    Position = enemy.Position,
                    Health = enemy.Health,
                    MaximumHealth = enemy.MaximumHealth,
                    TargetPlayerId = enemy.TargetPlayerId,
                    IsAlive = enemy.IsAlive,
                    RespawnRemainingSeconds = enemy.IsAlive ? 0f : Math.Max(0f, enemy.RespawnAt - now)
                };
            }

            return new GameplaySnapshot
            {
                Revision = _revision,
                LocalPlayerId = localPlayerId,
                Players = players,
                ResourceNodes = nodes,
                Buildings = buildings,
                Enemies = enemies,
                SharedQuest = new GameplaySharedQuestSnapshot
                {
                    QuestId = "camp_coop_01",
                    Dialogue = _questDialogue,
                    Source = _questSource,
                    WoodContributed = _contributedWood,
                    WoodRequired = QuestWoodRequired,
                    StoneContributed = _contributedStone,
                    StoneRequired = QuestStoneRequired,
                    ContributorCount = ContributorCount(),
                    RequiredContributors = RequiredContributors,
                    // 整体贡献进度由全房间共享，领取标记则只读取当前接收者的记录。
                    LocalRewardClaimed = _players.TryGetValue(localPlayerId, out var local) && local.RewardClaimed
                }
            };
        }

        // 查找请求所属玩家并检查请求标识是否已使用。
        // playerId（玩家编号）、requestId（请求标识）、serverPosition（权威世界坐标）、player（玩家对象）。
        private FrameworkResult BeginRequest(int playerId, string requestId, Vector3 serverPosition, out PlayerState player)
        {
            AddOrUpdatePlayer(playerId, serverPosition);
            player = _players[playerId];
            requestId = (requestId ?? string.Empty).Trim();
            if (requestId.Length == 0 || requestId.Length > 64)
                return Failure(GameplayErrorCodes.InvalidRequest, "请求标识无效。", false).ToUntyped();
            // 请求编号在玩家自己的历史集合内去重。
            if (!player.Requests.TryAdd(requestId))
                return Failure(GameplayErrorCodes.DuplicateRequest, "重复请求或本局请求数上限已被服务器拒绝。", false).ToUntyped();
            return FrameworkResult.Success();
        }

        // 把成功操作后的最新视图返回给发起人。
        // playerId（玩家编号）、now（当前时刻）。
        private FrameworkResult<GameplaySnapshot> Success(int playerId, float now)
        {
            return FrameworkResult<GameplaySnapshot>.Success(SnapshotFor(playerId, now));
        }

        // 把规则拒绝原因封装为失败结果。
        // code（诊断代码）、message（消息内容）、retryable（是否允许重试）。
        private static FrameworkResult<GameplaySnapshot> Failure(string code, string message, bool retryable)
        {
            return FrameworkResult<GameplaySnapshot>.Failure(new FrameworkError(code, message, "GameplayServer", retryable));
        }

        // 初始化指定物资的采集点。
        // nodeId（采集点编号）、itemId（物品标识）、position（世界空间位置向量）、capacity（容量上限）。
        private static ResourceNodeState CreateNode(string nodeId, string itemId, Vector3 position, int capacity)
        {
            return new ResourceNodeState
            {
                NodeId = nodeId,
                ItemId = itemId,
                Position = position,
                Remaining = capacity,
                Capacity = capacity
            };
        }

        // 按世界坐标选出距离敌人最近的玩家。
        // position 为世界空间位置向量。
        private PlayerState FindNearestPlayer(Vector3 position)
        {
            PlayerState nearest = null; // 最近目标
            var bestDistance = float.MaxValue; // 最短距离
            // 保留距离最近的有效玩家。
            foreach (var player in _players.Values)
            {
                var distance = HorizontalDistance(position, player.Position); // 交互距离
                if (distance >= bestDistance || distance > 20f)
                    continue;
                bestDistance = distance;
                nearest = player;
            }
            return nearest;
        }

        // 查找允许建造的类型及所需物资。
        // buildingType（建筑类别）、woodCost（木材消耗）、stoneCost（石料消耗）。
        private static bool TryGetRecipe(string buildingType, out int woodCost, out int stoneCost)
        {
            buildingType = (buildingType ?? string.Empty).Trim().ToLowerInvariant();
            // 仅为支持的建筑类型返回材料成本。
            switch (buildingType)
            {
                case GameplayBuildingTypes.Firepit:
                    woodCost = 2;
                    stoneCost = 1;
                    return true;
                case GameplayBuildingTypes.WallWood:
                    woodCost = 3;
                    stoneCost = 0;
                    return true;
                default:
                    woodCost = 0;
                    stoneCost = 0;
                    return false;
            }
        }

        // 同时核对材料总量与参与人数。
        private bool IsSharedQuestComplete()
        {
            return _contributedWood >= QuestWoodRequired &&
                   _contributedStone >= QuestStoneRequired &&
                   ContributorCount() >= RequiredContributors;
        }

        // 统计参与共享任务的不同玩家。
        private int ContributorCount()
        {
            return _contributors.Count;
        }

        // 按物品标识累计或扣减库存。
        // player（玩家对象）、itemId（物品标识）、delta（变化量）。
        private static void AddItem(PlayerState player, string itemId, int delta)
        {
            var quantity = Math.Max(0, GetItem(player, itemId) + delta); // 物资数量
            player.Inventory[itemId] = quantity;
        }

        // 读取指定物品数量，处理尚未持有的情况。
        // player（玩家对象）、itemId（物品标识）。
        private static int GetItem(PlayerState player, string itemId)
        {
            return player.Inventory.TryGetValue(itemId, out var quantity) ? quantity : 0;
        }

        // 构造供快照传输的物品条目。
        // itemId（物品标识）、quantity（物资数量）。
        private static GameplayInventoryItemSnapshot Item(string itemId, int quantity)
        {
            return new GameplayInventoryItemSnapshot { ItemId = itemId, Quantity = quantity };
        }

        // 在水平面核算交互范围。
        // left（起点坐标）、right（终点坐标）。
        private static float HorizontalDistance(Vector3 left, Vector3 right)
        {
            left.y = 0f;
            right.y = 0f;
            return Vector3.Distance(left, right);
        }

        // 逐分量检查位置是否为有限值。
        // value 为待检查的坐标或数值。
        private static bool IsFinite(Vector3 value)
        {
            return IsFinite(value.x) && IsFinite(value.y) && IsFinite(value.z);
        }

        // 排除非数值和无穷值。
        // value 为待检查的坐标或数值。
        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }
    }

    // 在无需快照的调用处保留操作状态和错误。
    internal static class GameplayResultExtensions
    {
        // 剥离结果载荷，保留失败原因。
        // result 为处理结果。
        public static FrameworkResult ToUntyped(this FrameworkResult<GameplaySnapshot> result)
        {
            return result.Succeeded ? FrameworkResult.Success() : FrameworkResult.Failure(result.Error);
        }
    }
}
