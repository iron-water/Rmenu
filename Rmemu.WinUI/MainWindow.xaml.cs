using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Rmemu.Methods;
using Rmemu.Platform;
using Rmemu.WinUI.Views;
using Rmemu.Workspace;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics;
using Windows.System;
using Windows.UI.ViewManagement;
using static Rmemu.WinUI.Texts;

namespace Rmemu.WinUI;

public sealed partial class MainWindow : Window
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    private readonly PageLifetime pages = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly Stack<MenuRequest> history = new();
    private readonly Dictionary<string, Route> routes = Route.All().ToDictionary(r => r.Id);
    private readonly Dictionary<string, NavigationViewItem> groups = new();
    private readonly ProtectionView protection = new();
    private readonly PreferencesView preferences = new();
    private readonly UISettings uiSettings = new();
    private readonly AccessibilitySettings accessibility = new();
    private readonly bool checking;
    private MenuRequest current;
    private PageLifetime.Visit visit;
    private IReadOnlyList<MenuEntry> snapshot = Array.Empty<MenuEntry>();
    private IReadOnlyList<MenuEntry> visibleRows = Array.Empty<MenuEntry>();
    private CancellationTokenSource filterCancellation;
    private string[] selection = Array.Empty<string>();
    private int cardColumns;
    private bool binding, working, restarting, ready;
    private string lastLoadError;
    private bool Busy => working || protection.IsBusy || preferences.IsBusy;
    private static Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    public MainWindow(string[] args)
    {
        checking = IsCheckHost(args);
        InitializeComponent();
        ApplyTheme();
        Root.ActualThemeChanged += (_, _) => ApplyCaptionTheme();
        Nav.DisplayModeChanged += (_, _) => LayoutHeader();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(Caption);
        if(MicaController.IsSupported())
        {
            SystemBackdrop = new MicaBackdrop();
            BackdropFallback.Visibility = Visibility.Collapsed;
        }
        ApplyCaptionTheme();
        if(AppWindow.Presenter is OverlappedPresenter presenter) presenter.IsAlwaysOnTop = !checking && AppConfig.TopMost;
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var size = AppConfig.MainFormSize;
        // AppWindow accepts physical pixels. Config stores a previously restored physical size.
        double scale = Math.Max(1, GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96d);
        int Pixels(int dip) => (int)Math.Round(scale * dip);
        int width = Math.Min(area.Width, Math.Max(Pixels(420), size.IsEmpty || checking ? Pixels(1130) : size.Width));
        int height = Math.Min(area.Height, Math.Max(Pixels(390), size.IsEmpty || checking ? Pixels(780) : size.Height));
        var initialBounds = new RectInt32(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height);
        AppWindow.MoveAndResize(initialBounds);
        // The shell can supply a maximized first show. Persist and restore a normal size, never
        // reapply it on later activations (Alt+Tab, pickers, or a second process focusing us).
        Activated += RestoreInitialSize;
        void RestoreInitialSize(object sender, WindowActivatedEventArgs activation)
        {
            if(activation.WindowActivationState == WindowActivationState.Deactivated) return;
            Activated -= RestoreInitialSize;
            DispatcherQueue.TryEnqueue(() =>
            {
                if(lifetime.IsCancellationRequested || AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Maximized } maximized) return;
                maximized.Restore();
                AppWindow.MoveAndResize(initialBounds);
            });
        }
        SetupLabels();
        BuildNavigation();
        BuildHome();
        Rows.ToggleRequested += entry => _ = WithActionAsync(() => ToggleAsync(entry));
        Rows.DetailsRequested += entry => _ = WithActionAsync(() => DetailsAsync(entry));
        protection.DataChanged += RefreshHealth;
        preferences.PreferencesChanged += PreferencesChanged;
        preferences.RestartRequested += () => Restart(false);
        Root.Loaded += OnLoaded;
        AppWindow.Closing += Closing;
        Closed += (_, _) =>
        {
            pages.Dispose();
            CancelFilter();
            lifetime.Cancel();
            lifetime.Dispose();
        };
        Shortcut(VirtualKey.F5, VirtualKeyModifiers.None, () => _ = ReloadAsync());
        Shortcut(VirtualKey.F, VirtualKeyModifiers.Control, () =>
        {
            if(Busy) return;
            if(SearchBar.Visibility == Visibility.Visible && Tools.Visibility == Visibility.Visible)
            {
                Search.Focus(FocusState.Keyboard);
                Search.SelectAll();
            }
            else _ = NavigateAsync(new MenuRequest("Global"));
        });
        Shortcut(VirtualKey.Left, VirtualKeyModifiers.Menu, GoBack);
        Shortcut(VirtualKey.O, VirtualKeyModifiers.Control, () => _ = ChooseAsync(false));
        Root.KeyDown += OnWorkspaceKeyDown;
    }

    private void Shortcut(VirtualKey key, VirtualKeyModifiers modifiers, Action action)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, e) => { e.Handled = true; if(!Busy && ready && !checking) action(); };
        Root.KeyboardAccelerators.Add(accelerator);
    }

    private async void OnLoaded(object sender, RoutedEventArgs args)
    {
        if(ready) return;
        ready = true;
        await NavigateAsync(new MenuRequest("Home"));
        if(checking) { await CheckDesktopAsync(); return; }
        if(lifetime.IsCancellationRequested) return;
        protection.CanMonitor = () => !Busy;
        protection.StartMonitoring(lifetime.Token);
        if(AppConfig.IsFirstRun && !System.Globalization.CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            await NavigateAsync(new MenuRequest("Languages"));
        if(await Updater.PeriodicUpdateAsync() is string error && !lifetime.IsCancellationRequested)
            Tell(error, InfoBarSeverity.Warning);
    }

    private void Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if(restarting || checking) return;
        if(Busy)
        {
            args.Cancel = true;
            Tell(Pick("请等当前操作完成后再关闭。", "Wait for the current operation before closing."));
            return;
        }
        try
        {
            if(sender.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Restored })
            {
                var size = new System.Drawing.Size(sender.Size.Width, sender.Size.Height);
                if(size != AppConfig.MainFormSize) AppConfig.MainFormSize = size;
            }
        }
        catch(Exception ex) { App.Log(ex); }
    }

    private void SetupLabels()
    {
        Privilege.Text = ChangeHistory.IsElevated ? Pick("管理员", "Administrator") : Pick("当前用户", "Current user");
        if(checking) Privilege.Text += "  ·  UI test";
        HistoryLink.Text = routes["History"].Name;
        SettingsLink.Text = routes["Settings"].Name;
        RestartShell.Text = Pick("重启资源管理器…", "Restart File Explorer…");
        Elevate.Text = Pick("以管理员身份重新打开", "Restart as administrator");
        Elevate.IsEnabled = !ChangeHistory.IsElevated;
        Label(FileActions, Pick("快捷方式与文件夹", "Shortcuts and folders"));
        HomeFiles.Content = PickFiles.Content = Pick("选择文件", "Select files");
        HomeFolder.Content = PickFolder.Content = Pick("选择文件夹", "Select folder");
        HeroTitle.Text = Pick("从一个文件或文件夹开始", "Start with a file or folder");
        HeroBody.Text = Pick("拖入一个或多个对象，查看相关菜单及其来源。选择具体条目后可检查修改范围。", "Drop one or more items here to explore their menu registrations and see the scope of a change.");
        QuickTitle.Text = Pick("常用位置", "Common locations");
        HealthTitle.Text = Pick("保护与恢复", "Protection and recovery");
        Add.Content = Pick("新建命令", "New command");
        LoadArgument.Content = Pick("加载", "Load");
        StatusFilter.ItemsSource = new string[] { Pick("全部状态", "All states"), Pick("已启用", "Enabled"), Pick("已禁用", "Disabled"), Pick("状态未知", "Unknown"), Pick("只读", "Read-only") };
        StatusFilter.SelectedIndex = 0;
        Label(Refresh, Pick("刷新 (F5)", "Refresh (F5)"));
        Label(More, Pick("更多操作", "More actions"));
        Label(StatusFilter, Pick("按状态筛选", "Filter by state"));
        Label(Search, Pick("搜索菜单 (Ctrl+F)", "Search menus (Ctrl+F)"));
        Label(ScenePicker, Pick("选择位置", "Select a location"));
        Label(Types, Pick("选择类型", "Select a type"));
    }

    private static void Label(FrameworkElement control, string name)
    {
        AutomationProperties.SetName(control, name);
        ToolTipService.SetToolTip(control, name);
    }

    private void ApplyTheme()
    {
        Root.RequestedTheme = ThemePreference.Read() switch
        {
            "Light" => ElementTheme.Light, "Dark" => ElementTheme.Dark, _ => ElementTheme.Default
        };
    }

    private void ApplyCaptionTheme()
    {
        if(!AppWindowTitleBar.IsCustomizationSupported()) return;
        var bar = AppWindow.TitleBar;
        bar.ButtonBackgroundColor = bar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        bar.ButtonForegroundColor = accessibility.HighContrast ? null
            : Root.ActualTheme == ElementTheme.Dark ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
    }

    private void LayoutHeader()
    {
        // In Minimal mode the back and pane toggle buttons occupy the first part of the content row.
        bool minimal = Nav.DisplayMode == NavigationViewDisplayMode.Minimal;
        Heading.Margin = minimal ? new Thickness(92, 0, 0, 0) : new Thickness(0);
        Heading.FontSize = minimal ? 21 : 26;
    }

    private void PreferencesChanged()
    {
        ApplyTheme();
        if(AppWindow.Presenter is OverlappedPresenter presenter) presenter.IsAlwaysOnTop = AppConfig.TopMost;
        BuildNavigation();
        if(current != null && groups.TryGetValue(routes[current.Scene].Group, out var selected)) Nav.SelectedItem = selected;
    }

    private void BuildNavigation()
    {
        Nav.MenuItems.Clear();
        Nav.FooterMenuItems.Clear();
        groups.Clear();
        foreach(var (id, title, glyph) in Route.Groups())
        {
            var item = new NavigationViewItem { Content = title, Tag = id, Icon = new FontIcon { Glyph = glyph } };
            groups.Add(id, item);
            if(id is "Guard" or "History" or "Settings") Nav.FooterMenuItems.Add(item);
            else Nav.MenuItems.Add(item);
        }
    }

    private TextBlock guardState, undoState;
    private void BuildHome()
    {
        foreach(var (id, glyph, explanation) in new[]
        {
            ("Desktop", "\uE7F4", Pick("桌面空白处", "Desktop background")),
            ("Directory", "\uE8B7", Pick("磁盘上的文件夹", "Folders on disk")),
            ("File", "\uE8A5", Pick("所有文件", "All files")),
            ("ShellNew", "\uE710", Pick("新建子菜单", "New submenu")),
            ("Modern", "\uECA5", Pick("应用与扩展声明", "App declarations")),
            ("Global", "\uE721", Pick("跨位置查找", "Search locations"))
        }) QuickGrid.Children.Add(Card(id, glyph, explanation, out _));
        HealthCards.Children.Add(Card("Guard", "\uEA18", "", out guardState));
        HealthCards.Children.Add(Card("History", "\uE81C", "", out undoState));
        ArrangeCards(2);
    }

    private Button Card(string id, string glyph, string detail, out TextBlock note)
    {
        var card = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(14, 13, 14, 13), CornerRadius = new CornerRadius(8) };
        var body = new Grid { ColumnSpacing = 12 };
        foreach(var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        var icon = new FontIcon { Glyph = glyph, FontSize = 20, VerticalAlignment = VerticalAlignment.Center };
        var content = new StackPanel { Spacing = 2 };
        var heading = new TextBlock { Text = routes[id].Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        note = new TextBlock { Text = detail, FontSize = 12, Opacity = .74, TextTrimming = TextTrimming.CharacterEllipsis };
        content.Children.Add(heading);
        content.Children.Add(note);
        var chevron = new FontIcon { Glyph = "\uE76C", FontSize = 12, Opacity = .75 };
        Grid.SetColumn(content, 1);
        Grid.SetColumn(chevron, 2);
        body.Children.Add(icon);
        body.Children.Add(content);
        body.Children.Add(chevron);
        card.Content = body;
        AutomationProperties.SetName(card, routes[id].Name);
        card.Click += (_, _) => _ = NavigateAsync(new MenuRequest(id));
        return card;
    }

    private void ContentSized(object sender, SizeChangedEventArgs e)
    {
        LayoutHeader();
        bool small = e.NewSize.Width < 540;
        CanvasRoot.Padding = small ? new Thickness(12, 12, 12, 10) : new Thickness(28, 20, 28, 16);
        Emblem.Visibility = Show(!small);
        ArrangeCards(small ? 1 : e.NewSize.Width >= 780 ? 3 : 2);
    }

    private void ArrangeCards(int columns)
    {
        if(columns == cardColumns) return;
        cardColumns = columns;
        QuickGrid.ColumnDefinitions.Clear();
        QuickGrid.RowDefinitions.Clear();
        for(int c = 0; c < columns; c++) QuickGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for(int i = 0; i < QuickGrid.Children.Count; ++i)
        {
            if(i % columns == 0) QuickGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var child = (FrameworkElement)QuickGrid.Children[i];
            Grid.SetRow(child, i / columns);
            Grid.SetColumn(child, i % columns);
        }
    }

    private async void RefreshHealth()
    {
        var turn = visit;
        if(current?.Scene != "Home" || !pages.Owns(turn)) return;
        try { await ReadHealthAsync(turn); }
        catch(OperationCanceledException) when(turn.Token.IsCancellationRequested) { }
        catch(Exception ex) { if(pages.Owns(turn)) Tell(ex.Message, InfoBarSeverity.Error); }
    }

    private async Task ReadHealthAsync(PageLifetime.Visit turn)
    {
        guardState.Text = protection.MonitorStatus;
        undoState.Text = Pick("正在读取历史…", "Reading history…");
        var journal = await Task.Run(ChangeHistory.ReadProtectionHistory, turn.Token);
        if(!pages.Owns(turn)) return;
        undoState.Text = journal.Error ?? (journal.Next != null
            ? Pick("有可撤销的更改", "Changes available to undo") : Pick("查看操作记录", "Review recent operations"));
    }

    private void Transition()
    {
        ElementCompositionPreview.SetIsTranslationEnabled(Surface, true);
        var visual = ElementCompositionPreview.GetElementVisual(Surface);
        visual.StopAnimation("Opacity");
        visual.StopAnimation("Translation");
        visual.Opacity = 1f;
        visual.Properties.InsertVector3("Translation", Vector3.Zero);
        if(!uiSettings.AnimationsEnabled || accessibility.HighContrast) return;
        var compositor = visual.Compositor;
        using var easing = compositor.CreateCubicBezierEasingFunction(new Vector2(.12f, .74f), new Vector2(.18f, 1f));
        using var move = compositor.CreateVector3KeyFrameAnimation();
        move.InsertKeyFrame(0, new Vector3(0, 8, 0));
        move.InsertKeyFrame(1, Vector3.Zero, easing);
        move.Duration = TimeSpan.FromMilliseconds(185);
        using var appear = compositor.CreateScalarKeyFrameAnimation();
        appear.InsertKeyFrame(0, .55f);
        appear.InsertKeyFrame(1, 1f, easing);
        appear.Duration = TimeSpan.FromMilliseconds(135);
        visual.StartAnimation("Translation", move);
        visual.StartAnimation("Opacity", appear);
    }

    private void Tell(string message, InfoBarSeverity severity = InfoBarSeverity.Informational)
    {
        Notice.Severity = severity;
        Notice.Message = message;
        Notice.IsOpen = !string.IsNullOrEmpty(message);
    }
}
