using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Xml;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using Rmemu.Methods;
using Rmemu.Platform;
using Rmemu.Ui;
using static Rmemu.WinUI.Texts;

namespace Rmemu.WinUI.Views;

public sealed partial class PreferencesView
{
    private sealed record LanguagePack(string Code, string Name, IniReader Text);

    private static string Unescape(string value) => value.Replace("\\r", "\r").Replace("\\n", "\n");

    private static bool LanguageFile(string name, out string path)
    {
        path = null;
        if (string.IsNullOrWhiteSpace(name) || !name.EndsWith(".ini", StringComparison.OrdinalIgnoreCase)
            || !DictionarySafety.TryResolveContainedFile(AppConfig.LangsDir, name, out path)) return false;
        string code = Path.GetFileNameWithoutExtension(name);
        return code.Length != 0 && code.Trim() == code && DictionarySafety.IsSafeKeyName(code)
            && !code.Equals("default", StringComparison.OrdinalIgnoreCase);
    }

    private void BuildLanguages()
    {
        var packs = new List<LanguagePack>
        {
            new("", Pick("跟随系统", "System language") + $" ({CultureInfo.CurrentUICulture.Name})", AppString.DefLangReader),
            new("default", Pick("简体中文（内置）", "简体中文 (built-in)"), AppString.DefLangReader)
        };
        var failed = new List<string>();
        if (Directory.Exists(AppConfig.LangsDir))
        {
            foreach (string file in Directory.EnumerateFiles(AppConfig.LangsDir, "*.ini").Order(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    if (!LanguageFile(Path.GetFileName(file), out string path)) continue;
                    var text = new IniReader(new StringBuilder(ReadDictionaryFile(path)));
                    string code = Path.GetFileNameWithoutExtension(path);
                    string name = text.GetValue("General", "Language");
                    packs.Add(new LanguagePack(code, string.IsNullOrWhiteSpace(name) ? code : name, text));
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
                {
                    failed.Add(Path.GetFileName(file));
                }
            }
        }
        Heading(Pick("显示语言", "Display language"));
        string configured = new IniReader(AppConfig.ConfigIni).GetValue("General", "Language");
        int current = packs.FindIndex(pack => pack.Code.Equals(configured, StringComparison.OrdinalIgnoreCase));
        if (current < 0)
        {
            failed.Add(configured + ".ini");
            current = 0;
        }
        string title = Pick("程序语言", "App language");
        var languages = SettingChoice(title, packs.Select(pack => pack.Name).ToArray(), () => current, index => ApplyLanguageAsync(packs[index]));
        Row(title, languages, Pick("切换后需要重启 Rmemu。", "Restart Rmemu to apply a language change."));
        Row(Pick("安装语言包", "Install a language pack"), Command(Pick("下载语言", "Download language"), DownloadLanguageAsync),
            Pick("从项目的 GitHub 仓库获取可用的语言包。", "Get available languages from the project on GitHub."));
        Row(Pick("本地语言文件", "Local language files"),
            Actions(FolderButton(Pick("打开目录", "Open folder"), AppConfig.LangsDir),
                Command(Pick("刷新", "Refresh"), () => { ShowSection("Languages"); return Task.CompletedTask; })), AppConfig.LangsDir);
        if (failed.Count > 0) Report(Pick("未能读取部分语言文件", "Could not read some language files"), string.Join(", ", failed), InfoBarSeverity.Warning);
        Heading(Pick("翻译", "Translation"));
        TranslationEditor();
        Heading(Pick("翻译贡献者", "Translators"));
        bool any = false;
        foreach (var pack in packs.Skip(2))
        {
            string[] people = Unescape(pack.Text.GetValue("General", "Translator")).ReplaceLineEndings("\n").Split('\n');
            string[] urls = Unescape(pack.Text.GetValue("General", "TranslatorUrl")).ReplaceLineEndings("\n").Split('\n');
            var credits = new StackPanel { Spacing = 4 };
            for (int i = 0; i < people.Length; i++)
            {
                string name = people[i].Trim();
                if (name.Length == 0) continue;
                string url = i < urls.Length ? urls[i].Trim() : null;
                credits.Children.Add(WebAddress(url) ? Link(name, url) : new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap });
            }
            if (credits.Children.Count == 0) continue;
            Row(pack.Name, credits);
            any = true;
        }
        if (!any) Card(Caption(Pick("感谢帮助翻译 Rmemu 的每一位贡献者。", "Thank you to everyone who has helped translate Rmemu.")));
    }

