using Rmemu.Controls;
using Rmemu.Platform;
using Rmemu.Methods;
using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Rmemu.Ui
{
    [DefaultProperty("Checked")]
    public class MyCheckBox : PictureBox, FluentMotion.IAnimated
    {
        private FluentTween knobTween;
        private FluentTween hoverTween;

        public MyCheckBox()
        {
            SetStyle(ControlStyles.Selectable | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            Cursor = Cursors.Hand;
            TabStop = true;
            SizeMode = PictureBoxSizeMode.Normal;
            Size = new Size(44, 28).DpiZoom();
            AccessibleRole = AccessibleRole.CheckButton;
        }

        private bool? _Checked;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool Checked
        {
            get => _Checked == true;
            set
            {
                if(_Checked == value) return;
                if(_Checked == null)
                {
                    SetCheckedSilently(value);
                    return;
                }
                if(PreCheckChanging != null && !PreCheckChanging.Invoke()) return;
                CheckChanging?.Invoke();
                if(PreCheckChanged != null && !PreCheckChanged.Invoke()) return;
                SetCheckedSilently(value);
                CheckChanged?.Invoke();
            }
        }

        public void SetCheckedSilently(bool value)
        {
            _Checked = value;
            Image = value ? TurnOnImage : TurnOffImage;
            // 只有用户主动切换（或已展示后的状态变化）才做滑块动画；列表批量加载时不启动动画。
            if(animateNext && IsHandleCreated && !IsDisposed && FluentMotion.AnimationsEnabled)
            {
                // WinUI ToggleSwitch 滑块：约 167ms，Standard（快起缓停）曲线。
                knobTween.Start(value ? 1 : 0, FluentCurve.Standard, FluentMotion.Fast, FluentMotion.Now);
                FluentMotion.Play(this);
            }
            else
            {
                knobTween.Snap(value ? 1 : 0);
            }
            animateNext = false;
            Invalidate();
            if(IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.StateChange, -1);
        }

        private bool animateNext;

        protected override void OnMouseEnter(EventArgs e) { StartHover(true); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { StartHover(false); base.OnMouseLeave(e); }
        protected override void OnEnabledChanged(EventArgs e) { hoverTween.Snap(0); Invalidate(); base.OnEnabledChanged(e); }
        private void StartHover(bool value)
        {
            if(SystemInformation.HighContrast || !Enabled || !IsHandleCreated) { hoverTween.Snap(0); return; }
            hoverTween.Start(value ? 1 : 0, FluentCurve.Standard, FluentMotion.Fast, FluentMotion.Now);
            if(hoverTween.Running || knobTween.Running) FluentMotion.Play(this);
            Invalidate();
        }

        bool FluentMotion.IAnimated.Advance(double now)
        {
            if(IsDisposed) return false;
            bool knobRunning = knobTween.Advance(now);
            bool hoverRunning = hoverTween.Advance(now);
            Invalidate();
            return knobRunning || hoverRunning;
        }

        public Func<bool> PreCheckChanging;
        public Func<bool> PreCheckChanged;
        public Action CheckChanging;
        public Action CheckChanged;

        private Image turnOnImage;
        private Image turnOffImage;
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public Image TurnOnImage
        {
            get => turnOnImage;
            set { turnOnImage = value; if(Checked) { Image = value; Invalidate(); } }
        }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public Image TurnOffImage
        {
            get => turnOffImage;
            set { turnOffImage = value; if(!Checked) { Image = value; Invalidate(); } }
        }

        protected virtual void OnUserToggle()
        {
            if(!Enabled) return;
            animateNext = true;
            Checked = !Checked;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if(e.Button != MouseButtons.Left) return;
            Focus();
            OnUserToggle();
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if(e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                OnUserToggle();
                e.Handled = e.SuppressKeyPress = true;
            }
            base.OnKeyDown(e);
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        internal void ApplyTheme() => Invalidate();

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if(Image == null)
            {
                // WinUI 3 ToggleSwitch：胶囊轨道 + 滑动圆点，切换时滑块做短促缓动。
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                int trackWidth = Math.Min(40.DpiZoom(), Math.Max(4, Width - 4.DpiZoom()));
                int trackHeight = Math.Min(20.DpiZoom(), Math.Max(4, Height - 4.DpiZoom()));
                Rectangle track = new Rectangle((Width - trackWidth) / 2, (Height - trackHeight) / 2, trackWidth, trackHeight);
                int diameter = Math.Max(1, track.Height);
                bool hc = SystemInformation.HighContrast;
                double t = hc ? (Checked ? 1 : 0) : knobTween.Value;
                double hover = hc ? 0 : hoverTween.Value;
                Color parent = BackColor;
                Color fill = !Enabled ? FluentEase.Mix(parent, FluentTheme.Border, 0.35)
                    : FluentEase.Mix(parent, FluentTheme.Accent, t);
                Color outline = !Enabled ? FluentTheme.Border
                    : FluentEase.Mix(FluentEase.Mix(FluentTheme.Muted, FluentTheme.Foreground, hover), FluentTheme.Accent, t);
                using(GraphicsPath path = new GraphicsPath())
                {
                    path.AddArc(track.Left, track.Top, diameter, diameter, 90, 180);
                    path.AddArc(track.Right - diameter, track.Top, diameter, diameter, 270, 180);
                    path.CloseFigure();
                    using(Brush brush = new SolidBrush(fill)) g.FillPath(brush, path);
                    using(Pen pen = new Pen(outline)) g.DrawPath(pen, path);
                }
                int inset = 4.DpiZoom();
                int knob = Math.Max(1, track.Height - inset * 2);
                int offX = track.Left + inset;
                int onX = track.Right - knob - inset;
                int knobX = (int)Math.Round(offX + (onX - offX) * t);
                Color knobColor = Checked && Enabled
                    ? SystemInformation.HighContrast ? SystemColors.HighlightText : FluentTheme.AccentForeground
                    : Enabled ? FluentTheme.Foreground : FluentTheme.Muted;
                using(Brush brush = new SolidBrush(knobColor))
                    g.FillEllipse(brush, knobX, track.Top + (track.Height - knob) / 2, knob, knob);
            }
            if(FluentFocus.ShowRing(this))
                FluentPaint.DrawFocusRing(e.Graphics, new Rectangle(1, 1, Math.Max(1, Width - 3), Math.Max(1, Height - 3)), 4.DpiZoom());
        }

        protected override AccessibleObject CreateAccessibilityInstance() => new SwitchAccessibleObject(this);
        private sealed class SwitchAccessibleObject : ControlAccessibleObject
        {
            private readonly MyCheckBox owner;
            public SwitchAccessibleObject(MyCheckBox owner) : base(owner) { this.owner = owner; }
            public override AccessibleRole Role => AccessibleRole.CheckButton;
            public override string DefaultAction => AppString.W("Toggle");
            public override AccessibleStates State => base.State | (owner.Checked ? AccessibleStates.Checked : AccessibleStates.None);
            public override void DoDefaultAction() { if(owner.Enabled) owner.OnUserToggle(); }
        }
    }
}
