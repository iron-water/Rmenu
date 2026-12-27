using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.Win32;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Rmemu.Methods;
using Rmemu.Workspace;
using Rmemu.WinUI.Views;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Rmemu.WinUI
{

public sealed partial class MainWindow
{
    private static readonly string CheckId = Environment.GetEnvironmentVariable("RMEMU_DESKTOP_CHECK_ID");
    private static readonly bool FullReview = Environment.GetEnvironmentVariable("RMEMU_DESKTOP_FULL_REVIEW") == "1";
    private static string FixtureRoot => @"HKEY_CURRENT_USER\Software\Rmemu.DesktopChecks\" + CheckId;
    private static string FixturePath => FixtureRoot + @"\shell\DesktopFixture";
    private MenuEntry armedFixture;

    private static bool IsCheckHost(string[] args)
    {
        if(!args.Contains("--desktop-check", StringComparer.Ordinal)) return false;
        var dir = Path.Combine(Path.GetTempPath(), "Rmemu.WinUITest-" + CheckId);
        if(!Guid.TryParseExact(CheckId, "N", out var id) || id.ToString("N") != CheckId
            || !string.Equals(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), dir, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Environment.ProcessPath, Path.Combine(dir, "Rmemu.exe"), StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Environment.GetEnvironmentVariable("APPDATA"), Path.Combine(dir, "TestProfile", "Roaming"), StringComparison.OrdinalIgnoreCase)
            || !Directory.Exists(Path.Combine(dir, "Config", "Checks")))
            throw new InvalidOperationException("Desktop checks require an isolated copy prepared by the test runner.");
        return true;
    }

    // The check host blocks ordinary actions. Arm only the actual row dispatched by this test's button.
    private bool IsFixtureToggle(MenuEntry entry) => checking && FullReview && IsCheckHost(Environment.GetCommandLineArgs())
        && !ChangeHistory.IsElevated && AppConfig.SaveToAppDir && !AppConfig.GuardAutoWatch && !AppConfig.GuardAutoRestore
        && current.Scene == "CustomRegPath" && current.Argument == FixtureRoot && ReferenceEquals(armedFixture, entry)
        && visibleRows.Count == 1 && ReferenceEquals(visibleRows[0], entry) && entry.CanToggle
        && entry.Target is { HandlerId: null, IsSubItem: false } && entry.Target.ExpectedCommandHandler == Guid.Empty
        && string.Equals(entry.Target.RegPath, FixturePath, StringComparison.OrdinalIgnoreCase)
        && string.Equals(entry.Source, FixturePath, StringComparison.OrdinalIgnoreCase)
        && Registry.GetValue(FixturePath, "MUIVerb", null) as string == CheckId
        && Registry.GetValue(FixturePath + @"\command", "", null) as string == "desktop-checks-never-execute.exe";

    private async Task CheckDesktopAsync()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "Config", "Checks");
        var visits = new List<object>();
        var screenshots = new List<string>();
        var dialogs = new List<string>();
        var facts = new Dictionary<string, object>
        {
            ["runId"] = CheckId, ["language"] = AppConfig.Language, ["fullReview"] = FullReview,
            ["routes"] = routes.Keys, ["visits"] = visits, ["screenshots"] = screenshots, ["dialogsCanceled"] = dialogs,
            ["fixtureTogglePassed"] = false, ["passed"] = false,
            ["limits"] = new[] { "Sizes use the current monitor scale. Monitor DPI is not changed.",
                "XAML captures use a fallback background and exclude native dialogs, DWM frames and popups.",
                "Dialogs are canceled. No elevation, Explorer restart, real menu changes or guard ACL changes are exercised." }
        };
        int writes = 0, clicks = 0, explicitRequests = 0;
        void Count(object sender, EventArgs args) => Interlocked.Increment(ref writes);
        ChangeHistory.Changed += Count;
        TaskCompletionSource<MenuEntry> pending = null;
        void OnToggle(MenuEntry row)
        {
            if(pending?.TrySetResult(row) == true) explicitRequests++;
            else clicks++;
        }
        Rows.ToggleRequested += OnToggle;
        Root.IsHitTestVisible = false;
        Root.PreviewKeyDown += (_, e) => e.Handled = true;
        bool mismatch = false;
        WindowDialog.InspectAndDismiss = dialog =>
        {
            mismatch |= dialog.RequestedTheme != Root.ActualTheme || dialog.IsPrimaryButtonEnabled || dialog.IsSecondaryButtonEnabled
                || dialog.IsHitTestVisible || dialog.XamlRoot != Root.XamlRoot || dialog.Content == null || dialog.Title == null;
            dialogs.Add(current.Scene);
        };
        try
        {
            Check(!ChangeHistory.IsElevated && AppConfig.SaveToAppDir && !AppConfig.GuardAutoWatch && !AppConfig.GuardAutoRestore
                && !AppConfig.AutoBackup && AppConfig.ShowAdvancedTools && !AppConfig.HideDisabledItems,
                "Run in the non-elevated portable check host with automatic changes disabled.");
            Check(Thread.CurrentThread.GetApartmentState() == ApartmentState.STA, "An STA window thread is required.");
            var icon = await NativeIcon.LoadAsync(Environment.ProcessPath + ",-32512");
            Check(icon != null && icon.PixelWidth > 0 && icon.PixelHeight > 0, "missing native app icon");
            var alpha = icon.PixelBuffer.ToArray().Where((_, n) => n % 4 == 3).ToArray();
            Check(alpha.Contains((byte)0) && alpha.Any(value => value > 0), "icon transparency lost");
            Check(await NativeIcon.LoadAsync(Environment.ProcessPath + ",-2147483648") == null
                && await NativeIcon.LoadAsync(Environment.ProcessPath + ".missing.ico") == null
                && await NativeIcon.LoadAsync(AppConfig.ConfigIni) == null, "invalid icon input not rejected");
            bool canceled = false;
            try { await NativeIcon.LoadAsync(Environment.ProcessPath, new CancellationToken(true)); }
            catch(OperationCanceledException) { canceled = true; }
            Check(canceled, "canceled icon was decoded");
            facts["iconChecked"] = true;
            facts["deviceDpi"] = 96 * Root.XamlRoot.RasterizationScale;
            facts["highContrast"] = accessibility.HighContrast;
            Check(routes.Values.All(route => groups.ContainsKey(route.Group)), "Missing navigation groups");
            Check(!busyError(), "Home failed " + lastLoadError + " " + Notice.Message);
            await Task.Delay(240);
            await ScreenshotAsync("home");
            var system = Root.RequestedTheme;
            foreach(var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
            {
                Root.RequestedTheme = theme;
                await ScreenshotAsync("home-" + theme);
                Check(Root.ActualTheme == theme, "Theme did not apply");
            }
            Root.RequestedTheme = system;
            await CheckWindowAsync();
            facts["windowRestored"] = true;
            var first = NavigateAsync(new MenuRequest("Modern"));
            var second = NavigateAsync(new MenuRequest("Directory"));
            var last = NavigateAsync(new MenuRequest("Modern"));
            await Task.WhenAll(first, second, last);
            Check(current.Scene == "Modern" && !busyError() && !Progress.IsIndeterminate, "stale result on A-B-A");
            facts["navigation"] = "Modern → Directory → Modern";
            if(FullReview)
            {
                foreach(var theme in new[] { ElementTheme.Light, ElementTheme.Dark })
                {
                    Root.RequestedTheme = theme;
                    await ResizeAsync(960, 680);
                    await VisitRoutesAsync(theme, "compact");
                    await ResizeAsync(1440, 900);
                    await VisitRoutesAsync(theme, "desktop");
                }
                Root.RequestedTheme = system;
            }
            else await VisitRoutesAsync(Root.ActualTheme, "default");
            Check(!mismatch, "dialog theme or action gating");
            await NavigateAsync(new MenuRequest("File"));
            Check(Search.Text == "" && StatusFilter.SelectedIndex == 0, "filters survived navigation");
            await CheckVirtualizationAsync();
            var journal = ChangeHistory.ReadProtectionHistory();
            Check(writes == 0 && clicks == 0 && journal.Error == null && journal.Entries.Length == 0, "unexpected action on binding");
            if(FullReview) await CheckRegistryAsync();
            Check(writes == (FullReview ? 2 : 0) && clicks == 0 && !busyError(), "unexpected action or error");
            facts["passed"] = true;
        }
        catch(Exception ex)
        {
            facts["failure"] = ex.ToString();
        }
        finally
        {
            WindowDialog.InspectAndDismiss = null;
            ChangeHistory.Changed -= Count;
            Rows.ToggleRequested -= OnToggle;
            SaveReport();
            Close();
        }

        void SaveReport()
        {
            facts["writes"] = writes;
            facts["unexpectedToggleRequests"] = clicks;
            File.WriteAllText(Path.Combine(folder, "ui-results.json"), JsonSerializer.Serialize(facts, new JsonSerializerOptions { WriteIndented = true }));
        }

        async Task VisitRoutesAsync(ElementTheme theme, string size)
        {
            foreach(var route in routes.Values)
            {
                var timer = Stopwatch.StartNew();
                var request = route.Id == "Analyze" ? new MenuRequest(route.Id, Paths: new[]
                    { AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, "Rmemu.dll") }) : new MenuRequest(route.Id);
                if(route.Id == "Global") await CheckScanAsync(request);
                else await NavigateAsync(request);
                Check(current.Scene == route.Id && !busyError(), $"{route.Id} not loaded: {lastLoadError}");
                await Task.Delay(45);
                Root.UpdateLayout();
                Check(!Busy && !Progress.IsIndeterminate && Root.ActualTheme == theme, route.Id + " did not settle");
                Check(Nav.SelectedItem is NavigationViewItem selectedGroup && selectedGroup == groups[route.Group] && !string.IsNullOrWhiteSpace(Heading.Text)
                    && ScenePicker.SelectedItem is ComboBoxItem { Tag: Route selected } && selected.Id == route.Id,
                    route.Id + " incorrect navigation state");
                CheckLayout(route);
                if(route.Group == "Settings") Check(preferences.ErrorMessage == null, route.Id + " " + preferences.ErrorMessage);
                if(route.Group is "Guard" or "History") Check(protection.ErrorMessage == null, route.Id + " " + protection.ErrorMessage);
                if(route.Id is "Folder" or "Directory" or "Global" or "Analyze") Check(snapshot.Count > 0, route.Id + " returned no registrations");
                var metrics = new { rows = snapshot.Count, visible = visibleRows.Count, durationMs = timer.ElapsedMilliseconds,
                    unknown = snapshot.Count(entry => entry.Enabled == null), actionable = snapshot.Count(entry => entry.CanToggle),
                    loadIssues = snapshot.Count(entry => entry.Id.StartsWith("error:", StringComparison.Ordinal)
                        || entry.Id.StartsWith("analysis:error:", StringComparison.Ordinal)
                        || entry.Id.StartsWith("special:error:", StringComparison.Ordinal)) };
                facts[route.Id] = metrics;
                Check(metrics.loadIssues == 0, $"{route.Id} contains {metrics.loadIssues} read errors.");
                string name = $"{theme}-{size}-{route.Id}";
                if(FullReview) await ScreenshotAsync(name);
                if(route.Id is "Directory" or "Settings" or "History" or "Guard" or "Modern" or "Analyze" && !screenshots.Contains(route.Id + ".png"))
                {
                    if(FullReview)
                    {
                        File.Copy(Path.Combine(folder, name + ".png"), Path.Combine(folder, route.Id + ".png"));
                        screenshots.Add(route.Id + ".png");
                    }
                    else await ScreenshotAsync(route.Id);
                }
                bool scrolled = await CheckScrollAsync(route);
                visits.Add(new { route = route.Id, theme = theme.ToString(), size, widthDip = Root.ActualWidth, heightDip = Root.ActualHeight, scrolled, metrics });
                if(route.Id == "Guard" && !facts.ContainsKey("guardFixture"))
                {
                    await protection.CheckGuardFixtureAsync(FixtureRoot, () => ScreenshotAsync("guard-fixture"));
                    facts["guardFixture"] = true;
                }
                if(route.Id is "SendTo" or "WinX")
                {
                    int count = dialogs.Count;
                    await ShortcutEditor.CheckAsync(Root.XamlRoot, route.Id);
                    Check(dialogs.Count == count + 2, route.Id + " did not open both shortcut dialogs");
                }
                if(route.Id is "File" or "OpenWith" or "IE" or "ShellNew")
                {
                    Check(Add.Visibility == Visibility.Visible, "missing creation action " + route.Id);
                    await CancelAsync(CreateAsync, route.Id);
                }
                if(route.Id is "CustomExtension" or "DragDrop" or "ShellNew") await CancelAsync(AdjustAsync, route.Id);
                if(route.Id is "Directory" or "Modern")
                {
                    Check(visibleRows.Count > 0, route.Id + " has no entry for the details dialog check");
                    await CancelAsync(() => DetailsAsync(visibleRows[0]), route.Id);
                }
                if(route.Id == "Global")
                {
                    Search.Text = "zzZ-no-such-rmemu-menu";
                    Search.Text = "WinRAR";
                    await latestFilter;
                    var expected = MenuWorkspace.Filter(snapshot, "WinRAR", MenuFilter.All, AppConfig.HideDisabledItems);
                    Check(!busyError() && visibleRows.SequenceEqual(expected),
                        $"search race {visibleRows.Count}/{expected.Count} {lastLoadError}");
                    facts["globalHits"] = visibleRows.Count;
                }
                if(FullReview && route.IsMenu && snapshot.Count != 0)
                {
                    Search.Text = "NoSuchRegistration-" + CheckId;
                    await latestFilter;
                    Check(!busyError() && visibleRows.Count == 0 && Empty.Visibility == Visibility.Visible, route.Id + " did not filter");
                    Search.Text = "";
                    await latestFilter;
                    Check(!busyError() && visibleRows.SequenceEqual(snapshot), route.Id + " did not restore the list");
                }
                SaveReport();
            }
        }

        async Task CheckVirtualizationAsync()
        {
            var fixture = Enumerable.Range(0, 1000).Select(i => new MenuEntry("fixture-" + i, "Item " + i,
                i % 3 == 0 ? new string('宽', 140) : "Sample", "sample", i % 4 == 0 ? null : i % 2 == 0,
                i % 4 == 0 ? "Unknown" : null, Action: "special", IconLocation: i == 1 ? Environment.ProcessPath : null)).ToArray();
            snapshot = fixture;
            await QueueFilter(visit, false);
            Check(visibleRows.Count == 1000, "fixture filter " + lastLoadError);
            var realized = new List<int>();
            foreach(int index in new[] { 0, 547, 999, 0 })
            {
                await ScrollRowAsync(index);
                realized.Add(Rows.RealizedCount);
                Check(Rows.RealizedCount is > 0 and < 200, $"virtualization: {Rows.RealizedCount}");
            }
            facts["realized"] = realized;
            if(!accessibility.HighContrast)
            {
                var iconTimer = Stopwatch.StartNew();
                while(!Rows.HasImage(1) && iconTimer.ElapsedMilliseconds < 3000) await Task.Delay(50);
                Check(Rows.HasImage(1) && !Rows.HasImage(0), "local app icon failed or reached a recycled row");
                facts["localIcon"] = true;
            }
            var refreshed = fixture.Select(row => row with { Payload = new object() }).ToArray();
            refreshed[1] = refreshed[1] with { Enabled = true, IconLocation = null };
            snapshot = refreshed;
            await QueueFilter(visit, false);
            await Task.Delay(200);
            Check(!Rows.HasImage(1), "old icon survived refresh");
            var button = Rows.RealizedToggle(1);
            Check(button is { IsEnabled: true } && Rows.RealizedToggle(0) is { IsEnabled: false }, "recycled toggle state");
            await InvokeToggleAsync(button, refreshed[1]);
            Check(explicitRequests == 1 && clicks == 0, "toggle did not dispatch the current row exactly once");
            facts["fixtureToggleRequests"] = explicitRequests;
            StatusFilter.SelectedIndex = (int)MenuFilter.Unknown;
            await latestFilter;
            Check(visibleRows.Count == 250 && visibleRows.All(x => !x.CanToggle), "unknown filter");
            facts["unknownRows"] = visibleRows.Count;
            await ResizeAsync(500, 610);
            await ScreenshotAsync("narrow");
            Check(Nav.DisplayMode == NavigationViewDisplayMode.Minimal && Heading.Margin.Left >= 88, "Minimal navigation overlaps heading");
            CheckLayout(routes["File"]);
            facts["narrowWidthDip"] = Root.ActualWidth;
        }

        async Task<MenuEntry> InvokeToggleAsync(Button button, MenuEntry expected)
        {
            Check(button is { IsEnabled: true, Visibility: Visibility.Visible, ActualWidth: > 0, ActualHeight: > 0 }, "toggle unavailable");
            pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                var peer = new ButtonAutomationPeer(button);
                ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
                var actual = await pending.Task.WaitAsync(TimeSpan.FromSeconds(3));
                Check(ReferenceEquals(expected, actual) && StillCurrent(actual), "toggle dispatched a stale row");
                return actual;
            }
            finally { pending = null; }
        }

        async Task CheckRegistryAsync()
        {
            await ResizeAsync(960, 680);
            await NavigateAsync(new MenuRequest("CustomRegPath", FixtureRoot));
            var readback = new List<bool>();
            facts["fixtureReadback"] = readback;
            foreach(bool enabled in new[] { true, false, true })
            {
                Check(!busyError() && current.Argument == FixtureRoot && snapshot.Count == 1 && visibleRows.Count == 1,
                    "The temporary HKCU route must contain only the test command. " + lastLoadError);
                var row = visibleRows.Single();
                Check(row.Enabled == enabled && row.CanToggle, "fixture visibility or access mismatch " + row.ReadOnlyReason);
                Check(Registry.GetValue(FixturePath, "MUIVerb", null) as string == CheckId
                    && Registry.GetValue(FixturePath + @"\command", "", null) as string == "desktop-checks-never-execute.exe"
                    && (Registry.GetValue(FixturePath, "LegacyDisable", null) == null) == enabled
                    && (Registry.GetValue(FixturePath, "ProgrammaticAccessOnly", null) == null) == enabled
                    && (Registry.GetValue(FixturePath, "HideBasedOnVelocityId", null) == null) == enabled,
                    "HKCU fixture does not match the displayed state");
                readback.Add(enabled);
                if(readback.Count == 3) break;
                await ScrollRowAsync(0);
                var requested = await InvokeToggleAsync(Rows.RealizedToggle(0), row);
                armedFixture = requested;
                try { Check(await ToggleAsync(requested), "fixture toggle rejected"); }
                finally { armedFixture = null; }
                await ReloadAsync();
                Check(writes == readback.Count, "expected one transaction per click");
            }
            var historyState = ChangeHistory.ReadProtectionHistory();
            Check(explicitRequests == 3 && historyState.Error == null && historyState.Entries.Length == 2
                && historyState.Entries.All(entry => entry.CanUndo && entry.RegistryChanges.Count == 1
                    && string.Equals(entry.RegistryChanges[0].Path, FixturePath, StringComparison.OrdinalIgnoreCase)), "invalid fixture journal");
            await ScreenshotAsync("fixture-toggle-restored");
            await NavigateAsync(new MenuRequest("History"));
            Check(protection.ErrorMessage == null && protection.FindName("UndoButton") is Button { IsEnabled: true }, "fixture undo unavailable");
            await ScreenshotAsync("fixture-history");
            facts["fixtureTogglePassed"] = true;
        }

        async Task WaitForAsync(Func<bool> ready, string reason)
        {
            var timer = Stopwatch.StartNew();
            do
            {
                await Task.Delay(45);
                Root.UpdateLayout();
                if(ready()) return;
            } while(timer.ElapsedMilliseconds < 3000);
            throw new InvalidOperationException(reason);
        }

        async Task CheckWindowAsync()
        {
            var presenter = AppWindow.Presenter as OverlappedPresenter;
            Check(presenter is { State: OverlappedPresenterState.Restored, IsResizable: true, IsMaximizable: true }
                && ExtendsContentIntoTitleBar && Caption.ActualHeight > 0,
                $"initial state {presenter?.State}; resizable={presenter?.IsResizable}, maximizable={presenter?.IsMaximizable}, extended={ExtendsContentIntoTitleBar}, caption={Caption.ActualHeight}");
            var size = AppWindow.Size;
            presenter.Maximize();
            await WaitForAsync(() => presenter.State == OverlappedPresenterState.Maximized, "window did not maximize");
            var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            var client = AppWindow.ClientSize;
            Check(client.Width > 0 && client.Height > 0 && client.Width <= work.Width + 2 && client.Height <= work.Height + 2,
                $"maximized client {client.Width}x{client.Height} exceeds work area {work.Width}x{work.Height}");
            presenter.Restore();
            await WaitForAsync(() => presenter.State == OverlappedPresenterState.Restored && AppWindow.Size.Width == size.Width
                && AppWindow.Size.Height == size.Height, "window did not restore its size");
        }

        async Task ResizeAsync(int width, int height)
        {
            var scale = Root.XamlRoot.RasterizationScale;
            int Pixels(int dip) => (int)Math.Round(scale * dip);
            var size = new SizeInt32(Pixels(width), Pixels(height));
            AppWindow.Resize(size);
            await WaitForAsync(() => AppWindow.Size.Width == size.Width && AppWindow.Size.Height == size.Height
                && Math.Abs(Root.ActualWidth * scale - AppWindow.ClientSize.Width) <= 2
                && Math.Abs(Root.ActualHeight * scale - AppWindow.ClientSize.Height) <= 2,
                $"resize to {width}x{height} at {scale:P0} failed");
            await Task.Delay(220);
            Root.UpdateLayout();
        }

        void CheckLayout(Route route)
        {
            var bounds = new List<Windows.Foundation.Rect>();
            void Require(FrameworkElement control)
            {
                var rect = control.TransformToVisual(Root).TransformBounds(new Windows.Foundation.Rect(0, 0, control.ActualWidth, control.ActualHeight));
                Check(control.IsLoaded && control.Visibility == Visibility.Visible && rect.Width > 0 && rect.Height > 0
                    && rect.Left >= -2 && rect.Top >= -2 && rect.Right <= Root.ActualWidth + 2 && rect.Bottom <= Root.ActualHeight + 2,
                    $"{route.Id}: missing or clipped {control.Name} at {rect}");
                Check(!bounds.Any(b => Math.Min(b.Right, rect.Right) - Math.Max(b.Left, rect.Left) > 2
                    && Math.Min(b.Bottom, rect.Bottom) - Math.Max(b.Top, rect.Top) > 2), $"{route.Id}: overlapping {control.Name}");
                bounds.Add(rect);
            }
            Require(Heading);
            Require(Refresh);
            Require(More);
            if(ScenePicker.Visibility == Visibility.Visible) Require(ScenePicker);
            Check(SearchBar.Visibility == Show(route.IsMenu), route.Id + " search bar visibility");
            if(route.IsMenu)
            {
                Check(Search.IsEnabled && Rows.Visibility == Show(visibleRows.Count > 0) && Empty.Visibility == Show(visibleRows.Count == 0),
                    route.Id + " disconnected search or list");
                Require(Search);
                Require(StatusFilter);
                foreach(var button in new FrameworkElement[] { Add, Adjust, FileActions })
                    if(button.Visibility == Visibility.Visible) Require(button);
                if(route.HasArgument)
                {
                    Require(LoadArgument);
                    Require(Types.Visibility == Visibility.Visible ? Types : Parameter);
                }
                if(visibleRows.Count > 0) Require(Rows);
            }
            else Require(route.Id == "Home" ? Home : OtherPage);
        }

        async Task ScrollRowAsync(int index)
        {
            Rows.ScrollTo(index);
            await WaitForAsync(() => Rows.IsShowing(index), $"{current.Scene}: wrong realized row or automation identity at {index}");
        }

        async Task<bool> CheckScrollAsync(Route route)
        {
            if(route.IsMenu)
            {
                if(visibleRows.Count == 0) return false;
                await ScrollRowAsync(0);
                int last = visibleRows.Count - 1;
                if(Rows.IsShowing(last)) return false;
                await ScrollRowAsync(last);
                await ScrollRowAsync(0);
                return true;
            }
            var viewport = route.Id == "Home" ? Home : ((FrameworkElement)OtherPage.Content).FindName("Scroller") as ScrollViewer;
            Check(viewport is { ActualHeight: > 0 }, route.Id + " missing scroll viewport");
            if(viewport.ScrollableHeight <= 1) return false;
            viewport.ChangeView(null, viewport.ScrollableHeight, null, true);
            await WaitForAsync(() => Math.Abs(viewport.VerticalOffset - viewport.ScrollableHeight) <= 1, route.Id + " did not scroll to bottom");
            viewport.ChangeView(null, 0, null, true);
            await WaitForAsync(() => viewport.VerticalOffset <= 1, route.Id + " did not scroll to top");
            return true;
        }

        async Task CheckScanAsync(MenuRequest request)
        {
            // Dispatcher callbacks measure responsiveness of the window during enumeration, not GPU frames.
            var watch = Stopwatch.StartNew();
            var pulse = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            int callbacks = 0;
            long previous = 0, longest = 0;
            pulse.Tick += (_, _) =>
            {
                long now = watch.ElapsedMilliseconds;
                longest = Math.Max(longest, now - previous);
                previous = now;
                ++callbacks;
            };
            pulse.Start();
            try { await NavigateAsync(request); }
            finally { pulse.Stop(); }
            long elapsed = watch.ElapsedMilliseconds;
            facts["scanDispatcherTicks"] = callbacks;
            facts["scanMaxIntervalMs"] = Math.Max(longest, elapsed - previous);
            Check(elapsed < 1000 || callbacks > 0, "UI dispatcher blocked throughout global enumeration");
        }

        async Task CancelAsync(Func<Task<bool>> open, string id)
        {
            int count = dialogs.Count;
            bool committed = await open();
            Check(!committed && dialogs.Count == count + 1, $"{id} did not cancel one dialog");
        }

        bool busyError() => lastLoadError != null || Notice.IsOpen && Notice.Severity == InfoBarSeverity.Error;
        static void Check(bool condition, string message) { if(!condition) throw new InvalidOperationException(message); }
        async Task ScreenshotAsync(string name)
        {
            await Task.Delay(200);
            var bitmap = new RenderTargetBitmap();
            // RenderTargetBitmap omits the system backdrop. Use the themed fallback just for the PNG.
            var original = BackdropFallback.Visibility;
            try
            {
                BackdropFallback.Visibility = Visibility.Visible;
                Root.UpdateLayout();
                await bitmap.RenderAsync(Root);
            }
            finally { BackdropFallback.Visibility = original; }
            var pixels = (await bitmap.GetPixelsAsync()).ToArray();
            Check(bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0, $"{name}: empty capture");
            var colors = new HashSet<int>();
            for(int y = 0; y < bitmap.PixelHeight && colors.Count < 3; y += Math.Max(1, bitmap.PixelHeight / 80))
                for(int x = 0; x < bitmap.PixelWidth; x += Math.Max(1, bitmap.PixelWidth / 100))
                    colors.Add(BitConverter.ToInt32(pixels, (y * bitmap.PixelWidth + x) * 4));
            Check(colors.Count >= 3, $"{name}: blank capture");
            using var stream = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight,
                96, 96, pixels);
            await encoder.FlushAsync();
            stream.Seek(0);
            using var output = File.Create(Path.Combine(folder, name + ".png"));
            await stream.AsStreamForRead().CopyToAsync(output);
            screenshots.Add(name + ".png");
        }
    }
}
}

