using System.Collections;
using System.Collections.Generic;
using Haven.Framework.Bootstrap;
using Haven.Framework.Services;
using Haven.Framework.Scenes;
using Haven.Networking;
using UnityEngine;
using UnityEngine.UI;

namespace SurvivalEngine
{
    // 暂停界面根据世界类型控制存档入口和离房顺序。
    public class PausePanel : UISlotPanel
    {
        [Header("Pause Panel")]
        public Image speaker_btn;
        public Sprite speaker_on;
        public Sprite speaker_off;

        private static PausePanel _instance;

        protected override void Awake()
        {
            base.Awake();
            _instance = this;
        }

        protected override void Start()
        {
            base.Start();

        }

        protected override void Update()
        {
            base.Update();

            if(speaker_btn != null)
                speaker_btn.sprite = PlayerData.Get().master_volume > 0.1f ? speaker_on : speaker_off;

        }

        public override void Hide(bool instant = false)
        {
            base.Hide(instant);

        }

        // 每次打开都按临时会话状态刷新可操作按钮。
        // instant 表示是否跳过过渡效果。
        public override void Show(bool instant = false)
        {
            base.Show(instant);
            SetSaveButtonsInteractable(!PlayerData.IsTransientSession());
        }

        // 按持久化点击事件识别存档按钮，不依赖界面显示语言。
        // interactable 表示是否允许交互。
        private void SetSaveButtonsInteractable(bool interactable)
        {
            // 遍历含隐藏节点的按钮，切换存档操作的可用性。
            foreach (var button in GetComponentsInChildren<Button>(true))
            {
                var click = button.onClick; // 点击事件
                // 从持久化监听中辨认按钮用途，不依赖显示文字。
                for (var index = 0; index < click.GetPersistentEventCount(); index++)
                {
                    if (click.GetPersistentTarget(index) != this)
                        continue;
                    var method = click.GetPersistentMethodName(index);
                    if (method != nameof(OnClickSave) && method != nameof(OnClickLoad) &&
                        method != nameof(OnClickNew))
                        continue;
                    button.interactable = interactable;
                    break;
                }
            }
        }

        // 拒绝把联机临时数据写入单机槽。
        public void OnClickSave()
        {
            if (PlayerData.IsTransientSession())
                return;
            TheGame.Get().Save();
        }

        // 联机时阻止加载本地世界。
        public void OnClickLoad()
        {
            if (PlayerData.IsTransientSession())
                return;
            if (PlayerData.HasLastSave())
                StartCoroutine(LoadRoutine());
            else
                StartCoroutine(NewRoutine());
        }

        // 联机时阻止重置本地世界。
        public void OnClickNew()
        {
            if (PlayerData.IsTransientSession())
                return;
            StartCoroutine(NewRoutine());
        }

        // 启动退出协程，给离房与网络清理留出时间。
        public void OnClickQuit()
        {
            StartCoroutine(QuitRoutine());
        }

        // 确认菜单可加载后解除暂停，清理会话并返回主菜单。
        private IEnumerator QuitRoutine()
        {
            var settings = Resources.Load<HavenNetworkSettings>(HavenNetworkSettings.DefaultResourceName);
            var menuScene = settings != null ? settings.MenuSceneName : "MainMenu"; // 主菜单场景
            // 确认主菜单已打进客户端后再拆除当前会话，避免留在失去控制的地图里。
            if (!Application.CanStreamedLevelBeLoaded(menuScene))
            {
                Debug.LogError($"[Haven] Main menu scene is not available in Build Settings: {menuScene}");
                yield break;
            }

            var game = TheGame.Get();
            if (game != null)
                game.Unpause();

            var context = GameBootstrap.Instance?.Context;
            if (context != null && context.Services.TryResolve<ISurvivalSessionService>(out var survival))
                survival.ClearSession();
            // 等待离房流程通知完成，再处理底层连接。
            if (context != null && context.Services.TryResolve<IRoomService>(out var room) && room.Current.HasRoom)
            {
                bool completed = false;
                yield return room.LeaveRoom(_ => completed = true);
                if (!completed)
                    Debug.LogWarning("[Haven] Leave-room request ended without a response; disconnecting anyway.");
            }
            if (context != null && context.Services.TryResolve<INetworkHostService>(out var host) && host.IsHosting)
                host.StopHost();
            else if (context != null && context.Services.TryResolve<INetworkService>(out var network))
                network.Disconnect();

            PlayerData.EndTransientSession();
            GameBootstrap.Instance?.PrepareForSceneTransition();
            var transition = SceneTransitionService.LoadScene(menuScene); // 场景切换请求
            if (!transition.Succeeded && transition.IsDone)
                Debug.LogError($"[Haven] Could not return to the main menu: {transition.Error}");
        }

        private IEnumerator LoadRoutine()
        {
            BlackPanel.Get().Show();

            yield return new WaitForSeconds(1f);

            TheGame.Load();
        }

        private IEnumerator NewRoutine()
        {
            BlackPanel.Get().Show();

            yield return new WaitForSeconds(1f);

            TheGame.NewGame();
        }

        public void OnClickMusicToggle()
        {
            PlayerData.Get().master_volume = PlayerData.Get().master_volume > 0.1f ? 0f : 1f;
            TheAudio.Get().RefreshVolume();
        }

        public static PausePanel Get()
        {
            return _instance;
        }
    }

}
