using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace ShortcutArrow
{
    internal enum Mode { Custom, Hidden, Restore }
    internal enum OverlayState { Default, External, Custom, Hidden }
    internal enum Result { Success, Denied, InvalidIcon, ChangedElsewhere, Busy, SystemError }

    internal sealed class ShellSettings
    {
        private const string ShellKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\Shell Icons";
        private const string OverlayValue = "29"; // Shell 的快捷方式叠加图标编号。
        private const string ShortcutKey = @"SOFTWARE\Classes\lnkfile";
        private const string ShortcutValue = "IsShortcut";
        private const string HiddenName = "hidden-v1.ico";
        private const int MaxValueBytes = 1024 * 1024;
        private readonly RegistryKey root;
        private readonly string shellPath;
        private readonly string iconDirectory;

        /// <summary>在指定的注册表路径和图标目录中管理箭头覆盖设置。</summary>
        internal ShellSettings(RegistryKey root, string shellPath, string iconDirectory)
        {
            this.root = root;
            this.shellPath = shellPath;
            this.iconDirectory = iconDirectory;
        }

        /// <summary>使用系统 Shell 设置和受保护的 Program Files 目录。</summary>
        private static ShellSettings ForMachine(RegistryKey root)
        {
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolderOption.DoNotVerify);
            if (!Path.IsPathRooted(programFiles)) throw new IOException("Program Files is unavailable.");
            return new ShellSettings(root, ShellKey, Path.Combine(programFiles, "ShortcutArrowTool"));
        }

        /// <summary>从 Explorer 使用的注册表视图读取当前设置。</summary>
        internal static OverlayState ReadMachineState(out string iconPath)
        {
            using (RegistryKey machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                return ForMachine(machine).ReadState(out iconPath);
        }

        /// <summary>从当前用户与系统合并后的文件类型设置检查快捷方式标记。</summary>
        internal static bool HasEffectiveShortcutMarker()
        {
            using (RegistryKey classes = RegistryKey.OpenBaseKey(RegistryHive.ClassesRoot, RegistryView.Registry64))
            using (RegistryKey shortcut = classes.OpenSubKey("lnkfile"))
                return HasShortcutMarker(shortcut);
        }

        /// <summary>只检查值是否存在，空字符串也是有效的快捷方式标记。</summary>
        private static bool HasShortcutMarker(RegistryKey shortcut)
        {
            return shortcut != null && shortcut.GetValueNames().Contains(ShortcutValue, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>用跨进程互斥锁串行执行本工具发起的系统设置修改。</summary>
        internal static Result ChangeMachine(Mode mode, byte[] icon, bool rebuildShortcut = false)
        {
            using (Mutex mutex = new Mutex(false, @"Global\ShortcutArrowTool-7891FB86-4AEE-4A04-83CB-93D92013F868"))
            {
                try { if (!mutex.WaitOne(8000)) return Result.Busy; }
                catch (AbandonedMutexException) { /* 上一个进程异常退出，当前进程已取得锁。 */ }
                try
                {
                    using (RegistryKey machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                        return ForMachine(machine).Change(mode, icon, rebuildShortcut);
                }
                finally { mutex.ReleaseMutex(); }
            }
        }

        /// <summary>识别系统默认、本工具生成的图标或外部覆盖设置。</summary>
        internal OverlayState ReadState(out string iconPath)
        {
            RawValue current = ReadOverride();
            iconPath = null;
            if (current == null) return OverlayState.Default;
            string managed = ManagedName(current);
            if (managed == null) return OverlayState.External;
            iconPath = Path.Combine(iconDirectory, managed);
            return managed == HiddenName ? OverlayState.Hidden : OverlayState.Custom;
        }

        /// <summary>先保存有效图标再更新覆盖值，或删除该值以恢复 Windows 默认箭头。</summary>
        internal Result Change(Mode mode, byte[] icon, bool rebuildShortcut = false)
        {
            if (rebuildShortcut && mode != Mode.Restore) return Result.SystemError;
            if (mode == Mode.Restore)
            {
                if (rebuildShortcut)
                {
                    using (RegistryKey shortcut = root.CreateSubKey(ShortcutKey))
                    {
                        // 用户确认后仍重新检查，保留等待管理员授权期间补回的值。
                        if (!HasShortcutMarker(shortcut))
                        {
                            shortcut.SetValue(ShortcutValue, string.Empty, RegistryValueKind.String);
                            shortcut.Flush();
                        }
                    }
                }
                using (RegistryKey shell = root.OpenSubKey(shellPath, true))
                {
                    if (shell == null) return Result.Success;
                    shell.DeleteValue(OverlayValue, false);
                    shell.Flush();
                }
                return Result.Success;
            }

            if (icon == null || !OverlayIcon.HasExpectedLayout(icon)) return Result.InvalidIcon;
            RawValue before = ReadOverride();
            string fileName = mode == Mode.Hidden ? HiddenName : "custom-" + ComputeIconHash(icon) + ".ico";
            string destination = Path.Combine(iconDirectory, fileName);
            WriteIcon(icon, destination);
            using (RegistryKey shell = root.CreateSubKey(shellPath))
            {
                // 图标写入期间，其他工具可能已经修改了覆盖值。
                if (!RawValue.Same(before, RawValue.Read(shell))) return Result.ChangedElsewhere;
                shell.SetValue(OverlayValue, '"' + destination + "\",0", RegistryValueKind.String);
                shell.Flush();
            }
            return Result.Success;
        }

        /// <summary>在同一目录内以重命名发布完整 ICO，相同图标直接复用。</summary>
        private void WriteIcon(byte[] icon, string destination)
        {
            Directory.CreateDirectory(iconDirectory);
            if ((File.GetAttributes(iconDirectory) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("The icon directory is a reparse point.");
            if (File.Exists(destination))
            {
                if ((File.GetAttributes(destination) & FileAttributes.ReparsePoint) != 0 ||
                    new FileInfo(destination).Length != icon.Length || !File.ReadAllBytes(destination).SequenceEqual(icon))
                    throw new IOException("An existing icon has unexpected contents.");
                return;
            }
            string temporary = Path.Combine(iconDirectory, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (FileStream output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    output.Write(icon, 0, icon.Length);
                    output.Flush(true);
                }
                File.Move(temporary, destination);
            }
            finally { File.Delete(temporary); }
        }

        /// <summary>计算图标内容的 SHA-256，让不同图片使用不同的 Shell 缓存路径。</summary>
        private static string ComputeIconHash(byte[] data)
        {
            using (SHA256 sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
        }

        /// <summary>只接受指向本工具目录且符合生成规则的 ICO 文件名。</summary>
        private string ManagedName(RawValue value)
        {
            if (value == null || value.Type != (int)RegistryValueKind.String || value.Bytes.Length % 2 != 0) return null;
            string location = Encoding.Unicode.GetString(value.Bytes).TrimEnd('\0');
            string prefix = '"' + iconDirectory + Path.DirectorySeparatorChar;
            if (!location.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !location.EndsWith("\",0", StringComparison.Ordinal))
                return null;
            string name = location.Substring(prefix.Length, location.Length - prefix.Length - 3);
            if (name == HiddenName) return name;
            if (name.Length == 75 && name.StartsWith("custom-", StringComparison.Ordinal) && name.EndsWith(".ico", StringComparison.Ordinal) &&
                name.Skip(7).Take(64).All(character => "0123456789abcdef".IndexOf(character) >= 0)) return name;
            return null;
        }

        /// <summary>读取箭头覆盖值，键或值不存在时返回空。</summary>
        private RawValue ReadOverride()
        {
            using (RegistryKey key = root.OpenSubKey(shellPath))
                return key == null ? null : RawValue.Read(key);
        }

        private sealed class RawValue
        {
            private const int ErrorFileNotFound = 2;
            internal readonly int Type;
            internal readonly byte[] Bytes;

            /// <summary>保存注册表的原始类型和字节，用于精确比较。</summary>
            private RawValue(int type, byte[] bytes)
            {
                Type = type;
                Bytes = bytes;
            }

            /// <summary>比较覆盖值的存在性、类型和内容。</summary>
            internal static bool Same(RawValue first, RawValue second)
            {
                if (first == null || second == null) return first == second;
                return first.Type == second.Type && first.Bytes.SequenceEqual(second.Bytes);
            }

            /// <summary>先获取值的长度，再读取原始字节，不展开环境变量。</summary>
            internal static RawValue Read(RegistryKey key)
            {
                int size = 0;
                int type;
                int result = RegQueryValueEx(key.Handle, OverlayValue, IntPtr.Zero, out type, null, ref size);
                if (result == ErrorFileNotFound) return null;
                Check(result);
                if (size < 0 || size > MaxValueBytes) throw new InvalidDataException();
                byte[] bytes = new byte[size];
                result = RegQueryValueEx(key.Handle, OverlayValue, IntPtr.Zero, out type, bytes, ref size);
                if (result == ErrorFileNotFound) return null;
                Check(result);
                if (size != bytes.Length) Array.Resize(ref bytes, size);
                return new RawValue(type, bytes);
            }

            /// <summary>将原生错误码传给调用方，保留拒绝访问等具体原因。</summary>
            private static void Check(int result)
            {
                if (result != 0) throw new Win32Exception(result);
            }

            /// <summary>通过 Windows API 获取注册表值的类型、长度或内容。</summary>
            [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
            private static extern int RegQueryValueEx(SafeRegistryHandle key, string name, IntPtr reserved, out int type, [Out] byte[] data, ref int size);
        }
    }
}
