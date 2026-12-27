# Rmenu · Windows x64

## 启动与切换

- 双击 `Rmemu.WinUI.exe` 打开新版。完整发布包里的 `Rmemu.exe` 默认也会打开新版。
- 在新版选择“切换到兼容窗口”，或先退出应用，再双击 `Rmenu-Classic.cmd`。启动器只运行同目录的 `Rmemu.exe --classic`，忽略外部参数。也可直接运行这条命令。要切回新版，先退出经典版，再打开 `Rmemu.WinUI.exe`。
- 两个入口共用同目录的 `Config`。要让不同副本的配置彼此独立，请将每份完整发布包放在单独的可写目录中，并保留可写的 `Config`。若该目录缺失或不可写，应用会回退到 `%APPDATA%\Rmemu\Config`，多个副本可能共用配置。即使配置独立，编辑右键菜单仍会更改 Windows 系统设置。

- 两个入口共用同一权限级别的更改记录。含文件属性更改的 v2 记录需要同包入口读取。请勿用更早的 v1 程序覆盖新版配置。程序调试符号不放进分发目录。

## Launch and switch

- Open `Rmemu.WinUI.exe` for WinUI. In the full package, `Rmemu.exe` also opens WinUI by default.
- Select **Switch to compatibility window** in WinUI, or exit the app and double-click `Rmenu-Classic.cmd`. The launcher runs only the adjacent `Rmemu.exe --classic` and ignores extra arguments. You can also run that command directly. To return to WinUI, exit Classic and open `Rmemu.WinUI.exe`.
- Both apps share the adjacent `Config` folder. For separate settings, keep each complete copy in its own writable folder with a writable `Config`. If `Config` is missing or read-only, copies may share `%APPDATA%\Rmemu\Config`. Changes to Windows context menus still affect the system.

- Both entry points share the journal for their privilege level. Use the bundled apps for v2 journals containing file attribute changes. Keep older v1-only binaries away from the new configuration. Debug symbols remain outside the distribution directory.

## 本机构建与发布 / Build and publish locally

在 Windows x64 上使用本机 .NET 11 SDK 和 PowerShell 7，从仓库根目录运行以下命令。发布脚本将自包含包写入 `artifacts\publish\winui-x64-<时间戳>`，也可用 `-OutputDirectory` 指定尚不存在的目录。请保留整个输出目录，包括 XBF 子目录。

Run these commands from the repository root on Windows x64 with the local .NET 11 SDK and PowerShell 7. The script publishes a self-contained package to `artifacts\publish\winui-x64-<timestamp>`. Use `-OutputDirectory` to specify a new directory. Keep the whole output tree, including XBF subfolders.

```powershell
dotnet build Rmemu.sln -c Release
pwsh -File .\build\publish-winui.ps1
```
