using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Rmemu.Methods;
using Rmemu.Platform;
using static Rmemu.WinUI.Texts;

namespace Rmemu.WinUI.Views;

public sealed partial class PreferencesView : UserControl
{
    internal event Action PreferencesChanged;
    internal event Action RestartRequested;

    private string currentSection;
    private bool working;
    internal bool IsBusy => working;
    internal string ErrorMessage => Notice.IsOpen && Notice.Severity == InfoBarSeverity.Error ? Notice.Message ?? Notice.Title : null;

    public PreferencesView()
    {
        InitializeComponent();
    }

    internal void ShowSection(string section)
    {
        currentSection = section;
        Notice.IsOpen = false;
        Notice.ActionButton = null;
        PageBody.Children.Clear();
        if (Scroller.IsLoaded) Scroller.ChangeView(null, 0, null, true);
        try
        {
            switch (section)
            {
                case "Settings": BuildSettings(); break;
                case "Languages": BuildLanguages(); break;
                case "Dictionaries": BuildDictionaries(); break;
                case "About": BuildAbout(); break;
                default: throw new ArgumentOutOfRangeException(nameof(section));
            }
        }
        catch (Exception error) { ReportError(error); }
    }

    private void Heading(string text)
    {
        var heading = new TextBlock { Text = text, Style = (Style)Resources["PreferenceHeading"] };
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
        PageBody.Children.Add(heading);
    }

    private TextBlock Caption(string text) => new() { Text = text, Style = (Style)Resources["PreferenceCaption"] };

    private void Card(UIElement content) => PageBody.Children.Add(new Border
    {
        Child = content,
        Style = (Style)Resources["PreferenceCard"]
    });

