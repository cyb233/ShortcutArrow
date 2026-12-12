using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Windows;
using System.Windows.Interop;

namespace ShortcutArrow
{
    internal sealed class SingleInstance : IDisposable
    {
        private const int RestoreWindow = 9;
        private readonly Mutex mutex;
        private readonly string windowMarker;
        internal readonly bool IsPrimary;

        /// <summary>按 Windows 用户和登录会话创建互斥锁，只允许一个界面实例。</summary>
        internal SingleInstance()
        {
            using (WindowsIdentity user = WindowsIdentity.GetCurrent())
                windowMarker = "ShortcutArrow-Window-" + user.User.Value;
            mutex = new Mutex(false, @"Local\" + windowMarker);
            try { IsPrimary = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { IsPrimary = true; }
        }

        /// <summary>给主窗口设置固定标记，让另一份 EXE 也能找到同一窗口。</summary>
        internal void Attach(Window window)
        {
            IntPtr handle = IntPtr.Zero;
            window.SourceInitialized += (sender, args) =>
            {
                handle = new WindowInteropHelper(window).Handle;
                SetProp(handle, windowMarker, new IntPtr(1));
            };
            window.Closed += (sender, args) =>
            {
                if (handle != IntPtr.Zero) RemoveProp(handle, windowMarker);
            };
        }

        /// <summary>等待首个实例建立窗口，恢复最小化窗口并请求前台焦点。</summary>
        internal void ActivateExistingWindow()
        {
            Stopwatch timer = Stopwatch.StartNew();
            do
            {
                IntPtr existing = IntPtr.Zero;
                EnumWindows((handle, parameter) =>
                {
                    if (GetProp(handle, windowMarker) == IntPtr.Zero) return true;
                    existing = handle;
                    return false;
                }, IntPtr.Zero);
                if (existing != IntPtr.Zero)
                {
                    if (IsIconic(existing)) ShowWindowAsync(existing, RestoreWindow);
                    SetForegroundWindow(existing);
                    return;
                }
                Thread.Sleep(100);
            } while (timer.ElapsedMilliseconds < 10000);
        }

        /// <summary>界面进程退出时释放独占锁，后续启动即可创建新窗口。</summary>
        public void Dispose()
        {
            if (IsPrimary) mutex.ReleaseMutex();
            mutex.Dispose();
        }

        /// <summary>接收枚举到的顶层窗口，返回 false 时停止枚举。</summary>
        private delegate bool EnumWindowCallback(IntPtr window, IntPtr parameter);

        /// <summary>枚举当前桌面的顶层窗口。</summary>
        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowCallback callback, IntPtr parameter);

        /// <summary>为窗口附加具名属性。</summary>
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool SetProp(IntPtr window, string name, IntPtr value);

        /// <summary>读取窗口的具名属性。</summary>
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetProp(IntPtr window, string name);

        /// <summary>移除窗口的具名属性。</summary>
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr RemoveProp(IntPtr window, string name);

        /// <summary>判断窗口当前是否最小化。</summary>
        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr window);

        /// <summary>异步恢复目标窗口，避免等待其界面线程。</summary>
        [DllImport("user32.dll")]
        private static extern bool ShowWindowAsync(IntPtr window, int command);

        /// <summary>请求 Windows 将已有窗口带到前台。</summary>
        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr window);
    }
}