    private async Task ApplyLanguageAsync(LanguagePack pack)
    {
        string prompt = pack.Code.Length == 0 ? "" : Unescape(pack.Text.GetValue("Message", "RestartApp"));
        if (string.IsNullOrWhiteSpace(prompt)) prompt = Pick("重启 Rmemu 后使用新语言。", "Restart Rmemu to use this language.");
        if (!await ConfirmAsync(Pick("切换语言", "Change language"), pack.Name + "\n\n" + prompt,
            Pick("应用并重启", "Apply and restart"))) return;
        if (pack.Code is not ("default" or "") && (!LanguageFile(pack.Code + ".ini", out string path) || !File.Exists(path)))
            throw new FileNotFoundException(pack.Code + ".ini");
        string code = pack.Code.Equals(CultureInfo.CurrentUICulture.Name, StringComparison.OrdinalIgnoreCase) ? "" : pack.Code;
        EnsureUpdatesIdle();
        AppConfig.Language = code;
        // The in-memory language remains the active one until the next process starts.
        if (new IniReader(AppConfig.ConfigIni).GetValue("General", "Language") != code) throw ReadbackError();
        RequestRestart();
    }

    private async Task DownloadLanguageAsync()
    {
        using var client = new UAWebClient();
        var listing = await Task.Run(() => client.GetWebJsonToXml(AppConfig.GithubLangsApi));
        if (currentSection != "Languages" || !IsLoaded) return;
        string[] names = listing?.DocumentElement?.ChildNodes.OfType<XmlElement>()
            .Where(item => item["type"]?.InnerText == "file")
            .Select(item => item["name"]?.InnerText).Where(name => LanguageFile(name, out _))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        if (names == null || names.Length == 0)
        {
            Report(Pick("无法获取语言列表", "Could not load the language list"), Pick("检查网络后重试，或直接从项目主页下载。", "Check your connection or download from the project page."),
                InfoBarSeverity.Warning, OpenWebCommand(AppConfig.GithubRepo + "/tree/master/languages"));
            return;
        }
        string system = CultureInfo.CurrentUICulture.Name + ".ini";
        int initial = Math.Max(0, Array.FindIndex(names, name => name.Equals(system, StringComparison.OrdinalIgnoreCase)));
        string title = Pick("下载语言", "Download language");
        var selection = Choice(title, names, initial);
        if (!await ConfirmAsync(title, selection, Pick("下载", "Download")) || selection.SelectedIndex < 0) return;
        string file = names[selection.SelectedIndex];
        if (!LanguageFile(file, out string path)) throw new InvalidDataException(file);
        if (File.Exists(path) && !await ConfirmAsync(Pick("替换已有语言文件？", "Replace this language file?"),
            path, Pick("替换", "Replace"))) return;
        string address = AppConfig.GithubLangsRawDir + "/" + Uri.EscapeDataString(file);
        string data = await Task.Run(() => client.GetWebString(address));
        if (currentSection != "Languages" || !IsLoaded) return;
        bool invalid = string.IsNullOrWhiteSpace(data) || data.Contains('\0') || Encoding.Unicode.GetByteCount(data) + 2 > DictionarySizeLimit;
        var text = invalid ? null : new IniReader(new StringBuilder(data));
        string language = text?.GetValue("General", "Language");
        if (string.IsNullOrWhiteSpace(language))
        {
            Report(Pick("语言包下载失败或内容无效", "Language pack unavailable or invalid"), file, InfoBarSeverity.Error, OpenWebCommand(address));
            return;
        }
        EnsureUpdatesIdle();
        RejectLink(AppConfig.LangsDir);
        if (File.Exists(path)) RejectLink(path);
        if (!UAWebClient.WriteDownloadedText(path, data)) throw new InvalidDataException(file);
        if (ReadDictionaryFile(path) != data) throw ReadbackError();
        ShowSection("Languages");
        Report(Pick("已安装语言包", "Language pack installed"), language);
        await ApplyLanguageAsync(new LanguagePack(Path.GetFileNameWithoutExtension(file), language, text));
    }

