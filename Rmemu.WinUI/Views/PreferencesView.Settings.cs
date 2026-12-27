using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rmemu.Methods;
using Rmemu.Platform;
using Rmemu.Workspace;
using UAWebClient = Rmemu.Ui.UAWebClient;
using static Rmemu.WinUI.Texts;

namespace Rmemu.WinUI.Views;

public sealed partial class PreferencesView
{
    private void BuildSettings()
    {
        Heading(Pick("显示", "Display"));
        ThemeRow();
        Toggle(Pick("窗口置顶", "Always on top"), () => AppConfig.TopMost, value => AppConfig.TopMost = value);
        Toggle(Pick("显示高级工具", "Show advanced tools"), () => AppConfig.ShowAdvancedTools,
            value => AppConfig.ShowAdvancedTools = value,
            Pick("包括增强菜单、详细编辑、软件规则和屏蔽列表。", "Includes enhanced menus, detailed editing, rules and the blocked list."));
        Toggle(Pick("显示完整文件路径", "Show full file paths"),
            () => AppConfig.ShowFilePath, value => AppConfig.ShowFilePath = value,
            Pick("在菜单列表的详细信息中显示。兼容窗口在鼠标悬停时显示。",
                "Shown in menu list details here and on hover in the compatibility window."));
        Toggle(Pick("隐藏已禁用的菜单项", "Hide disabled items"),
            () => AppConfig.HideDisabledItems, value => AppConfig.HideDisabledItems = value);
        Toggle(Pick("隐藏公共引用中的系统菜单", "Hide system items in the command store"),
            () => AppConfig.HideSysStoreItems, value => AppConfig.HideSysStoreItems = value);

        Heading(Pick("菜单和工具", "Menus and tools"));
        if (Win11MenuMode.IsWindows11)
            Toggle(Pick("始终显示完整右键菜单", "Always show the full context menu"),
                () => Win11MenuMode.ClassicMenuEnabled, SetClassicMenu,
                Pick("使用 Windows 11 经典菜单。重启资源管理器后生效。", "Use the classic menu on Windows 11. Restart File Explorer to apply."),
                ConfirmClassicMenuAsync);
        Toggle(Pick("保护“打开”菜单项", "Protect the Open menu item"),
            () => AppConfig.ProtectOpenItem, value => AppConfig.ProtectOpenItem = value);

        Heading(Pick("备份和存储", "Backup and storage"));
        Toggle(Pick("删除菜单时自动备份注册表", "Back up the registry when deleting menus"),
            () => AppConfig.AutoBackup, value => AppConfig.AutoBackup = value);
        Row(Pick("备份目录", "Backups"), FolderButton(Pick("打开备份目录", "Open backups"), AppConfig.BackupDir), AppConfig.BackupDir);
        string location = Pick("配置和数据文件", "Configuration and data");
        var directory = SettingChoice(location, [Pick("用户目录 (AppData)", "AppData"), Pick("程序目录", "Program folder")],
            () => AppConfig.SaveToAppDir ? 1 : 0, ChangeDirectoryAsync);
        Row(location, Actions(directory, FolderButton(Pick("打开目录", "Open folder"), AppConfig.ConfigDir)), AppConfig.ConfigDir);

        Heading(Pick("字典与语言更新", "Dictionary and language updates"));
        int[] days = [7, 30, 90, -1];
        string frequency = Pick("自动检查", "Check automatically");
        var schedule = SettingChoice(frequency,
            [Pick("每周", "Weekly"), Pick("每月", "Monthly"), Pick("每季度", "Quarterly"), Pick("从不", "Never")],
            () => Array.IndexOf(days, AppConfig.UpdateFrequency), index =>
            {
                AppConfig.UpdateFrequency = days[index];
                if (AppConfig.UpdateFrequency != days[index]) throw ReadbackError();
                PreferencesChanged?.Invoke();
                return Task.CompletedTask;
            });
        Row(frequency, schedule);
        Row(Pick("更新字典和已安装的语言", "Update dictionaries and installed languages"),
            Command(Pick("立即检查", "Check now"), CheckUpdatesAsync),
            Pick("同时查看发布说明。程序文件不会被替换。", "Also check release notes. The application files stay unchanged."));

        Heading(Pick("来源定位与搜索", "Source locations and search"));
        Toggle(Pick("在新窗口中打开注册表编辑器", "Open Registry Editor in a new window"),
            () => AppConfig.OpenMoreRegedit, value => AppConfig.OpenMoreRegedit = value);
        Toggle(Pick("在新窗口中打开文件资源管理器", "Open File Explorer in a new window"),
            () => AppConfig.OpenMoreExplorer, value => AppConfig.OpenMoreExplorer = value);
        EngineRow();
        Heading(Pick("兼容窗口", "Compatibility window"));
        Toggle(Pick("允许调整 Win + X 菜单顺序", "Allow reordering the Win + X menu"),
            () => AppConfig.WinXSortable, value => AppConfig.WinXSortable = value);
    }

