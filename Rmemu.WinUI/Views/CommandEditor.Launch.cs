using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using Rmemu.Workspace;
using System;
using System.IO;
using static Rmemu.WinUI.Texts;

namespace Rmemu.WinUI.Views;

internal static partial class CommandEditor
{
    private static Expander Launcher(XamlRoot root, CommandEditorSession session, TextBox title, TextBox command)
    {
        var file = Field(Pick("程序或文件", "Program or file"), "", @"C:\Tools\Editor.exe");
        var args = Field(Pick("参数", "Arguments"), session.SuggestedArguments, "\"%1\"");
        var directory = Field(Pick("工作目录", "Working directory"), "", Pick("默认使用程序所在文件夹", "Use the program folder by default"));
        var picker = new Button { Content = Pick("选择文件…", "Browse…") };
        var shell = new CheckBox { Content = Pick("使用 ShellExecute", "Use ShellExecute"), IsChecked = false };
        var verb = new ComboBox { Header = Pick("操作", "Verb"), ItemsSource = CommandEditorSession.Verbs, SelectedIndex = 0 };
        var style = new ComboBox
        {
            Header = Pick("窗口显示方式", "Window style"), HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[]
            {
                Pick("0 · 隐藏", "0 · Hidden"), Pick("1 · 正常", "1 · Normal"), Pick("2 · 最小化", "2 · Minimized"),
                Pick("3 · 最大化", "3 · Maximized"), Pick("4 · 显示但不激活", "4 · Show without activation"),
                Pick("5 · 显示", "5 · Show"), Pick("6 · 最小化当前窗口", "6 · Minimize"),
                Pick("7 · 最小化但不激活", "7 · Minimize without activation"), Pick("8 · 不激活", "8 · No activation"),
                Pick("9 · 还原", "9 · Restore"), Pick("10 · 系统默认", "10 · System default")
            }, SelectedIndex = 1
        };
        var advanced = new StackPanel { Spacing = 6, Visibility = Visibility.Collapsed };
        advanced.Children.Add(verb);
        advanced.Children.Add(style);
        advanced.Children.Add(directory);
        advanced.Children.Add(Detail(Pick("使用旧版 mshta / VBScript 模板，系统策略可能阻止运行。runas 会在使用菜单时请求管理员权限。",
            "Uses the legacy mshta / VBScript template. Policy may block it. The runas verb requests elevation when you use the menu.")));
        var status = Detail("");
        var apply = new Button { Content = Pick("填入命令行", "Fill command line"), IsEnabled = false };
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(file);
        panel.Children.Add(picker);
        panel.Children.Add(args);
        panel.Children.Add(shell);
        panel.Children.Add(advanced);
        panel.Children.Add(apply);
        panel.Children.Add(status);
        var expander = new Expander
        {
            Header = Pick("构建命令行", "Build a command line"), Content = panel,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        shell.Click += (_, _) => advanced.Visibility = shell.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        file.TextChanged += (_, _) => apply.IsEnabled = !string.IsNullOrWhiteSpace(file.Text) && !file.Text.Contains('"');
        picker.Click += async (_, _) =>
        {
            picker.IsEnabled = false;
            try
            {
                var open = new FileOpenPicker(root.ContentIslandEnvironment.AppWindowId);
                open.FileTypeFilter.Add("*");
                var selection = await open.PickSingleFileAsync();
                if(selection != null && picker.IsLoaded) file.Text = selection.Path;
            }
            catch(Exception ex) { status.Text = ex.Message; }
            finally { picker.IsEnabled = true; }
        };
        apply.Click += (_, _) =>
        {
            try
            {
                string source = file.Text.Trim();
                command.Text = shell.IsChecked == true ? CommandEditorSession.ShellExecuteCommand(source, args.Text,
                    (string)verb.SelectedItem, style.SelectedIndex, string.IsNullOrWhiteSpace(directory.Text) ? null : directory.Text)
                    : $"\"{source}\"" + (args.Text.Length == 0 ? "" : " " + args.Text);
                if(string.IsNullOrWhiteSpace(title.Text)) title.Text = Path.GetFileNameWithoutExtension(source);
                status.Text = "";
                expander.IsExpanded = false;
                command.Focus(FocusState.Programmatic);
            }
            catch(Exception ex) { status.Text = ex.Message; }
        };
        return expander;
    }
}
