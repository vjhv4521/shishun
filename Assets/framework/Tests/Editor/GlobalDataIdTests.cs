using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Haven.Framework.Tests
{
    // 检查制作数据的全局标识是否冲突。
    public sealed class GlobalDataIdTests
    {
        // 同一资源编号不能同时指向多份配方。
        [Test]
        public void EverySurvivalEngineCraftDataId_IsGloballyUnique()
        {
            var owners = new Dictionary<string, string>(StringComparer.Ordinal); // 归属集合
            var duplicates = new List<string>(); // 重复标识
            var missing = new List<string>(); // 缺失项

            // 逐个获取资源标识并按制作数据编号分组。
            foreach (var guid in AssetDatabase.FindAssets("t:ScriptableObject", new[] { "Assets" }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var asset = AssetDatabase.LoadMainAssetAtPath(path); // 资源对象
                if (!asset || !InheritsFrom(asset.GetType(), "SurvivalEngine.CraftData"))
                    continue;

                var serialized = new SerializedObject(asset); // 序列化对象
                var idProperty = serialized.FindProperty("id"); // 标识字段
                var id = idProperty?.stringValue?.Trim() ?? string.Empty;
                if (id.Length == 0)
                {
                    missing.Add(path);
                    continue;
                }
                // 重复标识同时关联前后两个资源位置，便于定位冲突。
                if (owners.TryGetValue(id, out var previous))
                    duplicates.Add($"'{id}': {previous} <-> {path}");
                else
                    owners.Add(id, path);
            }

            Assert.That(missing, Is.Empty, "CraftData assets with an empty global id:\n" + string.Join("\n", missing));
            Assert.That(duplicates, Is.Empty, "Duplicate global CraftData ids:\n" + string.Join("\n", duplicates));
            Assert.That(owners.Count, Is.GreaterThan(0), "No SurvivalEngine CraftData assets were discovered.");
        }

        // 沿继承关系判断是否属于指定数据类型。
        // type（待检查的类型）、fullName（完整类型名）。
        private static bool InheritsFrom(Type type, string fullName)
        {
            // 沿基类向上查找，覆盖数据定义的派生类型。
            for (var current = type; current != null; current = current.BaseType)
            {
                if (string.Equals(current.FullName, fullName, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }
    }
}
