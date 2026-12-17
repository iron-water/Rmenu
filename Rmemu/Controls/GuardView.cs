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
    /// 「守护」页：显示基线状态、观察到的改动清单，并提供建立基线 / 立即检查 / 一键还原。
    /// 自身不直接改注册表，所有动作都通过事件交回主窗体（再走 ChangeHistory）。
    /// </summary>
    internal sealed class GuardView : Panel
    {
        public event Action BuildBaselineRequested;
        public event Action CheckRequested;
        public event Action RestoreRequested;
        public event Action<GuardChange> RestoreOneRequested;
        public event Action OptionsChanged;

        private readonly Label statusLabel;
        private readonly FluentCheckBox watchCheck = new FluentCheckBox { AutoSize = true, Text = AppString.W("GuardAutoWatch") };
        private readonly FluentCheckBox restoreCheck = new FluentCheckBox { AutoSize = true, Text = AppString.W("GuardAutoRestore") };
        private readonly FluentButton buildButton;
        private readonly FluentButton checkButton;
        private readonly FluentButton restoreButton;
        private readonly FlowLayoutPanel rows;

        public GuardView()
        {
            this.Dock = DockStyle.Fill;
            this.Name = "GuardView";
            var header = new FluentCard { Dock = DockStyle.Top, Height = 132.DpiZoom(), Padding = new Padding(20, 14, 20, 12).DpiZoom() };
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
            header.Controls.Add(options);
            header.Controls.Add(buttons);
            header.Controls.Add(statusLabel);
            rows = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(0, 12, 0, 0).DpiZoom() };
            rows.SizeChanged += (s, e) => { foreach(Control child in rows.Controls) child.Width = Math.Max(1, rows.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 2); };
            this.Controls.Add(rows);
            this.Controls.Add(header);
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
            }
            finally { rows.ResumeLayout(true); }
        }

        private Control BuildRow(GuardChange change)
        {
            var card = new FluentCard { Height = 76.DpiZoom(), Padding = new Padding(16, 10, 12, 8).DpiZoom(), Margin = new Padding(0, 0, 0, 8).DpiZoom() };
            var name = new Label { Text = KindText(change.Kind) + " · " + change.Name, Dock = DockStyle.Top, Height = 24.DpiZoom(), AutoEllipsis = true, Font = new Font(FluentTheme.BodyFont.FontFamily, 10F, FontStyle.Bold) };
            var path = new Label { Text = change.Path, Dock = DockStyle.Fill, AutoEllipsis = true, ForeColor = FluentTheme.Muted };
            var action = new FluentButton { Text = ActionText(change.Kind), Width = 84.DpiZoom(), Height = 30.DpiZoom(), Dock = DockStyle.Right, Font = FluentTheme.BodyFont, AccessibleName = ActionText(change.Kind) };
            action.Width = action.FitWidth(84.DpiZoom());
            action.Click += (s, e) => RestoreOneRequested?.Invoke(change);
            card.Controls.Add(path);
            card.Controls.Add(name);
            card.Controls.Add(action);
            return card;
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
