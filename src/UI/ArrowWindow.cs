using System;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace ShortcutArrow
{
    internal sealed class ArrowWindow
    {
        private const string ImageFiles = "*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.ico;*.webp;*.heic;*.heif;*.jxr;*.wdp";
        private const string IconSources = "*.exe;*.lnk";
        private const int ErrorCancelled = 1223;
        internal readonly Window Window;
        private readonly BitmapSource defaultArrow;
        private ResourceDictionary chineseStrings;
        private BitmapSource selected;
        private OverlayState? currentState;
        private string currentPath;
        private bool shortcutMissing;
        private bool busy;

        /// <summary>加载窗口和用户语言，绑定交互事件并显示当前箭头设置。</summary>
        internal ArrowWindow()
        {
            Window = LoadXaml<Window>("MainWindow.xaml");
            Window.Resources.MergedDictionaries.Add(LoadXaml<ResourceDictionary>("Strings.en.xaml"));
            ComboBox language = Find<ComboBox>("LanguageChoice");
            string preference = UiLanguage.ReadPreference();
            ApplyLanguage(preference);
            language.SelectedValue = preference;
            language.SelectionChanged += (sender, args) =>
            {
                if (args.AddedItems.Count == 0) return;
                // WPF 触发此事件时 SelectedValue 可能还未更新。
                string selection = (string)((ComboBoxItem)args.AddedItems[0]).Tag;
                ApplyLanguage(selection);
                if (!UiLanguage.TrySavePreference(selection)) Status("LanguageSaveFailed", true);
            };

            defaultArrow = ShellVisuals.StockIcon(ShellVisuals.LinkIconId);
            ImageSource folder = ShellVisuals.StockIcon(ShellVisuals.FolderIconId);
            Find<Image>("CurrentFolder").Source = folder;
            Find<Image>("ProposedFolder").Source = folder;
            Find<Button>("Choose").Click += ChooseImage;
            Find<Button>("Apply").Click += async (sender, args) => await ApplyChangeAsync(Mode.Custom);
            Find<Button>("Hide").Click += async (sender, args) => await ApplyChangeAsync(Mode.Hidden);
            Find<Button>("Restore").Click += async (sender, args) => await ApplyChangeAsync(Mode.Restore);
            Find<Button>("RestartExplorer").Click += async (sender, args) => await RestartExplorerAsync();
            Border drop = Find<Border>("DropArea");
            drop.DragOver += (sender, args) =>
            {
                args.Effects = !busy && args.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
                args.Handled = true;
            };
            drop.Drop += async (sender, args) =>
            {
                args.Handled = true;
                if (busy) return;
                string[] files = args.Data.GetData(DataFormats.FileDrop) as string[];
                if (files != null && files.Length == 1) await LoadSelectionAsync(files[0]);
                else Status("OneFile", true);
            };
            Window.Activated += (sender, args) => { if (!busy) RefreshState(); };
            Window.Closing += (sender, args) => { if (busy) args.Cancel = true; };
            RefreshState();
        }

        /// <summary>按 XAML 名称取得指定类型的控件。</summary>
        private T Find<T>(string name) where T : FrameworkElement
        {
            return (T)Window.FindName(name);
        }

        /// <summary>读取可执行文件内嵌的窗口布局或语言字典。</summary>
        private static T LoadXaml<T>(string name)
        {
            using (Stream markup = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
                return (T)XamlReader.Load(markup);
        }

        /// <summary>按当前选择叠加中文词典，缺失的条目继续使用英文。</summary>
        private void ApplyLanguage(string selection)
        {
            bool chinese = UiLanguage.UseChinese(selection);
            var dictionaries = Window.Resources.MergedDictionaries;
            if (chinese && dictionaries.Count == 1)
            {
                if (chineseStrings == null) chineseStrings = LoadXaml<ResourceDictionary>("Strings.zh.xaml");
                dictionaries.Add(chineseStrings);
            }
            else if (!chinese && dictionaries.Count > 1) dictionaries.Remove(chineseStrings);
            Window.Language = XmlLanguage.GetLanguage(chinese ? "zh-CN" : "en");
        }

        /// <summary>引用资源键，使已经显示的消息也能随语言切换更新。</summary>
        private static void SetText(TextBlock element, string key)
        {
            element.SetResourceReference(TextBlock.TextProperty, key);
        }

        /// <summary>打开本地化文件选择器，保留快捷方式自身的路径。</summary>
        private async void ChooseImage(object sender, RoutedEventArgs args)
        {
            OpenFileDialog dialog = new OpenFileDialog
            {
                Title = (string)Window.FindResource("FileDialogTitle"),
                Filter = string.Format((string)Window.FindResource("FileFilter"), ImageFiles + ";" + IconSources),
                CheckFileExists = true,
                DereferenceLinks = false
            };
            if (dialog.ShowDialog(Window) == true) await LoadSelectionAsync(dialog.FileName);
        }

        /// <summary>读取图片或文件的图标，读取失败时保留上一次有效选择。</summary>
        private async Task LoadSelectionAsync(string path)
        {
            bool useFileIcon = false;
            busy = true;
            SyncButtons();
            Status("LoadingFile", false);
            try
            {
                string extension = Path.GetExtension(path);
                useFileIcon = string.Equals(extension, ".exe", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(extension, ".lnk", StringComparison.OrdinalIgnoreCase);
                BitmapSource picture = await Task.Run(() => useFileIcon ? ShellVisuals.FileIcon(path) : OverlayIcon.LoadImage(path));
                if (picture == null)
                {
                    Status("FileIconUnreadable", true);
                    return;
                }
                BitmapSource preview = OverlayIcon.Render(picture, 96);
                selected = picture;
                Find<Image>("ProposedOverlay").Source = preview;
                Find<Grid>("ProposedEmpty").Visibility = Visibility.Collapsed;
                TextBlock file = Find<TextBlock>("FileLabel");
                file.Text = Path.GetFileName(path);
                file.ToolTip = path;
                Status(useFileIcon ? "FileIconReady" : "ImageReady", false);
            }
            catch (ImageTooLargeException) { Status("ImageTooLarge", true); }
            catch (Exception) { Status(useFileIcon ? "FileIconUnreadable" : "ImageUnreadable", true); }
            finally { busy = false; SyncButtons(); }
        }

        /// <summary>重读系统箭头设置并刷新预览，读取失败时禁用修改操作。</summary>
        private void RefreshState()
        {
            try
            {
                currentState = ShellSettings.ReadMachineState(out currentPath);
                shortcutMissing = !ShellSettings.HasEffectiveShortcutMarker();
            }
            catch (Exception)
            {
                currentState = null;
                SetText(Find<TextBlock>("StateText"), "StateUnavailable");
                Find<Image>("CurrentOverlay").Source = null;
                SetText(Find<TextBlock>("CurrentNote"), "StateAccess");
                SyncButtons();
                return;
            }

            Image overlay = Find<Image>("CurrentOverlay");
            TextBlock currentNote = Find<TextBlock>("CurrentNote");
            TextBlock label = Find<TextBlock>("StateText");
            overlay.Source = null;
            SetText(currentNote, "ExampleShortcut");
            switch (currentState)
            {
                case OverlayState.Default:
                    SetText(label, shortcutMissing ? "StateShortcutMissing" : "StateDefault");
                    if (!shortcutMissing) overlay.Source = defaultArrow;
                    break;
                case OverlayState.External:
                    SetText(label, "StateExternal");
                    SetText(currentNote, "ExternalPreview");
                    break;
                case OverlayState.Custom:
                    SetText(label, "StateCustom");
                    try { overlay.Source = OverlayIcon.LoadImage(currentPath); }
                    catch (Exception) { SetText(currentNote, "IconUnreadable"); }
                    break;
                case OverlayState.Hidden:
                    SetText(label, "StateHidden");
                    break;
            }
            SyncButtons();
        }

        /// <summary>根据当前设置、已选图片和操作进度更新按钮状态。</summary>
        private void SyncButtons()
        {
            bool canChange = !busy && currentState.HasValue;
            Find<Button>("Choose").IsEnabled = !busy;
            Find<Button>("Apply").IsEnabled = canChange && selected != null;
            Find<Button>("Hide").IsEnabled = canChange && (currentState != OverlayState.Hidden || !File.Exists(currentPath));
            Find<Button>("Restore").IsEnabled = canChange && (currentState != OverlayState.Default || shortcutMissing);
            Find<Button>("RestartExplorer").IsEnabled = !busy;
        }

        /// <summary>准备 ICO，在后台等待管理员操作，并重新读取实际结果。</summary>
        private async Task ApplyChangeAsync(Mode mode)
        {
            busy = true;
            SyncButtons();
            Status("Applying", false);
            try
            {
                bool rebuildShortcut = false;
                if (mode == Mode.Restore && !ShellSettings.HasEffectiveShortcutMarker())
                {
                    MessageBoxResult choice = MessageBox.Show(Window,
                        (string)Window.FindResource("RebuildShortcutPrompt"),
                        (string)Window.FindResource("RestoreArrow"),
                        MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
                    if (choice == MessageBoxResult.Cancel)
                    {
                        Status("RestoreCancelled", false);
                        return;
                    }
                    rebuildShortcut = choice == MessageBoxResult.Yes;
                }
                byte[] data = mode == Mode.Restore ? null : OverlayIcon.Encode(mode == Mode.Custom ? selected : null);
                Result result = await Task.Run(() => Elevation.Request(mode, data, rebuildShortcut));
                switch (result)
                {
                    case Result.Success:
                        ShellVisuals.Refresh();
                        Status("Saved", false);
                        break;
                    case Result.Denied: Status("Denied", true); break;
                    case Result.InvalidIcon: Status("InvalidIcon", true); break;
                    case Result.ChangedElsewhere: Status("ChangedElsewhere", true); break;
                    case Result.Busy: Status("Busy", true); break;
                    default: Status("SaveFailed", true); break;
                }
            }
            catch (Win32Exception error)
            {
                Status(error.NativeErrorCode == ErrorCancelled ? "ElevationCancelled" : "ElevationFailed", true);
            }
            catch (Exception) { Status("OperationFailed", true); }
            finally { busy = false; RefreshState(); }
        }

        /// <summary>在后台重启当前桌面的资源管理器，并显示桌面是否已恢复。</summary>
        private async Task RestartExplorerAsync()
        {
            busy = true;
            SyncButtons();
            Status("RestartingExplorer", false);
            try
            {
                bool ready = await Task.Run(() => DesktopExplorer.Restart());
                Status(ready ? "ExplorerReady" : "ExplorerRestartFailed", !ready);
            }
            catch (Win32Exception) { Status("ExplorerRestartFailed", true); }
            catch (InvalidOperationException) { Status("ExplorerRestartFailed", true); }
            finally { busy = false; RefreshState(); }
        }

        /// <summary>以普通提示或错误样式显示对应的本地化消息。</summary>
        private void Status(string key, bool error)
        {
            TextBlock status = Find<TextBlock>("Status");
            SetText(status, key);
            status.Foreground = (Brush)Window.FindResource(error ? "ErrorText" : "MutedText");
        }
    }

    internal static class ShellVisuals
    {
        internal const uint FolderIconId = 3;
        internal const uint LinkIconId = 29;
        private const uint ReturnIconHandle = 0x100;
        private const uint ReturnSystemIconIndex = 0x4000;
        private const uint ComMultithreaded = 0;
        private const uint ComApartmentThreaded = 2;
        private const int ExtraLargeImageList = 2;
        private const uint TransparentImage = 1;
        private static readonly Guid ImageListInterface = new Guid("46EB5926-582E-4017-9FDF-E8998DAA0950");
        private const uint AssociationsChanged = 0x08000000;
        private const uint FlushWithoutWaiting = 0x2000;

        /// <summary>将系统图标复制为 WPF 位图，然后释放原生图标句柄。</summary>
        internal static BitmapSource StockIcon(uint id)
        {
            StockIconInfo info = new StockIconInfo { Size = (uint)Marshal.SizeOf(typeof(StockIconInfo)) };
            return SHGetStockIconInfo(id, ReturnIconHandle, ref info) == 0 ? CopyIcon(info.Icon) : null;
        }

        /// <summary>取 Shell 为文件显示的图标，保留快捷方式指定的图案。</summary>
        internal static BitmapSource FileIcon(string path)
        {
            if (!File.Exists(path)) return null;
            // 使用线程已有的单元模式，为 Shell 初始化 COM。
            uint apartment = Thread.CurrentThread.GetApartmentState() == ApartmentState.STA ? ComApartmentThreaded : ComMultithreaded;
            Marshal.ThrowExceptionForHR(CoInitializeEx(IntPtr.Zero, apartment));
            try
            {
                FileIconInfo info;
                IntPtr systemList = SHGetFileInfo(path, 0, out info, (uint)Marshal.SizeOf(typeof(FileIconInfo)), ReturnSystemIconIndex);
                if (systemList == IntPtr.Zero) return null;

                // 直接读取基础图标，不附加快捷方式箭头等 Shell 标记。
                Guid interfaceId = ImageListInterface;
                IntPtr largeList;
                if (SHGetImageList(ExtraLargeImageList, ref interfaceId, out largeList) == 0 && largeList != IntPtr.Zero)
                {
                    try
                    {
                        IntPtr icon = ImageList_GetIcon(largeList, info.IconIndex, TransparentImage);
                        if (icon != IntPtr.Zero) return CopyIcon(icon);
                    }
                    finally { Marshal.Release(largeList); }
                }
                return CopyIcon(ImageList_GetIcon(systemList, info.IconIndex, TransparentImage));
            }
            finally { CoUninitialize(); }
        }

        /// <summary>复制图标像素并释放原生句柄。</summary>
        private static BitmapSource CopyIcon(IntPtr icon)
        {
            if (icon == IntPtr.Zero) return null;
            try
            {
                BitmapSource image = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                image.Freeze();
                return image;
            }
            finally { DestroyIcon(icon); }
        }

        /// <summary>通知 Windows Shell 刷新图标缓存，无需阻塞界面等待。</summary>
        internal static void Refresh()
        {
            SHChangeNotify(AssociationsChanged, FlushWithoutWaiting, IntPtr.Zero, IntPtr.Zero);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct StockIconInfo
        {
            internal uint Size;
            internal IntPtr Icon;
            internal int SystemImageIndex;
            internal int IconIndex;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string Path;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct FileIconInfo
        {
            internal IntPtr Icon;
            internal int IconIndex;
            internal uint Attributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string DisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] internal string TypeName;
        }

        [DllImport("ole32.dll")]
        private static extern int CoInitializeEx(IntPtr reserved, uint apartment);

        [DllImport("ole32.dll")]
        private static extern void CoUninitialize();

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SHGetFileInfo(string path, uint attributes, out FileIconInfo info, uint size, uint flags);

        [DllImport("shell32.dll")]
        private static extern int SHGetImageList(int size, ref Guid interfaceId, out IntPtr imageList);

        [DllImport("comctl32.dll", ExactSpelling = true)]
        private static extern IntPtr ImageList_GetIcon(IntPtr imageList, int index, uint flags);

        /// <summary>向 Windows Shell 请求指定的系统图标。</summary>
        [DllImport("shell32.dll")]
        private static extern int SHGetStockIconInfo(uint id, uint flags, ref StockIconInfo info);

        /// <summary>向 Shell 发送更改通知。</summary>
        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(uint eventId, uint flags, IntPtr first, IntPtr second);

        /// <summary>释放当前进程持有的原生图标句柄。</summary>
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyIcon(IntPtr icon);
    }
}