    // Adapt to the width left by the navigation pane, including a resized or docked window.
    private void Row(string title, FrameworkElement action, string detail = null)
    {
        var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 3 };
        label.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrWhiteSpace(detail)) label.Children.Add(Caption(detail));
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.Children.Add(label);
        grid.Children.Add(action);
        action.VerticalAlignment = VerticalAlignment.Center;
        void ArrangeAction(bool compact)
        {
            Grid.SetColumn(action, compact ? 0 : 1);
            Grid.SetRow(action, compact ? 1 : 0);
            action.HorizontalAlignment = compact ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            action.Margin = compact ? new Thickness(0, 10, 0, 0) : new Thickness(16, 0, 0, 0);
        }
        double threshold = action is ToggleSwitch ? 340 : 540;
        ArrangeAction(ActualWidth < threshold);
        grid.SizeChanged += (_, e) =>
        {
            bool compact = e.NewSize.Width < threshold;
            if (compact != (Grid.GetRow(action) == 1)) ArrangeAction(compact);
            action.MaxWidth = compact ? e.NewSize.Width : e.NewSize.Width * 0.58;
            if (action is StackPanel { Tag: nameof(Actions) } panel)
                panel.Orientation = action.MaxWidth < 300 ? Orientation.Vertical : Orientation.Horizontal;
        };
        Card(grid);
    }

    private static T Named<T>(T control, string label) where T : FrameworkElement
    {
        AutomationProperties.SetName(control, label);
        return control;
    }

    private static StackPanel Actions(params FrameworkElement[] actions)
    {
        var panel = new StackPanel { Tag = nameof(Actions), Spacing = 8, Orientation = Orientation.Horizontal };
        foreach (var action in actions) panel.Children.Add(action);
        return panel;
    }

    private Button Command(string text, Func<Task> execute)
    {
        var button = Named(new Button { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap } }, text);
        button.Click += async (_, _) => await RunAsync(execute);
        return button;
    }

    private Button FolderButton(string title, string path)
    {
        var button = Command(title, () =>
        {
            if (!Directory.Exists(path)) throw new DirectoryNotFoundException(path);
            ExternalProgram.OpenDirectory(path);
            return Task.CompletedTask;
        });
        ToolTipService.SetToolTip(button, path);
        return button;
    }

    private HyperlinkButton Link(string label, string url)
    {
        var button = Named(new HyperlinkButton
        {
            Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap },
            Padding = new Thickness(0, 4, 0, 4)
        }, label);
        ToolTipService.SetToolTip(button, url);
        button.Click += async (_, _) => await RunAsync(() =>
        {
            ExternalProgram.OpenWebUrl(url);
            return Task.CompletedTask;
        });
        return button;
    }

    private static ComboBox Choice(string label, string[] items, int index) => Named(new ComboBox
    {
        ItemsSource = items, SelectedIndex = index, HorizontalAlignment = HorizontalAlignment.Stretch,
        MinWidth = 140, MaxDropDownHeight = 360
    }, label);

    private async Task RunAsync(Func<Task> operation)
    {
        if (working || !IsLoaded) return;
        working = true;
        Notice.IsOpen = false;
        try
        {
            Task pending = operation();
            if (!pending.IsCompleted)
            {
                Scroller.IsEnabled = false;
                Progress.IsIndeterminate = true;
                Progress.Visibility = Visibility.Visible;
            }
            await pending;
        }
        catch (Exception error) { ReportError(error); }
        finally
        {
            Progress.Visibility = Visibility.Collapsed;
            Progress.IsIndeterminate = false;
            Scroller.IsEnabled = true;
            working = false;
        }
    }

    private void ReportError(Exception error) => Report(Pick("操作未完成", "Could not complete the action"),
        error.Message, InfoBarSeverity.Error);

    private void Report(string title, string detail = "", InfoBarSeverity severity = InfoBarSeverity.Success, Button action = null)
    {
        Notice.Title = title;
        Notice.Message = detail;
        Notice.Severity = severity;
        Notice.ActionButton = action;
        Notice.IsOpen = true;
    }

    private async Task<bool> ConfirmAsync(string title, object content, string accept)
    {
        if (!IsLoaded || XamlRoot == null) return false;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = title, Content = content,
            PrimaryButtonText = accept, CloseButtonText = Pick("取消", "Cancel"),
            DefaultButton = ContentDialogButton.Close
        };
        return await dialog.ShowInWindowAsync() == ContentDialogResult.Primary;
    }

    private static void EnsureUpdatesIdle()
    {
        if (Updater.IsUpdating)
            throw new InvalidOperationException(Pick("正在更新字典和语言。请稍后重试。", "Dictionaries and languages are updating. Try again shortly."));
    }

    private void RequestRestart()
    {
        if (RestartRequested == null) throw new InvalidOperationException(Pick("请手动重启 Rmemu。", "Restart Rmemu manually."));
        RestartRequested.Invoke();
    }

    private void BuildAbout()
    {
        Heading(Pick("关于 Rmemu", "About Rmemu"));
        string version = typeof(PreferencesView).Assembly.GetName().Version?.ToString() ?? string.Empty;
        Row(Pick("Windows 右键菜单管理", "Windows context menu manager"),
            Link(Pick("项目主页", "Project home"), AppConfig.GithubRepo),
            $"Rmemu {version}  ·  WinUI 3  ·  {RuntimeInformation.FrameworkDescription}  ·  {RuntimeInformation.ProcessArchitecture}");
        Row(Pick("支持 Windows 10 和 Windows 11", "Supports Windows 10 and Windows 11"),
            Link(Pick("查看发布记录", "View releases"), AppConfig.GithubLatest),
            Pick("查找菜单来源，查看更改记录，撤销受支持的操作。守护可以监视和还原菜单改动。",
                "Find menu sources, review changes and undo supported actions. Guard can monitor and restore your menus."));
        Heading(Pick("许可证", "License"));
        Row("APACHE2.0NC-1.0", Link(Pick("阅读许可证", "Read license"), AppConfig.GithubRepo + "/blob/master/LICENSE"));
    }
}
