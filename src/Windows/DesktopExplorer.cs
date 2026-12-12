using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace ShortcutArrow
{
    internal static class DesktopExplorer
    {
        /// <summary>重启当前桌面的 Explorer，Windows 自动重启时复用已启动的桌面。</summary>
        internal static bool Restart()
        {
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (string.IsNullOrEmpty(windows)) return false;
            string explorer = Path.Combine(windows, "explorer.exe");
            if (!File.Exists(explorer)) return false;

            int originalId = GetDesktopShellProcessId();
            if (originalId != 0)
            {
                try
                {
                    using (Process shell = Process.GetProcessById(originalId))
                    {
                        if (!string.Equals(shell.MainModule.FileName, explorer, StringComparison.OrdinalIgnoreCase)) return false;
                        if (GetDesktopShellProcessId() == originalId)
                        {
                            shell.Kill();
                            if (!shell.WaitForExit(5000)) return false;
                        }
                    }
                }
                catch (ArgumentException) { /* 桌面进程在查询期间退出，继续等待桌面恢复。 */ }
                catch (InvalidOperationException) { if (GetDesktopShellProcessId() == originalId) throw; }
                if (WaitForDesktopShell(2000)) return true;
            }

            if (GetDesktopShellProcessId() == 0)
            {
                // 桌面进程可能已退出，直接启动 EXE，避免依赖 Shell 打开程序。
                using (Process started = Process.Start(new ProcessStartInfo(explorer)
                {
                    UseShellExecute = false,
                    WorkingDirectory = windows
                })) { }
            }
            return WaitForDesktopShell(10000);
        }

        /// <summary>等待桌面重新注册 Shell 窗口，而不是仅判断 Explorer 进程是否存在。</summary>
        private static bool WaitForDesktopShell(int timeoutMs)
        {
            Stopwatch timer = Stopwatch.StartNew();
            while (GetDesktopShellProcessId() == 0)
            {
                if (timer.ElapsedMilliseconds >= timeoutMs) return false;
                Thread.Sleep(100);
            }
            return true;
        }

        /// <summary>查找本桌面 Shell 窗口所属进程，避免结束其他 Explorer 进程。</summary>
        internal static int GetDesktopShellProcessId()
        {
            IntPtr shell = GetShellWindow();
            if (shell == IntPtr.Zero) return 0;
            int processId;
            return GetWindowThreadProcessId(shell, out processId) == 0 ? 0 : processId;
        }

        /// <summary>获取当前桌面的 Shell 窗口句柄。</summary>
        [DllImport("user32.dll")]
        private static extern IntPtr GetShellWindow();

        /// <summary>查询窗口所属的线程和进程 ID。</summary>
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);
    }
}
