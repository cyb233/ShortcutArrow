using System;
using System.Reflection;
using System.Windows;

[assembly: AssemblyTitle("Shortcut Arrow")]
[assembly: AssemblyDescription("Customize the arrow on Windows shortcut icons")]
[assembly: AssemblyVersion("1.3.0.0")]
[assembly: AssemblyFileVersion("1.3.0.0")]

namespace ShortcutArrow
{
    internal static class Program
    {
        /// <summary>根据启动参数打开 WPF 窗口，或执行单次管理员操作。</summary>
        [STAThread]
        private static int Main(string[] arguments)
        {
            if (arguments.Length != 0) return (int)Elevation.RunWorker(arguments);
            // 管理员辅助进程需要与界面同时存在，因此在此处才限制窗口实例。
            using (SingleInstance instance = new SingleInstance())
            {
                if (!instance.IsPrimary)
                {
                    instance.ActivateExistingWindow();
                    return 0;
                }
                Application application = new Application();
                Window window = new ArrowWindow().Window;
                instance.Attach(window);
                return application.Run(window);
            }
        }
    }
}
