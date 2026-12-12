using System;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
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
        private const int ErrorCancelled = 1223;
        internal readonly Window Window;
        private readonly BitmapSource defaultArrow;
        private ResourceDictionary chineseStrings;
        private BitmapSource selected;
        private OverlayState? currentState;
        private string currentPath;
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
            drop.Drop += (sender, args) =>
            {
                string[] files = args.Data.GetData(DataFormats.FileDrop) as string[];
                if (!busy && files != null && files.Length == 1) LoadImage(files[0]);
                else if (!busy) Status("OneImage", true);
                args.Handled = true;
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

        /// <summary>打开本地化文件选择器，确认后加载图片预览。</summary>
        private void ChooseImage(object sender, RoutedEventArgs args)
        {
            OpenFileDialog dialog = new OpenFileDialog
            {
                Title = (string)Window.FindResource("FileDialogTitle"),
                Filter = string.Format((string)Window.FindResource("FileFilter"), ImageFiles),
                CheckFileExists = true
            };
            if (dialog.ShowDialog(Window) == true) LoadImage(dialog.FileName);
        }

        /// <summary>准备新图片和预览，解码失败时保留上一次有效选择。</summary>
        private void LoadImage(string path)
        {
            try
            {
                BitmapSource picture = OverlayIcon.LoadImage(path);
                BitmapSource preview = OverlayIcon.Render(picture, 96);
                selected = picture;
                Find<Image>("ProposedOverlay").Source = preview;
                Find<Grid>("ProposedEmpty").Visibility = Visibility.Collapsed;
                TextBlock file = Find<TextBlock>("FileLabel");
                file.Text = Path.GetFileName(path);
                file.ToolTip = path;
                Status("ImageReady", false);
            }
            catch (ImageTooLargeException) { Status("ImageTooLarge", true); }
            catch (Exception) { Status("ImageUnreadable", true); }
            SyncButtons();
        }

        /// <summary>重读系统箭头设置并刷新预览，读取失败时禁用修改操作。</summary>
        private void RefreshState()
        {
            try
            {
                currentState = ShellSettings.ReadMachineState(out currentPath);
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
                    SetText(label, "StateDefault");
                    overlay.Source = defaultArrow;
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
            Find<Button>("Restore").IsEnabled = canChange && currentState != OverlayState.Default;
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
                byte[] data = mode == Mode.Restore ? null : OverlayIcon.Encode(mode == Mode.Custom ? selected : null);
                Result result = await Task.Run(() => Elevation.Request(mode, data));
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
        private const uint AssociationsChanged = 0x08000000;
        private const uint FlushWithoutWaiting = 0x2000;

        /// <summary>将系统图标复制为 WPF 位图，然后释放原生图标句柄。</summary>
        internal static BitmapSource StockIcon(uint id)
        {
            StockIconInfo info = new StockIconInfo { Size = (uint)Marshal.SizeOf(typeof(StockIconInfo)) };
            if (SHGetStockIconInfo(id, ReturnIconHandle, ref info) != 0 || info.Icon == IntPtr.Zero) return null;
            try
            {
                BitmapSource image = Imaging.CreateBitmapSourceFromHIcon(info.Icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                image.Freeze();
                return image;
            }
            finally { DestroyIcon(info.Icon); }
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
