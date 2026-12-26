using System.Collections;
using System.Collections.Generic;
using FishNet.Managing;
using Haven.Framework.Bootstrap;
using Haven.Framework.Services;
using Haven.Networking;
using SurvivalEngine;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Haven.Gameplay
{
    /// <summary>Bridges the baked Survival Engine scene to the network avatar without changing standalone play.</summary>
    // 在世界场景和大厅之间切换网络角色相关的显示组件。
    public sealed class WorldGenMultiplayerAdapter : MonoBehaviour
    {
        private const string WorldSceneName = "WorldGenMap"; // 世界场景名称
        private static WorldGenMultiplayerAdapter _instance; // 对象实例
        private readonly List<Behaviour> _disabledLobbyComponents = new List<Behaviour>(); // 被暂停的大厅组件
        private readonly List<GameObject> _disabledLobbyObjects = new List<GameObject>(); // 被隐藏的大厅对象

        // 确保场景事件由同一适配器处理。
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void EnsureCreated()
        {
            if (_instance)
                return;
            var root = new GameObject("[HavenWorldGenMultiplayerAdapter]"); // 根节点
            DontDestroyOnLoad(root);
            _instance = root.AddComponent<WorldGenMultiplayerAdapter>();
        }

        // 开始监听场景加载与卸载。
        private void OnEnable()
        {
            SceneManager.sceneLoaded += OnSceneLoaded;
            SceneManager.sceneUnloaded += OnSceneUnloaded;
            var existing = SceneManager.GetSceneByName(WorldSceneName); // 已有对象
            if (existing.IsValid() && existing.isLoaded)
                StartCoroutine(AdaptWhenReady(existing));
        }

        // 解除监听并结束适配。
        private void OnDisable()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneUnloaded -= OnSceneUnloaded;
            RestoreLobbyComponents();
        }

        // 目标场景加载后安排联机接入。
        // scene（场景）、mode（场景加载方式）。
        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (scene.name == WorldSceneName)
                StartCoroutine(AdaptWhenReady(scene));
        }

        // 地图卸载时恢复大厅组件。
        // scene 为场景。
        private void OnSceneUnloaded(Scene scene)
        {
            if (scene.name == WorldSceneName)
            {
                if (PlayerData.IsTransientSession())
                    PlayerData.EndTransientSession();
                RestoreLobbyComponents();
            }
        }

        // 等地图和房间可用后再切换角色表现。
        // worldScene 为世界场景。
        private IEnumerator AdaptWhenReady(Scene worldScene)
        {
            var deadline = Time.realtimeSinceStartup + 15f; // 等待截止时刻
            // 在期限内等待场景和房间可用。
            while (Time.realtimeSinceStartup < deadline && !IsNetworkRoomActive())
                yield return null;
            if (!IsNetworkRoomActive())
                yield break;

            DisableLobbyPresentation();

            // 查找地图中的原生玩家对象。
            foreach (var player in FindObjectsByType<PlayerCharacter>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                // 隐藏地图自带的单机玩家，避免网络角色生成后出现两个可控对象。
                if (player.gameObject.scene == worldScene && !player.GetComponent<NetworkSurvivalPlayerAdapter>())
                    player.gameObject.SetActive(false);
            }

#if !UNITY_SERVER && !HAVEN_SERVER_BUILD
            FishNetPlayerAvatar localAvatar = null; // 本机网络角色
            // 等待本机网络角色完成生成。
            while (Time.realtimeSinceStartup < deadline && !localAvatar)
            {
                // 核对网络对象的拥有关系。
                foreach (var avatar in FindObjectsByType<FishNetPlayerAvatar>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                {
                    if (avatar.IsOwner)
                    {
                        localAvatar = avatar;
                        break;
                    }
                }
                if (!localAvatar)
                    yield return null;
            }

            var worldCamera = TheCamera.Get(); // 世界相机
            if (worldCamera && localAvatar)
                worldCamera.follow_target = localAvatar.gameObject;
#endif
        }

        // 核对当前会话是否正在运行联机房间。
        private static bool IsNetworkRoomActive()
        {
            var context = GameBootstrap.Instance?.Context;
            if (context != null && context.Services.TryResolve<IRoomService>(out var room) &&
                (room.Current.Phase == RoomPhase.Loading || room.Current.Phase == RoomPhase.InGame))
                return true;

            var manager = FindAnyObjectByType<NetworkManager>();
            return manager && manager.ServerManager.Started;
        }

        // 暂时停用会覆盖地图表现的大厅对象。
        private void DisableLobbyPresentation()
        {
            RestoreLobbyComponents();
            var lobby = SceneManager.GetSceneByName("FrameworkDemo"); // 大厅
            if (lobby.IsValid() && lobby.isLoaded)
            {
                // 记录大厅根节点原来的启用状态。
                foreach (var root in lobby.GetRootGameObjects())
                {
                    if (root.name == "LobbyPresentation" && root.activeSelf)
                    {
                        root.SetActive(false);
                        _disabledLobbyObjects.Add(root);
                        return;
                    }
                }
            }

            // 防止大厅相机与世界相机重复渲染。
            foreach (var camera in FindObjectsByType<Camera>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (camera.gameObject.scene.name == "FrameworkDemo" && camera.enabled)
                {
                    camera.enabled = false;
                    _disabledLobbyComponents.Add(camera);
                }
            }
            // 避免多套监听器同时接收场景声音。
            foreach (var listener in FindObjectsByType<AudioListener>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (listener.gameObject.scene.name == "FrameworkDemo" && listener.enabled)
                {
                    listener.enabled = false;
                    _disabledLobbyComponents.Add(listener);
                }
            }
            // 切换时隔离大厅灯光对世界的影响。
            foreach (var light in FindObjectsByType<Light>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (light.gameObject.scene.name == "FrameworkDemo" && light.enabled)
                {
                    light.enabled = false;
                    _disabledLobbyComponents.Add(light);
                }
            }
        }

        // 重新启用曾被暂停的大厅组件。
        private void RestoreLobbyComponents()
        {
            // 恢复由适配器暂停的组件。
            foreach (var component in _disabledLobbyComponents)
            {
                if (component)
                    component.enabled = true;
            }
            _disabledLobbyComponents.Clear();
            // 只恢复先前由适配器隐藏的对象。
            foreach (var gameObject in _disabledLobbyObjects)
            {
                if (gameObject)
                    gameObject.SetActive(true);
            }
            _disabledLobbyObjects.Clear();
        }
    }
}
