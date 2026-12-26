using System.Collections;
using Haven.Framework.Scenes;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Haven.Camp.UI
{
    // 过渡场景显示加载状态，支持从编辑器直接进入。
    [DisallowMultipleComponent]
    public sealed class LoadingSceneController : MonoBehaviour
    {
        [SerializeField] private Image progressFill; // 进度条填充层
        [SerializeField] private TMP_Text statusLabel; // 状态文字
        [SerializeField] private TMP_Text percentLabel; // 百分比标签

        // 判断本次是否由正常切场景流程启动。
        private void Start()
        {
            if (!SceneTransitionService.IsLoading)
                StartCoroutine(ReturnToMenuWhenOpenedDirectly());
        }

        // 按切换服务的当前进度刷新显示。
        private void Update()
        {
            var progress = SceneTransitionService.Progress;
            if (progressFill)
                progressFill.fillAmount = progress;
            if (statusLabel)
                statusLabel.text = SceneTransitionService.IsLoading ? SceneTransitionService.Status : "正在返回主菜单…";
            if (percentLabel)
                percentLabel.text = $"{Mathf.RoundToInt(progress * 100f)}%";
        }

        // 独立打开加载页时回到可操作的菜单。
        private IEnumerator ReturnToMenuWhenOpenedDirectly()
        {
            yield return new WaitForSecondsRealtime(0.35f);
            if (Application.CanStreamedLevelBeLoaded("MainMenu"))
                SceneManager.LoadScene("MainMenu", LoadSceneMode.Single);
        }

        // 关联进度与提示控件。
        // fill（进度填充）、status（状态提示控件）、percent（百分比）。
        public void Configure(Image fill, TMP_Text status, TMP_Text percent)
        {
            progressFill = fill;
            statusLabel = status;
            percentLabel = percent;
        }
    }
}
