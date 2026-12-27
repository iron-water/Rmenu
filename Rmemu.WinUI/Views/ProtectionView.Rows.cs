using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rmemu.Methods;
using Rmemu.Workspace;
using System;
using System.Collections.Generic;
using System.Linq;
using static Rmemu.WinUI.Texts;

namespace Rmemu.WinUI.Views;

public sealed partial class ProtectionRow
{
    public string Title { get; internal init; }
    public string Detail { get; internal init; }
    public string Location { get; internal init; }
    public string Primary { get; internal init; }
    public string Secondary { get; internal init; }
    public string PrimaryName => Primary + " " + Title;
    public string SecondaryName => Secondary + " " + Title;
    public Visibility PrimaryVisibility => Primary == null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility SecondaryVisibility => Secondary == null ? Visibility.Collapsed : Visibility.Visible;
    internal ProtectionFinding Finding { get; init; }
    internal GuardLockRecord Lock { get; init; }
}

public sealed partial class ProtectionView
{
    private void ArrangeButtons(object sender, SizeChangedEventArgs e)
    {
        var panel = (StackPanel)sender;
        panel.Orientation = e.NewSize.Width < (panel.Children.Count > 2 ? 490 : 360) ? Orientation.Vertical : Orientation.Horizontal;
    }

    private string StatusText()
    {
        if(state?.Baseline == null) return state?.BaselineError ?? AppString.W("GuardCardNoBaseline");
        if(scan == null) return state.Watch ? Pick("已有基线，尚未检查", "Baseline ready. Not checked yet.")
            : Pick("已有基线，自动监测已暂停", "Baseline ready. Monitoring paused.");
        return scan.Findings.Length == 0 ? AppString.W("GuardCleanShort")
            : Pick($"发现 {scan.Findings.Length} 处差异", $"{scan.Findings.Length} changes found");
    }

    private bool CanArmAutomatic() => !lifetime.IsCancellationRequested && state is { Watch: true, Baseline: not null,
        InvalidLocks: false, HasConflicts: false } && !ChangeHistory.IsElevated;

    private void RenderGuard()
    {
        GuardPanel.Visibility = Visibility.Visible;
        BaselineText.Text = state.Baseline is DateTimeOffset created
            ? Pick("守护基线 · ", "Baseline · ") + created.ToLocalTime().ToString("g")
            : Pick("尚无可用基线", "No usable baseline");
        ScanText.Text = scan == null ? MonitorStatus : $"{scan.CheckedAt.ToLocalTime():T}  ·  {MonitorStatus}";
        CheckButton.IsEnabled = state.Baseline.HasValue;
        BaselineButton.Content = state.Baseline.HasValue ? Pick("重建基线", "Replace baseline") : AppString.W("GuardBuild");
        WatchText.Text = !state.Watch ? Pick("自动监测已暂停", "Monitoring paused")
            : lifetime.IsCancellationRequested ? Pick("监测服务未启动", "Monitor is not running")
            : state.Baseline == null ? Pick("建立基线后每 30 秒检查一次", "Checks run every 30 seconds once a baseline is available")
            : automaticBaseline.HasValue ? Pick("每 30 秒检查并自动还原当前用户的菜单项 · 仅本次运行", "Every 30 seconds · Auto-restore per-user entries this session")
            : Pick("每 30 秒检查一次 · 仅提示", "Every 30 seconds · Notify only");
        WatchButton.Content = state.Watch ? Pick("暂停监测", "Pause monitoring") : Pick("开启监测", "Start monitoring");
        AutomaticButton.Content = automaticBaseline.HasValue ? Pick("停止自动还原", "Stop auto-restore") : Pick("本次自动还原", "Enable auto-restore");
        AutomaticButton.IsEnabled = automaticBaseline.HasValue || CanArmAutomatic();
        ToolTipService.SetToolTip(AutomaticButton, Pick("需要标准权限、监测和有效基线，且锁记录与权限一致。仅对当前用户可撤销的菜单操作生效。",
            "Requires standard privileges, monitoring, a baseline and consistent locks. Only undoable per-user menu entries are eligible."));
        int locked = state.Roots.Count(item => item.Locked);
        int apps = state.Locks.Length - state.GlobalCount;
        LockText.Text = Pick($"已检测到 {locked}/{state.Roots.Length} 个菜单根锁 · 全局记录 {state.GlobalCount} 条 · 应用记录 {apps} 条",
            $"{locked}/{state.Roots.Length} root locks detected · {state.GlobalCount} global records · {apps} app records");
        LockNote.Text = state.InvalidLocks ? Pick("记录中的路径与菜单根不符，已暂停锁管理。", "Lock paths do not match known roots. Lock management paused.")
            : state.HasConflicts ? Pick("记录与实际权限不一致。请打开“锁与冲突”查看后再修复。", "Records and permissions differ. Review Locks and conflicts before repairing.")
            : Pick("锁定当前用户的菜单位置会限制所有普通应用写入。应用名标明锁定原因。", "A per-user location lock restricts writes by all ordinary apps. The app name identifies why the lock was added.");
        EnableButton.IsEnabled = !state.InvalidLocks && !state.HasConflicts && state.GlobalCount < state.Roots.Length;
        DisableButton.IsEnabled = !state.InvalidLocks && state.GlobalCount != 0;
        RepairButton.Visibility = state.HasConflicts && !state.InvalidLocks ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ReportChanged(object sender, SelectionChangedEventArgs e) => RenderRows();
    private void QueryChanged(object sender, TextChangedEventArgs e) => RenderRows();

    private void RenderRows()
    {
        if(visit.IsCancellationRequested || Rows == null || !historyMode && state == null) return;
        string text = Query.Text.Trim();
        IEnumerable<ProtectionRow> source = historyMode ? historyRows : ReportChoice.SelectedIndex switch
        {
            1 => ApplicationRows(),
            2 => LockRows(),
            _ => scan?.Findings.Select(FindingRow) ?? Enumerable.Empty<ProtectionRow>()
        };
        var rows = source.Where(row => text.Length == 0 || (row.Title + " " + row.Detail + " " + row.Location)
            .Contains(text, StringComparison.CurrentCultureIgnoreCase)).ToArray();
        Rows.ItemsSource = rows;
        visibleTargets = historyMode || state.InvalidLocks ? Array.Empty<ProtectionFinding>()
            : rows.Where(row => row.Finding?.CanRestore == true).Select(row => row.Finding).ToArray();
        RestoreButton.Visibility = visibleTargets.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        RestoreButton.Content = Pick($"还原可用项 ({visibleTargets.Length})", $"Restore eligible ({visibleTargets.Length})");
        ResultText.Text = rows.Length > 0 ? Pick($"共 {rows.Length} 条", $"{rows.Length} results")
            : text.Length > 0 ? Pick("没有匹配的结果。", "No matches.")
            : historyMode ? AppString.W("HistoryEmpty")
            : ReportChoice.SelectedIndex == 1 ? Pick("没有应用锁或待处理的菜单差异。", "No app locks or menu changes.")
            : MonitorStatus;
    }

    private static string HistoryLocation(ChangeHistoryEntry entry) => string.Join("\n",
        new[] { entry.Target }.Concat(entry.RegistryChanges.Select(change => change.Path))
            .Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase));

