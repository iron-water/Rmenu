using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Rmemu.Workspace;
using System;
using System.Threading.Tasks;
using static Rmemu.WinUI.Texts;

namespace Rmemu.WinUI.Views;

internal static class CommandEditor
{
    internal static bool CanCreate(string scene, string argument) => CommandEditorSession.CanCreate(scene, argument);
    internal static bool CanEdit(MenuEntry entry) => CommandEditorSession.CanEdit(entry);
    internal static Task<bool> CreateAsync(XamlRoot root, string scene, string argument)
        => ShowAsync(root, () => CommandEditorSession.New(scene, argument));
    internal static Task<bool> EditAsync(XamlRoot root, MenuEntry entry)
        => ShowAsync(root, () => CommandEditorSession.Open(entry));

    private static TextBlock Detail(string text) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontSize = 13
    };

    private static TextBox Field(string header, string value, string example)
    {
        var field = new TextBox
        {
            Header = header, Text = value, PlaceholderText = example, TextWrapping = TextWrapping.Wrap,
            IsSpellCheckEnabled = false, IsTextPredictionEnabled = false, MaxHeight = 120
        };
        AutomationProperties.SetName(field, header);
        return field;
    }

    private static Expander Advanced(CommandEditorSession session, Action<CommandEditorOptions> changed)
    {
        var options = session.Options;
        var panel = new StackPanel { Spacing = 6 };
        string heading = Pick("高级选项", "Advanced options");
        var expander = new Expander
        {
            Header = heading, Content = panel, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(expander, heading);
        string unavailable = Pick("只读，保留原值", "Read-only, original value preserved");
        string positionLabel = Pick("菜单位置", "Menu position");
        var position = new ComboBox
        {
            Header = positionLabel, HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[] { Pick("默认", "Default"), Pick("顶部", "Top"), Pick("底部", "Bottom") },
            SelectedIndex = options.Position.HasValue ? (int)options.Position.Value : -1,
            PlaceholderText = unavailable, IsEnabled = options.Position.HasValue
        };
        AutomationProperties.SetName(position, positionLabel);
        position.SelectionChanged += (_, _) =>
        {
            if(position.IsEnabled && position.SelectedIndex >= 0)
                changed(options = options with { Position = (CommandPosition)position.SelectedIndex });
        };
        panel.Children.Add(position);

        void Flag(string label, bool? state, Func<bool, CommandEditorOptions> update, bool locked = false)
        {
            if(!state.HasValue) label += " · " + unavailable;
            var box = new CheckBox
            {
                Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap },
                IsThreeState = !state.HasValue, IsChecked = state, IsEnabled = state.HasValue && !locked,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            AutomationProperties.SetName(box, label);
            box.Click += (_, _) => changed(options = update(box.IsChecked == true));
            panel.Children.Add(box);
        }
        Flag(Pick("仅按住 Shift 时显示", "Show only while Shift is held"), options.OnlyWithShift,
            value => options with { OnlyWithShift = value });
        Flag(Pick("仅在文件资源管理器中显示", "Show only in File Explorer"), options.OnlyInExplorer,
            value => options with { OnlyInExplorer = value });
        Flag(Pick("不使用当前文件夹作为工作目录", "Do not use the current folder as the working directory"),
            options.NoWorkingDirectory, value => options with { NoWorkingDirectory = value });
        Flag(session.IsNew ? Pick("新命令不会成为双击默认操作", "New commands cannot become the default double-click action")
            : Pick("不作为双击默认操作", "Never use as the default double-click action"),
            options.NeverDefault, value => options with { NeverDefault = value }, session.IsNew);
        Flag(Pick("禁用时显示为灰色", "Show disabled commands in gray"), options.ShowAsDisabledIfHidden,
            value => options with { ShowAsDisabledIfHidden = value });
        Flag(Pick("在命令前加分隔线", "Add a separator before the command"), options.SeparatorBefore,
            value => options with { SeparatorBefore = value });
        Flag(Pick("在命令后加分隔线", "Add a separator after the command"), options.SeparatorAfter,
            value => options with { SeparatorAfter = value });
        Flag(Pick("显示管理员盾牌图标", "Show the administrator shield icon"), options.HasLUAShield,
            value => options with { HasLUAShield = value });
        panel.Children.Add(Detail(Pick("自定义图标优先于盾牌。盾牌仅用于显示，不会改变运行权限。",
            "A custom icon takes precedence. The shield does not change how the command runs.")));
        return expander;
    }

    private static async Task<bool> ShowAsync(XamlRoot root, Func<CommandEditorSession> open)
    {
        CommandEditorSession session;
        try { session = await Task.Run(open); }
        catch(Exception ex) when(ShellCatalog.IsReadError(ex))
        {
            await new ContentDialog
            {
                XamlRoot = root, Title = Pick("无法编辑此菜单项", "This menu item cannot be edited"),
                Content = Detail(ex.Message), CloseButtonText = Pick("关闭", "Close")
            }.ShowInWindowAsync();
            return false;
        }

        var title = Field(Pick("菜单文字", "Menu text"), session.Fields.Title, Pick("输入菜单文字", "Enter a label"));
        var command = Field(Pick("命令行", "Command line"), session.Fields.Command, "\"C:\\Tools\\Editor.exe\" \"%1\"");
        var icon = Field(Pick("图标（可选）", "Icon (optional)"), session.Fields.Icon, @"C:\Tools\Editor.exe,0");
        var notice = new InfoBar { IsClosable = false, Severity = InfoBarSeverity.Error };
        string scope = session.PerUser ? Pick("仅当前用户", "Current user only") : Pick("所有用户", "All users");
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(Detail(scope + "\n" + session.StoragePath));
        content.Children.Add(title);
        content.Children.Add(command);
        content.Children.Add(Detail(Pick("请给含空格的路径加引号。用 \"%1\" 表示选中项，用 \"%V\" 表示当前目录。保存时不会运行命令。",
            "Quote paths containing spaces. Use \"%1\" for the selection or \"%V\" for the current folder. Saving does not run the command.")));
        content.Children.Add(icon);
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = session.IsNew ? Pick("新建右键命令", "New context menu command") : Pick("编辑右键命令", "Edit context menu command"),
            Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            PrimaryButtonText = session.IsNew ? Pick("新建", "Create") : Pick("保存", "Save"),
            IsPrimaryButtonEnabled = false,
            CloseButtonText = Pick("取消", "Cancel")
        };
        CommandFields Input() => new(title.Text, icon.Text, command.Text);
        void ShowMessage(string message)
        {
            notice.Message = message ?? "";
            notice.IsOpen = message != null;
        }
        var options = session.Options;
        void Validate()
        {
            CommandFields input = Input();
            string reason = input.ValidationError();
            ShowMessage(reason);
            dialog.IsPrimaryButtonEnabled = reason == null && (input != session.Fields || options != session.Options);
        }
        var advanced = Advanced(session, value => { options = value; Validate(); });
        content.Children.Add(advanced);
        content.Children.Add(notice);
        title.TextChanged += (_, _) => Validate();
        icon.TextChanged += (_, _) => Validate();
        command.TextChanged += (_, _) => Validate();
        bool changed = false;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                CommandFields input = Input();
                var selected = options;
                title.IsEnabled = command.IsEnabled = icon.IsEnabled = advanced.IsEnabled = false;
                changed = await Task.Run(() => session.Save(input, selected));
            }
            catch(Exception ex)
            {
                args.Cancel = true;
                ShowMessage(ex.Message);
            }
            finally
            {
                title.IsEnabled = command.IsEnabled = icon.IsEnabled = advanced.IsEnabled = true;
                deferral.Complete();
            }
        };
        await dialog.ShowInWindowAsync();
        return changed;
    }
}
