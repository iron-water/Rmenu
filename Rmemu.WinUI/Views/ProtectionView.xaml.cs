using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Rmemu.Methods;
using Rmemu.Workspace;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using static Rmemu.WinUI.Texts;

namespace Rmemu.WinUI.Views;

public sealed partial class ProtectionView : UserControl
{
    internal event Action DataChanged;
    internal bool IsBusy { get; private set; }
    internal string ErrorMessage => Feedback.IsOpen && Feedback.Severity == InfoBarSeverity.Error ? Feedback.Message ?? Feedback.Title : null;
    internal Func<bool> CanMonitor { get; set; }
    internal int? ChangeCount => scan?.Findings.Length;
    internal string MonitorStatus { get; private set; } = Pick("尚未检查", "Not checked yet");

    // One window lifetime for polling. A shorter navigation token owns each visible page and dialog.
    private readonly SemaphoreSlim operations = new(1, 1);
    private CancellationToken visit = new(true);
    private CancellationToken lifetime = new(true);
    private bool historyMode;
    private ProtectionState state;
    private ProtectionScan scan;
    private DateTimeOffset? automaticBaseline;
    private ChangeHistoryEntry nextUndo;
    private ProtectionRow[] historyRows = Array.Empty<ProtectionRow>();
    private ProtectionFinding[] visibleTargets = Array.Empty<ProtectionFinding>();

    public ProtectionView()
    {
        InitializeComponent();
        ChangesChoice.Content = Pick("菜单差异", "Changes");
        AppsChoice.Content = Pick("按应用查看", "By app");
        LocksChoice.Content = Pick("锁与冲突", "Locks and conflicts");
        ReportChoice.SelectedIndex = 0;
        CheckButton.Content = AppString.W("GuardCheckNow");
        EnableButton.Content = Pick("锁定全部", "Lock all");
        DisableButton.Content = Pick("解除全局锁", "Remove global locks");
        RepairButton.Content = Pick("修复冲突", "Repair conflicts");
        UndoButton.Content = Pick("撤销最近操作", "Undo latest change");
        AutomationProperties.SetName(ReportChoice, Pick("查看内容", "Report"));
        string refresh = Pick("重新读取状态", "Refresh status");
        AutomationProperties.SetName(RefreshButton, refresh);
        ToolTipService.SetToolTip(RefreshButton, refresh);
    }

    internal void StartMonitoring(CancellationToken token)
    {
        if(!lifetime.IsCancellationRequested || token.IsCancellationRequested) return;
        lifetime = token;
        automaticBaseline = null;
        _ = MonitorAsync(token);
    }

    internal async Task ShowAsync(bool history, CancellationToken token)
    {
        if(token.IsCancellationRequested) return;
        visit = token;
        historyMode = history;
        GuardPanel.Visibility = HistoryPanel.Visibility = Visibility.Collapsed;
        ReportChoice.Visibility = history ? Visibility.Collapsed : Visibility.Visible;
        Feedback.IsOpen = false;
        Query.PlaceholderText = history ? Pick("搜索操作或目标", "Search actions or targets") : Pick("搜索应用、菜单或路径", "Search apps, menus or paths");
        AutomationProperties.SetName(Query, Query.PlaceholderText);
        Query.Text = string.Empty;
        ReportChoice.SelectedIndex = 0;
        Rows.ItemsSource = null;
        RestoreButton.Visibility = Visibility.Collapsed;
        ResultText.Text = string.Empty;
        Scroller.ChangeView(null, 0, null, true);
        await RunPageAsync(token, () => ReadPageAsync(token));
    }

    private async Task RunPageAsync(CancellationToken token, Func<Task> work)
    {
        IsEnabled = false;
        Progress.IsIndeterminate = true;
        try
        {
            await operations.WaitAsync(token);
            try
            {
                token.ThrowIfCancellationRequested();
                if(token == visit) await work();
            }
            finally { operations.Release(); }
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested) { }
        catch(Exception ex)
        {
            if(!token.IsCancellationRequested && token == visit) Report(ex.Message, InfoBarSeverity.Error);
        }
        finally
        {
            if(!token.IsCancellationRequested && token == visit)
            {
                IsEnabled = true;
                Progress.IsIndeterminate = false;
            }
        }
    }

