using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;
using Rmemu.Methods;
using Rmemu.Platform;
using static Rmemu.WinUI.Texts;
using Templates = Rmemu.Properties.Resources;

namespace Rmemu.WinUI.Views;

public sealed partial class PreferencesView
{
    private sealed record DictionaryTemplate(string Title, string Name, string Description, Func<string> Read, string Root = null);
    private readonly Dictionary<string, string> dictionaryDrafts = new(StringComparer.OrdinalIgnoreCase);

    private void BuildDictionaries()
    {
        DictionaryTemplate[] templates =
        [
            new(Pick("程序语言", "App language"), AppConfig.ZH_CNINI,
                Pick("界面文字和提示。", "Interface text and prompts."), () => Templates.AppLanguageDic),
            new(Pick("GUID 名称与图标", "GUID names and icons"), AppConfig.GUIDINFOSDICINI,
                Pick("用 GUID 标识 Shell 扩展的菜单名称和图标。", "Names and icons for shell extensions identified by GUID."), () => Templates.GuidInfosDic),
            new(Pick("详细编辑", "Detailed editing"), AppConfig.DETAILEDEDITDICXML,
                Pick("系统和应用菜单的设置规则。", "Rules for system and app menu settings."), () => Templates.DetailedEditDic, "Data"),
            new(Pick("增强菜单", "Enhanced menus"), AppConfig.ENHANCEMENUSICXML,
                Pick("可添加到不同位置的菜单命令。", "Menu commands available at different locations."), () => Templates.EnhanceMenusDic, "Data"),
            new(Pick("UWP 模块", "UWP items"), AppConfig.UWPMODEITEMSDICXML,
                Pick("各菜单位置的 UWP 扩展。", "UWP extensions by menu location."), () => Templates.UwpModeItemsDic, "Scene")
        ];
        Heading(Pick("字典说明", "Dictionary guide"));
        Row(Pick("用户字典和网络字典", "User and web dictionaries"), FolderButton(Pick("打开字典目录", "Open dictionaries"), AppConfig.DicsDir),
            Pick("自定义规则放在 User 目录。在线更新会替换 Web 目录的内容。语言文件单独保存在 Languages 目录。",
                "Save custom rules in User. Updates replace the files in Web. Language files are stored separately in Languages."));
        Heading(Pick("查看与编辑", "View and edit"));
        Row(Pick("扩展名称和图标", "Extension names and icons"),
            Command(Pick("按 GUID 编辑", "Edit by GUID"), ChooseGuidAsync),
            Pick("使用菜单详情中的 GUID 自定义显示名称和图标。", "Use a GUID from menu details to customize its name and icon."));
        string label = Pick("字典类型", "Dictionary");
        var selection = Choice(label, templates.Select(item => item.Title).ToArray(), 0);
        Row(label, selection);
        string sourceTitle = Pick("来源", "Source");
        var source = Named(new ComboBox { MinWidth = 140 }, sourceTitle);
        Row(sourceTitle, source);
        var panel = new StackPanel { Spacing = 10 };
        var description = Caption("");
        var preview = Named(new TextBox
        {
            IsReadOnly = true, IsSpellCheckEnabled = false, IsTextPredictionEnabled = false,
            FontFamily = new FontFamily("Consolas"), TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true, Height = 340, FontSize = 13
        }, Pick("字典内容", "Dictionary contents"));
        ScrollViewer.SetVerticalScrollBarVisibility(preview, ScrollBarVisibility.Auto);
        DictionaryTemplate selected = null;
        string key = null;
        bool loading = false;
        var edit = Named(new ToggleSwitch
        {
            OnContent = Pick("编辑副本", "Edit a copy"), OffContent = Pick("只读", "Read only")
        }, Pick("编辑字典副本", "Edit a copy of the dictionary"));
        edit.Toggled += (_, _) => preview.IsReadOnly = !edit.IsOn;
        var save = Command(Pick("另存为", "Save as"), async () =>
        {
            string directory = selected.Name == AppConfig.ZH_CNINI ? AppConfig.LangsDir : AppConfig.UserDicsDir;
            await SaveTextAsync(directory, selected.Name, preview.Text, selected.Root);
        });
        preview.TextChanging += (_, _) =>
        {
            if (!loading && !preview.IsReadOnly && key != null) dictionaryDrafts[key] = preview.Text;
        };
        var sources = new List<(string Title, string Path)>();
        void ReadSelected()
        {
            int index = source.SelectedIndex;
            if (loading || index < 0 || index >= sources.Count) return;
            loading = true;
            try
            {
                string path = sources[index].Path;
                key = path ?? selected.Name;
                edit.IsOn = false;
                preview.IsReadOnly = true;
                description.Text = selected.Description + "\n" + key;
                bool draft = dictionaryDrafts.TryGetValue(key, out var text);
                string contents = draft ? text : path == null ? selected.Read() : ReadDictionaryFile(path);
                preview.Text = contents;
                preview.Select(0, 0);
                edit.IsEnabled = save.IsEnabled = true;
                if (draft) description.Text += Pick("（草稿）", " (draft)");
            }
            catch (Exception error)
            {
                preview.Text = "";
                edit.IsEnabled = save.IsEnabled = false;
                ReportError(error);
            }
            finally { loading = false; }
        }
        void SelectTemplate()
        {
            if (selection.SelectedIndex < 0) return;
            selected = templates[selection.SelectedIndex];
            sources.Clear();
            sources.Add((Pick("内置模板", "Built-in template"), null));
            void AddFile(string title, string folder)
            {
                if (DictionarySafety.TryResolveContainedFile(folder, selected.Name, out string path) && File.Exists(path)) sources.Add((title, path));
            }
            if (selected.Name == AppConfig.ZH_CNINI) AddFile(Pick("本地语言文件", "Local language file"), AppConfig.LangsDir);
            else
            {
                AddFile(Pick("用户字典", "User dictionary"), AppConfig.UserDicsDir);
                AddFile(Pick("网络字典", "Web dictionary"), AppConfig.WebDicsDir);
            }
            loading = true;
            try
            {
                source.ItemsSource = sources.Select(item => item.Title).ToArray();
                source.SelectedIndex = 0;
                source.IsEnabled = sources.Count > 1;
            }
            finally { loading = false; }
            ReadSelected();
        }
        selection.SelectionChanged += (_, _) => SelectTemplate();
        source.SelectionChanged += (_, _) => ReadSelected();
        panel.Children.Add(description);
        var commands = Actions(edit, save);
        panel.SizeChanged += (_, e) => commands.Orientation = e.NewSize.Width < 290 ? Orientation.Vertical : Orientation.Horizontal;
        panel.Children.Add(commands);
        panel.Children.Add(preview);
        Card(panel);
        SelectTemplate();
    }

