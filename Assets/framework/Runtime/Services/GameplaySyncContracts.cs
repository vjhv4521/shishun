using System;
using System.Collections;
using Haven.Framework.Core;
using UnityEngine;

namespace Haven.Framework.Services
{
    // 单种库存及持有量。
    [Serializable]
    public struct GameplayInventoryItemSnapshot
    {
        public string ItemId; // 物品标识
        public int Quantity; // 物资数量
    }

    // 个人任务目标与已完成数量。
    [Serializable]
    public struct GameplayQuestSnapshot
    {
        public string QuestId; // 委托编号
        public int CollectedWood; // 已采木材
        public int RequiredWood; // 木材需求量
        public int BuiltCampfires; // 已建篝火数
        public int RequiredCampfires; // 篝火目标数
        public int DefeatedEnemies; // 已击败敌人数
        public int RequiredEnemies; // 敌人目标数
        public bool RewardClaimed; // 是否已经领奖

        // 是否达成全部条件。
        public bool IsComplete =>
            CollectedWood >= RequiredWood &&
            BuiltCampfires >= RequiredCampfires &&
            DefeatedEnemies >= RequiredEnemies;
    }

    // 指定玩家在当前版本的状态。
    [Serializable]
    public struct GameplayPlayerSnapshot
    {
        public int PlayerId; // 玩家编号
        public Vector3 Position; // 三维世界坐标
        public GameplayInventoryItemSnapshot[] Inventory; // 物品容器
        public GameplayQuestSnapshot Quest; // 任务
    }

    // 多人共同贡献的目标与本人领奖状态。
    [Serializable]
    public struct GameplaySharedQuestSnapshot
    {
        public string QuestId; // 委托编号
        public string Dialogue; // 管事对白
        public string Source; // 任务文案来源
        public int WoodContributed; // 木材累计贡献
        public int WoodRequired; // 木材目标
        public int StoneContributed; // 石料累计贡献
        public int StoneRequired; // 石料目标
        public int ContributorCount; // 参与贡献人数
        public int RequiredContributors; // 所需贡献人数
        public bool LocalRewardClaimed; // 本人是否已领奖

        // 是否达成全部条件。
        public bool IsComplete => WoodContributed >= WoodRequired &&
                                  StoneContributed >= StoneRequired &&
                                  ContributorCount >= RequiredContributors;
    }

    // 记录一次操作是否被接受及拒绝原因。
    [Serializable]
    public struct GameplayCommandResult
    {
        public string RequestId; // 请求标识
        public string Command; // 操作命令
        public bool Succeeded; // 是否执行成功
        public string ErrorCode; // 错误码
        public string Message; // 消息内容
    }

    // 采集点位置、容量和刷新状态。
    [Serializable]
    public struct GameplayResourceNodeSnapshot
    {
        public string NodeId; // 采集点编号
        public string ItemId; // 物品标识
        public Vector3 Position; // 三维世界坐标
        public int Remaining; // 剩余量
        public int Capacity; // 容量上限
        public float RespawnRemainingSeconds; // 恢复倒计时（秒）
    }

    // 已建造对象的位置与方向。
    [Serializable]
    public struct GameplayBuildingSnapshot
    {
        public string BuildingId; // 建筑编号
        public string BuildingType; // 建筑类别
        public int OwnerPlayerId; // 所属玩家编号
        public Vector3 Position; // 三维世界坐标
        public float Yaw; // 绕竖轴的角度（度）
    }

    // 敌人的生命及复活状态。
    [Serializable]
    public struct GameplayEnemySnapshot
    {
        public string EnemyId; // 敌人编号
        public Vector3 Position; // 三维世界坐标
        public int Health; // 当前生命值
        public int MaximumHealth; // 生命值上限
        public int TargetPlayerId; // 目标玩家编号
        public bool IsAlive; // 是否存活
        public float RespawnRemainingSeconds; // 恢复倒计时（秒）
    }

    // 从单个玩家视角观察到的本局世界。
    [Serializable]
    public struct GameplaySnapshot
    {
        public long Revision; // 状态修订号
        public int LocalPlayerId; // 本机玩家编号
        public GameplayPlayerSnapshot[] Players; // 玩家集合
        public GameplayResourceNodeSnapshot[] ResourceNodes; // 采集点集合
        public GameplayBuildingSnapshot[] Buildings; // 建筑集合
        public GameplayEnemySnapshot[] Enemies; // 敌人集合
        public GameplaySharedQuestSnapshot SharedQuest; // 共享任务

        public bool HasState => Revision > 0; // 是否有可用状态

        // 空状态。
        public static GameplaySnapshot Empty => new GameplaySnapshot
        {
            Revision = 0,
            LocalPlayerId = -1,
            Players = Array.Empty<GameplayPlayerSnapshot>(),
            ResourceNodes = Array.Empty<GameplayResourceNodeSnapshot>(),
            Buildings = Array.Empty<GameplayBuildingSnapshot>(),
            Enemies = Array.Empty<GameplayEnemySnapshot>()
        };

        // 按本机编号查找自己的角色状态。
        // player 为玩家对象。
        public bool TryGetLocalPlayer(out GameplayPlayerSnapshot player)
        {
            // 依据本机玩家标识查找，不依赖数组顺序。
            foreach (var candidate in Players ?? Array.Empty<GameplayPlayerSnapshot>())
            {
                if (candidate.PlayerId != LocalPlayerId)
                    continue;
                player = candidate;
                return true;
            }
            player = default;
            return false;
        }
    }