    private void ThemeRow()
    {
        string label = Pick("应用主题", "App theme");
        string[] modes = ["System", "Light", "Dark"];
        int selected = Array.IndexOf(modes, ThemePreference.Read());
        var theme = SettingChoice(label, [Pick("跟随系统", "Use system setting"), Pick("浅色", "Light"), Pick("深色", "Dark")],
            () => selected, index =>
            {
                if (!ThemePreference.Write(modes[index])) throw ReadbackError();
                selected = index;
                PreferencesChanged?.Invoke();
                return Task.CompletedTask;
            });
        Row(label, theme, Pick("与兼容窗口共用。", "Shared with the compatibility window."));
    }

    private static IOException ReadbackError() => new(Pick("读取到的值与保存的设置不符。", "The saved setting could not be verified."));

    private void Toggle(string label, Func<bool> read, Action<bool> write, string detail = null,
        Func<bool, Task<bool>> confirm = null)
    {
        // Bind after assigning the initial state. Reverting a failed write must not call the setter again.
        var toggle = Named(new ToggleSwitch
        {
            IsOn = read(), OnContent = Pick("开", "On"), OffContent = Pick("关", "Off"), MinWidth = 90
        }, label);
        toggle.Toggled += async (_, _) =>
        {
            if (!toggle.IsLoaded || working) return;
            bool requested = toggle.IsOn;
            await RunAsync(async () =>
            {
                bool actual = !requested;
                try
                {
                    actual = read();
                    if (requested == actual) return;
                    if (confirm != null)
                    {
                        // Keep showing the persisted state while the confirmation dialog is open.
                        toggle.IsOn = actual;
                        bool accepted = await confirm(requested);
                        actual = read();
                        if (!accepted || !toggle.IsLoaded || actual == requested) return;
                    }
                    write(requested);
                    actual = read();
                    if (actual != requested) throw ReadbackError();
                    PreferencesChanged?.Invoke();
                }
                finally { toggle.IsOn = actual; }
            });
        };
        Row(label, toggle, detail);
    }

    private ComboBox SettingChoice(string label, string[] items, Func<int> read, Func<int, Task> change)
    {
        var choice = Choice(label, items, read());
        choice.SelectionChanged += async (_, _) =>
        {
            int index = choice.SelectedIndex;
            if (!choice.IsLoaded || working || index < 0 || index == read()) return;
            await RunAsync(async () =>
            {
                try { await change(index); }
                finally { choice.SelectedIndex = read(); }
            });
        };
        return choice;
    }

    private Task<bool> ConfirmClassicMenuAsync(bool enabled) => ConfirmAsync(
        enabled ? Pick("启用经典右键菜单？", "Enable the classic context menu?")
                : Pick("恢复 Windows 11 默认菜单？", "Restore the default Windows 11 menu?"),
        Pick("将修改当前用户的注册表设置，可在更改记录中撤销。资源管理器不会自动重启。",
            "This changes the current user's registry settings. You can undo it in History. File Explorer will not restart automatically."),
        enabled ? Pick("启用", "Enable") : Pick("恢复默认", "Restore default"));

    private void SetClassicMenu(bool enabled)
    {
        if (!Win11MenuMode.SetClassicMenu(enabled, out string error)) throw new IOException(error);
        Report(Pick("经典菜单设置已更改", "Classic menu preference saved"),
            Pick("重启资源管理器后生效。", "Restart File Explorer to apply."), InfoBarSeverity.Informational,
            Command(Pick("重启资源管理器", "Restart File Explorer"), async () =>
            {
                if (!await ConfirmAsync(Pick("重启资源管理器？", "Restart File Explorer?"),
                    Pick("这会关闭资源管理器窗口并中断文件操作。请先保存工作。", "This closes Explorer windows and can interrupt file operations. Save your work first."),
                    Pick("重启", "Restart"))) return;
                await Task.Run(ExternalProgram.RestartExplorer);
                Report(Pick("已请求重启资源管理器", "File Explorer restart requested"));
            }));
    }

