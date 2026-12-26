using System;
using System.Collections;
using Haven.Framework.Core;
using UnityEngine;

namespace Haven.Framework.Services
{
    // 区分移动、交互、库存及委托等操作意图。
    public enum SurvivalCommandType : byte
    {
        None = 0, // 未选择
        MoveTo = 1, // 移到目标位置
        Interact = 2, // 与目标交互
        Attack = 3, // 攻击操作
        InventoryMove = 4, // 移动物品
        InventoryAction = 5, // 使用物品
        Craft = 6, // 制作物品
        Build = 7, // 建造操作
        QuestAction = 8 // 操作委托
    }

    // 标识物品所在的容器类别。
    public enum SurvivalInventoryKind : byte
    {
        None = 0, // 未选择
        Inventory = 1, // 物品容器
        Equipment = 2, // 装备栏
        Bag = 3 // 随身袋
    }

    // 携带权威端重现玩家意图所需的最小操作数据。
    [Serializable]
    public struct SurvivalCommand
    {
        public string RequestId; // 请求标识
        public SurvivalCommandType Type; // 生存命令类别
        public string TargetUid; // 目标对象唯一标识
        public string DataId; // 物品或配方标识
        public string ActionId; // 动作标识
        public SurvivalInventoryKind SourceInventory; // 来源容器类别
        public SurvivalInventoryKind TargetInventory; // 目标容器类别
        public int SourceSlot; // 来源格
        public int TargetSlot; // 目标格
        public int Quantity; // 物品数量
        public Vector3 Position; // 世界空间位置向量
        public Quaternion Rotation; // 空间旋转

        // 初始化命令类别和本次操作标识。
        // type 为生存命令类别。
        public static SurvivalCommand Create(SurvivalCommandType type)
        {
            return new SurvivalCommand
            {
                RequestId = Guid.NewGuid().ToString("N"),
                Type = type,
                SourceSlot = -1,
                TargetSlot = -1,
                Rotation = Quaternion.identity
            };
        }
    }

    // 保留容器、槽位和堆叠物品之间的对应关系。
    [Serializable]
    public struct SurvivalInventorySlotSnapshot
    {
        public SurvivalInventoryKind Inventory; // 物品容器
        public int Slot; // 槽位索引
        public string ItemId; // 物品标识
        public int Quantity; // 物品数量
        public float Durability; // 耐久度
        public string ItemUid; // 物品实例编号
    }

    // 记录角色一项可同步的属性。
    [Serializable]
    public struct SurvivalAttributeSnapshot
    {
        public int Type; // 属性类别
        public float Value; // 属性值
    }

    // 只包含可向观察者公开的角色表现。
    [Serializable]
    public struct SurvivalPublicPlayerSnapshot
    {
        public int PlayerId; // 玩家编号
        public Vector3 Position; // 世界空间位置向量
        public Quaternion Rotation; // 空间旋转
        public bool IsMoving; // 是否正在移动
        public bool IsBusy; // 是否正忙
        public bool IsDead; // 是否死亡
        public float Health; // 当前生命值
        public string EquippedItemId; // 当前装备标识
    }

    // 传输字符串键对应的整数。
    [Serializable]
    public struct SurvivalStringIntSnapshot
    {
        public string Key; // 查找键
        public int Value; // 键对应的状态值
    }

    // 传输字符串键对应的浮点数。
    [Serializable]
    public struct SurvivalStringFloatSnapshot
    {
        public string Key; // 查找键
        public float Value; // 键对应的状态值
    }

    // 传输字符串形式的世界记录。
    [Serializable]
    public struct SurvivalStringSnapshot
    {
        public string Key; // 查找键
        public string Value; // 键对应的状态值
    }

    // 记录地面物品标识、数量及位置。
    [Serializable]
    public struct SurvivalDroppedItemSnapshot
    {
        public string Uid; // 对象唯一标识
        public string ItemId; // 物品标识
        public string Scene; // 场景
        public Vector3 Position; // 世界空间位置向量
        public int Quantity; // 物品数量
        public float Durability; // 耐久度
    }

    // 记录建造物恢复所需的类型与姿态。
    [Serializable]
    public struct SurvivalConstructionSnapshot
    {
        public string Uid; // 对象唯一标识
        public string DataId; // 物品或配方标识
        public string Scene; // 场景
        public Vector3 Position; // 世界空间位置向量
        public Quaternion Rotation; // 空间旋转
        public float Durability; // 耐久度
    }

    // 记录地图中原有对象的同步状态。
    [Serializable]
    public struct SurvivalSceneObjectSnapshot
    {
        public string Uid; // 对象唯一标识
        public string Scene; // 场景
        public Vector3 Position; // 世界空间位置向量
        public Quaternion Rotation; // 空间旋转
    }

    // 组合共享世界状态与接收者私有进度。
    [Serializable]
    public struct SurvivalSnapshot
    {
        public int SchemaVersion; // 数据结构版本
        public long Revision; // 状态修订号
        public int LocalPlayerId; // 本机玩家编号
        public int Day; // 游戏日
        public float DayTime; // 日内时间
        public int Gold; // 金币数量
        public SurvivalInventorySlotSnapshot[] PrivateInventory; // 私人库存
        public SurvivalAttributeSnapshot[] PrivateAttributes; // 私人属性
        public SurvivalPublicPlayerSnapshot[] Players; // 玩家集合
        public string[] RemovedObjectUids; // 已移除对象编号
        public string[] HiddenObjectUids; // 已隐藏对象编号
        public SurvivalStringIntSnapshot[] WorldInts; // 世界整数记录
        public SurvivalStringFloatSnapshot[] WorldFloats; // 世界浮点记录
        public SurvivalStringSnapshot[] WorldStrings; // 世界文本记录
        public SurvivalDroppedItemSnapshot[] DroppedItems; // 掉落物集合
        public SurvivalConstructionSnapshot[] Constructions; // 建造物集合
        public SurvivalSceneObjectSnapshot[] SceneObjects; // 场景对象集合