    // 通知界面有新世界状态可用。
    public readonly struct GameplaySnapshotChanged
    {
        // 封装更新后的世界视图。
        // snapshot 为状态快照。
        public GameplaySnapshotChanged(GameplaySnapshot snapshot)
        {
            Snapshot = snapshot;
        }

        public GameplaySnapshot Snapshot { get; } // 状态快照
    }

    // 通知背包内容发生变化。
    public readonly struct GameplayInventoryChanged
    {
        // 记录本次变化对应的库存。
        // items 为条目集合。
        public GameplayInventoryChanged(GameplayInventoryItemSnapshot[] items) { Items = items; }
        public GameplayInventoryItemSnapshot[] Items { get; } // 条目集合
    }

    // 通知共同目标的进度变化。
    public readonly struct GameplaySharedQuestChanged
    {
        // 保存共享任务当前状态。
        // quest 为任务。
        public GameplaySharedQuestChanged(GameplaySharedQuestSnapshot quest) { Quest = quest; }
        public GameplaySharedQuestSnapshot Quest { get; } // 任务
    }

    // 通知发起者命令已经结束。
    public readonly struct GameplayCommandCompleted
    {
        // 携带可追踪的操作结果。
        // result 为处理结果。
        public GameplayCommandCompleted(GameplayCommandResult result) { Result = result; }
        public GameplayCommandResult Result { get; } // 处理结果
    }

    // 统一约定玩法使用的物品标识。
    public static class GameplayItemIds
    {
        public const string Wood = "wood"; // 木材
        public const string Stone = "stone"; // 石料
        public const string Coin = "coin"; // 金币
        public const string Axe = "axe"; // 斧头
    }

    // 定义服务端能够识别的建筑类别。
    public static class GameplayBuildingTypes
    {
        public const string Firepit = "firepit"; // 火坑
        public const string WallWood = "wall_wood"; // 木墙
    }

    // 为可预期的玩法失败提供稳定标识。
    public static class GameplayErrorCodes
    {
        public const string NotConnected = "GAMEPLAY_NOT_CONNECTED"; // 尚未连接
        public const string NotInGame = "GAMEPLAY_NOT_IN_GAME"; // 尚未进入对局
        public const string RequestTimeout = "GAMEPLAY_REQUEST_TIMEOUT"; // 请求超时
        public const string InvalidRequest = "GAMEPLAY_INVALID_REQUEST"; // 请求不合法
        public const string DuplicateRequest = "GAMEPLAY_DUPLICATE_REQUEST"; // 请求重复
        public const string RateLimited = "GAMEPLAY_RATE_LIMITED"; // 操作过于频繁
        public const string NotFound = "GAMEPLAY_TARGET_NOT_FOUND"; // 目标不存在
        public const string OutOfRange = "GAMEPLAY_OUT_OF_RANGE"; // 超出范围
        public const string Depleted = "GAMEPLAY_RESOURCE_DEPLETED"; // 资源已耗尽
        public const string InsufficientItems = "GAMEPLAY_INSUFFICIENT_ITEMS"; // 材料不足
        public const string InvalidQuantity = "GAMEPLAY_INVALID_QUANTITY"; // 数量无效
        public const string InvalidPlacement = "GAMEPLAY_INVALID_PLACEMENT"; // 放置位置无效
        public const string EnemyDefeated = "GAMEPLAY_ENEMY_DEFEATED"; // 敌人已被击败
        public const string QuestIncomplete = "GAMEPLAY_QUEST_INCOMPLETE"; // 任务尚未完成
        public const string RewardClaimed = "GAMEPLAY_REWARD_CLAIMED"; // 是否已经领奖
        public const string ProtocolMismatch = "GAMEPLAY_PROTOCOL_MISMATCH"; // 协议不一致
    }

    // 将协作操作与底层联网实现隔离。
    public interface ICoopGameplayService
    {
        GameplaySnapshot Current { get; } // 当前玩法快照
        // 重新请求当前视图。
        // completed 为接收处理结果的回调。
        IEnumerator Refresh(Action<FrameworkResult<GameplaySnapshot>> completed);
        // 从采集点请求物资。
        // resourceNodeId（资源点编号）、completed（接收处理结果的回调）。
        IEnumerator Collect(string resourceNodeId, Action<FrameworkResult<GameplaySnapshot>> completed);
        // 按配方请求制作斧头。
        // completed 为接收处理结果的回调。
        IEnumerator CraftAxe(Action<FrameworkResult<GameplaySnapshot>> completed);
        // 交付指定数量的共享物资。
        // itemId（物品标识）、quantity（物资数量）、completed（接收处理结果的回调）。
        IEnumerator Contribute(string itemId, int quantity, Action<FrameworkResult<GameplaySnapshot>> completed);
        // 请求在候选位置按指定朝向建造。
        // buildingType（建筑类别）、requestedPosition（候选世界坐标）、yaw（绕竖轴的角度（度））。
        // completed（接收处理结果的回调）。
        IEnumerator Build(string buildingType, Vector3 requestedPosition, float yaw,
            Action<FrameworkResult<GameplaySnapshot>> completed);
        // 请求攻击指定敌人。
        // enemyId（敌人编号）、completed（接收处理结果的回调）。
        IEnumerator Attack(string enemyId, Action<FrameworkResult<GameplaySnapshot>> completed);
        // 请求领取本人奖励。
        // completed 为接收处理结果的回调。
        IEnumerator ClaimQuestReward(Action<FrameworkResult<GameplaySnapshot>> completed);
    }
}
