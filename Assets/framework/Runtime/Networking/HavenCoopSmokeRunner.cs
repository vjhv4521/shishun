using System;
using System.Collections;
using Haven.Framework.Bootstrap;
using Haven.Framework.Core;
using Haven.Framework.Services;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Haven.Networking
{
    // Opt-in two-player process probe. Example: -haven-smoke-role=host or
    // -haven-smoke-role=guest -haven-smoke-room=ABC123.
    // 由启动参数控制的房主与客机联机检查。
    internal sealed class HavenCoopSmokeRunner : MonoBehaviour
    {
        private const string LobbyScene = "FrameworkDemo"; // 大厅场景
        private string _role; // 检查角色（房主或客机）
        private string _roomCode; // 房间码

        // 仅在指定检查参数存在时创建执行器。
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void CreateIfRequested()
        {
            var role = ReadArgument("-haven-smoke-role="); // 检查角色（房主或客机）
            if (role != "host" && role != "guest")
                return;
            var gameObject = new GameObject("[HavenCoopSmokeRunner]"); // 场景节点
            DontDestroyOnLoad(gameObject);
            var runner = gameObject.AddComponent<HavenCoopSmokeRunner>(); // 协程执行器
            runner._role = role;
            runner._roomCode = ReadArgument("-haven-smoke-room=");
        }

        // 等待运行环境可用再启动检查。
        private void Start()
        {
            StartCoroutine(Run());
        }

        // 按角色执行建房或入房并观察是否进入地图。
        private IEnumerator Run()
        {
            Debug.Log($"HAVEN_SMOKE_START role={_role}");
            if (_role == "guest" && string.IsNullOrWhiteSpace(_roomCode))
            {
                Fail("guest requires -haven-smoke-room");
                yield break;
            }

            if (SceneManager.GetActiveScene().name != LobbyScene)
            {
                var loading = SceneManager.LoadSceneAsync(LobbyScene, LoadSceneMode.Single); // 场景加载操作
                if (loading == null)
                {
                    Fail("could not load FrameworkDemo");
                    yield break;
                }
                // 等场景切换完成后再查找当前服务。
                while (!loading.isDone)
                    yield return null;
            }

            yield return null;
            var bootstrap = GameBootstrap.Instance; // 框架入口
            if (!bootstrap)
            {
                Fail("bootstrap missing");
                yield break;
            }
            bootstrap.RestartForCurrentScene();
            yield return WaitFor(() => bootstrap.State == BootstrapState.Running || bootstrap.State == BootstrapState.Failed, 90f);
            if (bootstrap.State != BootstrapState.Running || bootstrap.Context == null)
            {
                Fail($"bootstrap failed: {bootstrap.LastError}");
                yield break;
            }

            // 同时取得建房、连接和生存会话接口，任一缺失都不能代表完整联机流程。
            if (!bootstrap.Context.Services.TryResolve<INetworkService>(out var network) ||
                !bootstrap.Context.Services.TryResolve<INetworkHostService>(out var host) ||
                !bootstrap.Context.Services.TryResolve<IRoomService>(out var rooms) ||
                !bootstrap.Context.Services.TryResolve<ISurvivalSessionService>(out var survival))
            {
                Fail("network, room, host, or survival session service missing");
                yield break;
            }

            var settings = Resources.Load<HavenNetworkSettings>(HavenNetworkSettings.DefaultResourceName);
            var port = settings ? settings.Port : (ushort)7770; // 连接端口
            FrameworkResult connected = default; // 连接操作结果
            if (_role == "host")
                yield return host.StartHost(new NetworkEndpoint("127.0.0.1", port), result => connected = result);
            else
                yield return network.Connect(new NetworkEndpoint("127.0.0.1", port), result => connected = result);
            if (!connected.Succeeded)
            {
                Fail($"connect: {connected.Error}");
                yield break;
            }
            Debug.Log($"HAVEN_SMOKE_CONNECTED role={_role}");

            FrameworkResult<RoomSnapshot> roomResult = default; // 房间处理结果
            // 房主等待其他成员准备，客机按给定房间码加入。
            if (_role == "host")
            {
                yield return rooms.CreateRoom("SmokeHost", result => roomResult = result);
                if (!roomResult.Succeeded)
                {
                    Fail($"create: {roomResult.Error}");
                    yield break;
                }
                Debug.Log($"HAVEN_SMOKE_ROOM={roomResult.Value.RoomCode}");
                yield return WaitFor(() => rooms.Current.MemberCount >= 2 && GuestReady(rooms.Current), 90f);
                // 房主需看到客机已经准备后才能提交开局请求。
                if (rooms.Current.MemberCount < 2 || !GuestReady(rooms.Current))
                {
                    Fail("guest did not join and ready");
                    yield break;
                }
                yield return rooms.StartGame(result => roomResult = result);
                if (!roomResult.Succeeded)
                {
                    Fail($"start game: {roomResult.Error}");
                    yield break;
                }
            }
            else
            {
                // 客机先加入指定房间，再设置自己的准备状态。
                yield return rooms.JoinRoom(_roomCode, "SmokeGuest", result => roomResult = result);
                if (!roomResult.Succeeded)
                {
                    Fail($"join: {roomResult.Error}");
                    yield break;
                }
                yield return rooms.SetReady(true, result => roomResult = result);
                if (!roomResult.Succeeded)
                {
                    Fail($"ready: {roomResult.Error}");
                    yield break;
                }
            }

            yield return WaitFor(() => rooms.Current.Phase == RoomPhase.InGame, 90f);
            if (rooms.Current.Phase != RoomPhase.InGame)
            {
                Fail($"game scene not ready: {rooms.Current.Phase}");
                yield break;
            }
            // 切入地图后继续等待实际玩家数据，避免仅凭加载结束判断同步成功。
            yield return WaitFor(() => survival.Current.HasState &&
                survival.Current.Players != null && survival.Current.Players.Length >= 2, 30f);
            if (!survival.Current.HasState || survival.Current.Players == null ||
                survival.Current.Players.Length < 2)
            {
                Fail("two-player survival snapshot missing");
                yield break;
            }
            var hasLocalPlayer = false; // 是否已有本机角色
            // 从快照中确认本机角色确实在场。
            foreach (var player in survival.Current.Players)
            {
                if (player.PlayerId == survival.Current.LocalPlayerId)
                    hasLocalPlayer = true;
            }
            if (!hasLocalPlayer)
            {
                Fail("local player missing from survival snapshot");
                yield break;
            }
            // 首次提交不存在的目标，预期收到找不到对象的拒绝。
            var probe = SurvivalCommand.Create(SurvivalCommandType.Interact);
            probe.TargetUid = "haven-smoke-missing-target";
            var hasResult = false;
            SurvivalCommandCompleted commandResult = default; // 命令结果
            using (bootstrap.Context.Events.Subscribe<SurvivalCommandCompleted>(result =>
                   {
                       if (result.RequestId != probe.RequestId)
                           return;
                       commandResult = result;
                       hasResult = true;
                   }))
            {
                if (!survival.Submit(probe))
                {
                    Fail("could not submit authoritative command probe");
                    yield break;
                }
                yield return WaitFor(() => hasResult, 10f);
                if (!hasResult || commandResult.Succeeded || commandResult.ErrorCode != GameplayErrorCodes.NotFound)
                {
                    Fail("server did not reject the missing interaction target");
                    yield break;
                }
                hasResult = false;
                // 保持原请求编号重发，区分重复请求与单纯目标缺失。
                if (!survival.Submit(probe))
                {
                    Fail("could not resubmit duplicate command probe");
                    yield break;
                }
                yield return WaitFor(() => hasResult, 10f);
                if (!hasResult || commandResult.Succeeded || commandResult.ErrorCode != GameplayErrorCodes.DuplicateRequest)
                {
                    Fail("server did not reject the duplicate request ID");
                    yield break;
                }
            }
            var activeCameras = 0; // 启用的相机
            // 记录场景中启用的相机数量。
            foreach (var camera in FindObjectsByType<Camera>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                if (camera.enabled) activeCameras++;
            var activeListeners = 0; // 启用的监听器
            // 检查是否存在重复的音频监听器。
            foreach (var listener in FindObjectsByType<AudioListener>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                if (listener.enabled) activeListeners++;
            if (activeCameras != 1 || activeListeners != 1)
            {
                Fail($"expected one camera and listener, got {activeCameras} cameras and {activeListeners} listeners");
                yield break;
            }
            Debug.Log($"HAVEN_SMOKE_INGAME role={_role} revision={survival.Current.Revision} players={survival.Current.Players.Length}");

            Debug.Log($"HAVEN_SMOKE_PASS role={_role}");
            yield return new WaitForSecondsRealtime(1f);
            Application.Quit(0);
        }

        // 在限定时间内反复检查目标条件。
        // ready（检查条件）、timeoutSeconds（等待秒数）。
        private static IEnumerator WaitFor(Func<bool> ready, float timeoutSeconds)
        {
            var deadline = Time.realtimeSinceStartup + timeoutSeconds; // 等待截止时刻
            // 按帧等待指定条件，真实时间到期后结束。
            while (!ready() && Time.realtimeSinceStartup < deadline)
                yield return null;
        }

        // 确认客机已加入并完成准备。
        // snapshot 为房间成员与阶段。
        private static bool GuestReady(RoomSnapshot snapshot)
        {
            // 检查客机是否已经准备。
            foreach (var member in snapshot.Members ?? Array.Empty<RoomMemberSnapshot>())
                if (!member.IsHost && member.IsReady)
                    return true;
            return false;
        }

        // 记录检查没有达成的条件。
        // reason 为原因说明。
        private void Fail(string reason)
        {
            Debug.LogError($"HAVEN_SMOKE_FAIL role={_role} reason={reason}");
            StartCoroutine(QuitFailed());
        }

        // 以失败状态终止本次检查。
        private static IEnumerator QuitFailed()
        {
            yield return new WaitForSecondsRealtime(1f);
            Application.Quit(1);
        }

        // 按参数名查找启动时传入的值。
        // prefix 为参数前缀。
        private static string ReadArgument(string prefix)
        {
            // 从启动参数中提取指定前缀的值。
            foreach (var argument in Environment.GetCommandLineArgs())
                if (argument.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return argument.Substring(prefix.Length).Trim();
            return string.Empty;
        }
    }
}
