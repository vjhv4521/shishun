using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using TMPro;

namespace SurvivalEngine
{
    // 联机结束界面只允许离开当前会话，保护本地存档。
    public class GameOverPanel : UISlotPanel
    {
        private static GameOverPanel _instance;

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

        }

        // 遍历按钮绑定的方法，将读档改为返回菜单并禁用新建。
        // instant 表示是否跳过过渡效果。
        public override void Show(bool instant = false)
        {
            base.Show(instant);
            if (!PlayerData.IsTransientSession())
                return;

            // 包括暂时隐藏的按钮，避免界面重新显示后恢复旧入口。
            foreach (var button in GetComponentsInChildren<Button>(true))
            {
                var click = button.onClick; // 点击事件
                // 同一按钮可能绑定多个对象，只处理当前面板上的回调。
                for (var index = 0; index < click.GetPersistentEventCount(); index++)
                {
                    if (click.GetPersistentTarget(index) != this)
                        continue;
                    var method = click.GetPersistentMethodName(index);
                    // 联机不能从死亡面板读入单机进度，两套文本组件都显示返回菜单。
                    if (method == nameof(OnClickLoad))
                    {
                        var tmpLabel = button.GetComponentInChildren<TMP_Text>(true); // 文本组件
                        if (tmpLabel)
                            tmpLabel.text = "返回主菜单";
                        var uguiLabel = button.GetComponentInChildren<Text>(true); // 旧版文字组件
                        if (uguiLabel)
                            uguiLabel.text = "返回主菜单";
                    }
                    else if (method == nameof(OnClickNew))
                        button.interactable = false;
                }
            }
        }

        // 临时世界通过暂停面板的退出流程离房。
        public void OnClickLoad()
        {
            if (PlayerData.IsTransientSession())
            {
                PausePanel.Get()?.OnClickQuit();
                return;
            }
            if (PlayerData.HasLastSave())
                StartCoroutine(LoadRoutine());
            else
                StartCoroutine(NewRoutine());
        }

        // 联机忽略新建世界请求，改走统一退出流程。
        public void OnClickNew()
        {
            if (PlayerData.IsTransientSession())
            {
                PausePanel.Get()?.OnClickQuit();
                return;
            }
            StartCoroutine(NewRoutine());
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

        public static GameOverPanel Get()
        {
            return _instance;
        }
    }

}
