# Rmemu

Windows 右键菜单管理工具。新版使用 .NET 11、WinUI 3 和 Windows Composition，支持拖入文件和文件夹分析菜单来源、全局搜索、菜单编辑、守护和更改记录。完整包保留 Windows Forms 兼容窗口。

## 运行与构建

在 Windows x64 上使用 .NET 11 SDK 构建。WinUI 工程的最低目标为 Windows 10 1809，窗口随显示器 DPI 调整。框架依赖构建需要 .NET 11 Desktop Runtime。

```powershell
dotnet build Rmemu.sln -c Release
dotnet run --project Rmemu.WinUI/Rmemu.WinUI.csproj -c Release -p:Platform=x64
```

使用 PowerShell 7 构建内含 .NET 和 Windows App SDK 的自包含包。

```powershell
pwsh -NoProfile -File build/publish-winui.ps1
```

保留整个输出目录，包括运行时、XBF、PRI、`Views` 和 `Config`。默认运行 `Rmemu.WinUI.exe`。完整包里的 `Rmemu.exe` 也会进入 WinUI。通过「更多 → 切换到兼容窗口」打开旧版，或退出后运行 `Rmenu-Classic.cmd`。单独构建 `Rmemu/Rmemu.csproj` 仍可启动兼容窗口。发布关闭裁剪、单文件和 Native AOT。详见[启动与发布](build/README.md)。

以下命令在 Windows 上执行隔离回归。

```powershell
dotnet run --project tests/Rmemu.Regression -c Release
```

该验证在临时目录及独立 HKCU 注册表项中运行，覆盖只读绑定、启停与值类型恢复、ShellEx 移动、外部修改冲突、每用户菜单项、守护还原、跨进程恢复；结束后删除自己的数据。

在普通权限的交互桌面上，先检查兼容窗口，再分别检查完整发布包的 WinUI 页面及双入口互斥。将 `$package` 指向刚才脚本输出的实际目录。

```powershell
dotnet run --project tests/Rmemu.DesktopChecks -c Release -- --output artifacts/full-review
pwsh -File tests/Rmemu.WinUI.DesktopChecks/check.ps1 -ApplicationDir $package
pwsh -File tests/Rmemu.WinUI.DesktopChecks/entries.ps1 -ApplicationDir $package
```

这需要 Windows 交互式桌面。不会执行真实菜单删除、任意命令、UAC 或资源管理器重启；报告会逐项说明未覆盖部分，不能把这些排除项当作已通过。

两个窗口共用 `Config\Theme.ini`、语言和字典。WinUI 提供跟随系统、浅色、深色主题。关闭系统动画或启用高对比度后会跳过页面及开关过渡。

## 第一次使用

1. 在概览点击「选择文件」或「选择文件夹」，也可以一次拖入多个对象。菜单分析会标出与几个所选对象有关。
2. 选择左侧「菜单管理」，再从页面上方切换文件、文件夹、桌面与空白处、新建、发送到及更多位置。
3. 搜索名称、命令或来源，也可按启用 / 停用状态筛选。点击项目查看来源，再使用开关启停。
4. 点击条目查看来源、子菜单和可用操作。对能验证的普通静态命令，可编辑文字、命令与图标。建议优先停用。删除登记需要再次确认，已启用的自动备份失败时会停止删除。
5. 在「修改记录与撤销」查看变更。支持恢复的操作会保存快照；撤销会核对当前注册表状态，发现外部修改时拒绝覆盖。
6. 菜单未更新时，从「更多」重启资源管理器。会先提示可能关闭文件夹窗口、影响文件操作，确认后才执行。
7. 打开「守护」建立基线。监测开启时每 30 秒检查一次。可还原的注册表差异会列出目标，文件内容差异供核对。WinUI 的自动还原需要本次会话单独确认。
8. 在「设置」开启「显示高级工具」，可查看增强菜单、详细编辑、拖放、公共引用、屏蔽列表和 IE 菜单。

**文件型菜单**　WinUI 可在普通用户权限下切换符合条件的「发送到」和 Win+X 项的隐藏属性，并按原文件身份撤销。快捷方式内容编辑、Win+X 排序与分组管理仍由兼容窗口提供，可从对应页面的文件夹按钮进入。

「文件夹」包括外壳文件夹对象，「目录」指磁盘上的普通目录，「目录背景」是文件夹窗口的空白区域。一个文件的最终右键菜单可能由多个分类共同组成；来源定位并不执行第三方处理程序，也不是 Explorer 最终菜单的完整模拟器。

使用 `Ctrl+O` 选择文件、`Ctrl+F` 搜索、`F5` 刷新、`Ctrl+Z` 确认撤销最近一项可恢复操作、`Alt+←` 返回、`Esc` 清空搜索。文本编辑框内的 `Ctrl+Z` 保留为文本撤销。

## Windows 11 现代菜单

「设置」里的「Windows 11：始终显示完整右键菜单（经典菜单）」可一键在经典（完整）菜单与 Windows 11 新菜单之间切换（写入用户级注册表，可撤销），切换后需重启资源管理器生效。

现代扩展页面读取当前用户应用包注册与真实的 `AppxManifest.xml`，识别 `windows.fileExplorerContextMenus` 声明；同时检查常用菜单位置的 `ExplorerCommandHandler` 注册。可查看包 / 提供程序、文件类型、CLSID 和清单 / 注册位置，不加载或执行第三方 COM 处理程序。

### 可管理范围

- 传统 Shell / ShellEx 项仍使用原有注册表机制管理。
- 对符合条件的非打包 COM 扩展，可使用系统 Shell Extensions Blocked 列表管理；实际是否被 Explorer 采纳取决于系统与扩展实现。
- 打包扩展提供来源诊断，不能把普通注册表黑名单当作所有 MSIX 菜单的可靠开关。不会修改应用包清单、注销整个应用或伪造已经停用。
- 无权限读取的包和扫描限制会在页面报告。扫描结果不等于当前文件完整可见菜单；动态条件仍由 Explorer 和扩展决定。

## 配置与恢复

优先使用程序目录中可写的 `Config`。目录不存在或不可写时使用 `%AppData%\Rmemu\Config`。主题、菜单字典、守护基线、备份和历史保存在本地。管理员的恢复记录使用独立的受保护目录。升级前请保留原 `Config`，不要将个人数据拷入对外分发包。

两个随包入口都可读取原有注册表日志。记录文件属性操作后，日志会使用 v2 格式。需返回旧界面时请使用同包兼容窗口，旧安装的 v1 程序无法读取 v2 日志。

浏览菜单不会更改注册表所有权。程序沿用启动者权限。管理系统级项目可从「更多 → 以管理员身份重新打开」请求 Windows 授权。受保护或有存储层冲突的项目可能仍为只读。WinUI 新建普通命令写入当前用户，保存时显示具体路径。

更新检查可更新字典和已安装语言，手动检查还会读取发布说明。程序不会自行下载或替换当前可执行文件。

## 许可证

本项目以 APACHE2.0NC-1.0 发布（Apache 2.0 条款 + 排除 Anthropic 使用，见 https://github.com/tacticodotai/apache2.0nc），全文见 [LICENSE](LICENSE)。仓库：<https://github.com/iron-water/Rmenu>。