        public bool HasState => SchemaVersion > 0 && Revision > 0; // 是否有可用状态

        // 空状态。
        public static SurvivalSnapshot Empty => new SurvivalSnapshot
        {
            SchemaVersion = 1,
            LocalPlayerId = -1,
            PrivateInventory = Array.Empty<SurvivalInventorySlotSnapshot>(),
            PrivateAttributes = Array.Empty<SurvivalAttributeSnapshot>(),
            Players = Array.Empty<SurvivalPublicPlayerSnapshot>(),
            RemovedObjectUids = Array.Empty<string>(),
            HiddenObjectUids = Array.Empty<string>(),
            WorldInts = Array.Empty<SurvivalStringIntSnapshot>(),
            WorldFloats = Array.Empty<SurvivalStringFloatSnapshot>(),
            WorldStrings = Array.Empty<SurvivalStringSnapshot>(),
            DroppedItems = Array.Empty<SurvivalDroppedItemSnapshot>(),
            Constructions = Array.Empty<SurvivalConstructionSnapshot>(),
            SceneObjects = Array.Empty<SurvivalSceneObjectSnapshot>()
        };
    }

    // 通知本机收到更新的生存状态。
    public readonly struct SurvivalSnapshotChanged
    {
        // 封装本次可使用的快照。
        // snapshot 为当前生存快照。
        public SurvivalSnapshotChanged(SurvivalSnapshot snapshot)
        {
            Snapshot = snapshot;
        }

        public SurvivalSnapshot Snapshot { get; } // 当前生存快照
    }

    // 通知生存命令完成。
    public readonly struct SurvivalCommandCompleted
    {
        // 封装服务端返回的处理结果。
        // requestId（请求标识）、succeeded（是否执行成功）、errorCode（错误码）、message（消息内容）。
        public SurvivalCommandCompleted(string requestId, bool succeeded, string errorCode, string message)
        {
            RequestId = requestId ?? string.Empty;
            Succeeded = succeeded;
            ErrorCode = errorCode ?? string.Empty;
            Message = message ?? string.Empty;
        }

        public string RequestId { get; } // 请求标识
        public bool Succeeded { get; } // 是否执行成功
        public string ErrorCode { get; } // 错误码
        public string Message { get; } // 消息内容
    }

    // 决定本地操作是否需要交给服务端。
    public interface ISurvivalCommandRouter
    {
        bool ShouldRouteCommands { get; } // 操作是否应经网络转发
        bool BlockLocalCommands { get; } // 是否拦截本机操作
        // 将角色操作发送到权威端。
        // command 为生存操作意图。
        bool Submit(SurvivalCommand command);
    }

    // 约定网络角色与游戏模拟组件的交接方式。
    public interface INetworkPlayerSimulation
    {
        bool IsReady { get; } // 是否就绪
        bool IsLocalOwner { get; } // 是否由本机控制
        int PlayerId { get; } // 玩家编号
        // 根据归属和权威身份启用相应能力。
        // isServer（是否服务端）、isOwner（是否为拥有者）、playerId（玩家编号）、router（命令路由）。
        void InitializeNetworkRole(bool isServer, bool isOwner, int playerId, ISurvivalCommandRouter router);
        // 采集世界坐标系中的输入方向。
        Vector3 CaptureWorldMovement();
        // 由服务端推进实际移动。
        // movement 为世界移动向量。
        void ApplyServerMovement(Vector3 movement);
        // 提取其他玩家可以观察的状态。
        SurvivalPublicPlayerSnapshot CapturePublicState();
        // 更新远端角色表现。
        // state 为当前状态。
        void ApplyPublicState(SurvivalPublicPlayerSnapshot state);
        // 在权威世界里执行请求。
        // command（生存操作意图）、errorCode（输出的错误码）、message（消息内容）。
        bool ExecuteServerCommand(SurvivalCommand command, out string errorCode, out string message);
        // 提取指定玩家有权读取的世界视图。
        // revision 为状态修订号。
        SurvivalSnapshot CaptureSnapshot(long revision);
        // 应用已接收的状态。
        // snapshot 为当前生存快照。
        void ApplySnapshot(SurvivalSnapshot snapshot);
        // 解除角色与本局的绑定。
        void ShutdownNetworkRole();
    }

    // 向业务层公开生存命令和最新快照。
    public interface ISurvivalSessionService
    {
        SurvivalSnapshot Current { get; } // 当前生存快照
        // 提交玩家意图。
        // command 为生存操作意图。
        bool Submit(SurvivalCommand command);
        // 重新请求权威状态。
        // completed 为接收处理结果的回调。
        IEnumerator Refresh(Action<FrameworkResult<SurvivalSnapshot>> completed);
        // 离房时移除会话缓存。
        void ClearSession();
    }
}
