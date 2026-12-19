# Rmemu

A Windows context menu manager built with .NET 11 Windows Forms. It provides Fluent-style task navigation, light / dark / system appearance, current-list search and status filters, source inspection, persistent change history with undoable writes, Windows 11 modern extension diagnostics, and an anti-tamper guard for the menu registry. See [中文使用说明](README.md) for the full workflow and support boundaries.

Guard: open “Guard” in the left navigation and create a baseline once. Every 30 seconds Rmemu compares the 16 context-menu registry roots (plus SendTo / WinX files) against that baseline; added, changed or removed items are reported on the home card and can be restored in one click. Restores go through the same undoable change history. Advanced tools (enhanced menus / detailed edit / rules / blocked list / IE) are hidden by default; enable “Show advanced tools” in Settings. Menu items that exist only for the current user (`HKCU\Software\Classes`) can be disabled, renamed and deleted without administrator rights; new items fall back to the current-user store when the machine-wide store is not writable.

```powershell
dotnet build Rmemu.sln -c Release
dotnet run --project Rmemu/Rmemu.csproj
dotnet publish Rmemu/Rmemu.csproj -c Release -r win-x64 --self-contained true -o artifacts/publish/win-x64
```

The SDK is required to build. Framework-dependent builds require the .NET 11 Desktop Runtime; the self-contained publication includes it. Distribute the full publish directory including `Config`. WinForms Native AOT and trimming are not supported publication modes and are disabled.

Use the home page to select a file and locate relevant menu categories. Select a location, search by name, command or source, inspect an entry, then toggle it. The application reads back the actual state. Supported registry changes have persistent snapshots; undo refuses to overwrite a state changed externally. Deletions also record a snapshot and can be undone from the change history.

Modern extension diagnostics read actual package manifests and `ExplorerCommandHandler` registrations without loading third-party handlers. Packaged entries are inspection-only; eligible unpackaged in-process COM handlers can be blocked for the current user. Provider and Windows behavior may vary. Coverage warnings are shown. The scanner does not claim to simulate Explorer's final menu.

The application starts with standard user permissions. Use the More menu to reopen with administrator permission when needed. Browsing does not take registry ownership. Explorer restart asks for confirmation because it can close folder windows or affect file operations. The app never downloads or replaces its own executable; “Check for updates” only inspects and opens this repository's release page.

Theme preferences, dictionaries, the guard baseline and recovery data are local to the portable `Config` directory or `%AppData%\Rmemu\Config`.

License: APACHE2.0NC-1.0 — see [LICENSE](LICENSE) (https://github.com/tacticodotai/apache2.0nc). Repository: <https://github.com/iron-water/Rmenu>.
