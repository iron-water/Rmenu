using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Rmemu.Methods;
using Rmemu.WinUI.Views;
using Rmemu.Workspace;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Microsoft.Windows.Storage.Pickers;
using Windows.System;
using static Rmemu.WinUI.Texts;

namespace Rmemu.WinUI;

public sealed partial class MainWindow
{
    private void ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if(binding || !ready || args.InvokedItemContainer?.Tag is not string group) return;
        if(Busy)
        {
            if(current != null) sender.SelectedItem = groups[routes[current.Scene].Group];
            return;
        }
        if(current != null && routes[current.Scene].Group == group) return;
        var first = routes.Values.First(r => r.Group == group);
        _ = NavigateAsync(new MenuRequest(first.Id));
    }

    private void SceneChanged(object sender, SelectionChangedEventArgs args)
    {
        if(!binding && !Busy && ready && ScenePicker.SelectedItem is ComboBoxItem { Tag: Route route } && route.Id != current?.Scene)
            _ = NavigateAsync(new MenuRequest(route.Id));
    }

    private void OnWorkspaceKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if(args.Handled || !ready || Busy || checking) return;
        if(args.Key == VirtualKey.Escape && SearchBar.Visibility == Visibility.Visible && !string.IsNullOrEmpty(Search.Text))
        {
            Search.Text = "";
            args.Handled = true;
            return;
        }
        if(args.Key != VirtualKey.Z || FocusManager.GetFocusedElement(Root.XamlRoot) is TextBox or RichEditBox or PasswordBox) return;
        static bool Down(VirtualKey key) => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if(!Down(VirtualKey.Control) || Down(VirtualKey.Shift) || Down(VirtualKey.Menu)) return;
        args.Handled = true;
        _ = WithActionAsync(UndoAsync);
    }

    private void GoBack()
    {
        if(Busy || history.Count == 0) return;
        _ = NavigateAsync(history.Pop(), remember: false);
    }
    private void BackRequested(NavigationView sender, NavigationViewBackRequestedEventArgs args) => GoBack();
    private void RefreshClick(object sender, RoutedEventArgs args) => _ = ReloadAsync();
    private void SettingsClick(object sender, RoutedEventArgs args) => _ = NavigateAsync(new MenuRequest("Settings"));
    private void HistoryClick(object sender, RoutedEventArgs args) => _ = NavigateAsync(new MenuRequest("History"));
    private Task ReloadAsync() => current == null || Busy ? Task.CompletedTask : NavigateAsync(current, false, true);
    private static readonly string[] FolderKinds = { "Document", "Image", "Audio", "Video" };
    private static readonly string[] FileKinds = { "Text", "Image", "Audio", "Video", "Compressed", "Document", "System", "Application" };

    private void ConfigureRoute(Route route, MenuRequest request, bool preserve)
    {
        binding = true;
        try
        {
            Heading.Text = groups[route.Group].Content.ToString();
            Nav.SelectedItem = groups[route.Group];
            Nav.IsBackEnabled = history.Count != 0;
            var choices = routes.Values.Where(r => r.Group == route.Group).ToList();
            ScenePicker.ItemsSource = choices.Select(r => new ComboBoxItem { Content = r.Name, Tag = r }).ToList();
            ScenePicker.SelectedIndex = choices.IndexOf(route);
            ScenePicker.Visibility = Show(choices.Count > 1);
            Tools.Visibility = Show(route.IsMenu || route.Group == "Settings");
            SearchBar.Visibility = Show(route.IsMenu);
            ArgumentBar.Visibility = Show(route.HasArgument);
            AnalysisBar.Visibility = Show(route.Id == "Analyze");
            SelectedPaths.Text = selection.Length == 0 ? Pick("或拖入文件", "Or drop files") : string.Join("  ·  ", selection);
            ToolTipService.SetToolTip(SelectedPaths, SelectedPaths.Text);
            bool combo = route.Id is "DirectoryType" or "PerceivedType";
            Types.Visibility = Show(combo);
            Parameter.Visibility = Show(!combo);
            if(combo)
            {
                Types.ItemsSource = route.Id == "DirectoryType" ? FolderKinds : FileKinds;
                Types.SelectedItem = request.Argument;
            }
            Parameter.Text = request.Argument ?? "";
            Parameter.PlaceholderText = route.Id == "CustomRegPath" ? @"HKEY_CLASSES_ROOT\Directory" : ".txt";
            Label(Parameter, route.Name);
            Add.Content = route.Id switch
            {
                "OpenWith" => Pick("添加应用", "Add app"),
                "IE" => Pick("添加网页", "Add page"),
                "ShellNew" => Pick("添加模板", "Add template"),
                _ => Pick("新建命令", "New command")
            };
            Add.Visibility = Show(route.Id is "OpenWith" or "IE" or "ShellNew" || route.IsMenu && CommandEditor.CanCreate(request.Scene, request.Argument));
            Adjust.Visibility = Show(route.Id is "CustomExtension" or "DragDrop" or "ShellNew");
            Label(Adjust, route.Id switch
            {
                "DragDrop" => Pick("默认拖放动作", "Default drop action"),
                "ShellNew" => Pick("新建菜单顺序", "New menu order"),
                _ => Pick("更改感知类型", "Change perceived type")
            });
            FileActions.Visibility = Show(route.Id is "SendTo" or "WinX");
            MenuFolder.Text = Pick("打开所在目录", "Open containing folder");
            LegacyFileActions.Text = route.Id == "WinX" ? Pick("在兼容窗口管理快捷方式与排序…", "Manage shortcuts and order in Classic…")
                : Pick("在兼容窗口添加或编辑快捷方式…", "Add or edit shortcuts in Classic…");
            LegacyFileActions.IsEnabled = Classic.IsEnabled;
            Search.PlaceholderText = route.Id == "Global" ? Pick("搜索所有位置、命令与提供方", "Search locations, commands and providers") : Pick("搜索当前页面", "Search this page");
            if(!preserve) { Search.Text = ""; StatusFilter.SelectedIndex = 0; }
            Home.Visibility = Show(route.Id == "Home");
            Rows.Visibility = Visibility.Collapsed;
            OtherPage.Content = null;
            OtherPage.Visibility = Show(route.Group is "Guard" or "History" or "Settings");
            Summary.Visibility = Show(route.IsMenu);
            Summary.Text = "";
            Empty.Visibility = Visibility.Collapsed;
            Notice.IsOpen = false;
            Progress.Visibility = Visibility.Collapsed;
            Progress.IsIndeterminate = false;
            lastLoadError = null;
            if(!preserve && !route.IsMenu) Transition();
        }
        finally { binding = false; }
    }

    private async Task NavigateAsync(MenuRequest request, bool remember = true, bool preserve = false)
    {
        if(Busy || lifetime.IsCancellationRequested) return;
        if(!routes.TryGetValue(request.Scene, out Route route) || !groups.ContainsKey(route.Group))
        {
            request = new MenuRequest("Home");
            route = routes[request.Scene];
        }
        if(remember && current != null && current != request) history.Push(current);
        if(request.Paths != null) selection = request.Paths.ToArray();
        request = request with { Argument = request.Argument ?? route.DefaultArgument, Paths = request.Scene == "Analyze" ? selection : null };
        current = request;
        var turn = visit = pages.Begin();
        CancelFilter();
        snapshot = visibleRows = Array.Empty<MenuEntry>();
        try
        {
            if(!preserve) Rows.SetRows(snapshot);
            else Rows.InvalidateIcons();
            ConfigureRoute(route, request, preserve);
            switch(route.Group)
            {
                case "Home": await ReadHealthAsync(turn); return;
                case "Guard":
                case "History":
                    OtherPage.Content = protection;
                    await protection.ShowAsync(route.Id == "History", turn.Token);
                    return;
                case "Settings":
                    OtherPage.Content = preferences;
                    preferences.ShowSection(route.Id);
                    return;
                case "Analyze" when selection.Length == 0:
                    ShowEmpty(Pick("选择或拖入文件、文件夹。可以一次拖入多个对象。", "Choose or drop one or more files and folders."));
                    return;
            }
            Progress.IsIndeterminate = true;
            Progress.Visibility = Visibility.Visible;
            Summary.Text = Pick("正在读取菜单…", "Reading menus…");
            var rows = await MenuWorkspace.LoadAsync(request, turn.Token, refresh: preserve);
            if(!pages.Owns(turn)) return;
            snapshot = rows;
            // From here on live changes supersede the initial computation, including while a large page is filtering.
            Progress.IsIndeterminate = false;
            await QueueFilter(turn, false);
            if(!preserve && pages.Owns(turn) && Rows.Visibility == Visibility.Visible) Transition();
        }
        catch(OperationCanceledException) when(turn.Token.IsCancellationRequested) { }
        catch(Exception error)
        {
            if(pages.Owns(turn))
            {
                lastLoadError = checking ? error.ToString() : error.Message;
                Summary.Text = "";
                Tell(error.Message, InfoBarSeverity.Error);
                ShowEmpty(Pick("无法读取此页。可刷新重试。", "Could not load this page. Refresh to retry."));
            }
        }
        finally
        {
            if(pages.Owns(turn))
            {
                Progress.IsIndeterminate = false;
                Progress.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void ShowEmpty(string reason)
    {
        EmptyLabel.Text = reason;
        Empty.Visibility = Visibility.Visible;
        Rows.Visibility = Visibility.Collapsed;
    }

    private void CancelFilter()
    {
        filterCancellation?.Cancel();
        filterCancellation?.Dispose();
        filterCancellation = null;
    }

    private Task latestFilter = Task.CompletedTask;
    private Task QueueFilter(PageLifetime.Visit turn, bool debounce) => latestFilter = ApplyFilterAsync(turn, debounce);

    // TextChanging cancels the previous job synchronously. Do not change the visual tree in this callback.
    private void SearchChanging(TextBox sender, TextBoxTextChangingEventArgs args) => FilterChanged(sender, null);
    private void FilterChanged(object sender, SelectionChangedEventArgs args)
    {
        if(binding || current == null || !routes[current.Scene].IsMenu || Progress.IsIndeterminate || !pages.Owns(visit)) return;
        _ = QueueFilter(visit, ReferenceEquals(sender, Search));
    }

    private async Task ApplyFilterAsync(PageLifetime.Visit turn, bool debounce)
    {
        CancelFilter();
        var job = filterCancellation = CancellationTokenSource.CreateLinkedTokenSource(turn.Token);
        var token = job.Token;
        try
        {
            if(debounce) await Task.Delay(120, token);
            token.ThrowIfCancellationRequested();
            var source = snapshot;
            string query = Search.Text;
            var filter = (MenuFilter)Math.Max(0, StatusFilter.SelectedIndex);
            bool hide = AppConfig.HideDisabledItems;
            var result = source.Count > 300
                ? await Task.Run(() => MenuWorkspace.Filter(source, query, filter, hide, token), token)
                : MenuWorkspace.Filter(source, query, filter, hide, token);
            if(token.IsCancellationRequested || filterCancellation != job || !pages.Owns(turn)
                || !ReferenceEquals(source, snapshot) || query != Search.Text || (int)filter != Math.Max(0, StatusFilter.SelectedIndex)) return;
            visibleRows = result;
            Rows.SetRows(result);
            Rows.Visibility = Show(result.Count > 0);
            Empty.Visibility = Visibility.Collapsed;
            string suffix = current.Scene switch
            {
                "Analyze" => Pick($"{selection.Length} 个对象的关联登记，实际显示由资源管理器决定。", $"Registrations for {selection.Length} items. Explorer determines visibility."),
                "Modern" => Pick("包清单只读，声明不保证一定显示。", "Package declarations are read-only and do not prove visibility."),
                "Global" => Pick("搜索已收录的位置、常用格式和应用声明。", "Searching catalogued locations, file types and app declarations."),
                _ => Pick("选择一行查看来源和操作范围。", "Select a row for its source and scope.")
            };
            Summary.Text = $"{result.Count} / {source.Count}   ·   {suffix}";
            if(result.Count == 0) ShowEmpty(source.Count > 0 ? Pick("没有符合筛选条件的菜单。", "No menus match your filters.") : Pick("当前位置没有找到登记项。", "No registrations found for this location."));
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested) { }
        catch(Exception ex)
        {
            if(!pages.Owns(turn) || filterCancellation != job) return;
            lastLoadError = checking ? ex.ToString() : ex.Message;
            Tell(ex.Message, InfoBarSeverity.Error);
        }
    }

    private void ParameterKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if(args.Key != VirtualKey.Enter) return;
        args.Handled = true;
        LoadArgumentClick(sender, args);
    }
    private void LoadArgumentClick(object sender, RoutedEventArgs args)
    {
        string arg = Types.Visibility == Visibility.Visible ? Types.SelectedItem as string : Parameter.Text.Trim();
        if(string.IsNullOrEmpty(arg) || arg.Length > 1024) { Tell(Pick("请检查输入。", "Check the input.")); return; }
        if(current.Scene == "CustomExtension")
        {
            if(!arg.StartsWith('.')) arg = "." + arg;
            if(arg.Length > 255 || arg.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || arg == "..")
            { Tell(Pick("请输入扩展名，例如 .png。", "Enter a file extension such as .png.")); return; }
        }
        _ = NavigateAsync(current with { Argument = arg });
    }

    private void PickFilesClick(object sender, RoutedEventArgs args) => _ = ChooseAsync(false);
    private void PickFolderClick(object sender, RoutedEventArgs args) => _ = ChooseAsync(true);
    private async Task ChooseAsync(bool folder)
    {
        if(Busy || checking) return;
        var turn = visit;
        try
        {
            string[] paths;
            if(folder)
            {
                var picker = new FolderPicker(AppWindow.Id);
                var selected = await picker.PickSingleFolderAsync();
                if(selected == null) return;
                paths = new[] { selected.Path };
            }
            else
            {
                var picker = new FileOpenPicker(AppWindow.Id);
                picker.FileTypeFilter.Add("*");
                var result = await picker.PickMultipleFilesAsync();
                if(result == null || result.Count == 0) return;
                paths = result.Select(f => f.Path).ToArray();
            }
            if(pages.Owns(turn)) await NavigateAsync(new MenuRequest("Analyze", Paths: paths));
        }
        catch(Exception ex) { if(pages.Owns(turn)) Tell(ex.Message, InfoBarSeverity.Error); }
    }

    private void DragOverItems(object sender, DragEventArgs args)
    {
        if(!Busy && !checking && args.DataView.Contains(StandardDataFormats.StorageItems))
        {
            args.AcceptedOperation = DataPackageOperation.Copy;
            args.DragUIOverride.Caption = routes["Analyze"].Name;
            args.Handled = true;
        }
    }

    private async void DropItems(object sender, DragEventArgs args)
    {
        if(Busy || checking || !args.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var turn = visit;
        args.Handled = true;
        var deferral = args.GetDeferral();
        string[] paths;
        try
        {
            var items = await args.DataView.GetStorageItemsAsync();
            if(!pages.Owns(turn)) return;
            paths = items.Select(x => x.Path).Where(x => !string.IsNullOrWhiteSpace(x)).ToArray();
            if(paths.Length != items.Count) { Tell(Pick("有对象缺少可读取路径。", "One or more items have no readable path.")); return; }
        }
        catch(Exception ex) { if(pages.Owns(turn)) Tell(ex.Message, InfoBarSeverity.Error); return; }
        finally { deferral.Complete(); }
        if(paths.Length > 0) await NavigateAsync(new MenuRequest("Analyze", Paths: paths));
    }
}
