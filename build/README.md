# WinUI 3 构建、发布与依赖检查

Windows 10/11 x64，.NET 11 SDK，PowerShell 7。可在有交互桌面的普通用户终端运行：

```powershell
dotnet build Rmemu.sln -c Release
dotnet run --project tests/Rmemu.Regression -c Release
dotnet run --project tests/Rmemu.DesktopChecks -c Release -- --output artifacts/full-review
pwsh -File build/publish-winui.ps1 -OutputDirectory artifacts/publish/check
pwsh -File build/audit-dependencies.ps1 -Package artifacts/publish/check -Report artifacts/dependencies.json
pwsh -File tests/Rmemu.WinUI.DesktopChecks/check.ps1 -ApplicationDir artifacts/publish/check -Language zh-CN
pwsh -File tests/Rmemu.WinUI.DesktopChecks/check.ps1 -ApplicationDir artifacts/publish/check -Language en-US
pwsh -File tests/Rmemu.WinUI.DesktopChecks/entries.ps1 -ApplicationDir artifacts/publish/check
```

发布到**不存在的新目录**。脚本在同卷临时目录发布单个 `Rmemu.exe`、`Rmemu.dll`、`Rmemu.Core.dll`、自包含运行时、PRI、XBF、应用资源及 `Config`，通过产品依赖检查后移动。只运行发布脚本不要求先生成测试工程的资产文件。不要单拷 EXE，勿覆盖运行中的安装。桌面驱动会在普通用户的临时副本中运行，完整矩阵只向本次随机 HKCU 测试键发送两次真实开关动作。发布包入口检查使用另一份临时配置验证单实例和 `--restart-from` 交接。

升级前退出程序，备份完整目录及用户数据，区分出厂资源与个人配置后再合并。出厂的 `pt-BR.ini`、`ru-RU.ini` 存在编码损坏，源码仍保留，暂不随新包部署；不要删除用户修正后的文件。原阿拉伯语词典按 `ar-DZ.ini` 分发。新版本可读 v1 注册表记录、v2 文件属性记录和 v3 快捷方式批操作。旧程序不识别 v3。降级前另存当前日志与配置，不能只覆盖 EXE，也不能假定换回旧程序会撤销系统变动。

依赖设计、检查范围和许可说明见 [依赖审计](dependencies.md)。