    private static string ReadDictionaryFile(string path)
    {
        RejectLink(path);
        if (new FileInfo(path).Length > UAWebClient.DictionarySizeLimit) throw new InvalidDataException(Pick("字典超过 4 MB。", "Dictionary exceeds 4 MB."));
        return File.ReadAllText(path, EncodingType.GetType(path));
    }

    private async Task SaveTextAsync(string directory, string file, string contents, string root)
    {
        contents = contents.ReplaceLineEndings("\r\n");
        if (!UAWebClient.IsValidText(contents))
            throw new InvalidDataException(Pick("内容为空、含空字符或超过 4 MB。", "The text is empty, contains a null character or exceeds 4 MB."));
        string extension = Path.GetExtension(file);
        var picker = new FileSavePicker(XamlRoot.ContentIslandEnvironment.AppWindowId)
        {
            SuggestedStartFolder = directory, SuggestedFileName = Path.GetFileNameWithoutExtension(file),
            DefaultFileExtension = extension
        };
        picker.FileTypeChoices.Add(extension.ToUpperInvariant(), new List<string> { extension });
        var result = await picker.PickSaveFileAsync();
        if (result == null) return;
        string path = result.Path;
        if (!Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Pick("请保留文件扩展名 ", "Keep the file extension ") + extension);
        EnsureUpdatesIdle();
        if (File.Exists(path)) RejectLink(path);
        // The shared writer rejects DTDs, checks the expected XML root and replaces the file atomically.
        if (!await Task.Run(() => UAWebClient.WriteDownloadedText(path, contents, root)))
            throw new InvalidDataException(Pick("XML 无效，或根节点应为 ", "Invalid XML or incorrect root. Expected ") + root);
        if (File.ReadAllText(path, Encoding.Unicode) != contents) throw ReadbackError();
        PreferencesChanged?.Invoke();
        Report(Pick("文件已保存", "File saved"), path);
    }
}
