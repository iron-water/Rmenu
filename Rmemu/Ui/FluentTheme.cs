using Rmemu.Platform;
using Microsoft.Win32;
using Rmemu.Methods;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace Rmemu.Ui
{
    /// <summary>Shared application palette. Call Initialize on the UI thread before creating forms.</summary>
    public sealed class FluentTheme
    {
        private FluentTheme() { }
        private static readonly FluentTheme instance = new FluentTheme();
        private static readonly ConditionalWeakTable<Control, Binding> bindings = new ConditionalWeakTable<Control, Binding>();
        private static readonly List<WeakReference<Control>> roots = new List<WeakReference<Control>>();
        private static readonly Font uiFont = CreateUiFont();
        private static readonly Font captionFont = new Font(uiFont.FontFamily, 9F, FontStyle.Regular, GraphicsUnit.Point);
        private static readonly ToolStripRenderer menuRenderer = new FluentMenuRenderer();
        private static bool initialized;
        private static string mode = "System";
        private static string ConfigPath => Path.Combine(AppConfig.ConfigDir, "Theme.ini");

        public static string Mode => mode;
        public static bool IsDark { get; private set; }
        public static Font BodyFont => uiFont;
        public static Font CaptionFont => captionFont;
        public static Color Background { get; private set; } = Color.FromArgb(243, 243, 243);
        public static Color Surface { get; private set; } = Color.White;
        public static Color Foreground { get; private set; } = Color.FromArgb(26, 26, 26);
        public static Color Muted { get; private set; } = Color.FromArgb(93, 93, 93);
        public static Color Accent { get; private set; } = Color.FromArgb(0, 95, 184);
        public static Color AccentHover { get; private set; } = Color.FromArgb(25, 111, 194);
        public static Color AccentPressed { get; private set; } = Color.FromArgb(0, 84, 162);
        public static Color AccentForeground { get; private set; } = Color.White;
        public static Color Border { get; private set; } = Color.FromArgb(228, 228, 228);
        public static Color BorderStrong { get; private set; } = Color.FromArgb(200, 200, 200);
        public static Color Hover { get; private set; } = Color.FromArgb(247, 247, 247);
        public static Color Subtle { get; private set; } = Color.FromArgb(236, 236, 236);
        public static Color SubtlePressed { get; private set; } = Color.FromArgb(227, 227, 227);
        public static Color ControlFill { get; private set; } = Color.FromArgb(251, 251, 251);
        public static Color ControlFillHover { get; private set; } = Color.FromArgb(245, 245, 245);
        public static Color ControlFillPressed { get; private set; } = Color.FromArgb(239, 239, 239);
        public static Color NavSelected { get; private set; } = Color.FromArgb(232, 232, 232);
        public static Color Danger { get; private set; } = Color.FromArgb(196, 43, 28);
        public static event EventHandler Changed;

        /// <summary>WinUI 3 字体：优先 Segoe UI Variable Text（Win11），否则回落 Segoe UI / 微软雅黑 UI。</summary>
        private static Font CreateUiFont()
        {
            foreach(string family in new[] { "Segoe UI Variable Text", "Segoe UI", "Microsoft YaHei UI" })
            {
                try
                {
                    using(Font probe = new Font(family, 10.5F))
                        if(probe.Name.Equals(family, StringComparison.OrdinalIgnoreCase))
                            return new Font(family, 10.5F, FontStyle.Regular, GraphicsUnit.Point);
                }
                catch(ArgumentException) { }
            }
            return new Font("Microsoft YaHei UI", 9.5F, FontStyle.Regular, GraphicsUnit.Point);
        }

        internal static Color Blend(Color from, Color to, double amount)
        {
            return Color.FromArgb(from.A,
                (int)Math.Round(from.R * (1 - amount) + to.R * amount),
                (int)Math.Round(from.G * (1 - amount) + to.G * amount),
                (int)Math.Round(from.B * (1 - amount) + to.B * amount));
        }

        /// <summary>读取系统强调色（DWM AccentColor，0xAABBGGRR）；失败时用 Windows 默认蓝。</summary>
        private static Color ReadSystemAccent()
        {
            try
            {
                using(RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM"))
                {
                    if(key?.GetValue("AccentColor") is int value && value != 0)
                        return Color.FromArgb(value & 0xFF, (value >> 8) & 0xFF, (value >> 16) & 0xFF);
                }
            }
            catch(Exception ex) when(ex is System.Security.SecurityException || ex is UnauthorizedAccessException || ex is IOException) { }
            return Color.FromArgb(0, 120, 212);
        }

        public static FluentTheme Initialize()
        {
            if(initialized) return instance;
            string savedMode = new IniReader(ConfigPath).GetValue("Appearance", "Mode");
            mode = NormalizeMode(savedMode);
            initialized = true;
            uiContext = SynchronizationContext.Current;
            UpdatePalette();
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            Application.ApplicationExit += OnApplicationExit;
            return instance;
        }

        public static void SetMode(string value)
        {
            Initialize();
            string next = NormalizeMode(value);
            new IniWriter(ConfigPath).SetValue("Appearance", "Mode", next);
            if(mode == next) return;
            mode = next;
            RefreshTheme();
        }

        private static string NormalizeMode(string value)
        {
            if(string.Equals(value, "Dark", StringComparison.OrdinalIgnoreCase)) return "Dark";
            if(string.Equals(value, "Light", StringComparison.OrdinalIgnoreCase)) return "Light";
            return "System";
        }

        private static void UpdatePalette()
        {
            bool systemDark = false;
            if(mode == "System")
            {
                using(RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    systemDark = key?.GetValue("AppsUseLightTheme") is int light && light == 0;
            }
            IsDark = !SystemInformation.HighContrast && (mode == "Dark" || mode == "System" && systemDark);
            if(SystemInformation.HighContrast)
            {
                Background = SystemColors.Window;
                Surface = SystemColors.Window;
                Foreground = SystemColors.WindowText;
                Muted = SystemColors.GrayText;
                Accent = SystemColors.Highlight;
                AccentHover = SystemColors.Highlight;
                AccentPressed = SystemColors.Highlight;
                AccentForeground = SystemColors.HighlightText;
                Border = SystemColors.WindowText;
                BorderStrong = SystemColors.WindowText;
                Hover = SystemColors.Highlight;
                Subtle = SystemColors.Control;
                SubtlePressed = SystemColors.ControlDark;
                ControlFill = SystemColors.Control;
                ControlFillHover = SystemColors.Highlight;
                ControlFillPressed = SystemColors.ControlDark;
                NavSelected = SystemColors.Highlight;
                Danger = SystemColors.Highlight;
                return;
            }
            // WinUI 3 深/浅主题令牌：基础底、卡片底、文本三级、描边、控件填充、导航选中。
            Background = IsDark ? Color.FromArgb(32, 32, 32) : Color.FromArgb(243, 243, 243);
            Surface = IsDark ? Color.FromArgb(44, 44, 44) : Color.White;
            Foreground = IsDark ? Color.White : Color.FromArgb(26, 26, 26);
            Muted = IsDark ? Color.FromArgb(200, 200, 200) : Color.FromArgb(93, 93, 93);
            Border = IsDark ? Color.FromArgb(51, 51, 51) : Color.FromArgb(228, 228, 228);
            BorderStrong = IsDark ? Color.FromArgb(71, 71, 71) : Color.FromArgb(200, 200, 200);
            Hover = IsDark ? Color.FromArgb(46, 46, 46) : Color.FromArgb(247, 247, 247);
            Subtle = IsDark ? Color.FromArgb(43, 43, 43) : Color.FromArgb(236, 236, 236);
            SubtlePressed = IsDark ? Color.FromArgb(38, 38, 38) : Color.FromArgb(227, 227, 227);
            ControlFill = IsDark ? Color.FromArgb(45, 45, 45) : Color.FromArgb(251, 251, 251);
            ControlFillHover = IsDark ? Color.FromArgb(52, 52, 52) : Color.FromArgb(245, 245, 245);
            ControlFillPressed = IsDark ? Color.FromArgb(41, 41, 41) : Color.FromArgb(239, 239, 239);
            NavSelected = IsDark ? Color.FromArgb(45, 45, 45) : Color.FromArgb(232, 232, 232);
            Danger = Color.FromArgb(196, 43, 28);
            Color baseAccent = ReadSystemAccent();
            Accent = IsDark ? Blend(baseAccent, Color.White, 0.42) : Blend(baseAccent, Color.Black, 0.16);
            AccentHover = Blend(Accent, IsDark ? Color.White : Color.Black, IsDark ? 0.12 : -0.06);
            AccentPressed = Blend(Accent, Color.Black, 0.14);
            AccentForeground = IsDark ? Color.Black : Color.White;
        }

        // SystemEvents may run on a worker thread. Palette and control updates remain on the UI thread.
        private static SynchronizationContext uiContext;
        private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            // 切主题/强调色时从后台线程回调；回到 UI 线程刷一次即可。
            SynchronizationContext context = uiContext;
            if(context != null) context.Post(_ => RefreshTheme(), null);
        }

        private static void OnApplicationExit(object sender, EventArgs e)
        {
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            Application.ApplicationExit -= OnApplicationExit;
            roots.Clear();
            Changed = null;
            initialized = false;
        }

        private static void RefreshTheme()
        {
            UpdatePalette();
            for(int i = roots.Count - 1; i >= 0; i--)
            {
                if(!roots[i].TryGetTarget(out Control root) || root.IsDisposed) roots.RemoveAt(i);
                else ApplyTree(root);
            }
            Changed?.Invoke(instance, EventArgs.Empty);
        }

        public static void Apply(Control root)
        {
            if(root == null || root.IsDisposed) return;
            Initialize();
            Binding binding = Bind(root);
            if(!binding.IsRoot)
            {
                binding.IsRoot = true;
                roots.Add(new WeakReference<Control>(root));
            }
            ApplyTree(root);
        }

        private sealed class Binding
        {
            public bool IsRoot;
            public bool FontApplied;
            public bool MenuHooked;
            public IntPtr NativeHandle;
            public bool NativeDark;
        }

        private static Binding Bind(Control control)
        {
            return bindings.GetValue(control, c =>
            {
                c.ControlAdded += OnControlAdded;
                c.ContextMenuStripChanged += OnContextMenuChanged;
                c.HandleCreated += OnHandleCreated;
                c.EnabledChanged += OnControlEnabledChanged;
                c.Disposed += OnControlDisposed;
                if(c is ToolStrip strip) strip.ItemAdded += OnMenuItemAdded;
                return new Binding();
            });
        }

        private static void OnControlAdded(object sender, ControlEventArgs e) => ApplyTree(e.Control);
        private static void OnControlEnabledChanged(object sender, EventArgs e)
        {
            Control control = (Control)sender;
            control.ForeColor = control.Enabled ? Foreground : Muted;
            if(control is MyListItem item) item.ApplyTheme();
            if(control is MyCheckBox checkBox) checkBox.ApplyTheme();
            if(control is PictureButton pictureButton) pictureButton.ApplyTheme();
            control.Invalidate();
        }
        private static void OnContextMenuChanged(object sender, EventArgs e)
        {
            if(((Control)sender).ContextMenuStrip is ContextMenuStrip menu) HookMenu(menu);
        }
        private static void OnHandleCreated(object sender, EventArgs e)
        {
            Control control = (Control)sender;
            Binding binding = Bind(control);
            // 顶层窗体自己就是主题根：登记后主题切换才能覆盖到对话框等后来创建的窗体。
            if(control is Form && !binding.IsRoot)
            {
                binding.IsRoot = true;
                roots.Add(new WeakReference<Control>(control));
            }
            ApplyNativeTheme(control, binding);
            // Constructors may set colors after ControlAdded has run.
            ApplyTree(control);
        }

        /// <summary>右键菜单常在构造时批量创建；改成首次弹出才刷主题，避免加载时递归整菜单树。</summary>
        private static void HookMenu(ContextMenuStrip menu)
        {
            if(menu == null) return;
            Binding binding = Bind(menu);
            if(binding.MenuHooked) return;
            binding.MenuHooked = true;
            menu.Opening += (s, e) => ApplyMenu(menu);
        }
        private static void OnControlDisposed(object sender, EventArgs e)
        {
            Control control = (Control)sender;
            for(int i = roots.Count - 1; i >= 0; i--)
                if(!roots[i].TryGetTarget(out Control root) || root == control) roots.RemoveAt(i);
            control.ControlAdded -= OnControlAdded;
            control.ContextMenuStripChanged -= OnContextMenuChanged;
            control.HandleCreated -= OnHandleCreated;
            control.EnabledChanged -= OnControlEnabledChanged;
            control.Disposed -= OnControlDisposed;
            if(control is ToolStrip strip) strip.ItemAdded -= OnMenuItemAdded;
            bindings.Remove(control);
        }

        private static void ApplyTree(Control control)
        {
            if(control == null || control.IsDisposed) return;
            Binding binding = Bind(control);
            if(!binding.FontApplied)
            {
                // Replace only legacy system defaults; preserve chosen sizes, weights and families.
                if(control.Font.Equals(Control.DefaultFont) || control.Font.Equals(SystemFonts.MenuFont)
                    || control.Font.Equals(SystemFonts.MessageBoxFont))
                    control.Font = uiFont;
                binding.FontApplied = true;
            }
            bool surface = control is MyListItem || control is TextBoxBase || control is ComboBox
                || control is ListBox || control is ListView || control is TreeView || control is ToolStrip;
            control.BackColor = control is Form || control is MyListBox || control is MyList || control is MySideBar
                ? Background : surface ? Surface : control.Parent?.BackColor ?? Background;
            control.ForeColor = control.Enabled ? Foreground : Muted;
            if(control is Label label && (label.Name == "Separator" || label.Dock == DockStyle.Right && label.Width == 1))
                label.BackColor = Border;
            if(control is TextBoxBase textBox) textBox.BackColor = Surface;
            if(control is LinkLabel link)
            {
                link.LinkColor = Accent;
                link.ActiveLinkColor = Accent;
                link.VisitedLinkColor = Accent;
            }
            if(control is Button button)
            {
                button.FlatStyle = SystemInformation.HighContrast ? FlatStyle.System : FlatStyle.Flat;
                button.FlatAppearance.BorderColor = Border;
                button.FlatAppearance.MouseOverBackColor = Hover;
                button.FlatAppearance.MouseDownBackColor = Hover;
                button.UseVisualStyleBackColor = SystemInformation.HighContrast;
                if(button.GetType() == typeof(Button) && !SystemInformation.HighContrast)
                    button.BackColor = Surface;
            }
            if(control is CheckBox check) check.UseVisualStyleBackColor = false;
            if(control is RadioButton radio) radio.UseVisualStyleBackColor = false;
            if(control is ComboBox combo && combo.DrawMode == DrawMode.Normal && combo.DropDownStyle == ComboBoxStyle.DropDownList)
            {
                combo.DrawMode = DrawMode.OwnerDrawFixed;
                combo.DrawItem += DrawComboItem;
            }
            if(control is ToolStrip strip) ApplyMenu(strip);
            if(control.ContextMenuStrip != null) HookMenu(control.ContextMenuStrip);
            foreach(Control child in control.Controls) ApplyTree(child);
            if(control is MySideBar sideBar) sideBar.ApplyTheme();
            if(control is MyCheckBox checkBox) checkBox.ApplyTheme();
            if(control is PictureButton pictureButton) pictureButton.ApplyTheme();
            if(control is MyToolBarButton toolbarButton) toolbarButton.ApplyTheme();
            if(control is MyListItem item) item.ApplyTheme();
            if(control is MyStatusBar) control.ForeColor = Muted;
            ApplyNativeTheme(control, binding);
            control.Invalidate();
        }

        private static void DrawComboItem(object sender, DrawItemEventArgs e)
        {
            ComboBox combo = (ComboBox)sender;
            bool selected = (e.State & DrawItemState.Selected) != 0;
            Color background = selected ? Hover : Surface;
            Color foreground = !combo.Enabled ? Muted : selected && SystemInformation.HighContrast ? SystemColors.HighlightText : Foreground;
            using(Brush brush = new SolidBrush(background)) e.Graphics.FillRectangle(brush, e.Bounds);
            string text = e.Index >= 0 && e.Index < combo.Items.Count ? combo.GetItemText(combo.Items[e.Index]) : combo.Text;
            TextRenderer.DrawText(e.Graphics, text, combo.Font, Rectangle.Inflate(e.Bounds, -4, 0), foreground,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            e.DrawFocusRectangle();
        }

        private static void OnMenuItemAdded(object sender, ToolStripItemEventArgs e) => ApplyMenuItem(e.Item);
        private static void ApplyMenu(ToolStrip menu)
        {
            menu.Renderer = menuRenderer;
            menu.BackColor = Surface;
            menu.ForeColor = Foreground;
            menu.Font = uiFont;
            foreach(ToolStripItem item in menu.Items) ApplyMenuItem(item);
        }
        private static void ApplyMenuItem(ToolStripItem item)
        {
            item.BackColor = Surface;
            item.ForeColor = Foreground;
            if(item is ToolStripDropDownItem dropDown)
            {
                dropDown.DropDownOpening -= OnDropDownOpening;
                dropDown.DropDownOpening += OnDropDownOpening;
                if(dropDown.HasDropDownItems) ApplyTree(dropDown.DropDown);
            }
            if(item is ToolStripControlHost host) ApplyTree(host.Control);
        }
        private static void OnDropDownOpening(object sender, EventArgs e)
            => ApplyTree(((ToolStripDropDownItem)sender).DropDown);

        private static void ApplyNativeTheme(Control control, Binding binding)
        {
            if(!control.IsHandleCreated) return;
            // 同一个句柄同一主题只调一次 P/Invoke；滚动列表里每一行都是窗口，这里不能每次都调。
            if(binding.NativeHandle == control.Handle && binding.NativeDark == IsDark && !(control is Form)) return;
            binding.NativeHandle = control.Handle;
            binding.NativeDark = IsDark;
            if(control is Form)
            {
                int dark = IsDark ? 1 : 0;
                if(DwmSetWindowAttribute(control.Handle, 20, ref dark, sizeof(int)) != 0)
                    DwmSetWindowAttribute(control.Handle, 19, ref dark, sizeof(int));
                int corner = SystemInformation.HighContrast ? 1 : 2;
                DwmSetWindowAttribute(control.Handle, 33, ref corner, sizeof(int));
            }
            if(control is ComboBox)
            {
                // The combo-box class only picks up dark borders and arrows from the CFD theme.
                SetWindowTheme(control.Handle, IsDark ? "DarkMode_CFD" : "Explorer", null);
                return;
            }
            if(control is TextBoxBase || control is ListBox || control is ListView || control is TreeView
                || control is ScrollableControl || control is ButtonBase)
                SetWindowTheme(control.Handle, IsDark ? "DarkMode_Explorer" : "Explorer", null);
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hwnd, string subAppName, string subIdList);

        private sealed class FluentMenuRenderer : ToolStripProfessionalRenderer
        {
            public FluentMenuRenderer() : base(new FluentColors()) { RoundedEdges = false; }
            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = !e.Item.Enabled ? Muted : SystemInformation.HighContrast && e.Item.Selected
                    ? SystemColors.HighlightText : Foreground;
                base.OnRenderItemText(e);
            }
            protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
            {
                e.ArrowColor = !e.Item.Enabled ? Muted : SystemInformation.HighContrast && e.Item.Selected
                    ? SystemColors.HighlightText : Foreground;
                base.OnRenderArrow(e);
            }
        }
        private sealed class FluentColors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground => Surface;
            public override Color ImageMarginGradientBegin => Surface;
            public override Color ImageMarginGradientMiddle => Surface;
            public override Color ImageMarginGradientEnd => Surface;
            public override Color MenuItemSelected => Hover;
            public override Color MenuItemSelectedGradientBegin => Hover;
            public override Color MenuItemSelectedGradientEnd => Hover;
            public override Color MenuItemPressedGradientBegin => Hover;
            public override Color MenuItemPressedGradientMiddle => Hover;
            public override Color MenuItemPressedGradientEnd => Hover;
            public override Color MenuItemBorder => Border;
            public override Color MenuBorder => Border;
            public override Color SeparatorDark => Border;
            public override Color SeparatorLight => Surface;
            public override Color CheckBackground => Hover;
            public override Color CheckSelectedBackground => Hover;
            public override Color CheckPressedBackground => Hover;
            public override Color ToolStripBorder => Border;
        }
    }
}
