using System.Collections;
using Haven.Framework.Core;

namespace Haven.Framework.Composition
{
    /// <summary>
    /// Installs an AOT service before the hot-update entry starts.
    /// </summary>
    // 约定基础层服务接入框架的生命周期。
    public interface IFrameworkServiceInstaller
    {
        int Order { get; } // 初始化顺序
        // 向运行上下文安装服务。
        // context 为运行上下文。
        IEnumerator Install(FrameworkContext context);
        // 撤销安装并释放持有的资源。
        void Uninstall();
    }
}
