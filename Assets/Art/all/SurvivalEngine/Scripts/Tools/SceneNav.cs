using System.Collections;
using System.Collections.Generic;
using Haven.Framework.Scenes;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SurvivalEngine
{

    //Script to manage transitions between scenes
    // 将原场景导航接入统一的加载流程。
    public class SceneNav
    {
        // 重新加载当前场景也要执行框架切换流程。
        public static void RestartLevel()
        {
            SceneTransitionService.LoadScene(SceneManager.GetActiveScene().name);
        }

        // 按场景名发起切换，交给过渡服务管理进度。
        // scene 为场景。
        public static void GoTo(string scene)
        {
            SceneTransitionService.LoadScene(scene);
        }

        public static string GetCurrentScene()
        {
            return SceneManager.GetActiveScene().name;
        }

        public static bool DoSceneExist(string scene)
        {
            return Application.CanStreamedLevelBeLoaded(scene);
        }
    }

}
