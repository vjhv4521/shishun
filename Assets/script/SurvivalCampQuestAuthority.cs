using System;
using System.Linq;
using Haven.Framework.Bootstrap;
using Haven.Framework.CampQuests;
using Haven.Framework.Services;
using Haven.Camp;
using SurvivalEngine;
using UnityEngine;

namespace Haven.Gameplay
{
    // The client's quest JSON is a proposal, never an authoritative save or reward instruction.
    // 将客户端委托数据作为申请，在服务端依据本地目录重新判定。
    internal static class SurvivalCampQuestAuthority
    {
        // 检查管事距离、存档转换及物资规则，拒绝客户端自定奖励。
        // player（玩家对象）、command（生存操作意图）、errorCode（错误码）、message（消息内容）。
        public static bool Execute(PlayerCharacter player, SurvivalCommand command,
            out string errorCode, out string message)
        {
            errorCode = GameplayErrorCodes.InvalidRequest;
            message = "营地委托请求无效。";
            var steward = UnityEngine.Object.FindAnyObjectByType<CampQuestSteward>(); // 营地管事
            if (!steward || !player || player.IsDead() ||
                Vector3.Distance(player.transform.position, steward.transform.position) > 3f)
            {
                errorCode = GameplayErrorCodes.OutOfRange;
                message = "请走到管事身边再操作委托。";
                return false;
            }

            var context = GameBootstrap.Instance?.Context;
            if (context == null || !context.Services.TryResolve<CampQuestConfiguration>(out var configuration) ||
                string.IsNullOrWhiteSpace(configuration.CatalogJson))
            {
                errorCode = GameplayErrorCodes.NotInGame;
                message = "营地委托配置尚未准备好。";
                return false;
            }

            var catalog = JsonUtility.FromJson<CampQuestCatalog>(configuration.CatalogJson); // 委托目录
            if (catalog?.quests == null || catalog.version != 1)
                return false;
            var data = PlayerData.Get(); // 当前世界进度
            if (data == null)
                return false;

            data.unique_strings.TryGetValue(CampQuestWorldBridge.SaveKey, out var previousJson);
            CampQuestSave previous;
            try
            {
                previous = string.IsNullOrWhiteSpace(previousJson)
                    ? new CampQuestSave() : Read(previousJson);
            }
            // 原有存档不可解析时拒绝本次操作。
            catch (Exception)
            {
                errorCode = GameplayErrorCodes.InvalidRequest;
                message = "营地委托状态损坏，未扣除物资。";
                return false;
            }
            if (previous == null || previous.version != 1 || previous.completedItems == null ||
                previous.completedItems.Distinct().Count() != previous.completedItems.Length ||
                previous.completedItems.Any(item => item != "wood" && item != "rock") ||
                (previous.active != null && !IsCanonical(previous.active.definition, catalog)) ||
                (previous.offer != null && !IsCanonical(previous.offer.definition, catalog)))
                return false;
            // 按游戏日更新完成记录，防止沿用昨天的交付限制。
            if (previous.completionDay != data.day)
            {
                previous.completionDay = data.day;
                previous.completedItems = Array.Empty<string>();
            }

            // 保存路线只允许规定的状态转换，客户端不能借此改变回报。
            if (command.ActionId == "save")
            {
                if (string.IsNullOrWhiteSpace(command.TargetUid) || command.TargetUid.Length > 8192)
                    return false;
                CampQuestSave proposed; // 建议状态
                try { proposed = Read(command.TargetUid); }
                // 拒绝无法解析的客户端建议。
                catch (Exception) { return false; }
                if (!ValidSaveTransition(previous, proposed, catalog, data, steward.transform))
                    return false;
                data.unique_strings[CampQuestWorldBridge.SaveKey] = JsonUtility.ToJson(proposed);
                errorCode = string.Empty;
                message = "营地委托已由房主确认。";
                return true;
            }

            if (command.ActionId != "deliver" || previous.active?.definition == null)
                return false;
            var definition = previous.active.definition; // 委托定义
            // 对已完成的物资和不合规则的委托直接拒绝。
            if (previous.completedItems.Contains(definition.itemId) ||
                command.DataId != definition.itemId || command.Quantity != definition.quantity ||
                command.SourceSlot != definition.rewardQuantity || command.TargetSlot != 1 ||
                !IsCanonical(definition, catalog))
                return false;

            var inventory = player.Inventory; // 物品容器
            if (!inventory)
                return false;
            var main = inventory.InventoryData; // 主背包
            var bag = inventory.BagData; // 随身袋
            var mainCopy = CampQuestWorldBridge.Copy(main); // 主背包副本
            var bagCopy = bag == null ? null : CampQuestWorldBridge.Copy(bag); // 随身袋副本
            var planned = CampQuestWorldBridge.PlanExchange(mainCopy, bagCopy, definition); // 试算结果
            // 库存试算通过后才将新状态写回角色。
            if (!planned.Succeeded)
            {
                errorCode = GameplayErrorCodes.InsufficientItems;
                message = planned.Error.Message;
                return false;
            }

            // All validation is complete. The room's temporary data and inventory change together on the host.
            // 所有检查通过后才写完成记录、更新库存并清空活动委托。
            previous.completedItems = previous.completedItems.Concat(new[] { definition.itemId }).ToArray();
            previous.lastCompletedQuestId = previous.active.questId;
            previous.active = null;
            previous.hasActive = false;
            previous.offer = null;
            previous.hasOffer = false;
            if (definition.itemId == "wood") previous.contributedWood += definition.quantity;
            else previous.contributedRock += definition.quantity;
            main.items = mainCopy.items;
            if (bag != null) bag.items = bagCopy.items;
            data.unique_strings[CampQuestWorldBridge.SaveKey] = JsonUtility.ToJson(previous);
            errorCode = string.Empty;
            message = $"委托完成，获得面包 ×{definition.rewardQuantity}。";
            return true;
        }

