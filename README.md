# 快捷方式箭头

在 Windows 10 或 11 上双击 `ShortcutArrow.exe` 即可运行。程序使用 Windows 自带的 .NET Framework，无需安装。

界面支持简体中文和英文。右上角可切换「跟随系统」「中文」和「English」，切换即时生效，并为当前 Windows 用户记住选择。跟随系统时，中文显示语言使用简体中文，其余语言回退到英文。

- **应用图片**。选择或拖入一张图片，查看预览后再应用。图片会等比缩放到快捷方式图标的左下角，保留透明度。
- **隐藏小箭头**。用全透明叠加图标隐藏原来的箭头。
- **恢复 Windows 默认**。清除快捷方式箭头的覆盖设置，显示 Windows 内置的小箭头。
- **重启资源管理器**。重新加载当前桌面和任务栏，使新的箭头设置生效。已打开的文件夹窗口可能关闭。若任务栏未恢复，可按 Ctrl+Shift+Esc 打开任务管理器并运行 `explorer.exe`。

同一 Windows 用户和登录会话中只打开一个窗口。再次启动程序会唤起已有窗口，并恢复最小化状态。

支持 PNG、JPG、BMP、GIF、TIFF 和 ICO。其他位图格式取决于 Windows 已安装的解码器。动画取第一帧。

应用时会请求管理员权限，更改影响这台电脑上的所有用户。如果桌面图标没有及时更新，可注销 Windows 后重新登录。生成的 ICO 保存在 `%ProgramFiles%\ShortcutArrowTool`，应用后可以移动或删除原图片。恢复 Windows 默认后，这些 ICO 会留在该目录中。

如需从源码重新编译，在本目录执行 `pwsh -File .\build.ps1`，生成的程序位于 `bin/ShortcutArrow.exe`。也可以通过 `-OutputName` 指定输出路径，相对路径以项目根目录为基准，所需目录会自动创建。

源码按职责组织，构建脚本会自动收集 `src` 下的 C# 文件。

```text
ShortcutArrow/
├─ build.ps1              构建入口
├─ README.md
├─ src/
│  ├─ Program.cs          程序入口
│  ├─ UI/                 窗口逻辑和 XAML 布局
│  ├─ Localization/       语言选择和中英文文案
│  ├─ Imaging/            图片处理和 ICO 编码
│  ├─ Windows/            系统设置、提权、单实例和资源管理器操作
│  └─ Properties/         应用程序清单
└─ bin/                   构建产物
```

界面文案集中在 `src/Localization/Strings.en.xaml` 和 `src/Localization/Strings.zh.xaml`。缺少中文翻译的条目会显示英文。
