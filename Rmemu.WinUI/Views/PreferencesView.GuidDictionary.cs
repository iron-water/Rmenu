using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using Rmemu.Methods;
using Rmemu.Platform;
using Rmemu.Workspace;
using static Rmemu.WinUI.Texts;

namespace Rmemu.WinUI.Views;

public sealed partial class PreferencesView
{
    private async Task ChooseGuidAsync()
    {
        var input = new TextBox { Header = "GUID", MaxLength = 68, IsSpellCheckEnabled = false };
        if (!await ConfirmAsync(Pick("编辑扩展名称和图标", "Edit extension name and icon"), input, Pick("继续", "Continue"))) return;
        if (!Guid.TryParse(input.Text.Trim(), out var id) || id == Guid.Empty)
            throw new InvalidDataException(Pick("请输入有效的 GUID。", "Enter a valid GUID."));
        if (!await EditGuidAsync(XamlRoot, id, null)) return;
        ShowSection("Dictionaries");
        Report(Pick("用户字典已更新", "User dictionary updated"), id.ToString("B"));
    }

    internal static async Task<bool> EditGuidAsync(XamlRoot root, Guid id, string suggestedTitle)
    {
        if (id == Guid.Empty) throw new ArgumentException(nameof(id));
        string path = AppConfig.UserGuidInfosDic;
        string section = id.ToString("D");
        string before = await Task.Run(() => ReadGuidFile(path));
        var entries = new IniReader(new StringBuilder(before ?? ""));
        string oldText = entries.GetValue(section, "Text"), oldIcon = entries.GetValue(section, "Icon");
        var name = new TextBox
        {
            Header = Pick("显示名称", "Display name"), MaxLength = 512,
            Text = oldText.Length > 0 ? oldText : suggestedTitle ?? "", IsSpellCheckEnabled = false
        };
        var icon = new TextBox
        {
            Header = Pick("图标路径和索引（可选）", "Icon path and index (optional)"), IsSpellCheckEnabled = false,
            MaxLength = 2048, Text = oldIcon, PlaceholderText = @"%SystemRoot%\System32\shell32.dll,0"
        };
        var browse = new Button { Content = Pick("选择图标文件", "Choose icon file") };
        var error = new InfoBar { Severity = InfoBarSeverity.Error, IsClosable = false };
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(new TextBlock
        {
            Text = id.ToString("B") + "\n" + Pick("只修改 Rmemu 用户字典，资源管理器中的菜单保持不变。",
                "Only your Rmemu dictionary changes. File Explorer menus stay the same."),
            IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap
        });
        panel.Children.Add(name);
        panel.Children.Add(icon);
        panel.Children.Add(browse);
        panel.Children.Add(error);
        var dialog = new ContentDialog
        {
            XamlRoot = root, Title = Pick("扩展名称和图标", "Extension name and icon"),
            Content = new ScrollViewer { Content = panel }, CloseButtonText = Pick("取消", "Cancel"),
            PrimaryButtonText = Pick("保存", "Save"), DefaultButton = ContentDialogButton.Close
        };
        if (oldText.Length > 0 || oldIcon.Length > 0) dialog.SecondaryButtonText = Pick("恢复默认", "Reset");
        browse.Click += async (_, _) =>
        {
            browse.IsEnabled = false;
            error.IsOpen = false;
            try
            {
                var picker = new FileOpenPicker(root.ContentIslandEnvironment.AppWindowId);
                foreach (string extension in new[] { ".ico", ".dll", ".exe" }) picker.FileTypeFilter.Add(extension);
                if (await picker.PickSingleFileAsync() is { } selection) icon.Text = selection.Path + ",0";
            }
            catch (Exception ex) { error.Message = ex.Message; error.IsOpen = true; }
            finally { browse.IsEnabled = true; }
        };
        dialog.PrimaryButtonClick += (sender, args) =>
        {
            string title = name.Text.Trim(), location = icon.Text.Trim();
            if (title.Length == 0 || title.Any(char.IsControl) || location.Any(char.IsControl))
                error.Message = Pick("请输入单行名称。", "Enter a single-line name.");
            else if (location.Length > 0 && location != oldIcon && !ShellLabels.TryParseIcon(location, out _, out _))
                error.Message = Pick("请使用本地图标文件的完整路径和可选的索引。", "Use a full local icon path and an optional index.");
            else return;
            error.IsOpen = args.Cancel = true;
        };
        var result = await dialog.ShowInWindowAsync();
        if (result == ContentDialogResult.None || WindowDialog.InspectAndDismiss != null) return false;
        bool reset = result == ContentDialogResult.Secondary;
        string text = reset ? "" : name.Text.Trim(), location = reset ? "" : icon.Text.Trim();
        if (text == oldText && location == oldIcon) return false;
        await Task.Run(() => SaveGuidFile(path, section, before, text, location));
        ShellLabels.Invalidate();
        return true;
    }

    private static string ReadGuidFile(string path)
    {
        RejectLink(AppConfig.DicsDir);
        RejectLink(AppConfig.UserDicsDir);
        return File.Exists(path) ? ReadDictionaryFile(path) : null;
    }

    private static void SaveGuidFile(string path, string section, string before, string text, string icon)
    {
        // Edit just the two keys in the selected section. Preserve comments, translations and all other sections.
        var lines = (before ?? "").ReplaceLineEndings("\n").Split('\n').ToList();
        string header = $"[{section}]";
        int start = lines.FindIndex(line => line.Trim().Equals(header, StringComparison.OrdinalIgnoreCase));
        if (start < 0)
        {
            start = lines.Count;
            lines.Add(header);
        }
        int end = lines.FindIndex(start + 1, line => line.TrimStart().StartsWith('['));
        if (end < 0) end = lines.Count;
        for (int i = end - 1; i > start; --i)
        {
            int separator = lines[i].IndexOf('=');
            if (separator < 0) continue;
            string key = lines[i][..separator].Trim();
            if (key.Equals("Text", StringComparison.OrdinalIgnoreCase) || key.Equals("Icon", StringComparison.OrdinalIgnoreCase))
                lines.RemoveAt(i);
        }
        if (icon.Length > 0) lines.Insert(start + 1, "Icon = " + icon);
        if (text.Length > 0) lines.Insert(start + 1, "Text = " + text);
        string contents = string.Join("\r\n", lines);
        var check = new IniReader(new StringBuilder(contents));
        if (check.GetValue(section, "Text") != text || check.GetValue(section, "Icon") != icon || !UAWebClient.IsValidText(contents))
            throw ReadbackError();
        if (ReadGuidFile(path) != before) throw new IOException(Pick("字典已被更改，请重新打开。", "The dictionary changed. Reopen the editor."));
        if (!UAWebClient.WriteDownloadedText(path, contents) || ReadGuidFile(path) != contents) throw ReadbackError();
    }
}
