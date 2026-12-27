using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using System;
using System.Threading.Tasks;
using static Rmemu.WinUI.Texts;

namespace Rmemu.WinUI.Views;

internal static partial class ShortcutEditor
{
    private static TextBlock Detail(string text) => new()
    {
        Text = text ?? "", TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontSize = 13
    };

    private static TextBox Field(string caption, string text = null)
    {
        var field = new TextBox
        {
            Header = caption, Text = text ?? "", IsSpellCheckEnabled = false, IsTextPredictionEnabled = false,
            TextWrapping = TextWrapping.Wrap, MaxHeight = 120
        };
        AutomationProperties.SetName(field, caption);
        return field;
    }

    private static Button Command(string caption)
    {
        var button = new Button
        {
            Content = new TextBlock { Text = caption, TextWrapping = TextWrapping.Wrap },
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(button, caption);
        return button;
    }

    private static Grid Pair(FrameworkElement left, FrameworkElement right)
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(left);
        Grid.SetColumn(right, 1);
        row.Children.Add(right);
        return row;
    }

    private static ContentDialog Dialog(XamlRoot root, string title, UIElement body, string primary = null) => new()
    {
        XamlRoot = root, Title = title,
        Content = new ScrollViewer
        {
            Content = body, MaxHeight = Math.Clamp(root.Size.Height - 180, 120, 520),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        },
        PrimaryButtonText = primary ?? "", DefaultButton = ContentDialogButton.Close,
        CloseButtonText = primary == null ? Pick("关闭", "Close") : Pick("取消", "Cancel")
    };

    private static async Task<string> PickPathAsync(XamlRoot root, bool folder, bool icon)
    {
        var owner = root.ContentIslandEnvironment.AppWindowId;
        if(folder) return (await new FolderPicker(owner).PickSingleFolderAsync())?.Path;
        var picker = new FileOpenPicker(owner);
        if(icon)
        {
            picker.FileTypeFilter.Add(".ico");
            picker.FileTypeFilter.Add(".exe");
            picker.FileTypeFilter.Add(".dll");
        }
        else picker.FileTypeFilter.Add("*");
        return (await picker.PickSingleFileAsync())?.Path;
    }
}