    private async Task ReadPageAsync(CancellationToken token)
    {
        if(historyMode)
        {
            var journal = await Task.Run(() =>
            {
                var snapshot = ChangeHistory.ReadProtectionHistory();
                var rows = snapshot.Entries.Reverse().Select(HistoryRow).ToArray();
                return (undo: snapshot.Next, rows, error: snapshot.Error);
            }, token);
            token.ThrowIfCancellationRequested();
            if(token != visit) return;
            nextUndo = journal.undo;
            historyRows = journal.rows;
            HistoryPanel.Visibility = Visibility.Visible;
            UndoButton.IsEnabled = nextUndo != null;
            UndoTitle.Text = nextUndo == null ? AppString.W("NothingToUndo") : Pick("下一条可撤销操作 · ", "Next to undo · ") + nextUndo.Description;
            UndoTarget.Text = nextUndo == null ? AppString.W("HistoryFooter") : HistoryLocation(nextUndo);
            if(!string.IsNullOrEmpty(journal.error)) Report(journal.error, InfoBarSeverity.Error);
        }
        else
        {
            ProtectionState snapshot = await Task.Run(() => ProtectionService.ReadState(token), token);
            token.ThrowIfCancellationRequested();
            if(token != visit) return;
            SetState(snapshot);
            RenderGuard();
        }
        RenderRows();
    }

    private void SetState(ProtectionState snapshot)
    {
        state = snapshot;
        if(!state.Watch || automaticBaseline != state.Baseline || state.InvalidLocks || state.HasConflicts) automaticBaseline = null;
        if(scan?.Baseline != state.Baseline) scan = null;
        MonitorStatus = StatusText();
    }

