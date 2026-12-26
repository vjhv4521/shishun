using Haven.Framework.Bootstrap;
using Haven.Framework.HotUpdate;

namespace Haven.Framework.Demo
{
    // 让更新提示的显示时长与后台进度解耦。
    internal sealed class HotUpdateUiModel
    {
        private const float CompletionHoldSeconds = 1.5f; // 完成提示停留秒数

        public HotUpdateProgress Progress { get; private set; } // 当前进度
        public bool DownloadObserved { get; private set; } // 是否已观察到下载
        public int DownloadedFiles { get; private set; } // 已下载文件数
        public int TotalFiles { get; private set; } // 文件总数
        public long DownloadedBytes { get; private set; } // 已下载字节数
        public long TotalBytes { get; private set; } // 字节总量
        public float CompletionHoldUntil { get; private set; } // 完成提示截止时刻

        // 接收进度并记录完成时间，避免完成提示一闪而过。
        // progress（当前进度）、realtime（实时时钟）。
        public void Observe(HotUpdateProgress progress, float realtime)
        {
            Progress = progress;
            if ((progress.Stage == HotUpdateStage.CreateDownloader || progress.Stage == HotUpdateStage.DownloadFiles) &&
                (progress.TotalFiles > 0 || progress.TotalBytes > 0))
            {
                DownloadObserved = true;
                DownloadedFiles = progress.DownloadedFiles;
                TotalFiles = progress.TotalFiles;
                DownloadedBytes = progress.DownloadedBytes;
                TotalBytes = progress.TotalBytes;
            }

            // 仅在发生实际下载后保留完成提示，避免无补丁时阻塞界面。
            if (progress.Stage == HotUpdateStage.Completed && DownloadObserved)
                CompletionHoldUntil = realtime + CompletionHoldSeconds;
        }

        // 结合启动阶段和经过时间决定遮罩是否可见。
        // state（当前状态）、realtime（实时时钟）。
        public bool ShouldDraw(BootstrapState state, float realtime)
        {
            return state != BootstrapState.Running || realtime < CompletionHoldUntil;
        }

        // 清除上次进度和计时，准备显示新的尝试。
        public void ResetForRetry()
        {
            Progress = default;
            DownloadObserved = false;
            DownloadedFiles = 0;
            TotalFiles = 0;
            DownloadedBytes = 0;
            TotalBytes = 0;
            CompletionHoldUntil = 0f;
        }
    }
}