    private static ProtectionRow HistoryRow(ChangeHistoryEntry entry) => new()
    {
        Title = entry.Description,
        Detail = $"{entry.Timestamp.ToLocalTime():g}  ·  {entry.Status}",
        Location = HistoryLocation(entry)
    };

    private static string KindText(GuardChangeKind kind) => AppString.W("GuardKind" + kind);

    private ProtectionRow FindingRow(ProtectionFinding finding)
    {
        GuardChange change = finding.Change;
        string source = string.IsNullOrWhiteSpace(change.SourceApp) ? AppString.W("GuardUnknownApp") : change.SourceApp;
        string scope = change.PerUser ? Pick("当前用户", "Current user") : Pick("计算机", "Computer");
        return new ProtectionRow
        {
            Title = KindText(change.Kind) + " · " + change.Name,
            Detail = finding.ReadOnlyReason == null ? $"{source}  ·  {scope}" : string.IsNullOrWhiteSpace(change.SourceApp)
                ? finding.ReadOnlyReason : source + " · " + finding.ReadOnlyReason,
            Location = string.Join("\n", new[] { change.Path, change.SourcePath }.Where(path => !string.IsNullOrWhiteSpace(path))),
            Finding = finding,
            Primary = !finding.CanRestore || state.InvalidLocks ? null : change.Kind == GuardChangeKind.Added ? AppString.W("GuardItemRemove") : AppString.W("GuardItemRestore"),
            Secondary = finding.CanBlock && !state.InvalidLocks && !state.HasConflicts ? Pick("移除并锁定", "Remove and lock") : null
        };
    }

    private IEnumerable<ProtectionRow> ApplicationRows()
    {
        var changes = (scan?.Findings ?? Array.Empty<ProtectionFinding>())
            .Where(item => item.Change.Kind is GuardChangeKind.Added or GuardChangeKind.Changed or GuardChangeKind.Removed)
            .Select(item => (app: item.Change.SourceApp ?? AppString.W("GuardUnknownApp"), row: FindingRow(item)));
        var locks = state.Locks.Where(item => !string.IsNullOrEmpty(item.AppName)).Select(item => (app: item.AppName, row: AppLockRow(item)));
        foreach(var item in changes.Concat(locks).OrderBy(item => item.app, StringComparer.CurrentCultureIgnoreCase)) yield return item.row;
    }

    private ProtectionRow AppLockRow(GuardLockRecord item) => new()
    {
        Title = item.AppName,
        Detail = Pick("应用锁 · ", "App lock · ") + item.CreatedUtc.ToLocalTime().ToString("g"),
        Location = string.IsNullOrEmpty(item.AppPath) ? item.StorePath : item.StorePath + "\n" + item.AppPath,
        Primary = state.InvalidLocks ? null : AppString.W("GuardUnblock"),
        Lock = item
    };

    private IEnumerable<ProtectionRow> LockRows()
    {
        foreach(var root in state.Roots.OrderByDescending(item => item.Recorded != item.Locked))
        {
            var records = state.Locks.Where(item => string.Equals(item.Path, root.Path, StringComparison.OrdinalIgnoreCase)).ToArray();
            string status = (root.Recorded, root.Locked) switch
            {
                (true, true) => Pick("已锁定", "Locked"),
                (true, false) => Pick("存在记录，未检测到锁或无法读取权限", "Recorded lock missing or unreadable"),
                (false, true) => Pick("检测到未登记的锁", "Unrecorded lock detected"),
                _ => Pick("未检测到锁", "No lock detected")
            };
            yield return new ProtectionRow
            {
                Title = status,
                Detail = records.Length == 0 ? Pick("无锁记录", "No lock record")
                    : string.Join(" · ", records.Select(item => string.IsNullOrEmpty(item.AppName) ? Pick("全局", "Global") : item.AppName)),
                Location = root.Path
            };
            foreach(var item in records.Where(item => !string.IsNullOrEmpty(item.AppName))) yield return AppLockRow(item);
        }
    }
}
