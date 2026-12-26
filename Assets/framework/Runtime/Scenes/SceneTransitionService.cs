using UnityEngine;

namespace Haven.Framework.Scenes
{
    // 提供可等待的场景切换结果。
    public sealed class SceneTransitionHandle : CustomYieldInstruction
    {
        public bool IsDone { get; private set; } // 是否完成
        public bool Succeeded => IsDone && string.IsNullOrEmpty(Error); // 是否执行成功
        public string Error { get; private set; } // 失败原因
        public override bool keepWaiting => !IsDone; // 是否继续等待

        // 记录最终状态，通知等待方结束。
        // error 为失败原因。
        internal void Complete(string error = null)
        {
            Error = error;
            IsDone = true;
        }
    }

    // 串行管理场景请求和加载进度。
    public static class SceneTransitionService
    {
        public const string LoadingSceneName = "Loading"; // 过渡场景名
        private const float MinimumLoadingScreenSeconds = 0.45f; // 加载页最短显示秒数

        private static SceneTransitionHandle _activeHandle; // 当前加载句柄

        public static bool IsLoading => _activeHandle != null && !_activeHandle.IsDone; // 是否正在加载
        public static float Progress { get; private set; } // 当前进度
        public static string Status { get; private set; } = "正在准备…"; // 状态提示
        public static string TargetScene { get; private set; } = string.Empty; // 目标场景

        // 重置跨场景保存的切换标志。
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetState()
        {
            _activeHandle = null;
            Progress = 0f;
            Status = "正在准备…";
            TargetScene = string.Empty;
        }

        // 检查目标是否可加载并阻止并发切换。
        // targetScene 为目标场景。
        public static SceneTransitionHandle LoadScene(string targetScene)
        {
            var handle = new SceneTransitionHandle(); // 操作句柄
            var normalizedTarget = targetScene?.Trim(); // 归一化目标
            if (string.IsNullOrEmpty(normalizedTarget))
                return Fail(handle, "目标场景名称不能为空。");
            if (normalizedTarget == LoadingSceneName)
                return Fail(handle, "Loading 场景不能作为自身的目标场景。");
            if (IsLoading)
                return Fail(handle, $"正在加载 {TargetScene}，请勿重复切换场景。");
            if (!Application.CanStreamedLevelBeLoaded(LoadingSceneName))
                return Fail(handle, $"Build Settings 中缺少加载场景：{LoadingSceneName}");
            if (!Application.CanStreamedLevelBeLoaded(normalizedTarget))
                return Fail(handle, $"Build Settings 中缺少目标场景：{normalizedTarget}");

            _activeHandle = handle;
            TargetScene = normalizedTarget;
            Progress = 0f;
            Status = "正在打开加载界面…";

            var runnerObject = new GameObject("[Haven Scene Transition]"); // 执行器节点
            UnityEngine.Object.DontDestroyOnLoad(runnerObject);
            runnerObject.AddComponent<SceneTransitionRunner>().Begin(handle, normalizedTarget, MinimumLoadingScreenSeconds);
            return handle;
        }

        // 更新对外可见的加载进度。
        // progress（当前进度）、status（状态提示）。
        internal static void Report(float progress, string status)
        {
            Progress = Mathf.Clamp01(progress);
            if (!string.IsNullOrWhiteSpace(status))
                Status = status;
        }

        // 结束当前请求并解除切换限制。
        // handle（操作句柄）、error（失败原因）。
        internal static void Finish(SceneTransitionHandle handle, string error = null)
        {
            handle.Complete(error);
            if (!object.ReferenceEquals(_activeHandle, handle))
                return;

            // 没有错误信息时按正常完成处理，失败路径保留可读原因。
            if (string.IsNullOrEmpty(error))
            {
                Progress = 1f;
                Status = "加载完成";
            }
            else
            {
                Status = error;
            }
            _activeHandle = null;
        }

        // 保留失败信息，避免调用方无限等待。
        // handle（操作句柄）、error（失败原因）。
        private static SceneTransitionHandle Fail(SceneTransitionHandle handle, string error)
        {
            handle.Complete(error);
            Debug.LogError($"[Haven Scene Transition] {error}");
            return handle;
        }
    }

}
