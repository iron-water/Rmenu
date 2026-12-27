using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Rmemu.Workspace;
using System;
using System.Threading.Tasks;
using static Rmemu.WinUI.Texts;

namespace Rmemu.WinUI.Views;

internal static partial class CommandEditor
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
        if(!session.IsChild) panel.Children.Add(position);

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
        if(!session.IsChild)
        {
            Flag(Pick("仅按住 Shift 时显示", "Show only while Shift is held"), options.OnlyWithShift,
                value => options with { OnlyWithShift = value });
            Flag(Pick("仅在文件资源管理器中显示", "Show only in File Explorer"), options.OnlyInExplorer,
                value => options with { OnlyInExplorer = value });
        }
        Flag(Pick("不使用当前文件夹作为工作目录", "Do not use the current folder as the working directory"),
            options.NoWorkingDirectory, value => options with { NoWorkingDirectory = value });
        if(!session.IsChild) Flag(session.IsNew ? Pick("新命令不会成为双击默认操作", "New commands cannot become the default double-click action")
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

    private static string DescribeOptions(CommandEditorOptions original, CommandEditorOptions desired)
    {
        var changes = new System.Collections.Generic.List<string>();
        if(original.Position != desired.Position) changes.Add(desired.Position switch
        {
            CommandPosition.Top => Pick("移到顶部", "Move to top"),
            CommandPosition.Bottom => Pick("移到底部", "Move to bottom"),
            _ => Pick("恢复默认位置", "Use default position")
        });
        void Add(string name, bool? from, bool? to)
        {
            if(from != to) changes.Add(name + " · " + (to == true ? Pick("开", "On") : Pick("关", "Off")));
        }
        Add(Pick("仅 Shift", "Shift only"), original.OnlyWithShift, desired.OnlyWithShift);
        Add(Pick("仅资源管理器", "Explorer only"), original.OnlyInExplorer, desired.OnlyInExplorer);
        Add(Pick("禁用工作目录", "No working directory"), original.NoWorkingDirectory, desired.NoWorkingDirectory);
        Add(Pick("不作为默认操作", "Never default"), original.NeverDefault, desired.NeverDefault);
        Add(Pick("盾牌图标", "Shield icon"), original.HasLUAShield, desired.HasLUAShield);
        Add(Pick("禁用时灰显", "Show disabled in gray"), original.ShowAsDisabledIfHidden, desired.ShowAsDisabledIfHidden);
        Add(Pick("命令前分隔线", "Separator before"), original.SeparatorBefore, desired.SeparatorBefore);
        Add(Pick("命令后分隔线", "Separator after"), original.SeparatorAfter, desired.SeparatorAfter);
        return string.Join("\n", changes);
    }

    internal static async Task<bool> ShowAsync(XamlRoot root, Func<CommandEditorSession> open, Func<bool> current = null)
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
        if(current?.Invoke() == false) return false;
        var notice = new InfoBar { IsClosable = false, Severity = InfoBarSeverity.Error };
        var submenu = new CheckBox { Content = Pick("新建为子菜单", "Create as a submenu"), IsChecked = session.IsSubmenu };
        var launch = new StackPanel { Spacing = 8 };
        string scope = session.PerUser ? Pick("仅当前用户", "Current user only") : Pick("所有用户", "All users");
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(Detail(scope + "\n" + session.StoragePath));
        content.Children.Add(title);
        if(session.CanCreateSubmenu) content.Children.Add(submenu);
        if(!session.IsSubmenu)
        {
            launch.Children.Add(command);
            launch.Children.Add(Detail(Pick("请给含空格的路径加引号。用 \"%1\" 表示选中项，用 \"%V\" 表示当前目录。保存时不会运行命令。",
                "Quote paths containing spaces. Use \"%1\" for the selection or \"%V\" for the current folder. Saving does not run the command.")));
            launch.Children.Add(Launcher(root, session, title, command));
            content.Children.Add(launch);
        }
        content.Children.Add(icon);
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = session.IsSubmenu ? Pick("子菜单属性", "Submenu properties")
                : session.IsNew ? Pick("新建右键命令", "New context menu command") : Pick("编辑右键命令", "Edit context menu command"),
            Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            PrimaryButtonText = Pick("检查更改", "Review changes"), DefaultButton = ContentDialogButton.Close,
            IsPrimaryButtonEnabled = false,
            CloseButtonText = Pick("取消", "Cancel")
        };
        CommandFields Input() => new(title.Text, icon.Text, submenu.IsChecked == true ? "" : command.Text);
        void ShowMessage(string message)
        {
            notice.Message = message ?? "";
            notice.IsOpen = message != null;
        }
        var options = session.Options;
        void Validate()
        {
            CommandFields input = Input();
            string reason = input.ValidationError(submenu.IsChecked == true);
            ShowMessage(reason);
            dialog.IsPrimaryButtonEnabled = reason == null && (input != session.Fields || options != session.Options);
        }
        var advanced = Advanced(session, value => { options = value; Validate(); });
        content.Children.Add(advanced);
        content.Children.Add(notice);
        title.TextChanged += (_, _) => Validate();
        icon.TextChanged += (_, _) => Validate();
        command.TextChanged += (_, _) => Validate();
        submenu.Click += (_, _) =>
        {
            launch.Visibility = submenu.IsChecked == true ? Visibility.Collapsed : Visibility.Visible;
            Validate();
        };
        if(await dialog.ShowInWindowAsync() != ContentDialogResult.Primary || current?.Invoke() == false) return false;
        var input = Input();
        bool group = submenu.IsChecked == true;
        string text = group ? Pick("子菜单", "Submenu") : input.Command;
        if(input.Icon.Length > 0) text += "\n" + input.Icon;
        else if(session.Fields.Icon.Length > 0) text += "\n" + Pick("移除自定义图标", "Remove custom icon");
        if(options != session.Options) text += "\n\n" + DescribeOptions(session.Options, options);
        string hint = group && session.IsNew
            ? Pick("创建后，在菜单项详情中添加子项或公共引用。", "Open the new submenu’s details to add commands or references.")
            : Pick("可在操作历史中撤销，保存时不会运行命令。", "You can undo this in History. Saving does not run the command.");
        var confirm = new ContentDialog
        {
            XamlRoot = root, Title = input.Title,
            Content = new ScrollViewer { MaxHeight = 400, Content = Detail($"{text}\n\n{scope}\n{session.StoragePath}\n\n{hint}") },
            PrimaryButtonText = session.IsNew ? Pick("确认新建", "Confirm creation") : Pick("确认保存", "Confirm changes"),
            CloseButtonText = Pick("取消", "Cancel"), DefaultButton = ContentDialogButton.Close
        };
        if(await confirm.ShowInWindowAsync() != ContentDialogResult.Primary || current?.Invoke() == false) return false;
        return await Task.Run(() => session.Save(input, options, group));
    }
}