        // 从已有数据恢复服务器认可的进度。
        // json 为序列化文本。
        private static CampQuestSave Read(string json)
        {
            var save = JsonUtility.FromJson<CampQuestSave>(json);
            if (save != null)
            {
                if (!save.hasOffer) save.offer = null;
                if (!save.hasActive) save.active = null;
            }
            return save;
        }

        // 限制前后状态之间允许发生的变化。
        // old（原有状态）、next（下一状态）、catalog（委托目录）、data（当前世界进度）、steward（营地管事）。
        private static bool ValidSaveTransition(CampQuestSave old, CampQuestSave next,
            CampQuestCatalog catalog, PlayerData data, Transform steward)
        {
            // 提议不能改变贡献数量、已完成物资或最后结算编号。
            if (next == null || next.version != 1 || next.completionDay != data.day ||
                next.completedItems == null || old.completedItems == null ||
                !next.completedItems.SequenceEqual(old.completedItems) ||
                next.contributedWood != old.contributedWood || next.contributedRock != old.contributedRock ||
                next.lastCompletedQuestId != old.lastCompletedQuestId)
                return false;

            // 无活动任务时只接受目录认可的新建议。
            if (old.active == null && old.offer == null && next.active == null && next.offer != null)
            {
                var offered = next.offer; // 已提供建议
                return offered.offeredDay == data.day &&
                    !string.IsNullOrWhiteSpace(offered.questId) && offered.questId.Length <= 64 &&
                    !next.completedItems.Contains(offered.definition?.itemId) &&
                    ValidPresentation(offered) && IsCanonical(offered.definition, catalog) &&
                    IsEligible(offered.definition, data, steward);
            }
            // 接取只能沿用之前的完整建议，且环境条件仍须满足。
            if (old.offer != null && old.active == null && next.offer == null && next.active != null)
                return JsonUtility.ToJson(old.offer) == JsonUtility.ToJson(next.active) &&
                    IsEligible(old.offer.definition, data, steward);
            // 清空建议或放弃委托不触发物资交换。
            if ((old.offer != null || old.active != null) && next.offer == null && next.active == null)
                return true; // Dismiss an offer or abandon an active task; no material is exchanged.
            return false;
        }

        // 校验客户端提供的展示信息。
        // record 为委托记录。
        private static bool ValidPresentation(CampQuestRecord record)
        {
            return !string.IsNullOrWhiteSpace(record.dialogue) && record.dialogue.Length <= 200 &&
                !record.dialogue.Contains("<") && !record.dialogue.Contains(">") &&
                (record.source == "deepseek" || record.source == "local-fallback");
        }

        // 核对委托与正式定义的一致性。
        // submitted（提交内容）、catalog（委托目录）。
        private static bool IsCanonical(CampQuestDefinition submitted, CampQuestCatalog catalog)
        {
            if (submitted == null || string.IsNullOrWhiteSpace(submitted.id))
                return false;
            var known = catalog.quests.FirstOrDefault(item => item.id == submitted.id); // 已知项
            return known != null && known.itemId == submitted.itemId && known.quantity == submitted.quantity &&
                known.rewardId == submitted.rewardId && known.rewardQuantity == submitted.rewardQuantity &&
                known.condition == submitted.condition && known.large == submitted.large;
        }

        // 结合当前世界条件判断该项能否接取。
        // definition（委托定义）、data（当前世界进度）、steward（营地管事）。
        private static bool IsEligible(CampQuestDefinition definition, PlayerData data, Transform steward)
        {
            var hasFirepit = false; // 是否已有火坑
            var walls = 0; // 墙体
            // 依据当前地图实物重新统计营地设施。
            foreach (var construction in Construction.GetAll())
            {
                if (!construction || !construction.data || !construction.IsBuilt() ||
                    Vector3.SqrMagnitude(construction.transform.position - steward.position) > 625f)
                    continue;
                if (construction.data.id == "firepit") hasFirepit = true;
                if (construction.data.id == "wall_wood") walls++;
            }
            // 按服务器目录声明的条件核对候选资格。
            switch (definition.condition)
            {
                case "night_fire": return hasFirepit && (data.day_time >= 16f || data.day_time < 6f);
                case "no_fire": return !hasFirepit;
                case "few_walls": return walls < 2;
                case "always": return true;
                default: return false;
            }
        }
    }
}