namespace Rmemu.WinUI.Views
{
public sealed partial class ProtectionView
{
    // The test host never starts monitoring. Exercise the real presentation without creating an ACL or baseline.
    internal async Task CheckGuardFixtureAsync(string root, Func<Task> capture)
    {
        if(!lifetime.IsCancellationRequested || state == null || state.Watch || state.Baseline != null
            || state.Locks.Length != 0 || historyMode || scan != null || GuardPanel.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Expected an empty, isolated guard profile with monitoring stopped.");
        var original = state;
        var now = DateTimeOffset.UtcNow;
        var change = new GuardChange { Kind = GuardChangeKind.Added, Name = "GuardFixture", PerUser = true,
            Path = root + @"\shell\GuardFixture", SourceApp = "Fixture app", SourcePath = "sample.dll" };
        var record = new GuardLockRecord { Path = root, StorePath = root, AppName = "Fixture lock", CreatedUtc = now };
        try
        {
            SetState(new ProtectionState(now, null, false, [record], [new ProtectionRoot(root, true, true)], false));
            scan = new ProtectionScan(now, now, [new ProtectionFinding(change, root, root, null, null, "Read only")]);
            MonitorStatus = StatusText();
            RenderGuard();
            RenderRows();
            if(Rows.ItemsSourceView.Count != 1 || (Rows.ItemsSourceView.GetAt(0) as ProtectionRow)?.Finding?.Change != change)
                throw new InvalidOperationException("Guard finding was not displayed.");
            ReportChoice.SelectedIndex = 1;
            await Task.Delay(90);
            UpdateLayout();
            var rows = Enumerable.Range(0, Rows.ItemsSourceView.Count).Select(i => (ProtectionRow)Rows.ItemsSourceView.GetAt(i)).ToArray();
            if(rows.Length != 2 || !rows.Any(row => row.Lock == record) || !rows.Any(row => row.Finding?.Change == change))
                throw new InvalidOperationException("Guard application grouping failed.");
            Scroller.ChangeView(null, Scroller.ScrollableHeight, null, true);
            await capture();
            if(Rows.TryGetElement(0) is not FrameworkElement { ActualHeight: > 0 }
                || Rows.TryGetElement(1) is not FrameworkElement { ActualHeight: > 0 }) throw new InvalidOperationException("Guard cards were not realized.");
            Query.Text = "Fixture lock";
            await Task.Delay(90);
            if(Rows.ItemsSourceView.Count != 1 || (Rows.ItemsSourceView.GetAt(0) as ProtectionRow)?.Lock != record)
                throw new InvalidOperationException("Guard filter did not isolate the lock record.");
        }
        finally
        {
            Query.Text = "";
            ReportChoice.SelectedIndex = 0;
            scan = null;
            SetState(original);
            RenderGuard();
            RenderRows();
            Scroller.ChangeView(null, 0, null, true);
        }
    }
}
}