    private void EngineRow()
    {
        var engines = AppConfig.EngineUrlsDic.ToArray();
        string title = Pick("网页搜索引擎", "Web search engine");
        int Selected()
        {
            int index = Array.FindIndex(engines, entry => entry.Value == AppConfig.EngineUrl);
            return index < 0 ? engines.Length : index;
        }
        var choice = SettingChoice(title, engines.Select(entry => entry.Key).Append(Pick("自定义", "Custom")).ToArray(),
            Selected, index => SetEngineAsync(index < engines.Length ? engines[index].Value : null));
        var edit = Command(Pick("自定义地址", "Edit URL"), async () =>
        {
            await SetEngineAsync(null);
            choice.SelectedIndex = Selected();
        });
        Row(title, Actions(choice, edit));
    }

    private async Task SetEngineAsync(string url)
    {
        if (url == null)
        {
            var input = new TextBox
            {
                Text = AppConfig.EngineUrl, Header = Pick("用 %s 表示搜索词", "Use %s for the search term"),
                PlaceholderText = "https://www.bing.com/search?q=%s", IsSpellCheckEnabled = false
            };
            if (!await ConfirmAsync(Pick("自定义搜索引擎", "Custom search engine"), input, Pick("保存", "Save"))) return;
            url = input.Text.Trim();
            if (!MenuWorkspace.TrySearchAddress(url, "query", out _))
                throw new InvalidDataException(Pick("请输入含 %s 的 HTTP 或 HTTPS 网址。", "Enter an HTTP or HTTPS URL containing %s."));
        }
        if (url == AppConfig.EngineUrl) return;
        AppConfig.EngineUrl = url;
        if (AppConfig.EngineUrl != url) throw ReadbackError();
        PreferencesChanged?.Invoke();
    }

    private static bool WebAddress(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) && !string.IsNullOrEmpty(uri.Host) && uri.UserInfo.Length == 0;

    private async Task CheckUpdatesAsync()
    {
        EnsureUpdatesIdle();
        var files = Task.Run(() => Updater.TryUpdateFiles(out string error) ? null : error ?? Pick("部分文件未更新", "Some files could not be updated"));
        var release = Task.Run(() =>
        {
            using var client = new UAWebClient();
            return client.GetWebJsonToXml(AppConfig.GithubLatestApi)?.DocumentElement;
        });
        await Task.WhenAll(files, release);
        if (files.Result == null) PreferencesChanged?.Invoke();
        string result = files.Result ?? Pick("字典和语言文件已更新。重启 Rmemu 后使用新内容。", "Dictionaries and languages updated. Restart Rmemu to load them.");
        string tag = release.Result?.SelectSingleNode("tag_name")?.InnerText;
        string notes = release.Result?.SelectSingleNode("body")?.InnerText;
        string title = string.IsNullOrWhiteSpace(tag) ? Pick("无法读取最新版本", "Latest release unavailable") : Pick("最新版本 ", "Latest release ") + tag;
        if (currentSection != "Settings" || !IsLoaded) return;
        var summary = new StackPanel { Spacing = 12 };
        summary.Children.Add(new TextBlock { Text = result, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        if (!string.IsNullOrWhiteSpace(notes)) summary.Children.Add(new ScrollViewer
        {
            MaxHeight = 240,
            Content = new TextBlock { Text = notes, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true }
        });
        summary.Children.Add(new HyperlinkButton { Content = Pick("在 GitHub 查看发布页", "View release on GitHub"), NavigateUri = new Uri(AppConfig.GithubLatest) });
        var dialog = new ContentDialog
        {
            Title = title, Content = summary, XamlRoot = XamlRoot,
            CloseButtonText = Pick("关闭", "Close"), DefaultButton = ContentDialogButton.Close
        };
        if (files.Result == null) dialog.PrimaryButtonText = Pick("重启 Rmemu", "Restart Rmemu");
        if (await dialog.ShowInWindowAsync() == ContentDialogResult.Primary) RequestRestart();
    }
}
