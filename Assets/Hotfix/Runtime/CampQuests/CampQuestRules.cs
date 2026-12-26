using System;
using System.Collections.Generic;
using System.Linq;
using Haven.Framework.CampQuests;

namespace Haven.Hotfix.CampQuests
{
    // 界定本地目录中哪些委托可以展示和结算。
    public static class CampQuestRules
    {
        // 检查目录完整性和标识唯一性。
        // catalog 为委托目录。
        public static void ValidateCatalog(CampQuestCatalog catalog)
        {
            if (catalog == null || catalog.version != 1 || catalog.quests == null || catalog.quests.Length == 0)
                throw new ArgumentException("营地任务目录为空或版本不兼容。");
            var ids = new HashSet<string>(StringComparer.Ordinal); // 标识集合
            // 每个标识只能对应一条有效定义。
            foreach (var quest in catalog.quests)
            {
                // 无效条目与重复标识都会破坏建议到物资定义的一一对应关系。
                if (!ValidDefinition(quest) || !ids.Add(quest.id))
                    throw new ArgumentException("营地任务目录含无效或重复的配置 ID。");
            }
        }

        // 核对单条定义中的物品、数量与奖励。
        // quest 为委托定义。
        public static bool ValidDefinition(CampQuestDefinition quest)
        {
            return quest != null && !string.IsNullOrWhiteSpace(quest.id) &&
                !string.IsNullOrWhiteSpace(quest.title) && !string.IsNullOrWhiteSpace(quest.fallbackDialogue) &&
                (quest.itemId == "wood" || quest.itemId == "rock") && quest.rewardId == "bread" &&
                quest.quantity == (quest.itemId == "wood" ? (quest.large ? 5 : 3) : (quest.large ? 4 : 2)) &&
                quest.rewardQuantity == (quest.large ? 2 : 1) &&
                new[] { "night_fire", "no_fire", "few_walls", "always" }.Contains(quest.condition);
        }

        // 按世界条件、当日记录及偏好筛选可用委托。
        // catalog（委托目录）、world（世界状态）、completed（接收处理结果的回调）、preference（玩家偏好）。
        public static CampQuestDefinition[] Candidates(CampQuestCatalog catalog, CampQuestWorldState world,
            IEnumerable<string> completed, string preference)
        {
            var done = new HashSet<string>(completed ?? Array.Empty<string>(), StringComparer.Ordinal);
            return catalog.quests.Where(q => !done.Contains(q.itemId) &&
                    (preference != "easy" || !q.large) && Eligible(q, world))
                .OrderByDescending(q => preference == "more" && q.large)
                .ThenByDescending(q => q.priority)
                .ThenBy(q => q.large)
                .ThenBy(q => q.id, StringComparer.Ordinal).ToArray();
        }

        // 判断当前环境能否满足这条委托的前提。
        // quest（委托定义）、world（世界状态）。
        public static bool Eligible(CampQuestDefinition quest, CampQuestWorldState world)
        {
            // 按目录声明的环境条件判断当前委托是否可用。
            switch (quest.condition)
            {
                case "night_fire": return world.hasFirepit && (world.hour >= 16f || world.hour < 6f);
                case "no_fire": return !world.hasFirepit;
                case "few_walls": return world.wallCount < 2;
                case "always": return true;
                default: return false;
            }
        }

        // 核对建议是否来自候选集合并符合文本约束。
        // proposal（候选建议）、request（请求数据）。
        public static bool ValidProposal(CampQuestProposal proposal, CampQuestRequest request)
        {
            return proposal != null && proposal.requestId == request.requestId &&
                request.candidates.Any(q => q.id == proposal.candidateId) &&
                !string.IsNullOrWhiteSpace(proposal.dialogue) && proposal.dialogue.Length <= 200 &&
                !proposal.dialogue.Contains("<") && !proposal.dialogue.Contains(">") &&
                (proposal.source == "deepseek" || proposal.source == "local-fallback");
        }
    }
}
