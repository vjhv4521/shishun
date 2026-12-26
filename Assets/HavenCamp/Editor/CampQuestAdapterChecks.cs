using System;
using System.IO;
using Haven.Framework.CampQuests;
using SurvivalEngine;
using UnityEditor;
using UnityEngine;

namespace Haven.Camp.Editor
{
    // These checks live in the default Editor assembly so they exercise the real legacy inventory types.
    // 在编辑器中核对委托与原生背包的数据交换。
    public static class CampQuestAdapterChecks
    {
        // 构造背包边界场景，验证扣料、发奖和失败保护。
        [MenuItem("Haven/Camp Quests/3. Run Adapter Checks")]
        public static void Run()
        {
            ItemData.Load("Items");
            var quest = new CampQuestDefinition { itemId = "wood", quantity = 3, rewardId = "bread", rewardQuantity = 1 };
            var main = Inventory("main", 1, "wood", 1); // 主背包
            var bag = Inventory("bag", 1, "wood", 2); // 随身袋
            Check(CampQuestWorldBridge.PlanExchange(main, bag, quest).Succeeded, "cross-inventory deduction");
            Check(main.CountItem("wood") + bag.CountItem("wood") == 0 && main.CountItem("bread") + bag.CountItem("bread") == 1,
                "freed slot receives reward");

            // 将材料留在满格背包里，核对试算失败后原物资仍然存在。
            main = Inventory("main", 1, "wood", 5);
            var copy = CampQuestWorldBridge.Copy(main);
            Check(!CampQuestWorldBridge.PlanExchange(copy, null, quest).Succeeded, "full inventory rejected");
            Check(main.CountItem("wood") == 5 && main.CountItem("bread") == 0, "planning never mutates live inventory");

            // 让两份奖励分散到主包和随身袋，检查跨容器的剩余容量。
            main = Inventory("main", 2, "wood", 8);
            main.AddItemAt("bread", 1, ItemData.Get("bread").inventory_max - 1, 100, "bread-main");
            bag = Inventory("bag", 1, "bread", ItemData.Get("bread").inventory_max - 1);
            quest.quantity = 5;
            quest.rewardQuantity = 2;
            Check(CampQuestWorldBridge.PlanExchange(main, bag, quest).Succeeded &&
                main.CountItem("bread") == ItemData.Get("bread").inventory_max && bag.CountItem("bread") == ItemData.Get("bread").inventory_max,
                "split reward across carried inventories");

            var filename = "HavenCamp_AtomicCheck_" + Guid.NewGuid().ToString("N") + ".test";
            var path = Path.Combine(Application.persistentDataPath, filename);
            try
            {
                // 依次覆盖正常写入、文件被占用和解除占用后的替换。
                Check(SaveTool.TrySaveFile(filename, "before", out _), "first atomic save");
                using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    Check(!SaveTool.TrySaveFile(filename, "blocked", out _), "locked save reports failure");
                Check(SaveTool.LoadFile<string>(filename) == "before", "failed replacement preserves last good save");
                Check(SaveTool.TrySaveFile(filename, "after", out _) && SaveTool.LoadFile<string>(filename) == "after", "replacement succeeds after retry");
                Check(SaveTool.LoadFile<string>(filename + ".bak") == "before", "previous save retained as backup");
            }
            finally
            {
                // Delete only this invocation's randomly named test artifacts.
                // 检查结束时一起清理临时槽和可能留下的备份。
                if (File.Exists(path)) File.Delete(path);
                if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
            }
            Debug.Log("[CAMP_ADAPTER_PASS] 10 real inventory and atomic save checks.");
        }

        // 创建指定容量的测试背包。
        // id（唯一标识）、size（大小）、item（物品）、count（数量）。
        private static InventoryData Inventory(string id, int size, string item, int count)
        {
            var inventory = new InventoryData(InventoryType.Inventory, id) { size = size }; // 物品容器
            inventory.AddItemAt(item, 0, count, 100, Guid.NewGuid().ToString("N"));
            return inventory;
        }

        // 条件不满足时中止检查并指出原因。
        // result（检查是否通过）、step（失败时记录的检查步骤）。
        private static void Check(bool result, string step)
        {
            if (!result) throw new InvalidOperationException("Camp adapter check failed: " + step);
            Debug.Log("[CAMP_ADAPTER_OK] " + step);
        }
    }
}
