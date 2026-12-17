using Rmemu.Ui;
using Rmemu.Platform;
using Rmemu.Controls;
using Rmemu.Methods;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Rmemu
{
    sealed partial class MainForm
    {
        private Panel workspace, viewHost, pageHeader, commandBar, contentHost, inspector, historyPage;
        private FlowLayoutPanel navigation, startPage, historyRows;
        private Label pageTitle, pageGuide, breadcrumb, resultLabel, emptyLabel, selectedName, permissionLabel;
        private TextBox selectedSource, searchBox;
        private FluentSelect stateFilter, themePicker, scenePicker;
        private FluentSearchBox searchSurface;
        private FluentButton undoButton, backButton, detailsButton, sourceButton, addButton, refreshButton, moreButton, maximizeButton;
        private Panel errorView;
        private Label errorMessage;
        private GuardView guardView;
        private Label guardCardStatus;
        private bool syncingGuardOptions;
        private readonly List<Tuple<int, int, FluentButton>> navigationButtons = new List<Tuple<int, int, FluentButton>>();
        private readonly List<Tuple<int, int, string>> sceneRoutes = new List<Tuple<int, int, string>>();
        private readonly Font pageFont = new Font(FluentTheme.BodyFont.FontFamily, 20F, FontStyle.Bold);
        private readonly Font sectionFont = new Font(FluentTheme.BodyFont.FontFamily, 12F, FontStyle.Bold);
        private readonly Font heroFont = new Font(FluentTheme.BodyFont.FontFamily, 15F, FontStyle.Bold);
        private bool populatingScenes;

        private void InitializeWorkspace()
        {
            SuspendLayout();
            Font = FluentTheme.BodyFont;
            FormBorderStyle = FormBorderStyle.None;
            Padding = new Padding(1);
            Rectangle screen = Screen.FromControl(this).WorkingArea;
            MinimumSize = new Size(Math.Min(960.DpiZoom(), screen.Width), Math.Min(680.DpiZoom(), screen.Height));
            Size saved = AppConfig.MainFormSize;
            Size desired = saved.IsEmpty ? new Size(1160, 780).DpiZoom() : saved;
            Size = new Size(Math.Max(MinimumSize.Width, Math.Min(desired.Width, screen.Width)), Math.Max(MinimumSize.Height, Math.Min(desired.Height, screen.Height)));
            MaximizedBounds = screen;
            SuspendMainBodyWhenMove = SuspendMainBodyWhenResize = false;
            Controls.Remove(ToolBar); Controls.Remove(SideBar); Controls.Remove(StatusBar);
            ToolBar.Dispose(); SideBar.Dispose(); StatusBar.Dispose();
            workspace = new Panel { Dock = DockStyle.Fill, Name = "Workspace" };
            Controls.Add(workspace);
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = Padding.Empty, Padding = Padding.Empty };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 208.DpiZoom()));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 48.DpiZoom()));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            workspace.Controls.Add(grid);
            Panel caption = BuildCaption();
            grid.Controls.Add(caption, 0, 0);
            grid.SetColumnSpan(caption, 2);
            Panel rail = BuildNavigation();
            grid.Controls.Add(rail, 0, 1);
            viewHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(28, 12, 28, 12).DpiZoom(), Margin = Padding.Empty, Name = "ViewHost" };
            grid.Controls.Add(viewHost, 1, 1);

            pageHeader = new Panel { Dock = DockStyle.Top, Height = 106.DpiZoom() };
            backButton = MakeButton("", GoBack, 26, "\uE72B", true);
            backButton.AccessibleName = AppString.W("Back");
            breadcrumb = new Label { AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
            pageTitle = new Label { Font = pageFont, AutoEllipsis = true, Name = "PageTitle" };
            pageGuide = new Label { AutoEllipsis = true, Name = "PageGuide" };
            pageHeader.Controls.AddRange(new Control[] { backButton, breadcrumb, pageTitle, pageGuide });
            pageHeader.Resize += (s, e) =>
            {
                backButton.SetBounds(0, 0, 26.DpiZoom(), 24.DpiZoom());
                breadcrumb.SetBounds(32.DpiZoom(), 0, Math.Max(1, pageHeader.Width - 32.DpiZoom()), 24.DpiZoom());
                pageTitle.SetBounds(0, 31.DpiZoom(), pageHeader.Width, 39.DpiZoom());
                pageGuide.SetBounds(0, 76.DpiZoom(), pageHeader.Width, 28.DpiZoom());
            };
            commandBar = BuildCommandBar();
            resultLabel = new Label { Dock = DockStyle.Bottom, Height = 26.DpiZoom(), TextAlign = ContentAlignment.MiddleLeft, AccessibleName = AppString.W("Feedback"), AutoEllipsis = true };
            inspector = BuildInspector();
            contentHost = new Panel { Dock = DockStyle.Fill, Name = "ContentHost" };
            MainBody.Parent = contentHost;
            MainBody.Dock = DockStyle.Fill;
            MainBody.Padding = Padding.Empty;
            modernExtensionsList.Parent = MainBody;
            modernExtensionsList.Visible = false;
            emptyLabel = new Label { Text = AppString.W("NoMatches"), Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Visible = false, Font = new Font("Segoe UI", 11F) };
            MainBody.Controls.Add(emptyLabel);
            startPage = BuildStartPage();
            historyPage = BuildHistoryPage();
            guardView = BuildGuardView();
            errorView = BuildErrorView();
            contentHost.Controls.AddRange(new Control[] { startPage, historyPage, guardView, errorView });
            viewHost.Controls.Add(contentHost);
            viewHost.Controls.Add(inspector);
            viewHost.Controls.Add(resultLabel);
            explorerRestarter.Parent = viewHost;
            explorerRestarter.Dock = DockStyle.Bottom;
            explorerRestarter.Visible = false;
            viewHost.Controls.Add(commandBar);
            viewHost.Controls.Add(pageHeader);
            foreach(MyList list in MainControls.OfType<MyList>().Concat(new[] { modernExtensionsList }))
            {
                list.ControlAdded += (s, e) => { BindItem(e.Control as MyListItem); QueueListSync(list); };
                list.ControlRemoved += (s, e) => QueueListSync(list);
                MyList hoverList = list;
                hoverList.HoveredItemChanged += (s, e) =>
                {
                    // Honors the "show file path in status bar" setting; the feedback line replaces the old status bar.
                    if(!AppConfig.ShowFilePath || hoverList != activeList) return;
                    if(hoverList.HoveredItem == null) { ShowFeedback(null); return; }
                    MyListItem hovered = hoverList.HoveredItem;
                    string path = new[] { "ItemFilePath", "RegPath", "GroupPath" }.Select(prop => ReadProperty(hovered, prop))
                        .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
                    ShowFeedback(path ?? hovered.Text.Split('\n')[0]);
                };
                foreach(MyListItem item in list.Controls.OfType<MyListItem>()) BindItem(item);
            }
            searchBox.TextChanged += (s, e) => { searchDelay.Stop(); searchDelay.Start(); };
            searchDelay.Tick += (s, e) => { searchDelay.Stop(); ApplyFilter(); };
            stateFilter.SelectedIndexChanged += (s, e) => ApplyFilter();
            ChangeHistory.Changed += HistoryChanged;
            FluentTheme.Changed += WorkspaceThemeChanged;
            FormClosed += (s, e) =>
            {
                ChangeHistory.Changed -= HistoryChanged;
                FluentTheme.Changed -= WorkspaceThemeChanged;
                searchDelay.Dispose();
                pageFont.Dispose(); sectionFont.Dispose(); heroFont.Dispose();
            };
            KeyPreview = true;
            KeyDown += WorkspaceKeyDown;
            Resize += (s, e) => { if(maximizeButton != null) { maximizeButton.Glyph = WindowState == FormWindowState.Maximized ? "\uE923" : "\uE922"; maximizeButton.Invalidate(); } };
            ApplyWorkspaceTheme();
            Navigate(-1, 0);
            ResumeLayout(true);
        }

        private Panel BuildCaption()
        {
            var panel = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, Name = "WindowCaption", Padding = new Padding(16, 0, 0, 0).DpiZoom() };
            var icon = new FluentBrandMark { Width = 16.DpiZoom(), Height = 16.DpiZoom(), Dock = DockStyle.Left, Name = "BrandIcon" };
            var name = new Label { Text = "Rmemu", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(10, 0, 0, 0).DpiZoom(), Font = FluentTheme.BodyFont, Name = "BrandTitle" };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Right, Width = 138.DpiZoom(), WrapContents = false, Margin = Padding.Empty, Padding = Padding.Empty };
            FluentButton minimize = MakeCaptionButton(() => WindowState = FormWindowState.Minimized, "\uE921", AppString.W("Minimize"));
            maximizeButton = MakeCaptionButton(ToggleMaximize, "\uE922", AppString.W("MaximizeRestore"));
            FluentButton close = MakeCaptionButton(Close, "\uE8BB", AppString.W("CloseWindow"));
            close.DangerHover = true;
            foreach(FluentButton button in new[] { minimize, maximizeButton, close }) { button.AutoFit = false; button.Margin = Padding.Empty; button.TabStop = false; buttons.Controls.Add(button); }
            panel.Controls.Add(name); panel.Controls.Add(icon); panel.Controls.Add(buttons);
            MouseEventHandler drag = (s, e) => { if(e.Button == MouseButtons.Left && e.Clicks == 1) { ReleaseCapture(); SendMessage(Handle, 0x00A1, new IntPtr(2), IntPtr.Zero); } };
            panel.MouseDown += drag; name.MouseDown += drag; icon.MouseDown += drag;
            panel.DoubleClick += (s, e) => ToggleMaximize(); name.DoubleClick += (s, e) => ToggleMaximize();
            return panel;
        }

        private static FluentButton MakeCaptionButton(Action action, string glyph, string accessibleName)
        {
            var button = new FluentButton
            {
                Text = "", Width = 46.DpiZoom(), Height = 32.DpiZoom(), Margin = Padding.Empty,
                Glyph = glyph, Quiet = true, GlyphFont = FluentIcons.SmallFont,
                AutoFit = false, AccessibleName = accessibleName, Font = FluentTheme.BodyFont
            };
            button.Click += (s, e) => action();
            return button;
        }

        private Panel BuildNavigation()
        {
            var panel = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(12, 18, 12, 14).DpiZoom() };
            var footer = new Panel { Dock = DockStyle.Bottom, Height = 146.DpiZoom(), Padding = new Padding(8, 0, 8, 0).DpiZoom() };
            var appearance = new Label { Text = AppString.W("Appearance"), Dock = DockStyle.Top, Height = 28.DpiZoom() };
            themePicker = new FluentSelect { Dock = DockStyle.Top, Height = 32.DpiZoom(), AccessibleName = AppString.W("AppTheme") };
            themePicker.Items.AddRange(new object[] { AppString.W("ThemeSystem"), AppString.W("ThemeLight"), AppString.W("ThemeDark") });
            themePicker.SelectedIndex = FluentTheme.Mode == "Dark" ? 2 : FluentTheme.Mode == "Light" ? 1 : 0;
            themePicker.SelectedIndexChanged += (s, e) =>
            {
                try { FluentTheme.SetMode(new[] { "System", "Light", "Dark" }[themePicker.SelectedIndex]); }
                catch(Exception ex) { ShowFeedback(AppString.W("ThemeSaveFailed", ex.Message)); }
            };
            permissionLabel = new Label { Text = IsAdministrator() ? AppString.W("AdminMode") : AppString.W("StandardMode"), Dock = DockStyle.Bottom, Height = 58.DpiZoom(), AutoEllipsis = true };
            footer.Controls.Add(themePicker); footer.Controls.Add(appearance); footer.Controls.Add(permissionLabel);
            navigation = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = Padding.Empty, Margin = Padding.Empty, Name = "Navigation", AccessibleName = AppString.W("MainNavigation") };
            navigation.Controls.Add(new Label { Text = AppString.W("Workspace"), Font = FluentTheme.CaptionFont, ForeColor = FluentTheme.Muted, Height = 26.DpiZoom(), Width = 170.DpiZoom(), Padding = new Padding(10, 0, 0, 0).DpiZoom() });
            AddNavigationButton(AppString.W("Overview"), -1, 0, "\uE80F");
            AddNavigationButton(AppString.W("MenuManagement"), 0, 0, "\uE700");
            AddNavigationButton(AppString.W("ModernExtensions"), -2, 0, "\uE71D");
            AddNavigationButton(AppString.W("MenuEnhancements"), 2, 0, "\uE710");
            AddNavigationButton(AppString.W("Guard"), -4, 0, "\uE72E");
            AddNavigationButton(AppString.W("ChangeHistory"), -3, 0, "\uE81C");
            AddNavigationButton(AppString.W("Settings"), 4, 0, "\uE713");
            ApplyNavigationVisibility();
            var locate = MakeButton(AppString.W("LocateByFile"), SelectAnalysisFile, 184, "\uE721", true);
            locate.Margin = new Padding(0, 24, 0, 0).DpiZoom();
            locate.TextAlign = ContentAlignment.MiddleLeft; locate.Height = 40.DpiZoom();
            navigation.Controls.Add(locate);
            panel.Controls.Add(navigation); panel.Controls.Add(footer);
            return panel;
        }

        private void AddNavigationButton(string text, int tab, int index, string glyph)
        {
            var button = MakeButton(text, () => Navigate(tab, index), 184, glyph, true);
            button.IsNavigation = true;
            button.TextAlign = ContentAlignment.MiddleLeft;
            button.Height = 40.DpiZoom();
            button.Margin = new Padding(0, 0, 0, 4).DpiZoom();
            navigationButtons.Add(Tuple.Create(tab, index, button));
            navigation.Controls.Add(button);
        }

        private FluentButton MakeButton(string text, Action action, int width = 100, string glyph = null, bool quiet = false)
        {
            var button = new FluentButton { Font = FluentTheme.BodyFont, Text = text, Width = width.DpiZoom(), Height = 32.DpiZoom(), Margin = new Padding(0, 0, 8, 0).DpiZoom(), Glyph = glyph, Quiet = quiet, AccessibleName = text };
            button.Width = button.FitWidth(button.Width);
            button.Click += (s, e) => action();
            return button;
        }

        private Panel BuildCommandBar()
        {
            var panel = new Panel { Dock = DockStyle.Top, Height = 48.DpiZoom(), Name = "ContextCommands" };
            scenePicker = new FluentSelect { AccessibleName = AppString.W("ChooseLocation") };
            scenePicker.SelectedIndexChanged += (s, e) =>
            {
                if(populatingScenes || scenePicker.SelectedIndex < 0) return;
                var route = sceneRoutes[scenePicker.SelectedIndex];
                Navigate(route.Item1, route.Item2);
            };
            searchSurface = new FluentSearchBox(); searchBox = searchSurface.Editor;
            stateFilter = new FluentSelect { AccessibleName = AppString.W("FilterByState") };
            stateFilter.Items.AddRange(new object[] { AppString.W("AllStates"), AppString.W("Enabled"), AppString.W("Disabled") }); stateFilter.SelectedIndex = 0;
            refreshButton = MakeButton("", ReloadWorkspace, 34, "\uE72C"); refreshButton.AccessibleName = AppString.W("RefreshF5");
            undoButton = MakeButton(AppString.W("Undo"), UndoChange, 96, "\uE7A7");
            moreButton = MakeButton("", ShowWorkspaceMenu, 34, "\uE712"); moreButton.AccessibleName = AppString.W("MoreActions");
            addButton = MakeButton(AppString.W("NewMenu"), AddCurrentMenu, 110, "\uE710"); addButton.Primary = true;
            panel.Controls.AddRange(new Control[] { scenePicker, searchSurface, stateFilter, refreshButton, undoButton, moreButton, addButton });
            panel.Resize += (s, e) => LayoutCommands();
            return panel;
        }

        private void LayoutCommands()
        {
            if(commandBar == null) return;
            int gap = 8.DpiZoom(), height = 32.DpiZoom(), width = commandBar.ClientSize.Width;
            int right = width;
            bool twoRows = width < 640.DpiZoom() && scenePicker.Visible && searchSurface.Visible;
            int desiredHeight = (twoRows ? 90 : 48).DpiZoom();
            if(commandBar.Height != desiredHeight) commandBar.Height = desiredHeight;
            int actionTop = (twoRows ? 42 : 2).DpiZoom();
            foreach(Control control in new Control[] { moreButton, refreshButton, undoButton, addButton, stateFilter })
            {
                if(!control.Visible) continue;
                int itemWidth = control == stateFilter ? 116.DpiZoom() : control == addButton ? addButton.FitWidth(110.DpiZoom()) : control == undoButton ? undoButton.FitWidth(96.DpiZoom()) : 34.DpiZoom();
                right -= itemWidth; control.SetBounds(Math.Max(0, right), actionTop, itemWidth, height); right -= gap;
            }
            int left = 0;
            int inputRight = twoRows ? width : right;
            if(scenePicker.Visible)
            {
                int itemWidth = Math.Min(220.DpiZoom(), Math.Max(150.DpiZoom(), inputRight / 3));
                scenePicker.SetBounds(0, 2.DpiZoom(), itemWidth, height); left = itemWidth + gap;
            }
            searchSurface.SetBounds(left, 2.DpiZoom(), Math.Max(40.DpiZoom(), inputRight - left), height);
        }

        private Panel BuildInspector()
        {
            var panel = new FluentCard { Dock = DockStyle.Bottom, Height = 112.DpiZoom(), Visible = false, Padding = new Padding(16, 10, 16, 10).DpiZoom(), Name = "SourceInspector" };
            selectedName = new Label { Dock = DockStyle.Top, Height = 25.DpiZoom(), AutoEllipsis = true, Font = new Font(FluentTheme.BodyFont.FontFamily, 10F, FontStyle.Bold) };
            selectedSource = new FluentTextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, ScrollBars = ScrollBars.Vertical, AccessibleName = AppString.W("SourceAndCommand") };
            var actions = new FlowLayoutPanel { Dock = DockStyle.Right, Width = 216.DpiZoom(), Padding = new Padding(12, 8, 0, 0).DpiZoom(), WrapContents = true };
            detailsButton = MakeButton(AppString.W("ItemActions"), ShowInspectedMenu, 92);
            sourceButton = MakeButton(AppString.W("CopySource"), CopyInspectedSource, 92);
            actions.Controls.AddRange(new Control[] { detailsButton, sourceButton });
            panel.Controls.Add(selectedSource); panel.Controls.Add(actions); panel.Controls.Add(selectedName);
            return panel;
        }

        private FlowLayoutPanel BuildStartPage()
        {
            var page = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = Padding.Empty, Name = "Overview" };
            var hero = new FluentCard { Height = 156.DpiZoom(), Margin = new Padding(0, 0, 0, 22).DpiZoom(), Padding = new Padding(24, 18, 24, 18).DpiZoom() };
            var art = new MenuIllustration { Dock = DockStyle.Right, Width = 206.DpiZoom() };
            var title = new Label { Text = AppString.W("HeroTitle"), Font = heroFont, Dock = DockStyle.Top, Height = 36.DpiZoom() };
            var description = new Label { Text = AppString.W("HeroText"), ForeColor = FluentTheme.Muted, Dock = DockStyle.Fill };
            var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 36.DpiZoom(), WrapContents = false };
            var choose = MakeButton(AppString.W("HeroLocate"), SelectAnalysisFile, 150, "\uE721"); choose.Primary = true;
            actions.Controls.Add(choose);
            actions.Controls.Add(MakeButton(AppString.W("BrowseMenus"), () => Navigate(0, 0), 108, null, true));
            var text = new Panel { Dock = DockStyle.Fill };
            text.Controls.Add(description); text.Controls.Add(actions); text.Controls.Add(title);
            hero.Controls.Add(text); hero.Controls.Add(art);
            var label = new Label { Text = AppString.W("CommonPlaces"), Font = sectionFont, Height = 34.DpiZoom(), Margin = new Padding(0, 0, 0, 8).DpiZoom() };
            var tasks = new TableLayoutPanel { Height = 178.DpiZoom(), ColumnCount = 3, RowCount = 2, Margin = new Padding(0, 0, 0, 18).DpiZoom(), Padding = Padding.Empty };
            for(int i = 0; i < 3; i++) tasks.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / 3));
            tasks.RowStyles.Add(new RowStyle(SizeType.Percent, 50)); tasks.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            AddTask(tasks, 0, 0, AppString.W("FileMenu"), AppString.W("FileMenuInfo"), "\uE8A5", () => Navigate(0, 0));
            AddTask(tasks, 1, 0, AppString.W("FolderMenu"), AppString.W("FolderMenuInfo"), "\uE8B7", () => Navigate(0, 1));
            AddTask(tasks, 2, 0, AppString.W("BackgroundMenu"), AppString.W("BackgroundMenuInfo"), "\uE7F4", () => Navigate(0, 4));
            AddTask(tasks, 0, 1, AppString.W("NewFile"), AppString.W("NewFileInfo"), "\uE710", () => Navigate(0, 11));
            AddTask(tasks, 1, 1, AppString.W("SendToMenu"), AppString.W("SendToMenuInfo"), "\uE72A", () => Navigate(0, 12));
            AddTask(tasks, 2, 1, AppString.W("Win11Menu"), AppString.W("Win11MenuInfo"), "\uE71D", () => Navigate(-2, 0));
            page.Controls.AddRange(new Control[] { hero, label, tasks, BuildGuardCard() });
            page.SizeChanged += (s, e) =>
            {
                int width = Math.Max(1, page.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 2);
                foreach(Control control in page.Controls) control.Width = width;
                art.Visible = width >= 620.DpiZoom();
            };
            return page;
        }

        /// <summary>首页的「守护」状态卡：一眼看到右键菜单有没被改，并直接进守护页。</summary>
        private Control BuildGuardCard()
        {
            var card = new FluentCard { Height = 92.DpiZoom(), Padding = new Padding(18, 10, 16, 10).DpiZoom(), Margin = new Padding(0, 0, 0, 16).DpiZoom(), Name = "GuardCard" };
            var bottom = new Panel { Dock = DockStyle.Fill };
            guardCardStatus = new Label { Text = AppString.W("GuardCardNoBaseline"), Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
            var open = MakeButton(AppString.W("GuardOpen"), () => Navigate(-4, 0), 96);
            open.Dock = DockStyle.Right;
            bottom.Controls.Add(guardCardStatus);
            bottom.Controls.Add(open);
            var top = new Panel { Dock = DockStyle.Top, Height = 28.DpiZoom() };
            var icon = new Label { Text = "\uE72E", Font = FluentIcons.Font, Dock = DockStyle.Left, Width = 30.DpiZoom(), TextAlign = ContentAlignment.MiddleLeft };
            var title = new Label { Text = AppString.W("GuardCardTitle"), Dock = DockStyle.Fill, Font = new Font(FluentTheme.BodyFont.FontFamily, 10F, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft };
            top.Controls.Add(title);
            top.Controls.Add(icon);
            card.Controls.Add(bottom);
            card.Controls.Add(top);
            return card;
        }

        private void AddTask(TableLayoutPanel host, int col, int row, string title, string description, string glyph, Action action)
        {
            var tile = new FluentTaskTile { Text = title, Description = description, Glyph = glyph, Dock = DockStyle.Fill, AccessibleName = title, AccessibleDescription = description, Margin = new Padding(col == 0 ? 0 : 6, 0, col == 0 ? 6 : 0, 10).DpiZoom() };
            tile.Click += (s, e) => action();
            host.Controls.Add(tile, col, row);
        }

        private Panel BuildHistoryPage()
        {
            var panel = new Panel { Dock = DockStyle.Fill };
            historyRows = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = Padding.Empty };
            historyRows.SizeChanged += (s, e) => { foreach(Control child in historyRows.Controls) child.Width = Math.Max(1, historyRows.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 2); };
            panel.Controls.Add(historyRows);
            return panel;
        }

        private GuardView BuildGuardView()
        {
            var view = new GuardView();
            view.BuildBaselineRequested += GuardBuildBaseline;
            view.CheckRequested += GuardCheckNow;
            view.RestoreRequested += GuardRestoreAll;
            view.RestoreOneRequested += GuardRestoreOne;
            view.BlockRequested += GuardBlock;
            view.UnlockRequested += GuardUnlock;
            view.ProtectionChanged += GuardProtectionToggle;
            view.OptionsChanged += () =>
            {
                if(syncingGuardOptions) return;
                AppConfig.GuardAutoWatch = view.AutoWatch;
                AppConfig.GuardAutoRestore = view.AutoRestore;
            };
            return view;
        }

        private Panel BuildErrorView()
        {
            var panel = new FluentCard { Dock = DockStyle.Fill, Visible = false, Padding = new Padding(28).DpiZoom() };
            var heading = new Label { Text = AppString.W("CannotRead"), Font = sectionFont, Dock = DockStyle.Top, Height = 38.DpiZoom() };
            errorMessage = new Label { Dock = DockStyle.Fill };
            var retry = MakeButton(AppString.W("Retry"), ReloadWorkspace, 120, "\uE72C"); retry.Dock = DockStyle.Bottom;
            panel.Controls.Add(errorMessage); panel.Controls.Add(retry); panel.Controls.Add(heading);
            return panel;
        }

        private void ToggleMaximize()
        {
            MaximizedBounds = Screen.FromControl(this).WorkingArea;
            WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
        }
        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wparam, IntPtr lparam);
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            // Borderless window: the 1px padding exposes the form surface; draw the frame there.
            if(FormBorderStyle == FormBorderStyle.None && WindowState == FormWindowState.Normal)
                using(var pen = new Pen(FluentTheme.Border)) e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }
        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); Invalidate(false); }
        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams parameters = base.CreateParams;
                if(FormBorderStyle == FormBorderStyle.None)
                {
                    // 只补系统菜单 / 最小化 / 最大化能力（任务栏右键菜单、Win+上/下、贴靠）。
                    // ⚠ 千万不要加 WS_THICKFRAME(0x40000)：WinForms 会把无边框 + WS_THICKFRAME 的窗体在显示时自动最大化，
                    //    而且最大化后 Windows 会给它画出老式原生标题栏（“露馅”的根源）。
                    //    边缘缩放由 WndProc 的 WM_NCHITTEST 返回 HTLEFT/HTRIGHT/... 完成，不依赖 WS_THICKFRAME。
                    parameters.Style |= 0x00080000 | 0x00020000 | 0x00010000;
                }
                return parameters;
            }
        }
        private bool nativeMaxHover;
        private WindowSizer resizeSizer;

        private Rectangle MaximizeButtonScreenBounds()
        {
            if(maximizeButton == null || !maximizeButton.Visible || !maximizeButton.IsHandleCreated) return Rectangle.Empty;
            return maximizeButton.RectangleToScreen(maximizeButton.ClientRectangle);
        }

        /// <summary>驱动最大化按钮在非客户区悬停时的外观（返回 HTMAXBUTTON 时子控件收不到鼠标消息）。</summary>
        private void SetMaxButtonHover(bool hover, bool press)
        {
            if(maximizeButton == null || !maximizeButton.IsHandleCreated) return;
            nativeMaxHover = hover;
            maximizeButton.SetExternalHover(hover, press);
        }

        protected override void WndProc(ref Message m)
        {
            if(resizeSizer != null && resizeSizer.PreProcessMessage(ref m)) return;
            const int hitTest = 0x0084, ncMouseMove = 0x00A0, ncLButtonDown = 0x00A1, ncLButtonDblClk = 0x00A3, ncMouseLeave = 0x02A3;
            const int htMaxButton = 9;
            // ⚠ 不要拦截 WM_NCCALCSIZE 返回 0：一旦窗口最大化，Windows 会给（无 caption 的）窗口画出一整条老式原生标题栏。
            //    无 WS_THICKFRAME 时默认客户区已经等于窗口矩形，不需要这个拦截。
            if(m.Msg == hitTest && FormBorderStyle == FormBorderStyle.None)
            {
                long lp = m.LParam.ToInt64();
                var screenPoint = new Point(unchecked((short)(lp & 0xffff)), unchecked((short)((lp >> 16) & 0xffff)));
                // 最大化/还原按钮交给系统处理：悬停时 Windows 11 会弹出贴靠布局（Snap Layouts）。
                if(WindowState != FormWindowState.Minimized && MaximizeButtonScreenBounds().Contains(screenPoint))
                {
                    m.Result = new IntPtr(htMaxButton);
                    return;
                }
                if(nativeMaxHover) SetMaxButtonHover(false, false);
                if(WindowState == FormWindowState.Normal)
                {
                    Point point = PointToClient(screenPoint);
                    int grip = 5.DpiZoom();
                    bool left = point.X < grip, right = point.X >= Width - grip, top = point.Y < grip, bottom = point.Y >= Height - grip;
                    if(left || right || top || bottom)
                    {
                        m.Result = new IntPtr(top ? left ? 13 : right ? 14 : 12 : bottom ? left ? 16 : right ? 17 : 15 : left ? 10 : 11);
                        return;
                    }
                }
            }
            else if(m.Msg == ncMouseMove)
            {
                if(m.WParam.ToInt32() == htMaxButton) { if(!nativeMaxHover) SetMaxButtonHover(true, false); }
                else if(nativeMaxHover) SetMaxButtonHover(false, false);
            }
            else if(m.Msg == ncMouseLeave)
            {
                if(nativeMaxHover) SetMaxButtonHover(false, false);
            }
            else if(m.Msg == 0x0200 && nativeMaxHover)
            {
                SetMaxButtonHover(false, false);
            }
            else if(m.Msg == ncLButtonDown)
            {
                int hit = m.WParam.ToInt32();
                if(hit == htMaxButton)
                {
                    SetMaxButtonHover(true, true);
                    ToggleMaximize();
                    return;
                }
                if(hit >= 10 && hit <= 17 && FormBorderStyle == FormBorderStyle.None)
                {
                    // 无 WS_THICKFRAME 的窗口 DefWindowProc 不会自己进入缩放循环：由 WindowSizer 接管。
                    if(resizeSizer == null) resizeSizer = new WindowSizer(this);
                    if(resizeSizer.Begin(hit)) return;
                }
            }
            else if(m.Msg == ncLButtonDblClk && m.WParam.ToInt32() == htMaxButton)
            {
                ToggleMaximize();
                return;
            }
            base.WndProc(ref m);
        }
    }
}
