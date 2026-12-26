using FishNet.Broadcast;
using Haven.Framework.Services;
using UnityEngine;

namespace Haven.Networking
{
    // 定义服务端可识别的玩法请求种类。
    internal enum GameplayCommand : byte
    {
        Refresh, // 刷新视图
        Collect, // 采集操作
        Build, // 建造操作
        Attack, // 攻击操作
        ClaimQuestReward, // 领取任务奖励
        CraftAxe, // 制作斧头
        Contribute // 贡献物资
    }

    // 传输操作意图与请求标识。
    internal struct GameplayCommandBroadcast : IBroadcast
    {
        public string RequestId; // 请求标识
        public int ProtocolVersion; // 协议版本
        public GameplayCommand Command; // 操作命令
        public string TargetId; // 目标标识
        public Vector3 RequestedPosition; // 候选世界坐标
        public float Yaw; // 绕竖轴的角度（度）
        public int Quantity; // 物品数量
    }

    // 传输单项库存及数量。
    internal struct GameplayInventoryItemWire
    {
        public string ItemId; // 物品标识
        public int Quantity; // 物品数量
    }

    // 传输玩家任务进度。
    internal struct GameplayQuestWire
    {
        public string QuestId; // 委托编号
        public int CollectedWood; // 已采木材
        public int RequiredWood; // 木材需求量
        public int BuiltCampfires; // 已建篝火数
        public int RequiredCampfires; // 篝火目标数
        public int DefeatedEnemies; // 已击败敌人数
        public int RequiredEnemies; // 敌人目标数
        public bool RewardClaimed; // 是否已经领奖
    }

    // 传输角色公开状态与允许下发的数据。
    internal struct GameplayPlayerWire
    {
        public int PlayerId; // 玩家编号
        public Vector3 Position; // 三维世界坐标
        public GameplayInventoryItemWire[] Inventory; // 物品容器
        public GameplayQuestWire Quest; // 任务
    }

    // 传输采集点余量及恢复时间。
    internal struct GameplayResourceNodeWire
    {
        public string NodeId; // 采集点编号
        public string ItemId; // 物品标识
        public Vector3 Position; // 三维世界坐标
        public int Remaining; // 剩余量
        public int Capacity; // 容量上限
        public float RespawnRemainingSeconds; // 恢复倒计时（秒）
    }

    // 传输已放置建筑的空间信息。
    internal struct GameplayBuildingWire
    {
        public string BuildingId; // 建筑编号
        public string BuildingType; // 建筑类别
        public int OwnerPlayerId; // 所属玩家编号
        public Vector3 Position; // 三维世界坐标
        public float Yaw; // 绕竖轴的角度（度）
    }

    // 传输敌人当前状态。
    internal struct GameplayEnemyWire
    {
        public string EnemyId; // 敌人编号
        public Vector3 Position; // 三维世界坐标
        public int Health; // 当前生命值
        public int MaximumHealth; // 生命值上限
        public int TargetPlayerId; // 目标玩家编号
        public bool IsAlive; // 是否存活
        public float RespawnRemainingSeconds; // 恢复倒计时（秒）
    }

    // 汇集本轮可见的世界和玩家信息。
    internal struct GameplaySnapshotWire
    {
        public long Revision; // 状态修订号
        public int LocalPlayerId; // 本机玩家编号
        public GameplayPlayerWire[] Players; // 玩家集合
        public GameplayResourceNodeWire[] ResourceNodes; // 采集点集合
        public GameplayBuildingWire[] Buildings; // 建筑集合
        public GameplayEnemyWire[] Enemies; // 敌人集合
        public GameplaySharedQuestWire SharedQuest; // 共享任务
    }

    // 传输共同任务需求及本人的领取状态。
    internal struct GameplaySharedQuestWire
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
    }

    // 给发起者返回请求结果。
    internal struct GameplayResponseBroadcast : IBroadcast
    {
        public string RequestId; // 请求标识
        public bool Succeeded; // 是否执行成功
        public string ErrorCode; // 错误码
        public string ErrorMessage; // 错误说明
        public bool Retryable; // 是否允许重试
        public GameplaySnapshotWire Snapshot; // 状态快照
    }

    // 主动推送当前世界视图。
    internal struct GameplaySnapshotBroadcast : IBroadcast
    {
        public GameplaySnapshotWire Snapshot; // 状态快照
    }
}
