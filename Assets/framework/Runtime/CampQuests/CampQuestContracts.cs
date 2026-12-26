using System;
using System.Collections;
using Haven.Framework.Core;

namespace Haven.Framework.CampQuests
{
    // 定义目录允许的物资、用量和回报。
    [Serializable]
    public sealed class CampQuestDefinition
    {
        public string id; // 唯一标识
        public string title; // 标题
        public string itemId; // 物品标识
        public int quantity; // 物品数量
        public string rewardId; // 奖励标识
        public int rewardQuantity; // 奖励数量
        public string condition; // 生效条件
        public int priority; // 优先级
        public bool large; // 是否为大额委托
        public string fallbackDialogue; // 离线对白
    }

    // 提供可用于生成委托的本地定义集合。
    [Serializable]
    public sealed class CampQuestCatalog
    {
        public int version; // 数据版本
        public CampQuestDefinition[] quests; // 委托集合
    }

    // 描述生成和交互时玩家所处的环境。
    [Serializable]
    public sealed class CampQuestWorldState
    {
        public string sessionId; // 会话标识
        public int day; // 游戏日
        public float hour; // 当前小时
        public bool hasFirepit; // 是否已有火坑
        public int wallCount; // 墙体数量
        public int wood; // 木材
        public int rock; // 石料
        public int bread; // 面包
        public float distance; // 交互距离
        public bool alive; // 角色是否存活
    }

    // 携带世界条件及可选条目，限定生成范围。
    [Serializable]
    public sealed class CampQuestRequest
    {
        public string requestId; // 请求标识
        public int catalogVersion; // 目录版本
        public string preference; // 玩家偏好
        public string playerMessage; // 玩家发言
        public CampQuestWorldState context; // 生成时的环境信息
        public string[] completedItems; // 已完成物品
        public CampQuestDefinition[] candidates; // 可用候选集合
    }

    // 生成器返回的候选标识与展示文案。
    [Serializable]
    public sealed class CampQuestProposal
    {
        public string requestId; // 请求标识
        public string candidateId; // 入选条目标识
        public string dialogue; // 管事对白
        public string source; // 生成结果来源
    }

    // 记录一次委托从接取到结算所需的信息。
    [Serializable]
    public sealed class CampQuestRecord
    {
        public string questId; // 委托编号
        public int offeredDay; // 建议生成日
        public CampQuestDefinition definition; // 委托定义
        public string dialogue; // 管事对白
        public string source; // 生成结果来源
    }

    // 保存活动委托、当日进度与已完成项。
    [Serializable]
    public sealed class CampQuestSave
    {
        public int version = 1; // 数据版本
        public int completionDay; // 完成记录所属日
        public string[] completedItems = Array.Empty<string>(); // 已完成物品
        public int contributedWood; // 已贡献木材
        public int contributedRock; // 已贡献石料
        // JsonUtility materializes inline null classes; explicit presence bits preserve empty slots.
        public bool hasOffer; // 是否已有建议
        public bool hasActive; // 是否已有进行中委托
        public CampQuestRecord offer; // 待接取的建议
        public CampQuestRecord active; // 已接取的委托
        public string lastCompletedQuestId; // 最近完成的委托编号
    }

    // 向界面提供可展示的委托状态。
    public sealed class CampQuestView
    {
        public CampQuestRecord Offer { get; set; } // 待接取的建议
        public CampQuestRecord Active { get; set; } // 已接取的委托
        public CampQuestWorldState World { get; set; } // 世界状态
        public bool Busy { get; set; } // 是否正在处理请求
        public string Error { get; set; } // 失败原因
        public int CompletedToday { get; set; } // 今日完成数
        public int ContributedWood { get; set; } // 已贡献木材
        public int ContributedRock { get; set; } // 已贡献石料
        // 已持有的任务物资数。
        public int Held => Active == null || World == null ? 0 :
            Active.definition.itemId == "wood" ? World.wood : World.rock;
    }

    // 集中提供服务接入和交互参数。
    public sealed class CampQuestConfiguration
    {
        public string CatalogJson { get; set; } // 目录原始文本
    }

    // 隔离委托规则与原生世界数据读写。
    public interface ICampQuestWorldBridge
    {
        bool IsReady { get; } // 是否就绪
        // 采集当前交互场景。
        CampQuestWorldState Capture();
        // 读取持久化委托进度。
        string ReadSave();
        // The bridge commits inventory and quest state to the SAME world save, or restores both.
        // 将进度变化与物资交换一起提交。
        // sessionId（会话标识）、saveJson（委托存档文本）、exchange（物资交换）。
        FrameworkResult Commit(string sessionId, string saveJson, CampQuestDefinition exchange = null);
    }

    // 约定委托文本的异步生成方式。
    public interface ICampQuestGenerator : IDisposable
    {
        // 按给定候选请求建议。
        // request（请求数据）、completed（接收处理结果的回调）。
        IEnumerator Generate(CampQuestRequest request, Action<FrameworkResult<CampQuestProposal>> completed);
        // 终止未完成的生成。
        void Cancel();
    }

    // 向界面提供完整的委托生命周期。
    public interface ICampQuestService : IDisposable
    {
        // 读取界面所需的状态。
        CampQuestView GetView();
        // 请求新的委托建议。
        // preference（玩家偏好）、message（消息内容）、completed（接收处理结果的回调）。
        IEnumerator Propose(string preference, string message, Action<FrameworkResult> completed);
        // 将建议转成活动委托。
        FrameworkResult Accept();
        // 请求扣除物资并发放回报。
        FrameworkResult Deliver();
        // 取消当前委托。
        FrameworkResult Abandon();
    }

    // 一轮对话的发言方与文本。
    [Serializable]
    public sealed class CampNpcChatTurn
    {
        public string role; // 会话角色
        public string text; // 文本内容
    }

    // 携带当前问题及允许传递的上下文。
    [Serializable]
    public sealed class CampNpcChatRequest
    {
        public string requestId; // 请求标识
        public string playerMessage; // 玩家发言
        public CampQuestWorldState context; // 生成时的环境信息
        public string activeQuestId; // 当前委托编号
        public int activeHeld; // 已有任务物资数
        public int completedToday; // 今日完成数
        public CampNpcChatTurn[] history; // 对话历史
    }

    // 返回管事答复和来源。
    [Serializable]
    public sealed class CampNpcChatResponse
    {
        public string requestId; // 请求标识
        public string reply; // 管事答复
        public string source; // 生成结果来源
    }

    // 约定聊天生成与取消能力。
    public interface ICampNpcChatGenerator : IDisposable
    {
        // 请求管事根据当前状态答复。
        // request（请求数据）、completed（接收处理结果的回调）。
        IEnumerator Generate(CampNpcChatRequest request, Action<FrameworkResult<CampNpcChatResponse>> completed);
        // 撤销在途对话。
        void Cancel();
    }

    // 为界面维护当前存档的交谈历史。
    public interface ICampNpcChatService : IDisposable
    {
        bool Busy { get; } // 是否正在处理请求
        // 读取当前会话消息。
        CampNpcChatTurn[] GetHistory();
        // 发送玩家问题并等待答复。
        // message（消息内容）、completed（接收处理结果的回调）。
        IEnumerator Send(string message, Action<FrameworkResult<CampNpcChatResponse>> completed);
        // 清空当前对话。
        void Clear();
    }

    // 标记委托视图发生变化。
    public readonly struct CampQuestChanged
    {
        // 封装刷新所需的变化信息。
        // message 为消息内容。
        public CampQuestChanged(string message) { Message = message; }
        public string Message { get; } // 消息内容
    }
}
