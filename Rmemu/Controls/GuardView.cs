using Rmemu.Ui;
using Rmemu.Platform;
using Rmemu.Methods;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Rmemu.Controls
{
    /// <summary>
    /// 「守护」页：显示基线状态、发现到的改动（附来源应用）与已阻止的应用，并提供
    /// 建立基线 / 立即检查 / 一键还原 / 禁止此应用（防劫持占位锁）。
    /// 自身不直接改注册表，所有动作都通过事件交回主窗体（再走 ChangeHistory / GuardLocks）。
    /// </summary>
    internal sealed class GuardView : Panel
    {
        public event Action BuildBaselineRequested;
        public event Action CheckRequested;
        public event Action RestoreRequested;
        public event Action<GuardChange> RestoreOneRequested;
        public event Action<GuardChange> BlockRequested;
        public event Action<GuardLockRecord> UnlockRequested;
        public event Action ProtectionChanged;
        public event Action OptionsChanged;

        private readonly Label statusLabel;
        private readonly FluentCheckBox watchCheck = new FluentCheckBox { AutoSize = true, Text = AppString.W("GuardAutoWatch") };
        private readonly FluentCheckBox restoreCheck = new FluentCheckBox { AutoSize = true, Text = AppString.W("GuardAutoRestore") };
        private readonly FluentCheckBox protectCheck = new FluentCheckBox { AutoSize = true, Text = AppString.W("GuardProtectToggle") };
        private readonly FluentButton buildButton;
        private readonly FluentButton checkButton;
        private readonly FluentButton restoreButton;
        private readonly FlowLayoutPanel rows;
        private readonly Panel locksHost;
        private readonly Label locksTitle;
        private readonly FlowLayoutPanel locksRows;

        public GuardView()
        {
            this.Dock = DockStyle.Fill;
            this.Name = "GuardView";
            var header = new FluentCard { Dock = DockStyle.Top, Height = 178.DpiZoom(), Padding = new Padding(20, 14, 20, 12).DpiZoom() };
            statusLabel = new Label { Dock = DockStyle.Top, Height = 46.DpiZoom(), AutoEllipsis = true };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40.DpiZoom(), WrapContents = false, Margin = Padding.Empty, Padding = Padding.Empty };
            buildButton = Button(AppString.W("GuardBuild"), () => BuildBaselineRequested?.Invoke());
            checkButton = Button(AppString.W("GuardCheckNow"), () => CheckRequested?.Invoke());
            restoreButton = Button(AppString.W("GuardRestoreAll"), () => RestoreRequested?.Invoke());
            restoreButton.Primary = true;
            buttons.Controls.AddRange(new Control[] { buildButton, checkButton, restoreButton });
            var options = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 32.DpiZoom(), WrapContents = false, Margin = Padding.Empty, Padding = Padding.Empty };
            watchCheck.CheckedChanged += (s, e) => OptionsChanged?.Invoke();
            restoreCheck.CheckedChanged += (s, e) => OptionsChanged?.Invoke();
            options.Controls.Add(watchCheck);
            options.Controls.Add(restoreCheck);
            watchCheck.Margin = new Padding(0, 4, 24, 0).DpiZoom();
            restoreCheck.Margin = new Padding(0, 4, 0, 0).DpiZoom();
            // 防劫持锁定：直接在源头禁止其它程序改写右键菜单（注册表 ACL）。
            var protectionRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 32.DpiZoom(), WrapContents = false, Margin = Padding.Empty, Padding = Padding.Empty };
            protectCheck.Text = AppString.W("GuardProtectToggle");
            protectCheck.Margin = new Padding(0, 4, 0, 0).DpiZoom();
            protectCheck.CheckedChanged += (s, e) => ProtectionChanged?.Invoke();
            protectionRow.Controls.Add(protectCheck);
            header.Controls.Add(protectionRow);
            header.Controls.Add(options);
            header.Controls.Add(buttons);
            header.Controls.Add(statusLabel);

            // 已阻止的应用（防劫持占位锁）：只有存在锁时才出现，放在头部卡片与改动列表之间。
            locksHost = new Panel { Dock = DockStyle.Top, Visible = false, Padding = new Padding(0, 10, 0, 0).DpiZoom() };
            locksTitle = new Label { Dock = DockStyle.Top, Height = 30.DpiZoom(), AutoEllipsis = true, Font = new Font(FluentTheme.BodyFont.FontFamily, 10F, FontStyle.Bold), ForeColor = FluentTheme.Muted, Name = "GuardLocksTitle" };
            locksRows = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = false, Padding = Padding.Empty, Margin = Padding.Empty };
            locksRows.SizeChanged += (s, e) => ResizeChildren(locksRows, 0);
            locksHost.Controls.Add(locksRows);
            locksHost.Controls.Add(locksTitle);

            rows = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(0, 12, 0, 0).DpiZoom() };
            rows.SizeChanged += (s, e) => ResizeChildren(rows, SystemInformation.VerticalScrollBarWidth + 2);
            this.Controls.Add(rows);
            this.Controls.Add(locksHost);
            this.Controls.Add(header);
        }

        private static void ResizeChildren(FlowLayoutPanel host, int reserve)
        {
            int width = Math.Max(1, host.ClientSize.Width - reserve);
            foreach(Control child in host.Controls) child.Width = width;
        }

        private static FluentButton Button(string text, Action action)
        {
            var button = new FluentButton { Text = text, Width = 120.DpiZoom(), Height = 34.DpiZoom(), Margin = new Padding(0, 0, 8, 0).DpiZoom(), Font = FluentTheme.BodyFont, AccessibleName = text };
            button.Width = button.FitWidth(button.Width);
            button.Click += (s, e) => action();
            return button;
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool AutoWatch
        {
            get => watchCheck.Checked;
            set => watchCheck.Checked = value;
        }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool AutoRestore
        {
            get => restoreCheck.Checked;
            set => restoreCheck.Checked = value;
        }

        /// <summary>全局防劫持锁定开关状态。</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool ProtectionEnabled
        {
            get => protectCheck.Checked;
            set => protectCheck.Checked = value;
        }

        /// <summary>更新头部状态行（基线时间 / 改动数量）。</summary>
        public void SetStatus(bool hasBaseline, DateTimeOffset? created, int changeCount)
        {
            if(!hasBaseline) statusLabel.Text = AppString.W("GuardNoBaseline");
            else if(changeCount == 0)
                statusLabel.Text = AppString.W("GuardClean", created.HasValue ? created.Value.ToString("yyyy-MM-dd HH:mm") : "");
            else statusLabel.Text = AppString.W("GuardFound", changeCount, created.HasValue ? created.Value.ToString("yyyy-MM-dd HH:mm") : "");
            restoreButton.Visible = changeCount > 0;
            restoreButton.Text = changeCount > 0 ? AppString.W("GuardRestoreAllCount", changeCount) : AppString.W("GuardRestoreAll");
            restoreButton.Width = restoreButton.FitWidth(120.DpiZoom());
            checkButton.Enabled = buildButton.Enabled = true;
        }

        /// <summary>重画差异卡片列表。</summary>
        public void SetChanges(IReadOnlyList<GuardChange> changes)
        {
            rows.SuspendLayout();
            try
            {
                foreach(Control child in rows.Controls.Cast<Control>().ToArray()) child.Dispose();
                if(changes == null || changes.Count == 0) return;
                foreach(GuardChange change in changes) rows.Controls.Add(BuildRow(change));
                ResizeChildren(rows, SystemInformation.VerticalScrollBarWidth + 2);
            }
            finally { rows.ResumeLayout(true); }
        }

        /// <summary>重画「已阻止的应用」列表。</summary>
        public void SetLocks(IReadOnlyList<GuardLockRecord> locks)
        {
            locksRows.SuspendLayout();
            locksHost.SuspendLayout();
            try
            {
                foreach(Control child in locksRows.Controls.Cast<Control>().ToArray()) child.Dispose();
                // 全局防劫持锁由上面的开关表示；这里只列被「禁止此应用」锁定的来源应用与对应菜单根。
                List<GuardLockRecord> apps = locks == null ? new List<GuardLockRecord>() : locks.Where(r => !string.IsNullOrEmpty(r.AppName)).ToList();
                int count = apps.Count;
                if(count == 0)
                {
                    locksHost.Visible = false;
                    locksHost.Height = 0;
                    return;
                }
                locksTitle.Text = AppString.W("GuardBlockedTitle");
                foreach(GuardLockRecord record in apps) locksRows.Controls.Add(BuildLockRow(record));
                // 标题 30 + 每条（64 行高 + 8 间距）+ 底部留白 8，全部按当前 DPI 缩放。
                locksHost.Height = (30 + count * 72 + 8).DpiZoom() + 10.DpiZoom();
                locksHost.Visible = true;
                ResizeChildren(locksRows, 0);
            }
            finally
            {
                locksHost.ResumeLayout(true);
                locksRows.ResumeLayout(true);
            }
        }

        private Control BuildRow(GuardChange change)
        {
            string source = SourceText(change);
            int cardHeight = string.IsNullOrEmpty(source) ? 76 : 100;
            var card = new FluentCard { Height = cardHeight.DpiZoom(), Padding = new Padding(16, 10, 12, 8).DpiZoom(), Margin = new Padding(0, 0, 0, 8).DpiZoom() };
            var name = new Label { Text = KindText(change.Kind) + " · " + change.Name, Dock = DockStyle.Top, Height = 24.DpiZoom(), AutoEllipsis = true, Font = new Font(FluentTheme.BodyFont.FontFamily, 10F, FontStyle.Bold) };
            var path = new Label { Text = change.Path, Dock = DockStyle.Fill, AutoEllipsis = true, ForeColor = FluentTheme.Muted };
            var actionButtons = new List<FluentButton>();
            string restoreText = ActionText(change.Kind);
            actionButtons.Add(RowButton(restoreText, 84, false, () => RestoreOneRequested?.Invoke(change)));
            if(change.Kind == GuardChangeKind.Added)
            {
                // 新增项才给「禁止」：删掉它并在原路径建占位锁，之后该应用无法再把菜单项加回来。
                string blockText = string.IsNullOrEmpty(change.SourceApp) ? AppString.W("GuardBlockEntry") : AppString.W("GuardBlockApp");
                actionButtons.Add(RowButton(blockText, 104, true, () => BlockRequested?.Invoke(change)));
            }
            var actions = ActionPanel(actionButtons, cardHeight, 18, 30);
            card.Controls.Add(path);
            if(!string.IsNullOrEmpty(source))
            {
                var sourceLabel = new Label { Text = source, Dock = DockStyle.Top, Height = 22.DpiZoom(), AutoEllipsis = true, ForeColor = FluentTheme.Accent, Name = "GuardSource" };
                if(!string.IsNullOrEmpty(change.SourcePath)) ToolTipBox.SetToolTip(sourceLabel, change.SourcePath);
                card.Controls.Add(sourceLabel);
            }
            card.Controls.Add(name);
            card.Controls.Add(actions);
            return card;
        }

        private Control BuildLockRow(GuardLockRecord record)
        {
            var card = new FluentCard { Height = 64.DpiZoom(), Padding = new Padding(16, 8, 12, 8).DpiZoom(), Margin = new Padding(0, 0, 0, 8).DpiZoom() };
            string app = string.IsNullOrEmpty(record.AppName) ? AppString.W("GuardUnknownApp") : record.AppName;
            var name = new Label { Text = app, Dock = DockStyle.Top, Height = 24.DpiZoom(), AutoEllipsis = true, Font = new Font(FluentTheme.BodyFont.FontFamily, 10F, FontStyle.Bold) };
            var path = new Label { Text = AppString.W("GuardLockedRoot", record.Path), Dock = DockStyle.Fill, AutoEllipsis = true, ForeColor = FluentTheme.Muted };
            if(!string.IsNullOrEmpty(record.AppPath)) ToolTipBox.SetToolTip(path, record.AppPath);
            var unlock = RowButton(AppString.W("GuardUnblock"), 72, false, () => UnlockRequested?.Invoke(record));
            var actions = ActionPanel(new List<FluentButton> { unlock }, 64, 16, 30);
            card.Controls.Add(path);
            card.Controls.Add(name);
            card.Controls.Add(actions);
            return card;
        }

        private static FluentButton RowButton(string text, int minimumWidth, bool primary, Action action)
        {
            var button = new FluentButton { Text = text, Height = 30.DpiZoom(), Font = FluentTheme.BodyFont, AccessibleName = text, Primary = primary };
            button.Width = button.FitWidth(minimumWidth.DpiZoom());
            button.Click += (s, e) => action();
            return button;
        }

        /// <summary>卡片右侧按钮列：垂直居中，靠右停靠，宽度由按钮决定。</summary>
        private static FlowLayoutPanel ActionPanel(List<FluentButton> buttons, int cardHeight, int verticalPadding, int buttonHeight)
        {
            int top = Math.Max(0, (cardHeight - verticalPadding - buttonHeight) / 2);
            var panel = new FlowLayoutPanel
            {
                Dock = DockStyle.Right, FlowDirection = FlowDirection.LeftToRight, WrapContents = false,
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(0, top.DpiZoom(), 0, 0), Margin = Padding.Empty
            };
            for(int i = 0; i < buttons.Count; i++)
            {
                buttons[i].Margin = new Padding(i == 0 ? 0 : 8.DpiZoom(), 0, 0, 0);
                panel.Controls.Add(buttons[i]);
            }
            return panel;
        }

        private static string SourceText(GuardChange change)
        {
            if(string.IsNullOrEmpty(change.SourceApp) && string.IsNullOrEmpty(change.SourcePath)) return null;
            string app = string.IsNullOrEmpty(change.SourceApp) ? AppString.W("GuardUnknownApp") : change.SourceApp;
            return AppString.W("GuardSource", app);
        }

        private static string KindText(GuardChangeKind kind)
        {
            switch(kind)
            {
                case GuardChangeKind.Added: return AppString.W("GuardKindAdded");
                case GuardChangeKind.Removed: return AppString.W("GuardKindRemoved");
                case GuardChangeKind.Changed: return AppString.W("GuardKindChanged");
                case GuardChangeKind.FileAdded: return AppString.W("GuardKindFileAdded");
                case GuardChangeKind.FileRemoved: return AppString.W("GuardKindFileRemoved");
                default: return AppString.W("GuardKindFileChanged");
            }
        }

        private static string ActionText(GuardChangeKind kind)
            => kind == GuardChangeKind.Added || kind == GuardChangeKind.FileAdded
                ? AppString.W("GuardItemRemove") : AppString.W("GuardItemRestore");
    }
}
