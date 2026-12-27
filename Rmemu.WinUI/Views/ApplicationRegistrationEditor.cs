using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using Rmemu.Workspace;
using System;
using System.IO;
using System.Threading.Tasks;
using static Rmemu.WinUI.Texts;

namespace Rmemu.WinUI.Views;

internal static class ApplicationRegistrationEditor
{
    private static TextBlock Detail(string text) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontSize = 13
    };

    internal static async Task<bool> CreateAsync(XamlRoot root, string scene)
    {
        if(scene is not ("OpenWith" or "IE")) return false;
        bool program = scene == "OpenWith";
        string heading = program ? Pick("添加打开方式", "Add an Open with app") : Pick("添加 IE 菜单项", "Add an IE menu item");
        string advice = program
            ? Pick("选择受信任的本机 EXE 文件。只传递选中的文件，不添加额外参数，也不更改默认应用。",
                "Choose a trusted local EXE. The app receives only the selected file. Your default app stays unchanged.")
            : Pick("仅支持本机 HTM 或 HTML 文件。日后点击菜单时，IE 可能运行页面中的脚本。请只选择可信文件。",
                "Choose a trusted local HTM or HTML file. IE may run the page’s scripts when the menu item is used.");
        string cancel = Pick("取消", "Cancel");
        string name = program ? Pick("应用名称", "App name") : Pick("菜单文字", "Menu text");
        var label = new TextBox { Header = name, IsSpellCheckEnabled = false, IsTextPredictionEnabled = false };
        AutomationProperties.SetName(label, name);
        var file = Detail("");
        var notice = new InfoBar { Severity = InfoBarSeverity.Error, IsClosable = false };
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(Detail(advice));
        content.Children.Add(file);
        content.Children.Add(label);
        content.Children.Add(notice);
        var dialog = new ContentDialog
        {
            XamlRoot = root, Title = heading,
            Content = new ScrollViewer { Content = content, MaxHeight = 420 },
            PrimaryButtonText = Pick("检查更改", "Review changes"), IsPrimaryButtonEnabled = false,
            SecondaryButtonText = Pick("选择文件…", "Choose file…"), CloseButtonText = cancel,
            DefaultButton = ContentDialogButton.Close
        };
        string path = null;
        ApplicationRegistration proposal = null;
        void Validate()
        {
            notice.IsOpen = false;
            dialog.IsPrimaryButtonEnabled = path != null && !string.IsNullOrWhiteSpace(label.Text);
        }
        label.TextChanged += (_, _) => Validate();
        dialog.SecondaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            args.Cancel = true;
            try
            {
                var picker = new FileOpenPicker(root.ContentIslandEnvironment.AppWindowId);
                picker.FileTypeFilter.Add(program ? ".exe" : ".htm");
                if(!program) picker.FileTypeFilter.Add(".html");
                var selected = await picker.PickSingleFileAsync();
                if(selected == null) return;
                if(string.IsNullOrWhiteSpace(label.Text) || label.Text == Path.GetFileNameWithoutExtension(path))
                    label.Text = Path.GetFileNameWithoutExtension(selected.Path);
                path = file.Text = selected.Path;
                Validate();
            }
            catch(Exception ex) { notice.Message = ex.Message; notice.IsOpen = true; }
            finally { deferral.Complete(); }
        };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                label.IsEnabled = dialog.IsSecondaryButtonEnabled = false;
                string title = label.Text;
                string selected = path;
                proposal = await Task.Run(() => ApplicationRegistration.Prepare(scene, title, selected));
            }
            catch(Exception ex)
            {
                args.Cancel = true;
                notice.Message = ex.Message;
                notice.IsOpen = true;
            }
            finally
            {
                label.IsEnabled = dialog.IsSecondaryButtonEnabled = true;
                deferral.Complete();
            }
        };
        if(await dialog.ShowInWindowAsync() != ContentDialogResult.Primary || proposal == null) return false;

        string detail = program ? Pick("打开命令", "Open command") : Pick("本机页面", "Local page");
        string scope = Pick("仅当前用户。保存不会启动程序或打开页面，可在操作历史中撤销。",
            "Current user only. Saving does not launch the program or open the page. You can undo it in History.");
        var confirm = new ContentDialog
        {
            XamlRoot = root, Title = heading,
            Content = new ScrollViewer
            {
                MaxHeight = 420,
                Content = Detail($"{proposal.Title}\n\n{detail}\n{proposal.Value}\n\n{proposal.StoragePath}\n\n{advice}\n\n{scope}")
            },
            PrimaryButtonText = Pick("确认添加", "Confirm addition"), CloseButtonText = cancel,
            DefaultButton = ContentDialogButton.Close
        };
        bool confirmed = await confirm.ShowInWindowAsync() == ContentDialogResult.Primary;
        return await Task.Run(() => proposal.Commit(confirmed));
    }
}
