using System;
using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Haven.Framework.Scenes
{
    // 让场景切换协程在旧场景被卸载后仍可完成。
    [AddComponentMenu("")]
    public sealed class SceneTransitionRunner : MonoBehaviour
    {
        private SceneTransitionHandle _handle; // 操作句柄
        private bool _finished; // 是否结束

        // 准备承载本次加载操作的执行器。
        // handle（操作句柄）、targetScene（目标场景）、minimumDisplaySeconds（最短显示时间（秒））。
        public void Begin(SceneTransitionHandle handle, string targetScene, float minimumDisplaySeconds)
        {
            _handle = handle;
            StartCoroutine(Run(targetScene, minimumDisplaySeconds));
        }

        // 跟踪中间加载页与目标场景的异步进度。
        // targetScene（目标场景）、minimumDisplaySeconds（最短显示时间（秒））。
        private IEnumerator Run(string targetScene, float minimumDisplaySeconds)
        {
            Time.timeScale = 1f;
            var loadingOperation = SceneManager.LoadSceneAsync(SceneTransitionService.LoadingSceneName, LoadSceneMode.Single); // 加载页操作
            if (loadingOperation == null)
            {
                Finish("无法打开加载场景。");
                yield break;
            }

            // 加载页准备完成前保持协程挂起。
            while (!loadingOperation.isDone)
            {
                SceneTransitionService.Report(Mathf.Clamp01(loadingOperation.progress / 0.9f) * 0.08f, "正在打开加载界面…");
                yield return null;
            }

            yield return null;
            var visibleSince = Time.realtimeSinceStartup; // 开始显示时刻
            SceneTransitionService.Report(0.1f, $"正在加载 {targetScene}…");

            AsyncOperation targetOperation; // 目标场景加载操作
            try
            {
                targetOperation = SceneManager.LoadSceneAsync(targetScene, LoadSceneMode.Single);
            }
            // 目标场景无法开始加载时及时结束请求。
            catch (Exception exception)
            {
                Finish($"加载场景 {targetScene} 时发生异常：{exception.Message}");
                yield break;
            }

            if (targetOperation == null)
            {
                Finish($"无法加载目标场景：{targetScene}");
                yield break;
            }

            targetOperation.allowSceneActivation = false;
            // 等待 Unity 加载到可激活阶段，按比例更新过渡页。
            while (targetOperation.progress < 0.9f)
            {
                var normalized = Mathf.Clamp01(targetOperation.progress / 0.9f); // 规范化结果
                SceneTransitionService.Report(0.1f + normalized * 0.86f, $"正在加载 {targetScene}…");
                yield return null;
            }

            SceneTransitionService.Report(0.98f, "正在初始化场景…");
            // 保证最短展示时间，避免加载页瞬间闪过。
            while (Time.realtimeSinceStartup - visibleSince < minimumDisplaySeconds)
                yield return null;

            targetOperation.allowSceneActivation = true;
            // 激活场景后继续等待引擎完成切换。
            while (!targetOperation.isDone)
                yield return null;

            SceneTransitionService.Report(1f, "加载完成");
            yield return null;
            Finish(null);
        }

        // 提交切换结果并清理执行器。
        // error 为失败原因。
        private void Finish(string error)
        {
            // 完成和销毁可能相继到达，只允许第一次收尾通知等待者。
            if (_finished)
                return;
            _finished = true;
            SceneTransitionService.Finish(_handle, error);
            Destroy(gameObject);
        }

        // 执行器意外销毁时结束仍未完成的请求。
        private void OnDestroy()
        {
            if (!_finished && _handle != null)
                SceneTransitionService.Finish(_handle, "场景加载流程被意外中止。");
        }
    }
}
