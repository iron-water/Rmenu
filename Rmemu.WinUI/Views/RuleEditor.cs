using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Rmemu.Workspace;
using System;
using System.Globalization;
using System.Threading.Tasks;
using static Rmemu.WinUI.Texts;

namespace Rmemu.WinUI.Views;

internal static class RuleEditor
{
    internal static async Task<bool> EditAsync(XamlRoot root, MenuEntry entry)
    {
        RuleCatalog.EditorInfo info = RuleCatalog.GetEditor(entry);
        var input = new TextBox
        {
            Header = info.Minimum.HasValue ? Pick("整数", "Integer") : Pick("文本", "Text"),
            Text = info.Value,
            IsSpellCheckEnabled = false,
            IsTextPredictionEnabled = false,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 140
        };
        AutomationProperties.SetName(input, entry.Title);
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(new TextBlock { Text = entry.Subtitle, TextWrapping = TextWrapping.Wrap });
        content.Children.Add(input);
        Button reset = null;
        if(info.Minimum.HasValue)
        {
            string range = Pick($"范围为 {info.Minimum} 至 {info.Maximum}", $"Range from {info.Minimum} to {info.Maximum}");
            content.Children.Add(new TextBlock { Text = range, TextWrapping = TextWrapping.Wrap });
            AutomationProperties.SetHelpText(input, range);
            reset = new Button { Content = Pick($"使用默认值 {info.DefaultValue}", $"Use default value {info.DefaultValue}") };
            reset.Click += (_, _) => input.Text = info.DefaultValue.Value.ToString(CultureInfo.InvariantCulture);
            content.Children.Add(reset);
        }
        content.Children.Add(new TextBlock
        {
            Text = entry.Source, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontSize = 12, Opacity = 0.8
        });
        var notice = new InfoBar { IsClosable = false, Severity = InfoBarSeverity.Error };
        content.Children.Add(notice);
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = entry.Title,
            Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            PrimaryButtonText = Pick("保存", "Save"),
            CloseButtonText = Pick("取消", "Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false
        };

        void Validate()
        {
            bool valid = info.Accepts(input.Text);
            notice.Message = valid ? string.Empty : Pick("请输入范围内的整数。", "Enter an integer within the allowed range.");
            notice.IsOpen = !valid;
            dialog.IsPrimaryButtonEnabled = valid && input.Text != info.Value;
        }
        input.TextChanged += (_, _) => Validate();
        Validate();
        bool changed = false;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            string requested = input.Text;
            if(!info.Accepts(requested)) { args.Cancel = true; Validate(); return; }
            var deferral = args.GetDeferral();
            try
            {
                input.IsEnabled = false;
                if(reset != null) reset.IsEnabled = false;
                changed = await Task.Run(() => RuleCatalog.Save(entry, requested));
            }
            catch(Exception error)
            {
                args.Cancel = true;
                notice.Message = error.Message;
                notice.IsOpen = true;
            }
            finally
            {
                input.IsEnabled = true;
                if(reset != null) reset.IsEnabled = true;
                deferral.Complete();
            }
        };
        await dialog.ShowInWindowAsync();
        return changed;
    }
}
