# Rmemu

Rmemu manages Windows context menus. The default desktop interface uses .NET 11, WinUI 3 and Windows Composition. Drop files or folders onto the window to inspect their menu registrations. Search the current list or the catalog, inspect a source, then review the scope before changing it. The [Chinese guide](README.md) describes the complete workflow.

## Build and run

On Windows x64 with the .NET 11 SDK and PowerShell 7, use the following commands.

```powershell
dotnet build Rmemu.sln -c Release
dotnet run --project Rmemu.WinUI/Rmemu.WinUI.csproj -c Release -p:Platform=x64
dotnet run --project tests/Rmemu.Regression -c Release
pwsh -NoProfile -File build/publish-winui.ps1
```

Distribute the entire self-contained package, including `Views`, `Config`, XBF and PRI files. Start `Rmemu.WinUI.exe`. The bundled `Rmemu.exe` forwards to WinUI by default. To use the Windows Forms compatibility window, choose **More → Switch to compatibility window** or exit and run `Rmenu-Classic.cmd`. See [launch and packaging](build/README.md).

## Editing and recovery

Both hosts use the same settings, dictionaries and per-privilege journal. Start with **Disable** when possible. Verified actions support undo, including changes to the Hidden attribute of eligible SendTo and Win+X items. Undo stops on conflicting changes. Shortcut editing, Win+X group management and reordering remain in the compatibility window. When the journal contains file operations, use the bundled compatibility window for recovery. Earlier v1-only binaries cannot open the v2 journal.

Create a baseline in Guard to compare registrations and files every 30 seconds while monitoring is enabled. WinUI requires confirmation in the current session for automatic restoration. Review file content differences manually. Enable advanced tools in Settings to view more rules and extension controls.

Package manifests and `ExplorerCommandHandler` registrations identify potential menu sources. Explorer and providers determine actual visibility. Packaged commands are inspection-only. Eligible unpackaged handlers can be blocked for the current user. The scanner does not invoke third-party commands.

Settings use a writable adjacent `Config` or `%AppData%\Rmemu\Config`. Elevated operations have a separate protected recovery store. Update checks can refresh dictionaries and installed languages and display release information. The app never replaces its own executables.

License: APACHE2.0NC-1.0 — see [LICENSE](LICENSE) (https://github.com/tacticodotai/apache2.0nc). Repository: <https://github.com/iron-water/Rmenu>.
