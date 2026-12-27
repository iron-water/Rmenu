using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Rmemu.Workspace;
using System;
using System.Threading.Tasks;
using static Rmemu.WinUI.Texts;

namespace Rmemu.WinUI.Views;

internal static class ShellNewEditor
{
    internal static async Task<bool> CreateAsync(XamlRoot root)
    {
        var extension = new TextBox
        {
            Header = Pick("文件扩展名", "File extension"), PlaceholderText = ".txt",
            IsSpellCheckEnabled = false, IsTextPredictionEnabled = false
        };
        AutomationProperties.SetName(extension, (string)extension.Header);
        var preview = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, Visibility = Visibility.Collapsed };
        var error = new InfoBar { IsClosable = false, Severity = InfoBarSeverity.Error };
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(new TextBlock
        {
            Text = Pick("在资源管理器的“新建”菜单中添加空白文件模板。仅对当前用户生效，保留现有文件关联。",
                "Add a blank file template to File Explorer’s New menu for the current user. Existing file associations are preserved."),
            TextWrapping = TextWrapping.Wrap
        });
        content.Children.Add(extension);
        var useTemplate = new CheckBox { IsChecked = true, Content = Pick("优先使用内置模板（若有）", "Use a built-in template when available") };
        content.Children.Add(useTemplate);
        content.Children.Add(preview);
        content.Children.Add(error);
        string check = Pick("检查扩展名", "Check extension");
        var dialog = new ContentDialog
        {
            XamlRoot = root, Title = Pick("添加空白文件模板", "Add blank file template"),
            Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            PrimaryButtonText = check, IsPrimaryButtonEnabled = false, CloseButtonText = Pick("取消", "Cancel")
        };
        ShellNewRegistration pending = null;
        bool created = false;
        void Reset()
        {
            pending = null;
            preview.Visibility = Visibility.Collapsed;
            dialog.PrimaryButtonText = check;
            dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(extension.Text);
            error.IsOpen = false;
        }
        extension.TextChanged += (_, _) => Reset();
        useTemplate.Click += (_, _) => Reset();
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                extension.IsEnabled = useTemplate.IsEnabled = false;
                if(pending == null)
                {
                    args.Cancel = true;
                    string input = extension.Text;
                    bool useData = useTemplate.IsChecked == true;
                    var inspected = await Task.Run(() => ShellNewRegistration.Inspect(input, useData));
                    if(extension.Text != input) return;
                    pending = inspected;
                    preview.Text = $"{pending.Title} ({pending.Extension})\nProgID · {pending.ProgId}\n{pending.StoragePath}\n\n" +
                        (pending.TemplateLength > 0
                            ? Pick($"写入内置模板 Data（{pending.TemplateLength} 字节）。不下载文件。可在操作历史中撤销。",
                                $"Write the embedded Data template ({pending.TemplateLength} bytes). No download. Undo is available in History.")
                            : Pick("将添加 NullFile 空字符串。新文件大小为 0 字节，可在修改记录中撤销此操作。",
                                "NullFile will be an empty string. New files will be zero bytes. You can undo this in Change history."));
                    preview.Visibility = Visibility.Visible;
                    dialog.PrimaryButtonText = Pick("添加模板", "Add template");
                    error.IsOpen = false;
                }
                else created = await Task.Run(pending.Create);
            }
            catch(Exception exception)
            {
                args.Cancel = true;
                Reset();
                error.Message = exception.Message;
                error.IsOpen = true;
            }
            finally
            {
                extension.IsEnabled = useTemplate.IsEnabled = true;
                deferral.Complete();
            }
        };
        await dialog.ShowInWindowAsync();
        return created;
    }
}