    private async Task MonitorAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        try
        {
            // Prime the home card with read-only status. No comparison or restoration before the first tick.
            bool initial = true;
            while(initial || await timer.WaitForNextTickAsync(token))
            {
                bool readOnly = initial;
                initial = false;
                if(CanMonitor?.Invoke() == false || !await operations.WaitAsync(0, token)) continue;
                try
                {
                    if(!readOnly && !AppConfig.GuardAutoWatch) { automaticBaseline = null; continue; }
                    var snapshot = await Task.Run(() => ProtectionService.ReadState(token), token);
                    token.ThrowIfCancellationRequested();
                    SetState(snapshot);
                    string notification = null;
                    if(!readOnly && state.Baseline != null && state.Watch)
                    {
                        var result = await Task.Run(() => ProtectionService.Inspect(token), token);
                        token.ThrowIfCancellationRequested();
                        scan = result;
                        // The old persisted automatic-restore setting never authorizes a new WinUI session.
                        if(automaticBaseline == result.Baseline && !ChangeHistory.IsElevated && CanMonitor?.Invoke() != false)
                        {
                            var selected = result.Findings.Where(item => item.CanRestore && item.Change.PerUser).ToArray();
                            if(selected.Length != 0)
                            {
                                IsBusy = true;
                                try
                                {
                                    await Task.Run(() => ProtectionService.Restore(snapshot, selected, false, token), token);
                                    var verified = await Task.Run(() => ProtectionService.Inspect(token), token);
                                    token.ThrowIfCancellationRequested();
                                    scan = verified;
                                    notification = AppString.W("GuardAutoRestored", selected.Length);
                                }
                                finally { IsBusy = false; }
                            }
                        }
                    }
                    MonitorStatus = StatusText();
                    if(!visit.IsCancellationRequested)
                    {
                        if(!historyMode) { RenderGuard(); RenderRows(); }
                        else if(notification != null) await ReadPageAsync(visit);
                        if(!visit.IsCancellationRequested && notification != null) Report(notification);
                    }
                    token.ThrowIfCancellationRequested();
                    DataChanged?.Invoke();
                }
                catch(OperationCanceledException) { if(token.IsCancellationRequested) return; }
                catch(Exception ex)
                {
                    if(token.IsCancellationRequested) return;
                    automaticBaseline = null;
                    scan = null;
                    MonitorStatus = Pick("监测失败，自动还原已暂停。", "Check failed. Automatic restore is paused.") + " " + ex.Message;
                    if(!visit.IsCancellationRequested && !historyMode)
                    {
                        if(state != null) { RenderGuard(); RenderRows(); }
                        Report(MonitorStatus, InfoBarSeverity.Error);
                    }
                    DataChanged?.Invoke();
                }
                finally { operations.Release(); }
            }
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested) { }
    }

    private async void CommandClick(object sender, RoutedEventArgs e)
    {
        if(sender is not Button button || !IsEnabled || IsBusy || visit.IsCancellationRequested) return;
        CancellationToken token = visit;
        ProtectionRow row = button.DataContext as ProtectionRow;
        bool block = button.Tag is "Block";
        Feedback.IsOpen = false;
        // A manual check can synchronize the baseline. Protect every command until the final readback.
        IsBusy = true;
        try { await RunPageAsync(token, () => ExecuteAsync(button, row, block, token)); }
        finally { IsBusy = false; }
    }

    private async Task ExecuteAsync(Button button, ProtectionRow row, bool block, CancellationToken token)
    {
        if(button == RefreshButton)
        {
            await ReadPageAsync(token);
            return;
        }
        if(button == CheckButton)
        {
            scan = null;
            try
            {
                var result = await Task.Run(() => ProtectionService.Inspect(token), token);
                token.ThrowIfCancellationRequested();
                scan = result;
            }
            finally { await ReadPageAsync(token); }
            if(!token.IsCancellationRequested) DataChanged?.Invoke();
            return;
        }
        if(button == AutomaticButton)
        {
            if(automaticBaseline != null) automaticBaseline = null;
            else
            {
                if(!CanArmAutomatic()) return;
                if(!await ConfirmAsync(Pick("允许本次运行自动还原？", "Allow automatic restore for this session?"),
                    Pick("每 30 秒检查一次。发现当前用户的菜单差异时会移除新增项，并按基线恢复被改或删除的项目。每项分别记入操作历史。文件和计算机范围的项目只提示。关闭监测、重建基线或退出后授权失效。",
                        "Every 30 seconds, remove new per-user menu entries and restore changed or removed entries from this baseline. Each change is journalled separately. Files and machine-wide changes are reported only. Permission ends when monitoring stops, the baseline changes or the app closes."),
                    Pick("允许自动还原", "Allow automatic restore"), token)) return;
                automaticBaseline = state.Baseline;
            }
            RenderGuard();
            DataChanged?.Invoke();
            return;
        }

        ProtectionState expected = state;
        string title;
        string details;
        string action;
        string done;
        Action apply;
        bool recheck = false;
        if(button == UndoButton && nextUndo != null)
        {
            ChangeHistoryEntry entry = nextUndo;
            title = Pick("撤销此操作？", "Undo this change?");
            details = $"{entry.Timestamp.ToLocalTime():g}  {entry.Description}\n{HistoryLocation(entry)}\n\n{AppString.W("HistoryGuide")}";
            action = AppString.W("Undo");
            done = AppString.W("UndoDone");
            apply = () =>
            {
                if(!ChangeHistory.TryUndoConfirmed(entry, out string error, token))
                    throw new InvalidOperationException(error ?? AppString.W("NothingToUndo"));
            };
        }
        else if(button == BaselineButton)
        {
            title = Pick("将当前菜单设为基线？", "Use the current menus as the baseline?");
            details = Pick("请先确认菜单可信。现有菜单、发送到和 Win+X 文件将作为新的比较依据。原基线会被替换，此操作无法从历史中撤销。",
                "Check that you trust the current menus. The new baseline includes Send To and Win+X files. Replacing a previous baseline cannot be undone in history.");
            action = BaselineButton.Content.ToString();
            done = AppString.W("GuardBaselineBuilt");
            apply = () => ProtectionService.BuildBaseline(expected.Baseline);
        }
        else if(button == WatchButton)
        {
            bool watch = !expected.Watch;
            title = watch ? Pick("开启自动监测？", "Start monitoring?") : Pick("暂停自动监测？", "Pause monitoring?");
            details = watch ? Pick("应用运行时每 30 秒对照基线检查一次。默认只报告差异。", "Check against the baseline every 30 seconds while the app is running. Report changes only by default.")
                : Pick("自动还原也会停止。已有的菜单锁继续生效。", "Automatic restore will also stop. Existing menu locks stay in place.");
            action = WatchButton.Content.ToString();
            done = Pick("监测设置已更新。", "Monitoring settings updated.");
            apply = () => ProtectionService.SetWatch(watch);
        }
        else if(button == EnableButton || button == DisableButton || button == RepairButton || row?.Lock != null)
        {
            bool? global = button == EnableButton ? true : button == DisableButton ? false : null;
            GuardLockRecord unlock = row?.Lock;
            title = Pick("更改菜单写入权限？", "Change menu write permissions?");
            details = unlock != null ? $"{unlock.AppName}\n{unlock.StorePath}\n\n" + Pick("移除这条应用锁记录。该位置的其他锁仍然有效。", "Remove this app lock. Other locks on this location remain active.")
                : global == true ? Pick("将锁定当前用户的全部受监测菜单根和已有子项。其他普通应用的菜单注册、更新和卸载可能受影响。退出后锁仍然有效。", "Lock monitored per-user menu roots and their existing entries. This can affect menu registration, updates and removal by other apps. Locks persist after exit.")
                : global == false ? Pick("解除全局锁。与应用锁共用的菜单位置仍受保护。", "Remove all global locks. Locations with app locks stay protected.")
                : Pick("将重新锁定缺少权限的已登记位置，并把未登记的现有锁补记为全局锁。", "Reapply missing permissions and record existing unlisted locks as global locks.")
                    + "\n\n" + string.Join("\n", expected.Roots.Where(root => root.Recorded != root.Locked).Select(root => root.Path));
            action = unlock != null ? AppString.W("GuardUnblock") : button.Content.ToString();
            done = Pick("锁状态已更新。", "Lock status updated.");
            apply = () => ProtectionService.ChangeLocks(expected, global, unlock, token);
        }
        else if(button == RestoreButton || row?.Finding != null)
        {
            var selected = button == RestoreButton ? visibleTargets : new[] { row.Finding };
            if(selected.Length == 0) return;
            title = block ? Pick("移除并锁定菜单位置？", "Remove and lock this menu location?")
                : Pick($"还原 {selected.Length} 处菜单改动？", $"Restore {selected.Length} menu changes?");
            details = block ? $"{selected[0].App}\n{selected[0].Root}\n\n" + Pick("先移除这条新增菜单，再锁定当前用户的整个菜单位置。其他应用写入该位置也会受限。移除可从历史撤销，解除锁需要单独操作。",
                "Remove this new entry, then lock the entire per-user menu location for all apps. Undo the removal in history and release the lock separately.")
                : Pick("新增菜单会被移除，其余项目恢复到基线。每项单独记入历史，中途失败时可逐条撤销已完成的操作。",
                    "New entries will be removed. Other entries will be restored to the baseline. Each change is journalled separately. Completed changes can be undone individually if a later step fails.");
            details += "\n\n" + string.Join("\n", selected.Select(item => KindText(item.Change.Kind) + " · " + item.Storage));
            action = block ? Pick("移除并锁定", "Remove and lock") : AppString.W("GuardItemRestore");
            done = block ? Pick("已移除菜单并锁定所在位置。", "Entry removed and location locked.") : AppString.W("GuardRestoredCount", selected.Length);
            apply = () => ProtectionService.Restore(expected, selected, block, token);
            recheck = true;
        }
        else return;

        if(!await ConfirmAsync(title, details, action, token)) return;
        if(button == BaselineButton || button == WatchButton || button == UndoButton) automaticBaseline = null;
        if(recheck || button == BaselineButton || button == UndoButton)
        {
            scan = null;
            MonitorStatus = StatusText();
        }
        try
        {
            await Task.Run(apply, token);
            token.ThrowIfCancellationRequested();
            if(recheck)
            {
                var result = await Task.Run(() => ProtectionService.Inspect(token), token);
                token.ThrowIfCancellationRequested();
                scan = result;
            }
            Report(done);
        }
        finally
        {
            if(!token.IsCancellationRequested && token == visit) await ReadPageAsync(token);
            if(!token.IsCancellationRequested || !lifetime.IsCancellationRequested) DataChanged?.Invoke();
        }
    }

    private async Task<bool> ConfirmAsync(string title, string text, string primary, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(XamlRoot == null) return false;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = title,
            Content = new ScrollViewer
            {
                MaxHeight = 320,
                Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true }
            },
            PrimaryButtonText = primary,
            CloseButtonText = Pick("取消", "Cancel"),
            DefaultButton = ContentDialogButton.Close
        };
        var dispatcher = DispatcherQueue;
        using var stop = token.Register(() => dispatcher.TryEnqueue(() => dialog.Hide()));
        return await dialog.ShowInWindowAsync() == ContentDialogResult.Primary && !token.IsCancellationRequested && token == visit;
    }

    private void Report(string message, InfoBarSeverity severity = InfoBarSeverity.Success)
    {
        Feedback.Severity = severity;
        FeedbackText.Text = message ?? string.Empty;
        Feedback.IsOpen = true;
    }
}