    private Button OpenWebCommand(string address) => Command(Pick("在浏览器中打开", "Open in browser"), () =>
    {
        ExternalProgram.OpenWebUrl(address);
        return Task.CompletedTask;
    });

    private readonly Dictionary<(string Section, string Key), string> translations = new();
    private IniReader reference;
    private string referencePath;

    private void TranslationEditor()
    {
        var editor = new Expander
        {
            Header = Pick("翻译工具", "Translation editor"), HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        PageBody.Children.Add(editor);
        editor.Expanding += (_, _) =>
        {
            if (editor.Content != null) return;
            var form = new StackPanel { Spacing = 10 };
            var defaults = AppString.DefLangReader;
            string sectionLabel = Pick("分组", "Section");
            var section = Choice(sectionLabel, defaults.Sections, 0);
            section.Header = sectionLabel;
            var key = new ComboBox { Header = Pick("词条", "Key"), HorizontalAlignment = HorizontalAlignment.Stretch };
            var original = EditorBox(Pick("原文", "Default text"), true);
            var old = EditorBox(Pick("参考译文", "Previous translation"), true);
            var edit = EditorBox(Pick("新译文", "New translation"), false);
            var source = Caption(referencePath ?? Pick("可选择已有的 INI 文件作为翻译参考。", "Choose an existing INI file for reference."));
            bool filling = false;
            (string Section, string Key) Selected() => (section.SelectedItem as string, key.SelectedItem as string);
            void LoadKey()
            {
                var entry = Selected();
                if (entry.Section == null || entry.Key == null) return;
                filling = true;
                try
                {
                    original.Text = Unescape(defaults.GetValue(entry.Section, entry.Key));
                    old.Text = Unescape(reference?.GetValue(entry.Section, entry.Key) ?? "");
                    edit.Text = translations.TryGetValue(entry, out var value) ? Unescape(value) : old.Text;
                }
                finally { filling = false; }
            }
            void LoadSection()
            {
                if (section.SelectedItem is not string selected) return;
                key.ItemsSource = defaults.GetSectionKeys(selected);
                key.SelectedIndex = 0;
                LoadKey();
            }
            section.SelectionChanged += (_, _) => LoadSection();
            key.SelectionChanged += (_, _) => LoadKey();
            edit.TextChanging += (_, _) =>
            {
                var entry = Selected();
                if (!filling && entry.Section != null && entry.Key != null)
                    translations[entry] = edit.Text.ReplaceLineEndings("\\r\\n");
            };
            LoadSection();
            var browse = Command(Pick("选择参考文件", "Open reference"), async () =>
            {
                var picker = new FileOpenPicker(XamlRoot.ContentIslandEnvironment.AppWindowId) { SuggestedStartFolder = AppConfig.LangsDir };
                picker.FileTypeFilter.Add(".ini");
                var result = await picker.PickSingleFileAsync();
                if (result == null) return;
                if (!Path.GetExtension(result.Path).Equals(".ini", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(result.Path);
                string path = result.Path;
                reference = await Task.Run(() => new IniReader(new StringBuilder(ReadDictionaryFile(path))));
                source.Text = referencePath = path;
                LoadKey();
            });
            var save = Command(Pick("翻译另存为", "Save translation as"), SaveTranslationAsync);
            foreach (var control in new UIElement[] { source, browse, section, key, original, old, edit, save }) form.Children.Add(control);
            editor.Content = form;
        };
    }

    private static TextBox EditorBox(string title, bool readOnly) => new()
    {
        Header = title, IsReadOnly = readOnly, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true,
        MinHeight = 76, MaxHeight = 168, IsSpellCheckEnabled = false
    };

    private async Task SaveTranslationAsync()
    {
        string Value(string section, string key) => translations.TryGetValue((section, key), out var translated)
            ? translated : reference?.GetValue(section, key) ?? "";
        var output = new StringBuilder();
        foreach (string section in AppString.DefLangReader.Sections)
        {
            output.Append('[').Append(section).AppendLine("]");
            foreach (string key in AppString.DefLangReader.GetSectionKeys(section))
                output.Append(key).Append(" = ").AppendLine(Value(section, key));
            output.AppendLine();
        }
        string name = Value("General", "Language").Split(' ')[0] + ".ini";
        if (!LanguageFile(name, out _)) name = "translation.ini";
        await SaveTextAsync(AppConfig.LangsDir, name, output.ToString(), null);
    }
}
